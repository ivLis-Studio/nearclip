package studio.ivlis.nearclip.ui.view

import android.text.format.Formatter
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.sizeIn
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.BottomAppBarDefaults
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilledTonalButton
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TopAppBarDefaults
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.produceState
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.hapticfeedback.HapticFeedbackType
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalHapticFeedback
import androidx.compose.ui.platform.LocalResources
import androidx.compose.ui.platform.LocalWindowInfo
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.paneTitle
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import studio.ivlis.nearclip.R
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.model.TextTools
import studio.ivlis.nearclip.runtime.ImageTools
import studio.ivlis.nearclip.ui.ClipLook
import studio.ivlis.nearclip.ui.Format
import studio.ivlis.nearclip.ui.components.Sym
import studio.ivlis.nearclip.ui.home.KeywordTag
import studio.ivlis.nearclip.ui.home.PagePicture
import studio.ivlis.nearclip.ui.home.PagePictureTile
import studio.ivlis.nearclip.ui.home.keywordsLabel
import studio.ivlis.nearclip.ui.home.linkHost
import studio.ivlis.nearclip.ui.home.rememberNow
import studio.ivlis.nearclip.ui.home.sensitiveCountdown
import studio.ivlis.nearclip.ui.home.sensitiveTitle
import studio.ivlis.nearclip.ui.theme.largeLetters
import java.io.File
import java.text.BreakIterator

/** What can be done in the large view. Each returns whether it worked. */
class LargeViewActions(
    val copy: () -> Boolean,
    /** A part of the text: a new copy like any other. */
    val copyPart: (String) -> Boolean,
    /** Lines copied from an image, 0 without text, null when it cannot be read. */
    val copyText: suspend () -> Int?,
    /** What the QR code says, on this device only. */
    val copyQrCode: (String) -> Boolean,
    val openLink: (String) -> Unit,
)

/**
 * One item of the history on the whole screen (DESIGN §9.3): text to select from, or a picture to zoom into, with where it comes from
 * above and what can be done with it below. [picture]: the file of an image, off the main thread. [pagePicture]: of the page behind a link (§10.3).
 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun LargeView(clip: Clip, sourceName: String, picture: (() -> File)?, pagePicture: PagePicture?, qrCode: String?, actions: LargeViewActions, onBack: () -> Unit) {
    val context = LocalContext.current
    val resources = LocalResources.current
    val scope = rememberCoroutineScope()
    val haptic = LocalHapticFeedback.current
    // Sensitive items stay masked until the user wants to see them (DESIGN §7.1).
    var revealed by remember { mutableStateOf(false) }
    val masked = clip.isSensitive && !revealed
    var copied by remember { mutableStateOf(false) }
    /** What became of the last action, in place of the size. */
    var status by remember { mutableStateOf<String?>(null) }
    val reading = stringResource(R.string.ocr_reading)
    val noText = stringResource(R.string.ocr_no_text)
    val copiedLabel = stringResource(R.string.copied)
    val qrCopied = stringResource(R.string.qr_copied)
    val pane = stringResource(R.string.view_large)
    val date = remember(clip.orderingTs) { Format.fullDateTime(context, clip.orderingTs) }
    LaunchedEffect(copied) {
        if (copied) {
            delay(1_600)
            copied = false
        }
    }
    LaunchedEffect(status) {
        if (status != null && status != reading) {
            delay(2_500)
            status = null
        }
    }

    fun done(ok: Boolean): Boolean = ok.also { if (it) haptic.performHapticFeedback(HapticFeedbackType.Confirm) }

    Scaffold(
        modifier = Modifier.semantics { paneTitle = pane },
        topBar = {
            // Like Material's bar, but as high as its text: with large letters the date takes two lines.
            Row(
                Modifier
                    .windowInsetsPadding(TopAppBarDefaults.windowInsets)
                    .heightIn(min = TopAppBarDefaults.TopAppBarExpandedHeight)
                    .padding(horizontal = 4.dp, vertical = 8.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                IconButton(onClick = onBack) { Sym(R.drawable.ic_arrow_back, stringResource(R.string.back)) }
                Column(Modifier.padding(start = 4.dp, end = 12.dp)) {
                    Text(sourceName, style = MaterialTheme.typography.titleMedium, maxLines = 1, overflow = TextOverflow.Ellipsis)
                    Text(
                        listOfNotNull(clip.app, date).joinToString(" · "),
                        style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant, maxLines = 3, overflow = TextOverflow.Ellipsis,
                    )
                }
            }
        },
        bottomBar = {
            Actions(
                info = status ?: if (masked) null else infoOf(clip, picture),
                isStatus = status != null,
                keywords = clip.keywords,
            ) {
                Button(onClick = { if (done(actions.copy())) copied = true }, contentPadding = ButtonDefaults.ButtonWithIconContentPadding) {
                    ActionLabel(if (copied) R.drawable.ic_check else R.drawable.ic_content_copy, if (copied) copiedLabel else stringResource(R.string.action_copy))
                }
                if (masked) Action(R.drawable.ic_lock, stringResource(R.string.action_show)) { revealed = true }
                if (picture != null) Action(R.drawable.ic_notes, stringResource(R.string.action_copy_text)) {
                    if (status != reading) scope.launch {
                        status = reading
                        val lines = actions.copyText()
                        status = if (lines == null || lines == 0) noText else resources.getQuantityString(R.plurals.ocr_copied_lines, lines, lines)
                    }
                }
                if (qrCode != null) {
                    Action(R.drawable.ic_qr_code_scanner, stringResource(R.string.qr_copy)) { if (done(actions.copyQrCode(qrCode))) status = qrCopied }
                    val host = remember(qrCode) { linkHost(qrCode) }
                    if (host != null) Action(R.drawable.ic_open_in_new, stringResource(R.string.qr_open, host)) { actions.openLink(qrCode.trim()) }
                }
            }
        },
    ) { padding ->
        when {
            masked -> Masked(clip, Modifier.padding(padding))
            picture != null -> ZoomableImage(
                clip.id, picture, stringResource(R.string.image_from, sourceName),
                // From edge to edge, and darker than the page, so that the edges of a white picture show.
                Modifier
                    .fillMaxSize()
                    .padding(top = padding.calculateTopPadding(), bottom = padding.calculateBottomPadding())
                    .background(MaterialTheme.colorScheme.surfaceDim),
            )
            else -> LargeText(clip, pagePicture, onCopy = { if (done(actions.copyPart(it))) status = copiedLabel }, Modifier.padding(padding))
        }
    }
}

@Composable
private fun LargeText(clip: Clip, pagePicture: PagePicture?, onCopy: (String) -> Unit, modifier: Modifier) {
    // A long one is read from the disk (§11.2). Until then it shows how it begins.
    val text by produceState(clip.body?.start.orEmpty(), clip.id) {
        if (clip.body?.isLong == true) withContext(Dispatchers.IO) { clip.text }?.let { value = it }
    }
    val look = remember(clip.id) { ClipLook.of(clip) }
    // The shorter a text, the larger its letters: a number can be read out from across the table.
    val style = when {
        clip.title != null || text.length > 60 || '\n' in text.trim() -> MaterialTheme.typography.bodyLarge
        text.length > 24 -> MaterialTheme.typography.headlineSmall
        else -> MaterialTheme.typography.displaySmall
    }
    // An address is short. It scrolls along with what is known of its page, so that a phone on its side has room for all of it.
    val hasPage = clip.title != null || pagePicture != null
    Column(modifier.fillMaxSize().then(if (hasPage) Modifier.verticalScroll(rememberScrollState()) else Modifier)) {
        if (look is ClipLook.ColorCode) {
            Box(
                Modifier
                    .padding(horizontal = 20.dp, vertical = 12.dp)
                    .fillMaxWidth()
                    .height(160.dp)
                    .clip(RoundedCornerShape(28.dp))
                    .background(rememberCheckerboard())
                    .background(look.color),
            )
        }
        if (pagePicture != null) LargePagePicture(pagePicture)
        clip.title?.let { title ->
            Text(title, Modifier.padding(start = 20.dp, end = 20.dp, top = 16.dp), style = MaterialTheme.typography.titleLarge)
        }
        SelectableText(
            text, style, onCopy, (if (hasPage) Modifier else Modifier.weight(1f)).fillMaxWidth(), padding = 20.dp,
            accents = remember(clip.id, text) { if (clip.snippet) TextTools.placeholders(text) else emptyList() },
        )
    }
}

/** Not larger than it is, and with room for the title and the address below it. */
@Composable
private fun LargePagePicture(picture: PagePicture) {
    val window = LocalWindowInfo.current.containerSize
    val most = with(LocalDensity.current) { window.height.toDp() } * 0.35f
    PagePictureTile(
        picture, window.width, RoundedCornerShape(16.dp),
        Modifier
            .padding(start = 20.dp, end = 20.dp, top = 16.dp)
            .sizeIn(maxWidth = picture.width.dp, maxHeight = minOf(picture.height.dp, most))
            .aspectRatio(picture.width.toFloat() / picture.height),
    )
}

@Composable
private fun Masked(clip: Clip, modifier: Modifier) {
    Column(
        modifier
            .fillMaxSize()
            .verticalScroll(rememberScrollState())
            .padding(32.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.Center,
    ) {
        Sym(R.drawable.ic_lock, null, Modifier.size(40.dp), tint = MaterialTheme.colorScheme.onSurfaceVariant)
        Spacer(Modifier.height(16.dp))
        Text(sensitiveTitle(clip), style = MaterialTheme.typography.titleLarge, textAlign = TextAlign.Center)
        Spacer(Modifier.height(8.dp))
        Text(sensitiveCountdown(clip, rememberNow(15_000)), style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant, textAlign = TextAlign.Center)
    }
}

/** "Characters: 12,480 · Lines: 310", or "1080 × 2400 · 1.2 MB". Counting a long text takes a moment. */
@Composable
private fun infoOf(clip: Clip, picture: (() -> File)?): String {
    val context = LocalContext.current
    val resources = LocalResources.current
    val info by produceState(" ", clip.id, resources) {
        value = withContext(Dispatchers.Default) {
            if (picture != null) {
                val file = picture()
                val size = Formatter.formatShortFileSize(context, clip.size ?: file.length())
                ImageTools.bounds(file)?.let { (width, height) -> "$width × $height · $size" } ?: size
            } else {
                val (characters, lines) = countsOf(clip.text.orEmpty())
                resources.getString(R.string.view_text_info, Format.number(context, characters), Format.number(context, lines))
            }
        }
    }
    return info
}

/** Characters as people count them, and lines without the empty rest after the last one. */
internal fun countsOf(text: String): Pair<Int, Int> {
    val characters = BreakIterator.getCharacterInstance().run {
        setText(text)
        generateSequence { next().takeIf { it != BreakIterator.DONE } }.count()
    }
    return characters to text.trimEnd('\n', '\r').lineSequence().count()
}

/** What can be done with the item, under its keywords and a line about it that also says what became of the last action. */
@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun Actions(info: String?, isStatus: Boolean, keywords: List<String>, buttons: @Composable () -> Unit) {
    val height = with(LocalDensity.current) { LocalWindowInfo.current.containerSize.height.toDp() }
    // A phone on its side has room next to the buttons, and none to spare above them.
    val isLow = height < 480.dp
    Surface(color = MaterialTheme.colorScheme.surfaceContainer) {
        Column(
            Modifier
                .fillMaxWidth()
                // With large letters the buttons scroll: most of the screen belongs to the item.
                .heightIn(max = height * 0.45f)
                .verticalScroll(rememberScrollState())
                .windowInsetsPadding(BottomAppBarDefaults.windowInsets)
                .padding(horizontal = 16.dp, vertical = 12.dp),
        ) {
            if (keywords.isNotEmpty()) {
                val label = keywordsLabel(keywords)
                FlowRow(
                    Modifier
                        .padding(start = 4.dp, end = 4.dp, bottom = 8.dp)
                        .clearAndSetSemantics { contentDescription = label },
                    horizontalArrangement = Arrangement.spacedBy(12.dp),
                ) {
                    for (word in keywords) KeywordTag(word, Modifier.alignByBaseline(), style = MaterialTheme.typography.labelLarge)
                }
            }
            if (info != null && !isLow) Info(info, isStatus, Modifier.padding(start = 4.dp, end = 4.dp, bottom = 8.dp))
            FlowRow(
                horizontalArrangement = Arrangement.spacedBy(8.dp),
                // The space a finger needs keeps the rows apart, until large letters fill it.
                verticalArrangement = Arrangement.spacedBy(if (largeLetters) 8.dp else 0.dp),
                itemVerticalAlignment = Alignment.CenterVertically,
            ) {
                buttons()
                if (info != null && isLow) Info(info, isStatus, Modifier.padding(start = 8.dp))
            }
        }
    }
}

@Composable
private fun Info(text: String, isStatus: Boolean, modifier: Modifier) {
    Text(
        text,
        modifier.semantics { if (isStatus) liveRegion = LiveRegionMode.Polite },
        style = MaterialTheme.typography.labelLarge,
        color = if (isStatus) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.onSurfaceVariant,
    )
}

@Composable
private fun Action(icon: Int, label: String, onClick: () -> Unit) {
    FilledTonalButton(onClick = onClick, contentPadding = ButtonDefaults.ButtonWithIconContentPadding) { ActionLabel(icon, label) }
}

@Composable
private fun ActionLabel(icon: Int, label: String) {
    Sym(icon, null, Modifier.size(ButtonDefaults.IconSize))
    Spacer(Modifier.width(ButtonDefaults.IconSpacing))
    Text(label)
}
