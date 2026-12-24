package studio.ivlis.nearclip

import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.os.Bundle
import android.os.SystemClock
import android.view.InputDevice
import android.view.MotionEvent
import android.view.accessibility.AccessibilityNodeInfo
import androidx.test.core.app.ActivityScenario
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.filters.SdkSuppress
import androidx.test.platform.app.InstrumentationRegistry
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.runtime.Nearclip
import studio.ivlis.nearclip.ui.MainActivity
import studio.ivlis.nearclip.ui.Routes
import java.io.ByteArrayOutputStream
import kotlin.math.abs

/** The large view (DESIGN §9.3) with real fingers: two of them, a double tap, dragging, and selecting a part of a text. */
@RunWith(AndroidJUnit4::class)
class LargeViewTest {
    private val instrumentation = InstrumentationRegistry.getInstrumentation()
    private val context = instrumentation.targetContext
    private val runtime = Nearclip.get(context)
    private val original = runtime.settings.value
    private val made = ArrayList<String>()

    @Before
    fun quiet() = runtime.settings.update { it.copy(onboardingDone = true, sendOnOpen = false, copyNewestOnOpen = false, appLock = false, hideCapture = false) }

    @After
    fun restore() {
        runtime.engine.delete(made)
        runtime.settings.update { original }
    }

    private fun waitUntil(message: String, condition: () -> Boolean) {
        val end = System.nanoTime() + 10_000_000_000L
        while (!condition() && System.nanoTime() < end) Thread.sleep(50)
        assertTrue(message, condition())
    }

    private fun view(clip: Clip, block: () -> Unit) {
        made.add(clip.id)
        ActivityScenario.launch<MainActivity>(MainActivity.routeIntent(context, Routes.view(clip.id))).use {
            Thread.sleep(1_500)
            block()
        }
    }

    // ---- pictures ----

    /** 2000 × 2000, red and green above, blue and yellow below. */
    private fun quarters(): Clip {
        val picture = Bitmap.createBitmap(2000, 2000, Bitmap.Config.ARGB_8888)
        val paint = Paint()
        for ((i, color) in COLORS.withIndex()) Canvas(picture).drawRect(1000f * (i % 2), 1000f * (i / 2), 1000f * (i % 2 + 1), 1000f * (i / 2 + 1), paint.apply { this.color = color })
        val png = ByteArrayOutputStream().also { picture.compress(Bitmap.CompressFormat.PNG, 100, it) }.toByteArray()
        return runtime.engine.sendImage(png, "image/png", 2000, 2000).clip!!
    }

    /** What is seen around the middle of the screen, [dx] and [dy] of its width away: one of [COLORS], or null. */
    private fun colorAt(dx: Float, dy: Float): Int? {
        val screen = instrumentation.uiAutomation.takeScreenshot()
        val (x, y) = middle()
        val seen = screen.getPixel((x + dx * screen.width).toInt(), (y + dy * screen.width).toInt())
        return COLORS.firstOrNull { c -> listOf(Color.red(c) - Color.red(seen), Color.green(c) - Color.green(seen), Color.blue(c) - Color.blue(seen)).all { abs(it) < 30 } }
    }

    private fun corners() = listOf(-0.4f to -0.4f, 0.4f to -0.4f, -0.4f to 0.4f, 0.4f to 0.4f).map { (dx, dy) -> colorAt(dx, dy) }

    /** The middle of the picture's window. */
    private fun middle(): Pair<Float, Float> {
        val label = context.getString(R.string.image_from, runtime.thisDeviceLabel())
        val box = android.graphics.Rect()
        checkNotNull(find { it.contentDescription == label }) { "no picture on the screen" }.getBoundsInScreen(box)
        return box.exactCenterX() to box.exactCenterY()
    }

    private fun send(action: Int, down: Long, vararg fingers: Pair<Float, Float>) {
        val properties = Array(fingers.size) { i -> MotionEvent.PointerProperties().apply { id = i; toolType = MotionEvent.TOOL_TYPE_FINGER } }
        val coordinates = Array(fingers.size) { i -> MotionEvent.PointerCoords().apply { x = fingers[i].first; y = fingers[i].second; pressure = 1f; size = 1f } }
        val event = MotionEvent.obtain(down, SystemClock.uptimeMillis(), action, fingers.size, properties, coordinates, 0, 0, 1f, 1f, 0, 0, InputDevice.SOURCE_TOUCHSCREEN, 0)
        instrumentation.uiAutomation.injectInputEvent(event, true)
        event.recycle()
    }

    /** Two fingers around ([x], [y]) go from [from] to [to] pixels apart. */
    private fun pinch(x: Float, y: Float, from: Float, to: Float) {
        val down = SystemClock.uptimeMillis()
        val second = MotionEvent.ACTION_POINTER_DOWN or (1 shl MotionEvent.ACTION_POINTER_INDEX_SHIFT)
        fun at(apart: Float) = arrayOf(x - apart / 2 to y, x + apart / 2 to y)
        send(MotionEvent.ACTION_DOWN, down, at(from)[0])
        send(second, down, *at(from))
        for (i in 1..20) {
            send(MotionEvent.ACTION_MOVE, down, *at(from + (to - from) * i / 20))
            Thread.sleep(12)
        }
        send(MotionEvent.ACTION_POINTER_UP or (1 shl MotionEvent.ACTION_POINTER_INDEX_SHIFT), down, *at(to))
        send(MotionEvent.ACTION_UP, down, at(to)[0])
        Thread.sleep(700)
    }

    private fun drag(fromX: Float, fromY: Float, dx: Float, dy: Float) {
        val down = SystemClock.uptimeMillis()
        send(MotionEvent.ACTION_DOWN, down, fromX to fromY)
        for (i in 1..20) {
            send(MotionEvent.ACTION_MOVE, down, fromX + dx * i / 20 to fromY + dy * i / 20)
            Thread.sleep(12)
        }
        // Resting before it is lifted, the finger does not push the picture on.
        repeat(8) { Thread.sleep(20); send(MotionEvent.ACTION_MOVE, down, fromX + dx to fromY + dy) }
        send(MotionEvent.ACTION_UP, down, fromX + dx to fromY + dy)
        Thread.sleep(700)
    }

    private fun doubleTap(x: Float, y: Float) {
        repeat(2) {
            val down = SystemClock.uptimeMillis()
            send(MotionEvent.ACTION_DOWN, down, x to y)
            send(MotionEvent.ACTION_UP, down, x to y)
            Thread.sleep(80)
        }
        Thread.sleep(900)
    }

    @Test
    fun fingersZoomAndMoveAPicture() = view(quarters()) {
        assertEquals("all of the picture", COLORS, corners())
        val (x, y) = middle()
        // Around a point in the upper left quarter, which then fills the window.
        pinch(x - 250, y - 250, 120f, 900f)
        assertEquals(List(4) { COLORS[0] }, corners())
        // Pushed all the way to the left and up, the other end of the picture shows, and no further.
        repeat(8) { drag(x + 300, y + 300, -600f, -600f) }
        assertEquals(List(4) { COLORS[3] }, corners())
        pinch(x, y, 900f, 60f)
        assertEquals("the whole picture again", COLORS, corners())
        doubleTap(x + 500, y - 500)
        // Twice as large, around the green quarter. Upwards the window leaves less room, so half of the yellow one shows as well.
        assertEquals(listOf(COLORS[1], COLORS[1], COLORS[3], COLORS[3]), corners())
        doubleTap(x, y)
        assertEquals(COLORS, corners())
    }

    // ---- text ----

    private fun find(what: (AccessibilityNodeInfo) -> Boolean): AccessibilityNodeInfo? {
        fun look(node: AccessibilityNodeInfo?): AccessibilityNodeInfo? {
            if (node == null || what(node)) return node
            for (i in 0 until node.childCount) look(node.getChild(i))?.let { return it }
            return null
        }
        return look(instrumentation.uiAutomation.rootInActiveWindow)
    }

    private fun select(node: AccessibilityNodeInfo, from: Int, to: Int) {
        node.performAction(AccessibilityNodeInfo.ACTION_FOCUS)
        node.performAction(AccessibilityNodeInfo.ACTION_SET_SELECTION, Bundle().apply {
            putInt(AccessibilityNodeInfo.ACTION_ARGUMENT_SELECTION_START_INT, from)
            putInt(AccessibilityNodeInfo.ACTION_ARGUMENT_SELECTION_END_INT, to)
        })
        Thread.sleep(300)
        node.performAction(AccessibilityNodeInfo.ACTION_COPY)
    }

    private fun texts() = runtime.engine.state.value.history.map { it.text }

    @Test
    @SdkSuppress(minSdkVersion = 33) // isTextSelectable
    fun aCopiedPartIsANewItem() {
        val stamp = System.nanoTime().toString()
        view(runtime.engine.sendText("Order $stamp ships tomorrow").clip!!) {
            select(checkNotNull(find { it.isTextSelectable && it.text?.contains(stamp) == true }), 6, 6 + stamp.length)
            waitUntil("the part is not in the history") { stamp in texts() }
            made.add(runtime.engine.state.value.history.first { it.text == stamp }.id)
            assertEquals("the item stays as it is", 1, texts().count { it == "Order $stamp ships tomorrow" })
        }
    }

    /** Only the beginning of a long text is laid out at first, but "Select all" means all of it. */
    @Test
    @SdkSuppress(minSdkVersion = 33) // isTextSelectable
    fun selectAllOfALongTextIsAllOfIt() {
        val stamp = System.nanoTime().toString()
        val long = List(9_000) { "Line $it of $stamp" }.joinToString("\n")
        val started = System.nanoTime()
        view(runtime.engine.sendText(long).clip!!) {
            // Below a second on a phone, up to 6 s on an emulator of the CI.
            assertTrue("opened after ${(System.nanoTime() - started) / 1_000_000} ms", System.nanoTime() - started < 15_000_000_000)
            val node = checkNotNull(find { it.isTextSelectable && it.text?.contains(stamp) == true })
            assertTrue("${node.text.length} of ${long.length}", node.text.length < long.length)
            select(node, 0, node.text.length)
            Thread.sleep(1_000)
            // The same content again makes no second item; a part of it would.
            assertEquals(listOf(long), texts().filter { it?.contains(stamp) == true }.distinct())
        }
    }

    @Test
    fun theViewGoesWithItsItem() {
        val clip = runtime.engine.sendText("Goes away " + System.nanoTime()).clip!!
        view(clip) {
            assertNotNull(find { it.text?.toString() == clip.text })
            runtime.engine.delete(listOf(clip.id))
            val home = context.getString(R.string.search_history)
            waitUntil("the view of a deleted item stays open") { find { it.text == home || it.contentDescription == home } != null }
        }
    }

    private companion object {
        val COLORS = listOf(Color.RED, Color.GREEN, Color.BLUE, Color.YELLOW)
    }
}
