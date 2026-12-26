package studio.ivlis.nearclip.core

import studio.ivlis.nearclip.core.crypto.Crypto
import studio.ivlis.nearclip.core.crypto.Hex
import studio.ivlis.nearclip.core.nearby.NearbyFinder
import studio.ivlis.nearclip.core.nearby.NearbyPlan
import studio.ivlis.nearclip.core.nearby.NearbyValues
import studio.ivlis.nearclip.core.proto.Wire
import studio.ivlis.nearclip.core.proto.arr
import studio.ivlis.nearclip.core.proto.long
import studio.ivlis.nearclip.core.proto.objects
import studio.ivlis.nearclip.core.proto.str
import java.io.File
import java.util.UUID
import kotlin.test.Test
import kotlin.test.assertContentEquals
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotEquals
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue

/** What goes over Bluetooth and which device is which member (PROTOCOL §16.10), without engines and without Bluetooth. */
class NearbyTest {
    private val day = 86_400_000L

    // ---- values ----

    @Test
    fun valuesCountTo255AndStartAgain() {
        val sender = NearbyValues()
        val receiver = NearbyValues()
        val stream = Crypto.random(600 * 19 + 7)
        val values = stream.toList().chunked(19).map { sender.next(it.toByteArray()) }
        assertEquals(listOf(601, 20, 8), listOf(values.size, values.first().size, values.last().size))
        assertEquals(listOf(0, 1, 2), values.take(3).map { it[0].toInt() })
        assertEquals(listOf(254, 255, 0, 1), values.drop(254).take(4).map { it[0].toInt() and 0xFF })
        assertContentEquals(stream, values.flatMap { assertNotNull(receiver.take(it)).toList() }.toByteArray())
        assertContentEquals(byteArrayOf(89, 5, 6), sender.next(byteArrayOf(5, 6, 7), length = 2), "only as much as was read")
    }

    @Test
    fun aValueThatIsMissingOrHasNothingInItIsTheEnd() {
        for (end in listOf(byteArrayOf(1, 7), byteArrayOf(3, 7), byteArrayOf(-1, 7), byteArrayOf(2), byteArrayOf(0), byteArrayOf(), NearbyValues.END)) {
            val sender = NearbyValues()
            val receiver = NearbyValues()
            val (first, second, third) = listOf(byteArrayOf(5), byteArrayOf(6, 7), byteArrayOf(8)).map { sender.next(it) }
            assertContentEquals(byteArrayOf(5), receiver.take(first))
            assertContentEquals(byteArrayOf(6, 7), receiver.take(second))
            assertNull(receiver.take(end))
            assertNull(receiver.take(third), "what comes after it is worth nothing, even when it would fit")
        }
        val again = NearbyValues()
        assertNotNull(again.take(byteArrayOf(0, 1)))
        assertNull(again.take(byteArrayOf(0, 1)), "twice the same one is as wrong as one too few")
    }

    @Test
    fun onlyAValueWithTheFirstCounterBeginsAConnection() {
        assertTrue(NearbyValues.isFirst(byteArrayOf(0, 0)) && NearbyValues.isFirst(NearbyValues().next(byteArrayOf(9, 9))))
        for (other in listOf(byteArrayOf(), byteArrayOf(0), byteArrayOf(1, 0), NearbyValues.END)) assertFalse(NearbyValues.isFirst(other))
    }

    @Test
    fun valuesFitIntoTheMtu() {
        for ((mtu, size) in listOf(23 to 20, 185 to 182, 514 to 511, 515 to 512, 517 to 512, 527 to 512)) assertEquals(size, NearbyValues.sizeFor(mtu))
    }

    // ---- names ----

    @Test
    fun thePlanKnowsYesterdayTodayAndTomorrow() {
        val names = names()
        val key = Hex.decode(names[0].str("key")!!)
        val today = names[0].long("day")!!
        val device = names[0].str("device")!!
        fun at(now: Long, me: String = "another") = NearbyPlan.of(key, now, me, listOf(device), missing = setOf(device), near = emptySet())
        val services = names.map { UUID.fromString(it.str("service")) }

        val plan = at(today * day)
        assertEquals(services[0], plan.service)
        assertEquals(3, plan.members.size)
        names.forEachIndexed { i, name -> assertEquals(mapOf(name.str("tag")!! to device), plan.members[services[i]]) }
        assertEquals(setOf(device), plan.missing)
        // The day of UTC changes the name and the tag, not a moment before it is over.
        assertEquals(plan.service to plan.tag, at((today + 1) * day - 1).let { it.service to it.tag })
        assertEquals(services[1] to names[1].str("tag"), at((today + 1) * day, me = device).let { it.service to it.tag })
        // A clock that is a day behind or ahead still knows it, one that is two days ahead does not.
        assertTrue(services[0] in at((today - 1) * day).members && services[0] in at((today + 2) * day - 1).members)
        assertFalse(services[0] in at((today + 2) * day).members)
    }

    private fun names() = Wire.parseObject(File(System.getProperty("nearclip.devices") ?: "../../spec/devices.json").readText()).arr("nearby")!!.objects()

    // ---- which device is which member ----

    private val me = "10000000-0000-4000-8000-000000000000"
    private val mac = "20000000-0000-4000-8000-000000000000"
    private val phone = "30000000-0000-4000-8000-000000000000"
    private val key = Crypto.random(32)
    private val now = System.currentTimeMillis()
    private val finder = NearbyFinder<String>()

    /** What one of them does. */
    private fun planOf(device: String, vararg missing: String, near: Set<String> = emptySet(), at: Long = now, group: ByteArray = key) =
        NearbyPlan.of(group, at, device, listOf(me, mac, phone) - device, missing.toSet(), near)

    private val plan = planOf(me, mac, phone)

    private fun note(device: String, seconds: Double = 0.0, services: List<UUID> = emptyList(), data: Map<UUID, ByteArray> = emptyMap(), name: String? = null, plan: NearbyPlan = this.plan) =
        finder.note(plan, device, services, data, name, (seconds * 1000).toLong())

    private fun tagged(of: NearbyPlan, tag: String = of.tag) = mapOf(of.service to Hex.decode(tag))

    /** Some devices of the group without a tag are heard. */
    private fun nameless(seconds: Double, plan: NearbyPlan, vararg devices: String) = devices.map { note(it, seconds, services = listOf(plan.service), plan = plan) }

    private fun deviceOf(member: String, seconds: Double = 0.0, plan: NearbyPlan = this.plan) = finder.find(plan, member, (seconds * 1000).toLong())?.first

    @Test
    fun aMemberIsKnownByItsTag() {
        val (its, theirs) = planOf(mac) to planOf(phone)
        // Next to the service, as from Android and Windows. It can come without the service itself.
        assertEquals(phone, note("a", data = tagged(theirs)))
        assertEquals("a" to theirs.service, finder.find(plan, phone, 0))
        // As the name, as from Apple devices, in the same piece as the service or in the next one.
        assertEquals(mac, note("b", services = listOf(UUID.randomUUID(), its.service), name = its.tag.uppercase()))
        assertNull(note("c", services = listOf(theirs.service)))
        assertEquals(phone, note("c", 0.2, name = theirs.tag))
        // From then on every piece of it says so, also one with another name.
        assertEquals(phone, note("c", 0.4, services = listOf(theirs.service)))
        assertEquals(phone, note("a", 0.5, services = listOf(theirs.service), name = "deadbeef"))
        // The phone has another address now. The last one counts.
        assertEquals("a", deviceOf(phone, 1.0))
        assertEquals(phone, note("c", 1.0))
        assertEquals("c" to "b", deviceOf(phone, 1.0) to deviceOf(mac, 1.0))
    }

    @Test
    fun whoIsNotOfTheGroupIsNobody() {
        val theirs = planOf(phone)
        val other = UUID.randomUUID()
        assertNull(note("a", services = listOf(other), name = theirs.tag))
        assertNull(note("a", 9.0, name = theirs.tag))
        assertNull(note("b", data = mapOf(other to Hex.decode(theirs.tag))))
        assertNull(note("e", data = mapOf(theirs.service to ByteArray(3))), "that is no tag")
        // A device that was added to the group a moment ago, or this one itself: nobody to connect to, however long it is there.
        for (seconds in listOf(0.0, 1.0, 5.0, 20.0)) {
            assertNull(note("c", seconds, data = tagged(theirs, "00000000")))
            assertNull(note("d", seconds, services = listOf(theirs.service), name = plan.tag))
            assertNull(note("c", seconds, services = listOf(theirs.service)))
        }
        assertNull(deviceOf(phone, 20.0) ?: deviceOf(mac, 20.0))
    }

    @Test
    fun withoutATagItCanBeAnyoneThatNobodyHasSeen() {
        val theirs = planOf(phone)
        // The tag may still come.
        assertEquals(listOf(null), nameless(0.0, plan, "a"))
        assertNull(note("a", 2.9, services = listOf(theirs.service), name = "Galaxy S25"))
        assertNull(deviceOf(mac, 2.9))
        // Then the engine calls for each of them.
        assertEquals(setOf(mac, phone), nameless(3.0, plan, "a", "a").toSet())
        assertEquals("a" to "a", deviceOf(mac, 3.0) to deviceOf(phone, 3.0))
        // The Mac is connected by now, on a network perhaps. Then it can only be the phone, or nobody.
        assertEquals(listOf(phone, phone), nameless(4.0, planOf(me, phone), "a", "a"))
        assertEquals(listOf(null), nameless(5.0, planOf(me), "a"))
        // The same when the phone is seen by its tag.
        assertEquals(phone, note("b", 6.0, data = tagged(theirs)))
        assertEquals(listOf(mac, mac), nameless(6.0, plan, "a", "a"))
        assertEquals("a" to "b", deviceOf(mac, 6.0) to deviceOf(phone, 6.0))
        // A tag that comes late says more than that.
        assertEquals(phone, note("a", 7.0, data = tagged(theirs)))
        assertNull(deviceOf(mac, 7.0))
    }

    @Test
    fun whoItIsShowsWhenItIsConnected() {
        for (seconds in listOf(0.0, 3.0)) nameless(seconds, plan, "a", "b")
        val first = assertNotNull(deviceOf(mac, 4.0))
        val second = if (first == "a") "b" else "a"
        finder.met(plan, first, phone)
        // From then on it is as if it had a tag, and the other one is the Mac.
        for (seconds in listOf(5.0, 6.0, 7.0)) {
            assertEquals(listOf(phone, mac), nameless(seconds, plan, first, second))
            assertEquals(first to second, deviceOf(phone, seconds) to deviceOf(mac, seconds))
        }
        // When nobody is missing but one that is far away, neither of the two is taken for that one.
        finder.met(plan, second, mac)
        val tablet = "40000000-0000-4000-8000-000000000000"
        val away = NearbyPlan.of(key, now, me, listOf(mac, phone, tablet), missing = setOf(tablet), near = emptySet())
        for (seconds in listOf(8.0, 12.0, 20.0)) assertEquals(listOf(phone, mac), nameless(seconds, away, first, second))
        assertNull(deviceOf(tablet, 20.0, away))
        // It says nothing about a device that nobody sees, nothing about a stranger, and nothing against a tag.
        finder.met(plan, "c", mac)
        finder.met(plan, first, tablet)
        finder.met(plan, first, mac)
        assertEquals(first to second, deviceOf(phone, 20.0) to deviceOf(mac, 20.0))
    }

    @Test
    fun withoutATagEachDeviceHasATurn() {
        val plan = planOf(me, mac)
        for (seconds in listOf(0.0, 3.0)) nameless(seconds, plan, "a", "b", "c")
        // One that never answers does not keep the Mac from being found.
        val turns = (4..9).map { deviceOf(mac, it.toDouble(), plan) }
        assertEquals(setOf("a", "b", "c"), turns.take(3).toSet())
        assertEquals(turns.take(3), turns.drop(3))
        // One with the right tag comes first, however often it was called.
        note("d", 10.0, data = tagged(plan, planOf(mac).tag))
        assertEquals("d" to "d", deviceOf(mac, 10.0, plan) to deviceOf(mac, 11.0, plan))
    }

    @Test
    fun whoIsConnectedIsNotCalledForAnotherOne() {
        // The Mac has called, and nobody has seen a tag of it. The only device without one is the Mac then.
        val plan = planOf(me, phone, near = setOf(mac))
        for (seconds in listOf(0.0, 3.0, 6.0)) assertEquals(listOf(null), nameless(seconds, plan, "a"))
        assertNull(deviceOf(phone, 6.0, plan))
        // Another one like that can be the phone.
        for (seconds in listOf(7.0, 9.0)) nameless(seconds, plan, "a", "b")
        assertEquals(listOf(phone, phone), nameless(10.0, plan, "a", "b"))
        // While a connection is being made nobody listens. That changes nothing.
        val first = assertNotNull(deviceOf(phone, 20.0, plan))
        finder.met(plan, first, mac)
        assertEquals(setOf("a", "b"), setOf(first, deviceOf(phone, 21.0, plan)))
        // The Mac has another address, and the phone has gone.
        nameless(22.0, plan, first)
        nameless(23.0, plan, "c")
        assertEquals(listOf(null), nameless(26.0, plan, "c"))
        assertNull(deviceOf(phone, 52.0, plan))
        // Both are there again, the Mac by its tag. Then the one without a tag is the phone.
        nameless(60.0, plan, "d")
        note("e", 63.0, data = tagged(plan, planOf(mac).tag), plan = plan)
        assertEquals(listOf(phone), nameless(63.0, plan, "d"))
        assertEquals("d", deviceOf(phone, 63.0, plan))
    }

    @Test
    fun whatWasSeenCountsForAWhile() {
        val theirs = planOf(phone)
        assertEquals(phone, note("a", data = tagged(theirs)))
        assertEquals("a", deviceOf(phone, 30.0))
        assertNull(deviceOf(phone, 31.0))
        // After that it says anew what it is.
        assertNull(note("a", 31.0))
        // Under another key of the group nobody knows it by the last one.
        assertEquals(phone, note("a", 32.0, data = tagged(theirs)))
        val changed = planOf(me, phone, group = Crypto.random(32))
        assertNotEquals(plan.service, changed.service)
        assertNull(note("a", 33.0, plan = changed))
        assertNull(note("a", 33.0, data = tagged(theirs), plan = changed))
        // Its name changes at midnight. The tag of the last day is none for this one.
        val tomorrow = planOf(phone, at = now + day)
        assertNull(note("a", 34.0, services = listOf(tomorrow.service)))
        assertEquals(phone, note("a", 34.0, name = tomorrow.tag))
        assertEquals("a" to tomorrow.service, finder.find(plan, phone, 34_000))
    }

    @Test
    fun whoWantsItOnlyGetsADeviceThatWasJustHeard() {
        val theirs = planOf(phone)
        fun heardSince(seconds: Int) = finder.find(plan, phone, 11_000, heardSince = seconds * 1000L)?.first
        note("a", data = tagged(theirs))
        nameless(4.0, plan, "b", "c")
        nameless(8.0, plan, "b", "c")
        assertEquals("a", heardSince(0))
        // It is known which one it is, so nobody guesses because it is silent.
        assertNull(heardSince(1))
        note("d", 10.0, data = tagged(theirs))
        assertEquals("d", heardSince(10))
        assertNull(heardSince(11))
    }
}
