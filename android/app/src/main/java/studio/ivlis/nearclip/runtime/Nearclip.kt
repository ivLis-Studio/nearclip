package studio.ivlis.nearclip.runtime

import android.app.Application
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.Build
import android.os.SystemClock
import android.provider.OpenableColumns
import android.view.accessibility.AccessibilityManager
import android.widget.Toast
import androidx.core.content.ContextCompat
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.ProcessLifecycleOwner
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.flow.SharingStarted
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asSharedFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.flow.conflate
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.flow.drop
import kotlinx.coroutines.flow.filter
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.flow.flowOn
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.flow.stateIn
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.flow.updateAndGet
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeoutOrNull
import studio.ivlis.nearclip.BuildConfig
import studio.ivlis.nearclip.R
import studio.ivlis.nearclip.core.engine.DiscoveredService
import studio.ivlis.nearclip.core.engine.EngineConfig
import studio.ivlis.nearclip.core.engine.EngineEvent
import studio.ivlis.nearclip.core.engine.EngineSnapshot
import studio.ivlis.nearclip.core.engine.HistoryProgress
import studio.ivlis.nearclip.core.engine.IncomingTransfer
import studio.ivlis.nearclip.core.engine.NearclipEngine
import studio.ivlis.nearclip.core.engine.OpenResult
import studio.ivlis.nearclip.core.engine.SendResult
import studio.ivlis.nearclip.core.engine.StorageUsage
import studio.ivlis.nearclip.core.engine.TicketInfo
import studio.ivlis.nearclip.core.model.AutoFolder
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.model.ClipText
import studio.ivlis.nearclip.core.model.ContentKey
import studio.ivlis.nearclip.core.model.Endpoint
import studio.ivlis.nearclip.core.model.GroupRules
import studio.ivlis.nearclip.core.model.ImageLocation
import studio.ivlis.nearclip.core.model.Platform
import studio.ivlis.nearclip.core.model.SensitiveText
import studio.ivlis.nearclip.core.model.TextTools
import studio.ivlis.nearclip.core.pairing.PairingUri
import studio.ivlis.nearclip.core.store.FileStore
import studio.ivlis.nearclip.core.tailnet.TailnetOptions
import studio.ivlis.nearclip.service.SyncService
import studio.ivlis.nearclip.ui.Actions
import studio.ivlis.nearclip.ui.Format
import studio.ivlis.nearclip.ui.home.ClipFacts
import studio.ivlis.nearclip.ui.home.ClipGroups
import studio.ivlis.nearclip.ui.home.HistoryFinder
import studio.ivlis.nearclip.widget.RecentWidget
import java.io.File
import kotlin.math.max

sealed interface SendOutcome {
    /** [clip]: what can be taken back (DESIGN §11.11). */
    data class Sent(val peers: Int, val members: Int, val clip: String? = null) : SendOutcome
    data object Paused : SendOutcome
    data object Empty : SendOutcome
    data object Sensitive : SendOutcome
    data object AlreadySynced : SendOutcome
    data object FileQueued : SendOutcome
    data object TooLarge : SendOutcome
    data object Unreadable : SendOutcome
    data object ImagesOff : SendOutcome
    data object Failed : SendOutcome
}

sealed interface UiMessage {
    /** [undo]: what this clipboard held before can be put back (DESIGN §8.3). */
    data class CopiedFrom(val name: String, val undo: Boolean = false) : UiMessage
    data object Restored : UiMessage
    data class Send(val outcome: SendOutcome) : UiMessage
    data object Removed : UiMessage
    data class ImageSaved(val ok: Boolean) : UiMessage
    /** A large image that was shown arriving did not make it (PROTOCOL §6.6). */
    data class TransferFailed(val name: String) : UiMessage
    /** A verification code arrived from another device (PROTOCOL §6.7): "Copy it?". */
    data class CodeArrived(val id: String, val name: String, val code: String, val expiresAt: Long = System.currentTimeMillis() + 180_000) : UiMessage
    /** What became of "Open on…" (DESIGN §8.1). */
    data class OpenedOn(val name: String, val result: OpenResult) : UiMessage
    /** "Copy together" (DESIGN §8.2). */
    data class CopiedTogether(val texts: Int, val imagesLeftOut: Boolean) : UiMessage
    /** What was sent is gone everywhere (DESIGN §11.11). [old]: devices that may still have it on the clipboard. */
    data class TakenBack(val old: List<String>) : UiMessage
    /** The earlier history needs another device that is connected (DESIGN §11.3). [isOld]: there is one, with a version that cannot send it. */
    data class NoHistory(val isOld: Boolean) : UiMessage
}

/**
 * A clip from another device replaced what was on this clipboard, and the [earlier] clip can be put back (DESIGN §8.3).
 * [filled]: the text it was copied as when it is a snippet with placeholders. [clip]: the one that is there now, [by]: its device.
 */
data class Replaced(val earlier: String, val filled: String?, val clip: String, val by: String)

sealed interface PairingUi {
    data object Idle : PairingUi
    /** A nearclip://pair link was opened: ask before joining (a link can come from anywhere). */
    data class ConfirmLink(val uri: PairingUri) : PairingUi
    data class Joining(val peerName: String, val byCode: Boolean) : PairingUi
    /** Joiner side of code pairing: show the code and wait for the other device. */
    data class CodeConfirm(val peerName: String, val sas: String, val confirmOffer: Boolean = false, val merge: Boolean = false) : PairingUi
    data class Success(val peerId: String, val peerName: String, val peerPlatform: String) : PairingUi
    data class Failed(val reason: String, val peerName: String, val canRetry: Boolean, val canScan: Boolean, val offerAddress: Boolean) : PairingUi
}

/**
 * App-wide runtime: owns the engine and connects it to Android (clipboard, DNS-SD, notifications, the
 * foreground service, settings). The engine runs while any UI is visible or while the service runs.
 */
class Nearclip private constructor(val app: Application) {
    val settings = SettingsStore(app)
    val clipboard = ClipboardBridge(app)
    /** App lock (DESIGN §7.3). */
    val lock = AppLock(app, settings)
    /** The permission to reach devices on the same network (DESIGN §12.7). */
    val localNetwork = LocalNetwork(app)
    val engine: NearclipEngine
    private val discovery: Discovery
    val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)

    private val _messages = MutableSharedFlow<UiMessage>(extraBufferCapacity = 16)
    val messages: SharedFlow<UiMessage> = _messages.asSharedFlow()
    private val _pairing = MutableStateFlow<PairingUi>(PairingUi.Idle)
    val pairing: StateFlow<PairingUi> = _pairing.asStateFlow()
    private sealed interface PairAttempt {
        data class Link(val uri: PairingUri, val includeHistory: Boolean) : PairAttempt
        data class Nearby(val device: DiscoveredService, val includeHistory: Boolean) : PairAttempt
        data class Address(val endpoint: Endpoint, val includeHistory: Boolean) : PairAttempt
    }
    private var pairAttempt: PairAttempt? = null
    private var pairStartJob: Job? = null
    /** Deleted items and folders, which can still come back for a moment (DESIGN §9.9). */
    val removals = Removals(scope, ::removalWaitMs, ::makeFinal)
    /** The Tailscale sign-in page was opened and the node is not running yet. */
    private val _tailnetSigningIn = MutableStateFlow(false)
    val tailnetSigningIn: StateFlow<Boolean> = _tailnetSigningIn.asStateFlow()
    private var networkJob: Job? = null

    /** Opt-in "Bring copies into Nearclip instantly" (Shizuku on Android 10+). */
    val capture: InstantCapture
    private var captureWait: Job? = null
    /** "Allow" was tapped in the setup sheet: turn the feature on once Shizuku grants it. */
    private var enableWhenAllowed = false

    /** "Send verification codes to my devices" (notification access). */
    val codes: CodeForwarding
    /** Codes from other devices offered already: one "Copy it?" each. */
    private val offeredCodes = HashSet<String>()

    /** Live images arriving from other devices (PROTOCOL §6.6), oldest first; main thread. */
    private val transfers = LinkedHashMap<String, IncomingTransfer>()
    /** Transfers still running 0.3 s after they started: quick ones go straight to "Copied from …". */
    private val visibleTransfers = HashSet<String>()
    private val _incoming = MutableStateFlow<IncomingTransfer?>(null)
    /** The image shown arriving: a card on top of history, or a progress notification while Nearclip is closed. */
    val incoming: StateFlow<IncomingTransfer?> = _incoming.asStateFlow()

    /** Started MainActivity instances; a counter, because an old instance can stop after a new one started. */
    private var visibleActivities = 0
    val uiVisible: Boolean get() = visibleActivities > 0
    private val processVisible = MutableStateFlow(false)
    @Volatile var serviceRunning = false
        private set
    private var stopJob: Job? = null
    private var openWindowUntil = 0L
    private var openSentStamp = 0L

    /**
     * What the clipboard holds as far as Nearclip knows: its [ContentKey] (the text, or an image file), its timestamp when
     * known, when that was learned, and the clip in the history with this content. The same content put there again is not a
     * new copy, and a clip that is there already is not written again (DESIGN §4.3): Link to Windows, for one, puts back what
     * Nearclip just wrote.
     */
    private data class Held(val key: String?, val stamp: Long?, val clip: String? = null, val filled: String? = null, val at: Long = System.currentTimeMillis())
    private val held = MutableStateFlow(Held(null, null, at = 0))
    private val _replaced = MutableStateFlow<Replaced?>(null)
    /** Offered for two minutes on top of the history (DESIGN §8.3). */
    val replaced: StateFlow<Replaced?> = _replaced.asStateFlow()
    private var replacedJob: Job? = null
    private val _justSent = MutableStateFlow<String?>(null)
    /** What was sent a moment ago while Nearclip was not on the screen: its notification can take it back (DESIGN §11.11). */
    val justSent: StateFlow<String?> = _justSent.asStateFlow()
    private var justSentJob: Job? = null
    /** Copies instant capture heard about, and how many of them it has looked at. Main thread. */
    private var copiesHeard = 0
    private var copiesSeen = 0

    private val pauseTimer = PauseTimer(app, scope) { resumeIfDue() }
    private val battery: BatteryMonitor
    private val textReader: ImageReader
    /** QR codes in image items (DESIGN §9.8). */
    val qrCodes: QrCodes
    private val qrReader: ImageReader
    private val titleReader: LinkTitleReader
    private val sweeper: ClipboardSweeper
    /** Received files go to the user's folder (DESIGN §9.13). */
    val receivedFiles: ReceivedFiles
    /** Backup and restore (DESIGN §9.11). */
    val backups: Backups
    /** "Nearby over Bluetooth" (DESIGN §11.12). */
    val bluetooth: BluetoothRadio

    /** The history as rows. Null while it is still being read (DESIGN §4.4, §11.2). */
    val rows: StateFlow<ClipGroups?>
    /** Makes the lists out of them. Here it outlives a rotation. */
    val finder = HistoryFinder()
    private val _historyProgress = MutableStateFlow<HistoryProgress?>(null)
    /** How far the earlier history of other devices is here, when the user asked for it or it takes a moment (DESIGN §11.3). */
    val historyProgress: StateFlow<HistoryProgress?> = _historyProgress.asStateFlow()
    private val _historyHere = MutableStateFlow(false)
    /** For a moment after all of it has come. */
    val historyHere: StateFlow<Boolean> = _historyHere.asStateFlow()
    /** The user waits for it, and the last device that had some has sent all. Main thread. */
    private var historyWanted = false
    private var historyDone = false
    private var historyHereJob: Job? = null
    /** The folders that have items, and those that rules put something into. Null before the history was read. Main thread. */
    private var foldersInUse: Set<String>? = null
    private var ruleFolders = emptySet<String>()

    init {
        // A pause for a while may have ended while Nearclip was not running (DESIGN §8.4).
        if (settings.value.pauseIsOver(System.currentTimeMillis())) settings.update { it.copy(paused = false, pausedUntil = 0) }
        val s = settings.value
        // Debug builds only: files/tailnet-control.txt points the embedded node at a test control server
        // (tailnet/out/nctestcontrol); written with `adb shell run-as` by tools/acceptance/android.py.
        val testControl = if (BuildConfig.DEBUG) {
            File(app.filesDir, "tailnet-control.txt").takeIf { it.isFile }?.readText()?.trim()?.takeIf { it.isNotEmpty() }
        } else null
        val store = FileStore(File(app.filesDir, "nearclip"), KeystoreKeyProtector())
        engine = NearclipEngine(
            store,
            EngineConfig(
                platform = Platform.ANDROID,
                defaultName = DeviceInfo.defaultName(app),
                model = DeviceInfo.model,
                appVersion = BuildConfig.VERSION_NAME,
                retentionDays = s.retentionDays,
                imageRetentionDays = s.retentionImageDays,
                syncImages = s.syncImages,
                liveRetryMs = 60_000,
                // Phones take copied files only when the user asks, and keep them in the transfer list (PROTOCOL §12.7).
                receiveCopiedFiles = s.receiveCopiedFiles,
                pastesCopiedFiles = false,
                // Remote connection: embedded Tailscale node; Android reports its interfaces (tailscale#17311).
                tailnet = TailnetOptions(File(app.filesDir, "tailnet"), controlUrl = testControl, testMode = testControl != null,
                    logPath = if (BuildConfig.DEBUG) File(app.filesDir, "tailnet.log").path else null,
                    netInfo = { NetInfo.json(app) }),
            ),
        )
        engine.setPaused(s.paused)
        pauseTimer.schedule(s.pausedUntil)
        engine.setMetered(NetInfo.isMetered(app))
        engine.setRemoteEnabled(s.remoteEnabled)
        engine.setInteractive(false)
        discovery = Discovery(app, engine)
        capture = InstantCapture(app, onChanged = ::onClipboardChanged, onPermissionResult = ::onCapturePermission, log = { engine.log(it) })
        codes = CodeForwarding(this)
        battery = BatteryMonitor(app) { level, charging -> engine.setBattery(level, charging) }
        // Another device may be reading a new image already, and its result comes here as well (PROTOCOL §13.4).
        textReader = ImageReader(app, engine, scope, settleMs = 8_000, isUnread = { c, snap -> c.imageText == null && c.groupId == snap.groupId }, read = ::readText)
        qrCodes = QrCodes(store)
        qrReader = ImageReader(app, engine, scope, settleMs = 1_000, isUnread = { c, _ -> qrCodes.isUnread(c) }) { qrCodes.read(it, engine.blobFile(it)) }
        titleReader = LinkTitleReader(
            engine, PageReader({ app.resources.configuration.locales.let { all -> List(all.size()) { all[it] } } }), scope, reduce = ImageTools::reducedForLink,
        ) { settings.value.linkPreviews }
        sweeper = ClipboardSweeper(clipboard, capture, settings, scope, onCleared = ::onClipboardCleared)
        sweeper.look()
        receivedFiles = ReceivedFiles(app, engine, settings, scope)
        backups = Backups(app, engine, settings, scope)
        bluetooth = BluetoothRadio(app, engine, settings.state, processVisible, scope)
        Notifications.ensureChannels(app)
        codes.refresh()
        scope.launch { engine.events.collect { onEvent(it) } }
        // A state for every change of the history, which is a new list then. Whatever goes through it does not do that on the main thread (DESIGN §11.2).
        val read = engine.state.filter { !it.isReading }.conflate()
        val history: Flow<List<Clip>> = read.map { it.history }.distinctUntilChanged { a, b -> a === b }
        rows = combine(read.distinctUntilChanged { a, b -> a.history === b.history && a.groupId == b.groupId }, removals.hidden) { _, hidden ->
            // The newest one: what was hidden until it was deleted must not come back for a moment.
            val snap = engine.state.value
            val shown = if (hidden.clips.isEmpty() && hidden.folders.isEmpty()) snap.history
                else snap.history.filter { it.id !in hidden.clips }.map { if (it.folder in hidden.folders) it.copy(folder = "") else it }
            ClipGroups.of(shown, snap.groupId, snap.deviceId)
        }.flowOn(Dispatchers.Default).stateIn(scope, SharingStarted.WhileSubscribed(5_000), null)
        scope.launch {
            combine(engine.state, processVisible, localNetwork.isAllowed) { snap, visible, isAllowed ->
                DiscoveryState(if (isAllowed) advert(snap) else null, visible, snap.otherMembers.any { it.id !in snap.online })
            }.distinctUntilChanged().collect { state ->
                discovery.update(state.advert, state.visible, state.missingPeer)
            }
        }
        // Allowed just now: everybody is called at once, and so is the device that could not be reached a moment ago.
        scope.launch {
            localNetwork.isAllowed.drop(1).filter { it }.collect {
                engine.networkChanged()
                retryPairing()
            }
        }
        scope.launch { settings.state.map { it.retentionDays to it.retentionImageDays }.distinctUntilChanged().collect { (text, images) -> engine.setRetention(text, images) } }
        scope.launch { settings.state.map { it.syncImages }.distinctUntilChanged().collect { engine.setSyncImages(it) } }
        scope.launch { settings.state.map { it.receiveCopiedFiles }.distinctUntilChanged().collect { engine.setReceiveCopiedFiles(it) } }
        scope.launch { settings.state.map { it.receiveWifi to it.receiveMobile }.distinctUntilChanged().collect { (wifi, mobile) -> engine.setAutoReceive(wifi, mobile) } }
        scope.launch { settings.state.map { it.openLinks }.distinctUntilChanged().collect { engine.setOpensLinks(it) } }
        scope.launch { settings.state.map { it.removePhotoLocation }.distinctUntilChanged().collect { engine.setRemovesPhotoLocation(it) } }
        scope.launch {
            settings.state.map { it.searchImages to it.ocrLanguages }.distinctUntilChanged().collect { (on, _) ->
                engine.setReadsImageText(on)
                textReader.setActive(false)
                updateImageReaders()
            }
        }
        scope.launch { history.map { clips -> clips.mapNotNullTo(HashSet()) { it.sha } }.distinctUntilChanged().flowOn(Dispatchers.Default).collect { qrCodes.keepOnly(it) } }
        // A folder that is gone leaves nothing behind, so that a new one with its name starts open (DESIGN §9.5).
        scope.launch {
            read.distinctUntilChanged { a, b -> a.history === b.history && a.autoFolders == b.autoFolders }.map { snap ->
                snap.history.mapNotNullTo(HashSet()) { c -> c.folder.takeIf { c.pinned } } to snap.autoFolders
            }.distinctUntilChanged().flowOn(Dispatchers.Default).collect { (inUse, rules) ->
                val filled = rules.mapTo(HashSet()) { it.folder }
                // One that comes into being through a rule is closed at first (DESIGN §11.4): there was nothing in it before.
                val new = foldersInUse?.let { filled - ruleFolders - it }.orEmpty()
                foldersInUse = inUse
                ruleFolders = filled
                if (new.isNotEmpty()) settings.update { s -> s.copy(closedFolders = s.closedFolders + new) }
                val present = inUse + filled
                if (!present.containsAll(settings.value.closedFolders)) settings.update { s -> s.copy(closedFolders = s.closedFolders intersect present) }
            }
        }
        // What the texts are is known before somebody filters by it (DESIGN §11.5).
        scope.launch { combine(history, processVisible) { clips, visible -> clips.takeIf { visible } }.conflate().collect { clips -> if (clips != null) ClipFacts.prepare(clips) } }
        scope.launch { engine.state.map { it.historyProgress }.distinctUntilChanged().collect(::onHistoryProgress) }
        scope.launch { engine.state.map { it.running && !it.paused && it.onlineCount > 0 }.distinctUntilChanged().collect { battery.setWanted(it) } }
        scope.launch { settings.state.collect { updateCaptureWanted() } }
        // The home-screen widget follows history and App lock (DESIGN §7.4).
        scope.launch {
            combine(read, settings.state.map { it.appLock }.distinctUntilChanged(), removals.hidden) { snap, locked, hidden ->
                RecentWidget.content(app, snap, locked, hidden.clips, System.currentTimeMillis())
            }.distinctUntilChanged().flowOn(Dispatchers.Default).collect { RecentWidget.update(app, it) }
        }
        // Wi-Fi ↔ mobile data, new addresses: redial at once and let the embedded node re-bind (PROTOCOL §4.5, §10.4).
        NetInfo.watch(app, onMetered = { engine.setMetered(it) }) {
            scope.launch {
                networkJob?.cancel()
                networkJob = launch {
                    delay(1_000)
                    val snap = engine.state.value
                    val info = if (snap.running && !snap.paused && snap.remoteEnabled) {
                        withContext(Dispatchers.IO) { NetInfo.json(app) }
                    } else null
                    discovery.networkChanged()
                    engine.networkChanged(info)
                }
            }
        }
        ProcessLifecycleOwner.get().lifecycle.addObserver(
            LifecycleEventObserver { _, event ->
                when (event) {
                    Lifecycle.Event.ON_START -> setProcessVisible(true)
                    Lifecycle.Event.ON_STOP -> setProcessVisible(false)
                    else -> Unit
                }
            },
        )
    }

    private data class DiscoveryState(
        val advert: Discovery.Advert?,
        val visible: Boolean,
        val missingPeer: Boolean,
    )

    private fun advert(snap: EngineSnapshot): Discovery.Advert? =
        if (!snap.running || snap.paused || snap.port <= 0) null
        else Discovery.Advert(snap.deviceName, snap.deviceId, Platform.ANDROID, snap.groupTag, snap.pairingMode, snap.port)

    // ---------------------------------------------------------------- lifecycle

    private fun setProcessVisible(visible: Boolean) {
        processVisible.value = visible
        if (visible) {
            localNetwork.look()
            resumeIfDue()
            receivedFiles.retry()
        }
        engine.setInteractive(visible)
        updateRunning()
    }

    private fun updateRunning() {
        updateCaptureWanted()
        if (processVisible.value || serviceRunning) {
            stopJob?.cancel()
            stopJob = null
            scope.launch(Dispatchers.IO) { engine.start() }
        } else if (stopJob == null) {
            stopJob = scope.launch {
                delay(20_000)
                withContext(Dispatchers.IO) { engine.stop() }
                stopJob = null
            }
        }
    }

    fun onServiceStarted() {
        serviceRunning = true
        resumeIfDue()
        updateRunning()
    }

    fun onServiceStopped() {
        serviceRunning = false
        updateRunning()
    }

    /** Starts or stops the foreground service to match "Stay connected in the background". */
    fun ensureService() {
        val s = settings.value
        val want = s.stayConnected && s.onboardingDone
        val intent = Intent(app, SyncService::class.java)
        if (want && !serviceRunning) {
            try { ContextCompat.startForegroundService(app, intent) } catch (e: Exception) { engine.log("cannot start service: ${e.message}") }
        } else if (!want && serviceRunning) {
            app.stopService(intent)
        }
    }

    fun setUiVisible(visible: Boolean, changingConfigurations: Boolean = false) {
        val wasVisible = uiVisible
        visibleActivities = (visibleActivities + if (visible) 1 else -1).coerceAtLeast(0)
        // App lock counts the time history was out of sight: the share sheet, the tile and "Send clipboard" open their
        // own screen and must not restart it, and a rotation is not leaving (DESIGN §7.3).
        if (uiVisible && !wasVisible) lock.onForeground()
        else if (!uiVisible && wasVisible && !changingConfigurations) lock.onBackground()
        updateCaptureWanted()
        updateImageReaders()
        if (visible) Notifications.cancelPairPrompt(app) else if (!uiVisible && !changingConfigurations) removals.finish()
        // The card in the app and the notification outside it show the same transfer.
        val shown = _incoming.value
        if (uiVisible) Notifications.cancelTransfer(app) else if (shown != null) Notifications.transfer(app, deviceName(shown.from), shown)
    }

    /** Images are looked into only while Nearclip is in front (DESIGN §8.6, §9.8). */
    private fun updateImageReaders() {
        val readsText = uiVisible && settings.value.searchImages
        val languages = OcrLanguage.chosen(app, settings.value)
        if (readsText && languages != settings.languagesRead) {
            // In other languages, images that had no text may have some (DESIGN §9.17).
            settings.languagesRead = languages
            engine.forgetEmptyImageTexts()
        }
        textReader.setActive(readsText)
        qrReader.setActive(uiVisible)
    }

    private suspend fun readText(image: Clip) {
        val languages = OcrLanguage.chosen(app, settings.value)
        // The same picture copied again says the same.
        val text = withContext(Dispatchers.Default) { engine.state.value.history.firstOrNull { it.sha == image.sha && it.imageText != null }?.imageText }
            ?: engine.blobFile(image).takeIf { it.isFile }?.let { Ocr.recognizeQuietly(app, it, languages) }?.let { Ocr.lines(it).joinToString("\n") }
            ?: return
        // Nothing found, and the user chose other languages meanwhile: it is read again in those.
        if (text.isNotEmpty() || languages == OcrLanguage.chosen(app, settings.value)) engine.storeImageText(text, image.id)
    }

    // ---------------------------------------------------------------- engine events

    private fun onEvent(e: EngineEvent) {
        when (e) {
            is EngineEvent.ClipAdded -> if (e.local) titleReader.onCopied(e.clip) else onIncoming(e)
            is EngineEvent.TakenBack -> tookBack(e.ids.toSet())
            is EngineEvent.HistoryReceived -> if (e.done) {
                historyDone = true
                onHistoryProgress(engine.state.value.historyProgress)
            }
            is EngineEvent.Transfer -> onTransfer(e.transfer)
            is EngineEvent.PairPrompt -> if (!uiVisible) Notifications.showPairPrompt(app, e.prompt)
            is EngineEvent.PairPromptDismissed -> Notifications.cancelPairPrompt(app)
            is EngineEvent.PairSas -> {
                val name = e.peerName.ifBlank { (pairing.value as? PairingUi.Joining)?.peerName ?: "" }
                _pairing.value = PairingUi.CodeConfirm(name, e.sas, e.confirmOffer, e.merge)
            }
            is EngineEvent.Paired -> {
                Notifications.cancelPairPrompt(app)
                pairAttempt = null
                // The offer to get the earlier history is about this group.
                if (e.joined) settings.update { it.copy(historyOfferClosed = false) }
                _pairing.value = PairingUi.Success(e.peerId, e.peerName, e.peerPlatform)
            }
            is EngineEvent.PairFailed -> {
                val cur = pairing.value
                if (cur is PairingUi.Joining || cur is PairingUi.CodeConfirm) {
                    val name = e.peerName ?: when (cur) {
                        is PairingUi.Joining -> cur.peerName
                        is PairingUi.CodeConfirm -> cur.peerName
                    }
                    if (e.reason == "cancelled") {
                        dismissPairing()
                    } else {
                        val scan = e.reason in setOf("no_ticket", "wrong_device", "self", "bad_uri")
                        val retry = !scan && pairAttempt != null &&
                            e.reason in setOf("busy", "timeout", "unreachable", "io", "group_changed")
                        val address = e.reason in setOf("unreachable", "io") && pairAttempt !is PairAttempt.Address
                        if (!retry) pairAttempt = null
                        _pairing.value = PairingUi.Failed(e.reason, name, retry, scan, address)
                    }
                }
            }
            is EngineEvent.Left -> if (e.reason == "removed") _messages.tryEmit(UiMessage.Removed)
            is EngineEvent.OpenRequest -> onOpenRequest(e)
            is EngineEvent.TailnetChanged -> if (e.status.isRunning || e.status.state == "off") _tailnetSigningIn.value = false
            else -> Unit
        }
    }

    private fun onIncoming(e: EngineEvent.ClipAdded) {
        if (e.clip.isCode) {
            offerCode(e.clip, e.live)
            return
        }
        val wasShown = transfers.containsKey(e.clip.id) && endTransfer(e.clip.id)
        val copied = applyIncoming(e)
        if (wasShown && !uiVisible) notifyArrived(e.clip, copied)
        updateIncoming()
    }

    /**
     * A verification code from another device (PROTOCOL §6.7): offered with "Copy it?" — a snackbar in the app, a
     * notification outside it — and never copied on its own. One that arrives later (catch-up) is offered while it
     * can still be used.
     */
    private fun offerCode(clip: Clip, live: Boolean) {
        if (settings.value.paused || clip.isExpired(System.currentTimeMillis()) || clip.src == engine.state.value.deviceId) return
        if (!live && System.currentTimeMillis() - clip.ts > CODE_OFFER_MS) return
        val code = clip.text ?: return
        if (!offeredCodes.add(clip.id) || holds(clip)) return
        val name = sourceName(clip)
        // While Nearclip is locked the code shows nowhere in the app; the notification hides it (DESIGN §7.3).
        if (uiVisible && !lock.locked.value) _messages.tryEmit(UiMessage.CodeArrived(clip.id, name, code, clip.ts + CODE_OFFER_MS))
        else Notifications.code(app, clip.id, name, code, clip.ts + CODE_OFFER_MS, hidden = lock.hidesContents())
    }

    /** Returns when the history has been read from the disk, which takes a moment after the start of the app. */
    private suspend fun awaitReading() {
        engine.state.first { !it.isReading }
    }

    /** "Copy" on a code offer: to this phone's clipboard only. */
    suspend fun copyCode(id: String): Boolean {
        Notifications.cancelCode(app)
        awaitReading()
        val clip = engine.clip(id) ?: return false
        if (clip.isExpired(System.currentTimeMillis())) return false
        return holds(clip) || applyToClipboard(clip, announce = false)
    }

    /** Turns the progress notification into "Copied from …" right away; the thumbnail follows once it is decoded. */
    private fun notifyArrived(clip: Clip, copied: Boolean) {
        val name = sourceName(clip)
        if (lock.hidesContents()) {
            // No title of the clip, no thumbnail while locked (DESIGN §7.3).
            Notifications.transferDone(app, clip.id, app.getString(R.string.app_lock_new_item, name), null, null)
            return
        }
        val title = app.getString(if (copied) R.string.copied_from else R.string.image_from, name)
        val text = if (copied) imageLine(clip) else app.getString(R.string.saved_to_history)
        Notifications.transferDone(app, clip.id, title, text, null)
        scope.launch {
            val thumb = withContext(Dispatchers.IO) { ImageTools.thumbnail(clip.id, 256) { engine.image(clip) } } ?: return@launch
            if (Notifications.transferDoneFor == clip.id && !uiVisible) Notifications.transferDone(app, clip.id, title, text, thumb)
        }
    }

    /** Applies a clip from another device to the clipboard when the settings say so; true when it was copied. */
    private fun applyIncoming(e: EngineEvent.ClipAdded): Boolean {
        val s = settings.value
        if (s.paused) return false
        // Already on the clipboard (copied here too, or put back by another sync app): not written again, no message.
        if (e.apply && s.autoApply) return holds(e.clip) || applyToClipboard(e.clip, announce = true)
        // "Copy the newest clip when Nearclip opens": catch-up that arrives right after opening counts too.
        if (!e.live && s.copyNewestOnOpen && System.currentTimeMillis() < openWindowUntil) {
            val snap = engine.state.value
            val clip = e.clip
            // A snippet is never written to another device's clipboard (PROTOCOL §12.4).
            if (clip.src == snap.deviceId || clip.localOnly || clip.snippet) return false
            if (System.currentTimeMillis() - clip.orderingTs > NEWEST_WINDOW_MS) return false
            if (clip.orderingTs <= maxOf(settings.lastAppliedTs, newestLocalTs(snap), openSentStamp)) return false
            return holds(clip) || applyToClipboard(clip, announce = true)
        }
        return false
    }

    private fun imageLine(c: Clip): String {
        val w = c.w ?: 0
        val h = c.h ?: 0
        return if (w > 0 && h > 0) app.getString(R.string.image_title_size, w, h) else app.getString(R.string.image_title)
    }

    // ---------------------------------------------------------------- images on their way (PROTOCOL §6.6)

    private fun onTransfer(t: IncomingTransfer) {
        if (!settings.value.syncImages) return
        if (t.state == IncomingTransfer.State.FAILED) {
            val wasShown = endTransfer(t.id)
            if (wasShown && t.reason != "cancelled") {
                val name = deviceName(t.from)
                if (uiVisible) _messages.tryEmit(UiMessage.TransferFailed(name))
                else Notifications.transferFailed(app, name)
            }
            updateIncoming()
            return
        }
        val isNew = !transfers.containsKey(t.id)
        transfers[t.id] = t
        if (!isNew) {
            updateIncoming()
            return
        }
        scope.launch {
            delay(300)
            if (transfers.containsKey(t.id)) {
                visibleTransfers.add(t.id)
                updateIncoming()
            }
        }
    }

    /** Forgets a transfer; returns whether it was the one shown. */
    private fun endTransfer(id: String): Boolean {
        val wasShown = _incoming.value?.id == id
        transfers.remove(id)
        visibleTransfers.remove(id)
        return wasShown
    }

    private fun updateIncoming() {
        val next = transfers.keys.lastOrNull { it in visibleTransfers }?.let { transfers[it] }
        val before = _incoming.value
        if (next == before) return
        _incoming.value = next
        if (uiVisible) return
        if (next != null) Notifications.transfer(app, deviceName(next.from), next)
        else if (before != null && transfers.isEmpty()) Notifications.cancelTransferProgress(app)
    }

    private fun deviceName(id: String): String =
        engine.state.value.members.firstOrNull { it.id == id }?.name?.takeIf { it.isNotBlank() } ?: app.getString(R.string.unknown_device)

    private fun newestLocalTs(snap: EngineSnapshot): Long =
        snap.history.firstOrNull { it.src == snap.deviceId && !it.isCode }?.orderingTs ?: 0L

    // ---------------------------------------------------------------- clipboard

    fun sourceName(clip: Clip, snap: EngineSnapshot = engine.state.value): String =
        if (clip.src == snap.deviceId) thisDeviceLabel()
        else snap.members.firstOrNull { it.id == clip.src }?.name ?: clip.sourceName ?: app.getString(R.string.unknown_device)

    fun thisDeviceLabel(): String = app.getString(if (DeviceInfo.isTablet(app)) R.string.this_tablet else R.string.this_phone)

    /** What the member [device] is called here. */
    fun nameOf(device: String): String = if (device == engine.deviceId) thisDeviceLabel() else deviceName(device)

    /**
     * A snippet as it is copied, dragged or sent: with its placeholders filled in (DESIGN §8.5). Other clips stay as they are.
     */
    fun filled(clip: Clip): Clip {
        val text = clip.text ?: return clip
        if (!clip.snippet || !TextTools.hasPlaceholder(text)) return clip
        return clip.copy(body = ClipText(TextTools.fill(text, Format.placeholders(app, engine.newestText()))))
    }

    /**
     * Writes a clip to the system clipboard (marked as ours, so it is never sent back). [announce]: it came from another device.
     * [plain]: without its HTML. [filled]: a snippet's text as it was filled in before.
     */
    fun applyToClipboard(clip: Clip, announce: Boolean, plain: Boolean = false, filled: String? = null): Boolean {
        if (clip.isExpired(System.currentTimeMillis())) return false
        val before = if (announce) certainlyHeld() else null
        val text = if (clip.isText) filled ?: filled(clip).text else null
        val ok = when {
            // Codes and sensitive text are marked sensitive for Android's clipboard preview; HTML goes along (§12.5).
            text != null -> clipboard.writeText(text, clip.id, clip.isCode || clip.isSensitive, if (plain) null else engine.formats(clip).html)
            clip.isImage -> clipboard.writeImage(engine.blobFile(clip), clip.id)
            else -> false
        }
        if (!ok) return false
        if (announce && !clip.isCode) {
            settings.lastAppliedTs = maxOf(settings.lastAppliedTs, clip.orderingTs)
        } else {
            settings.lastAppliedTs = System.currentTimeMillis()
            engine.noteClipboardWritten()
        }
        val stamp = clipboard.stamp()
        stamp?.let { settings.lastClipboardStamp = it }
        remember(if (text != null) ContentKey.text(text) else ContentKey.of(clip), stamp, clip.id, text?.takeIf { it != clip.text })
        if (before != null) offerUndo(before, clip)
        if (clip.isCode) sweeper.plan(Secret(clip.id, stamp, clip.ts + CODE_OFFER_MS, isCode = true))
        else if (clip.isSensitive) planSweep(clip.id, stamp)
        if (announce && uiVisible) _messages.tryEmit(UiMessage.CopiedFrom(sourceName(clip), undo = _replaced.value != null))
        return true
    }

    /** New content on the clipboard. It ends the offer to put back an earlier copy (DESIGN §8.3). */
    private fun remember(key: String?, stamp: Long?, clip: String? = null, filled: String? = null) {
        held.value = Held(key, stamp, clip, filled)
        _replaced.value = null
        sweeper.forget()
    }

    /** What was read from the clipboard under [key] is this clip in the history. */
    private fun rememberClip(key: String?, clip: Clip?) {
        val known = held.updateAndGet { if (key != null && it.key == key) it.copy(clip = clip?.id) else it }
        // Copied on this phone: the time runs since then (PROTOCOL §14.8).
        if (key != null && known.key == key && clip?.isSensitive == true) planSweep(null, known.stamp, known.stamp)
    }

    /** Sensitive text is on the clipboard since [since] and has to go after 3 minutes (PROTOCOL §14.8). */
    private fun planSweep(mark: String?, stamp: Long?, since: Long? = null) =
        sweeper.plan(Secret(mark, stamp, (since ?: System.currentTimeMillis()) + ClipboardSweeper.SENSITIVE_MS, isCode = false))

    /** Nearclip took a code or sensitive text off the clipboard. */
    private fun onClipboardCleared() {
        remember(null, null)
        clipboard.stamp()?.let { settings.lastClipboardStamp = it }
    }

    /** A window of Nearclip got the focus, and with it the clipboard. */
    fun onFocus() = sweeper.look()

    /**
     * Whether the clipboard holds [clip] already. Android hides the clipboard from apps in the background, so without a
     * timestamp to check, what Nearclip knows counts for a minute.
     */
    private fun holds(clip: Clip): Boolean {
        val key = ContentKey.of(clip) ?: return false
        val known = held.value
        if (key != known.key) return false
        val stamp = clipboard.stamp()
        return if (stamp != null && known.stamp != null) stamp == known.stamp else System.currentTimeMillis() - known.at < 60_000
    }

    /**
     * The clip on the clipboard, when that is certain (DESIGN §8.3): with the focus, Nearclip's own mark or the timestamp tells;
     * without it, only instant capture notices every copy.
     */
    private fun certainlyHeld(): Held? {
        val known = held.value
        val mark = clipboard.mark()
        return when {
            mark == null -> known.takeIf { copiesSeen == copiesHeard && capture.status.value.let { it.listening && known.at >= it.since } }
            known.clip == mark || known.stamp != null && known.stamp == clipboard.stamp() -> known
            else -> Held(null, null, mark)
        }?.takeIf { !it.clip.isNullOrEmpty() }
    }

    private fun offerUndo(before: Held, clip: Clip) {
        val earlier = before.clip?.let(engine::clip) ?: return
        if (earlier.isExpired(System.currentTimeMillis()) || ContentKey.of(earlier) == ContentKey.of(clip)) return
        val offer = Replaced(earlier.id, before.filled, clip.id, sourceName(clip))
        _replaced.value = offer
        replacedJob?.cancel()
        replacedJob = scope.launch {
            delay(UNDO_MS)
            _replaced.compareAndSet(offer, null)
        }
    }

    /** "Undo": puts the earlier copy back on this phone's clipboard, with its formats. It is not sent again. */
    fun undoReplaced() {
        val offer = _replaced.value ?: return
        _replaced.value = null
        // Something else was copied since, in another window for example.
        if (clipboard.mark().let { it != null && it != offer.clip }) return
        val clip = engine.clip(offer.earlier) ?: return
        if (applyToClipboard(clip, announce = false, filled = offer.filled)) _messages.tryEmit(UiMessage.Restored)
    }

    // ---------------------------------------------------------------- taking back (DESIGN §11.11, PROTOCOL §16.8)

    /** Those of an item's copies that can be taken back: the ones from the last hour. */
    fun recentCopies(ids: Collection<String>): List<String> {
        val since = System.currentTimeMillis() - 60 * 60_000L
        return ids.filter { id -> engine.clip(id)?.let { it.orderingTs > since } == true }
    }

    /** Takes these copies back at once: from every device, and from every clipboard that still holds one. */
    fun takeBack(ids: Collection<String>) {
        if (ids.isEmpty()) return
        if (_justSent.value in ids) noteSent(null)
        engine.delete(ids, back = true)
        val message = UiMessage.TakenBack(engine.state.value.otherMembers.filter { GroupRules.isOlder(it.app, "1.9.0") }.map { it.name })
        if (uiVisible) _messages.tryEmit(message) else Toast.makeText(app, Actions.takenBack(app, message), Toast.LENGTH_LONG).show()
    }

    /** For a minute after something was sent in the background: whoever wants it back has to find the notification first. */
    private fun noteSent(id: String?) {
        scope.launch {
            justSentJob?.cancel()
            _justSent.value = id
            justSentJob = scope.launch {
                delay(60_000)
                _justSent.value = null
            }
        }
    }

    /**
     * These were taken back, here or on another device, also when the history does not have them any more. When the clipboard still holds one, what was there before
     * comes back if that is known (DESIGN §8.3), and otherwise nothing stays there. Nearclip has to see that nothing was copied since, as with codes (PROTOCOL §14.8).
     */
    private fun tookBack(ids: Set<String>) {
        val known = held.value
        val certain = certainlyHeld()
        if (certain == null && clipboard.mark() == null) {
            // Android hides the clipboard now. After a restart it is not known what was put there, but Nearclip's own mark will tell.
            val mark = known.clip ?: ids.first()
            if (mark in ids) sweeper.plan(Secret(mark, known.stamp.takeIf { known.clip != null }, System.currentTimeMillis(), isCode = false, isBack = true))
            return
        }
        if (certain?.clip !in ids) return
        val offer = _replaced.value?.takeIf { it.clip == certain?.clip }
        val earlier = offer?.earlier?.let(engine::clip)
        if (earlier != null && applyToClipboard(earlier, announce = false, filled = offer.filled)) return
        clipboard.clear()
        onClipboardCleared()
    }

    // ---------------------------------------------------------------- the history of the others (DESIGN §11.3, PROTOCOL §16.3)

    /** Everything the other devices still have from before this one was added. */
    fun getWholeHistory() {
        historyWanted = true
        // The answer takes a moment, and nobody should wonder about the tap until then.
        if (_historyProgress.value == null) _historyProgress.value = HistoryProgress(0, 0)
        scope.launch {
            if (withContext(Dispatchers.IO) { engine.getWholeHistory() }) return@launch
            historyWanted = false
            _historyProgress.value = null
            _messages.tryEmit(UiMessage.NoHistory(isOld = engine.state.value.onlineCount > 0))
        }
    }

    private var historySince = 0L

    /** Most of the time a device only missed a few items, and they are here before anybody could read about it. */
    private fun onHistoryProgress(progress: HistoryProgress?) {
        val now = SystemClock.elapsedRealtime()
        historyHereJob?.cancel()
        if (progress != null) {
            if (historySince == 0L) historySince = now
            if (!historyWanted && now - historySince < 1_000) return
            _historyHere.value = false
            _historyProgress.value = progress
            return
        }
        historySince = 0
        // The next device can have more.
        historyHereJob = scope.launch {
            delay(700)
            val isHere = historyDone && (historyWanted || _historyProgress.value != null)
            if (isHere) {
                historyWanted = false
                historyDone = false
                _historyHere.value = true
            }
            // The user still waits for the first answer otherwise.
            if (!historyWanted) _historyProgress.value = null
            if (!isHere) return@launch
            delay(5_000)
            _historyHere.value = false
        }
    }

    /** Called when MainActivity gains focus after coming to the foreground (DESIGN §4.3 / §4.6 mobile settings). */
    fun onAppOpened() {
        openWindowUntil = System.currentTimeMillis() + 15_000
        if (_replaced.value.let { it != null && it.clip != clipboard.mark() }) _replaced.value = null
        // Whether something new was copied can only be told with the history.
        if (engine.state.value.isReading) scope.launch { awaitReading(); compareClipboard() } else compareClipboard()
    }

    private fun compareClipboard() {
        val s = settings.value
        if (!s.onboardingDone || s.paused) return
        val snap = engine.state.value
        val stamp = clipboard.stamp() ?: 0L
        val changed = stamp != 0L && stamp != settings.lastClipboardStamp
        val local = if (changed && s.sendOnOpen) clipboard.read() else null
        if (changed) settings.lastClipboardStamp = stamp
        val now = System.currentTimeMillis()
        val remote = snap.history.firstOrNull { it.groupId == snap.groupId && !it.localOnly && it.src != snap.deviceId && !it.snippet }
            ?.takeIf { now - it.orderingTs <= NEWEST_WINDOW_MS && it.orderingTs > maxOf(settings.lastAppliedTs, newestLocalTs(snap)) }
        if (local != null && !local.ours && !local.sensitive && (remote == null || stamp >= remote.receivedAt)) {
            openSentStamp = maxOf(stamp, now)
            scope.launch {
                val outcome = send(local)
                if (outcome is SendOutcome.Sent) _messages.tryEmit(UiMessage.Send(outcome))
            }
        } else if (remote != null && remote.isCode) {
            // A code is offered, not copied (it may have come while Nearclip was closed).
            offerCode(remote, live = false)
        } else if (remote != null && s.copyNewestOnOpen) {
            applyToClipboard(remote, announce = true)
        }
    }

    /** "Send clipboard": reads the clipboard (caller must have window focus) and sends it. */
    suspend fun sendFromClipboard(): SendOutcome {
        if (settings.value.paused) return SendOutcome.Paused
        val content = clipboard.read() ?: return SendOutcome.Empty
        settings.lastClipboardStamp = content.stamp
        if (content.sensitive) return SendOutcome.Sensitive
        if (content.ours) return SendOutcome.AlreadySynced
        return send(content, requestReceipt = true)
    }

    /** Sends what was read from the clipboard, unless it is what Nearclip knows the clipboard held already. */
    suspend fun send(content: ClipboardBridge.Content, requestReceipt: Boolean = false): SendOutcome = when (content) {
        is ClipboardBridge.Text -> {
            val key = ContentKey.text(content.text)
            if (stillHeld(key, content.stamp)) SendOutcome.AlreadySynced
            else sendText(content.text, requestReceipt, content.html, heldKey = key)
        }
        is ClipboardBridge.Image -> sendImage(content.uri, clipboardStamp = content.stamp, requestReceipt = requestReceipt)
    }

    /** Whether the clipboard held this already; if not, it is remembered now. */
    private fun stillHeld(key: String, stamp: Long): Boolean {
        val again = key == held.value.key
        if (again) {
            held.update { it.copy(stamp = stamp, at = System.currentTimeMillis()) }
            sweeper.copiedAgain(stamp)
        } else {
            remember(key, stamp)
        }
        return again
    }

    // ---------------------------------------------------------------- instant capture

    /** Something was copied somewhere on the phone while instant capture listens. */
    private fun onClipboardChanged() {
        copiesHeard++
        captureWait?.cancel()
        captureWait = scope.launch {
            delay(150) // some apps set a clip twice in a row
            scope.launch {
                val heard = copiesHeard
                captureCopy()
                if (heard == copiesHeard) copiesSeen = heard
            }
        }
    }

    /** Sends new text from the clipboard right away; photos and files are left to sharing or opening Nearclip. */
    private suspend fun captureCopy() {
        val s = settings.value
        if (!s.instantCapture || s.paused || !s.onboardingDone || !(serviceRunning || uiVisible)) return
        val change = capture.read(settings.lastClipboardStamp) ?: return
        if (change == InstantCapture.Change.Hidden) {
            held.update { it.copy(clip = null) }
            return
        }
        val current = settings.value
        if (!current.instantCapture || current.paused || !(serviceRunning || uiVisible)) return
        // Opening Nearclip may have sent it meanwhile: onAppOpened updates the stamp on this (main) thread.
        if (change.stamp == settings.lastClipboardStamp) return
        when (change) {
            is InstantCapture.Change.Copied -> {
                settings.lastClipboardStamp = change.stamp
                send(ClipboardBridge.Text(change.text, change.stamp, ours = false, sensitive = false, html = change.html))
            }
            is InstantCapture.Change.Skipped -> {
                settings.lastClipboardStamp = change.stamp
                // Nearclip's own clip: still what it wrote, now with its timestamp. A sensitive one: not known.
                if (change.ours) held.update { it.copy(stamp = change.stamp) } else remember(null, change.stamp)
            }
            is InstantCapture.Change.NotText -> remember(null, change.stamp)
            InstantCapture.Change.Hidden -> Unit
        }
    }

    /** Turning it on also keeps Nearclip connected in the background, which it needs. */
    fun setInstantCapture(on: Boolean) {
        settings.update { it.copy(instantCapture = on, stayConnected = it.stayConnected || on) }
        updateCaptureWanted()
        ensureService()
    }

    private fun updateCaptureWanted() {
        val s = settings.value
        capture.setWanted(s.instantCapture && !s.paused && s.onboardingDone && (serviceRunning || uiVisible))
    }

    /** Asks Shizuku to allow Nearclip; the feature turns on when it does. */
    fun allowInstantCapture() {
        enableWhenAllowed = true
        capture.requestPermission()
    }

    private fun onCapturePermission(granted: Boolean) {
        if (granted && enableWhenAllowed) setInstantCapture(true)
        enableWhenAllowed = false
        codes.onShizukuPermission(granted)
    }

    /** The link without its tracking parameters, when "Remove tracking from links" is on and there are any (PROTOCOL §13.7). */
    private fun cleaned(text: String): String? = if (settings.value.cleanLinks) TextTools.cleanLink(text) else null

    /**
     * [html]: the same text as HTML from the clipboard or the share sheet (PROTOCOL §12.5). [heldKey]: the text is what the
     * clipboard holds, remembered under this key.
     */
    suspend fun sendText(original: String, requestReceipt: Boolean = false, html: String? = null, heldKey: String? = null): SendOutcome = withContext(Dispatchers.IO) {
        val clean = cleaned(original)
        val text = clean ?: original
        if (text.isBlank()) return@withContext SendOutcome.Empty
        if (settings.value.paused) return@withContext SendOutcome.Paused
        engine.start()
        val snap = engine.state.value
        val newest = snap.history.firstOrNull { it.groupId == snap.groupId }
        // The newest clip already: it is on the other devices (DESIGN §4.3).
        if (newest != null && newest.isText && System.currentTimeMillis() - newest.receivedAt < NEWEST_WINDOW_MS &&
            ContentKey.of(newest) == ContentKey.text(text)
        ) {
            rememberClip(heldKey, newest)
            return@withContext SendOutcome.AlreadySynced
        }
        awaitPeers()
        // The HTML still has the original link.
        val result = engine.sendText(text, requestReceipt = requestReceipt, html = if (clean == null) html else null, detectSensitive = settings.value.detectSensitive)
        rememberClip(heldKey, result.clip)
        if (!uiVisible) noteSent(result.clip?.id)
        outcome(result)
    }

    /**
     * A verification code found in a message (CodeForwarding): to the other devices, which offer to copy it. The engine
     * runs for it even when nothing else needs it, and stops again later (see updateRunning).
     */
    suspend fun sendCode(code: String): SendOutcome {
        if (settings.value.paused) return SendOutcome.Paused
        if (engine.state.value.otherMembers.isEmpty()) return SendOutcome.Sent(0, 0)
        stopJob?.cancel()
        stopJob = null
        val result = withContext(Dispatchers.IO) {
            engine.start()
            awaitPeers()
            outcome(engine.sendText(code, otp = true))
        }
        updateRunning()
        return result
    }

    fun setForwardCodes(on: Boolean) {
        settings.update { it.copy(forwardCodes = on, codesHidden = it.codesHidden && on) }
        codes.refresh()
    }

    /** [clipboardStamp]: the image was read from the clipboard (then the clipboard is known to hold it). */
    suspend fun sendImage(uri: Uri, clipboardStamp: Long? = null, requestReceipt: Boolean = false): SendOutcome = withContext(Dispatchers.IO) {
        if (settings.value.paused) return@withContext SendOutcome.Paused
        if (!settings.value.syncImages) return@withContext SendOutcome.ImagesOff
        engine.start()
        if (imageSize(uri) > NearclipEngine.AUTOMATIC_TRANSFER_LIMIT) {
            val snap = engine.state.value
            val peers = snap.otherMembers.filter { engine.policyFor(it.id).send && engine.policyFor(it.id).images }.map { it.id }
            return@withContext queueOriginalImage(uri, peers)
        }
        // The other devices show "Receiving…" while the image is read and encoded (PROTOCOL §6.6).
        val announced = if (engine.state.value.onlineCount > 0) engine.announceImage() else null
        val img = ImageTools.prepare(app, uri)
        if (img == null) {
            announced?.let { engine.cancelImage(it) }
            return@withContext SendOutcome.Unreadable
        }
        // Compared without its location, as it is in the history (PROTOCOL §13.5); otherwise the same photo would go twice.
        val bytes = if (settings.value.removePhotoLocation) ImageLocation.remove(img.bytes) else img.bytes
        val file = ContentKey.file(bytes)
        val again = clipboardStamp != null && stillHeld(file, clipboardStamp)
        // What the clipboard held already, or the newest clip: it is on the other devices (DESIGN §4.3).
        val snap = engine.state.value
        val newest = snap.history.firstOrNull { it.groupId == snap.groupId }
        if (again || newest != null && newest.isImage && System.currentTimeMillis() - newest.receivedAt < NEWEST_WINDOW_MS &&
            ContentKey.of(newest) == file
        ) {
            announced?.let { engine.cancelImage(it) }
            if (!again) rememberClip(file, newest)
            return@withContext SendOutcome.AlreadySynced
        }
        if (bytes.size > NearclipEngine.AUTOMATIC_TRANSFER_LIMIT) {
            announced?.let { engine.cancelImage(it) }
            val recipients = snap.otherMembers.filter { engine.policyFor(it.id).send && engine.policyFor(it.id).images }
            val name = if (img.mime == "image/jpeg") "Nearclip.jpg" else "Nearclip.png"
            val queued = recipients.count { peer ->
                runCatching { bytes.inputStream().use { engine.queueFile(it, name, peer.id, image = true) } }.isSuccess
            }
            return@withContext if (queued > 0) SendOutcome.FileQueued else SendOutcome.Failed
        }
        awaitPeers()
        val result = engine.sendImage(bytes, img.mime, img.width, img.height, id = announced, requestReceipt = requestReceipt)
        if (clipboardStamp != null) rememberClip(file, result.clip)
        if (!uiVisible) noteSent(result.clip?.id)
        outcome(result)
    }

    suspend fun sendToDevice(clip: Clip?, peer: String): SendOutcome = withContext(Dispatchers.IO) {
        if (settings.value.paused) return@withContext SendOutcome.Paused
        engine.start()
        val content = if (clip == null) clipboard.read() else null
        if (content?.sensitive == true || clip?.isCode == true) return@withContext SendOutcome.Sensitive
        val copied = content as? ClipboardBridge.Text
        val clean = copied?.let { cleaned(it.text) }
        val text = clip?.let { filled(it).text } ?: clean ?: copied?.text
        if (text != null) {
            val html = clip?.let { engine.formats(it).html } ?: copied?.html.takeIf { clean == null }
            return@withContext outcome(engine.sendText(text, recipient = peer, requestReceipt = true, html = html, detectSensitive = settings.value.detectSensitive))
        }
        if (clip?.isImage != true && content !is ClipboardBridge.Image) return@withContext SendOutcome.Empty
        if (!settings.value.syncImages || !engine.policyFor(peer).images) return@withContext SendOutcome.ImagesOff
        if (clip == null && content is ClipboardBridge.Image && imageSize(content.uri) > NearclipEngine.AUTOMATIC_TRANSFER_LIMIT) {
            return@withContext queueOriginalImage(content.uri, listOf(peer))
        }
        runCatching {
            val img = if (clip?.isImage == true) {
                ImageTools.Prepared(checkNotNull(engine.image(clip)), clip.mime ?: "image/png", clip.w ?: 0, clip.h ?: 0)
            } else {
                ImageTools.prepare(app, (content as ClipboardBridge.Image).uri) ?: return@withContext SendOutcome.Unreadable
            }
            if (img.bytes.size > NearclipEngine.AUTOMATIC_TRANSFER_LIMIT) {
                val name = if (img.mime == "image/jpeg") "Nearclip.jpg" else "Nearclip.png"
                img.bytes.inputStream().use { engine.queueFile(it, name, peer, image = true) }
                SendOutcome.FileQueued
            } else outcome(engine.sendImage(img.bytes, img.mime, img.width, img.height, recipient = peer, requestReceipt = true))
        }.getOrDefault(SendOutcome.Failed)
    }

    private fun imageSize(uri: Uri): Long = runCatching {
        app.contentResolver.query(uri, arrayOf(OpenableColumns.SIZE), null, null, null)?.use {
            if (it.moveToFirst() && !it.isNull(0)) it.getLong(0) else 0L
        } ?: 0L
    }.getOrDefault(0L)

    private fun queueOriginalImage(uri: Uri, peers: List<String>): SendOutcome {
        val name = runCatching {
            app.contentResolver.query(uri, arrayOf(OpenableColumns.DISPLAY_NAME), null, null, null)?.use {
                if (it.moveToFirst()) it.getString(0) else null
            }
        }.getOrNull() ?: "Nearclip-image"
        val count = peers.count { peer ->
            runCatching {
                checkNotNull(app.contentResolver.openInputStream(uri)).use { engine.queueFile(it, name, peer, image = true) }
            }.isSuccess
        }
        return if (count > 0) SendOutcome.FileQueued else SendOutcome.Failed
    }

    private suspend fun awaitPeers() {
        val snap = engine.state.value
        if (snap.onlineCount == 0 && snap.otherMembers.isNotEmpty() && !snap.paused) {
            withTimeoutOrNull(2_500) { engine.state.first { it.onlineCount > 0 } }
        }
    }

    private fun outcome(r: SendResult): SendOutcome = when {
        r.paused -> SendOutcome.Paused
        r.tooLarge -> SendOutcome.TooLarge
        r.clip == null -> SendOutcome.Failed
        else -> SendOutcome.Sent(r.peers, engine.state.value.otherMembers.size, r.clip?.id)
    }

    // ---------------------------------------------------------------- history actions

    /** Pins or unpins a history row: every copy of its content (DESIGN §4.4). */
    fun setPinned(ids: Collection<String>, pinned: Boolean) {
        for (id in ids) engine.setPinned(id, pinned)
    }

    /** 5 s to undo a deletion (DESIGN §9.9), or as long as the user needs according to Android's accessibility settings. */
    private fun removalWaitMs(): Long {
        val wait = Removals.WAIT_MS
        if (Build.VERSION.SDK_INT < 29) return wait
        val content = AccessibilityManager.FLAG_CONTENT_TEXT or AccessibilityManager.FLAG_CONTENT_CONTROLS
        return app.getSystemService(AccessibilityManager::class.java)?.getRecommendedTimeoutMillis(wait.toInt(), content)?.toLong() ?: wait
    }

    /** Deletes on every device, and returns when the history shows it. */
    private suspend fun makeFinal(removal: Removal) {
        when (removal) {
            is Removal.Items -> {
                engine.delete(removal.ids)
                awaitHistory { removal.ids.none { engine.clip(it) != null } }
            }
            is Removal.Folder -> {
                val ids = clipsIn(removal.name)
                putInFolder(ids, "")
                awaitHistory { clips -> clips.none { it.folder == removal.name && it.id in ids } }
            }
        }
    }

    private suspend fun awaitHistory(isDone: (List<Clip>) -> Boolean) {
        withTimeoutOrNull(3_000) { engine.state.first { isDone(it.history) } }
    }

    // ---------------------------------------------------------------- folders (DESIGN §9.5)

    /** Every clip that carries the name, also one that is not pinned now and would return to the folder (PROTOCOL §14.3). */
    private fun clipsIn(folder: String): Set<String> = engine.state.value.history.filter { it.folder == folder }.map { it.id }.toSet()

    /** Puts clips into a folder, or out of theirs with an empty name, on every device. */
    private fun putInFolder(ids: Collection<String>, name: String) {
        if (ids.isNotEmpty()) engine.setFolder(ids, name)
    }

    /** "Move to folder": what is not pinned yet is pinned. */
    fun moveToFolder(ids: Collection<String>, name: String) {
        // A folder that was just deleted would take these items along.
        removals.finish()
        setPinned(ids, true)
        putInFolder(ids, name)
    }

    fun renameFolder(from: String, to: String) {
        removals.finish()
        settings.update { if (from in it.closedFolders) it.copy(closedFolders = it.closedFolders - from + to) else it }
        putInFolder(clipsIn(from), to)
    }

    /** Folds a folder up or open, on this device only. */
    fun setFolderClosed(name: String, closed: Boolean) =
        settings.update { it.copy(closedFolders = if (closed) it.closedFolders + name else it.closedFolders - name) }

    /** Sets a rule for a folder (DESIGN §11.4), and with [sorts] puts what is here already into it. */
    fun saveRule(rule: AutoFolder, sorts: Boolean) {
        scope.launch(Dispatchers.Default) {
            engine.setAutoFolder(rule)
            if (sorts) engine.sortHistory(rule.id, ClipFacts::kinds)
        }
    }

    fun saveImage(clip: Clip) {
        scope.launch {
            val ok = withContext(Dispatchers.IO) {
                val ext = if (clip.mime == "image/jpeg") "jpg" else "png"
                ImageTools.saveToGallery(app, engine.blobFile(clip), clip.mime ?: "image/png", "Nearclip-" + clip.id.take(8) + "." + ext)
            }
            _messages.tryEmit(UiMessage.ImageSaved(ok))
        }
    }

    // ---------------------------------------------------------------- 1.4 history (DESIGN §7.1)

    /**
     * Saves a snippet in a folder, "" for none, and with its keywords (PROTOCOL §12.4, §14.3, §15.2); editing one saves the new text and
     * deletes the old one everywhere.
     */
    suspend fun saveSnippet(text: String, editing: String? = null, folder: String = "", keywords: List<String> = emptyList()): Boolean = withContext(Dispatchers.IO) {
        val trimmed = text.trim()
        if (trimmed.isEmpty()) return@withContext false
        engine.start()
        val saved = (if (editing != null) engine.editSnippet(editing, trimmed) else engine.saveSnippet(trimmed)).clip
        if (saved != null && saved.folder != folder) putInFolder(listOf(saved.id), folder)
        if (saved != null && saved.keywords != keywords) engine.setKeywords(listOf(saved.id), keywords)
        saved != null
    }

    /**
     * "Copy text" on an image item: recognizes the text on this device and copies it here only. Returns the number of
     * lines copied, 0 when there was no text, or null when the image could not be read.
     */
    suspend fun copyText(clip: Clip): Int? {
        val file = withContext(Dispatchers.IO) { engine.blobFile(clip).takeIf { it.isFile } } ?: return null
        val text = Ocr.recognize(app, file, OcrLanguage.chosen(app, settings.value)) ?: return null
        val lines = Ocr.lines(text)
        if (lines.isEmpty()) return 0
        return if (copyMade(lines.joinToString("\n"), clip)) lines.size else null
    }

    /**
     * Copies something made from an item on this device only: recognized text, what a QR code says, a clean link, a color in another
     * format. Marked as Nearclip's own write, so it is not sent to the other devices, but not as the item, which says something else.
     */
    fun copyMade(text: String, clip: Clip): Boolean {
        val mark = "made-" + clip.id
        val sensitive = settings.value.detectSensitive && SensitiveText.detect(text) != null
        if (!clipboard.writeText(text, mark, sensitive)) return false
        val stamp = clipboard.stamp()
        settings.lastClipboardStamp = stamp ?: settings.lastClipboardStamp
        settings.lastAppliedTs = System.currentTimeMillis()
        engine.noteClipboardWritten()
        remember(null, stamp)
        if (sensitive) planSweep(mark, stamp)
        return true
    }

    // ---------------------------------------------------------------- 1.6 (DESIGN §8)

    /**
     * "Copy together" (DESIGN §8.2): the texts, one per line in the order they were selected, on this clipboard and as a new copy
     * in the history, so the other devices get it too.
     */
    fun copyTogether(clips: List<Clip>) {
        val texts = clips.mapNotNull { filled(it).text }
        if (texts.isEmpty() || !copyAsNew(texts.joinToString("\n"), "together", sensitive = clips.any { it.isSensitive })) return
        _messages.tryEmit(UiMessage.CopiedTogether(texts.size, imagesLeftOut = texts.size < clips.size))
    }

    /** Puts a text from the app on this clipboard and sends it like something that was just copied. */
    private fun copyAsNew(text: String, mark: String, sensitive: Boolean): Boolean {
        if (!clipboard.writeText(text, mark, sensitive)) return false
        val stamp = clipboard.stamp()
        settings.lastClipboardStamp = stamp ?: settings.lastClipboardStamp
        val key = ContentKey.text(text)
        remember(key, stamp)
        scope.launch { sendText(text, heldKey = key) }
        return true
    }

    // ---------------------------------------------------------------- 1.7 (DESIGN §9)

    /** A part of an item, copied in the large view (DESIGN §9.3): a new copy like any other, for the other devices too. */
    fun copyPart(text: String): Boolean =
        text.isNotEmpty() && copyAsNew(text, "part", settings.value.detectSensitive && SensitiveText.detect(text) != null)

    /** "Open on…" (DESIGN §8.1): a connected device opens the link, or says why not. */
    fun openOn(url: String, peer: String) {
        engine.openLink(url, on = peer) { _messages.tryEmit(UiMessage.OpenedOn(deviceName(peer), it)) }
    }

    /**
     * Another device asks this phone to open a link (DESIGN §8.1); the engine has checked it (PROTOCOL §13.2). In front it opens
     * right away, App lock or not: it shows nothing from the history. In the background Android wants a tap first.
     */
    private fun onOpenRequest(e: EngineEvent.OpenRequest) {
        val name = deviceName(e.from)
        val intent = Actions.linkIntent(e.url)
        val result = when {
            intent == null -> OpenResult.REFUSED
            uiVisible -> if (runCatching { app.startActivity(intent) }.isSuccess) OpenResult.OPENED else OpenResult.FAILED
            Notifications.link(app, e.id, name, intent) -> OpenResult.TAP
            else -> OpenResult.FAILED
        }
        engine.answerOpen(e.id, result)
        if (result == OpenResult.OPENED) Toast.makeText(app, app.getString(R.string.opened_from, name), Toast.LENGTH_SHORT).show()
    }

    /** A tap on a widget row (DESIGN §7.4): copies the item on this device only. */
    suspend fun copyFromWidget(id: String): Boolean {
        if (settings.value.appLock) return false
        awaitReading()
        val clip = engine.clip(id) ?: return false
        if (clip.isSensitive || clip.isCode) return false
        return holds(clip) || applyToClipboard(clip, announce = false)
    }

    suspend fun widgetContent(): RecentWidget.Content {
        awaitReading()
        return RecentWidget.content(app, engine.state.value, settings.value.appLock, removals.hidden.value.clips, System.currentTimeMillis())
    }

    suspend fun storageUsage(): StorageUsage = withContext(Dispatchers.IO) { engine.storageUsage() }

    suspend fun deleteAllReceivedFiles(): Int = withContext(Dispatchers.IO) { engine.deleteAllReceivedFiles() }

    /** Files dropped on the history go to one device as file transfers (DESIGN §7.1); true when all were queued. */
    suspend fun sendFiles(uris: List<Uri>, peer: String): Boolean = withContext(Dispatchers.IO) {
        engine.start()
        uris.count { uri ->
            runCatching {
                val name = app.contentResolver.query(uri, arrayOf(OpenableColumns.DISPLAY_NAME), null, null, null)?.use {
                    if (it.moveToFirst()) it.getString(0) else null
                } ?: "File"
                checkNotNull(app.contentResolver.openInputStream(uri)).use { engine.queueFile(it, name, peer) }
            }.isSuccess
        } == uris.size
    }

    // ---------------------------------------------------------------- pairing

    fun openPairingLink(uri: PairingUri) {
        _pairing.value = PairingUi.ConfirmLink(uri)
    }

    fun joinWithUri(uri: PairingUri, includeHistory: Boolean) {
        val attempt = PairAttempt.Link(uri, includeHistory)
        pairAttempt = attempt
        _pairing.value = PairingUi.Joining(uri.name, byCode = false)
        pairStartJob = scope.launch {
            withContext(Dispatchers.IO) { engine.start() }
            if (pairAttempt == attempt) engine.joinWithUri(uri, includeHistory = includeHistory)
        }
    }

    fun pairWithNearby(d: DiscoveredService, includeHistory: Boolean) {
        pairAttempt = PairAttempt.Nearby(d, includeHistory)
        _pairing.value = PairingUi.Joining(d.name, byCode = true)
        engine.pairWithCode(d.endpoints, d.name, includeHistory)
    }

    fun pairWithAddress(endpoint: Endpoint, includeHistory: Boolean) {
        pairAttempt = PairAttempt.Address(endpoint, includeHistory)
        _pairing.value = PairingUi.Joining(endpoint.toString(), byCode = true)
        engine.pairWithCode(listOf(endpoint), includeHistory = includeHistory)
    }

    fun cancelPairing() {
        engine.cancelJoin()
        dismissPairing()
    }

    fun dismissPairing() {
        pairStartJob?.cancel()
        pairStartJob = null
        pairAttempt = null
        _pairing.value = PairingUi.Idle
    }

    fun retryPairing() {
        if ((pairing.value as? PairingUi.Failed)?.canRetry != true) return
        when (val attempt = pairAttempt) {
            is PairAttempt.Link -> joinWithUri(attempt.uri, attempt.includeHistory)
            is PairAttempt.Nearby -> pairWithNearby(
                engine.state.value.nearby.firstOrNull { it.id == attempt.device.id } ?: attempt.device,
                attempt.includeHistory,
            )
            is PairAttempt.Address -> pairWithAddress(attempt.endpoint, attempt.includeHistory)
            null -> Unit
        }
    }

    suspend fun sendPairingTest(peerId: String): Boolean {
        if (settings.value.paused) return false
        val ready = withTimeoutOrNull(4_000) {
            engine.state.first { peerId in it.online || it.paused }
        } ?: return false
        if (ready.paused) return false
        // The sample travels over the encrypted member session without reading the local clipboard.
        return withContext(Dispatchers.IO) {
            runCatching { engine.sendText(app.getString(R.string.pair_test_clip), recipient = peerId, requireOnline = true).peers > 0 }
                .getOrDefault(false)
        }
    }

    suspend fun createTicket(): TicketInfo = withContext(Dispatchers.IO) {
        engine.start()
        engine.createTicket()
    }

    // ---------------------------------------------------------------- settings

    /** [forMs]: the pause ends by itself after this time (DESIGN §8.4); null: when it is turned off. */
    fun setPaused(paused: Boolean, forMs: Long? = null) {
        val until = if (paused && forMs != null) System.currentTimeMillis() + forMs else 0L
        settings.update { it.copy(paused = paused, pausedUntil = until) }
        engine.setPaused(paused)
        pauseTimer.schedule(until)
    }

    /** Ends a pause for a while whose time has come: at start, when Nearclip comes to the front, and by [PauseTimer]. */
    fun resumeIfDue() {
        if (settings.value.pauseIsOver(System.currentTimeMillis())) setPaused(false)
    }

    fun setStayConnected(on: Boolean) {
        settings.update { it.copy(stayConnected = on) }
        ensureService()
    }

    // ---------------------------------------------------------------- remote connection (DESIGN §4.7)

    val remoteAvailable: Boolean get() = engine.tailnetAvailable

    fun setRemoteEnabled(on: Boolean) {
        settings.update { it.copy(remoteEnabled = on) }
        engine.setRemoteEnabled(on)
        if (!on) _tailnetSigningIn.value = false
    }

    /** Opens Tailscale's sign-in page with [open] (asks the node for one first when needed). */
    fun signInToTailscale(open: (String) -> Unit) {
        engine.state.value.tailnet.authURL?.let { url ->
            _tailnetSigningIn.value = true
            open(url)
            return
        }
        _tailnetSigningIn.value = true
        engine.tailnetLogin().thenAccept { st ->
            scope.launch {
                val url = st.authURL
                if (url != null) open(url) else _tailnetSigningIn.value = false
            }
        }
    }

    fun signOutOfTailscale() {
        _tailnetSigningIn.value = false
        engine.tailnetLogout()
    }

    /** Restarts the node after an error. */
    fun retryRemote() {
        engine.setRemoteEnabled(false)
        engine.setRemoteEnabled(true)
    }

    fun completeOnboarding() {
        settings.update { it.copy(onboardingDone = true) }
        settings.lastClipboardStamp = clipboard.stamp() ?: 0L
        ensureService()
    }

    companion object {
        const val NEWEST_WINDOW_MS = 10 * 60_000L
        /** How long a code that arrives later (catch-up) is still offered. */
        const val CODE_OFFER_MS = 3 * 60_000L
        /** How long an overwritten copy can be put back (DESIGN §8.3). */
        private const val UNDO_MS = 2 * 60_000L

        @Volatile private var instance: Nearclip? = null

        fun get(context: Context): Nearclip = instance ?: synchronized(this) {
            instance ?: Nearclip(context.applicationContext as Application).also { instance = it }
        }
    }
}
