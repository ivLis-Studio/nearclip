package studio.ivlis.nearclip.runtime

import android.app.KeyguardManager
import android.content.Context
import android.os.SystemClock
import androidx.annotation.StringRes
import androidx.biometric.BiometricManager
import androidx.biometric.BiometricManager.Authenticators.BIOMETRIC_WEAK
import androidx.biometric.BiometricManager.Authenticators.DEVICE_CREDENTIAL
import androidx.biometric.BiometricPrompt
import androidx.core.content.ContextCompat
import androidx.fragment.app.FragmentActivity
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import studio.ivlis.nearclip.R

/**
 * App lock (DESIGN §7.3): history, devices and settings ask for biometrics or the screen lock once Nearclip has been in the
 * background for the chosen time (and after a cold start). While locked, notifications and the widget hide clip contents.
 * Sending from the share sheet, the tile, the widget button and notification actions keeps working.
 */
class AppLock(private val context: Context, private val settings: SettingsStore) {
    private val _locked = MutableStateFlow(settings.value.appLock)
    val locked: StateFlow<Boolean> = _locked.asStateFlow()

    /** elapsedRealtime when the app went to the background; null while it is in the foreground. */
    @Volatile private var backgroundSince: Long? = null
    /** The system prompt is up: its credential screen sends Nearclip to the background without counting. */
    @Volatile private var authenticating = false
    /** The user dismissed the prompt: it waits for "Unlock" until Nearclip goes to the background again. */
    @Volatile private var declined = false
    /** elapsedRealtime of the last time the user confirmed. */
    private var confirmedAt: Long? = null

    /** Biometrics or a screen lock is set up, so the lock can be opened again. */
    fun available(): Boolean {
        val biometric = runCatching { BiometricManager.from(context).canAuthenticate(AUTHENTICATORS) == BiometricManager.BIOMETRIC_SUCCESS }
            .getOrDefault(false)
        return biometric || context.getSystemService(KeyguardManager::class.java)?.isDeviceSecure == true
    }

    fun onBackground() {
        if (authenticating) return
        declined = false
        if (backgroundSince == null) backgroundSince = SystemClock.elapsedRealtime()
    }

    fun onForeground() {
        if (due()) _locked.value = true
        backgroundSince = null
    }

    private fun due(): Boolean {
        val s = settings.value
        val since = backgroundSince ?: return false
        return s.appLock && SystemClock.elapsedRealtime() - since >= s.lockAfterMinutes * 60_000L
    }

    /** Notifications hide clip contents while Nearclip is locked or would be when opened (DESIGN §7.3). */
    fun hidesContents(): Boolean = settings.value.appLock && (_locked.value || due())

    fun setEnabled(on: Boolean) {
        settings.update { it.copy(appLock = on) }
        if (!on) _locked.value = false
    }

    /** The prompt that opens by itself when Nearclip is shown locked, unless the user just dismissed it. */
    fun autoAuthenticate(activity: FragmentActivity) {
        if (!declined) authenticate(activity)
    }

    /** Shows the system prompt (biometrics or the device screen lock); without either, the lock simply opens. */
    fun authenticate(activity: FragmentActivity) {
        if (!_locked.value) return
        if (!available()) {
            _locked.value = false
            return
        }
        prompt(activity, R.string.app_lock_locked) { _locked.value = false }
    }

    /**
     * Before a backup or a restore, which concern all of the history at once (DESIGN §9.11): with App lock on the same prompt, unless
     * the user has just answered it to get in.
     */
    fun confirm(activity: FragmentActivity, onConfirmed: () -> Unit) {
        val justConfirmed = confirmedAt?.let { SystemClock.elapsedRealtime() - it < JUST_CONFIRMED_MS } == true
        if (!settings.value.appLock || justConfirmed || !available()) onConfirmed() else prompt(activity, R.string.backup_title, onConfirmed)
    }

    /** [reason]: what it asks for. */
    private fun prompt(activity: FragmentActivity, @StringRes reason: Int, onConfirmed: () -> Unit) {
        if (authenticating) return
        authenticating = true
        val callback = object : BiometricPrompt.AuthenticationCallback() {
            override fun onAuthenticationSucceeded(result: BiometricPrompt.AuthenticationResult) {
                authenticating = false
                backgroundSince = null
                confirmedAt = SystemClock.elapsedRealtime()
                onConfirmed()
            }

            override fun onAuthenticationError(errorCode: Int, errString: CharSequence) {
                authenticating = false
                backgroundSince = null
                if (errorCode == BiometricPrompt.ERROR_USER_CANCELED || errorCode == BiometricPrompt.ERROR_NEGATIVE_BUTTON) declined = true
                // Biometrics and the screen lock were removed meanwhile: nothing could open the lock again.
                if (!available()) _locked.value = false
            }
        }
        val info = BiometricPrompt.PromptInfo.Builder()
            .setTitle(activity.getString(R.string.app_lock_unlock))
            .setSubtitle(activity.getString(reason))
            // With DEVICE_CREDENTIAL there is no negative button; BIOMETRIC_WEAK | DEVICE_CREDENTIAL works on every API level.
            .setAllowedAuthenticators(AUTHENTICATORS)
            .build()
        try {
            BiometricPrompt(activity, ContextCompat.getMainExecutor(activity), callback).authenticate(info)
        } catch (_: Exception) {
            authenticating = false
        }
    }

    companion object {
        /** Strong + device credential is not allowed on API 28–29 and credential alone not below 30: weak + credential is. */
        const val AUTHENTICATORS = BIOMETRIC_WEAK or DEVICE_CREDENTIAL
        private const val JUST_CONFIRMED_MS = 30_000L
    }
}
