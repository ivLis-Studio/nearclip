package studio.ivlis.nearclip.runtime

import android.Manifest
import android.app.AppOpsManager
import android.content.Context
import android.content.pm.PackageManager
import android.os.Build
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

/**
 * Whether Nearclip may use the network it is on (DESIGN §12.7). Since Android 17 that takes a permission, from the same group as the ones for Bluetooth. Without it Android
 * drops what goes to devices on the same network and what comes from them, and tells nobody: an attempt to connect ends after its time, and the listener stays silent. A search
 * would open a dialog of the system, so there must be none.
 */
class LocalNetwork(private val context: Context) {
    private val _isAllowed = MutableStateFlow(isAllowed(context))
    val isAllowed: StateFlow<Boolean> = _isAllowed.asStateFlow()

    init {
        // It can also be allowed in the settings of the system, while Nearclip is in the background. When it is taken away there, Android ends Nearclip.
        if (Build.VERSION.SDK_INT >= 37) AppOpsManager.permissionToOp(Manifest.permission.ACCESS_LOCAL_NETWORK)?.let { op ->
            context.getSystemService(AppOpsManager::class.java)?.startWatchingMode(op, context.packageName) { _, _ -> look() }
        }
    }

    /** The user may have decided something else. */
    fun look() {
        _isAllowed.value = isAllowed(context)
    }

    companion object {
        fun isAllowed(context: Context): Boolean =
            Build.VERSION.SDK_INT < 37 || context.checkSelfPermission(Manifest.permission.ACCESS_LOCAL_NETWORK) == PackageManager.PERMISSION_GRANTED

        /** What has to be asked for. */
        fun missing(context: Context): Array<String> = if (isAllowed(context)) emptyArray() else arrayOf(Manifest.permission.ACCESS_LOCAL_NETWORK)
    }
}
