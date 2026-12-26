package studio.ivlis.nearclip.ui.settings

import androidx.annotation.StringRes
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.consumeWindowInsets
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Checkbox
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilterChip
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TopAppBar
import androidx.compose.material3.TopAppBarDefaults
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.produceState
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.input.nestedscroll.nestedScroll
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardCapitalization
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.withContext
import studio.ivlis.nearclip.R
import studio.ivlis.nearclip.core.engine.EngineSnapshot
import studio.ivlis.nearclip.core.engine.NearclipEngine
import studio.ivlis.nearclip.core.model.AutoFolder
import studio.ivlis.nearclip.core.model.GroupRules
import studio.ivlis.nearclip.core.model.ItemKind
import studio.ivlis.nearclip.core.model.newId
import studio.ivlis.nearclip.ui.Format
import studio.ivlis.nearclip.ui.components.Form
import studio.ivlis.nearclip.ui.components.SectionHeader
import studio.ivlis.nearclip.ui.components.SettingsGroup
import studio.ivlis.nearclip.ui.components.SettingsRow
import studio.ivlis.nearclip.ui.components.Sym
import studio.ivlis.nearclip.ui.components.platformIcon
import studio.ivlis.nearclip.ui.home.ClipFacts
import studio.ivlis.nearclip.ui.home.ClipGroups
import studio.ivlis.nearclip.ui.home.ClipMenu
import studio.ivlis.nearclip.ui.home.MenuEntry
import studio.ivlis.nearclip.ui.home.SPECIAL_KINDS
import studio.ivlis.nearclip.ui.home.folderNames
import studio.ivlis.nearclip.ui.home.icon
import studio.ivlis.nearclip.ui.home.inParallel
import studio.ivlis.nearclip.ui.home.label
import studio.ivlis.nearclip.ui.home.splitKeywords

// Folders that fill themselves (DESIGN §11.4, PROTOCOL §16.4).

/** The rules, a row each. [onOpen] gets null for a new one. */
@Composable
fun AutoFolderRows(rules: List<AutoFolder>, nameOf: (String) -> String, onOpen: (AutoFolder?) -> Unit) = SettingsGroup {
    if (rules.isEmpty()) SettingsRow(stringResource(R.string.sorting_none), summary = stringResource(R.string.sorting_example), icon = R.drawable.ic_auto_fix_high)
    for (rule in rules) SettingsRow(
        rule.folder, summary = summaryOf(rule, nameOf), icon = R.drawable.ic_folder, onClick = { onOpen(rule) },
        trailing = { Sym(R.drawable.ic_chevron_right, null, tint = MaterialTheme.colorScheme.onSurfaceVariant) },
    )
    val primary = MaterialTheme.colorScheme.primary
    SettingsRow(stringResource(R.string.sorting_new), icon = R.drawable.ic_add, titleColor = primary, iconTint = primary, onClick = { onOpen(null) })
}

/** What a rule asks for in one line: "Links · github.com · Safari". */
@Composable
private fun summaryOf(rule: AutoFolder, nameOf: (String) -> String): String =
    listOfNotNull(rule.kinds?.map { stringResource(it.label) }, rule.words, rule.apps, rule.src?.map(nameOf)).filter { it.isNotEmpty() }.joinToString(" · ") { it.joinToString(", ") }

/** What there is to choose from: the folders, and the apps that most was copied in. */
private class Offered(val folders: List<String>, val apps: List<String>)

private val KINDS = listOf(ItemKind.TEXT, ItemKind.LINK, ItemKind.IMAGE) + SPECIAL_KINDS
private const val MOST_APPS = 16

/** Which folder, and what goes into it. [id]: the rule to change. Without one a new rule is made, for [forFolder] when that is not empty. */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun AutoFolderScreen(
    snapshot: EngineSnapshot, groups: ClipGroups?, id: String, forFolder: String, nameOf: (String) -> String,
    onSave: (rule: AutoFolder, sorts: Boolean) -> Unit, onDelete: (id: String) -> Unit, onBack: () -> Unit,
    /** App lock engaged: nothing opens over the lock screen. */
    locked: Boolean = false,
) {
    val context = LocalContext.current
    val locale = LocalConfiguration.current.locales[0]
    val known = remember(id) { snapshot.autoFolders.firstOrNull { it.id == id } }
    val ruleId = rememberSaveable { known?.id ?: newId() }
    val madeAt = rememberSaveable { known?.at ?: System.currentTimeMillis() }
    var folder by rememberSaveable { mutableStateOf(known?.folder ?: forFolder) }
    /** The name of a folder that is not there yet, while it is typed. */
    var newFolder by rememberSaveable { mutableStateOf<String?>(null) }
    var kinds by rememberSaveable { mutableStateOf(known?.kinds.orEmpty()) }
    var words by rememberSaveable { mutableStateOf(known?.words.orEmpty().joinToString(", ")) }
    var apps by rememberSaveable { mutableStateOf(known?.apps.orEmpty()) }
    var devices by rememberSaveable { mutableStateOf(known?.src.orEmpty()) }
    var sorts by rememberSaveable { mutableStateOf(false) }

    fun said() = splitKeywords(words).filter { it.isNotBlank() }
    /** What stands here now, as the other devices would get it. Without a folder or a condition it is no rule. */
    fun draft(): AutoFolder? {
        val made = AutoFolder(
            ruleId, GroupRules.folderName(newFolder ?: folder), madeAt, kinds.ifEmpty { null }, said().ifEmpty { null }, apps.ifEmpty { null }, devices.ifEmpty { null },
        )
        return AutoFolder.clean(made.toJson())?.takeIf { !it.isDeleted }
    }
    val rule = remember(folder, newFolder, kinds, words, apps, devices) { draft() }

    // Once, so that nothing moves while somebody chooses.
    val offered by produceState<Offered?>(null, groups == null) {
        if (groups != null) value = withContext(Dispatchers.Default) {
            val used = groups.clips.mapNotNull { it.app }.groupingBy { it }.eachCount().entries.sortedWith(compareBy({ -it.value }, { it.key })).map { it.key }
            val folders = folderNames(groups.clips, locale)
            Offered(folders + (snapshot.autoFolders.map { it.folder } + listOf(forFolder)).filter { it.isNotEmpty() && it !in folders }.distinct(), used.take(MOST_APPS))
        }
    }
    // The first folder needs a name right away.
    LaunchedEffect(offered) { if (offered?.folders?.isEmpty() == true && newFolder == null) newFolder = "" }

    /** How many items are here that would go into the folder: as the list shows them, however often each was copied. */
    val fitting by produceState(0, rule, groups) {
        if (rule == null || groups == null) {
            value = 0
            return@produceState
        }
        // Not for every letter.
        delay(250)
        val rules = snapshot.autoFolders.filter { it.id != rule.id } + rule
        value = snapshot.history.inParallel(part = 200) { c -> c.id.takeIf { NearclipEngine.following(listOf(c), rule, rules, ClipFacts::kinds).isNotEmpty() } }
            .filterNotNull().mapNotNullTo(HashSet()) { groups.rowOf(it)?.id }.size
    }
    val members = snapshot.members.filter { !it.removed }
    val old = snapshot.otherMembers.filter { GroupRules.isOlder(it.app, "1.9.0") }.map { it.name }
    val scroll = TopAppBarDefaults.pinnedScrollBehavior()

    Scaffold(
        modifier = Modifier.nestedScroll(scroll.nestedScrollConnection),
        topBar = {
            TopAppBar(
                title = { Text(stringResource(if (known == null) R.string.sorting_new else R.string.sorting_edit)) },
                navigationIcon = { IconButton(onClick = onBack) { Sym(R.drawable.ic_close, stringResource(R.string.cancel)) } },
                actions = {
                    // Also with what was typed after the last frame.
                    TextButton(onClick = { draft()?.let { onSave(it, sorts && fitting > 0); onBack() } }, enabled = rule != null) { Text(stringResource(R.string.save)) }
                },
                scrollBehavior = scroll,
            )
        },
    ) { padding ->
        Column(
            Modifier
                .fillMaxSize()
                .padding(padding)
                .consumeWindowInsets(padding)
                .imePadding()
                .verticalScroll(rememberScrollState()),
        ) {
            SectionHeader(stringResource(R.string.folder_label))
            FolderField(folder, newFolder, offered?.folders.orEmpty(), locked, onChoose = { folder = it }, onName = { newFolder = it })
            Text(
                stringResource(if (rule != null) R.string.sorting_all_fit else R.string.sorting_needs),
                Modifier
                    .padding(start = 20.dp, end = 20.dp, top = 12.dp)
                    .semantics { liveRegion = LiveRegionMode.Polite },
                color = MaterialTheme.colorScheme.onSurfaceVariant,
                style = MaterialTheme.typography.bodyMedium,
            )
            Condition(R.string.filter_kind, isAny = kinds.isEmpty())
            Choices(KINDS, kinds, { stringResource(it.label) }, { it.icon }, onChange = { kinds = it })
            Condition(R.string.sorting_words, isAny = said().isEmpty())
            val label = stringResource(R.string.sorting_words)
            OutlinedTextField(
                value = words,
                onValueChange = { words = it },
                singleLine = true,
                placeholder = { Text(stringResource(R.string.sorting_words_hint)) },
                supportingText = { Text(stringResource(R.string.keywords_commas)) },
                // A name must not become another word on its way.
                keyboardOptions = KeyboardOptions(autoCorrectEnabled = false, imeAction = ImeAction.Done),
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(horizontal = 16.dp)
                    .semantics { contentDescription = label },
            )
            val used = offered?.apps.orEmpty()
            val allApps = known?.apps.orEmpty().filter { it !in used } + used
            if (allApps.isNotEmpty()) {
                Condition(R.string.sorting_apps, isAny = apps.isEmpty())
                Choices(allApps, apps, { it }, { null }, onChange = { apps = it })
            }
            // The rule can name one that has left.
            val allDevices = members.map { it.id } + known?.src.orEmpty().filter { src -> members.none { it.id == src } }
            if (allDevices.size > 1) {
                Condition(R.string.sorting_devices, isAny = devices.isEmpty())
                fun iconOf(id: String) = if (id == snapshot.deviceId) platformIcon(Form.own(context)) else members.firstOrNull { it.id == id }?.let { platformIcon(Form.of(it)) }
                Choices(allDevices, devices, { nameOf(it) }, ::iconOf, onChange = { devices = it })
            }
            if (fitting > 0) Row(
                Modifier
                    .padding(top = 12.dp)
                    .fillMaxWidth()
                    .toggleable(sorts, role = Role.Checkbox) { sorts = it }
                    .heightIn(min = 56.dp)
                    .padding(horizontal = 20.dp, vertical = 8.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Checkbox(checked = sorts, onCheckedChange = null)
                Spacer(Modifier.width(16.dp))
                Text(stringResource(R.string.sorting_existing, Format.number(context, fitting)), style = MaterialTheme.typography.bodyLarge)
            }
            if (known != null) SettingsGroup(Modifier.padding(top = 20.dp)) {
                val red = MaterialTheme.colorScheme.error
                SettingsRow(
                    stringResource(R.string.sorting_delete), summary = stringResource(R.string.sorting_delete_info), icon = R.drawable.ic_delete, titleColor = red, iconTint = red,
                    onClick = { onDelete(known.id); onBack() },
                )
            }
            if (old.isNotEmpty()) Text(
                stringResource(R.string.sorting_old_devices, Format.list(context, old)),
                Modifier.padding(start = 20.dp, end = 20.dp, top = 20.dp),
                color = MaterialTheme.colorScheme.onSurfaceVariant,
                style = MaterialTheme.typography.bodyMedium,
            )
            Spacer(Modifier.height(32.dp))
        }
    }
}

/** The folder, to choose from those there are, or the name of a new one. [newFolder] is null while none is typed. */
@Composable
private fun FolderField(folder: String, newFolder: String?, folders: List<String>, locked: Boolean, onChoose: (String) -> Unit, onName: (String?) -> Unit) {
    var choosing by remember(locked) { mutableStateOf(false) }
    val focus = remember { FocusRequester() }
    val label = stringResource(R.string.folder_name)
    if (newFolder != null) {
        OutlinedTextField(
            value = newFolder,
            // What does not fit in a name is not typed.
            onValueChange = { if (it.codePointCount(0, it.length) <= GroupRules.MAX_FOLDER_NAME) onName(it) },
            singleLine = true,
            placeholder = { Text(label) },
            leadingIcon = { Sym(R.drawable.ic_create_new_folder, null) },
            trailingIcon = if (folders.isEmpty()) null else ({ IconButton(onClick = { onName(null) }) { Sym(R.drawable.ic_close, stringResource(R.string.cancel)) } }),
            keyboardOptions = KeyboardOptions(capitalization = KeyboardCapitalization.Sentences, imeAction = ImeAction.Done),
            modifier = Modifier
                .fillMaxWidth()
                .padding(horizontal = 16.dp)
                .focusRequester(focus)
                .semantics { contentDescription = label },
        )
        LaunchedEffect(Unit) { focus.requestFocus() }
        return
    }
    Box(Modifier.padding(horizontal = 16.dp)) {
        Surface(onClick = { choosing = true }, shape = RoundedCornerShape(24.dp), color = MaterialTheme.colorScheme.surfaceContainer) {
            Row(
                Modifier
                    .fillMaxWidth()
                    .heightIn(min = 56.dp)
                    .padding(horizontal = 20.dp, vertical = 12.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                val muted = MaterialTheme.colorScheme.onSurfaceVariant
                Sym(if (folder.isEmpty()) R.drawable.ic_folder_off else R.drawable.ic_folder, null, tint = muted)
                Spacer(Modifier.width(18.dp))
                Text(
                    folder.ifEmpty { stringResource(R.string.folder_none) }, Modifier.weight(1f), style = MaterialTheme.typography.titleMedium,
                    color = if (folder.isEmpty()) muted else MaterialTheme.colorScheme.onSurface, maxLines = 2, overflow = TextOverflow.Ellipsis,
                )
                Sym(R.drawable.ic_expand_more, null, tint = muted)
            }
        }
        ClipMenu(
            folders.map { MenuEntry(it, R.drawable.ic_folder, checked = it == folder) { onChoose(it) } } +
                MenuEntry(stringResource(R.string.folder_new), R.drawable.ic_create_new_folder) { onName("") },
            expanded = choosing, onDismiss = { choosing = false },
        )
    }
}

/** The title of a condition. [isAny]: nothing is asked for. */
@Composable
private fun Condition(@StringRes title: Int, isAny: Boolean) {
    Row(
        Modifier
            .padding(start = 20.dp, end = 20.dp, top = 20.dp, bottom = 8.dp)
            .semantics(mergeDescendants = true) { heading() },
        horizontalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        Text(stringResource(title), Modifier.alignByBaseline(), color = MaterialTheme.colorScheme.primary, style = MaterialTheme.typography.titleSmall)
        if (isAny) Text(stringResource(R.string.sorting_any), Modifier.alignByBaseline(), color = MaterialTheme.colorScheme.onSurfaceVariant, style = MaterialTheme.typography.bodyMedium)
    }
}

/** Chips that go on and off, as many in a line as there is room for. */
@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun <T> Choices(all: List<T>, chosen: List<T>, label: @Composable (T) -> String, icon: (T) -> Int?, onChange: (List<T>) -> Unit) {
    FlowRow(Modifier.padding(horizontal = 16.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
        for (choice in all) {
            val isOn = choice in chosen
            FilterChip(
                selected = isOn,
                onClick = { onChange(if (isOn) chosen - choice else chosen + choice) },
                // A rule names no more than that.
                enabled = isOn || chosen.size < AutoFolder.MOST,
                label = { Text(label(choice), Modifier.widthIn(max = 220.dp), maxLines = 1, overflow = TextOverflow.Ellipsis) },
                leadingIcon = (if (isOn) R.drawable.ic_check else icon(choice))?.let { { Sym(it, null, Modifier.size(18.dp)) } },
            )
        }
    }
}
