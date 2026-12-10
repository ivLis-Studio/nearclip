package studio.ivlis.nearclip.runtime

import android.content.Context
import android.net.nsd.NsdManager
import android.net.nsd.NsdServiceInfo
import android.net.wifi.WifiManager
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.os.ext.SdkExtensions
import studio.ivlis.nearclip.core.engine.DiscoveredService
import studio.ivlis.nearclip.core.engine.EngineConfig
import studio.ivlis.nearclip.core.engine.NearclipEngine
import studio.ivlis.nearclip.core.model.Endpoint
import java.net.Inet4Address
import java.net.InetAddress
import java.util.ArrayDeque
import java.util.concurrent.Executors

/**
 * DNS-SD for PROTOCOL §2. Advertising and established TCP connections do not depend on holding the app's
 * multicast lock. All entry points are main-thread only.
 */
class Discovery(private val context: Context, private val engine: NearclipEngine) {
    data class Advert(val name: String, val id: String, val platform: String, val groupTag: String, val pairing: Boolean, val port: Int)

    private val nsd: NsdManager? = context.getSystemService(NsdManager::class.java)
    private val wifi: WifiManager? = context.applicationContext.getSystemService(WifiManager::class.java)
    private val multicast = wifi?.createMulticastLock("nearclip")?.apply { setReferenceCounted(false) }
    private val systemManagesForegroundMulticast =
        Build.VERSION.SDK_INT >= 33 && SdkExtensions.getExtensionVersion(Build.VERSION_CODES.TIRAMISU) >= 7
    private val main = Handler(Looper.getMainLooper())
    private val executor = Executors.newSingleThreadExecutor { r -> Thread(r, "nearclip-nsd").apply { isDaemon = true } }

    private var advert: Advert? = null
    private var registration: NsdManager.RegistrationListener? = null
    private var browsing: NsdManager.DiscoveryListener? = null
    private val ids = HashMap<String, String>()
    private val infoCallbacks = HashMap<String, Any>()
    private val resolveQueue = ArrayDeque<NsdServiceInfo>()
    private var resolving = false
    private var foreground = false
    private var reconnecting = false
    private val closeReconnectWindow = Runnable {
        setMulticastHeld(false)
        main.postDelayed(openReconnectWindow, RECONNECT_INTERVAL_MS - RECONNECT_WINDOW_MS)
    }
    private val openReconnectWindow = Runnable { refreshMulticast() }

    /** Avoid scanning for nearby devices on an idle, unpaired installation. */
    fun update(desired: Advert?, foreground: Boolean, hasPeers: Boolean, missingPeer: Boolean) {
        if (desired != advert) {
            unregister()
            advert = desired
            if (desired != null) register(desired)
        }
        val needsBrowse = desired != null && (foreground || hasPeers)
        val wasBrowsing = browsing != null
        val wasForeground = this.foreground
        val wasReconnecting = reconnecting
        this.foreground = foreground
        reconnecting = needsBrowse && !foreground && missingPeer
        if (needsBrowse && browsing == null) startBrowsing()
        if (!needsBrowse && browsing != null) stopBrowsing()
        if (wasBrowsing != (browsing != null) || wasForeground != foreground || wasReconnecting != reconnecting) {
            refreshMulticast()
        }
    }

    /** Give saved devices a fresh discovery window when the phone changes networks. */
    fun networkChanged() {
        if (reconnecting) refreshMulticast()
    }

    private fun refreshMulticast() {
        main.removeCallbacks(closeReconnectWindow)
        main.removeCallbacks(openReconnectWindow)
        when {
            browsing == null -> setMulticastHeld(false)
            foreground -> setMulticastHeld(!systemManagesForegroundMulticast)
            reconnecting -> {
                // An offline device must not leave the Wi-Fi receive filter disabled indefinitely.
                setMulticastHeld(true)
                main.postDelayed(closeReconnectWindow, RECONNECT_WINDOW_MS)
            }
            else -> setMulticastHeld(false)
        }
    }

    private fun setMulticastHeld(hold: Boolean) {
        val lock = multicast ?: return
        runCatching {
            if (hold && !lock.isHeld) lock.acquire()
            if (!hold && lock.isHeld) lock.release()
        }.onFailure { engine.log("DNS-SD multicast lock failed: ${it.message}") }
    }

    private fun register(a: Advert) {
        val nsd = nsd ?: return
        val info = NsdServiceInfo().apply {
            serviceName = truncateUtf8(a.name.ifBlank { "Nearclip" }, 63)
            serviceType = EngineConfig.SERVICE_TYPE
            port = a.port
            setAttribute("v", "1")
            setAttribute("id", a.id)
            setAttribute("nm", truncateUtf8(a.name, 60))
            setAttribute("pf", a.platform)
            setAttribute("gt", a.groupTag)
            if (a.pairing) setAttribute("pm", "1")
        }
        val listener = object : NsdManager.RegistrationListener {
            override fun onServiceRegistered(info: NsdServiceInfo) {}
            override fun onRegistrationFailed(info: NsdServiceInfo, errorCode: Int) {
                engine.log("DNS-SD registration failed: ${errorCode}")
            }
            override fun onServiceUnregistered(info: NsdServiceInfo) {}
            override fun onUnregistrationFailed(info: NsdServiceInfo, errorCode: Int) {}
        }
        try {
            nsd.registerService(info, NsdManager.PROTOCOL_DNS_SD, listener)
            registration = listener
        } catch (e: Exception) {
            engine.log("DNS-SD registration failed: ${e.message}")
        }
    }

    private fun unregister() {
        val l = registration ?: return
        registration = null
        try { nsd?.unregisterService(l) } catch (_: Exception) {}
    }

    private fun startBrowsing() {
        val nsd = nsd ?: return
        val listener = object : NsdManager.DiscoveryListener {
            override fun onDiscoveryStarted(serviceType: String) {}
            override fun onDiscoveryStopped(serviceType: String) {}
            override fun onStartDiscoveryFailed(serviceType: String, errorCode: Int) {
                main.post { if (browsing === this) stopBrowsing() }
                engine.log("DNS-SD browse failed: ${errorCode}")
            }
            override fun onStopDiscoveryFailed(serviceType: String, errorCode: Int) {}
            override fun onServiceFound(info: NsdServiceInfo) { main.post { if (browsing === this) resolve(info) } }
            override fun onServiceLost(info: NsdServiceInfo) { main.post { if (browsing === this) lost(info.serviceName) } }
        }
        try {
            nsd.discoverServices(EngineConfig.SERVICE_TYPE, NsdManager.PROTOCOL_DNS_SD, listener)
            browsing = listener
        } catch (e: Exception) {
            engine.log("DNS-SD browse failed: ${e.message}")
        }
    }

    private fun stopBrowsing() {
        val l = browsing ?: return
        browsing = null
        try { nsd?.stopServiceDiscovery(l) } catch (_: Exception) {}
        if (Build.VERSION.SDK_INT >= 34) for (cb in infoCallbacks.values) {
            try { nsd?.unregisterServiceInfoCallback(cb as NsdManager.ServiceInfoCallback) } catch (_: Exception) {}
        }
        infoCallbacks.clear()
        resolveQueue.clear()
        ids.clear()
        engine.clearDiscovered()
        refreshMulticast()
    }

    private fun lost(serviceName: String) {
        if (Build.VERSION.SDK_INT >= 34) {
            (infoCallbacks.remove(serviceName) as? NsdManager.ServiceInfoCallback)?.let { cb ->
                try { nsd?.unregisterServiceInfoCallback(cb) } catch (_: Exception) {}
            }
        }
        ids.remove(serviceName)?.let { engine.onServiceLost(it) }
    }

    private fun resolve(info: NsdServiceInfo) {
        val nsd = nsd ?: return
        if (Build.VERSION.SDK_INT >= 34) {
            if (infoCallbacks.containsKey(info.serviceName)) return
            val cb = object : NsdManager.ServiceInfoCallback {
                override fun onServiceInfoCallbackRegistrationFailed(errorCode: Int) {}
                override fun onServiceUpdated(si: NsdServiceInfo) {
                    main.post { if (infoCallbacks[info.serviceName] === this) resolved(si) }
                }
                override fun onServiceLost() {
                    main.post { if (infoCallbacks[info.serviceName] === this) lost(info.serviceName) }
                }
                override fun onServiceInfoCallbackUnregistered() {}
            }
            try {
                nsd.registerServiceInfoCallback(info, executor, cb)
                infoCallbacks[info.serviceName] = cb
            } catch (_: Exception) {
            }
        } else {
            resolveQueue.add(info)
            pumpResolve()
        }
    }

    @Suppress("DEPRECATION")
    private fun pumpResolve() {
        if (resolving) return
        val next = resolveQueue.pollFirst() ?: return
        val nsd = nsd ?: return
        val browse = browsing ?: return
        resolving = true
        try {
            nsd.resolveService(next, object : NsdManager.ResolveListener {
                override fun onResolveFailed(info: NsdServiceInfo, errorCode: Int) {
                    main.post {
                        resolving = false
                        if (browsing === browse && errorCode == NsdManager.FAILURE_ALREADY_ACTIVE) {
                            main.postDelayed({ if (browsing === browse) { resolveQueue.add(info); pumpResolve() } }, 300)
                        }
                        pumpResolve()
                    }
                }
                override fun onServiceResolved(info: NsdServiceInfo) {
                    main.post {
                        resolving = false
                        if (browsing === browse) resolved(info)
                        pumpResolve()
                    }
                }
            })
        } catch (_: Exception) {
            resolving = false
        }
    }

    @Suppress("DEPRECATION")
    private fun resolved(si: NsdServiceInfo) {
        if (browsing == null) return
        val attrs = si.attributes ?: return
        fun attr(k: String) = attrs[k]?.let { String(it, Charsets.UTF_8) }
        if (attr("v") != "1") return
        val id = attr("id")?.lowercase() ?: return
        if (id == engine.deviceId) return
        val hosts: List<InetAddress> = if (Build.VERSION.SDK_INT >= 34) si.hostAddresses else listOfNotNull(si.host)
        val port = si.port
        if (port !in 1..65535) return
        val endpoints = hosts.sortedBy { if (it is Inet4Address) 0 else 1 }
            .mapNotNull { a -> a.hostAddress?.let { h -> runCatching { Endpoint(h, port) }.getOrNull() } }
        if (endpoints.isEmpty()) return
        ids[si.serviceName] = id
        engine.onServiceDiscovered(
            DiscoveredService(
                id = id,
                name = attr("nm")?.takeIf { it.isNotBlank() } ?: si.serviceName,
                platform = attr("pf") ?: "",
                groupTag = attr("gt")?.lowercase() ?: "",
                pairingMode = attr("pm") == "1",
                endpoints = endpoints,
            ),
        )
    }

    companion object {
        private const val RECONNECT_WINDOW_MS = 20_000L
        private const val RECONNECT_INTERVAL_MS = 300_000L

        fun truncateUtf8(s: String, limit: Int): String {
            val out = StringBuilder()
            var used = 0
            var i = 0
            while (i < s.length) {
                val cp = s.codePointAt(i)
                val chars = Character.charCount(cp)
                val n = String(Character.toChars(cp)).toByteArray(Charsets.UTF_8).size
                if (used + n > limit) break
                out.appendCodePoint(cp)
                used += n
                i += chars
            }
            return out.toString()
        }
    }
}
