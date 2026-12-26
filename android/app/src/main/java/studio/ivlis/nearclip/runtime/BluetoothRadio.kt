package studio.ivlis.nearclip.runtime

import android.Manifest
import android.annotation.SuppressLint
import android.bluetooth.BluetoothAdapter
import android.bluetooth.BluetoothDevice
import android.bluetooth.BluetoothGatt
import android.bluetooth.BluetoothGattCallback
import android.bluetooth.BluetoothGattCharacteristic
import android.bluetooth.BluetoothGattDescriptor
import android.bluetooth.BluetoothGattServer
import android.bluetooth.BluetoothGattServerCallback
import android.bluetooth.BluetoothGattService
import android.bluetooth.BluetoothManager
import android.bluetooth.BluetoothProfile
import android.bluetooth.BluetoothStatusCodes
import android.bluetooth.le.AdvertiseCallback
import android.bluetooth.le.AdvertiseData
import android.bluetooth.le.AdvertiseSettings
import android.bluetooth.le.ScanCallback
import android.bluetooth.le.ScanFilter
import android.bluetooth.le.ScanResult
import android.bluetooth.le.ScanSettings
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.PackageManager
import android.os.Build
import android.os.ParcelUuid
import android.os.SystemClock
import androidx.core.content.ContextCompat
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.collectLatest
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.joinAll
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeoutOrNull
import studio.ivlis.nearclip.core.crypto.Hex
import studio.ivlis.nearclip.core.engine.EngineSnapshot
import studio.ivlis.nearclip.core.engine.NearclipEngine
import studio.ivlis.nearclip.core.nearby.NearbyBridge
import studio.ivlis.nearclip.core.nearby.NearbyFinder
import studio.ivlis.nearclip.core.nearby.NearbyLink
import studio.ivlis.nearclip.core.nearby.NearbyPlan
import studio.ivlis.nearclip.core.nearby.NearbyValues
import java.util.UUID
import java.util.concurrent.CompletableFuture
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.TimeoutException
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicInteger

/** What keeps the connection over Bluetooth from working, on a phone that can do it (DESIGN §11.12). */
enum class BluetoothProblem { OFF, DENIED }

/**
 * Tells the other members over Bluetooth that this phone is there, looks for them and connects to them (PROTOCOL §16.10). [NearbyBridge] carries what goes over the
 * connections. Nothing of it runs until the user turns it on. Then one loop starts and ends everything, away from the main thread, and what Android cannot do at the
 * moment is tried again later. Android calls back on threads of its own, where nothing may wait.
 */
// The loop looks for the permissions before anything else.
@SuppressLint("MissingPermission")
class BluetoothRadio(
    private val context: Context,
    private val engine: NearclipEngine,
    settings: StateFlow<AppSettings>,
    /** Somebody looks at Nearclip. Only then it looks for others (§16.10). */
    private val isOpen: StateFlow<Boolean>,
    private val scope: CoroutineScope,
) {
    private val system: BluetoothManager? by lazy { context.getSystemService(BluetoothManager::class.java) }
    private val wakes = Channel<Unit>(Channel.CONFLATED)
    private val _problem = MutableStateFlow<BluetoothProblem?>(null)
    /** What is in the way. Null when there is nothing, and while it is turned off. */
    val problem: StateFlow<BluetoothProblem?> = _problem.asStateFlow()

    private val finder = NearbyFinder<BluetoothDevice>()
    private val calls = ConcurrentHashMap<BluetoothDevice, Call>()
    private val opening = AtomicInteger()
    @Volatile private var plan: NearbyPlan? = null
    @Volatile private var bridge: NearbyBridge? = null
    @Volatile private var startsAgain = false
    @Volatile private var noted: String? = null

    // Only the loop uses these. The times say when something that did not work is tried again.
    private var offer: Offer? = null
    private var advert: Advert? = null
    private var search: Search? = null
    private var offerAgain = 0L
    private var advertAgain = 0L
    private var searchAgain = 0L
    private var missingSince: Long? = null
    private val searches = ArrayDeque<Long>()

    /** Bluetooth goes off or on. What ran before is dead then, and Android does not say so of everything. */
    private val changes = object : BroadcastReceiver() {
        override fun onReceive(context: Context, intent: Intent) {
            startsAgain = true
            wake()
        }
    }

    init {
        if (isSupported(context)) scope.launch {
            // Whoever turns it off and on again waits until the others have heard of the end.
            settings.map { it.nearby }.distinctUntilChanged().collectLatest { isOn -> if (isOn) withContext(Dispatchers.IO) { run() } }
        }
    }

    /** Something may be different now, the permission for example. */
    fun wake() {
        wakes.trySend(Unit)
    }

    // ---------------------------------------------------------------- the loop

    /** What it depends on in the engine. */
    private data class Around(val tag: String, val isRunning: Boolean, val members: Set<String>, val online: Set<String>) {
        constructor(snap: EngineSnapshot) : this(snap.groupTag, snap.running && !snap.paused, snap.otherMembers.mapTo(HashSet()) { it.id }, snap.online)
    }

    /** Until it is turned off. */
    private suspend fun run() {
        try {
            // To Android, Bluetooth is an app of its own, so the receiver has to be open to others. None of them may send this.
            ContextCompat.registerReceiver(context, changes, IntentFilter(BluetoothAdapter.ACTION_STATE_CHANGED), ContextCompat.RECEIVER_EXPORTED)
            coroutineScope {
                launch { combine(isOpen, engine.state.map(::Around).distinctUntilChanged()) { _, _ -> }.collect { wake() } }
                while (true) {
                    // No error may end the loop: the next time everything can be different.
                    try {
                        look()
                    } catch (e: CancellationException) {
                        throw e
                    } catch (e: Exception) {
                        note(e)
                    }
                    withTimeoutOrNull(if (isOpen.value) STEP_MS else LATER_MS) { wakes.receive() }
                }
            }
        } finally {
            withContext(NonCancellable) { stop() }
            runCatching { context.unregisterReceiver(changes) }
            _problem.value = null
        }
    }

    /** Whenever something changes, and every three seconds while Nearclip is open: may it run, are there other members, another key, the next day? */
    private suspend fun look() {
        val problem = when {
            needsPermission(context) -> BluetoothProblem.DENIED
            system?.adapter?.isEnabled != true -> BluetoothProblem.OFF
            else -> null
        }
        _problem.value = problem
        if (startsAgain) {
            startsAgain = false
            stop()
        }
        val next = if (problem == null) engine.nearbyPlan() else null
        // Who is connected hears of the end before the service goes, and comes back to the new one.
        if (next == null || offer.let { it != null && it.service != next.service }) stop()
        plan = next ?: return
        if (bridge == null) bridge = NearbyBridge(engine, ::call)
        // When two call each other, the slower one gives up.
        calls.values.forEach { if (!it.isReady && it.member !in next.missing) it.close() }
        serve(next)
        advertise(next)
        searchFor(next)
    }

    /** Hangs up on everybody, and offers and looks for nothing any more. */
    private suspend fun stop() {
        plan = null
        searchFor(null)
        advertise(null)
        bridge?.close()
        bridge = null
        calls.values.forEach { it.close() }
        offer?.close()
        offer = null
        offerAgain = 0
        advertAgain = 0
        searchAgain = 0
    }

    /** Android throws when Bluetooth goes off or a permission is taken away in the middle of something. The next look finds out what it was. */
    private inline fun attempt(step: () -> Boolean): Boolean = try {
        step()
    } catch (e: Exception) {
        note(e)
        false
    }

    /** The same thing goes wrong every time as long as nothing changes. It is written down once. */
    private fun note(what: String) {
        if (what == noted) return
        noted = what
        engine.log("bluetooth: $what")
    }

    private fun note(e: Exception) = note("${e.javaClass.simpleName}: ${e.message}")

    // ---------------------------------------------------------------- being found

    /** Offers the service of the day. */
    private suspend fun serve(plan: NearbyPlan) {
        if (offer != null || now() < offerAgain) return
        val next = Offer(plan.service)
        if (next.open()) {
            offer = next
        } else {
            next.close()
            offerAgain = now() + LATER_MS
        }
    }

    private inner class Advert(val mode: Int) : AdvertiseCallback() {
        @Volatile var hasFailed = false

        override fun onStartFailure(errorCode: Int) {
            note("advertising fails: $errorCode")
            hasFailed = true
            wake()
        }
    }

    /**
     * Says that this phone is there. While everybody is connected nobody looks for it, and in the background it saves the power then. While Nearclip is open it goes on, once a
     * second: another device can have lost its network, and this phone only finds out when that one calls.
     */
    private fun advertise(plan: NearbyPlan?) {
        val isMissed = plan?.missing.orEmpty().isNotEmpty()
        val mode = when {
            plan == null || offer == null -> null
            isOpen.value && isMissed -> AdvertiseSettings.ADVERTISE_MODE_BALANCED
            isOpen.value || isMissed -> AdvertiseSettings.ADVERTISE_MODE_LOW_POWER
            else -> null
        }
        val last = advert
        if (last != null) {
            if (last.mode == mode && !last.hasFailed) return
            advert = null
            // Other apps can have taken all places there are.
            if (last.hasFailed) advertAgain = now() + LATER_MS
            attempt { system?.adapter?.bluetoothLeAdvertiser?.stopAdvertising(last) != null }
        }
        if (plan == null || mode == null || now() < advertAgain) return
        val service = ParcelUuid(plan.service)
        val next = Advert(mode)
        // The tag does not fit next to the service. It is in the answer that others get when they ask.
        val isStarted = attempt {
            system?.adapter?.bluetoothLeAdvertiser?.startAdvertising(
                AdvertiseSettings.Builder().setAdvertiseMode(mode).build(),
                AdvertiseData.Builder().addServiceUuid(service).build(),
                AdvertiseData.Builder().addServiceData(service, Hex.decode(plan.tag)).build(),
                next,
            ) != null
        }
        if (isStarted) advert = next else advertAgain = now() + LATER_MS
    }

    /** A device that has called this phone and wants to hear what comes from it. */
    private inner class Caller(val device: BluetoothDevice) {
        val steps = Steps()
    }

    /** The service of a day with the two ways to this phone and from it (§16.10), and those that have called it. */
    private inner class Offer(val service: UUID) : BluetoothGattServerCallback() {
        @Volatile private var server: BluetoothGattServer? = null
        private val from = BluetoothGattCharacteristic(FROM_ADVERTISER, BluetoothGattCharacteristic.PROPERTY_NOTIFY, 0)
        private val isThere = CompletableDeferred<Boolean>()
        private val callers = ConcurrentHashMap<String, Caller>()
        private val mtus = ConcurrentHashMap<String, Int>()
        /** What somebody still has to hear before the service goes. */
        private val goodbyes: MutableSet<Job> = ConcurrentHashMap.newKeySet()

        suspend fun open(): Boolean {
            from.addDescriptor(BluetoothGattDescriptor(SUBSCRIPTION, BluetoothGattDescriptor.PERMISSION_READ or BluetoothGattDescriptor.PERMISSION_WRITE))
            val offered = BluetoothGattService(service, BluetoothGattService.SERVICE_TYPE_PRIMARY)
            offered.addCharacteristic(BluetoothGattCharacteristic(TO_ADVERTISER, BluetoothGattCharacteristic.PROPERTY_WRITE, BluetoothGattCharacteristic.PERMISSION_WRITE))
            offered.addCharacteristic(from)
            return attempt {
                server = system?.openGattServer(context, this)
                server?.addService(offered) == true
            } && withTimeoutOrNull(PATIENCE_MS) { isThere.await() } == true
        }

        /** Not before everybody has heard of the end, if that does not take long. */
        suspend fun close() {
            withTimeoutOrNull(GOODBYE_MS) { goodbyes.toList().joinAll() }
            attempt { server?.close() != null }
        }

        override fun onServiceAdded(status: Int, service: BluetoothGattService) {
            isThere.complete(status == BluetoothGatt.GATT_SUCCESS)
        }

        override fun onConnectionStateChange(device: BluetoothDevice, status: Int, newState: Int) {
            if (newState != BluetoothProfile.STATE_DISCONNECTED) return
            leave(device)
            mtus.remove(device.address)
        }

        override fun onMtuChanged(device: BluetoothDevice, mtu: Int) {
            mtus[device.address] = mtu
        }

        /** Who calls wants to hear something, or nothing any more. */
        override fun onDescriptorWriteRequest(
            device: BluetoothDevice, requestId: Int, descriptor: BluetoothGattDescriptor, preparedWrite: Boolean, responseNeeded: Boolean, offset: Int, value: ByteArray?,
        ) {
            leave(device)
            if (value.contentEquals(BluetoothGattDescriptor.ENABLE_NOTIFICATION_VALUE)) callers[device.address] = Caller(device)
            if (responseNeeded) attempt { server?.sendResponse(device, requestId, BluetoothGatt.GATT_SUCCESS, offset, value) == true }
        }

        override fun onDescriptorReadRequest(device: BluetoothDevice, requestId: Int, offset: Int, descriptor: BluetoothGattDescriptor) {
            val value = if (callers.containsKey(device.address)) BluetoothGattDescriptor.ENABLE_NOTIFICATION_VALUE else BluetoothGattDescriptor.DISABLE_NOTIFICATION_VALUE
            attempt { server?.sendResponse(device, requestId, BluetoothGatt.GATT_SUCCESS, offset, value.drop(offset).toByteArray()) == true }
        }

        /** A value has come. The next one follows the answer to it. */
        override fun onCharacteristicWriteRequest(
            device: BluetoothDevice, requestId: Int, characteristic: BluetoothGattCharacteristic, preparedWrite: Boolean, responseNeeded: Boolean, offset: Int, value: ByteArray?,
        ) {
            val caller = callers[device.address]
            // A value always fits into one packet. Whoever sends parts of one is somebody else.
            val isTaken = caller != null && value != null && !preparedWrite && bridge?.receivedFrom(device.address, value) { Answer(caller) } == true
            // Who has not heard that the connection is over hears of it this way.
            if (responseNeeded) attempt { server?.sendResponse(device, requestId, if (isTaken) BluetoothGatt.GATT_SUCCESS else UNLIKELY_ERROR, offset, null) == true }
        }

        override fun onNotificationSent(device: BluetoothDevice, status: Int) {
            callers[device.address]?.steps?.done(Step.NOTIFY, status == BluetoothGatt.GATT_SUCCESS)
        }

        private fun leave(device: BluetoothDevice) {
            callers.remove(device.address)?.steps?.end()
            bridge?.left(device.address)
        }

        private fun notify(caller: Caller, value: ByteArray): Boolean = caller.steps.ask(Step.NOTIFY, PATIENCE_MS) {
            val server = server
            when {
                server == null -> false
                Build.VERSION.SDK_INT >= 33 -> server.notifyCharacteristicChanged(caller.device, from, false, value) == BluetoothStatusCodes.SUCCESS
                // All callers share the characteristic, and it holds the value until this one is on its way.
                else -> synchronized(from) { @Suppress("DEPRECATION") (from.setValue(value) && server.notifyCharacteristicChanged(caller.device, from, false)) }
            }
        }

        /** The way back to a device that has called. */
        private inner class Answer(private val caller: Caller) : NearbyLink {
            private val isClosed = AtomicBoolean()
            override val capacity: Int get() = NearbyValues.sizeFor(mtus[caller.device.address] ?: SMALLEST_MTU)

            override fun send(value: ByteArray): Boolean = !isClosed.get() && notify(caller, value)

            /** Only the other one can end a connection that it has opened. This asks for it. */
            override fun close() {
                if (isClosed.getAndSet(true)) return
                val goodbye = scope.launch(Dispatchers.IO) { notify(caller, NearbyValues.END) }
                goodbyes.add(goodbye)
                goodbye.invokeOnCompletion { goodbyes.remove(goodbye) }
            }
        }
    }

    // ---------------------------------------------------------------- finding others

    private inner class Search(val mode: Int, val since: Long) : ScanCallback() {
        @Volatile var hasFailed = false

        override fun onScanResult(callbackType: Int, result: ScanResult) {
            val plan = plan ?: return
            val seen = result.scanRecord ?: return
            val data = seen.serviceData.orEmpty().mapKeys { it.key.uuid }
            finder.note(plan, result.device, seen.serviceUuids.orEmpty().map { it.uuid }, data, seen.deviceName, now())?.let { engine.noteNearby(it) }
        }

        override fun onScanFailed(errorCode: Int) {
            note("looking fails: $errorCode")
            hasFailed = true
            wake()
        }
    }

    /**
     * Looks for the members that are missing while Nearclip is open. It takes more power than anything else here, so it does that less and less often. While a connection
     * to one of them is being made it stops, because that fails more often then.
     */
    private fun searchFor(plan: NearbyPlan?) {
        val now = now()
        missingSince = if (plan != null && isOpen.value && plan.missing.isNotEmpty()) missingSince ?: now else null
        // The engine still has to greet the one who has just been connected.
        val isCalling = opening.get() > 0 || calls.values.any { it.member in plan?.missing.orEmpty() }
        val mode = missingSince?.takeIf { !isCalling }?.let { since ->
            when {
                now - since < 30_000 -> ScanSettings.SCAN_MODE_LOW_LATENCY
                now - since < LONGEST_SEARCH_MS -> ScanSettings.SCAN_MODE_BALANCED
                else -> ScanSettings.SCAN_MODE_LOW_POWER
            }
        }
        val last = search
        if (last != null) {
            if (last.mode == mode && !last.hasFailed && now - last.since < LONGEST_SEARCH_MS) return
            search = null
            if (last.hasFailed) searchAgain = now + LATER_MS
            attempt { system?.adapter?.bluetoothLeScanner?.stopScan(last) != null }
        }
        if (plan == null || mode == null || now < searchAgain) return
        // Android refuses the sixth one within 30 s.
        while (searches.isNotEmpty() && now - searches.first() > 30_000) searches.removeFirst()
        if (searches.size >= 4) return
        searches.addLast(now)
        val next = Search(mode, now)
        val isStarted = attempt {
            system?.adapter?.bluetoothLeScanner?.startScan(
                plan.members.keys.map { ScanFilter.Builder().setServiceUuid(ParcelUuid(it)).build() }, ScanSettings.Builder().setScanMode(mode).build(), next,
            ) != null
        }
        if (isStarted) search = next else searchAgain = now + LATER_MS
    }

    // ---------------------------------------------------------------- calling

    /**
     * The device to call. Many take another address when they start to advertise again, and calling the old one takes all the time there is. Who is still there is heard
     * again within a moment.
     */
    private fun whereIs(member: String): Pair<BluetoothDevice, UUID>? {
        val begin = now()
        while (now() < begin + 5_000) {
            finder.find(plan ?: return null, member, now(), heardSince = begin - 2_000)?.let { return it }
            Thread.sleep(100)
        }
        return plan?.let { finder.find(it, member, now()) }
    }

    /** Opens a connection to a member that was found. Null: not now. The bridge waits for it on a thread of its own. */
    private fun call(member: String): NearbyLink? {
        val until = now() + PATIENCE_MS
        val (device, service) = whereIs(member) ?: return null
        opening.incrementAndGet()
        wake()
        try {
            // The first attempt often fails for no reason that Android would tell (status 133). The next one needs a new BluetoothGatt.
            repeat(3) {
                val call = Call(device, member)
                if (calls.putIfAbsent(device, call) != null) return null
                if (call.open(service, until)) return call
                call.release()
                if (call.wasThere || member !in plan?.missing.orEmpty() || now() >= until) return null
                Thread.sleep(500)
            }
            return null
        } finally {
            opening.decrementAndGet()
            wake()
        }
    }

    /** A connection that this phone opens. */
    private inner class Call(private val device: BluetoothDevice, member: String) : BluetoothGattCallback(), NearbyLink {
        /** Who that is, as far as anybody knows. */
        @Volatile var member = member
            private set
        private val steps = Steps()
        @Volatile private var gatt: BluetoothGatt? = null
        @Volatile private var to: BluetoothGattCharacteristic? = null
        @Volatile private var mtu = SMALLEST_MTU
        /** It was connected, so another attempt would find the same. */
        @Volatile var wasThere = false
            private set
        /** The engine can speak. */
        @Volatile var isReady = false
            private set
        private val isReleased = AtomicBoolean()
        private val isGone = CountDownLatch(1)
        private val isFast = AtomicBoolean()
        @Volatile private var busyUntil = 0L

        override val capacity: Int get() = NearbyValues.sizeFor(mtu)

        /** Everything has to be there before the engine may speak. */
        @Suppress("DEPRECATION")
        fun open(service: UUID, until: Long): Boolean {
            fun ask(step: Step, atMost: Long = PATIENCE_MS, start: () -> Boolean) = steps.ask(step, minOf(atMost, until - now()), start)
            val isConnected = ask(Step.CONNECT) {
                gatt = device.connectGatt(context, false, this, BluetoothDevice.TRANSPORT_LE)
                gatt != null
            }
            val gatt = gatt
            if (!isConnected || gatt == null) return false
            // Without larger values everything takes longer, but it goes.
            ask(Step.MTU, atMost = 3_000) { gatt.requestMtu(LARGEST_MTU) }
            if (!ask(Step.SERVICES) { gatt.discoverServices() }) return false
            val offered = gatt.getService(service) ?: return false
            to = offered.getCharacteristic(TO_ADVERTISER)?.apply { writeType = BluetoothGattCharacteristic.WRITE_TYPE_DEFAULT } ?: return false
            val from = offered.getCharacteristic(FROM_ADVERTISER) ?: return false
            val subscription = from.getDescriptor(SUBSCRIPTION) ?: return false
            isReady = ask(Step.SUBSCRIBE) {
                val value = BluetoothGattDescriptor.ENABLE_NOTIFICATION_VALUE
                gatt.setCharacteristicNotification(from, true) &&
                    if (Build.VERSION.SDK_INT >= 33) gatt.writeDescriptor(subscription, value) == BluetoothStatusCodes.SUCCESS
                    else subscription.setValue(value) && gatt.writeDescriptor(subscription)
            }
            return isReady
        }

        @Suppress("DEPRECATION")
        override fun send(value: ByteArray): Boolean {
            hurry(value)
            return steps.ask(Step.WRITE, PATIENCE_MS) {
                val gatt = gatt
                val to = to
                when {
                    gatt == null || to == null -> false
                    Build.VERSION.SDK_INT >= 33 -> gatt.writeCharacteristic(to, value, BluetoothGattCharacteristic.WRITE_TYPE_DEFAULT) == BluetoothStatusCodes.SUCCESS
                    else -> to.setValue(value) && gatt.writeCharacteristic(to)
                }
            }
        }

        /** Shorter pauses between the packets while much goes over the connection. They need the power of both devices, so not all the time. */
        private fun hurry(value: ByteArray) {
            // The last one of many has room left, and so has a ping.
            if (value.size < capacity) return
            busyUntil = now() + 10_000
            if (isFast.getAndSet(true)) return
            attempt { gatt?.requestConnectionPriority(BluetoothGatt.CONNECTION_PRIORITY_HIGH) == true }
            scope.launch(Dispatchers.IO) {
                while (now() < busyUntil) delay(busyUntil - now())
                isFast.set(false)
                attempt { gatt?.requestConnectionPriority(BluetoothGatt.CONNECTION_PRIORITY_BALANCED) == true }
            }
        }

        override fun met(member: String) {
            this.member = member
            plan?.let { finder.met(it, device, member) }
        }

        override fun close() {
            scope.launch(Dispatchers.IO) { release() }
        }

        /** Android disconnects when it has the time, and says so unless Bluetooth is off. Until then a new connection to the same device would suffer from it. */
        fun release() {
            if (isReleased.getAndSet(true)) return
            steps.end()
            // The step that runs ends with that, and it can be the one that connects.
            val gatt = synchronized(steps) { gatt }
            attempt { gatt?.disconnect() != null }
            if (gatt != null) isGone.await(GOODBYE_MS, TimeUnit.MILLISECONDS)
            attempt { gatt?.close() != null }
            calls.remove(device, this)
        }

        override fun onConnectionStateChange(gatt: BluetoothGatt, status: Int, newState: Int) {
            if (status == BluetoothGatt.GATT_SUCCESS && newState == BluetoothProfile.STATE_CONNECTED) {
                wasThere = true
                return steps.done(Step.CONNECT, true)
            }
            if (status != BluetoothGatt.GATT_SUCCESS) note("a connection has ended: $status")
            isGone.countDown()
            steps.end()
            bridge?.closed(this)
        }

        override fun onMtuChanged(gatt: BluetoothGatt, mtu: Int, status: Int) {
            if (status == BluetoothGatt.GATT_SUCCESS) this.mtu = mtu
            steps.done(Step.MTU, true)
        }

        override fun onServicesDiscovered(gatt: BluetoothGatt, status: Int) = steps.done(Step.SERVICES, status == BluetoothGatt.GATT_SUCCESS)

        override fun onDescriptorWrite(gatt: BluetoothGatt, descriptor: BluetoothGattDescriptor, status: Int) =
            steps.done(Step.SUBSCRIBE, status == BluetoothGatt.GATT_SUCCESS)

        override fun onCharacteristicWrite(gatt: BluetoothGatt, characteristic: BluetoothGattCharacteristic, status: Int) =
            steps.done(Step.WRITE, status == BluetoothGatt.GATT_SUCCESS)

        /** Android 13 and later. */
        override fun onCharacteristicChanged(gatt: BluetoothGatt, characteristic: BluetoothGattCharacteristic, value: ByteArray) {
            hurry(value)
            bridge?.received(this, value)
        }

        @Deprecated("Android 12 only knows this one.")
        @Suppress("DEPRECATION")
        override fun onCharacteristicChanged(gatt: BluetoothGatt, characteristic: BluetoothGattCharacteristic) =
            onCharacteristicChanged(gatt, characteristic, characteristic.value ?: ByteArray(0))
    }

    private enum class Step { CONNECT, MTU, SERVICES, SUBSCRIBE, WRITE, NOTIFY }

    /**
     * What Android does for one connection. It does one thing at a time and drops the next one without a word, so whoever wants something waits here for the turn and
     * for what becomes of it.
     */
    private inner class Steps {
        @Volatile private var awaited: Pair<Step, CompletableFuture<Boolean>>? = null
        @Volatile private var isOver = false

        /** False: it did not work or takes too long, or the connection is over. */
        @Synchronized
        fun ask(step: Step, atMost: Long, start: () -> Boolean): Boolean {
            val answer = CompletableFuture<Boolean>()
            awaited = step to answer
            if (isOver || !attempt(start)) return false
            return try { answer.get(atMost, TimeUnit.MILLISECONDS) } catch (_: TimeoutException) { false }
        }

        /** Android has done it. The other device can change some things as well, and nobody waits for those. */
        fun done(step: Step, isGood: Boolean) {
            awaited?.takeIf { it.first == step }?.second?.complete(isGood)
        }

        fun end() {
            isOver = true
            awaited?.second?.complete(false)
        }
    }

    companion object {
        private val TO_ADVERTISER = UUID.fromString("565e3c95-d789-4111-a0a4-c9bc1471e5e3")
        private val FROM_ADVERTISER = UUID.fromString("7e1e7ff5-a826-4d92-8337-16901388f425")
        /** The descriptor with which a device says that it wants to hear something, the same for all of Bluetooth. */
        private val SUBSCRIPTION = UUID.fromString("00002902-0000-1000-8000-00805f9b34fb")
        /** What Bluetooth calls an error that has no other name. */
        private const val UNLIKELY_ERROR = 0x0E
        private const val SMALLEST_MTU = 23
        private const val LARGEST_MTU = 517
        /** How often the loop looks while Nearclip is open, and otherwise. The latter is also when it tries something again. */
        private const val STEP_MS = 3_000L
        private const val LATER_MS = 30_000L
        /** How long anything may take. The engine waits 15 s for a connection. */
        private const val PATIENCE_MS = 12_000L
        private const val GOODBYE_MS = 1_000L
        /** After ten minutes, 30 in earlier versions, Android ends a search without a word. */
        private const val LONGEST_SEARCH_MS = 300_000L

        /** Android asks the user for all of them with one question, "Nearby devices". */
        val PERMISSIONS: Array<String> = if (Build.VERSION.SDK_INT < 31) emptyArray()
            else arrayOf(Manifest.permission.BLUETOOTH_SCAN, Manifest.permission.BLUETOOTH_CONNECT, Manifest.permission.BLUETOOTH_ADVERTISE)

        fun needsPermission(context: Context): Boolean = PERMISSIONS.any { ContextCompat.checkSelfPermission(context, it) != PackageManager.PERMISSION_GRANTED }

        /**
         * Before Android 12 an app that looks for devices over Bluetooth has to be allowed to know where the phone is. Nearclip does not ask for that, and nothing of this
         * runs there.
         */
        fun isSupported(context: Context): Boolean = Build.VERSION.SDK_INT >= 31 && context.packageManager.hasSystemFeature(PackageManager.FEATURE_BLUETOOTH_LE)

        /** By a clock that nobody can set, and that goes on while the phone sleeps. */
        private fun now() = SystemClock.elapsedRealtime()
    }
}
