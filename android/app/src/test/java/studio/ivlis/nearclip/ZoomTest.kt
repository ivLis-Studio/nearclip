package studio.ivlis.nearclip

import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Assertions.assertTrue
import org.junit.jupiter.api.Test
import studio.ivlis.nearclip.ui.view.Picture
import studio.ivlis.nearclip.ui.view.Zoom

/** The large view of pictures (DESIGN §9.3). */
class ZoomTest {
    private val window = Size(1000f, 2000f)

    /** The point of the picture that is at [at] in the window. */
    private fun Zoom.under(at: Offset) = (at - area.topLeft) / scale

    private fun assertNear(want: Offset, got: Offset) = assertTrue((want - got).getDistance() < 0.05f, "$want and $got")

    @Test
    fun startsWithAllOfThePicture() {
        val photo = Zoom(window, Size(4000f, 3000f))
        assertEquals(0.25f, photo.scale)
        assertEquals(0f, photo.area.left)
        assertEquals(625f, photo.area.top)
        // Small pictures grow, but not beyond the largest zoom.
        assertEquals(5f, Zoom(window, Size(200f, 100f)).scale)
        assertEquals(Zoom.MOST, Zoom(window, Size(16f, 16f)).scale)
    }

    @Test
    fun zoomsAroundThePointUnderTheFinger() {
        val at = Offset(300f, 900f)
        val start = Zoom(window, Size(4000f, 3000f))
        val near = start.by(5f, at)
        assertEquals(1.25f, near.scale)
        assertNear(start.under(at), near.under(at))
        assertNear(near.under(Offset(700f, 1100f)), near.by(1.7f, Offset(700f, 1100f)).under(Offset(700f, 1100f)))
    }

    @Test
    fun staysBetweenTheWholePictureAnd800Percent() {
        val start = Zoom(window, Size(4000f, 3000f))
        assertEquals(8f, start.by(1000f, Offset.Zero).scale)
        val back = start.by(1000f, Offset.Zero).by(0.0001f, Offset(900f, 100f))
        assertTrue(back.isFit)
        assertNear(Offset.Zero, back.offset)
        // Nothing to zoom: it fills the window at 800 % already.
        assertEquals(8f, Zoom(window, Size(10f, 10f)).by(3f, Offset.Zero).scale)
    }

    @Test
    fun edgesStayAtTheEdgesOfTheWindow() {
        val near = Zoom(window, Size(4000f, 3000f)).by(4f, Offset(500f, 1000f))
        val corner = near.moved(Offset(99_999f, 99_999f)).area
        assertEquals(0f, corner.left)
        assertEquals(0f, corner.top)
        val other = near.moved(Offset(-99_999f, -99_999f)).area
        assertEquals(1000f, other.right)
        assertEquals(2000f, other.bottom)
        // Lower than the window: it stays in the middle, however far it is pushed.
        val wide = Zoom(window, Size(4000f, 1000f)).by(2f, Offset(500f, 1000f)).moved(Offset(0f, 700f)).area
        assertEquals(1000f, wide.center.y)
    }

    @Test
    fun doubleTapGoesTo100PercentAndBack() {
        assertEquals(1f, Zoom(window, Size(4000f, 3000f)).toggled)
        // 100 % would hardly be a difference for a screenshot of this phone.
        assertEquals(2f, Zoom(window, Size(1000f, 2000f)).toggled)
        assertEquals(8f, Zoom(window, Size(150f, 150f)).toggled)
        val near = Zoom(window, Size(4000f, 3000f)).by(4f, Offset(500f, 1000f))
        assertEquals(near.fit, near.toggled)
    }

    @Test
    fun decodesNoMoreThanTheWindowShows() {
        assertEquals(1, Picture.sampleFor(8f))
        assertEquals(1, Picture.sampleFor(0.51f))
        assertEquals(2, Picture.sampleFor(0.5f))
        assertEquals(2, Picture.sampleFor(0.27f))
        assertEquals(8, Picture.sampleFor(0.09f))
    }
}
