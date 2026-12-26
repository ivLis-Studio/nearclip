package studio.ivlis.nearclip.core

import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put
import kotlinx.serialization.json.putJsonArray
import studio.ivlis.nearclip.core.crypto.B64u
import studio.ivlis.nearclip.core.crypto.Crypto
import studio.ivlis.nearclip.core.crypto.Identity
import studio.ivlis.nearclip.core.engine.DiscoveredService
import studio.ivlis.nearclip.core.engine.Msg
import studio.ivlis.nearclip.core.engine.NearclipEngine
import studio.ivlis.nearclip.core.engine.OldKey
import studio.ivlis.nearclip.core.model.Group
import studio.ivlis.nearclip.core.model.GroupRules
import studio.ivlis.nearclip.core.model.MemberRecord
import studio.ivlis.nearclip.core.model.Platform
import studio.ivlis.nearclip.core.model.newId
import studio.ivlis.nearclip.core.proto.LATEST_TIME
import studio.ivlis.nearclip.core.proto.arr
import studio.ivlis.nearclip.core.proto.bool
import studio.ivlis.nearclip.core.proto.long
import studio.ivlis.nearclip.core.proto.objects
import studio.ivlis.nearclip.core.proto.str
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFailsWith
import kotlin.test.assertFalse
import kotlin.test.assertNotEquals
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue

/** PROTOCOL §16.2: members that were away when the key changed come back by themselves, and whoever was removed does not, whatever it says and to whom. */
class IdentityTest : EngineTest() {
    private val Node.tag: String get() = engine.snapshot().groupTag
    private val Node.waiting: Set<String> get() = engine.snapshot().waiting

    /** The tag that a stopped device has. */
    private fun Node.savedTag(): String = saved().let { Group(it.groupId, assertNotNull(it.groupKey), 0).tag }

    private fun Node.record(id: String): MemberRecord? = engine.snapshot().members.firstOrNull { it.id == id }

    private fun Node.active(): Set<String> = engine.snapshot().members.filter { !it.removed }.map { it.id }.toSet()

    private fun ids(vararg nodes: Node) = nodes.map { it.id }.toSet()

    private infix fun Node.isUp(other: Node): Boolean = other.id in engine.snapshot().online

    private fun Node.leaves(vararg others: Node) {
        stop()
        for (o in others) o.until("$name offline") { !(o isUp this) }
    }

    /** They see each other on the network until they are connected. */
    private fun meet(a: Node, b: Node) {
        fun see(n: Node, other: Node) = n.engine.onServiceDiscovered(DiscoveredService(other.id, other.name, Platform.CLI, other.tag, false, listOf(other.endpoint)))
        a.until("connected with ${b.name}", 20_000) {
            if (!(a isUp b) || !(b isUp a)) {
                see(a, b); see(b, a)
                Thread.sleep(200)
            }
            a isUp b && b isUp a
        }
        for ((n, other) in listOf(a to b, b to a)) n.engine.onServiceLost(other.id)
        assertEquals(a.tag, b.tag)
    }

    /** Both have the key that came after [old] and are connected with it. For a moment the sessions with the old one still count as connected. */
    private fun reconnected(a: Node, b: Node, old: String) {
        b.until("the new key") { b.tag != old && b.tag == a.tag }
        for ((n, other) in listOf(a to b, b to a)) n.until("connected with it") { n isUp other && n.saved().oldKeys.none { other.id in it.waiting } }
    }

    private fun delivers(from: Node, to: Node) {
        val text = "from ${from.name} ${newId()}"
        from.engine.sendText(text)
        to.clip(text)
    }

    private fun known(vararg nodes: Node) {
        for (n in nodes) for (o in nodes) if (n !== o) n.until("${o.name} is known") { n.record(o.id)?.key != null }
    }

    /** Whoever has the lost device: with the key of the group and what shows who the device is, and with software of its own. */
    private inner class Thief(lost: Node) {
        val id = lost.id
        val key = assertNotNull(lost.saved().groupKey)
        val identity = lost.saved().identity

        /** A session with the old key, as the lost device or as somebody else. */
        fun calls(node: Node, id: String = this.id, identity: Identity? = this.identity, tag: String? = null, moved: Boolean = false, device: (MemberRecord) -> MemberRecord = { it }) =
            RawPeer(node, Msg.FEATURES, id = id, identity = identity, key = key, tag = tag, moved = moved, device = device)

        /** What it hears until it is sent away, if there is a session at all. */
        fun hears(node: Node, id: String, identity: Identity?, tag: String? = null, device: (MemberRecord) -> MemberRecord = { it }): List<JsonObject> =
            try { calls(node, id, identity, tag, device = device).untilClosed() } catch (_: Refused) { emptyList() }

        fun isRefusedBy(node: Node, id: String = this.id, identity: Identity? = this.identity) = assertEquals("group_mismatch", assertFailsWith<Refused> { calls(node, id, identity) }.code)
    }

    private fun List<JsonObject>.hasKey() = any { it.str("t") == "rekey" || it.str("t") == "group_merge" || it.containsKey("key") }

    @Test
    fun aMemberThatWasAwayComesBackByItself() {
        val a = Node("Mac")
        val lost = Node("Lost")
        val c = Node("Phone")
        val d = Node("Windows")
        for (n in listOf(lost, c, d)) pairQr(a, n)
        known(a, c, d)
        for (whoDials in listOf("it", "the other", "a third one")) {
            c.leaves(a)
            val old = a.tag
            val removed = if (whoDials == "it") lost.id else newId().also { id ->
                // Somebody else goes each time.
                RawPeer(a, Msg.FEATURES, id = id).connected().close()
            }
            a.engine.removeMember(removed)
            reconnected(a, d, old)
            assertNotEquals(old, a.tag)
            for (n in listOf(a, d)) {
                assertTrue(c.id in n.waiting, "it comes back by itself")
                assertTrue(c.id !in n.engine.snapshot().repair)
            }
            // The keys are still there after a restart.
            a.restart()
            val away = a.copy("while the phone was away, $whoDials")
            c.start()
            assertEquals(old, c.tag)
            when (whoDials) {
                "it" -> meet(c, a)
                "the other" -> {
                    a.engine.onServiceDiscovered(DiscoveredService(c.id, "Phone", Platform.CLI, old, false, listOf(c.endpoint)))
                    a.until("connected") { a isUp c }
                }
                else -> { meet(c, d); meet(c, a) }
            }
            assertEquals(ids(a, c, d), c.active())
            assertEquals(true, c.record(removed)?.removed)
            c.until("what it missed") { c.stored(away.id) != null }
            delivers(a, c); delivers(c, a)
            meet(d, a); meet(c, d)
            for (n in listOf(a, d)) n.until("nobody waits any more") { n.waiting.isEmpty() && n.saved().oldKeys.isEmpty() }
        }
    }

    /** The phone gets the new key from one device, and what the other one has seen of it on the network is from before that. */
    @Test
    fun whoeverHasTheNewKeyAlreadyIsMetWithThat() {
        val a = Node("Mac")
        val lost = Node("Lost")
        val c = Node("Phone")
        val d = Node("Windows")
        for (n in listOf(lost, c, d)) pairQr(a, n)
        known(a, c, d)
        c.leaves(a)
        val old = a.tag
        a.engine.removeMember(lost.id)
        reconnected(a, d, old)
        a.leaves(d)
        c.start()
        meet(c, d)
        // At another address than before, which the phone does not know.
        a.start()
        a.engine.onServiceDiscovered(DiscoveredService(c.id, "Phone", Platform.CLI, old, false, listOf(c.endpoint)))
        a.until("connected") { a isUp c }
        a.until("nobody waits any more") { a.waiting.isEmpty() && a.saved().oldKeys.isEmpty() }
        delivers(a, c); delivers(c, a)
    }

    @Test
    fun whoeverHasTheLostDeviceGetsNothingFromTheOneThatRemovedIt() {
        val a = Node("Mac")
        val lost = Node("Lost")
        val c = Node("Phone")
        pairQr(a, lost); pairQr(a, c)
        known(a, lost, c)
        val phone = assertNotNull(a.record(c.id)?.key)
        lost.leaves(a); c.leaves(a)
        val thief = Thief(lost)
        a.engine.removeMember(lost.id)
        assertEquals(setOf(c.id), a.waiting)

        thief.isRefusedBy(a)
        thief.isRefusedBy(a, id = newId())
        // As the phone, which it cannot show to be: with its own proof, with none, with the key of the phone, and from "another key" that is worth more.
        val attempts = listOf<() -> RawPeer>(
            { thief.calls(a, c.id) }, { thief.calls(a, c.id, identity = null) }, { thief.calls(a, c.id, device = { it.copy(key = phone) }) },
            { thief.calls(a, c.id, tag = "ffffffffffffffff") }, { thief.calls(a, c.id, tag = a.tag) },
            { thief.calls(a, c.id, device = { it.copy(addedAt = LATEST_TIME, updatedAt = LATEST_TIME) }) },
        )
        for (attempt in attempts + attempts) {
            val heard = attempt().untilClosed()
            assertEquals(listOf("welcome", "bye"), heard.map { it.str("t") })
            assertEquals(emptyList(), heard[0].arr("members")?.objects())
            assertFalse(heard.hasKey())
        }
        assertEquals(ids(a, c), a.active())
        assertEquals(phone, a.record(c.id)?.key, "nothing it says on such a session counts")
        // All of that does not keep the real one out.
        c.start()
        meet(c, a)
        assertEquals(ids(a, c), c.active())
    }

    /** The members that were away have not heard of the removal, and the thief can tell them anything before they do. */
    @Test
    fun whoeverHasTheLostDeviceGetsNothingThroughAMemberThatWasAway() {
        val a = Node("Mac")
        val lost = Node("Lost")
        val c = Node("Phone")
        val d = Node("Tablet")
        for (n in listOf(lost, c, d)) pairQr(a, n)
        known(a, lost, c, d)
        val before = assertNotNull(a.record(d.id))
        for (n in listOf(lost, c, d)) n.leaves(a)
        val thief = Thief(lost)
        a.engine.removeMember(lost.id)
        a.stop()
        c.start()

        // A device that does not exist, the tablet with another key, and itself: added again, long after today.
        val (ghost, false_) = List(2) { Identity.generate() }
        val ghostId = newId()
        val soon = System.currentTimeMillis() + NearclipEngine.DAY
        val itself = thief.calls(c).connected()
        itself.send(Msg.members(listOf(
            MemberRecord(ghostId, "Ghost", "cli", addedAt = 5, updatedAt = 5, key = ghost.key), before.copy(addedAt = soon, updatedAt = soon, key = false_.key),
            assertNotNull(c.record(lost.id)).copy(addedAt = LATEST_TIME - 1, updatedAt = LATEST_TIME - 1),
        )))
        itself.drain()
        assertEquals(ids(a, lost, c, d) + ghostId, c.active(), "the phone cannot know better")
        assertEquals(false_.key, c.record(d.id)?.key)
        val asGhost = thief.calls(c, ghostId, ghost).connected()
        val asTablet = thief.calls(c, d.id, false_).connected()

        // Then the phone meets the Mac. Nobody who is connected with it now gets anything.
        a.start()
        meet(c, a)
        for (session in listOf(itself, asGhost, asTablet)) assertFalse(session.untilClosed().hasKey())
        for (n in listOf(a, c)) {
            assertEquals(ids(a, c, d), n.active(), n.name)
            assertEquals(true, n.record(lost.id)?.removed)
            assertNull(n.record(ghostId))
            assertEquals(before.key, n.record(d.id)?.key)
            assertEquals(setOf(d.id), n.waiting)
        }
        for (n in listOf(a, c)) {
            thief.isRefusedBy(n)
            thief.isRefusedBy(n, ghostId, ghost)
            assertFalse(thief.calls(n, d.id, false_).untilClosed().hasKey())
        }
        // The real one is let in, also by the phone.
        d.start()
        meet(d, c)
        assertEquals(ids(a, c, d), d.active())
    }

    /** A record from the future would win on every device for ever. One that is in time can be right: somebody has added the device again. */
    @Test
    fun aRecordDoesNotBringARemovedDeviceBackToTheKey() {
        val a = Node("Mac")
        val lost = Node("Lost")
        val c = Node("Phone")
        pairQr(a, lost); pairQr(a, c)
        known(a, lost, c)
        lost.leaves(a); c.leaves(a)
        val thief = Thief(lost)
        a.engine.removeMember(lost.id)
        a.engine.snapshot()
        // A member from before 1.9 that has the new key still has a record like this from before.
        val old = RawPeer(a, Msg.FEATURES - listOf("identity1", "days1", "autofolder1")).connected()
        val record = assertNotNull(a.record(lost.id)).copy(removed = false)
        for (ts in listOf(System.currentTimeMillis() + 3 * NearclipEngine.DAY, LATEST_TIME)) {
            old.send(Msg.members(listOf(record.copy(addedAt = ts, updatedAt = ts))))
            val answer = MemberRecord.fromJson(old.next("members").arr("members")!!.objects().single())!!
            assertTrue(answer.id == lost.id && answer.removed && answer.updatedAt == minOf(ts + 1, LATEST_TIME), "the sender hears that it is wrong")
            assertEquals(ids(a, c) + old.id, a.active())
        }
        assertEquals(LATEST_TIME, a.record(lost.id)?.updatedAt)

        // The same with a time that can be right.
        val b = Node("Another Mac")
        val gone = Node("Gone")
        val e = Node("Another phone")
        pairQr(b, gone); pairQr(b, e)
        known(b, gone, e)
        gone.leaves(b); e.leaves(b)
        val other = Thief(gone)
        b.engine.removeMember(gone.id)
        b.engine.snapshot()
        val now = System.currentTimeMillis() + 60_000
        val older = RawPeer(b, Msg.FEATURES - "identity1").connected()
        older.send(Msg.members(listOf(assertNotNull(b.record(gone.id)).copy(removed = false, addedAt = now, updatedAt = now))))
        older.drain()
        assertEquals(false, b.record(gone.id)?.removed)
        assertEquals(setOf(e.id), b.waiting, "nobody comes back into a list of those who wait")
        other.isRefusedBy(b)
        // A member that is handed the key now does not hand it on to that device.
        e.start()
        meet(e, b)
        assertEquals(true, e.record(gone.id)?.removed)
        other.isRefusedBy(e)
        b.until("it is out everywhere") { b.record(gone.id)?.removed == true }
    }

    private fun newKey(type: String, previous: String, group: String, key: ByteArray, members: List<MemberRecord>) = buildJsonObject {
        put("t", type); put("previous", previous); put("groupId", group); put("key", B64u.encode(key))
        putJsonArray("members") { members.forEach { add(it.toJson()) } }
    }

    /** A thief can also give a member that was away a key of its own. */
    @Test
    fun aKeyThatAThiefGaveDoesNotLast() {
        for (asTheMac in listOf(false, true)) {
            val a = Node("Mac")
            val lost = Node("Lost")
            val c = Node("Phone")
            pairQr(a, lost); pairQr(a, c)
            known(a, lost, c)
            lost.leaves(a); c.leaves(a)
            val thief = Thief(lost)
            a.engine.removeMember(lost.id)
            a.engine.snapshot()
            val current = a.tag
            a.stop()
            c.start()
            val old = c.tag
            val group = c.engine.snapshot().groupId
            val planted = Crypto.random(32)
            val soon = System.currentTimeMillis() + NearclipEngine.DAY
            // As the Mac it says that this was paired again, with another identity.
            val giver = if (asTheMac) a.id else lost.id
            fun MemberRecord.asGiver() = if (id == giver) copy(addedAt = soon, updatedAt = soon, key = thief.identity.key) else this
            val everybody = c.engine.snapshot().members.map { it.asGiver() }
            fun session(tag: String? = null) = thief.calls(c, giver, tag = tag) { it.asGiver() }

            // Lists without the phone, without the one that gives the key, and with somebody it cannot show to be; and keys that are none for this group.
            val bad = listOf(
                newKey("rekey", old, group, planted, everybody.filter { it.id != c.id }), newKey("rekey", old, group, planted, everybody.map { if (it.id == giver) it.copy(removed = true) else it }),
                newKey("rekey", old, group, planted, everybody.map { if (it.id == giver) it.copy(key = Identity.generate().key) else it }), newKey("rekey", "00", group, planted, everybody),
                newKey("rekey", old, newId(), planted, everybody), newKey("rekey", old, group, ByteArray(31), everybody), newKey("group_merge", old, group, planted, everybody),
                newKey("rekey", old, group, planted, everybody + List(1_000) { MemberRecord(newId(), "", "", addedAt = 5, updatedAt = 5) }),
            )
            val waited = session(tag = "00000000000000ff")
            waited.next("welcome")
            for (session in listOf(session().connected(), waited)) {
                bad.forEach(session::send)
                session.drain()
                assertEquals(old, c.tag)
                assertEquals(session !== waited, giver in c.engine.snapshot().online, "one that has another key does not count as connected")
                if (session !== waited) session.close()
            }

            // It is a member as far as the phone knows, so in the end it can give it a key. That is over when the phone meets the Mac.
            waited.send(newKey("rekey", old, group, planted, everybody))
            assertFalse(waited.untilClosed().hasKey())
            assertTrue(c.tag != old && c.tag != current)
            val captured = c.tag
            a.start()
            meet(c, a)
            assertTrue(c.tag != captured && c.tag != current, "the key that the thief knows is not the one of the group")
            for (n in listOf(a, c)) {
                assertEquals(ids(a, c), n.active())
                assertEquals(a.saved().identity.key, n.record(a.id)?.key)
                thief.isRefusedBy(n)
                assertEquals("group_mismatch", assertFailsWith<Refused> { RawPeer(n, Msg.FEATURES, id = thief.id, identity = thief.identity, key = planted) }.code)
            }
            delivers(a, c); delivers(c, a)
        }
    }

    @Test
    fun bothSidesRemovedSomebody() {
        for (same in listOf(true, false)) {
            val a = Node("Mac")
            val b = Node("Windows")
            val x = Node("X")
            val y = Node("Y")
            for (n in listOf(b, x, y)) pairQr(a, n)
            known(a, b, x, y)
            for (n in listOf(x, y, b)) n.leaves(a)
            val thieves = listOf(x, y).map { Thief(it) }
            a.engine.removeMember(x.id)
            a.engine.snapshot()
            val apart = arrayListOf(a.tag)
            a.stop()
            b.start()
            // The one that the Mac has removed tells the PC about a device that does not exist. Nobody else has seen that one.
            val ghost = MemberRecord(newId(), "Ghost", "cli", addedAt = 5, updatedAt = 5, key = Identity.generate().key)
            thieves[0].calls(b).connected().let { it.send(Msg.members(listOf(ghost))); it.drain() }
            // Meanwhile somebody adds a device to the PC.
            val e = Node("New phone")
            pairQr(b, e)
            e.leaves(b)
            b.engine.removeMember(if (same) x.id else y.id)
            b.engine.snapshot()
            apart.add(b.tag)
            assertEquals(2, apart.toSet().size)
            a.start()
            meet(b, a)

            assertFalse(a.tag in apart, "each of the removed devices may know one of them")
            val out = if (same) ids(a, b, y, e) else ids(a, b, e)
            for (n in listOf(a, b)) n.until("the same members") { n.active() == out }
            for (n in listOf(a, b)) for ((i, thief) in thieves.withIndex()) if (i == 0 || !same) thief.isRefusedBy(n)
            delivers(a, b); delivers(b, a)
            // Everybody else still finds the way back.
            e.start()
            meet(e, b)
            assertEquals(out, e.active())
            if (same) {
                y.start()
                meet(y, a)
            }
            for (n in listOf(a, b, x, y, e)) n.stop()
        }
    }

    /** The PC removes a device and then joins another group with the others. The phone, which was away all the time, still knows the removed one. */
    @Test
    fun whoWasRemovedBeforeAMergeDoesNotComeAlong() {
        val a = Node("Mac")
        val b = Node("Windows")
        val c = Node("Phone")
        val lost = Node("Lost")
        for (n in listOf(c, lost)) pairQr(b, n)
        known(b, c, lost)
        c.leaves(b); lost.leaves(b)
        val thief = Thief(lost)
        b.engine.removeMember(lost.id)
        val x = Node("iPhone")
        pairQr(a, x)
        merge(a, b)
        b.until("merged") { b.active() == ids(a, b, c, x) }
        b.stop()
        c.start()
        // It knows two that the others do not: the removed device, and one that this has just made up.
        thief.calls(c).connected().let { it.send(Msg.members(listOf(MemberRecord(newId(), "Ghost", "cli", addedAt = 5, updatedAt = 5)))); it.drain() }
        b.start()
        meet(c, b)
        for (n in listOf(a, b, c)) n.until("four members") { n.active() == ids(a, b, c, x) }
        assertEquals(a.tag, c.tag)
        for (n in listOf(b, c)) thief.isRefusedBy(n)
    }

    /** The two only know each other by the key of the group that one of them has left. Whichever key is worth more, both belong into the other group. */
    @Test
    fun whoeverMovedToAnotherGroupGivesThatOne() {
        for (worthMore in listOf("the group that was left", "the new group")) {
            // Half of all keys are greater than this one. The phone finds one that fits before it forgets the first of its old keys, of which it keeps 16.
            val a = generateSequence { Node("iMac") }.first { it.tag[0] in "78" }
            val b = Node("Mac")
            val c = Node("Phone")
            val x = Node("iPad")
            pairQr(b, c)
            known(b, c)
            c.leaves(b)
            pairQr(a, x)
            merge(a, b)
            b.until("moved") { b.active() == ids(a, b, c, x) }
            b.leaves(a)
            // Meanwhile the phone changes the key of the old group.
            c.start()
            val theOther = b.savedTag()
            do {
                c.engine.removeMember(newMember(c))
            } while (GroupRules.isGreater(c.tag, theOther) != (worthMore == "the group that was left"))
            val apart = setOf(theOther, c.tag)
            b.start()
            meet(c, b)
            assertEquals(a.engine.snapshot().groupId, c.engine.snapshot().groupId, worthMore)
            assertFalse(c.tag in apart, "changed once more")
            // Whoever was not paired with one of the two comes back later, through the one that it was paired with.
            for (n in listOf(b, c)) n.until("three members") { n.active() == ids(a, b, c) }
            meet(a, b)
            delivers(a, b); delivers(b, c)
            for (n in listOf(a, b, c, x)) n.until("everybody") { n.active() == ids(a, b, c, x) && n.tag == a.tag }
            for (n in listOf(a, b, c, x)) n.stop()
        }
    }

    /**
     * One has moved to another group, and the other one has removed somebody from the one they had together. What the removed device told the one that moved, before that heard of it, does not
     * reach the other one, and it does not come back as somebody else.
     */
    @Test
    fun whatTheOneThatMovedWasToldDoesNotCount() {
        val a = Node("Mac")
        val b = Node("Windows")
        val c = Node("Phone")
        val lost = Node("Lost")
        for (n in listOf(lost, b, c)) pairQr(a, n)
        known(a, b, c, lost)
        val right = assertNotNull(a.record(c.id)?.key)
        for (n in listOf(lost, b, c)) n.leaves(a)
        // One that does not exist, which only the Mac was told of.
        val before = Thief(lost)
        val (ghost, other) = List(2) { Identity.generate() }
        val (ghostId, otherId) = List(2) { newId() }
        fun madeUp(id: String, key: String) = MemberRecord(id, "Ghost", "cli", addedAt = 5, updatedAt = 5, key = key)
        before.calls(a).connected().let { it.send(Msg.members(listOf(madeUp(otherId, other.key)))); it.drain(); it.close() }
        a.until("it is gone") { lost.id !in a.engine.snapshot().online }
        a.engine.removeMember(lost.id)
        a.stop()

        val x = Node("iPhone")
        val y = Node("iPad")
        pairQr(x, y)
        b.start()
        merge(x, b)
        b.until("moved") { b.active() == ids(a, b, c, lost, x, y) }
        for (n in listOf(x, y)) n.stop()
        lost.start()
        meet(lost, b)
        lost.leaves(b)
        val inside = Thief(lost)
        val soon = System.currentTimeMillis() + NearclipEngine.DAY
        inside.calls(b).connected().let {
            it.send(Msg.members(listOf(madeUp(ghostId, ghost.key), assertNotNull(b.record(c.id)).copy(addedAt = soon, updatedAt = soon, key = ghost.key))))
            it.drain()
            assertTrue(ghostId in b.active() && b.record(c.id)?.key == ghost.key, "Windows cannot know better")
            it.close()
        }

        a.start()
        meet(a, b)
        assertEquals(x.saved().groupId, a.engine.snapshot().groupId)
        for (n in listOf(a, b)) {
            n.until("the members") { n.active() == ids(a, b, c, x) }
            assertEquals(right, n.record(c.id)?.key, n.name)
            for (thief in listOf(before, inside)) for ((id, identity) in listOf(lost.id to thief.identity, ghostId to ghost, otherId to other, c.id to ghost))
                assertFalse(thief.hears(n, id, identity).hasKey(), n.name)
        }
        c.start(); x.start(); y.start()
        meet(c, a); meet(x, b); meet(y, x)
        for (n in listOf(a, b, c, x, y)) {
            n.until("everybody") { n.active() == ids(a, b, c, x, y) && n.tag == a.tag }
            assertEquals(right, n.record(c.id)?.key, n.name)
        }
    }

    /** Somebody is added while a connection is being made: this side has said who the members are, and has not heard the other one yet. */
    @Test
    fun whoIsJustConnectingHearsOfANewMember() {
        val a = Node("Mac")
        val other = RawPeer(a, Msg.FEATURES).connected()
        val new = MemberRecord(newId(), "New", Platform.CLI, addedAt = 5, updatedAt = 5)
        val late = RawPeer(a, Msg.FEATURES, device = {
            Thread.sleep(500) // The welcome of the Mac is out by now.
            other.send(Msg.members(listOf(new)))
            a.until("it knows the new one") { a.record(new.id) != null }
            it
        })
        assertTrue(new.id !in ids(late.next("welcome"), "members"))
        assertEquals(listOf(new.id), ids(late.next("members"), "members"))
        assertTrue(RawPeer(a, Msg.FEATURES).drain().none { it.str("t") == "members" }, "nothing is new there")
    }

    /** Both left the old group for the same one, one after the other, and then each of them changed the key of that. */
    @Test
    fun bothMovedToTheSameGroup() {
        val a = Node("iMac")
        val b = Node("Mac")
        val c = Node("Phone")
        val d = Node("Tablet")
        val x = Node("iPad")
        for (n in listOf(c, d)) pairQr(b, n)
        known(b, c, d)
        c.leaves(b)
        val phone = Thief(c)
        pairQr(a, x)
        merge(a, b)
        for (n in listOf(b, d)) n.until("moved") { n.active() == ids(a, b, c, d, x) }
        meet(d, b)
        d.leaves(b)
        c.start()
        meet(c, b)
        c.leaves(b); b.stop(); a.stop()
        for (n in listOf(c, d)) {
            n.start()
            n.engine.removeMember(newMember(n))
            n.engine.snapshot()
            n.stop()
        }
        val apart = listOf(c, d).map { it.savedTag() }
        assertEquals(2, apart.toSet().size)
        c.start(); d.start()
        // The oldest key they have in common is the one of the group that both have left.
        assertEquals(true, phone.calls(d, tag = "00000000000000ff", moved = true).next("welcome").bool("moved"))
        meet(c, d)
        assertFalse(c.tag in apart)
        for (n in listOf(c, d)) assertEquals(ids(a, b, c, d, x), n.active())
        delivers(c, d); delivers(d, c)
    }

    // ---- the key of a member ----

    /** Somebody who still is in the group can get ready for its removal: it says in the name of another device that this has a new key, or connects as that device. */
    @Test
    fun whoeverSpeaksForAnotherDeviceBeforeItsRemovalDoesNotComeBackAsThatOne() {
        for (shows in listOf(false, true)) {
            val a = Node("Mac")
            val b = Node("Windows")
            val c = Node("Phone")
            val lost = Node("Lost")
            for (n in listOf(b, c, lost)) pairQr(a, n)
            known(a, b, c, lost)
            // The PC was not paired with the phone, and has seen it.
            meet(b, c)
            val phone = assertNotNull(c.record(c.id)?.key)
            c.leaves(a, b); lost.leaves(a)
            val thief = Thief(lost)
            val planted = Identity.generate()
            val soon = System.currentTimeMillis() + 60_000
            fun MemberRecord.planted() = copy(addedAt = soon, updatedAt = soon, key = planted.key)
            val sessions = listOf(a, b).map { n ->
                if (shows) thief.calls(n, c.id, planted) { it.planted() }.connected()
                else thief.calls(n).connected().also { it.send(Msg.members(listOf(assertNotNull(n.record(c.id)).planted()))); it.drain() }
            }
            for (n in listOf(a, b)) assertEquals(if (shows) planted.key else phone, n.record(c.id)?.key, "what a device has shown counts more than a record")

            // It is even connected at the moment when it is removed.
            val old = a.tag
            a.engine.removeMember(lost.id)
            for (session in sessions) assertFalse(session.untilClosed().hasKey())
            reconnected(a, b, old)
            for (n in listOf(a, b)) {
                assertFalse(thief.hears(n, c.id, planted) { it.planted() }.hasKey())
                assertFalse(thief.hears(n, c.id, planted, tag = "ffffffffffffffff") { it.planted() }.hasKey())
                assertEquals(if (shows) emptySet() else setOf(c.id), n.waiting)
            }
            // The real one comes back by itself, with the PC when it knows who that is and in any case with the Mac, which it was paired with.
            c.start()
            meet(c, if (shows) a else b)
            assertEquals(ids(a, b, c), c.active())
            for (n in listOf(a, b, c)) n.stop()
        }
    }

    /** The others do not hear of a key that is in doubt: they would take it for certain. */
    @Test
    fun aKeyInDoubtIsNotPassedOn() {
        val a = Node("Mac")
        val c = Node("Phone")
        pairQr(a, c)
        known(a, c)
        c.leaves(a)
        fun key(s: RawPeer) = s.next("welcome").arr("members")!!.objects().first { it.str("id") == c.id }.str("key")
        val (phone, planted) = c.saved().identity to Identity.generate()
        assertEquals(phone.key, key(RawPeer(a, Msg.FEATURES)))
        val other = RawPeer(a, Msg.FEATURES).connected()
        RawPeer(a, Msg.FEATURES, id = c.id, identity = planted).connected().close()
        assertTrue(other.drain().filter { it.str("t") == "members" }.flatMap { it.arr("members")!!.objects() }.none { it.str("key") == planted.key })
        assertEquals(planted.key, a.record(c.id)?.key)
        assertNull(key(RawPeer(a, Msg.FEATURES)))
        a.restart()
        assertNull(key(RawPeer(a, Msg.FEATURES)))
        // A device that is added now does not know it, until the phone itself shows it.
        val b = Node("Windows")
        pairQr(a, b)
        assertNull(b.record(c.id)?.key)
        c.start()
        meet(c, b)
        assertEquals(phone.key, b.record(c.id)?.key)
    }

    // ---- keys in records ----

    @Test
    fun theKeyThatIsKnownStaysUnlessTheDeviceWasPairedAgain() {
        val (one, two) = List(2) { Identity.generate().key }
        val id = newId()
        fun record(key: String?, added: Long = 10, updated: Long = 20) = MemberRecord(id, "x", "cli", addedAt = added, updatedAt = updated, key = key)
        fun merged(known: MemberRecord, new: MemberRecord) = (MemberRecord.merge(known, new) ?: known).key
        assertEquals(one, merged(record(one), record(two, updated = 30)))
        assertEquals(two, merged(record(one), record(two, added = 11)), "also when the record itself is not newer")
        assertEquals(one, merged(record(one), record(null, added = 11, updated = 30)))
        assertEquals(two, merged(record(null), record(two, added = 9, updated = 10)))
        assertNull(MemberRecord.merge(record(one), record(two)))
        assertNull(MemberRecord.fromJson(JsonObject(record(one).toJson() + ("key" to kotlinx.serialization.json.JsonPrimitive("AAAA"))))!!.key)

        // A member from before 1.9 passes records on without it. Whoever knows it adds it again.
        val a = Node("Mac")
        val b = Node("Phone")
        pairQr(a, b)
        known(a, b)
        val key = a.record(b.id)?.key
        val old = RawPeer(a, Msg.FEATURES - "identity1").connected()
        val renamed = assertNotNull(a.record(b.id)).let { it.copy(name = "Renamed", key = null, updatedAt = it.updatedAt + 1) }
        old.send(Msg.members(listOf(renamed)))
        a.until("renamed") { a.record(b.id)?.name == "Renamed" }
        assertEquals(key, a.record(b.id)?.key)
        // An installation stays who it is.
        val own = a.record(a.id)?.key
        a.restart()
        assertEquals(own, a.record(a.id)?.key)
        a.engine.leaveGroup()
        assertEquals(own, a.record(a.id)?.key)
    }

    /**
     * After a time with an older version a device has another identity than the others remember. It is a member like before, but nobody can tell it from somebody who
     * speaks for it. So it is not given a new key by itself until it has been the same one for a while, or is paired again.
     */
    @Test
    fun anotherIdentityCountsAfterAWhile() {
        var skew = 0L
        val clock = { System.currentTimeMillis() + skew }
        val a = Node("Mac", clock = clock)
        val b = Node("Phone", clock = clock)
        val c = Node("Tablet", clock = clock)
        for (n in listOf(b, c)) pairQr(a, n)
        known(a, b, c)
        for (n in listOf(b, c)) {
            n.leaves(a)
            n.changeState { JsonObject(it - "identity") }
            n.start()
            val key = n.record(n.id)?.key
            assertNotEquals(a.record(n.id)?.key, key)
            meet(n, a)
            assertEquals(key, a.record(n.id)?.key)
            delivers(a, n); delivers(n, a)
        }
        fun change() = a.tag.also { a.engine.removeMember(newMember(a)) }

        val old = change()
        a.until("both are gone") { !(a isUp b) && !(a isUp c) }
        assertEquals(emptySet(), a.waiting)
        assertEquals(ids(b, c), a.engine.snapshot().repair.keys)
        assertEquals(old, b.tag)
        for (n in listOf(b, c)) pairQr(a, n)
        a.until("paired again") { a isUp b && a isUp c }
        change()
        for (n in listOf(b, c)) a.until("${n.name} has the new key") { a isUp n && a.tag == n.tag }

        // Again another one, and this time nobody pairs it.
        c.leaves(a)
        c.changeState { JsonObject(it - "identity") }
        c.start()
        meet(c, a)
        for (days in listOf(20, 11)) {
            c.leaves(a)
            skew += days * NearclipEngine.DAY
            c.start()
            meet(c, a)
        }
        change()
        a.until("it is the same one for a month") { a isUp c && a.tag == c.tag }
    }

    /** Devices that do not meet it cannot see who it is, and take the right key from a record of its own. */
    @Test
    fun aDeviceSetsRightWhatTheOthersKnowAboutIt() {
        val a = Node("Mac")
        val b = Node("Phone")
        pairQr(a, b)
        known(a, b)
        b.changeOwnTimes(back = 120_000)
        meet(b, a)
        val own = assertNotNull(b.record(b.id))
        val other = RawPeer(b, Msg.FEATURES)
        other.connected()
        other.send(Msg.members(listOf(own.copy(addedAt = own.addedAt + 5, key = Identity.generate().key))))
        val answer = MemberRecord.fromJson(other.next("members").arr("members")!!.objects().single())!!
        assertEquals(own.key, answer.key)
        assertTrue(answer.addedAt > own.addedAt + 5, "a later one, so that it is taken")
    }

    /** As if the device had started so long ago. */
    private fun Node.changeOwnTimes(back: Long) {
        stop()
        changeState { st ->
            JsonObject(st + ("members" to kotlinx.serialization.json.JsonArray(st.arr("members")!!.objects().map {
                if (it.str("id") != id) it else JsonObject(it + ("updatedAt" to kotlinx.serialization.json.JsonPrimitive(it.long("updatedAt")!! - back)))
            })))
        }
        start()
    }

    private fun newMember(a: Node): String = RawPeer(a, Msg.FEATURES).connected().also { it.close() }.id

    @Test
    fun oldKeysAreNotKeptForEver() {
        var skew = 0L
        val clock = { System.currentTimeMillis() + skew }
        val a = Node("Mac", clock = clock)
        val c = Node("Phone", clock = clock)
        pairQr(a, c)
        known(a, c)
        c.leaves(a)
        repeat(OldKey.MOST + 4) {
            a.engine.removeMember(newMember(a))
            a.engine.snapshot()
        }
        a.until("the last ones") { a.saved().oldKeys.size == OldKey.MOST }
        skew += 365 * NearclipEngine.DAY - 60_000
        Thread.sleep(500)
        assertEquals(setOf(c.id), a.waiting)
        skew += 120_000
        a.until("a year is over") { a.waiting.isEmpty() && a.saved().oldKeys.isEmpty() }
        assertEquals(setOf(c.id), a.engine.snapshot().repair.keys)
    }
}
