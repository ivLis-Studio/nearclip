package studio.ivlis.nearclip.core

import studio.ivlis.nearclip.core.engine.EngineEvent
import studio.ivlis.nearclip.core.engine.MemberCheck
import studio.ivlis.nearclip.core.engine.PairPromptInfo
import studio.ivlis.nearclip.core.engine.Persistence
import studio.ivlis.nearclip.core.store.FileStore
import java.util.concurrent.CompletableFuture
import java.util.concurrent.TimeUnit
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotEquals
import kotlin.test.assertNotNull
import kotlin.test.assertTrue

/** PROTOCOL §5.3 between in-process engines: merging two groups, with members that are away or were removed before. */
class MergeTest : EngineTest() {
    private fun Node.members(): Set<String> = engine.snapshot().members.filter { !it.removed }.map { it.id }.toSet()

    private fun Node.offline(from: Node) {
        stop()
        from.until("$name offline") { id !in from.engine.snapshot().online }
    }

    /** [a] starts by code; returns the prompt [b] shows. */
    private fun offer(a: Node, b: Node): PairPromptInfo {
        a.mark(); b.mark()
        a.engine.pairWithCode(listOf(b.endpoint))
        return b.await<EngineEvent.PairPrompt>("prompt") { it is EngineEvent.PairPrompt }.prompt
    }

    /** What [a] shows once [b] agreed. */
    private fun confirmation(a: Node): EngineEvent.PairSas =
        a.await("confirmation") { it is EngineEvent.PairSas && it.confirmOffer }

    /** [a]'s group stays, and [b] moves with its group. */
    private fun merge(a: Node, b: Node): PairPromptInfo {
        val prompt = offer(a, b)
        assertTrue(prompt.merge)
        b.engine.answerPairPrompt(true)
        val sas = confirmation(a)
        assertTrue(sas.merge)
        assertEquals(prompt.sas, sas.sas)
        a.engine.confirmOffer(sas.sas)
        for ((node, peer) in listOf(a to b, b to a)) node.await<EngineEvent.Paired>("paired") { it is EngineEvent.Paired && it.peerId == peer.id }
        return prompt
    }

    private fun delivers(from: Node, to: Node, text: String) {
        from.engine.sendText(text)
        to.clip(text)
    }

    private fun Node.state(id: String): MemberCheck.State? {
        val f = CompletableFuture<List<MemberCheck>>()
        engine.checkConnections { f.complete(it) }
        return f.get(10, TimeUnit.SECONDS).firstOrNull { it.id == id }?.state
    }

    /** The previous groups a device keeps on disk. */
    private fun Node.previousGroups(): Int = assertNotNull(Persistence.loadState(FileStore(dir, cleanTemps = false, migrateBlobs = false))).previous.size

    @Test
    fun aMemberThatWasAwayFollowsTheMerge() {
        val x = Node("Windows")
        val a = Node("A")
        val b = Node("B", tune = { it.copy(checkTimeoutMs = 500) })
        val y = Node("Phone")
        pairQr(x, a)
        pairQr(b, y)
        delivers(a, x, "only in the first group")
        delivers(b, y, "only in the second group")
        val oldGroup = b.engine.snapshot().groupId
        y.offline(b)

        val prompt = merge(a, b)
        assertEquals(setOf("Windows", "A", "B", "Phone"), prompt.name.split(", ").toSet())
        assertEquals(listOf("Phone"), prompt.waiting)
        val everyone = setOf(x, a, b, y).map { it.id }.toSet()
        for (n in listOf(x, a, b)) n.until("merged") { n.members() == everyone }
        assertEquals(a.engine.snapshot().groupId, b.engine.snapshot().groupId)
        assertEquals(setOf(y.id), b.engine.snapshot().waiting)
        assertEquals(emptySet(), a.engine.snapshot().waiting, "only the device that moved can hand the group over")
        assertEquals(MemberCheck.State.WAITING, b.state(y.id))

        // The device that moved keeps the old key over a restart, and the phone never hears of a new pairing.
        b.restart()
        assertEquals(setOf(y.id), b.engine.snapshot().waiting)
        y.start()
        assertEquals(oldGroup, y.engine.snapshot().groupId)
        y.engine.connect(b.endpoint)
        y.until("followed") { y.members() == everyone && y.engine.snapshot().groupId == a.engine.snapshot().groupId }
        y.engine.connect(b.endpoint)
        b.until("phone back") { y.id in b.engine.snapshot().online }
        assertEquals(emptySet(), b.engine.snapshot().waiting)
        delivers(b, y, "after the merge")
        delivers(y, b, "and back")
        assertFalse(y.history().any { it.text == "only in the first group" }, "pre-merge history escaped")
        assertFalse((x.history() + a.history()).any { it.text == "only in the second group" }, "pre-merge history escaped")
        b.stop()
        assertEquals(0, b.previousGroups(), "nobody waits for the old key any more")
    }

    @Test
    fun theOldKeyGoesWhenAMemberThatKnowsItIsRemoved() {
        val x = Node("Windows")
        val a = Node("A")
        val b = Node("B")
        val y = Node("Removed")
        val z = Node("Late")
        pairQr(x, a)
        pairQr(b, y)
        pairQr(b, z)
        y.offline(b)
        z.offline(b)
        assertEquals(setOf("Removed", "Late"), merge(a, b).waiting.toSet())
        assertEquals(setOf(y.id, z.id), b.engine.snapshot().waiting)
        b.engine.removeMember(y.id)
        b.until("nobody waits") { b.engine.snapshot().waiting.isEmpty() }
        val group = b.engine.snapshot().groupId
        for (n in listOf(y, z)) {
            n.start()
            n.engine.connect(b.endpoint)
        }
        Thread.sleep(1_500)
        assertNotEquals(group, y.engine.snapshot().groupId, "a removed device was handed the group")
        assertNotEquals(group, z.engine.snapshot().groupId, "the old key still opened the group")
        assertTrue(b.engine.snapshot().online.none { it == y.id || it == z.id })
        b.stop()
        assertEquals(0, b.previousGroups())
    }

    /** A record of a removed device, or of one that left, does not stand in the way. */
    @Test
    fun aDeviceThatWasRemovedBeforeCanMerge() {
        val x = Node("Windows")
        val a = Node("A")
        val b = Node("B")
        val y = Node("Mac")
        pairQr(b, a)
        pairQr(b, y)
        a.mark()
        b.engine.removeMember(a.id)
        a.await<EngineEvent.Left>("left") { it is EngineEvent.Left }
        assertTrue(b.engine.snapshot().members.any { it.id == a.id && it.removed })
        pairQr(x, a)
        b.until("Mac back with the new key") { y.id in b.engine.snapshot().online }

        val everyone = setOf(x, a, b, y).map { it.id }.toSet()
        val prompt = merge(a, b)
        assertEquals(listOf("A", "B", "Mac", "Windows"), prompt.name.split(", ").sorted())
        for (n in listOf(x, a, b, y)) n.until("four members") { n.members() == everyone }
        for (n in listOf(x, a, b, y)) n.mark()
        x.engine.connect(b.endpoint)
        y.engine.connect(b.endpoint)
        b.until("everyone connected") { b.engine.snapshot().online.containsAll(listOf(x.id, y.id)) }
        delivers(x, y, "through B")
        delivers(a, y, "from the device that was removed once")
        for (n in listOf(x, a, b, y)) {
            assertEquals(everyone, n.members(), "an old record removed somebody")
            assertTrue(n.events.drop(n.cursor).none { it is EngineEvent.Left })
        }
    }

    /** Both sides check again that their lists are still what the two people approved. */
    @Test
    fun aMergeStopsWhenAListChangedMeanwhile() {
        val x = Node("Windows")
        val a = Node("A")
        val b = Node("B")
        val y = Node("Phone")
        pairQr(x, a)
        pairQr(b, y)
        val groups = listOf(a, b).map { it.engine.snapshot().groupId }
        fun stillApart() {
            assertEquals(groups, listOf(a, b).map { it.engine.snapshot().groupId })
            assertFalse(b.id in a.members())
            assertFalse(a.id in b.members())
        }

        // The list of the device that accepts, while its prompt is open.
        offer(a, b)
        b.engine.rename("B renamed")
        b.engine.answerPairPrompt(true)
        assertEquals("group_changed", a.await<EngineEvent.PairFailed>("stopped") { it is EngineEvent.PairFailed }.reason)
        stillApart()

        // The list of the device that started, after the other side approved.
        a.until("ready again") { !a.engine.snapshot().joining && !b.engine.snapshot().joining && b.engine.snapshot().prompt == null }
        offer(a, b)
        b.engine.answerPairPrompt(true)
        val sas = confirmation(a)
        a.engine.removeMember(x.id)
        a.engine.confirmOffer(sas.sas)
        assertEquals("group_changed", a.await<EngineEvent.PairFailed>("stopped") { it is EngineEvent.PairFailed }.reason)
        b.until("free again") { !b.engine.snapshot().joining && b.engine.snapshot().prompt == null }
        stillApart()
        assertEquals(setOf(b.id, y.id), b.members())
        delivers(b, y, "the second group still works")

        // Trying again works: nothing was left behind.
        offer(b, a)
        a.engine.answerPairPrompt(true)
        b.engine.confirmOffer(confirmation(b).sas)
        a.until("joined") { a.members() == setOf(a.id, b.id, y.id) }
    }
}
