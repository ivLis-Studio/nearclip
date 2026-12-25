package studio.ivlis.nearclip.ui

import android.content.ContentResolver
import android.content.Context
import android.content.Intent
import android.os.Build
import android.os.Bundle
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.wrapContentSize
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.focus.focusTarget
import androidx.compose.ui.unit.dp
import androidx.core.splashscreen.SplashScreen.Companion.installSplashScreen
import androidx.fragment.app.FragmentActivity
import androidx.lifecycle.lifecycleScope
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.flow.receiveAsFlow
import kotlinx.coroutines.launch
import studio.ivlis.nearclip.core.pairing.PairingUri
import studio.ivlis.nearclip.runtime.Nearclip
import studio.ivlis.nearclip.ui.theme.NearclipTheme

/**
 * The single activity: history, devices, pairing and settings; handles nearclip://pair links and .nearclip backups. A
 * FragmentActivity for App lock's BiometricPrompt.
 */
class MainActivity : FragmentActivity() {
    private val routeRequests = Channel<String>(Channel.BUFFERED)
    private var checkOnFocus = false
    private lateinit var runtime: Nearclip

    override fun onCreate(savedInstanceState: Bundle?) {
        installSplashScreen()
        enableEdgeToEdge()
        super.onCreate(savedInstanceState)
        runtime = Nearclip.get(this)
        followHideCapture(runtime.settings)
        if (savedInstanceState == null) handleIntent(intent)
        // With App lock on, the recent-apps preview does not show history either (Android 13+).
        if (Build.VERSION.SDK_INT >= 33) lifecycleScope.launch {
            runtime.settings.state.map { it.appLock }.distinctUntilChanged().collect { setRecentsScreenshotEnabled(!it) }
        }
        setContent {
            NearclipTheme {
                // Android 8 always gives the focus to something. Without this it would be the search field, which brings up the keyboard.
                if (Build.VERSION.SDK_INT < 28) Box(Modifier.wrapContentSize(Alignment.TopStart).size(1.dp).focusTarget())
                NearclipRoot(runtime, routeRequests.receiveAsFlow())
            }
        }
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        setIntent(intent)
        handleIntent(intent)
    }

    override fun onStart() {
        super.onStart()
        runtime.setUiVisible(true)
        checkOnFocus = true
        if (runtime.settings.value.onboardingDone) runtime.ensureService()
    }

    override fun onStop() {
        runtime.setUiVisible(false, isChangingConfigurations)
        super.onStop()
    }

    override fun onWindowFocusChanged(hasFocus: Boolean) {
        super.onWindowFocusChanged(hasFocus)
        if (!hasFocus) return
        // Android only lets the focused app read the clipboard: this is where "send on open" happens.
        runtime.onFocus()
        if (checkOnFocus) {
            checkOnFocus = false
            runtime.onAppOpened()
        }
    }

    private fun handleIntent(intent: Intent?) {
        intent ?: return
        if (intent.action == Intent.ACTION_VIEW) {
            val data = intent.data
            if (data?.scheme == ContentResolver.SCHEME_CONTENT) {
                // From the recent apps it would come again, without the permission to read it.
                if (intent.flags and Intent.FLAG_ACTIVITY_LAUNCHED_FROM_HISTORY == 0) runtime.backups.request(data)
            } else {
                val uri = data?.toString()?.let { PairingUri.parse(it) }
                if (uri != null) runtime.openPairingLink(uri)
            }
        }
        intent.getStringExtra(EXTRA_ROUTE)?.let { routeRequests.trySend(it) }
    }

    companion object {
        const val EXTRA_ROUTE = "studio.ivlis.nearclip.extra.ROUTE"

        fun routeIntent(context: Context, route: String): Intent =
            Intent(context, MainActivity::class.java).putExtra(EXTRA_ROUTE, route).addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP)
    }
}
