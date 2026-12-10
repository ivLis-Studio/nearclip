package studio.ivlis.nearclip.runtime

import android.content.Context
import androidx.core.content.edit
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

/** User settings (DESIGN §4.6). Retention: 1, 7, 30 days or 0 = forever. */
data class AppSettings(
    val paused: Boolean = false,
    val autoApply: Boolean = true,
    val syncImages: Boolean = true,
    val sendOnOpen: Boolean = true,
    val copyNewestOnOpen: Boolean = true,
    val stayConnected: Boolean = true,
    val retentionDays: Int = 30,
    val onboardingDone: Boolean = false,
    /** Remote connection through the embedded Tailscale node (DESIGN §4.7). */
    val remoteEnabled: Boolean = false,
    /** Opt-in "Bring copies into Nearclip instantly" (InstantCapture: Shizuku on Android 10+). */
    val instantCapture: Boolean = false,
    /** "Send verification codes to my devices" (CodeForwarding): on by default, needs notification access. */
    val forwardCodes: Boolean = true,
    /** Android hid a code from Nearclip and the permission that lets it see them is not there yet (Android 15+). */
    val codesHidden: Boolean = false,
)

class SettingsStore(context: Context) {
    private val prefs = context.getSharedPreferences("nearclip.settings", Context.MODE_PRIVATE)
    private val _state = MutableStateFlow(load())
    val state: StateFlow<AppSettings> = _state.asStateFlow()
    val value: AppSettings get() = _state.value

    private fun load() = AppSettings(
        paused = prefs.getBoolean(PAUSED, false),
        autoApply = prefs.getBoolean(AUTO_APPLY, true),
        syncImages = prefs.getBoolean(SYNC_IMAGES, true),
        sendOnOpen = prefs.getBoolean(SEND_ON_OPEN, true),
        copyNewestOnOpen = prefs.getBoolean(COPY_NEWEST, true),
        stayConnected = prefs.getBoolean(STAY_CONNECTED, true),
        retentionDays = prefs.getInt(RETENTION, 30),
        onboardingDone = prefs.getBoolean(ONBOARDED, false),
        remoteEnabled = prefs.getBoolean(REMOTE, false),
        instantCapture = prefs.getBoolean(INSTANT_CAPTURE, false),
        forwardCodes = prefs.getBoolean(FORWARD_CODES, true),
        codesHidden = prefs.getBoolean(CODES_HIDDEN, false),
    )

    @Synchronized
    fun update(transform: (AppSettings) -> AppSettings) {
        val next = transform(_state.value)
        prefs.edit {
            putBoolean(PAUSED, next.paused)
            putBoolean(AUTO_APPLY, next.autoApply)
            putBoolean(SYNC_IMAGES, next.syncImages)
            putBoolean(SEND_ON_OPEN, next.sendOnOpen)
            putBoolean(COPY_NEWEST, next.copyNewestOnOpen)
            putBoolean(STAY_CONNECTED, next.stayConnected)
            putInt(RETENTION, next.retentionDays)
            putBoolean(ONBOARDED, next.onboardingDone)
            putBoolean(REMOTE, next.remoteEnabled)
            putBoolean(INSTANT_CAPTURE, next.instantCapture)
            putBoolean(FORWARD_CODES, next.forwardCodes)
            putBoolean(CODES_HIDDEN, next.codesHidden)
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

    private companion object {
        const val PAUSED = "paused"
        const val AUTO_APPLY = "autoApply"
        const val SYNC_IMAGES = "syncImages"
        const val SEND_ON_OPEN = "sendOnOpen"
        const val COPY_NEWEST = "copyNewestOnOpen"
        const val STAY_CONNECTED = "stayConnected"
        const val RETENTION = "retentionDays"
        const val ONBOARDED = "onboardingDone"
        const val REMOTE = "remoteEnabled"
        const val INSTANT_CAPTURE = "instantCapture"
        const val FORWARD_CODES = "forwardCodes"
        const val CODES_HIDDEN = "codesHidden"
        const val CODES_HIDDEN_NOTIFIED = "codesHiddenNotified"
        const val CLIPBOARD_STAMP = "clipboardStamp"
        const val APPLIED_TS = "clipboardOrderingTs"
    }
}
