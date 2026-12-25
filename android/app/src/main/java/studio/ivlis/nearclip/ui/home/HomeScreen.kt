package studio.ivlis.nearclip.ui.home

import android.content.ClipData
import androidx.activity.compose.BackHandler
import androidx.annotation.StringRes
import androidx.compose.animation.animateColorAsState
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.draganddrop.dragAndDropTarget
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.consumeWindowInsets
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.isImeVisible
import androidx.compose.foundation.layout.navigationBars
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.Button
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.ExtendedFloatingActionButton
import androidx.compose.material3.FilledTonalButton
import androidx.compose.material3.FilterChip
import androidx.compose.material3.IconButton
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Scaffold
import androidx.compose.material3.SnackbarHost
import androidx.compose.material3.SnackbarHostState
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TopAppBar
import androidx.compose.material3.TopAppBarDefaults
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.derivedStateOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.produceState
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draganddrop.DragAndDropEvent
import androidx.compose.ui.draganddrop.DragAndDropTarget
import androidx.compose.ui.draganddrop.toAndroidDragEvent
import androidx.compose.ui.draw.clip
import androidx.compose.ui.focus.FocusDirection
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.LocalResources
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.platform.LocalWindowInfo
import androidx.compose.ui.res.pluralStringResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.style.Hyphens
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.core.content.FileProvider
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import studio.ivlis.nearclip.R
import studio.ivlis.nearclip.core.engine.EngineSnapshot
import studio.ivlis.nearclip.core.engine.IncomingTransfer
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.model.TextAction
import studio.ivlis.nearclip.runtime.AppSettings
import studio.ivlis.nearclip.runtime.Hidden
import studio.ivlis.nearclip.runtime.ImageTools
import studio.ivlis.nearclip.runtime.Notifications
import studio.ivlis.nearclip.runtime.Replaced
import studio.ivlis.nearclip.ui.ClipLook
import studio.ivlis.nearclip.ui.Format
import studio.ivlis.nearclip.ui.components.AvatarStack
import studio.ivlis.nearclip.ui.components.EmptyState
import studio.ivlis.nearclip.ui.components.LogoTile
import studio.ivlis.nearclip.ui.components.SectionHeader
import studio.ivlis.nearclip.ui.components.StatusDot
import studio.ivlis.nearclip.ui.components.Sym
import java.io.File
import java.text.Collator

enum class HistoryFilter(@StringRes val label: Int) {
    All(R.string.filter_all),
    Text(R.string.filter_text),
    Links(R.string.filter_links),
    Images(R.string.filter_images),
    Pinned(R.string.filter_pinned),
}

/** A part of the list. [title]: null for pinned items that need none, [folder]: they are in this folder, which may be [closed]. */
private class HistorySection(val key: String, val title: String?, val clips: List<Clip>, val folder: String? = null, val closed: Boolean = false)

/** The snippet editor: a new snippet, or the row of the snippet to edit. */
private class SnippetEdit(val row: Clip?)

/** Asks for the name of a folder, now [initial]. */
private class FolderNaming(val initial: String, val onName: (String) -> Unit)

@Composable
fun rememberNow(periodMs: Long = 30_000): Long {
    val now by produceState(System.currentTimeMillis()) {
        while (true) {
            delay(periodMs)
            value = System.currentTimeMillis()
        }
    }
    return now
}

@OptIn(ExperimentalMaterial3Api::class, ExperimentalLayoutApi::class)
@Composable
fun HomeScreen(
    snapshot: EngineSnapshot,
    settings: AppSettings,
    /** Deleted a moment ago (DESIGN §9.9). */
    hidden: Hidden,
    /** By device and date (DESIGN §9.4). */
    filters: HistoryFilters,
    snackbarHost: SnackbarHostState,
    nameOf: (Clip) -> String,
    platformOf: (Clip) -> String,
    blobFile: (Clip) -> File,
    /** The file of the picture of a link (PROTOCOL §15.3). Any thread. */
    linkPicture: (Clip) -> ByteArray?,
    onOpenDevices: () -> Unit,
    onOpenSettings: () -> Unit,
    onAddDevice: () -> Unit,
    onSendClipboard: () -> Unit,
    onOpenTransfers: () -> Unit,
    onSendToDevice: (Clip) -> Unit,
    onRetryClip: (String) -> Unit,
    onResume: () -> Unit,
    onCopy: (Clip) -> Boolean,
    /** Every clip id behind the row, and the new state. */
    onSetPinned: (Set<String>, Boolean) -> Unit,
    /** Every clip id behind the rows, and how many rows there are. */
    onDelete: (Set<String>, Int) -> Unit,
    onShare: (Clip) -> Unit,
    onOpenLink: (String) -> Unit,
    onSaveImage: (Clip) -> Unit,
    onViewLarge: (Clip) -> Unit,
    incoming: IncomingTransfer? = null,
    incomingName: String = "",
    /** Save a snippet in a folder and with its keywords, or replace the snippet with the given id (PROTOCOL §12.4, §14.3, §15.2). */
    onSaveSnippet: (text: String, editing: String?, folder: String, keywords: List<String>) -> Unit = { _, _, _, _ -> },
    /** "Copy text" on an image: lines copied, 0 without text, null when unreadable. */
    onCopyText: suspend (Clip) -> Int? = { null },
    /** Text, images or files dropped on the history (DESIGN §7.1). */
    onDrop: (Dropped) -> Unit = {},
    /** App lock engaged: revealed sensitive items are hidden again. */
    locked: Boolean = false,
    /** A snippet with its placeholders filled in, for everything that leaves the history (DESIGN §8.5). */
    filled: (Clip) -> Clip = { it },
    onCopyPlain: (Clip) -> Boolean = { false },
    /** Copies a text made from the item, such as a color in another format. */
    onCopyMade: (Clip, String) -> Boolean = { _, _ -> false },
    onPerform: (TextAction, Clip) -> Unit = { _, _ -> },
    onOpenOn: (url: String, peer: String) -> Unit = { _, _ -> },
    /** In the order they were selected (DESIGN §8.2). */
    onCopyTogether: (List<Clip>) -> Unit = {},
    /** What another device's clip replaced on this clipboard (DESIGN §8.3). */
    replaced: Replaced? = null,
    onUndoReplaced: () -> Unit = {},
    /** What the QR codes in pictures say, by the picture's SHA-256 (DESIGN §9.8). */
    qrCodes: Map<String, String> = emptyMap(),
    /** Folders of pinned items (DESIGN §9.5). An empty name takes the clips out of theirs. */
    onMoveToFolder: (ids: Set<String>, name: String) -> Unit = { _, _ -> },
    onRenameFolder: (from: String, to: String) -> Unit = { _, _ -> },
    onDeleteFolder: (String) -> Unit = {},
    onFoldFolder: (name: String, closed: Boolean) -> Unit = { _, _ -> },
    /** Every clip id behind a row, and its new keywords (DESIGN §10.1). */
    onSetKeywords: (Set<String>, List<String>) -> Unit = { _, _ -> },
) {
    val context = LocalContext.current
    val view = LocalView.current
    val scope = rememberCoroutineScope()
    val focus = LocalFocusManager.current
    val keyboard = WindowInsets.isImeVisible
    // On a phone on its side the keyboard leaves room for the search field and one result.
    val isTight = keyboard && with(LocalDensity.current) { LocalWindowInfo.current.containerSize.height.toDp() } < 480.dp
    val list = remember { FocusRequester() }
    var query by rememberSaveable { mutableStateOf("") }
    var filter by rememberSaveable { mutableStateOf(HistoryFilter.All) }
    val listState = rememberLazyListState()
    // Fresh enough for the countdown of sensitive items (DESIGN §7.1).
    val now = rememberNow(15_000)
    var revealed by remember(locked) { mutableStateOf(emptySet<String>()) }
    var editor by remember { mutableStateOf<SnippetEdit?>(null) }
    var qr by remember(locked) { mutableStateOf<String?>(null) }
    /** Clip ids in the order they were selected. */
    var selection by rememberSaveable { mutableStateOf(emptyList<String>()) }
    var naming by remember(locked) { mutableStateOf<FolderNaming?>(null) }
    /** The clip whose keywords are being changed. */
    var tagging by rememberSaveable { mutableStateOf<String?>(null) }
    var statuses by remember { mutableStateOf(emptyMap<String, String>()) }
    var dropActive by remember { mutableStateOf(false) }
    var dropOver by remember { mutableStateOf(false) }
    val drop by rememberUpdatedState(onDrop)
    val dropTarget = remember {
        object : DragAndDropTarget {
            override fun onStarted(event: DragAndDropEvent) { dropActive = true }
            override fun onEntered(event: DragAndDropEvent) { dropOver = true }
            override fun onExited(event: DragAndDropEvent) { dropOver = false }
            override fun onEnded(event: DragAndDropEvent) {
                dropActive = false
                dropOver = false
            }
            override fun onDrop(event: DragAndDropEvent): Boolean {
                dropActive = false
                dropOver = false
                val dropped = Dropped.of(context, event) ?: return false
                drop(dropped)
                return true
            }
        }
    }
    val readingText = stringResource(R.string.ocr_reading)
    val noText = stringResource(R.string.ocr_no_text)
    val qrCopied = stringResource(R.string.qr_copied)
    val resources = LocalResources.current
    val appName = stringResource(R.string.app_name)

    /** Says something in the caption of an item for a moment. */
    suspend fun report(clip: Clip, text: String) {
        statuses = statuses + (clip.id to text)
        delay(2_500)
        if (statuses[clip.id] == text) statuses = statuses - clip.id
    }

    fun copyText(clip: Clip) {
        if (statuses[clip.id] == readingText) return
        statuses = statuses + (clip.id to readingText)
        scope.launch {
            val lines = onCopyText(clip)
            report(clip, if (lines == null || lines == 0) noText else resources.getQuantityString(R.plurals.ocr_copied_lines, lines, lines))
        }
    }

    /** Drags an item out to another app: text (with its HTML) or the image file through Nearclip's provider. */
    fun dragOut(item: Clip, label: String): Boolean {
        val clip = filled(item)
        val data = when {
            clip.isImage -> {
                val uri = runCatching { FileProvider.getUriForFile(context, context.packageName + ".files", blobFile(clip)) }.getOrNull()
                    ?: return false
                ClipData.newUri(context.contentResolver, appName, uri)
            }
            clip.html != null -> ClipData.newHtmlText(appName, clip.text.orEmpty(), clip.html)
            else -> ClipData.newPlainText(appName, clip.text.orEmpty())
        }
        val thumb = if (clip.isImage) runCatching { ImageTools.thumbnail(blobFile(clip), 320) }.getOrNull() else null
        return view.startClipDrag(data, label, thumb)
    }

    // The same content copied more than once is one row.
    val groups = remember(snapshot.history, hidden, snapshot.groupId, snapshot.deviceId) {
        val shown = snapshot.history.filter { it.id !in hidden.clips }.map { if (it.folder in hidden.folders) it.copy(folder = "") else it }
        ClipGroups.of(shown, snapshot.groupId, snapshot.deviceId)
    }
    val day = Format.dayKey(now)
    val source = filters.source
    val days = filters.days
    val listed = remember(groups, filter, source, days, day) {
        groups.clips.filter { c ->
            when (filter) {
                HistoryFilter.All -> true
                HistoryFilter.Text -> c.isText && ClipLook.of(c) !is ClipLook.Link
                HistoryFilter.Links -> c.isText && ClipLook.of(c) is ClipLook.Link
                HistoryFilter.Images -> c.isImage
                HistoryFilter.Pinned -> c.pinned
            } && filters.shows(c, day)
        }
    }
    // Section titles depend on the language: key on the resolved strings / locale so they follow a change.
    val pinnedTitle = stringResource(R.string.section_pinned)
    val locale = LocalConfiguration.current.locales[0]
    val imageWord = stringResource(R.string.image_title)
    val search = remember(listed, revealed, snapshot.members, locale) {
        HistorySearch(listed) { c -> c.searchFields(nameOf(c), if (c.isSensitive && c.id !in revealed) sensitiveTitle(c, resources) else null, imageWord) }
    }
    val searched = query.trim()
    // What was found stays until the next search is through. Null: nothing was looked for since the history came on the screen.
    val found by produceState<Found?>(null, search, searched) { value = if (searched.isEmpty()) Found.NOTHING else search.find(searched) }
    val isRestoring = searched.isNotEmpty() && found == null
    val hits = found?.hits?.takeIf { searched.isNotEmpty() && found !== Found.NOTHING }
    val visible = remember(listed, hits) { if (hits == null) listed else listed.associateBy { it.id }.let { rows -> hits.keys.mapNotNull(rows::get) } }
    // Another search begins with its best result, and the history after it with the newest item. When the user comes back from the
    // large view, the list is where it was.
    var searchOnTop by rememberSaveable { mutableStateOf("") }
    SideEffect {
        val shown = if (hits != null) found?.query.orEmpty() else ""
        if (!isRestoring && shown != searchOnTop) {
            searchOnTop = shown
            listState.requestScrollToItem(0)
        }
    }
    val sources = remember(groups, snapshot.members, snapshot.deviceId, locale) {
        groups.clips.distinctBy { it.src }.map { Source(it.src, nameOf(it), platformOf(it)) }
            .sortedWith(compareBy<Source> { it.id != snapshot.deviceId }.thenBy(Collator.getInstance(locale)) { it.name })
    }
    val calendar = remember(groups) { groups.clips.mapTo(HashSet()) { Format.dayKey(it.orderingTs) } }
    val folders = remember(groups, locale) { folderNames(groups.clips, locale) }
    val sections = remember(visible, hits != null, filter, day, pinnedTitle, locale, settings.closedFolders) {
        val out = ArrayList<HistorySection>()
        // The best results come first, whatever their day and their folder (DESIGN §10.2).
        if (hits != null) {
            if (visible.isNotEmpty()) out.add(HistorySection("found", null, visible))
            return@remember out
        }
        val pinnedOnTop = filter == HistoryFilter.All
        if (pinnedOnTop || filter == HistoryFilter.Pinned) {
            val pinned = visible.filter { it.pinned }
            // Items without a folder come first (DESIGN §9.5).
            if (pinned.isNotEmpty()) out.add(HistorySection("pinned", pinnedTitle.takeIf { pinnedOnTop }, pinned.filter { it.folder.isEmpty() }))
            for (name in folderNames(pinned, locale)) {
                out.add(HistorySection("folder-$name", name, pinned.filter { it.folder == name }, folder = name, closed = name in settings.closedFolders))
            }
        }
        val rest = when {
            pinnedOnTop -> visible.filter { !it.pinned }
            filter == HistoryFilter.Pinned -> emptyList()
            else -> visible
        }
        val byDay = LinkedHashMap<java.time.LocalDate, MutableList<Clip>>()
        for (c in rest) byDay.getOrPut(Format.dayKey(c.orderingTs)) { ArrayList() }.add(c)
        for ((d, clips) in byDay) out.add(HistorySection(d.toString(), Format.dayTitle(context, clips.first().orderingTs, now), clips))
        out
    }
    // Codes and masked items cannot be selected (DESIGN §8.2). A row stays selected when a newer copy takes its place.
    fun selectable(c: Clip) = !c.isCode && (!c.isSensitive || c.id in revealed)
    val chosen = if (selection.isEmpty()) emptyList() else selection.mapNotNull { groups.rowOf(it) }.distinctBy { it.id }.filter(::selectable)
    val selecting = chosen.isNotEmpty()
    BackHandler(enabled = selecting) { selection = emptyList() }
    val scrolled by remember { derivedStateOf { listState.canScrollBackward } }
    val barColor by animateColorAsState(
        if (scrolled) MaterialTheme.colorScheme.surfaceContainer else MaterialTheme.colorScheme.surface,
        label = "bar",
    )
    val fabExpanded by remember { derivedStateOf { listState.firstVisibleItemIndex == 0 } }
    val sendLabel = stringResource(R.string.send_clipboard)
    // A new card on top of the list sits above the viewport while the list keeps its first item: bring it in.
    LaunchedEffect(incoming?.id, replaced, settings.paused) {
        if (hits == null && (incoming != null || replaced != null || settings.paused) && listState.firstVisibleItemIndex <= 1) listState.animateScrollToItem(0)
    }

    Scaffold(
        topBar = {
            Column(Modifier.background(barColor)) {
                if (selecting) SelectionBar(
                    count = chosen.size,
                    canCopy = chosen.any { it.isText },
                    onCopy = { onCopyTogether(chosen); selection = emptyList() },
                    folders = {
                        // Codes and sensitive text stay unpinned (PROTOCOL §12.4), and so without a folder.
                        val pinnable = chosen.filter { it.pinnable }
                        fun move(name: String) {
                            onMoveToFolder(pinnable.flatMap { groups.idsOf(it) }.toSet(), name)
                            selection = emptyList()
                        }
                        if (pinnable.isEmpty()) emptyList()
                        else folderChoices(folders, pinnable.map { if (it.pinned) it.folder else null }.distinct().singleOrNull(), ::move) { naming = FolderNaming("", ::move) }
                    },
                    onDelete = {
                        onDelete(chosen.flatMap { groups.idsOf(it) }.toSet(), chosen.size)
                        selection = emptyList()
                    },
                    onCancel = { selection = emptyList() },
                ) else if (isTight) Spacer(Modifier.statusBarsPadding()) else TopAppBar(
                    title = {
                        // Next to a long status or with large letters there is no room for the name: then only the logo shows.
                        FlowRow(maxLines = 1, itemVerticalAlignment = Alignment.CenterVertically) {
                            LogoTile(30.dp)
                            Text(stringResource(R.string.app_name), Modifier.padding(start = 12.dp), softWrap = false, maxLines = 1)
                        }
                    },
                    actions = {
                        DeviceStatusChip(snapshot, settings.paused, onOpenDevices, onAddDevice)
                        IconButton(onClick = onOpenTransfers) {
                            val waiting = snapshot.fileTransfers.any { it.status == "offered" }
                            Sym(if (waiting) R.drawable.ic_download else R.drawable.ic_sync, stringResource(R.string.file_transfers),
                                tint = if (waiting) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.onSurface)
                        }
                        IconButton(onClick = onOpenSettings) {
                            Sym(R.drawable.ic_settings, stringResource(R.string.settings))
                        }
                    },
                    colors = TopAppBarDefaults.topAppBarColors(containerColor = Color.Transparent, scrolledContainerColor = Color.Transparent),
                )
                SearchField(query, { query = it }, keyboard, list) {
                    FilterButton(sources, source, days, calendar, onSource = { filters.source = it }, onDays = { filters.days = it })
                }
                if (filters.areOn && !isTight) {
                    FilterChips(sources.firstOrNull { it.id == source?.id } ?: source, days, { filters.source = it }, { filters.days = it }, Modifier.padding(start = 16.dp, end = 16.dp, top = 4.dp))
                }
                Spacer(Modifier.height(8.dp))
                if (!isTight) LazyRow(
                    contentPadding = PaddingValues(horizontal = 16.dp),
                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                ) {
                    items(HistoryFilter.entries) { f ->
                        FilterChip(
                            selected = f == filter,
                            onClick = { filter = f },
                            label = { Text(stringResource(f.label)) },
                            leadingIcon = if (f == filter) {
                                { Sym(R.drawable.ic_check, null, Modifier.size(18.dp)) }
                            } else {
                                null
                            },
                        )
                    }
                }
                Spacer(Modifier.height(4.dp))
            }
        },
        floatingActionButton = {
            // The results get the room of everything that is none (DESIGN §10.2).
            if (!selecting && !keyboard && searched.isEmpty()) ExtendedFloatingActionButton(
                onClick = onSendClipboard,
                expanded = fabExpanded,
                icon = { Sym(R.drawable.ic_content_paste_go, null) },
                text = { Text(sendLabel) },
                // The collapsible FAB hides its label from accessibility; give the button its name explicitly.
                modifier = Modifier.semantics { contentDescription = sendLabel },
            )
        },
        // Nobody would see behind the keyboard that a deletion can be undone.
        snackbarHost = { SnackbarHost(snackbarHost, Modifier.consumeWindowInsets(WindowInsets.navigationBars).imePadding()) },
    ) { padding ->
        Box(
            Modifier
                .fillMaxSize()
                // Text, images and files dropped here are sent like a new copy (DESIGN §7.1); not Nearclip's own drags.
                .dragAndDropTarget(shouldStartDragAndDrop = { it.toAndroidDragEvent().localState !== NearclipDrag }, target = dropTarget),
        ) {
        if (!isRestoring) LazyColumn(
            state = listState,
            contentPadding = PaddingValues(top = padding.calculateTopPadding() + 4.dp, bottom = padding.calculateBottomPadding() + 96.dp),
            modifier = Modifier
                .fillMaxSize()
                .focusRequester(list)
                // The last row can be scrolled out from under the keyboard.
                .consumeWindowInsets(padding)
                .imePadding()
                .then(if (locked) Modifier.clearAndSetSemantics {} else Modifier),
        ) {
            if (hits == null) {
                if (settings.paused) item("paused") { PausedBanner(Format.paused(context, settings), endsByItself = settings.pausedUntil > 0, onResume, Modifier.animateItem()) }
                if (replaced != null && snapshot.history.any { it.id == replaced.earlier }) {
                    item("replaced") { ReplacedBanner(replaced.by, onUndoReplaced, Modifier.animateItem()) }
                }
                if (snapshot.otherMembers.isEmpty()) item("no-devices") { NoDevicesCard(onAddDevice, Modifier.animateItem()) }
                if (incoming != null) item("incoming") {
                    IncomingCard(
                        incoming, incomingName,
                        Modifier
                            .animateItem()
                            .padding(horizontal = 16.dp, vertical = 4.dp),
                    )
                }
            }
            if (filter == HistoryFilter.Pinned && hits == null) {
                item("new-snippet") {
                    FilledTonalButton(
                        onClick = { editor = SnippetEdit(null) },
                        modifier = Modifier
                            .animateItem()
                            .padding(horizontal = 16.dp, vertical = 8.dp),
                    ) {
                        Sym(R.drawable.ic_add, null, Modifier.size(18.dp))
                        Spacer(Modifier.width(8.dp))
                        Text(stringResource(R.string.new_snippet))
                    }
                }
            }
            if (sections.isEmpty()) {
                item("empty") {
                    when {
                        filters.areOn -> EmptyState(R.drawable.ic_filter_list, stringResource(R.string.empty_search_title), null) {
                            FilledTonalButton(onClick = filters::clear) { Text(stringResource(R.string.filter_clear)) }
                        }
                        hits != null -> EmptyState(R.drawable.ic_search, stringResource(R.string.empty_search_title), stringResource(R.string.empty_search_body))
                        filter == HistoryFilter.Pinned -> EmptyState(R.drawable.ic_push_pin, stringResource(R.string.empty_pinned_title), stringResource(R.string.empty_pinned_body))
                        filter != HistoryFilter.All -> EmptyState(R.drawable.ic_history, stringResource(R.string.empty_filter_title), stringResource(R.string.empty_body))
                        else -> EmptyState(R.drawable.ic_content_paste, stringResource(R.string.empty_title), stringResource(R.string.empty_body))
                    }
                }
            }
            for (section in sections) {
                if (section.title != null) item(key = "h-" + section.key) {
                    if (section.folder != null) {
                        FolderHeader(
                            section.title, section.clips.size, section.closed,
                            onToggle = { onFoldFolder(section.folder, !section.closed) },
                            onRename = { naming = FolderNaming(section.folder) { onRenameFolder(section.folder, it) } },
                            onDelete = { onDeleteFolder(section.folder) },
                            modifier = Modifier.animateItem(),
                        )
                    } else if (section.key == "pinned") {
                        // Pinned items and snippets (DESIGN §7.1): "New snippet" next to the section title.
                        Row(Modifier.animateItem().fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                            SectionHeader(section.title, color = MaterialTheme.colorScheme.onSurfaceVariant)
                            Box(Modifier.weight(1f).padding(top = 10.dp, end = 8.dp), contentAlignment = Alignment.CenterEnd) {
                                TextButton(onClick = { editor = SnippetEdit(null) }) {
                                    Sym(R.drawable.ic_add, null, Modifier.size(18.dp))
                                    Spacer(Modifier.width(6.dp))
                                    Text(stringResource(R.string.new_snippet))
                                }
                            }
                        }
                    } else {
                        SectionHeader(section.title, Modifier.animateItem(), color = MaterialTheme.colorScheme.onSurfaceVariant)
                    }
                }
                if (!section.closed) items(section.clips, key = { it.id }) { clip ->
                    val isRevealed = clip.id in revealed
                    val maskedLabel = if (clip.isSensitive && !isRevealed) sensitiveTitle(clip) else null
                    val scannable = !clip.isSensitive && !clip.isCode && clip.isText && clip.text.orEmpty().let { it.isNotBlank() && it.length <= MAX_QR_BYTES && it.toByteArray().size <= MAX_QR_BYTES }
                    val qrCode = clip.sha?.let { qrCodes[it] }?.ifEmpty { null }
                    fun move(name: String) = onMoveToFolder(groups.idsOf(clip), name)
                    ClipRow(
                        clip = clip,
                        receipts = groups.receiptsOf(clip).mapNotNull { sent ->
                            val peer = sent.recipients?.singleOrNull() ?: return@mapNotNull null
                            val name = snapshot.members.firstOrNull { it.id == peer }?.name ?: stringResource(R.string.unknown_device)
                            val label = stringResource(when {
                                sent.delivered -> R.string.clip_received_by
                                // The recipient said why it did not take it (PROTOCOL §12.3).
                                sent.refused == "policy" -> R.string.clip_refused_policy
                                sent.refused == "images" -> R.string.clip_refused_images
                                sent.refused != null -> R.string.clip_refused_other
                                peer in snapshot.online && peer !in snapshot.clipReceiptPeers -> R.string.clip_receipt_unavailable
                                else -> R.string.clip_waiting_for
                            }, name)
                            val retry = if (!sent.delivered && !settings.paused && peer in snapshot.clipReceiptPeers) {
                                stringResource(R.string.clip_retry_to, name)
                            } else null
                            ClipReceiptRow(label, retry, sent.id, sent.delivered, refused = !sent.delivered && sent.refused != null)
                        },
                        sourceName = nameOf(clip),
                        sourcePlatform = platformOf(clip),
                        now = now,
                        imageFile = if (clip.isImage) blobFile(clip) else null,
                        actions = ItemActions(
                            copy = { onCopy(clip) },
                            viewLarge = { onViewLarge(clip) },
                            copyPlain = { onCopyPlain(clip) },
                            copyMade = { onCopyMade(clip, it) },
                            perform = { onPerform(it, clip) },
                            openLink = onOpenLink,
                            openTargets = snapshot.otherMembers.filter { it.id in snapshot.openPeers },
                            openOn = { url, device -> onOpenOn(url, device.id) },
                            retry = onRetryClip,
                            togglePin = { onSetPinned(groups.idsOf(clip), !clip.pinned) },
                            share = { onShare(filled(clip)) },
                            saveImage = { onSaveImage(clip) },
                            delete = { onDelete(groups.idsOf(clip), 1) },
                            toggleReveal = { revealed = if (isRevealed) revealed - clip.id else revealed + clip.id },
                            edit = if (clip.snippet && clip.isText) { { editor = SnippetEdit(clip) } } else null,
                            copyText = if (clip.isImage) { { copyText(clip) } } else null,
                            qrCode = qrCode,
                            copyQrCode = { if (qrCode != null && onCopyMade(clip, qrCode)) scope.launch { report(clip, qrCopied) } },
                            showQr = if (scannable) { { qr = filled(clip).text } } else null,
                            sendToDevice = if (snapshot.otherMembers.isNotEmpty() && !clip.isCode) { { onSendToDevice(clip) } } else null,
                            folders = if (clip.pinned) folderChoices(folders, clip.folder, ::move) { naming = FolderNaming("", ::move) } else emptyList(),
                            keywords = { tagging = clip.id },
                            // The keyboard of a search would cover half of the list.
                            select = if (selectable(clip)) { { focus.clearFocus(); selection = listOf(clip.id) } } else null,
                        ),
                        revealed = isRevealed,
                        status = statuses[clip.id],
                        hit = hits?.get(clip.id),
                        folder = clip.folder.takeIf { it.isNotEmpty() && clip.pinned && hits != null },
                        pagePicture = groups.pictured(clip)?.let { PagePicture.of(it, linkPicture) },
                        selecting = selecting,
                        selected = selecting && chosen.any { it.id == clip.id },
                        onSelect = if (selectable(clip)) { { on ->
                            selection = chosen.map { it.id }.filter { it != clip.id } + (if (on) listOf(clip.id) else emptyList())
                        } } else null,
                        onDragStart = { dragOut(clip, maskedLabel ?: ClipLook.of(clip).let { if (it is ClipLook.Text) it.preview else Format.legible(clip.text.orEmpty()) }) },
                        locked = locked,
                        modifier = Modifier
                            .animateItem()
                            .padding(horizontal = 16.dp, vertical = 4.dp),
                    )
                }
            }
        }
        if (dropActive) DropOverlay(dropOver, Modifier.padding(top = padding.calculateTopPadding()))
        }
    }
    editor?.let { edit ->
        if (!locked) SnippetEditor(
            edit.row, folders,
            onSave = { text, folder, keywords ->
                editor = null
                // Another folder or other keywords alone make no new snippet.
                if (edit.row != null && edit.row.text == text) {
                    if (folder != edit.row.folder) onMoveToFolder(groups.idsOf(edit.row), folder)
                    if (keywords != edit.row.keywords) onSetKeywords(groups.idsOf(edit.row), keywords)
                } else {
                    onSaveSnippet(text, edit.row?.id, folder, keywords)
                }
            },
            onDismiss = { editor = null },
        )
    }
    tagging?.let(groups::rowOf)?.let { row ->
        if (!locked) KeywordsDialog(row, onChange = { onSetKeywords(groups.idsOf(row), it) }, onDismiss = { tagging = null })
    }
    qr?.let { text -> if (!locked) QrSheet(text, onDismiss = { qr = null }) }
    naming?.let { FolderNameDialog(it.initial, onName = { name -> naming = null; it.onName(name) }, onDismiss = { naming = null }) }
}

/** Takes the place of the top bar while items are selected (DESIGN §8.2). With the space under it, it is as high as that one. */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun SelectionBar(count: Int, canCopy: Boolean, onCopy: () -> Unit, folders: @Composable () -> List<MenuEntry>, onDelete: () -> Unit, onCancel: () -> Unit) {
    var moving by remember { mutableStateOf(false) }
    TopAppBar(
        // TalkBack says the new number after every tap.
        title = { Text(stringResource(R.string.selected_count, count.toString()), Modifier.semantics { liveRegion = LiveRegionMode.Polite }) },
        navigationIcon = { IconButton(onClick = onCancel) { Sym(R.drawable.ic_close, stringResource(R.string.cancel)) } },
        actions = {
            // With images only there is nothing to put together.
            IconButton(onClick = onCopy, enabled = canCopy) { Sym(R.drawable.ic_content_copy, stringResource(R.string.copy_together)) }
            Box {
                val choices = folders()
                IconButton(onClick = { moving = true }, enabled = choices.isNotEmpty()) { Sym(R.drawable.ic_drive_file_move, stringResource(R.string.folder_move)) }
                ClipMenu(choices, expanded = moving, onDismiss = { moving = false })
            }
            IconButton(onClick = onDelete) { Sym(R.drawable.ic_delete, stringResource(R.string.action_delete)) }
        },
        expandedHeight = TopAppBarDefaults.TopAppBarExpandedHeight - 8.dp,
        colors = TopAppBarDefaults.topAppBarColors(containerColor = MaterialTheme.colorScheme.secondaryContainer),
    )
    Spacer(Modifier.height(8.dp))
}

/** "Drop to send to your devices" over the history while something is dragged over Nearclip. */
@Composable
private fun DropOverlay(over: Boolean, modifier: Modifier = Modifier) {
    Box(
        modifier
            .fillMaxSize()
            .padding(12.dp),
        contentAlignment = Alignment.Center,
    ) {
        Surface(
            shape = RoundedCornerShape(28.dp),
            color = MaterialTheme.colorScheme.primaryContainer.copy(alpha = if (over) 0.96f else 0.88f),
            contentColor = MaterialTheme.colorScheme.onPrimaryContainer,
            border = BorderStroke(if (over) 3.dp else 2.dp, MaterialTheme.colorScheme.primary),
            modifier = Modifier.fillMaxSize(),
        ) {
            Column(Modifier.fillMaxSize(), horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.Center) {
                Sym(R.drawable.ic_send, null, Modifier.size(40.dp))
                Spacer(Modifier.height(16.dp))
                Text(stringResource(R.string.drop_to_send), style = MaterialTheme.typography.titleMedium)
            }
        }
    }
}

/** The search field, with [filter] at its end. It lets go of the focus when the [keyboard] goes away. */
@Composable
private fun SearchField(query: String, onChange: (String) -> Unit, keyboard: Boolean, results: FocusRequester, filter: @Composable () -> Unit) {
    val focus = LocalFocusManager.current
    var isFocused by remember { mutableStateOf(false) }
    // With a hardware keyboard the first result gets it, or what is below. Android would look for something at the top, and on a wide screen
    // that is the field again.
    fun leave() { if (!results.requestFocus() && !focus.moveFocus(FocusDirection.Down)) focus.clearFocus() }
    // Older versions of Android bring the keyboard back otherwise whenever a menu or a dialog closes.
    LaunchedEffect(keyboard) { if (!keyboard && isFocused) leave() }
    val label = stringResource(R.string.search_hint)
    Surface(
        shape = CircleShape,
        color = MaterialTheme.colorScheme.surfaceContainerHigh,
        modifier = Modifier
            .fillMaxWidth()
            .padding(horizontal = 16.dp)
            .height(52.dp),
    ) {
        Row(Modifier.padding(start = 16.dp, end = 4.dp), verticalAlignment = Alignment.CenterVertically) {
            Sym(R.drawable.ic_search, null, tint = MaterialTheme.colorScheme.onSurfaceVariant)
            Spacer(Modifier.width(12.dp))
            Box(Modifier.weight(1f), contentAlignment = Alignment.CenterStart) {
                if (query.isEmpty()) {
                    Text(label, style = MaterialTheme.typography.bodyLarge, color = MaterialTheme.colorScheme.onSurfaceVariant, maxLines = 1, overflow = TextOverflow.Ellipsis)
                }
                BasicTextField(
                    value = query,
                    onValueChange = onChange,
                    singleLine = true,
                    textStyle = MaterialTheme.typography.bodyLarge.copy(color = MaterialTheme.colorScheme.onSurface),
                    cursorBrush = SolidColor(MaterialTheme.colorScheme.primary),
                    keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search),
                    keyboardActions = KeyboardActions(onSearch = { leave() }),
                    modifier = Modifier
                        .fillMaxWidth()
                        .onFocusChanged { isFocused = it.isFocused }
                        .semantics { contentDescription = label },
                )
            }
            if (query.isNotEmpty()) {
                IconButton(onClick = { onChange("") }) {
                    Sym(R.drawable.ic_close, stringResource(R.string.clear_search))
                }
            }
            filter()
        }
    }
}

@Composable
private fun DeviceStatusChip(snapshot: EngineSnapshot, paused: Boolean, onOpenDevices: () -> Unit, onAddDevice: () -> Unit) {
    val others = snapshot.otherMembers
    val online = others.filter { it.id in snapshot.online }
    val text = when {
        paused -> stringResource(R.string.status_paused)
        others.isEmpty() -> stringResource(R.string.add_device)
        online.isEmpty() -> stringResource(R.string.status_not_connected)
        else -> pluralStringResource(R.plurals.devices_connected_short, online.size, online.size)
    }
    Surface(
        onClick = if (others.isEmpty() && !paused) onAddDevice else onOpenDevices,
        shape = CircleShape,
        color = MaterialTheme.colorScheme.surfaceContainerHigh,
        modifier = Modifier.padding(end = 4.dp),
    ) {
        Row(Modifier.padding(start = 8.dp, end = 12.dp, top = 6.dp, bottom = 6.dp), verticalAlignment = Alignment.CenterVertically) {
            when {
                paused -> Sym(R.drawable.ic_pause, null, Modifier.size(18.dp), tint = MaterialTheme.colorScheme.onSurfaceVariant)
                others.isEmpty() -> Sym(R.drawable.ic_add, null, Modifier.size(18.dp), tint = MaterialTheme.colorScheme.primary)
                else -> {
                    AvatarStack((online.ifEmpty { others }).map { it.platform })
                }
            }
            Spacer(Modifier.width(8.dp))
            if (!paused && online.isNotEmpty()) {
                StatusDot(true, size = 8.dp, ring = MaterialTheme.colorScheme.surfaceContainerHigh)
                Spacer(Modifier.width(6.dp))
            }
            Text(text, style = MaterialTheme.typography.labelLarge, maxLines = 1, overflow = TextOverflow.Ellipsis)
        }
    }
}

@Composable
private fun PausedBanner(title: String, endsByItself: Boolean, onResume: () -> Unit, modifier: Modifier = Modifier) {
    Surface(
        color = MaterialTheme.colorScheme.tertiaryContainer,
        contentColor = MaterialTheme.colorScheme.onTertiaryContainer,
        shape = RoundedCornerShape(24.dp),
        modifier = modifier.padding(horizontal = 16.dp, vertical = 8.dp),
    ) {
        Row(Modifier.padding(start = 20.dp, top = 12.dp, bottom = 12.dp, end = 8.dp), verticalAlignment = Alignment.CenterVertically) {
            Sym(R.drawable.ic_pause, null)
            Spacer(Modifier.width(16.dp))
            Column(Modifier.weight(1f)) {
                Text(title, style = MaterialTheme.typography.titleSmall)
                Text(stringResource(if (endsByItself) R.string.notification_paused_text else R.string.paused_banner_body), style = MaterialTheme.typography.bodySmall)
            }
            TextButton(onClick = onResume) { Text(stringResource(R.string.resume)) }
        }
    }
}

/** "MacBook Pro replaced your clipboard · Undo", for two minutes (DESIGN §8.3). */
@Composable
private fun ReplacedBanner(device: String, onUndo: () -> Unit, modifier: Modifier = Modifier) {
    Surface(
        color = MaterialTheme.colorScheme.secondaryContainer,
        contentColor = MaterialTheme.colorScheme.onSecondaryContainer,
        shape = RoundedCornerShape(24.dp),
        modifier = modifier.padding(horizontal = 16.dp, vertical = 8.dp),
    ) {
        Row(Modifier.padding(start = 20.dp, top = 6.dp, bottom = 6.dp, end = 8.dp), verticalAlignment = Alignment.CenterVertically) {
            Sym(R.drawable.ic_content_paste, null)
            Spacer(Modifier.width(16.dp))
            Text(stringResource(R.string.clipboard_replaced, device), Modifier.weight(1f), style = MaterialTheme.typography.titleSmall.copy(hyphens = Hyphens.Auto))
            TextButton(onClick = onUndo) { Text(stringResource(R.string.clipboard_undo)) }
        }
    }
}

@Composable
private fun NoDevicesCard(onAddDevice: () -> Unit, modifier: Modifier = Modifier) {
    Surface(
        color = MaterialTheme.colorScheme.primaryContainer,
        contentColor = MaterialTheme.colorScheme.onPrimaryContainer,
        shape = RoundedCornerShape(28.dp),
        modifier = modifier
            .fillMaxWidth()
            .padding(horizontal = 16.dp, vertical = 8.dp),
    ) {
        Column(Modifier.padding(24.dp)) {
            Sym(R.drawable.ic_devices, null, Modifier.size(28.dp))
            Spacer(Modifier.height(14.dp))
            Text(stringResource(R.string.no_devices_title), style = MaterialTheme.typography.titleLarge)
            Spacer(Modifier.height(6.dp))
            Text(stringResource(R.string.no_devices_body), style = MaterialTheme.typography.bodyMedium)
            Spacer(Modifier.height(18.dp))
            Button(onClick = onAddDevice) {
                Sym(R.drawable.ic_add, null, Modifier.size(18.dp))
                Spacer(Modifier.width(8.dp))
                Text(stringResource(R.string.add_device))
            }
        }
    }
}

/**
 * A large image on its way from another device (PROTOCOL §6.6): where the clip will appear, with its progress. The clip
 * row takes its place when the image is in.
 */
@Composable
private fun IncomingCard(t: IncomingTransfer, name: String, modifier: Modifier = Modifier) {
    val context = LocalContext.current
    val title = stringResource(R.string.receiving_image_from, name)
    val detail = Notifications.progressText(context, t)
    Surface(
        shape = RoundedCornerShape(20.dp),
        color = MaterialTheme.colorScheme.surfaceContainerLow,
        modifier = modifier
            .fillMaxWidth()
            .semantics(mergeDescendants = true) { contentDescription = "$title, $detail" },
    ) {
        Row(Modifier.padding(12.dp), verticalAlignment = Alignment.CenterVertically) {
            Box(
                Modifier
                    .size(48.dp)
                    .clip(RoundedCornerShape(12.dp))
                    .background(MaterialTheme.colorScheme.surfaceContainerHighest),
                contentAlignment = Alignment.Center,
            ) {
                Sym(R.drawable.ic_image, null, tint = MaterialTheme.colorScheme.onSurfaceVariant)
            }
            Spacer(Modifier.width(14.dp))
            Column(Modifier.weight(1f)) {
                Text(title, style = MaterialTheme.typography.titleSmall, maxLines = 1, overflow = TextOverflow.Ellipsis)
                Spacer(Modifier.height(10.dp))
                val fraction = t.fraction
                if (fraction == null) {
                    LinearProgressIndicator(Modifier.fillMaxWidth())
                } else {
                    val shown by animateFloatAsState(fraction, label = "progress")
                    LinearProgressIndicator(progress = { shown }, modifier = Modifier.fillMaxWidth())
                }
                Spacer(Modifier.height(6.dp))
                Text(detail, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
            }
        }
    }
}
