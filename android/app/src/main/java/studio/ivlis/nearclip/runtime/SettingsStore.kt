package studio.ivlis.nearclip.runtime

import android.content.Context
import androidx.core.content.edit
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

/** User settings (DESIGN §4.6). Retention: 1, 7, 30 days or 0 = forever, for text with links and for images (§9.10). */
data class AppSettings(
    val paused: Boolean = false,
    /** When a pause for a while ends by itself (wall clock), 0 for a pause until it is turned off (DESIGN §8.4). */
    val pausedUntil: Long = 0,
    val autoApply: Boolean = true,
    val syncImages: Boolean = true,
    val sendOnOpen: Boolean = true,
    val copyNewestOnOpen: Boolean = true,
    val stayConnected: Boolean = true,
    val retentionDays: Int = 30,
    val retentionImageDays: Int = 30,
    val onboardingDone: Boolean = false,
    /** Remote connection through the embedded Tailscale node (DESIGN §4.7). */
    val remoteEnabled: Boolean = false,
    /** Opt-in "Bring copies into Nearclip instantly" (InstantCapture: Shizuku on Android 10+). */
    val instantCapture: Boolean = false,
    /** "Send verification codes to my devices" (CodeForwarding): on by default, needs notification access. */
    val forwardCodes: Boolean = true,
    /** Android hid a code from Nearclip and the permission that lets it see them is not there yet (Android 15+). */
    val codesHidden: Boolean = false,
    /** "Detect sensitive info" (DESIGN §7.3, PROTOCOL §12.6). */
    val detectSensitive: Boolean = true,
    /** "App lock" and "Lock after" in minutes, 0 = immediately (DESIGN §7.3). */
    val appLock: Boolean = false,
    val lockAfterMinutes: Int = 5,
    /** "Receive copied files automatically": off on phones and tablets (DESIGN §7.3, PROTOCOL §12.7). */
    val receiveCopiedFiles: Boolean = false,
    /** "Open links from my devices" (DESIGN §8.1, PROTOCOL §13.2). */
    val openLinks: Boolean = true,
    /** "Remove location from photos" (PROTOCOL §13.5). */
    val removePhotoLocation: Boolean = true,
    /** "Remove tracking from links" (PROTOCOL §13.7). */
    val cleanLinks: Boolean = false,
    /** "Hide Nearclip in screen sharing" (DESIGN §8.8). */
    val hideCapture: Boolean = false,
    /** "Search text in images" (DESIGN §8.6, PROTOCOL §13.4). */
    val searchImages: Boolean = true,
    /** "Show previews of links" (DESIGN §10.3, PROTOCOL §14.4, §15.3). */
    val linkPreviews: Boolean = false,
    /** "Languages in images" (DESIGN §9.17), null until the user chooses; see [OcrLanguage.chosen]. */
    val ocrLanguages: Set<OcrLanguage>? = null,
    /** "Clear them from the clipboard too" (DESIGN §9.18). Nothing is cleared while sensitive info is not detected. */
    val clearSensitive: Boolean = true,
    /** Folders of pinned items that are folded up on this device (DESIGN §9.5). */
    val closedFolders: Set<String> = emptySet(),
    /** The user does not want to be asked about the earlier history of the others above the list any more (DESIGN §11.3). */
    val historyOfferClosed: Boolean = false,
    /** The largest files taken without asking on Wi-Fi and over mobile data, 0 for none and null for any size (DESIGN §9.14). */
    val receiveWifi: Long? = 30_000_000,
    val receiveMobile: Long? = 10_000_000,
    /** Where received files go, null for Nearclip's own storage (DESIGN §9.13). */
    val filesFolder: FilesFolder? = null,
    /** "Nearby over Bluetooth" (DESIGN §11.12, PROTOCOL §16.10). */
    val nearby: Boolean = false,
) {
    val clearsSensitive: Boolean get() = detectSensitive && clearSensitive

    /** A pause for a while is over at its time, and also when the clock was turned back so that it would last longer than chosen. */
    fun pauseIsOver(now: Long): Boolean = paused && pausedUntil > 0 && (now >= pausedUntil || pausedUntil - now > LONGEST_PAUSE_MS)

    companion object {
        const val LONGEST_PAUSE_MS = 60 * 60_000L
    }
}

class SettingsStore(context: Context) {
    private val prefs = context.getSharedPreferences("nearclip.settings", Context.MODE_PRIVATE)
    private val _state = MutableStateFlow(load())
    val state: StateFlow<AppSettings> = _state.asStateFlow()
    val value: AppSettings get() = _state.value

    private fun load() = AppSettings(
        paused = prefs.getBoolean(PAUSED, false),
        pausedUntil = prefs.getLong(PAUSED_UNTIL, 0L),
        autoApply = prefs.getBoolean(AUTO_APPLY, true),
        syncImages = prefs.getBoolean(SYNC_IMAGES, true),
        sendOnOpen = prefs.getBoolean(SEND_ON_OPEN, true),
        copyNewestOnOpen = prefs.getBoolean(COPY_NEWEST, true),
        stayConnected = prefs.getBoolean(STAY_CONNECTED, true),
        retentionDays = prefs.getInt(RETENTION, 30),
        // Until 1.6 there was one setting for both.
        retentionImageDays = prefs.getInt(RETENTION_IMAGES, prefs.getInt(RETENTION, 30)),
        onboardingDone = prefs.getBoolean(ONBOARDED, false),
        remoteEnabled = prefs.getBoolean(REMOTE, false),
        instantCapture = prefs.getBoolean(INSTANT_CAPTURE, false),
        forwardCodes = prefs.getBoolean(FORWARD_CODES, true),
        codesHidden = prefs.getBoolean(CODES_HIDDEN, false),
        detectSensitive = prefs.getBoolean(DETECT_SENSITIVE, true),
        appLock = prefs.getBoolean(APP_LOCK, false),
        lockAfterMinutes = prefs.getInt(LOCK_AFTER, 5),
        receiveCopiedFiles = prefs.getBoolean(RECEIVE_COPIED_FILES, false),
        openLinks = prefs.getBoolean(OPEN_LINKS, true),
        removePhotoLocation = prefs.getBoolean(REMOVE_PHOTO_LOCATION, true),
        cleanLinks = prefs.getBoolean(CLEAN_LINKS, false),
        hideCapture = prefs.getBoolean(HIDE_CAPTURE, false),
        searchImages = prefs.getBoolean(SEARCH_IMAGES, true),
        linkPreviews = prefs.getBoolean(LINK_PREVIEWS, false),
        ocrLanguages = prefs.getStringSet(OCR_LANGUAGES, null)?.let(OcrLanguage::ofModels)?.ifEmpty { null },
        clearSensitive = prefs.getBoolean(CLEAR_SENSITIVE, true),
        closedFolders = prefs.getStringSet(CLOSED_FOLDERS, null)?.toSet().orEmpty(),
        historyOfferClosed = prefs.getBoolean(HISTORY_OFFER_CLOSED, false),
        receiveWifi = prefs.getLong(RECEIVE_WIFI, 30_000_000).takeIf { it >= 0 },
        receiveMobile = prefs.getLong(RECEIVE_MOBILE, 10_000_000).takeIf { it >= 0 },
        filesFolder = prefs.getString(FILES_FOLDER, null)?.let { FilesFolder(it, prefs.getString(FILES_FOLDER_NAME, null).orEmpty(), prefs.getLong(FILES_FOLDER_SINCE, 0)) },
        nearby = prefs.getBoolean(NEARBY, false),
    )

    @Synchronized
    fun update(transform: (AppSettings) -> AppSettings) {
        val next = transform(_state.value)
        prefs.edit {
            putBoolean(PAUSED, next.paused)
            putLong(PAUSED_UNTIL, next.pausedUntil)
            putBoolean(AUTO_APPLY, next.autoApply)
            putBoolean(SYNC_IMAGES, next.syncImages)
            putBoolean(SEND_ON_OPEN, next.sendOnOpen)
            putBoolean(COPY_NEWEST, next.copyNewestOnOpen)
            putBoolean(STAY_CONNECTED, next.stayConnected)
            putInt(RETENTION, next.retentionDays)
            putInt(RETENTION_IMAGES, next.retentionImageDays)
            putBoolean(ONBOARDED, next.onboardingDone)
            putBoolean(REMOTE, next.remoteEnabled)
            putBoolean(INSTANT_CAPTURE, next.instantCapture)
            putBoolean(FORWARD_CODES, next.forwardCodes)
            putBoolean(CODES_HIDDEN, next.codesHidden)
            putBoolean(DETECT_SENSITIVE, next.detectSensitive)
            putBoolean(APP_LOCK, next.appLock)
            putInt(LOCK_AFTER, next.lockAfterMinutes)
            putBoolean(RECEIVE_COPIED_FILES, next.receiveCopiedFiles)
            putBoolean(OPEN_LINKS, next.openLinks)
            putBoolean(REMOVE_PHOTO_LOCATION, next.removePhotoLocation)
            putBoolean(CLEAN_LINKS, next.cleanLinks)
            putBoolean(HIDE_CAPTURE, next.hideCapture)
            putBoolean(SEARCH_IMAGES, next.searchImages)
            putBoolean(LINK_PREVIEWS, next.linkPreviews)
            putStringSet(OCR_LANGUAGES, next.ocrLanguages?.map { it.model }?.toSet())
            putBoolean(CLEAR_SENSITIVE, next.clearSensitive)
            putStringSet(CLOSED_FOLDERS, next.closedFolders)
            putBoolean(HISTORY_OFFER_CLOSED, next.historyOfferClosed)
            putLong(RECEIVE_WIFI, next.receiveWifi ?: ANY_SIZE)
            putLong(RECEIVE_MOBILE, next.receiveMobile ?: ANY_SIZE)
            putString(FILES_FOLDER, next.filesFolder?.uri)
            putString(FILES_FOLDER_NAME, next.filesFolder?.name)
            putLong(FILES_FOLDER_SINCE, next.filesFolder?.since ?: 0)
            putBoolean(NEARBY, next.nearby)
        }
        _state.value = next
    }

    /** ClipDescription timestamp of the last clipboard content we looked at (send-on-open change detection). */
    var lastClipboardStamp: Long
        get() = prefs.getLong(CLIPBOARD_STAMP, 0L)
        set(v) = prefs.edit { putLong(CLIPBOARD_STAMP, v) }

    /** Newest clip timestamp this device wrote to the system clipboard. */
    var lastAppliedTs: Long
        get() = prefs.getLong(APPLIED_TS, 0L)
        set(v) = prefs.edit { putLong(APPLIED_TS, v) }

    /** The "a code was hidden" notification was shown (once). */
    var codesHiddenNotified: Boolean
        get() = prefs.getBoolean(CODES_HIDDEN_NOTIFIED, false)
        set(v) = prefs.edit { putBoolean(CODES_HIDDEN_NOTIFIED, v) }

    /** The code or sensitive text ClipboardSweeper still has to clear (PROTOCOL §14.8). */
    var clipboardSecret: String?
        get() = prefs.getString(CLIPBOARD_SECRET, null)
        set(v) = prefs.edit { putString(CLIPBOARD_SECRET, v) }

    /** The languages the images without text were read in (DESIGN §9.17); null when it was before 1.7, which finds more. */
    var languagesRead: Set<OcrLanguage>?
        get() = prefs.getStringSet(LANGUAGES_READ, null)?.let(OcrLanguage::ofModels)
        set(v) = prefs.edit { putStringSet(LANGUAGES_READ, v?.map { it.model }?.toSet()) }

    /** The document ReceivedFiles is writing (DESIGN §9.13): what is left of it is deleted when Nearclip ended before it was complete. */
    var unfinishedFile: String?
        get() = prefs.getString(UNFINISHED_FILE, null)
        set(v) = prefs.edit(commit = true) { putString(UNFINISHED_FILE, v) }

    /** The backup being written (DESIGN §9.11), for the same reason. */
    var unfinishedBackup: String?
        get() = prefs.getString(UNFINISHED_BACKUP, null)
        set(v) = prefs.edit(commit = true) { putString(UNFINISHED_BACKUP, v) }

    private companion object {
        /** Stands for null, which preferences cannot keep. */
        const val ANY_SIZE = -1L
        const val PAUSED = "paused"
        const val PAUSED_UNTIL = "pausedUntil"
        const val AUTO_APPLY = "autoApply"
        const val SYNC_IMAGES = "syncImages"
        const val SEND_ON_OPEN = "sendOnOpen"
        const val COPY_NEWEST = "copyNewestOnOpen"
        const val STAY_CONNECTED = "stayConnected"
        const val RETENTION = "retentionDays"
        const val RETENTION_IMAGES = "retentionImageDays"
        const val ONBOARDED = "onboardingDone"
        const val REMOTE = "remoteEnabled"
        const val INSTANT_CAPTURE = "instantCapture"
        const val FORWARD_CODES = "forwardCodes"
        const val CODES_HIDDEN = "codesHidden"
        const val CODES_HIDDEN_NOTIFIED = "codesHiddenNotified"
        const val DETECT_SENSITIVE = "detectSensitive"
        const val APP_LOCK = "appLock"
        const val LOCK_AFTER = "lockAfterMinutes"
        const val RECEIVE_COPIED_FILES = "receiveCopiedFiles"
        const val OPEN_LINKS = "openLinks"
        const val REMOVE_PHOTO_LOCATION = "removePhotoLocation"
        const val CLEAN_LINKS = "cleanLinks"
        const val HIDE_CAPTURE = "hideCapture"
        const val SEARCH_IMAGES = "searchImages"
        /** In 1.7 it was "Show titles of links", and what the user chose there stays. */
        const val LINK_PREVIEWS = "linkTitles"
        const val OCR_LANGUAGES = "ocrLanguages"
        const val LANGUAGES_READ = "languagesRead"
        const val CLEAR_SENSITIVE = "clearSensitive"
        const val CLOSED_FOLDERS = "closedFolders"
        const val HISTORY_OFFER_CLOSED = "historyOfferClosed"
        const val RECEIVE_WIFI = "receiveWifi"
        const val RECEIVE_MOBILE = "receiveMobile"
        const val FILES_FOLDER = "filesFolder"
        const val FILES_FOLDER_NAME = "filesFolderName"
        const val FILES_FOLDER_SINCE = "filesFolderSince"
        const val NEARBY = "nearby"
        const val UNFINISHED_FILE = "unfinishedFile"
        const val UNFINISHED_BACKUP = "unfinishedBackup"
        const val CLIPBOARD_SECRET = "clipboardSecret"
        const val CLIPBOARD_STAMP = "clipboardStamp"
        const val APPLIED_TS = "clipboardOrderingTs"
    }
}
