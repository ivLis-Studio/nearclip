package studio.ivlis.nearclip.ui.home

import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.produceState
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Shape
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.unit.dp
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import studio.ivlis.nearclip.R
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.runtime.ImageTools
import studio.ivlis.nearclip.ui.components.Sym

/** The picture of the page behind a link (DESIGN §10.3), [width] × [height] pixels large. [read] gets its file, which takes a moment. */
class PagePicture private constructor(val sha: String, val width: Int, val height: Int, val read: () -> ByteArray?) {
    /** The others are mostly logos, which stay whole. */
    val isWide: Boolean get() = width >= 400 && width >= 1.2 * height

    companion object {
        /** Null when [clip] has none. */
        fun of(clip: Clip, read: (Clip) -> ByteArray?): PagePicture? {
            val sha = clip.linkPicture.takeIf { clip.hasLinkPicture } ?: return null
            return PagePicture(sha, clip.w ?: return null, clip.h ?: return null) { read(clip) }
        }
    }
}

/** [px]: how many pixels its longer side has on the screen. Until it is there, or when it cannot be read, the sign for links stands in its place. */
@Composable
fun PagePictureTile(picture: PagePicture, px: Int, shape: Shape, modifier: Modifier = Modifier) {
    val bitmap by produceState(ImageTools.knownLinkPicture(picture.sha, px), picture.sha, px) {
        value = withContext(Dispatchers.IO) { ImageTools.linkPicture(picture.sha, px, picture.read) }
    }
    val shown = bitmap
    Box(
        modifier
            .clip(shape)
            .background(if (shown == null) MaterialTheme.colorScheme.secondaryContainer else Color.White)
            // Many are white at their edges.
            .then(if (shown == null) Modifier else Modifier.border(1.dp, MaterialTheme.colorScheme.outlineVariant.copy(alpha = 0.6f), shape)),
        contentAlignment = Alignment.Center,
    ) {
        if (shown != null) Image(shown.asImageBitmap(), null, Modifier.fillMaxSize(), contentScale = if (picture.isWide) ContentScale.Crop else ContentScale.Fit)
        else Sym(R.drawable.ic_link, null, tint = MaterialTheme.colorScheme.onSecondaryContainer)
    }
}
