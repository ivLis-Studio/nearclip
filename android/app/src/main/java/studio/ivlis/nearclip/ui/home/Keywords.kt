package studio.ivlis.nearclip.ui.home

import android.os.SystemClock
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.ime
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.relocation.BringIntoViewRequester
import androidx.compose.foundation.relocation.bringIntoViewRequester
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.text.input.TextFieldLineLimits
import androidx.compose.foundation.text.input.delete
import androidx.compose.foundation.text.input.rememberTextFieldState
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.OutlinedTextFieldDefaults
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.runtime.snapshotFlow
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.input.key.KeyEventType
import androidx.compose.ui.input.key.key
import androidx.compose.ui.input.key.onPreviewKeyEvent
import androidx.compose.ui.input.key.type
import androidx.compose.ui.layout.FirstBaseline
import androidx.compose.ui.layout.Layout
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalInputModeManager
import androidx.compose.ui.platform.LocalWindowInfo
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import kotlinx.coroutines.flow.first
import studio.ivlis.nearclip.R
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.model.Search
import studio.ivlis.nearclip.ui.ClipLook
import studio.ivlis.nearclip.ui.components.RemovableChip
import studio.ivlis.nearclip.ui.components.Sym

/** What ends a keyword where several are typed (DESIGN §10.1). */
private val COMMAS = charArrayOf(',', '，', '、')

fun splitKeywords(text: String): List<String> = text.split(*COMMAS)

/** "Keywords account, bank", for TalkBack. */
@Composable
fun keywordsLabel(words: List<String>): String = stringResource(R.string.keywords_title) + " " + words.joinToString(", ")

/** "#account". Filled when it was looked for, so it is clear why its item is there. [marked]: on a row that is selected. */
@Composable
fun KeywordTag(word: String, modifier: Modifier = Modifier, isFound: Boolean = false, marked: Boolean = false, style: TextStyle = MaterialTheme.typography.labelMedium) {
    val colors = MaterialTheme.colorScheme
    Text(
        "#$word",
        style = style,
        color = if (isFound) colors.onPrimary else colors.primary,
        maxLines = 1,
        overflow = TextOverflow.Ellipsis,
        modifier = modifier
            .clip(RoundedCornerShape(6.dp))
            .background(if (isFound) colors.primary else if (marked) colors.surface else Color.Transparent)
            .padding(horizontal = if (isFound || marked) 6.dp else 0.dp, vertical = 1.dp),
    )
}

/** The keywords of a row in one line, those that were [found] first: as many as there is room for, at least one, and then "+2" (DESIGN §10.1). */
@Composable
fun KeywordLine(words: List<String>, found: Set<String>, marked: Boolean, modifier: Modifier = Modifier) {
    val sorted = words.sortedByDescending { it in found }
    val countColor = if (marked) MaterialTheme.colorScheme.onSecondaryContainer else MaterialTheme.colorScheme.primary
    Layout(
        content = {
            for (word in sorted) KeywordTag(word, isFound = word in found, marked = marked)
            for (more in 1 until sorted.size) Text("+$more", style = MaterialTheme.typography.labelMedium, color = countColor, maxLines = 1)
        },
        modifier = modifier,
    ) { measurables, constraints ->
        val gap = 8.dp.roundToPx()
        val loose = constraints.copy(minWidth = 0, minHeight = 0)
        val counts = measurables.drop(sorted.size).map { it.measure(loose) }
        // The first one gives way to the number of the others.
        val most = (constraints.maxWidth - (counts.lastOrNull()?.let { it.width + gap } ?: 0)).coerceAtLeast(0)
        val tags = measurables.take(sorted.size).map { it.measure(loose.copy(maxWidth = most)) }
        val line = (tags.size downTo 1).map { shown -> tags.take(shown) + listOfNotNull(counts.getOrNull(tags.size - shown - 1)) }
            .let { lines -> lines.firstOrNull { line -> line.sumOf { it.width } + gap * (line.size - 1) <= constraints.maxWidth } ?: lines.last() }
        // Lines with Korean letters are higher than others.
        val baseline = line.maxOf { it[FirstBaseline] }
        layout(line.sumOf { it.width } + gap * (line.size - 1), line.maxOf { baseline - it[FirstBaseline] + it.height }) {
            var x = 0
            for (part in line) {
                part.placeRelative(x, baseline - part[FirstBaseline])
                x += part.width + gap
            }
        }
    }
}

/**
 * The editor for the keywords of an item (DESIGN §10.1). [onChange] saves every change at once, and what is still in the field when the editor
 * closes, in whatever way. The field owns its text: what is typed quickly after a comma would meet the text from before the comma otherwise.
 */
@OptIn(ExperimentalLayoutApi::class)
@Composable
fun KeywordsDialog(clip: Clip, onChange: (List<String>) -> Unit, onDismiss: () -> Unit) {
    var words by rememberSaveable { mutableStateOf(clip.keywords) }
    val typed = rememberTextFieldState()
    /** When the text in the field changed last, or Backspace came. */
    var changedAt by remember { mutableLongStateOf(0) }
    val save by rememberUpdatedState(onChange)
    val isFull = words.size >= Search.MAX_KEYWORDS
    val focus = remember { FocusRequester() }
    val done = remember { FocusRequester() }

    fun keep(next: List<String>) {
        if (next == words) return
        words = next
        save(next)
    }

    /** Makes keywords of what was typed up to [end]. */
    fun add(end: Int = typed.text.length) {
        val next = Search.cleanKeywords(words + splitKeywords(typed.text.substring(0, end)))
        typed.edit { delete(0, end) }
        keep(next)
    }

    /** The user ended a keyword. After the last one the focus goes on to "Done" at once, or it would pass the first keyword, which Enter takes away. */
    fun enter(end: Int = typed.text.length) {
        add(end)
        if (words.size == Search.MAX_KEYWORDS) done.requestFocus()
    }
    val activity = LocalContext.current.findActivity()
    // The editor that comes back after a rotation still has it in its field.
    DisposableEffect(Unit) { onDispose { if (activity?.isChangingConfigurations != true) add() } }
    EditorDialog(
        stringResource(R.string.keywords_title), onDismiss,
        buttons = { TextButton(onClick = onDismiss, Modifier.focusRequester(done)) { Text(stringResource(R.string.done)) } },
    ) {
        val window = LocalWindowInfo.current
        LaunchedEffect(Unit) {
            // After a rotation the window takes a moment to get the focus itself.
            snapshotFlow { window.isWindowFocused }.first { it }
            (if (isFull) done else focus).requestFocus()
        }
        // Buttons take no focus before the first key that the keyboard app does not keep for itself, which would give it to the first keyword.
        val input = LocalInputModeManager.current.inputMode
        LaunchedEffect(input) { if (isFull) done.requestFocus() }
        LaunchedEffect(Unit) {
            snapshotFlow { typed.text }.collect {
                changedAt = SystemClock.uptimeMillis()
                // By now there may be more in the field, or less.
                val comma = typed.text.lastIndexOfAny(COMMAS)
                if (comma >= 0) enter(comma + 1)
            }
        }
        // By itself the field only looks after its cursor. On a phone on its side the keyboard would cover its lower half.
        val whole = remember { BringIntoViewRequester() }
        val keyboard = WindowInsets.ime
        val density = LocalDensity.current
        LaunchedEffect(Unit) { snapshotFlow { keyboard.getBottom(density) to typed.text.length }.collect { if (words.size < Search.MAX_KEYWORDS) whole.bringIntoView() } }
        val item = when (val look = remember(clip.id) { ClipLook.of(clip) }) {
            is ClipLook.Text -> look.preview.substringBefore('\n')
            is ClipLook.Link -> clip.title ?: look.address
            is ClipLook.ColorCode -> look.code
            is ClipLook.Image -> stringResource(R.string.image_title)
        }
        Text(item, style = MaterialTheme.typography.bodyMedium, maxLines = 1, overflow = TextOverflow.Ellipsis)
        Spacer(Modifier.height(8.dp))
        FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            for (word in words) key(word) { RemovableChip("#$word", stringResource(R.string.keywords_remove, word)) { keep(words - word) } }
        }
        OutlinedTextField(
            state = typed,
            enabled = !isFull,
            placeholder = { Text(if (isFull) stringResource(R.string.keywords_full, Search.MAX_KEYWORDS.toString()) else stringResource(R.string.keywords_new)) },
            trailingIcon = { IconButton(onClick = { enter() }, enabled = typed.text.isNotBlank()) { Sym(R.drawable.ic_add, stringResource(R.string.add)) } },
            // What does not fit in a keyword is not typed.
            inputTransformation = {
                val text = asCharSequence()
                if (text.none { it in COMMAS } && Character.codePointCount(text, 0, text.length) > Search.MAX_KEYWORD) revertAllChanges()
            },
            lineLimits = TextFieldLineLimits.SingleLine,
            // A name must not become another word on its way.
            keyboardOptions = KeyboardOptions(autoCorrectEnabled = false, imeAction = ImeAction.Done),
            onKeyboardAction = { if (typed.text.isBlank()) onDismiss() else enter() },
            colors = OutlinedTextFieldDefaults.colors(disabledPlaceholderColor = MaterialTheme.colorScheme.onSurfaceVariant),
            modifier = Modifier
                .fillMaxWidth()
                .bringIntoViewRequester(whole)
                .focusRequester(focus)
                .onPreviewKeyEvent { event ->
                    when {
                        event.type != KeyEventType.KeyDown -> false
                        // Held down, it does not go on to close the editor.
                        event.key == Key.Enter -> event.nativeKeyEvent.repeatCount > 0
                        event.key == Key.Backspace && typed.text.isEmpty() -> {
                            // Nor does this one go on to the keywords after emptying the field. Soft keyboards send single presses then, faster than any finger.
                            val isHeld = SystemClock.uptimeMillis() - changedAt < 150
                            changedAt = SystemClock.uptimeMillis()
                            if (!isHeld) keep(words.dropLast(1))
                            true
                        }
                        else -> false
                    }
                },
        )
        Spacer(Modifier.height(12.dp))
        Text(stringResource(R.string.keywords_info), style = MaterialTheme.typography.bodySmall)
    }
}
