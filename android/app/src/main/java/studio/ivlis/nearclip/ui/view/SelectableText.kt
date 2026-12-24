package studio.ivlis.nearclip.ui.view

import android.annotation.SuppressLint
import android.content.Context
import android.graphics.drawable.Drawable
import android.graphics.text.LineBreakConfig
import android.graphics.text.LineBreaker
import android.os.Build
import android.text.SpannableStringBuilder
import android.text.Spanned
import android.text.style.ForegroundColorSpan
import android.util.TypedValue
import android.view.ActionMode
import android.view.Menu
import android.view.MenuItem
import android.view.ViewGroup.LayoutParams.MATCH_PARENT
import android.view.ViewGroup.LayoutParams.WRAP_CONTENT
import android.widget.ScrollView
import android.widget.TextView
import androidx.compose.foundation.text.selection.LocalTextSelectionColors
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.toArgb
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.core.widget.TextViewCompat

/**
 * Text of any length that scrolls and can be selected and copied in part (DESIGN §9.3). It is Android's own text view: its handles
 * scroll along, it magnifies, and its menu shares, translates and sends to the other devices. [accents]: the placeholders of a
 * snippet (§8.5). [onCopy] gets what the user copies from it.
 */
@Composable
fun SelectableText(text: String, style: TextStyle, onCopy: (String) -> Unit, modifier: Modifier = Modifier, padding: Dp, accents: List<IntRange> = emptyList()) {
    val color = MaterialTheme.colorScheme.onSurface.toArgb()
    val accent = MaterialTheme.colorScheme.primary.toArgb()
    val selection = LocalTextSelectionColors.current
    val inset = with(LocalDensity.current) { padding.roundToPx() }
    AndroidView(
        factory = { LongTextView(it) },
        update = { view ->
            view.onCopy = onCopy
            view.paint(style, color, selection.handleColor.toArgb(), selection.backgroundColor.toArgb(), inset)
            view.show(text, accents, accent)
        },
        modifier = modifier,
    )
}

/**
 * Lays out a long text piece by piece while the user scrolls: all of a text of 4 MB at once would freeze the app for seconds.
 */
private class LongTextView(context: Context) : ScrollView(context) {
    var onCopy: (String) -> Unit = {}
    private val content = Content(context)
    private var text = ""
    private var accents = emptyList<IntRange>()
    /** So much of [text] is laid out. */
    private var shown = 0

    init {
        isFillViewport = true
        clipToPadding = false
        addView(content, LayoutParams(MATCH_PARENT, WRAP_CONTENT))
        setOnScrollChangeListener { _, _, y, _, _ ->
            val left = content.height - y - height
            // More text would take the handles away from under the finger, so with a selection it waits for the end.
            if (shown < text.length && left < if (content.hasSelection()) 1 else 3 * height) more()
        }
    }

    fun paint(style: TextStyle, color: Int, handles: Int, highlight: Int, inset: Int) {
        content.setPadding(inset, inset, inset, inset)
        content.setTextColor(color)
        content.setTextSize(TypedValue.COMPLEX_UNIT_SP, style.fontSize.value)
        TextViewCompat.setLineHeight(content, TypedValue.COMPLEX_UNIT_SP, style.lineHeight.value)
        // Lines with letters from another font, such as Korean ones, are not higher than the others.
        if (Build.VERSION.SDK_INT >= 28) content.isFallbackLineSpacing = false
        content.letterSpacing = style.letterSpacing.value / style.fontSize.value
        content.highlightColor = highlight
        if (Build.VERSION.SDK_INT >= 29) content.tintHandles(handles)
        // Korean lines break between words, as in the rest of the app (Theme.kt).
        if (Build.VERSION.SDK_INT >= 33) content.lineBreakWordStyle = LineBreakConfig.LINE_BREAK_WORD_STYLE_PHRASE
    }

    fun show(next: String, placeholders: List<IntRange>, accent: Int) {
        if (next == text && placeholders == accents) return
        text = next
        accents = placeholders
        shown = 0
        // Well-balanced lines take much longer than simple ones.
        if (Build.VERSION.SDK_INT >= 29) content.breakStrategy = if (next.length > PART) LineBreaker.BREAK_STRATEGY_SIMPLE else LineBreaker.BREAK_STRATEGY_HIGH_QUALITY
        val first = SpannableStringBuilder(take())
        for (r in placeholders) if (r.last < first.length) first.setSpan(ForegroundColorSpan(accent), r.first, r.last + 1, Spanned.SPAN_EXCLUSIVE_EXCLUSIVE)
        content.setText(first, TextView.BufferType.EDITABLE)
        scrollTo(0, 0)
    }

    private fun more() = content.append(take())

    /** The next part, up to the end of a line where there is one. */
    private fun take(): String {
        val from = shown
        shown = if (text.length - from <= PART) text.length else {
            val line = text.lastIndexOf('\n', from + PART - 1) + 1
            if (line > from) line else from + PART - (if (text[from + PART - 1].isHighSurrogate()) 1 else 0)
        }
        return text.substring(from, shown)
    }

    /** Hands what is copied to Nearclip, which makes a new copy of it like of any other. */
    @SuppressLint("AppCompatCustomView")
    private inner class Content(context: Context) : TextView(context) {
        private var menu: ActionMode? = null

        init {
            setTextIsSelectable(true)
            customSelectionActionModeCallback = object : ActionMode.Callback {
                override fun onCreateActionMode(mode: ActionMode, items: Menu): Boolean {
                    menu = mode
                    return true
                }
                override fun onPrepareActionMode(mode: ActionMode, items: Menu) = false
                override fun onActionItemClicked(mode: ActionMode, item: MenuItem) = false
                override fun onDestroyActionMode(mode: ActionMode) {
                    menu = null
                }
            }
        }

        override fun onTextContextMenuItem(id: Int): Boolean {
            if (id != android.R.id.copy || !hasSelection()) return super.onTextContextMenuItem(id)
            val from = minOf(selectionStart, selectionEnd)
            val to = maxOf(selectionStart, selectionEnd)
            // "Select all" means all of the text, also what is not laid out yet.
            onCopy(if (from == 0 && to == length()) this@LongTextView.text else text.substring(from, to))
            menu?.finish()
            return true
        }

        fun tintHandles(color: Int) {
            if (Build.VERSION.SDK_INT < 29) return
            fun Drawable?.tinted() = this?.mutate()?.apply { setTint(color) }
            textSelectHandle.tinted()?.let(::setTextSelectHandle)
            textSelectHandleLeft.tinted()?.let(::setTextSelectHandleLeft)
            textSelectHandleRight.tinted()?.let(::setTextSelectHandleRight)
        }
    }

    private companion object {
        const val PART = 32_000
    }
}
