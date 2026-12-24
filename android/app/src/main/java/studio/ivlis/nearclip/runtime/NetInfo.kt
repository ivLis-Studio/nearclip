package studio.ivlis.nearclip.runtime

import android.content.Context
import android.net.ConnectivityManager
import android.net.LinkProperties
import android.net.Network
import android.net.NetworkCapabilities
import android.os.Build
import kotlinx.serialization.json.add
import kotlinx.serialization.json.addJsonObject
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put
import kotlinx.serialization.json.putJsonArray
import java.net.Inet4Address
import java.net.NetworkInterface

/**
 * The device's interfaces and default route for the embedded Tailscale node (tailnet/README.md, NetInfo).
 * Go cannot enumerate interfaces inside the Android app sandbox (tailscale/tailscale#17311), Java can.
 */
object NetInfo {
    /** Whether the phone has a network at all: Wi-Fi, mobile data or a cable. */
    fun isConnected(context: Context): Boolean =
        runCatching { context.getSystemService(ConnectivityManager::class.java)?.activeNetwork != null }.getOrDefault(true)

    /** Whether the system reports the default network as metered: mobile data, or the hotspot of another phone (PROTOCOL §14.6). */
    fun isMetered(context: Context): Boolean = runCatching {
        context.getSystemService(ConnectivityManager::class.java)?.let { it.getNetworkCapabilities(it.activeNetwork) }?.let(::isMetered)
    }.getOrNull() ?: false

    /** An operator can lift the metering for a while, which counts like Wi-Fi (Android 11+). */
    private fun isMetered(caps: NetworkCapabilities): Boolean = !caps.hasCapability(NetworkCapabilities.NET_CAPABILITY_NOT_METERED) &&
        !(Build.VERSION.SDK_INT >= 30 && caps.hasCapability(NetworkCapabilities.NET_CAPABILITY_TEMPORARILY_NOT_METERED))

    fun json(context: Context): String {
        val cm = context.getSystemService(ConnectivityManager::class.java)
        val lp = runCatching { cm?.getLinkProperties(cm.activeNetwork) }.getOrNull()
        val defaultIf = lp?.interfaceName ?: ""
        val gateway = lp?.routes?.firstOrNull { it.isDefaultRoute && it.gateway is Inet4Address }?.gateway?.hostAddress ?: ""
        val interfaces = runCatching { NetworkInterface.getNetworkInterfaces()?.toList() }.getOrNull().orEmpty()
        return buildJsonObject {
            putJsonArray("interfaces") {
                for (nif in interfaces) {
                    val addrs = runCatching {
                        nif.interfaceAddresses.mapNotNull { ia ->
                            ia.address?.hostAddress?.substringBefore('%')?.let { "$it/${ia.networkPrefixLength}" }
                        }
                    }.getOrDefault(emptyList())
                    addJsonObject {
                        put("name", nif.name)
                        put("index", nif.index)
                        put("mtu", runCatching { nif.mtu }.getOrDefault(1500))
                        put("up", runCatching { nif.isUp }.getOrDefault(false))
                        put("loopback", runCatching { nif.isLoopback }.getOrDefault(false))
                        put("pointToPoint", runCatching { nif.isPointToPoint }.getOrDefault(false))
                        put("multicast", runCatching { nif.supportsMulticast() }.getOrDefault(false))
                        putJsonArray("addrs") { addrs.forEach { add(it) } }
                    }
                }
            }
            put("defaultInterface", defaultIf)
            put("gateway", gateway)
        }.toString()
    }

    /** Calls [onChange] whenever the default network or its addresses change, and [onMetered] when a network is metered and the one before was not, or the other way round. */
    fun watch(context: Context, onMetered: (Boolean) -> Unit, onChange: () -> Unit) {
        val cm = context.getSystemService(ConnectivityManager::class.java) ?: return
        runCatching {
            cm.registerDefaultNetworkCallback(object : ConnectivityManager.NetworkCallback() {
                private var metered: Boolean? = null

                override fun onAvailable(network: Network) = onChange()
                override fun onLost(network: Network) = onChange()
                override fun onLinkPropertiesChanged(network: Network, lp: LinkProperties) = onChange()

                // Comes with every new network, and with every change of the signal.
                override fun onCapabilitiesChanged(network: Network, caps: NetworkCapabilities) {
                    val now = isMetered(caps)
                    if (now == metered) return
                    metered = now
                    onMetered(now)
                }
            })
        }
    }
}
