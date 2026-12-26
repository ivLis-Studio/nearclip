package studio.ivlis.nearclip.ui.home

import android.graphics.Bitmap
import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.animateColorAsState
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.scaleIn
import androidx.compose.animation.togetherWith
import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.gestures.awaitLongPressOrCancellation
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.SwipeToDismissBox
import androidx.compose.material3.SwipeToDismissBoxDefaults
import androidx.compose.material3.SwipeToDismissBoxState
import androidx.compose.material3.SwipeToDismissBoxValue
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.produceState
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Shape
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.lerp
import androidx.compose.ui.hapticfeedback.HapticFeedbackType
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalHapticFeedback
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.customActions
import androidx.compose.ui.semantics.onClick
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.text.withStyle
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import kotlinx.coroutines.delay
import kotlinx.coroutines.withContext
import studio.ivlis.nearclip.R
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.model.TextTools
import studio.ivlis.nearclip.runtime.ImageTools
import studio.ivlis.nearclip.ui.ClipLook
import studio.ivlis.nearclip.ui.Format
import studio.ivlis.nearclip.ui.components.Sym
import studio.ivlis.nearclip.ui.components.platformIcon
import studio.ivlis.nearclip.ui.theme.Brand
import studio.ivlis.nearclip.ui.theme.LocalReduceMotion
import studio.ivlis.nearclip.ui.theme.largeLetters

/** A sent manual clip under its row: received, waiting or refused (PROTOCOL §12.3), with a retry. */
data class ClipReceiptRow(val label: String, val retry: String?, val id: String, val delivered: Boolean, val refused: Boolean = false)

/** The image of the item [id]. [read] gets its bytes, which takes a moment. */
class ItemImage(val id: String, val read: () -> ByteArray?)

@OptIn(ExperimentalFoundationApi::class, ExperimentalMaterial3Api::class)
@Composable
fun ClipRow(
    clip: Clip,
    sourceName: String,
    sourcePlatform: String,
    now: Long,
    image: ItemImage?,
    actions: ItemActions,
    modifier: Modifier = Modifier,
    receipts: List<ClipReceiptRow> = emptyList(),
    /** A sensitive item shows its masked title until revealed (DESIGN §7.1). */
    revealed: Boolean = false,
    /** Inline feedback in place of the caption ("Reading text…", "Copied 3 lines"). */
    status: String? = null,
    /** Why it is among the results of a search. The line of an image's text takes the place of its size (DESIGN §8.6, §10.1). */
    hit: Hit? = null,
    /** Its folder, when it does not stand under the title of that (DESIGN §9.5, §11.4). */
    folder: String? = null,
    /** The picture of the page behind a link, in place of the link sign (DESIGN §10.3). */
    pagePicture: PagePicture? = null,
    /** While several items are selected (DESIGN §8.2) a tap selects; [onSelect] is null for items that cannot be. */
    selecting: Boolean = false,
    selected: Boolean = false,
    onSelect: ((Boolean) -> Unit)? = null,
    /** Lit up for a moment: the list was brought to this item (DESIGN §11.7). */
    isLit: Boolean = false,
    /** Long press, then move: drags the item out to another app; true when a drag started. */
    onDragStart: (() -> Boolean)? = null,
    /** App lock engaged: the menu, which shows numbers and links from the text, closes. */
    locked: Boolean = false,
) {
    val context = LocalContext.current
    val marked = selecting && selected
    val masked = clip.isSensitive && !revealed
    val maskedTitle = if (clip.isSensitive) sensitiveTitle(clip) else null
    val look = remember(clip.id, clip.body) { ClipLook.of(clip) }
    var copied by remember { mutableStateOf(false) }
    var menuOpen by remember(locked) { mutableStateOf(false) }
    val haptic = LocalHapticFeedback.current
    LaunchedEffect(copied) {
        if (copied) {
            delay(1_600)
            copied = false
        }
    }
    // Not saved: a row that comes back with "Undo" is in its place again, and has not been swiped away.
    val threshold = SwipeToDismissBoxDefaults.positionalThreshold
    val dismissState = remember(LocalDensity.current) { SwipeToDismissBoxState(SwipeToDismissBoxValue.Settled, threshold) }
    val relative = Format.relative(context, clip.orderingTs, now)
    val copyLabel = stringResource(R.string.action_copy)
    val moreLabel = stringResource(R.string.more_actions)
    val countdown = if (clip.isSensitive) sensitiveCountdown(clip, now) else null
    val foundText = hit?.line?.let { stringResource(R.string.found_in_image, it) }
    val summary = when {
        masked -> maskedTitle ?: ""
        // Nobody wants to hear a whole address after what the page is called.
        look is ClipLook.Link -> clip.title?.let { "$it, ${look.host}" } ?: look.address
        look is ClipLook.ColorCode -> look.code
        look is ClipLook.Text -> look.preview.take(120)
        else -> stringResource(R.string.image_title)
    }
    val origin = sourceName + (clip.app?.let { ", $it" } ?: "")
    val description = when {
        // A tap does not copy now, so the description does not say so.
        selecting -> "$summary, $origin, $relative"
        look is ClipLook.Image -> stringResource(R.string.a11y_image_clip, origin, relative)
        else -> stringResource(R.string.a11y_clip, summary, origin, relative)
    } + (foundText?.let { ", $it" } ?: "") + (if (clip.pinned) ", " + stringResource(R.string.a11y_pinned) else "") +
        (countdown?.let { ", $it" } ?: "") + (if (clip.snippet) ", " + stringResource(R.string.snippet_tag) else "") + (folder?.let { ", $it" } ?: "") +
        (if (clip.keywords.isNotEmpty()) ", " + keywordsLabel(clip.keywords) else "")

    fun confirm(done: Boolean) {
        if (done) {
            haptic.performHapticFeedback(HapticFeedbackType.Confirm)
            copied = true
        }
    }
    val entries = menuOf(clip, look, masked, open = menuOpen, receipts, actions, copied = ::confirm)
    val light by animateFloatAsState(if (isLit) 1f else 0f, tween(if (isLit) 200 else 600), label = "light")

    @Composable
    fun Sign(checked: Boolean) = if (masked) Leading(ClipLook.Text(""), checked, null, glyph = R.drawable.ic_lock) else Leading(look, checked, image, pagePicture)

    SwipeToDismissBox(
        state = dismissState,
        enableDismissFromStartToEnd = false,
        gesturesEnabled = !selecting,
        onDismiss = { value -> if (value == SwipeToDismissBoxValue.EndToStart) actions.delete() },
        backgroundContent = {
            val active = dismissState.targetValue == SwipeToDismissBoxValue.EndToStart
            val bg by animateColorAsState(
                if (active) MaterialTheme.colorScheme.errorContainer else MaterialTheme.colorScheme.surfaceContainerHighest,
                label = "swipe",
            )
            Box(
                Modifier
                    .fillMaxSize()
                    .clip(RoundedCornerShape(20.dp))
                    .background(bg)
                    .padding(horizontal = 24.dp),
                contentAlignment = Alignment.CenterEnd,
            ) {
                Sym(R.drawable.ic_delete, null, tint = MaterialTheme.colorScheme.onErrorContainer)
            }
        },
        modifier = modifier,
    ) {
        Surface(
            shape = RoundedCornerShape(20.dp),
            color = lerp(if (marked) MaterialTheme.colorScheme.secondaryContainer else MaterialTheme.colorScheme.surfaceContainerLow, MaterialTheme.colorScheme.primaryContainer, light),
        ) {
            Box {
                Row(
                    if (selecting) Modifier
                        .toggleable(selected, enabled = onSelect != null, role = Role.Checkbox) { onSelect?.invoke(it) }
                        .semantics(mergeDescendants = true) { contentDescription = description }
                        .alpha(if (onSelect != null) 1f else 0.38f)
                        .padding(12.dp)
                    else Modifier
                        .combinedClickable(
                            onClickLabel = copyLabel,
                            onLongClickLabel = moreLabel,
                            onClick = { confirm(actions.copy()) },
                            onLongClick = {
                                haptic.performHapticFeedback(HapticFeedbackType.LongPress)
                                menuOpen = true
                            },
                        )
                        .semantics(mergeDescendants = true) {
                            contentDescription = description
                            onClick(copyLabel) { confirm(actions.copy()); true }
                            // The menu, without Copy (a tap) and without looking for numbers and dates in the text.
                            customActions = entries.drop(1).spoken()
                        }
                        .then(
                            if (onDragStart == null) Modifier else Modifier.pointerInput(clip.id) {
                                // A long press opens the menu; moving the finger after it drags the item out instead.
                                awaitEachGesture {
                                    val down = awaitFirstDown(requireUnconsumed = false)
                                    val long = awaitLongPressOrCancellation(down.id) ?: return@awaitEachGesture
                                    while (true) {
                                        val change = awaitPointerEvent().changes.firstOrNull { it.id == long.id } ?: break
                                        if (!change.pressed) break
                                        if ((change.position - long.position).getDistance() > viewConfiguration.touchSlop) {
                                            change.consume()
                                            if (onDragStart()) menuOpen = false
                                            break
                                        }
                                    }
                                }
                            },
                        )
                        .padding(12.dp),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Sign(checked = copied || marked)
                    Spacer(Modifier.width(14.dp))
                    Column(Modifier.weight(1f)) {
                        if (masked) {
                            Text(maskedTitle ?: "", style = MaterialTheme.typography.bodyLarge, maxLines = 1, overflow = TextOverflow.Ellipsis)
                        } else if (foundText != null) {
                            Text(foundText, style = MaterialTheme.typography.bodyLarge, maxLines = 2, overflow = TextOverflow.Ellipsis)
                        } else {
                            Title(look, clip, image)
                        }
                        if (countdown != null) {
                            Text(countdown, style = MaterialTheme.typography.labelMedium, color = Brand.Warning, maxLines = 1)
                        }
                        Spacer(Modifier.height(4.dp))
                        Caption(clip, copied, sourceName, sourcePlatform, relative, status, marked, folder)
                        if (clip.keywords.isNotEmpty()) KeywordLine(clip.keywords, hit?.keywords.orEmpty(), marked, Modifier.padding(top = 4.dp))
                        for (receipt in receipts) {
                            Text(receipt.label, style = MaterialTheme.typography.labelSmall,
                                color = when {
                                    receipt.delivered -> MaterialTheme.colorScheme.primary
                                    receipt.refused -> MaterialTheme.colorScheme.error
                                    else -> MaterialTheme.colorScheme.onSurfaceVariant
                                },
                                maxLines = 2, overflow = TextOverflow.Ellipsis)
                        }
                    }
                    if (clip.pinned) {
                        Spacer(Modifier.width(8.dp))
                        Sym(R.drawable.ic_push_pin_filled, null, Modifier.size(18.dp), tint = MaterialTheme.colorScheme.primary)
                    }
                }
                if (menuOpen) ItemSheet(entries, onDismiss = { menuOpen = false }, picture = image, onPicture = actions.viewLarge) {
                    Row(Modifier.padding(start = 24.dp, end = 24.dp, bottom = 12.dp).semantics(mergeDescendants = true) {}, verticalAlignment = Alignment.CenterVertically) {
                        Sign(checked = false)
                        Spacer(Modifier.width(14.dp))
                        Column {
                            if (masked) Text(maskedTitle ?: "", style = MaterialTheme.typography.bodyLarge, maxLines = 1, overflow = TextOverflow.Ellipsis) else Title(look, clip, image)
                            Spacer(Modifier.height(4.dp))
                            Caption(clip, false, sourceName, sourcePlatform, relative, status = null, marked = false, folder)
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun Leading(look: ClipLook, copied: Boolean, image: ItemImage?, page: PagePicture? = null, glyph: Int? = null) {
    val shape = RoundedCornerShape(12.dp)
    val width = if (page?.isWide == true) 48.dp * 1.6f else 48.dp
    val reduceMotion = LocalReduceMotion.current
    AnimatedContent(
        targetState = copied,
        transitionSpec = {
            if (reduceMotion) fadeIn(tween(0)) togetherWith fadeOut(tween(0))
            else (fadeIn(tween(180)) + scaleIn(tween(220), initialScale = 0.7f)) togetherWith fadeOut(tween(120))
        },
        label = "copied",
    ) { isCopied ->
        if (isCopied) {
            Box(
                Modifier
                    .size(width, 48.dp)
                    .clip(shape)
                    .background(MaterialTheme.colorScheme.primary),
                contentAlignment = Alignment.Center,
            ) {
                Sym(R.drawable.ic_check, null, tint = MaterialTheme.colorScheme.onPrimary)
            }
        } else {
            if (glyph != null) GlyphTile(glyph) else when (look) {
                is ClipLook.Image -> Thumbnail(image, 48.dp, shape)
                is ClipLook.ColorCode -> Box(
                    Modifier
                        .size(48.dp)
                        .clip(shape)
                        .background(MaterialTheme.colorScheme.surfaceContainerHighest),
                    contentAlignment = Alignment.Center,
                ) {
                    Box(
                        Modifier
                            .size(26.dp)
                            .clip(CircleShape)
                            .background(look.color)
                            .border(1.dp, MaterialTheme.colorScheme.outlineVariant, CircleShape),
                    )
                }
                is ClipLook.Link -> if (page != null) {
                    PagePictureTile(page, with(LocalDensity.current) { width.roundToPx() }, shape, Modifier.size(width, 48.dp))
                } else {
                    GlyphTile(R.drawable.ic_link)
                }
                is ClipLook.Text -> GlyphTile(R.drawable.ic_notes)
            }
        }
    }
}

@Composable
private fun GlyphTile(icon: Int) {
    Box(
        Modifier
            .size(48.dp)
            .clip(RoundedCornerShape(12.dp))
            .background(MaterialTheme.colorScheme.secondaryContainer),
        contentAlignment = Alignment.Center,
    ) {
        Sym(icon, null, Modifier.size(24.dp), tint = MaterialTheme.colorScheme.onSecondaryContainer)
    }
}

@Composable
private fun Thumbnail(image: ItemImage?, size: Dp, shape: Shape) {
    val px = with(LocalDensity.current) { size.roundToPx() } * 2
    val bitmap by produceState<Bitmap?>(image?.let { ImageTools.knownThumbnail(it.id, px) }, image?.id, px) {
        value = image?.let { withContext(ImageTools.decoding) { ImageTools.thumbnail(it.id, px, it.read) } }
    }
    Box(
        Modifier
            .size(size)
            .clip(shape)
            .background(MaterialTheme.colorScheme.surfaceContainerHighest),
        contentAlignment = Alignment.Center,
    ) {
        val b = bitmap
        if (b != null) {
            Image(b.asImageBitmap(), null, Modifier.fillMaxSize(), contentScale = ContentScale.Crop)
        } else {
            Sym(R.drawable.ic_image, null, Modifier.size(22.dp), tint = MaterialTheme.colorScheme.onSurfaceVariant)
        }
    }
}

@Composable
private fun Title(look: ClipLook, clip: Clip, image: ItemImage?) {
    val style = MaterialTheme.typography.bodyLarge
    when (look) {
        is ClipLook.Text -> if (clip.snippet) {
            // Placeholders stand out as what is filled in when copying (DESIGN §8.5).
            val accent = SpanStyle(color = MaterialTheme.colorScheme.primary)
            val shown = remember(look.preview, accent) {
                AnnotatedString(look.preview, TextTools.placeholders(look.preview).map { AnnotatedString.Range(accent, it.first, it.last + 1) })
            }
            Text(shown, style = style, maxLines = 2, overflow = TextOverflow.Ellipsis)
        } else {
            Text(look.preview, style = style, maxLines = 2, overflow = TextOverflow.Ellipsis)
        }
        is ClipLook.Link -> {
            val title = clip.title
            if (title != null) {
                // What the page is called, and under it where it is (DESIGN §9.7).
                Text(title, style = style, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
                Text(look.address, style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant, maxLines = 1, overflow = TextOverflow.Ellipsis)
            } else {
                Text(
                    buildAnnotatedString {
                        withStyle(SpanStyle(fontWeight = FontWeight.SemiBold)) { append(look.host) }
                        withStyle(SpanStyle(color = MaterialTheme.colorScheme.onSurfaceVariant)) { append(look.rest) }
                    },
                    style = style,
                    maxLines = 2,
                    overflow = TextOverflow.Ellipsis,
                )
            }
        }
        is ClipLook.ColorCode -> Text(look.code, style = style.copy(fontFamily = FontFamily.Monospace), maxLines = 1)
        is ClipLook.Image -> {
            // Senders may omit w/h; the image itself says them, too.
            val known = clip.w?.let { w -> clip.h?.let { h -> w to h } }
            val dims by produceState(known, image?.id) {
                if (value == null && image != null) value = withContext(ImageTools.decoding) { image.read()?.let(ImageTools::bounds) }
            }
            val d = dims
            Text(
                if (d != null) stringResource(R.string.image_title_size, d.first, d.second) else stringResource(R.string.image_title),
                style = style,
                maxLines = 1,
            )
        }
    }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun Caption(clip: Clip, copied: Boolean, sourceName: String, sourcePlatform: String, relative: String, status: String?, marked: Boolean, folder: String?) {
    Row(verticalAlignment = Alignment.CenterVertically) {
        when {
            copied -> {
                Text(
                    stringResource(R.string.copied),
                    style = MaterialTheme.typography.labelLarge,
                    color = MaterialTheme.colorScheme.primary,
                )
            }
            status != null -> {
                Text(status, style = MaterialTheme.typography.labelLarge, color = MaterialTheme.colorScheme.primary, maxLines = 1)
            }
            clip.localOnly -> {
                Sym(R.drawable.ic_error, null, Modifier.size(14.dp), tint = Brand.Warning)
                Spacer(Modifier.width(6.dp))
                Text(
                    stringResource(R.string.too_large_to_sync),
                    style = MaterialTheme.typography.labelLarge,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                    maxLines = 1,
                )
            }
            // What does not fit next to the tags goes under them.
            largeLetters -> FlowRow(verticalArrangement = Arrangement.spacedBy(4.dp), itemVerticalAlignment = Alignment.CenterVertically) {
                Tags(clip, folder, marked)
                Origin(clip, sourceName, sourcePlatform, relative)
            }
            else -> {
                Tags(clip, folder, marked)
                Origin(clip, sourceName, sourcePlatform, relative)
            }
        }
    }
}

/** "Snippet" (DESIGN §7.1), and the folder where the item stands outside of it. */
@Composable
private fun Tags(clip: Clip, folder: String?, marked: Boolean) {
    if (clip.snippet) Tag(stringResource(R.string.snippet_tag), marked)
    if (folder != null) Tag(folder, marked, Modifier.widthIn(max = 112.dp), icon = R.drawable.ic_folder)
}

/** "MacBook Pro · Safari · 3 min ago". When there is not enough room, the app is shortened first and then the device (DESIGN §9.6). */
@Composable
private fun Origin(clip: Clip, sourceName: String, sourcePlatform: String, relative: String) {
    val muted = MaterialTheme.colorScheme.onSurfaceVariant
    val style = MaterialTheme.typography.labelLarge
    Row(verticalAlignment = Alignment.CenterVertically) {
        Sym(platformIcon(sourcePlatform), null, Modifier.size(14.dp), tint = muted)
        Spacer(Modifier.width(6.dp))
        Row(Modifier.weight(1f, fill = false)) {
            Text(sourceName, style = style, color = muted, maxLines = 1, overflow = TextOverflow.Ellipsis)
            if (clip.app != null) Text(" · " + clip.app, Modifier.weight(1f, fill = false), style = style, color = muted, maxLines = 1, overflow = TextOverflow.Ellipsis)
        }
        Text(" · $relative", style = style, color = muted, maxLines = 1, softWrap = false)
    }
}

/** A word on a small plate in front of the caption. */
@Composable
private fun Tag(text: String, marked: Boolean, modifier: Modifier = Modifier, icon: Int? = null) {
    Row(
        modifier
            .padding(end = 6.dp)
            .clip(RoundedCornerShape(6.dp))
            .background(if (marked) MaterialTheme.colorScheme.surface else MaterialTheme.colorScheme.secondaryContainer)
            .padding(horizontal = 6.dp, vertical = 1.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        val color = MaterialTheme.colorScheme.onSecondaryContainer
        if (icon != null) Sym(icon, null, Modifier.padding(end = 4.dp).size(12.dp), tint = color)
        Text(text, style = MaterialTheme.typography.labelSmall, color = color, maxLines = 1, overflow = TextOverflow.Ellipsis)
    }
}
