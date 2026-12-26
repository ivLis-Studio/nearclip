package studio.ivlis.nearclip.ui

import android.Manifest
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.slideInHorizontally
import androidx.compose.animation.slideOutHorizontally
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.material3.SnackbarDuration
import androidx.compose.material3.SnackbarHostState
import androidx.compose.material3.SnackbarResult
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.produceState
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalResources
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.unit.dp
import androidx.core.content.ContextCompat
import androidx.fragment.app.FragmentActivity
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.navigation.compose.NavHost
import androidx.navigation.compose.composable
import androidx.navigation.compose.rememberNavController
import androidx.navigation.navArgument
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch
import studio.ivlis.nearclip.R
import studio.ivlis.nearclip.core.engine.OpenResult
import studio.ivlis.nearclip.core.engine.StorageUsage
import studio.ivlis.nearclip.core.model.AutoFolder
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.runtime.BluetoothRadio
import studio.ivlis.nearclip.runtime.CodeForwarding
import studio.ivlis.nearclip.runtime.Nearclip
import studio.ivlis.nearclip.runtime.PairingUi
import studio.ivlis.nearclip.runtime.Removal
import studio.ivlis.nearclip.runtime.SendOutcome
import studio.ivlis.nearclip.runtime.UiMessage
import studio.ivlis.nearclip.ui.components.Form
import studio.ivlis.nearclip.ui.devices.DevicesScreen
import studio.ivlis.nearclip.ui.home.Dropped
import studio.ivlis.nearclip.ui.home.EarlierHistory
import studio.ivlis.nearclip.ui.home.HomeScreen
import studio.ivlis.nearclip.ui.home.PagePicture
import studio.ivlis.nearclip.ui.home.findActivity
import studio.ivlis.nearclip.ui.home.rememberHistoryFilters
import studio.ivlis.nearclip.ui.onboarding.OnboardingScreen
import studio.ivlis.nearclip.ui.pairing.AddDeviceSheet
import studio.ivlis.nearclip.ui.pairing.ConnectByAddressDialog
import studio.ivlis.nearclip.ui.pairing.InviterPromptDialog
import studio.ivlis.nearclip.ui.pairing.MyQrScreen
import studio.ivlis.nearclip.ui.pairing.PairingFlowDialogs
import studio.ivlis.nearclip.ui.pairing.PairHistoryDialog
import studio.ivlis.nearclip.core.engine.DiscoveredService
import studio.ivlis.nearclip.ui.pairing.ScanScreen
import studio.ivlis.nearclip.ui.settings.AutoFolderScreen
import studio.ivlis.nearclip.ui.settings.BackupSheet
import studio.ivlis.nearclip.ui.settings.LicensesScreen
import studio.ivlis.nearclip.ui.settings.SettingsActions
import studio.ivlis.nearclip.ui.settings.SettingsScreen
import studio.ivlis.nearclip.ui.settings.rememberBackupDialogs
import studio.ivlis.nearclip.ui.view.LargeView
import studio.ivlis.nearclip.ui.view.LargeViewActions

object Routes {
    const val ONBOARDING = "onboarding"
    const val HOME = "home"
    const val TRANSFERS = "transfers"
    const val DEVICES = "devices"
    const val SETTINGS = "settings"
    const val LICENSES = "licenses"
    const val SCAN = "scan"
    const val MY_QR = "my_qr"
    /** The large view of the clip with this id (DESIGN §9.3). */
    const val VIEW = "view/{id}"
    fun view(id: String) = "view/$id"
    /** The editor for the rule with this id, or for a new one that fills this folder, which can be left open (DESIGN §11.4). */
    const val RULE = "rule?id={id}&folder={folder}"
    fun rule(id: String) = "rule?id=$id"
    fun newRule(folder: String = "") = "rule?folder=" + Uri.encode(folder)
    /** Not a destination: opens the Add-device sheet. */
    const val ADD_DEVICE = "add_device"
    /** Not one either: asks for the local network (DESIGN §12.7). */
    const val ALLOW_NETWORK = "allow_network"
}

@Composable
fun NearclipRoot(runtime: Nearclip, routeRequests: Flow<String>) {
    val context = LocalContext.current
    // Resolved when a message arrives, so a language change while the app is open is reflected.
    val resources by rememberUpdatedState(LocalResources.current)
    val snapshot by runtime.engine.state.collectAsStateWithLifecycle()
    val settings by runtime.settings.state.collectAsStateWithLifecycle()
    val groups by runtime.rows.collectAsStateWithLifecycle()
    val historyProgress by runtime.historyProgress.collectAsStateWithLifecycle()
    val historyIsHere by runtime.historyHere.collectAsStateWithLifecycle()
    val removal by runtime.removals.waiting.collectAsStateWithLifecycle()
    val qrCodes by runtime.qrCodes.found.collectAsStateWithLifecycle()
    val pairing by runtime.pairing.collectAsStateWithLifecycle()
    val incoming by runtime.incoming.collectAsStateWithLifecycle()
    val replaced by runtime.replaced.collectAsStateWithLifecycle()
    val lockState by runtime.lock.locked.collectAsStateWithLifecycle()
    val mayUseNetwork by runtime.localNetwork.isAllowed.collectAsStateWithLifecycle()
    // App lock covers history, devices and settings (DESIGN §7.3); onboarding comes first.
    val locked = lockState && settings.onboardingDone
    val nav = rememberNavController()
    val snackbar = remember { SnackbarHostState() }
    val filters = rememberHistoryFilters()
    val scope = rememberCoroutineScope()
    var addDeviceOpen by rememberSaveable { mutableStateOf(false) }
    var addressOpen by rememberSaveable { mutableStateOf(false) }
    var sendingToDevice by remember { mutableStateOf(false) }
    var nearbyToPair by remember { mutableStateOf<DiscoveredService?>(null) }
    var sendItem by remember { mutableStateOf<Clip?>(null) }
    var pendingSave by remember { mutableStateOf<Clip?>(null) }
    /** A verification code from another device, offered over any screen (PROTOCOL §6.7). */
    var codeOffer by remember { mutableStateOf<UiMessage.CodeArrived?>(null) }
    /** Files dropped on the history wait for a device to be picked (DESIGN §7.1). */
    var droppedFiles by remember { mutableStateOf<Dropped?>(null) }
    val allowNetwork = rememberNetworkRequest(runtime)
    /** The notification was tapped that asks for it. */
    var networkWanted by remember { mutableStateOf(false) }
    /** Android gives it without a question to somebody who has allowed Bluetooth (DESIGN §12.7). Until then nothing says that it is missing. */
    var networkComes by remember { mutableStateOf(!mayUseNetwork && !BluetoothRadio.needsPermission(context)) }
    val backup = rememberBackupDialogs(runtime, covers = locked || !settings.onboardingDone)
    val start = remember { if (runtime.settings.value.onboardingDone) Routes.HOME else Routes.ONBOARDING }

    fun show(message: String, action: String? = null, duration: SnackbarDuration = SnackbarDuration.Short, onAction: () -> Unit = {}) {
        scope.launch {
            // "Undo" stays for its 5 seconds (DESIGN §9.9).
            runtime.removals.waiting.first { it == null }
            snackbar.currentSnackbarData?.dismiss()
            val r = snackbar.showSnackbar(message, actionLabel = action, duration = duration)
            if (r == SnackbarResult.ActionPerformed) onAction()
        }
    }

    /** What became of something the user sent. For 10 seconds it can be taken back (DESIGN §11.11). */
    fun show(outcome: SendOutcome) {
        val clip = (outcome as? SendOutcome.Sent)?.takeIf { it.members > 0 }?.clip
        show(Actions.sendMessage(context, outcome), clip?.let { resources.getString(R.string.take_back_short) }, if (clip != null) SnackbarDuration.Long else SnackbarDuration.Short) {
            if (clip != null) runtime.takeBack(listOf(clip))
        }
    }

    val storagePermission = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { ok ->
        val clip = pendingSave
        pendingSave = null
        if (ok && clip != null) runtime.saveImage(clip)
    }

    fun saveImage(clip: Clip) {
        if (Build.VERSION.SDK_INT < 29 &&
            ContextCompat.checkSelfPermission(context, Manifest.permission.WRITE_EXTERNAL_STORAGE) != PackageManager.PERMISSION_GRANTED
        ) {
            pendingSave = clip
            storagePermission.launch(Manifest.permission.WRITE_EXTERNAL_STORAGE)
        } else {
            runtime.saveImage(clip)
        }
    }

    LaunchedEffect(Unit) {
        routeRequests.collect { route ->
            if (route == Routes.ADD_DEVICE) {
                addDeviceOpen = true
            } else if (route == Routes.ALLOW_NETWORK) {
                networkWanted = true
            } else if (nav.currentDestination?.route != route) {
                // Any app can send this intent, also with a place that does not exist.
                runCatching { nav.navigate(route) { launchSingleTop = true } }
            }
        }
    }

    // The system prompt opens by itself when Nearclip is shown locked.
    LaunchedEffect(locked) {
        if (locked) (context.findActivity() as? FragmentActivity)?.let { runtime.lock.autoAuthenticate(it) }
    }

    LaunchedEffect(networkWanted, locked) {
        if (!networkWanted || locked) return@LaunchedEffect
        networkWanted = false
        allowNetwork(null)
    }

    LaunchedEffect(Unit) { if (networkComes) allowNetwork { networkComes = false } }

    LaunchedEffect(Unit) {
        runtime.messages.collect { m ->
            when (m) {
                is UiMessage.CopiedFrom -> show(
                    resources.getString(R.string.copied_from, m.name),
                    if (m.undo) resources.getString(R.string.clipboard_undo) else null,
                ) { runtime.undoReplaced() }
                UiMessage.Restored -> show(resources.getString(R.string.clipboard_restored))
                is UiMessage.Send -> show(m.outcome)
                UiMessage.Removed -> show(resources.getString(R.string.removed_message))
                is UiMessage.ImageSaved -> show(resources.getString(if (m.ok) R.string.image_saved else R.string.image_save_failed))
                is UiMessage.TransferFailed -> show(
                    resources.getString(R.string.transfer_failed) + " · " + resources.getString(R.string.transfer_failed_body, m.name),
                )
                is UiMessage.CodeArrived -> codeOffer = m
                is UiMessage.OpenedOn -> show(
                    resources.getString(
                        when (m.result) {
                            OpenResult.OPENED -> R.string.open_on_done
                            OpenResult.TAP -> R.string.open_on_tap
                            OpenResult.REFUSED -> R.string.open_on_refused
                            OpenResult.FAILED -> R.string.open_on_failed
                        },
                        m.name,
                    ),
                )
                is UiMessage.CopiedTogether -> show(
                    resources.getString(R.string.copied_together, m.texts.toString()) +
                        if (m.imagesLeftOut) " · " + resources.getString(R.string.images_left_out) else "",
                )
                is UiMessage.TakenBack -> show(Actions.takenBack(context, m))
                is UiMessage.NoHistory -> show(resources.getString(if (m.isOld) R.string.transfer_update else R.string.history_get_offline))
            }
        }
    }

    // Goes when the deletion becomes final, and comes back after a rotation (DESIGN §9.9).
    LaunchedEffect(removal) {
        val message = when (val r = removal) {
            null -> return@LaunchedEffect
            is Removal.Items -> if (r.rows == 1) resources.getString(R.string.deleted_one) else resources.getString(R.string.deleted_many, Format.number(context, r.rows))
            is Removal.Folder -> resources.getString(R.string.folder_deleted)
        }
        snackbar.currentSnackbarData?.dismiss()
        val undone = snackbar.showSnackbar(message, resources.getString(R.string.undo), duration = SnackbarDuration.Indefinite)
        if (undone == SnackbarResult.ActionPerformed) runtime.removals.undo()
    }

    // Codes expire within minutes; so does the offer.
    LaunchedEffect(codeOffer?.id) {
        val shown = codeOffer ?: return@LaunchedEffect
        delay((shown.expiresAt - System.currentTimeMillis()).coerceIn(0, 90_000))
        if (codeOffer?.id == shown.id) codeOffer = null
    }

    // Leave the QR screens once pairing went through; the success dialog takes over.
    LaunchedEffect(pairing) {
        val route = nav.currentDestination?.route
        if (pairing is PairingUi.Success && (route == Routes.MY_QR || route == Routes.SCAN)) nav.popBackStack()
    }

    if (sendingToDevice && !locked) SendDeviceDialog(
        snapshot.otherMembers,
        onDismiss = { sendingToDevice = false },
        onDevice = { device ->
            val clip = sendItem
            sendingToDevice = false
            scope.launch { show(runtime.sendToDevice(clip, device.id)) }
        },
        onAll = if (sendItem == null) {
            { sendingToDevice = false; scope.launch { show(runtime.sendFromClipboard()) } }
        } else null,
    )

    droppedFiles?.let { dropped ->
        if (!locked) SendDeviceDialog(
            snapshot.otherMembers,
            onDismiss = {
                dropped.permissions?.release()
                droppedFiles = null
            },
            onDevice = { device ->
                droppedFiles = null
                scope.launch {
                    val queued = runtime.sendFiles(dropped.files, device.id)
                    dropped.permissions?.release()
                    show(resources.getString(if (queued) R.string.transfer_queued_files else R.string.transfer_queue_failed))
                }
            },
        )
    }

    Box(Modifier.fillMaxSize()) {
    NavHost(
        navController = nav,
        startDestination = start,
        // Under the lock screen nothing is reachable, TalkBack included (DESIGN §7.3).
        modifier = if (locked) Modifier.clearAndSetSemantics {} else Modifier,
        enterTransition = { slideInHorizontally(tween(240)) { it / 8 } + fadeIn(tween(240)) },
        exitTransition = { fadeOut(tween(160)) },
        popEnterTransition = { fadeIn(tween(220)) },
        popExitTransition = { slideOutHorizontally(tween(220)) { it / 8 } + fadeOut(tween(200)) },
    ) {
        composable(Routes.ONBOARDING) {
            OnboardingScreen(
                snapshot = snapshot,
                onScan = { nav.navigate(Routes.SCAN) },
                onShowQr = { allowNetwork { nav.navigate(Routes.MY_QR) } },
                onPairNearby = { nearbyToPair = it },
                onConnectByAddress = { addressOpen = true },
                onPairingMode = { runtime.engine.setPairingMode(it) },
                onRename = { runtime.engine.rename(it) },
                mayUseNetwork = mayUseNetwork,
                onAllowNetwork = allowNetwork,
                onFinish = {
                    runtime.completeOnboarding()
                    nav.navigate(Routes.HOME) { popUpTo(Routes.ONBOARDING) { inclusive = true } }
                },
            )
        }
        composable(Routes.HOME) {
            HomeScreen(
                snapshot = snapshot,
                settings = settings,
                groups = groups,
                finder = runtime.finder,
                filters = filters,
                snackbarHost = snackbar,
                nameOf = { runtime.sourceName(it, snapshot) },
                platformOf = { c ->
                    if (c.src == snapshot.deviceId) Form.own(context)
                    else snapshot.members.firstOrNull { it.id == c.src }?.let(Form::of) ?: c.sourcePlatform.orEmpty()
                },
                image = runtime.engine::image,
                blobFile = { runtime.engine.blobFile(it) },
                html = { runtime.engine.formats(it).html },
                linkPicture = runtime.engine::linkPicture,
                onOpenDevices = { nav.navigate(Routes.DEVICES) { launchSingleTop = true } },
                onOpenSettings = { nav.navigate(Routes.SETTINGS) { launchSingleTop = true } },
                onAddDevice = { addDeviceOpen = true },
                onSendClipboard = {
                    if (snapshot.otherMembers.size > 1) {
                        sendItem = null
                        sendingToDevice = true
                    } else scope.launch { show(runtime.sendFromClipboard()) }
                },
                onOpenTransfers = { nav.navigate(Routes.TRANSFERS) { launchSingleTop = true } },
                onRetryClip = { id ->
                    scope.launch {
                        if (!withContext(Dispatchers.IO) { runtime.engine.retryClip(id) }) {
                            show(resources.getString(R.string.clip_retry_failed))
                        }
                    }
                },
                onSendToDevice = { clip -> sendItem = clip; sendingToDevice = true },
                onResume = { runtime.setPaused(false) },
                onCopy = { runtime.applyToClipboard(it, announce = false) },
                onSetPinned = { ids, pinned -> runtime.setPinned(ids, pinned) },
                onDelete = { ids, rows -> runtime.removals.start(Removal.Items(ids, rows)) },
                onTakeBack = { runtime.takeBack(runtime.recentCopies(it)) },
                onShare = { Actions.share(context, it, if (it.isImage) runtime.engine.blobFile(it) else null) },
                onOpenLink = { Actions.openLink(context, it) },
                onSaveImage = { saveImage(it) },
                onViewLarge = { nav.navigate(Routes.view(it.id)) { launchSingleTop = true } },
                incoming = incoming,
                incomingName = incoming?.let { t ->
                    snapshot.members.firstOrNull { it.id == t.from }?.name?.takeIf { it.isNotBlank() }
                } ?: resources.getString(R.string.unknown_device),
                mayUseNetwork = mayUseNetwork || networkComes,
                onAllowNetwork = { allowNetwork(null) },
                earlier = EarlierHistory(snapshot.lacksHistory && !settings.historyOfferClosed, historyProgress, historyIsHere),
                onGetHistory = runtime::getWholeHistory,
                onCloseHistoryOffer = { runtime.settings.update { it.copy(historyOfferClosed = true) } },
                onSaveSnippet = { text, editing, folder, keywords -> scope.launch { runtime.saveSnippet(text, editing, folder, keywords) } },
                onCopyText = { runtime.copyText(it) },
                onDrop = { dropped ->
                    scope.launch {
                        // Text and images go out like a new copy; files to the device picked next.
                        if (dropped.texts.isNotEmpty()) {
                            val text = dropped.texts.joinToString("\n")
                            show(runtime.sendText(text, html = dropped.html.takeIf { dropped.texts.size == 1 }))
                        }
                        for (uri in dropped.images) show(runtime.sendImage(uri))
                        when {
                            dropped.files.isEmpty() -> dropped.permissions?.release()
                            snapshot.otherMembers.isEmpty() -> {
                                dropped.permissions?.release()
                                show(resources.getString(R.string.sent_no_devices))
                            }
                            else -> droppedFiles = dropped
                        }
                    }
                },
                locked = locked,
                filled = { runtime.filled(it) },
                onCopyPlain = { runtime.applyToClipboard(it, announce = false, plain = true) },
                onCopyMade = { clip, text -> runtime.copyMade(text, clip) },
                onPerform = { action, clip -> Actions.perform(context, action, clip.text.orEmpty()) },
                onPay = { app, account, clip ->
                    // On this phone only. Should the app change its links, the number can still be pasted (DESIGN §12.6).
                    runtime.copyMade(account.digits, clip)
                    if (!app.open(context, account)) show(resources.getString(R.string.pay_failed, resources.getString(app.label)))
                },
                onOpenOn = { url, peer -> runtime.openOn(url, peer) },
                onCopyTogether = { runtime.copyTogether(it) },
                replaced = replaced,
                onUndoReplaced = { runtime.undoReplaced() },
                qrCodes = qrCodes,
                onMoveToFolder = runtime::moveToFolder,
                onRenameFolder = runtime::renameFolder,
                onDeleteFolder = { runtime.removals.start(Removal.Folder(it)) },
                onFoldFolder = runtime::setFolderClosed,
                onFillFolder = { folder ->
                    val rule = snapshot.autoFolders.firstOrNull { it.folder == folder }
                    nav.navigate(if (rule != null) Routes.rule(rule.id) else Routes.newRule(folder)) { launchSingleTop = true }
                },
                onSetKeywords = runtime.engine::setKeywords,
            )
        }
        composable(Routes.VIEW) { entry ->
            val id = entry.arguments?.getString("id").orEmpty()
            // What its row shows. When it was deleted somewhere or has expired, the view goes too.
            val rows = groups
            val clip = rows?.rowOf(id)
            if (rows == null) Unit
            else if (clip == null) LaunchedEffect(Unit) { nav.popBackStack(Routes.VIEW, inclusive = true) }
            else if (!locked) LargeView(
                clip = clip,
                sourceName = runtime.sourceName(clip, snapshot),
                picture = if (clip.isImage) { { runtime.engine.blobFile(clip) } } else null,
                pagePicture = rows.pictured(clip)?.let { PagePicture.of(it, runtime.engine::linkPicture) },
                qrCode = clip.sha?.let { qrCodes[it] }?.ifEmpty { null },
                actions = LargeViewActions(
                    copy = { runtime.applyToClipboard(clip, announce = false) },
                    copyPart = { runtime.copyPart(it) },
                    copyText = { runtime.copyText(clip) },
                    copyQrCode = { runtime.copyMade(it, clip) },
                    openLink = { Actions.openLink(context, it) },
                ),
                onBack = { nav.popBackStack() },
            )
        }
        composable(Routes.TRANSFERS) { FileTransferScreen(snapshot, runtime.engine) { nav.popBackStack() } }
        composable(Routes.DEVICES) {
            DevicesScreen(
                snapshot = snapshot,
                onBack = { nav.popBackStack() },
                onAddDevice = { addDeviceOpen = true },
                onRename = { runtime.engine.rename(it) },
                onRemove = { runtime.engine.removeMember(it.id) },
                onLeave = { runtime.engine.leaveGroup() },
                suggestRemote = runtime.remoteAvailable && !settings.remoteEnabled,
                onOpenSettings = { nav.navigate(Routes.SETTINGS) { launchSingleTop = true } },
                onAllowNetwork = { allowNetwork(null) },
                onPairAgain = { addDeviceOpen = true },
                locked = locked,
            )
        }
        composable(Routes.SETTINGS) {
            val signingIn by runtime.tailnetSigningIn.collectAsStateWithLifecycle()
            val capture by runtime.capture.status.collectAsStateWithLifecycle()
            val codes by runtime.codes.status.collectAsStateWithLifecycle()
            val filesFolderFailing by runtime.receivedFiles.failing.collectAsStateWithLifecycle()
            var storageVersion by remember { mutableIntStateOf(0) }
            val storage by produceState<StorageUsage?>(null, snapshot.history.size, snapshot.fileTransfers.size, storageVersion) {
                value = runtime.storageUsage()
            }
            SettingsScreen(
                settings = settings,
                actions = SettingsActions(
                    setPaused = { paused, forMs -> runtime.setPaused(paused, forMs) },
                    update = { runtime.settings.update(it) },
                    setStayConnected = { runtime.setStayConnected(it) },
                    clearHistory = { runtime.engine.clearHistory() },
                    openLicenses = { nav.navigate(Routes.LICENSES) { launchSingleTop = true } },
                    setRemoteEnabled = { runtime.setRemoteEnabled(it) },
                    signIn = { runtime.signInToTailscale { url -> Actions.openSignIn(context, url) } },
                    signOut = { runtime.signOutOfTailscale() },
                    retryRemote = { runtime.retryRemote() },
                    setInstantCapture = { runtime.setInstantCapture(it) },
                    allowInstantCapture = { runtime.allowInstantCapture() },
                    refreshCapture = { runtime.capture.refresh() },
                    setForwardCodes = { runtime.setForwardCodes(it) },
                    refreshCodes = { runtime.codes.refresh() },
                    unhideCodes = { runtime.codes.unhide() },
                    openCodeAccess = { CodeForwarding.openAccessSettings(context) },
                    openAppInfo = { CodeForwarding.openAppInfo(context) },
                    copyCodesCommand = {
                        // Copied here, and sent to the other devices: the command is run on a computer.
                        val command = CodeForwarding.adbCommand(context)
                        runtime.clipboard.writeText(command, "adb-command")
                        scope.launch {
                            val sent = runtime.sendText(command)
                            show(resources.getString(if (sent is SendOutcome.Sent && sent.peers > 0) R.string.codes_command_sent else R.string.codes_command_copied))
                        }
                    },
                    setAppLock = { runtime.lock.setEnabled(it) },
                    deleteReceivedFiles = {
                        scope.launch {
                            runtime.deleteAllReceivedFiles()
                            storageVersion++
                        }
                    },
                    chooseFilesFolder = { runtime.receivedFiles.choose(it) },
                    createBackup = backup.create,
                    restoreBackup = backup.restore,
                    getHistory = runtime::getWholeHistory,
                    openRule = { nav.navigate(if (it != null) Routes.rule(it.id) else Routes.newRule()) { launchSingleTop = true } },
                ),
                onBack = { nav.popBackStack() },
                tailnet = snapshot.tailnet,
                remoteAvailable = runtime.remoteAvailable,
                signingIn = signingIn,
                capture = capture,
                codes = codes,
                codesRestricted = CodeForwarding.mayBeRestricted(context),
                codesCommand = CodeForwarding.adbCommand(context),
                storage = storage,
                filesFolderFailing = filesFolderFailing,
                canBackUp = snapshot.history.isNotEmpty(),
                earlier = EarlierHistory(snapshot.lacksHistory, historyProgress, historyIsHere),
                rules = snapshot.autoFolders,
                nameOf = runtime::nameOf,
                lockAvailable = { runtime.lock.available() },
                locked = locked,
            )
        }
        composable(Routes.LICENSES) { LicensesScreen(onBack = { nav.popBackStack() }) }
        composable(Routes.RULE, listOf(navArgument("id") { defaultValue = "" }, navArgument("folder") { defaultValue = "" })) { entry ->
            val (id, folder) = listOf("id", "folder").map { entry.arguments?.getString(it).orEmpty() }
            AutoFolderScreen(
                snapshot, groups, id, folder,
                nameOf = runtime::nameOf,
                onSave = runtime::saveRule,
                onDelete = { runtime.engine.setAutoFolder(AutoFolder(it)) },
                onBack = { nav.popBackStack(Routes.RULE, inclusive = true) },
                locked = locked,
            )
        }
        composable(Routes.SCAN) {
            ScanScreen(
                onBack = { nav.popBackStack() },
                onScanned = { uri ->
                    nav.popBackStack()
                    runtime.openPairingLink(uri)
                },
            )
        }
        composable(Routes.MY_QR) {
            MyQrScreen(
                snapshot = snapshot,
                createTicket = { runtime.createTicket() },
                onPairingMode = { runtime.engine.setPairingMode(it) },
                onBack = { nav.popBackStack() },
            )
        }
    }
    CodeOfferBanner(
        offer = codeOffer.takeIf { !locked },
        onCopy = { o ->
            codeOffer = null
            scope.launch { if (runtime.copyCode(o.id)) show(resources.getString(R.string.copied)) }
        },
        onDismiss = { codeOffer = null },
        modifier = Modifier
            .align(Alignment.BottomCenter)
            .navigationBarsPadding()
            .padding(horizontal = 12.dp, vertical = 12.dp),
    )
    if (locked) {
        LockScreen(onUnlock = { (context.findActivity() as? FragmentActivity)?.let { runtime.lock.authenticate(it) } })
    }
    }

    if (addDeviceOpen && !locked) {
        AddDeviceSheet(
            snapshot = snapshot,
            onDismiss = { addDeviceOpen = false },
            onPairingMode = { runtime.engine.setPairingMode(it) },
            onScan = { addDeviceOpen = false; nav.navigate(Routes.SCAN) },
            onShowQr = { addDeviceOpen = false; allowNetwork { nav.navigate(Routes.MY_QR) } },
            onPairNearby = { addDeviceOpen = false; nearbyToPair = it },
            onConnectByAddress = { addressOpen = true },
            onRename = { runtime.engine.rename(it) },
            mayUseNetwork = mayUseNetwork,
            onAllowNetwork = { allowNetwork(null) },
        )
    }
    if (addressOpen && !locked) {
        ConnectByAddressDialog(
            onDismiss = { addressOpen = false },
            onConnect = { endpoint, includeHistory ->
                addressOpen = false
                addDeviceOpen = false
                allowNetwork { runtime.pairWithAddress(endpoint, includeHistory) }
            },
        )
    }
    nearbyToPair?.takeIf { !locked }?.let { device ->
        PairHistoryDialog(device.name, onDismiss = { nearbyToPair = null }) { includeHistory ->
            nearbyToPair = null
            runtime.pairWithNearby(device, includeHistory)
        }
    }
    if (!locked) BackupSheet(runtime.backups, onSave = backup.save)
    snapshot.prompt?.takeIf { !locked }?.let { prompt ->
        InviterPromptDialog(
            prompt,
            onDecline = { runtime.engine.answerPairPrompt(false) },
            onAdd = { runtime.engine.answerPairPrompt(true) },
        )
    }
    PairingFlowDialogs(
        state = if (locked) PairingUi.Idle else pairing,
        onJoinLink = { includeHistory -> (pairing as? PairingUi.ConfirmLink)?.let { link -> allowNetwork { runtime.joinWithUri(link.uri, includeHistory) } } },
        onConfirmOffer = { runtime.engine.confirmOffer(it) },
        onCancel = { runtime.cancelPairing() },
        onDismiss = { runtime.dismissPairing() },
        onSendTest = runtime::sendPairingTest,
        onRetry = runtime::retryPairing,
        onRescan = {
            runtime.dismissPairing()
            addDeviceOpen = false
            nav.navigate(Routes.SCAN) { launchSingleTop = true }
        },
        onConnectByAddress = { runtime.dismissPairing(); addressOpen = true },
        mayUseNetwork = mayUseNetwork,
        onAllowNetwork = { allowNetwork(null) },
    )
}
