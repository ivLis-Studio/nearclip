package studio.ivlis.nearclip

import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.delay
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.advanceTimeBy
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Assertions.assertNull
import org.junit.jupiter.api.Test
import studio.ivlis.nearclip.runtime.Hidden
import studio.ivlis.nearclip.runtime.Removal
import studio.ivlis.nearclip.runtime.Removals

/** Taking back a deletion (DESIGN §9.9). */
@OptIn(ExperimentalCoroutinesApi::class)
class RemovalsTest {
    private val final = ArrayList<Removal>()
    private fun TestScope.removals() = Removals(backgroundScope, { Removals.WAIT_MS }) {
        final.add(it)
        delay(300) // until the history shows it
    }

    private val one = Removal.Items(setOf("a", "a2"), 1)
    private val many = Removal.Items(setOf("b", "c"), 2)

    @Test
    fun hidesAtOnceAndDeletesAfterFiveSeconds() = runTest {
        val removals = removals()
        removals.start(one)
        assertEquals(Hidden(clips = setOf("a", "a2")), removals.hidden.value)
        advanceTimeBy(4_999)
        assertEquals(one, removals.waiting.value)
        assertEquals(emptyList<Removal>(), final)
        advanceTimeBy(2)
        assertNull(removals.waiting.value)
        assertEquals(listOf<Removal>(one), final)
        // Hidden until the history has caught up: nothing flashes back.
        assertEquals(setOf("a", "a2"), removals.hidden.value.clips)
        advanceTimeBy(300)
        assertEquals(Hidden(), removals.hidden.value)
    }

    @Test
    fun undoBringsBackAndDeletesNothing() = runTest {
        val removals = removals()
        removals.start(Removal.Folder("Work"))
        assertEquals(setOf("Work"), removals.hidden.value.folders)
        advanceTimeBy(4_000)
        removals.undo()
        assertEquals(Hidden(), removals.hidden.value)
        advanceTimeBy(60_000)
        assertEquals(emptyList<Removal>(), final)
        removals.undo()
        assertEquals(Hidden(), removals.hidden.value)
    }

    @Test
    fun theNextOneAndLeavingMakeItFinal() = runTest {
        val removals = removals()
        removals.start(one)
        // The same swipe reported twice is one deletion.
        removals.start(one)
        runCurrent()
        assertEquals(emptyList<Removal>(), final)
        advanceTimeBy(2_000)
        removals.start(many)
        runCurrent()
        assertEquals(listOf<Removal>(one), final)
        assertEquals(setOf("a", "a2", "b", "c"), removals.hidden.value.clips)
        // The new one has its own five seconds.
        advanceTimeBy(4_000)
        assertEquals(many, removals.waiting.value)
        removals.finish()
        runCurrent()
        assertEquals(listOf<Removal>(one, many), final)
        advanceTimeBy(60_000)
        assertEquals(listOf<Removal>(one, many), final)
        assertEquals(Hidden(), removals.hidden.value)
    }
}
