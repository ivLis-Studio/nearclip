package studio.ivlis.nearclip.ui.home

import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.snap
import androidx.compose.animation.core.tween
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.rotate
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.collapse
import androidx.compose.ui.semantics.expand
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.TextRange
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardCapitalization
import androidx.compose.ui.text.input.TextFieldValue
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import studio.ivlis.nearclip.R
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.model.GroupRules
import studio.ivlis.nearclip.ui.components.Sym
import studio.ivlis.nearclip.ui.theme.LocalReduceMotion
import java.text.Collator
import java.util.Locale

/** The names of the folders that have pinned items, in the order of the user's language (DESIGN §9.5). */
fun folderNames(clips: List<Clip>, locale: Locale): List<String> =
    clips.mapNotNullTo(LinkedHashSet()) { c -> c.folder.takeIf { c.pinned && it.isNotEmpty() } }.sortedWith(Collator.getInstance(locale))

/** What "Move to folder" offers. [current]: the folder it applies to now, "" for none and null when several apply. */
@Composable
fun folderChoices(folders: List<String>, current: String?, onMove: (String) -> Unit, onNew: () -> Unit): List<MenuEntry> =
    listOf(MenuEntry(stringResource(R.string.folder_none), R.drawable.ic_folder_off, checked = current == "") { onMove("") }) +
        folders.map { MenuEntry(it, R.drawable.ic_folder, checked = it == current) { onMove(it) } } +
        MenuEntry(stringResource(R.string.folder_new), R.drawable.ic_create_new_folder, onClick = onNew)

/** The title of a folder among the pinned items, which folds it up or open, with its menu. */
@Composable
fun FolderHeader(name: String, count: Int, closed: Boolean, onToggle: () -> Unit, onRename: () -> Unit, onFill: () -> Unit, onDelete: () -> Unit, modifier: Modifier = Modifier) {
    var menu by remember { mutableStateOf(false) }
    val turn by animateFloatAsState(if (closed) -90f else 0f, if (LocalReduceMotion.current) snap() else tween(200), label = "folder")
    Row(modifier.fillMaxWidth().padding(end = 8.dp), verticalAlignment = Alignment.CenterVertically) {
        Row(
            Modifier
                .weight(1f)
                .clickable(onClick = onToggle)
                .semantics(mergeDescendants = true) {
                    heading()
                    if (closed) expand { onToggle(); true } else collapse { onToggle(); true }
                }
                .padding(start = 20.dp, top = 12.dp, bottom = 12.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Sym(R.drawable.ic_folder, null, Modifier.size(20.dp), tint = MaterialTheme.colorScheme.onSurfaceVariant)
            Spacer(Modifier.width(10.dp))
            Text(name, Modifier.weight(1f, fill = false), style = MaterialTheme.typography.titleSmall, maxLines = 2, overflow = TextOverflow.Ellipsis)
            Spacer(Modifier.width(8.dp))
            Text(count.toString(), style = MaterialTheme.typography.labelLarge, color = MaterialTheme.colorScheme.onSurfaceVariant)
            Spacer(Modifier.width(4.dp))
            Sym(R.drawable.ic_expand_more, null, Modifier.size(20.dp).rotate(turn), tint = MaterialTheme.colorScheme.onSurfaceVariant)
        }
        Box {
            IconButton(onClick = { menu = true }) { Sym(R.drawable.ic_more_vert, stringResource(R.string.more_actions), tint = MaterialTheme.colorScheme.onSurfaceVariant) }
            ClipMenu(
                listOf(
                    MenuEntry(stringResource(R.string.sorting_fill), R.drawable.ic_auto_fix_high, onClick = onFill),
                    MenuEntry(stringResource(R.string.folder_rename), R.drawable.ic_edit, onClick = onRename),
                    MenuEntry(stringResource(R.string.folder_delete), R.drawable.ic_delete, destructive = true, info = stringResource(R.string.folder_delete_info), onClick = onDelete),
                ),
                expanded = menu, onDismiss = { menu = false },
            )
        }
    }
}

/** Asks for the name of a folder: a new one, or another one for the folder [initial]. */
@Composable
fun FolderNameDialog(initial: String, onName: (String) -> Unit, onDismiss: () -> Unit) {
    var value by rememberSaveable(stateSaver = TextFieldValue.Saver) { mutableStateOf(TextFieldValue(initial, TextRange(initial.length))) }
    val name = GroupRules.folderName(value.text)
    val focus = remember { FocusRequester() }
    LaunchedEffect(Unit) { focus.requestFocus() }
    fun done() {
        if (name == initial) onDismiss() else if (name.isNotEmpty()) onName(name)
    }
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text(stringResource(R.string.folder_name)) },
        text = {
            OutlinedTextField(
                value = value,
                // What does not fit in a name is not typed.
                onValueChange = { if (it.text.codePointCount(0, it.text.length) <= GroupRules.MAX_FOLDER_NAME) value = it },
                singleLine = true,
                keyboardOptions = KeyboardOptions(capitalization = KeyboardCapitalization.Sentences, imeAction = ImeAction.Done),
                keyboardActions = KeyboardActions(onDone = { done() }),
                modifier = Modifier
                    .fillMaxWidth()
                    .focusRequester(focus),
            )
        },
        confirmButton = { TextButton(onClick = ::done, enabled = name.isNotEmpty()) { Text(stringResource(R.string.save)) } },
        dismissButton = { TextButton(onClick = onDismiss) { Text(stringResource(R.string.cancel)) } },
    )
}
