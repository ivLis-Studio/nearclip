package studio.ivlis.nearclip.ui.home

import android.app.Activity
import android.content.ClipData
import android.content.Context
import android.content.ContextWrapper
import android.content.res.Configuration
import android.content.res.Resources
import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Paint
import android.graphics.Path
import android.graphics.Point
import android.graphics.RectF
import android.net.Uri
import android.text.Layout
import android.text.StaticLayout
import android.text.TextPaint
import android.text.TextUtils
import android.util.TypedValue
import android.view.DragAndDropPermissions
import android.view.View
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialogDefaults
import androidx.compose.material3.AssistChip
import androidx.compose.material3.BasicAlertDialog
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.ProvideTextStyle
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draganddrop.DragAndDropEvent
import androidx.compose.ui.draganddrop.toAndroidDragEvent
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.platform.LocalResources
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.TextRange
import androidx.compose.ui.text.input.TextFieldValue
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.window.DialogProperties
import androidx.core.graphics.withTranslation
import studio.ivlis.nearclip.R
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.model.Search
import studio.ivlis.nearclip.core.model.SensitiveText
import studio.ivlis.nearclip.core.model.TextTools
import studio.ivlis.nearclip.ui.components.Sym
import kotlin.math.min

/** The masked title of a sensitive item (DESIGN §7.1); unknown kinds are generic. */
@Composable
fun sensitiveTitle(clip: Clip): String = sensitiveTitle(clip, LocalResources.current)

fun sensitiveTitle(clip: Clip, resources: Resources): String = when (clip.sensitive) {
    SensitiveText.CARD -> SensitiveText.cardLast4(clip.text.orEmpty())?.let { resources.getString(R.string.sensitive_card, it) }
        ?: resources.getString(R.string.sensitive_other)
    SensitiveText.TOKEN -> resources.getString(R.string.sensitive_token)
    SensitiveText.PRIVATE_KEY -> resources.getString(R.string.sensitive_private_key)
    SensitiveText.RRN -> resources.getString(R.string.sensitive_rrn)
    else -> resources.getString(R.string.sensitive_other)
}

/** "Deleted in 9 min" under a sensitive item (PROTOCOL §12.6: 10 minutes after its ordering time). */
@Composable
fun sensitiveCountdown(clip: Clip, now: Long): String {
    // [now] can be a little behind; never more than the 10 minutes.
    val left = (clip.orderingTs + SensitiveText.TTL_MS - now).coerceAtMost(SensitiveText.TTL_MS)
    return if (left < 60_000) stringResource(R.string.sensitive_deleted_soon)
    else stringResource(R.string.sensitive_deleted_in, ((left + 59_999) / 60_000).toInt())
}

/**
 * A dialog to type in. It looks like Material's, but stands above the keyboard, where its buttons stay in reach. With large letters it fills
 * what is left there. On a phone on its side that is hardly more than the field, so the title goes.
 */
@OptIn(ExperimentalMaterial3Api::class, ExperimentalLayoutApi::class)
@Composable
fun EditorDialog(title: String, onDismiss: () -> Unit, buttons: @Composable () -> Unit, content: @Composable ColumnScope.() -> Unit) = BasicAlertDialog(
    onDismissRequest = onDismiss,
    modifier = Modifier
        .safeDrawingPadding()
        .padding(vertical = 8.dp),
    properties = DialogProperties(decorFitsSystemWindows = false),
) {
    BoxWithConstraints(propagateMinConstraints = true) {
        val isLow = maxHeight < 240.dp
        Surface(shape = AlertDialogDefaults.shape, color = AlertDialogDefaults.containerColor, contentColor = AlertDialogDefaults.textContentColor) {
            Column(Modifier.padding(start = 24.dp, end = 24.dp, top = if (isLow) 12.dp else 24.dp, bottom = if (isLow) 4.dp else 24.dp)) {
                if (!isLow) Text(title, Modifier.padding(bottom = 16.dp), color = AlertDialogDefaults.titleContentColor, style = MaterialTheme.typography.headlineSmall)
                Column(Modifier.weight(1f, fill = false).verticalScroll(rememberScrollState())) {
                    ProvideTextStyle(MaterialTheme.typography.bodyMedium) { content() }
                }
                FlowRow(Modifier.align(Alignment.End).padding(top = if (isLow) 0.dp else 24.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) { buttons() }
            }
        }
    }
}

/** The buttons of the snippet editor: a label, and the placeholder it types (DESIGN §8.5). */
private val PLACEHOLDERS = listOf(
    R.string.insert_date to TextTools.DATE, R.string.insert_time to TextTools.TIME,
    R.string.insert_weekday to TextTools.WEEKDAY, R.string.insert_clipboard to TextTools.CLIPBOARD,
)

/** "New snippet" / "Edit" (DESIGN §7.1, §8.5), the folder it goes into (§9.5) and its keywords (§10.1). [snippet]: the one to edit. */
@OptIn(ExperimentalLayoutApi::class)
@Composable
fun SnippetEditor(snippet: Clip?, folders: List<String>, onSave: (text: String, folder: String, keywords: List<String>) -> Unit, onDismiss: () -> Unit) {
    val initial = snippet?.text.orEmpty()
    val initialFolder = snippet?.folder.orEmpty()
    val initialKeywords = snippet?.keywords.orEmpty()
    // Editing starts with the cursor after the text.
    var value by remember { mutableStateOf(TextFieldValue(initial, TextRange(initial.length))) }
    var folder by remember { mutableStateOf(initialFolder) }
    var words by remember { mutableStateOf(initialKeywords.joinToString(", ")) }
    val keywords = Search.cleanKeywords(splitKeywords(words))
    var choosing by remember { mutableStateOf(false) }
    var naming by remember { mutableStateOf(false) }
    val focus = remember { FocusRequester() }
    LaunchedEffect(Unit) { focus.requestFocus() }

    /** Types at the cursor, or over what is selected. */
    fun insert(placeholder: String) {
        val at = value.selection.min
        val token = "{$placeholder}"
        value = TextFieldValue(value.text.replaceRange(at, value.selection.max, token), TextRange(at + token.length))
        focus.requestFocus()
    }
    EditorDialog(
        stringResource(if (snippet == null) R.string.new_snippet else R.string.action_edit), onDismiss,
        buttons = {
            TextButton(onClick = onDismiss) { Text(stringResource(R.string.cancel)) }
            TextButton(
                onClick = { onSave(value.text, folder, keywords) },
                enabled = value.text.isNotBlank() && (value.text != initial || folder != initialFolder || keywords != initialKeywords),
            ) { Text(stringResource(R.string.save)) }
        },
    ) {
        OutlinedTextField(
            value = value,
            onValueChange = { value = it },
            placeholder = { Text(stringResource(R.string.snippet_placeholder)) },
            minLines = 3,
            maxLines = 8,
            modifier = Modifier
                .fillMaxWidth()
                .focusRequester(focus),
        )
        Spacer(Modifier.height(16.dp))
        Text(stringResource(R.string.insert_label), style = MaterialTheme.typography.labelLarge)
        FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            for ((label, placeholder) in PLACEHOLDERS) AssistChip(onClick = { insert(placeholder) }, label = { Text(stringResource(label)) })
        }
        Spacer(Modifier.height(8.dp))
        val label = stringResource(R.string.folder_label)
        val name = folder.ifEmpty { stringResource(R.string.folder_none) }
        Text(label, style = MaterialTheme.typography.labelLarge)
        Box {
            AssistChip(
                onClick = { choosing = true },
                label = { Text(name, maxLines = 1, overflow = TextOverflow.Ellipsis) },
                leadingIcon = { Sym(if (folder.isEmpty()) R.drawable.ic_folder_off else R.drawable.ic_folder, null, Modifier.size(18.dp)) },
                trailingIcon = { Sym(R.drawable.ic_expand_more, null, Modifier.size(18.dp)) },
                modifier = Modifier.semantics { contentDescription = "$label, $name" },
            )
            // A new folder is not among the others before the snippet is saved.
            val all = if (folder.isEmpty() || folder in folders) folders else folders + folder
            ClipMenu(folderChoices(all, folder, onMove = { folder = it }, onNew = { naming = true }), expanded = choosing, onDismiss = { choosing = false })
        }
        Spacer(Modifier.height(8.dp))
        val title = stringResource(R.string.keywords_title)
        Text(title, style = MaterialTheme.typography.labelLarge)
        Spacer(Modifier.height(8.dp))
        OutlinedTextField(
            value = words,
            onValueChange = { words = it },
            placeholder = { Text(stringResource(R.string.keywords_commas)) },
            singleLine = true,
            modifier = Modifier
                .fillMaxWidth()
                .semantics { contentDescription = title },
        )
    }
    if (naming) FolderNameDialog("", onName = { naming = false; folder = it }, onDismiss = { naming = false })
}

/** What was dropped on the history (DESIGN §7.1): text and images are sent like a copy, files to a chosen device. */
class Dropped(val texts: List<String>, val html: String?, val images: List<Uri>, val files: List<Uri>, val permissions: DragAndDropPermissions?) {
    companion object {
        fun of(context: Context, event: DragAndDropEvent): Dropped? {
            val drag = event.toAndroidDragEvent()
            val data = drag.clipData ?: return null
            // Content from other apps is readable only with the drop's grant, held until it has been read.
            val permissions = runCatching { context.findActivity()?.requestDragAndDropPermissions(drag) }.getOrNull()
            val texts = ArrayList<String>()
            val images = ArrayList<Uri>()
            val files = ArrayList<Uri>()
            var html: String? = null
            val described = (0 until data.description.mimeTypeCount).map { data.description.getMimeType(it) }
            for (i in 0 until data.itemCount) {
                val item = data.getItemAt(i)
                val uri = item.uri
                if (uri != null) {
                    val type = runCatching { context.contentResolver.getType(uri) }.getOrNull() ?: described.singleOrNull()
                    if (type?.startsWith("image/") == true) images.add(uri) else files.add(uri)
                } else {
                    val text = item.text?.toString()?.takeIf { it.isNotBlank() } ?: continue
                    texts.add(text)
                    if (html == null) html = item.htmlText
                }
            }
            if (texts.isEmpty() && images.isEmpty() && files.isEmpty()) {
                permissions?.release()
                return null
            }
            return Dropped(texts, html, images, files, permissions)
        }
    }
}

fun Context.findActivity(): Activity? {
    var c: Context? = this
    while (c is ContextWrapper) {
        if (c is Activity) return c
        c = c.baseContext
    }
    return null
}

/** Marks drags that start in Nearclip, so dropping them back on the history does nothing. */
object NearclipDrag

/** Starts a system drag of a history item or a received file into another app (DESIGN §7.1). */
fun View.startClipDrag(data: ClipData, label: String, thumbnail: Bitmap?): Boolean =
    startDragAndDrop(data, ClipDragShadow(context, label, thumbnail), NearclipDrag, View.DRAG_FLAG_GLOBAL or View.DRAG_FLAG_GLOBAL_URI_READ)

/** A small card under the finger: the image, or the first lines of text. */
private class ClipDragShadow(context: Context, label: String, private val thumbnail: Bitmap?) : View.DragShadowBuilder() {
    private val density = context.resources.displayMetrics.density
    private val night = context.resources.configuration.uiMode and Configuration.UI_MODE_NIGHT_MASK == Configuration.UI_MODE_NIGHT_YES
    private val pad = (12 * density).toInt()
    private val radius = 16 * density
    private val background = Paint(Paint.ANTI_ALIAS_FLAG).apply { color = if (night) 0xF2292A31.toInt() else 0xF2EFEDF8.toInt() }
    private val text = TextPaint(Paint.ANTI_ALIAS_FLAG).apply {
        color = if (night) 0xFFE4E1E9.toInt() else 0xFF1B1B21.toInt()
        textSize = TypedValue.applyDimension(TypedValue.COMPLEX_UNIT_SP, 14f, context.resources.displayMetrics)
    }
    private val width: Int
    private val height: Int
    private val layout: StaticLayout?

    init {
        if (thumbnail != null) {
            val side = 160 * density
            val scale = min(side / thumbnail.width, side / thumbnail.height)
            width = (thumbnail.width * scale).toInt().coerceAtLeast(1)
            height = (thumbnail.height * scale).toInt().coerceAtLeast(1)
            layout = null
        } else {
            width = (240 * density).toInt()
            layout = StaticLayout.Builder.obtain(label, 0, label.length, text, width - 2 * pad)
                .setAlignment(Layout.Alignment.ALIGN_NORMAL).setMaxLines(3).setEllipsize(TextUtils.TruncateAt.END).build()
            height = layout.height + 2 * pad
        }
    }

    override fun onProvideShadowMetrics(outShadowSize: Point, outShadowTouchPoint: Point) {
        outShadowSize.set(width, height)
        outShadowTouchPoint.set(width / 2, height / 2)
    }

    override fun onDrawShadow(canvas: Canvas) {
        val rect = RectF(0f, 0f, width.toFloat(), height.toFloat())
        val image = thumbnail
        if (image != null) {
            canvas.clipPath(Path().apply { addRoundRect(rect, radius, radius, Path.Direction.CW) })
            canvas.drawBitmap(image, null, rect, Paint(Paint.FILTER_BITMAP_FLAG))
            return
        }
        canvas.drawRoundRect(rect, radius, radius, background)
        canvas.withTranslation(pad.toFloat(), pad.toFloat()) { layout?.draw(this) }
    }
}
