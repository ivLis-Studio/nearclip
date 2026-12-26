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
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.CircularProgressIndicator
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
import androidx.compose.runtime.saveable.listSaver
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
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.repeatOnLifecycle
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import studio.ivlis.nearclip.R
import studio.ivlis.nearclip.core.engine.EngineSnapshot
import studio.ivlis.nearclip.core.engine.IncomingTransfer
import studio.ivlis.nearclip.core.model.BankAccount
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.model.TextAction
import studio.ivlis.nearclip.runtime.AppSettings
import studio.ivlis.nearclip.runtime.ImageTools
import studio.ivlis.nearclip.runtime.Notifications
import studio.ivlis.nearclip.runtime.Replaced
import studio.ivlis.nearclip.ui.ClipLook
import studio.ivlis.nearclip.ui.Format
import studio.ivlis.nearclip.ui.NetworkCard
import studio.ivlis.nearclip.ui.PayApp
import studio.ivlis.nearclip.ui.components.AvatarStack
import studio.ivlis.nearclip.ui.components.EmptyState
import studio.ivlis.nearclip.ui.components.Form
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

/** What was found before the history was shown around one of the items (DESIGN §11.7), and where the list was. */
private class Before(val query: String, val filter: HistoryFilter, val chosen: List<String>, val index: Int, val offset: Int) {
    companion object {
        val Saver = listSaver<Before?, String>(
            save = { b -> if (b == null) emptyList() else listOf(b.query, b.filter.name, b.index.toString(), b.offset.toString()) + b.chosen },
            restore = { saved -> Before(saved[0], HistoryFilter.valueOf(saved[1]), saved.drop(4), saved[2].toInt(), saved[3].toInt()) },
        )
    }
}

/** Where a list begins, if not at its top. */
private sealed interface Place {
    /** This item stands in the middle and is lit up for a moment. */
    class Item(val id: String) : Place
    class At(val index: Int, val offset: Int) : Place
}

/** What stands above the list as long as nothing is looked for. */
private enum class Card { NETWORK, PAUSED, EARLIER, REPLACED, NO_DEVICES, INCOMING, NEW_SNIPPET }

/** The snippet editor: a new snippet, or the row of the snippet to edit. */
private class SnippetEdit(val row: Clip?)

/** Asks for the name of a folder, now [initial]. */
private class FolderNaming(val initial: String, val onName: (String) -> Unit)

/** The time, as long as somebody looks at it: a page that was left open does not count on behind other apps. */
@Composable
fun rememberNow(periodMs: Long = 30_000): Long {
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    val now by produceState(System.currentTimeMillis(), lifecycle) {
        lifecycle.repeatOnLifecycle(Lifecycle.State.STARTED) {
            while (true) {
                value = System.currentTimeMillis()
                delay(periodMs)
            }
        }
    }
    return now
}

@OptIn(ExperimentalMaterial3Api::class, ExperimentalLayoutApi::class)
@Composable
fun HomeScreen(
    snapshot: EngineSnapshot,
    settings: AppSettings,
    /** The history without what was deleted a moment ago (DESIGN §9.9). Null while it is being read. */
    groups: ClipGroups?,
    /** Makes the lists in the background (DESIGN §11.2). */
    finder: HistoryFinder,
    /** By kind, device and date (DESIGN §9.4, §11.5). */
    filters: HistoryFilters,
    snackbarHost: SnackbarHostState,
    nameOf: (Clip) -> String,
    platformOf: (Clip) -> String,
    /** An image, without a copy of it on the disk. Any thread. */
    image: (Clip) -> ByteArray?,
    /** The file of an image, for other apps. */
    blobFile: (Clip) -> File,
    /** The text of an item as HTML, or null without one. */
    html: (Clip) -> String?,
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
    /** Every clip id behind the row (DESIGN §11.11). */
    onTakeBack: (Set<String>) -> Unit,
    onShare: (Clip) -> Unit,
    onOpenLink: (String) -> Unit,
    onSaveImage: (Clip) -> Unit,
    onViewLarge: (Clip) -> Unit,
    incoming: IncomingTransfer? = null,
    incomingName: String = "",
    /** The permission to reach devices on the same network (DESIGN §12.7). */
    mayUseNetwork: Boolean = true,
    onAllowNetwork: () -> Unit = {},
    /** The history of the others from before this device was added (DESIGN §11.3). */
    earlier: EarlierHistory = EarlierHistory(),
    onGetHistory: () -> Unit = {},
    onCloseHistoryOffer: () -> Unit = {},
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
    /** Sends money to an account in the text of an item (DESIGN §12.6). */
    onPay: (PayApp, BankAccount, Clip) -> Unit = { _, _, _ -> },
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
    /** Opens the rule that fills a folder, or a new one for it (DESIGN §11.4). */
    onFillFolder: (String) -> Unit = {},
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
    val results = remember { FocusRequester() }
    var query by rememberSaveable { mutableStateOf("") }
    var filter by rememberSaveable { mutableStateOf(HistoryFilter.All) }
    /** While the whole history shows around an item that was found (DESIGN §11.7). */
    var before by rememberSaveable(stateSaver = Before.Saver) { mutableStateOf<Before?>(null) }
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
            else -> html(clip).let { if (it != null) ClipData.newHtmlText(appName, clip.text.orEmpty(), it) else ClipData.newPlainText(appName, clip.text.orEmpty()) }
        }
        val thumb = if (clip.isImage) runCatching { ImageTools.thumbnail(clip.id, 320) { image(clip) } }.getOrNull() else null
        return view.startClipDrag(data, label, thumb)
    }

    val day = Format.dayKey(now)
    val locale = LocalConfiguration.current.locales[0]
    val question = Question(filter, filters.source?.id, filters.days, filters.kind, query.trim(), isAround = before != null)
    // Titles and names depend on the language, too.
    val look = remember(snapshot.members, snapshot.deviceId, revealed, settings.closedFolders, day, locale) { Look(context, day, settings.closedFolders, revealed, nameOf) }
    // What is shown stays until the next list is made. When the user comes back from another screen, the last one is there at once.
    var list by remember { mutableStateOf(finder.last?.takeIf { it.question == question }) }
    LaunchedEffect(groups, question, look) { if (groups != null) finder.lists(groups, question, look).collect { list = it } }
    val shown = list
    val contents = shown?.contents ?: Contents()
    val isSearching = question.query.isNotEmpty()

    /** Where the next list begins. */
    var place by remember { mutableStateOf<Place?>(null) }
    var lit by remember { mutableStateOf<String?>(null) }
    // Another list begins at its top. The one from before the user was on another screen is where it was.
    var listedFor by rememberSaveable { mutableStateOf("") }
    /** The one that was on the screen until now. */
    val listed = remember { arrayOfNulls<HistoryList>(1) }
    SideEffect {
        val isNew = listed[0] !== shown
        listed[0] = shown
        val asked = shown?.question?.toString()
        if (asked == null) return@SideEffect
        if (asked == listedFor) {
            // At its top it stays there, whatever comes in above the first line: the first copy of a new day, or the first pinned item.
            val isAtTop = listState.firstVisibleItemIndex == 0 && listState.firstVisibleItemScrollOffset == 0
            if (isNew && isAtTop && !listState.isScrollInProgress) listState.requestScrollToItem(0)
            return@SideEffect
        }
        listedFor = asked
        when (val to = place) {
            null -> listState.requestScrollToItem(0)
            is Place.At -> listState.requestScrollToItem(to.index, to.offset)
            is Place.Item -> {
                val window = listState.layoutInfo.run { viewportEndOffset - afterContentPadding }
                listState.requestScrollToItem(shown.placeOf(to.id).coerceAtLeast(0), -window * 2 / 5)
                lit = shown.groups.rowOf(to.id)?.id
            }
        }
        place = null
    }
    LaunchedEffect(lit) {
        if (lit != null) {
            delay(1_800)
            lit = null
        }
    }

    fun showAround(clip: Clip) {
        before = Before(query, filter, filters.chosen(), listState.firstVisibleItemIndex, listState.firstVisibleItemScrollOffset)
        place = Place.Item(clip.id)
        query = ""
        filter = HistoryFilter.All
        filters.clear()
        focus.clearFocus()
    }

    fun goBack() {
        val was = before ?: return
        before = null
        place = Place.At(was.index, was.offset)
        query = was.query
        filter = was.filter
        filters.choose(was.chosen)
    }

    val sources = remember(contents, snapshot.members, snapshot.deviceId, locale) {
        contents.devices.map { Source(it.src, nameOf(it), platformOf(it)) }
            .sortedWith(compareBy<Source> { it.id != snapshot.deviceId }.thenBy(Collator.getInstance(locale)) { it.name })
    }
    val source = filters.source?.let { chosen -> sources.firstOrNull { it.id == chosen.id } ?: chosen }
    // Codes and masked items cannot be selected (DESIGN §8.2). A row stays selected when a newer copy takes its place.
    fun selectable(c: Clip) = !c.isCode && (!c.isSensitive || c.id in revealed)
    fun idsOf(c: Clip) = shown?.groups?.idsOf(c).orEmpty()
    val chosen = if (shown == null) emptyList() else selection.mapNotNull { shown.groups.rowOf(it) }.distinctBy { it.id }.filter(::selectable)
    val selecting = chosen.isNotEmpty()
    BackHandler(enabled = before != null) { goBack() }
    BackHandler(enabled = selecting) { selection = emptyList() }
    val scrolled by remember { derivedStateOf { listState.canScrollBackward } }
    val barColor by animateColorAsState(
        if (scrolled) MaterialTheme.colorScheme.surfaceContainer else MaterialTheme.colorScheme.surface,
        label = "bar",
    )
    val fabExpanded by remember { derivedStateOf { listState.firstVisibleItemIndex == 0 } }
    val sendLabel = stringResource(R.string.send_clipboard)
    // The results get the room of everything that is none (DESIGN §10.2), and so does what was copied around an item.
    val cards = if (isSearching || before != null) emptyList() else listOfNotNull(
        Card.NETWORK.takeIf { !mayUseNetwork },
        Card.PAUSED.takeIf { settings.paused },
        Card.EARLIER.takeIf { earlier.shows },
        Card.REPLACED.takeIf { replaced != null && shown?.groups?.rowOf(replaced.earlier) != null },
        Card.NO_DEVICES.takeIf { snapshot.otherMembers.isEmpty() },
        Card.INCOMING.takeIf { incoming != null },
        Card.NEW_SNIPPET.takeIf { filter == HistoryFilter.Pinned },
    )
    // A new card on top of the list sits above the viewport while the list keeps its first item: bring it in.
    LaunchedEffect(incoming?.id, replaced, settings.paused, earlier.shows, mayUseNetwork) {
        val isNew = incoming != null || replaced != null || settings.paused || earlier.shows || !mayUseNetwork
        if (cards.isNotEmpty() && isNew && listState.firstVisibleItemIndex <= 1) listState.animateScrollToItem(0)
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
                            onMoveToFolder(pinnable.flatMap(::idsOf).toSet(), name)
                            selection = emptyList()
                        }
                        if (pinnable.isEmpty()) emptyList()
                        else folderChoices(contents.folders, pinnable.map { if (it.pinned) it.folder else null }.distinct().singleOrNull(), ::move) { naming = FolderNaming("", ::move) }
                    },
                    onDelete = {
                        onDelete(chosen.flatMap(::idsOf).toSet(), chosen.size)
                        selection = emptyList()
                    },
                    onCancel = { selection = emptyList() },
                ) else if (isTight) Spacer(Modifier.statusBarsPadding()) else TopAppBar(
                    title = {
                        // Next to a long status or with large letters there is no room for the name: then only the logo shows.
                        FlowRow(maxLines = 1, itemVerticalAlignment = Alignment.CenterVertically) {
                            LogoTile(30.dp)
                            Text(stringResource(R.string.app_name), Modifier.padding(start = 12.dp, end = 8.dp), softWrap = false, maxLines = 1)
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
                SearchField(query, { query = it; before = null }, keyboard, results) {
                    FilterButton(filters, sources, contents.days, onChange = { before = null })
                }
                if (filters.areOn && !isTight) FilterChips(filters, source, Modifier.padding(start = 16.dp, end = 16.dp, top = 4.dp))
                Spacer(Modifier.height(8.dp))
                if (!isTight) LazyRow(
                    contentPadding = PaddingValues(horizontal = 16.dp),
                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                ) {
                    items(HistoryFilter.entries) { f ->
                        FilterChip(
                            selected = f == filter,
                            onClick = { filter = f; before = null },
                            label = { Text(stringResource(f.label)) },
                            leadingIcon = if (f == filter) {
                                { Sym(R.drawable.ic_check, null, Modifier.size(18.dp)) }
                            } else {
                                null
                            },
                        )
                    }
                }
                if (before != null) FilledTonalButton(
                    onClick = ::goBack,
                    contentPadding = ButtonDefaults.ButtonWithIconContentPadding,
                    modifier = Modifier.padding(start = 16.dp, end = 16.dp, top = 4.dp),
                ) {
                    Sym(R.drawable.ic_arrow_back, null, Modifier.size(ButtonDefaults.IconSize))
                    Spacer(Modifier.width(ButtonDefaults.IconSpacing))
                    Text(stringResource(R.string.around_back))
                }
                Spacer(Modifier.height(4.dp))
            }
        },
        floatingActionButton = {
            // The results get the room of everything that is none (DESIGN §10.2).
            if (!selecting && !keyboard && !isSearching) ExtendedFloatingActionButton(
                onClick = onSendClipboard,
                expanded = fabExpanded,
                icon = { Sym(R.drawable.ic_content_paste_go, null) },
                // With large text it takes two lines and stays on the screen.
                text = { Text(sendLabel, Modifier.padding(vertical = 8.dp)) },
                // The collapsible FAB hides its label from accessibility; give the button its name explicitly.
                modifier = Modifier.padding(start = 32.dp).semantics { contentDescription = sendLabel },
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
        if (shown == null) Reading(Modifier.padding(padding)) else LazyColumn(
            state = listState,
            contentPadding = PaddingValues(top = padding.calculateTopPadding() + 4.dp, bottom = padding.calculateBottomPadding() + 96.dp),
            modifier = Modifier
                .fillMaxSize()
                .focusRequester(results)
                // The last row can be scrolled out from under the keyboard.
                .consumeWindowInsets(padding)
                .imePadding()
                .then(if (locked) Modifier.clearAndSetSemantics {} else Modifier),
        ) {
            items(cards, key = { it.name }, contentType = { it }) { card ->
                val place = Modifier.animateItem()
                when (card) {
                    Card.NETWORK -> NetworkCard(onAllowNetwork, place.padding(horizontal = 16.dp, vertical = 8.dp))
                    Card.PAUSED -> PausedBanner(Format.paused(context, settings), endsByItself = settings.pausedUntil > 0, onResume, place)
                    Card.EARLIER -> EarlierHistoryCard(earlier, onGetHistory, onCloseHistoryOffer, place)
                    Card.REPLACED -> ReplacedBanner(replaced?.by.orEmpty(), onUndoReplaced, place)
                    Card.NO_DEVICES -> NoDevicesCard(onAddDevice, place)
                    Card.INCOMING -> if (incoming != null) IncomingCard(incoming, incomingName, place.padding(horizontal = 16.dp, vertical = 4.dp))
                    Card.NEW_SNIPPET -> FilledTonalButton(onClick = { editor = SnippetEdit(null) }, modifier = place.padding(horizontal = 16.dp, vertical = 8.dp)) {
                        Sym(R.drawable.ic_add, null, Modifier.size(18.dp))
                        Spacer(Modifier.width(8.dp))
                        Text(stringResource(R.string.new_snippet))
                    }
                }
            }
            // While long texts are still looked through, or the earlier history comes in, nobody knows yet that there is nothing.
            if (shown.rows.isEmpty() && shown.isAll && earlier.progress == null) item("empty") {
                when {
                    filters.areOn -> EmptyState(R.drawable.ic_filter_list, stringResource(R.string.empty_search_title), null) {
                        FilledTonalButton(onClick = filters::clear) { Text(stringResource(R.string.filter_clear)) }
                    }
                    shown.hits != null -> EmptyState(R.drawable.ic_search, stringResource(R.string.empty_search_title), stringResource(R.string.empty_search_body))
                    filter == HistoryFilter.Pinned -> EmptyState(R.drawable.ic_push_pin, stringResource(R.string.empty_pinned_title), stringResource(R.string.empty_pinned_body))
                    filter != HistoryFilter.All -> EmptyState(R.drawable.ic_history, stringResource(R.string.empty_filter_title), stringResource(R.string.empty_body))
                    else -> EmptyState(R.drawable.ic_content_paste, stringResource(R.string.empty_title), stringResource(R.string.empty_body))
                }
            }
            if (shown.rows.isEmpty() && !shown.isAll) item("searching") { Reading(Modifier.fillParentMaxHeight(0.5f)) }
            items(shown.rows.size, key = { shown.rows[it].key }, contentType = { shown.rows[it]::class }) { index ->
                val row = shown.rows[index]
                if (row is HistoryRow.Folder) FolderHeader(
                    row.name, row.count, row.closed,
                    onToggle = { onFoldFolder(row.name, !row.closed) },
                    onRename = { naming = FolderNaming(row.name) { onRenameFolder(row.name, it) } },
                    onFill = { onFillFolder(row.name) },
                    onDelete = { onDeleteFolder(row.name) },
                    modifier = Modifier.animateItem(),
                )
                if (row is HistoryRow.Title && row.key == HistoryRow.PINNED) {
                    // Pinned items and snippets (DESIGN §7.1): "New snippet" next to the section title.
                    Row(Modifier.animateItem().fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                        SectionHeader(row.text, color = MaterialTheme.colorScheme.onSurfaceVariant)
                        Box(Modifier.weight(1f).padding(top = 10.dp, end = 8.dp), contentAlignment = Alignment.CenterEnd) {
                            TextButton(onClick = { editor = SnippetEdit(null) }) {
                                Sym(R.drawable.ic_add, null, Modifier.size(18.dp))
                                Spacer(Modifier.width(6.dp))
                                Text(stringResource(R.string.new_snippet))
                            }
                        }
                    }
                } else if (row is HistoryRow.Title) SectionHeader(row.text, Modifier.animateItem(), color = MaterialTheme.colorScheme.onSurfaceVariant)
                if (row is HistoryRow.Item) {
                    val clip = row.clip
                    val isRevealed = clip.id in revealed
                    val maskedLabel = if (clip.isSensitive && !isRevealed) sensitiveTitle(clip) else null
                    val scannable = !clip.isSensitive && !clip.isCode && clip.body?.let { it.start.isNotBlank() && it.bytes <= MAX_QR_BYTES } == true
                    val qrCode = clip.sha?.let { qrCodes[it] }?.ifEmpty { null }
                    fun move(name: String) = onMoveToFolder(idsOf(clip), name)
                    ClipRow(
                        clip = clip,
                        receipts = shown.groups.receiptsOf(clip).mapNotNull { sent ->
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
                        image = if (clip.isImage) ItemImage(clip.id) { image(clip) } else null,
                        actions = ItemActions(
                            copy = { onCopy(clip) },
                            viewLarge = { onViewLarge(clip) },
                            copyPlain = { onCopyPlain(clip) },
                            copyMade = { onCopyMade(clip, it) },
                            perform = { onPerform(it, clip) },
                            pay = { app, account -> onPay(app, account, clip) },
                            openLink = onOpenLink,
                            openTargets = snapshot.otherMembers.filter { it.id in snapshot.openPeers },
                            openOn = { url, device -> onOpenOn(url, device.id) },
                            retry = onRetryClip,
                            togglePin = { onSetPinned(idsOf(clip), !clip.pinned) },
                            share = { onShare(filled(clip)) },
                            saveImage = { onSaveImage(clip) },
                            delete = { onDelete(idsOf(clip), 1) },
                            // The row is the newest copy: when it is older, so are the others.
                            takeBack = if (snapshot.otherMembers.isNotEmpty() && now - clip.orderingTs < TAKE_BACK_MS) { { onTakeBack(idsOf(clip)) } } else null,
                            toggleReveal = { revealed = if (isRevealed) revealed - clip.id else revealed + clip.id },
                            edit = if (clip.snippet && clip.isText) { { editor = SnippetEdit(clip) } } else null,
                            copyText = if (clip.isImage) { { copyText(clip) } } else null,
                            qrCode = qrCode,
                            copyQrCode = { if (qrCode != null && onCopyMade(clip, qrCode)) scope.launch { report(clip, qrCopied) } },
                            showQr = if (scannable) { { qr = filled(clip).text } } else null,
                            sendToDevice = if (snapshot.otherMembers.isNotEmpty() && !clip.isCode) { { onSendToDevice(clip) } } else null,
                            folders = if (clip.pinned) folderChoices(contents.folders, clip.folder, ::move) { naming = FolderNaming("", ::move) } else emptyList(),
                            keywords = { tagging = clip.id },
                            // The keyboard of a search would cover half of the list.
                            select = if (selectable(clip)) { { focus.clearFocus(); selection = listOf(clip.id) } } else null,
                            showAround = if (shown.question.narrows) { { showAround(clip) } } else null,
                        ),
                        revealed = isRevealed,
                        status = statuses[clip.id],
                        hit = shown.hits?.get(clip.id),
                        folder = row.folder,
                        pagePicture = shown.groups.pictured(clip)?.let { PagePicture.of(it, linkPicture) },
                        selecting = selecting,
                        selected = selecting && chosen.any { it.id == clip.id },
                        isLit = lit == clip.id,
                        onSelect = if (selectable(clip)) { { on ->
                            selection = chosen.map { it.id }.filter { it != clip.id } + (if (on) listOf(clip.id) else emptyList())
                        } } else null,
                        onDragStart = { dragOut(clip, maskedLabel ?: ClipLook.of(clip).let { if (it is ClipLook.Text) it.preview else Format.legible(clip.body?.start.orEmpty()) }) },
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
            edit.row, contents.folders,
            onSave = { text, folder, keywords ->
                editor = null
                // Another folder or other keywords alone make no new snippet.
                if (edit.row != null && edit.row.text == text) {
                    if (folder != edit.row.folder) onMoveToFolder(idsOf(edit.row), folder)
                    if (keywords != edit.row.keywords) onSetKeywords(idsOf(edit.row), keywords)
                } else {
                    onSaveSnippet(text, edit.row?.id, folder, keywords)
                }
            },
            onDismiss = { editor = null },
        )
    }
    tagging?.let { shown?.groups?.rowOf(it) }?.let { row ->
        if (!locked) KeywordsDialog(row, onChange = { onSetKeywords(idsOf(row), it) }, onDismiss = { tagging = null })
    }
    qr?.let { text -> if (!locked) QrSheet(text, onDismiss = { qr = null }) }
    naming?.let { FolderNameDialog(it.initial, onName = { name -> naming = null; it.onName(name) }, onDismiss = { naming = null }) }
}

/** So long after it was copied, something can be taken back (DESIGN §11.11). */
private const val TAKE_BACK_MS = 60 * 60_000L

/** While a large history is read from the disk, or long texts are looked through. Most of the time that is over before anybody sees this. */
@Composable
private fun Reading(modifier: Modifier = Modifier) {
    var takesLong by remember { mutableStateOf(false) }
    LaunchedEffect(Unit) {
        delay(400)
        takesLong = true
    }
    if (takesLong) Box(modifier.fillMaxSize(), contentAlignment = Alignment.Center) { CircularProgressIndicator() }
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
                    AvatarStack((online.ifEmpty { others }).map(Form::of))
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
