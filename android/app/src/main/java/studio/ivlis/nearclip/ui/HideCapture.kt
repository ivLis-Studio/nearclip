package studio.ivlis.nearclip.ui

import android.view.WindowManager
import androidx.activity.ComponentActivity
import androidx.lifecycle.lifecycleScope
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.launch
import studio.ivlis.nearclip.runtime.SettingsStore

/**
 * "Hide Nearclip in screen sharing" (DESIGN §8.8): keeps this activity out of screenshots, recordings and shared screens while
 * the setting is on, also when it changes. Dialogs, sheets and menus are windows of their own and take the flag over from it.
 */
fun ComponentActivity.followHideCapture(settings: SettingsStore) {
    fun apply(hide: Boolean) = window.setFlags(if (hide) WindowManager.LayoutParams.FLAG_SECURE else 0, WindowManager.LayoutParams.FLAG_SECURE)
    apply(settings.value.hideCapture)
    lifecycleScope.launch { settings.state.map { it.hideCapture }.distinctUntilChanged().collect { apply(it) } }
}
