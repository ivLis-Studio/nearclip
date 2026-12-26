package studio.ivlis.nearclip.ui.home

import android.graphics.Bitmap
import android.telephony.PhoneNumberUtils
import android.telephony.TelephonyManager
import androidx.activity.compose.BackHandler
import androidx.annotation.DrawableRes
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.snap
import androidx.compose.animation.core.tween
import androidx.compose.animation.expandVertically
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.shrinkVertically
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.focusGroup
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.relocation.BringIntoViewRequester
import androidx.compose.foundation.relocation.bringIntoViewRequester
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.ModalBottomSheetProperties
import androidx.compose.material3.Text
import androidx.compose.material3.rememberModalBottomSheetState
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
import androidx.compose.ui.draw.rotate
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusProperties
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.CustomAccessibilityAction
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.collapse
import androidx.compose.ui.semantics.expand
import androidx.compose.ui.semantics.selected
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.core.net.toUri
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import studio.ivlis.nearclip.R
import studio.ivlis.nearclip.core.engine.OpenUrl
import studio.ivlis.nearclip.core.model.BankAccount
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.model.GroupRules
import studio.ivlis.nearclip.core.model.MemberRecord
import studio.ivlis.nearclip.core.model.TextAction
import studio.ivlis.nearclip.core.model.TextTools
import studio.ivlis.nearclip.runtime.ImageTools
import studio.ivlis.nearclip.ui.ClipLook
import studio.ivlis.nearclip.ui.Format
import studio.ivlis.nearclip.ui.PayApp
import studio.ivlis.nearclip.ui.components.LongMenu
import studio.ivlis.nearclip.ui.components.Sym
import studio.ivlis.nearclip.ui.theme.LocalReduceMotion
import java.time.LocalDate

/** What can be done with an item of the history (DESIGN §12.4); null where it does not apply to the item. */
class ItemActions(
    val copy: () -> Boolean,
    /** The whole item on the whole screen (DESIGN §9.3). */
    val viewLarge: () -> Unit,
    /** Without the formatting it was copied with. */
    val copyPlain: () -> Boolean,
    /** Something made from the item: a clean link, a color in another format, what its QR code says. */
    val copyMade: (String) -> Boolean,
    val perform: (TextAction) -> Unit,
    /** Sends money to an account in the text (DESIGN §12.6). */
    val pay: (PayApp, BankAccount) -> Unit,
    val openLink: (String) -> Unit,
    /** Connected devices that open links, and asking one of them. */
    val openTargets: List<MemberRecord>,
    val openOn: (url: String, device: MemberRecord) -> Unit,
    val retry: (String) -> Unit,
    val togglePin: () -> Unit,
    val share: () -> Unit,
    val saveImage: () -> Unit,
    val delete: () -> Unit,
    /** What was copied in the last hour, on this device and all others (DESIGN §11.11). */
    val takeBack: (() -> Unit)?,
    /** Shows or hides a sensitive item. */
    val toggleReveal: () -> Unit,
    /** Snippets. */
    val edit: (() -> Unit)?,
    /** Images. */
    val copyText: (() -> Unit)?,
    /** What the QR code in an image says (DESIGN §9.8), and copying it. */
    val qrCode: String?,
    val copyQrCode: () -> Unit,
    val showQr: (() -> Unit)?,
    val sendToDevice: (() -> Unit)?,
    /** Where a pinned item can go (DESIGN §9.5). */
    val folders: List<MenuEntry>,
    /** Opens the editor for its keywords (DESIGN §10.1). */
    val keywords: () -> Unit,
    /** Starts selecting several items with this one. */
    val select: (() -> Unit)?,
    /** The whole history with this item in the middle, while only a part of it shows (DESIGN §11.7). */
    val showAround: (() -> Unit)?,
)

/** An entry in the menu of an item, or a submenu when it has [children]. */
class MenuEntry(
    val label: String,
    @param:DrawableRes val icon: Int? = null,
    val destructive: Boolean = false,
    val children: List<MenuEntry> = emptyList(),
    /** The children open under this line and do not take the place of the list. */
    val opensInPlace: Boolean = false,
    /** One of several choices, and whether it applies. */
    val checked: Boolean? = null,
    /** What happens, under the label. */
    val info: String? = null,
    val onClick: () -> Unit = {},
)

/**
 * The menu of an item, in the one order all apps use: first what is needed often, and the rest under "More" (DESIGN §12.4). [open]: only then the text is searched for
 * accounts, phone numbers, addresses and dates, which takes a moment for a long one. [copied]: shows that a copy worked.
 */
@Composable
fun menuOf(clip: Clip, look: ClipLook, masked: Boolean, open: Boolean, receipts: List<ClipReceiptRow>, actions: ItemActions, copied: (Boolean) -> Unit): List<MenuEntry> {
    val out = ArrayList<MenuEntry>()
    out.add(MenuEntry(stringResource(R.string.action_copy), R.drawable.ic_content_copy) { copied(actions.copy()) })
    out.add(MenuEntry(stringResource(R.string.view_large), R.drawable.ic_open_in_full, onClick = actions.viewLarge))
    if (clip.isSensitive) {
        out.add(MenuEntry(stringResource(if (masked) R.string.action_show else R.string.action_hide), R.drawable.ic_lock, onClick = actions.toggleReveal))
    }
    if (actions.edit != null) out.add(MenuEntry(stringResource(R.string.action_edit), R.drawable.ic_edit, onClick = actions.edit))
    if (actions.copyText != null) out.add(MenuEntry(stringResource(R.string.action_copy_text), R.drawable.ic_notes, onClick = actions.copyText))
    if (actions.qrCode != null) {
        out.add(MenuEntry(stringResource(R.string.qr_copy), R.drawable.ic_qr_code_scanner, onClick = actions.copyQrCode))
        val host = remember(actions.qrCode) { linkHost(actions.qrCode) }
        if (host != null) out.add(MenuEntry(stringResource(R.string.qr_open, host), R.drawable.ic_open_in_new) { actions.openLink(actions.qrCode.trim()) })
    }
    if (look is ClipLook.ColorCode) {
        val formats = listOf(look.formats.hex, look.formats.rgb, look.formats.hsl)
        out.add(MenuEntry(stringResource(R.string.copy_as), R.drawable.ic_palette, children = formats.map { MenuEntry(it) { copied(actions.copyMade(it)) } }))
    }
    if (look is ClipLook.Link) {
        out.add(MenuEntry(stringResource(R.string.action_open_link), R.drawable.ic_open_in_new) { actions.openLink(look.url) })
        if (actions.openTargets.isNotEmpty() && OpenUrl.isLink(look.url)) {
            out.add(MenuEntry(stringResource(R.string.open_on), R.drawable.ic_devices, children = actions.openTargets.map { MenuEntry(it.name) { actions.openOn(look.url, it) } }))
        }
    }
    // A text with more in it than this offers nothing, and stays in its file.
    if (open && look is ClipLook.Text && !masked && !clip.isCode && (clip.body?.bytes ?: 0) <= TextTools.MAX_ACTION_BYTES) {
        val context = LocalContext.current
        val offers = remember(clip.id, clip.body) { PayApp.offers(clip.text.orEmpty(), PayApp.entries.filter { it.isInstalled(context) }).take(MAX_TEXT_ACTIONS) }
        val found = remember(clip.id, clip.body) { TextTools.actions(clip.text.orEmpty(), LocalDate.now()).take(MAX_TEXT_ACTIONS - offers.size) }
        for ((app, account) in offers) {
            out.add(MenuEntry(stringResource(R.string.pay_with, stringResource(app.label)), R.drawable.ic_account_balance, info = account.bankName + " " + account.number) { actions.pay(app, account) })
        }
        for (action in found) out.add(entryOf(action, actions))
    }
    if (actions.sendToDevice != null) out.add(MenuEntry(stringResource(R.string.transfer_send_to_device), R.drawable.ic_send, onClick = actions.sendToDevice))
    for (receipt in receipts) if (receipt.retry != null) out.add(MenuEntry(receipt.retry, R.drawable.ic_sync) { actions.retry(receipt.id) })
    if (clip.pinnable) {
        out.add(MenuEntry(stringResource(if (clip.pinned) R.string.action_unpin else R.string.action_pin),
            if (clip.pinned) R.drawable.ic_push_pin_filled else R.drawable.ic_push_pin, onClick = actions.togglePin))
    }
    out.add(MenuEntry(stringResource(R.string.action_share), R.drawable.ic_share, onClick = actions.share))
    val more = moreOf(clip, look, actions, copied)
    if (more.isNotEmpty()) out.add(MenuEntry(stringResource(R.string.menu_more), R.drawable.ic_more_horiz, children = more, opensInPlace = true))
    out.add(MenuEntry(stringResource(R.string.action_delete), R.drawable.ic_delete, destructive = true, onClick = actions.delete))
    return out
}

/** What stands under "More". */
@Composable
private fun moreOf(clip: Clip, look: ClipLook, actions: ItemActions, copied: (Boolean) -> Unit): List<MenuEntry> {
    val out = ArrayList<MenuEntry>()
    if (clip.hasFormats) {
        out.add(MenuEntry(stringResource(R.string.copy_plain), R.drawable.ic_format_clear) { copied(actions.copyPlain()) })
    }
    val clean = remember(look) { if (look is ClipLook.Link) TextTools.cleanLink(look.url) else null }
    if (clean != null) out.add(MenuEntry(stringResource(R.string.copy_clean), R.drawable.ic_cleaning_services) { copied(actions.copyMade(clean)) })
    if (actions.showQr != null) out.add(MenuEntry(stringResource(R.string.show_qr), R.drawable.ic_qr_code_2, onClick = actions.showQr))
    // Codes and sensitive text cannot be pinned (PROTOCOL §12.4), and so have no keywords (§15.2).
    if (clip.pinnable) {
        if (clip.pinned) out.add(MenuEntry(stringResource(R.string.folder_move), R.drawable.ic_drive_file_move, children = actions.folders))
        out.add(MenuEntry(stringResource(if (clip.keywords.isEmpty()) R.string.keywords_add else R.string.keywords_edit), R.drawable.ic_tag, onClick = actions.keywords))
    }
    if (actions.select != null) out.add(MenuEntry(stringResource(R.string.select), R.drawable.ic_select_check_box, onClick = actions.select))
    if (actions.showAround != null) out.add(MenuEntry(stringResource(R.string.show_around), R.drawable.ic_history, onClick = actions.showAround))
    if (clip.isImage) out.add(MenuEntry(stringResource(R.string.action_save_image), R.drawable.ic_download, onClick = actions.saveImage))
    if (actions.takeBack != null) out.add(MenuEntry(stringResource(R.string.take_back), R.drawable.ic_undo, destructive = true, onClick = actions.takeBack))
    return out
}

/** The entries as TalkBack offers them for a row, all in one list. */
fun List<MenuEntry>.spoken(): List<CustomAccessibilityAction> = flatMap { entry ->
    when {
        entry.children.isEmpty() -> listOf(CustomAccessibilityAction(entry.label) { entry.onClick(); true })
        entry.opensInPlace -> entry.children.spoken()
        else -> entry.children.map { CustomAccessibilityAction(entry.label + " " + it.label) { it.onClick(); true } }
    }
}

/** Accounts and other things in a text, all together. */
private const val MAX_TEXT_ACTIONS = 3

/**
 * The host behind [text] when it is one http(s) link (DESIGN §9.8), which is what the user has to see before opening it. A long one
 * keeps its end, where the name of the site is.
 */
fun linkHost(text: String): String? =
    text.takeIf(GroupRules::isLink)?.trim()?.toUri()?.host?.takeIf { it.isNotEmpty() }?.let { if (it.length > MAX_HOST) "…" + it.takeLast(MAX_HOST) else it }

private const val MAX_HOST = 48

@Composable
private fun entryOf(action: TextAction, actions: ItemActions): MenuEntry {
    val context = LocalContext.current
    // Numbers are written as in the country of the SIM card, or of the language without one.
    val country = context.getSystemService(TelephonyManager::class.java)?.simCountryIso?.uppercase()?.ifEmpty { null }
        ?: LocalConfiguration.current.locales[0].country
    val (label, icon) = when (action.kind) {
        TextAction.Kind.PHONE -> stringResource(R.string.action_call, PhoneNumberUtils.formatNumber(action.value, country) ?: action.value) to R.drawable.ic_call
        TextAction.Kind.EMAIL -> stringResource(R.string.action_email, action.value) to R.drawable.ic_mail
        TextAction.Kind.ADDRESS -> stringResource(R.string.action_maps) to R.drawable.ic_location_on
        TextAction.Kind.URL -> stringResource(R.string.action_open, action.value.toUri().host ?: action.value) to R.drawable.ic_open_in_new
        TextAction.Kind.DATE -> stringResource(R.string.action_calendar, Format.foundDate(context, action.value)) to R.drawable.ic_event
    }
    return MenuEntry(label, icon) { actions.perform(action) }
}

/** A menu at the button that opens it. */
@Composable
fun ClipMenu(entries: List<MenuEntry>, expanded: Boolean, onDismiss: () -> Unit) = LongMenu(expanded, onDismissRequest = onDismiss) {
    for (entry in entries) MenuLine(entry, MaterialTheme.typography.labelLarge, inset = 12.dp) {
        onDismiss()
        entry.onClick()
    }
}

/**
 * The menu of an item (DESIGN §12.4). The sheet can cover the row, so it begins with the [picture] of an image, and with [item] for everything else. A submenu takes the
 * place of all of it, and its first line and Back lead back.
 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun ItemSheet(entries: List<MenuEntry>, onDismiss: () -> Unit, picture: ItemImage?, onPicture: () -> Unit, item: @Composable () -> Unit) {
    val sheet = rememberModalBottomSheetState(skipPartiallyExpanded = true)
    val scope = rememberCoroutineScope()
    val close: () -> Unit = { scope.launch { sheet.hide() }.invokeOnCompletion { onDismiss() } }
    var submenu by remember { mutableStateOf<String?>(null) }
    var showsMore by remember { mutableStateOf(false) }
    val parent = entries.flatMap { if (it.opensInPlace) it.children else listOf(it) }.firstOrNull { it.children.isNotEmpty() && it.label == submenu }
    val style = MaterialTheme.typography.bodyLarge
    val lines = remember { FocusRequester() }

    @Composable
    fun Line(entry: MenuEntry) = MenuLine(entry, style, INSET) {
        if (entry.children.isNotEmpty()) submenu = entry.label else {
            close()
            entry.onClick()
        }
    }
    ModalBottomSheet(onDismissRequest = onDismiss, sheetState = sheet, properties = ModalBottomSheetProperties(shouldDismissOnBackPress = parent == null)) {
        BackHandler(parent != null) { submenu = null }
        // With a keyboard one begins at the first line. The sheet itself would begin at its handle.
        LaunchedEffect(parent == null) { lines.requestFocus() }
        Column(
            Modifier
                .focusRequester(lines)
                .focusGroup()
                .verticalScroll(rememberScrollState())
                .navigationBarsPadding()
                .padding(bottom = 8.dp),
        ) {
            if (parent != null) {
                DropdownMenuItem(
                    text = { Text(parent.label, style = MaterialTheme.typography.titleMedium) },
                    leadingIcon = { Sym(R.drawable.ic_arrow_back, stringResource(R.string.back)) },
                    contentPadding = PaddingValues(horizontal = INSET),
                    onClick = { submenu = null },
                )
                HorizontalDivider()
            } else if (picture != null) {
                MenuPicture(picture, onClick = { close(); onPicture() })
            } else {
                item()
            }
            for (entry in parent?.children ?: entries) {
                if (entry.opensInPlace) MoreLines(entry, showsMore, style, onToggle = { showsMore = !showsMore }) { Line(it) } else Line(entry)
            }
        }
    }
}

/** Between the edge of the sheet and what is in it, as in the other sheets. */
private val INSET = 24.dp

@Composable
private fun MenuLine(entry: MenuEntry, style: TextStyle, inset: Dp, modifier: Modifier = Modifier, trailing: (@Composable () -> Unit)? = null, onClick: () -> Unit) {
    val color = if (entry.destructive) MaterialTheme.colorScheme.error else null
    DropdownMenuItem(
        text = {
            Column {
                Text(entry.label, color = color ?: MaterialTheme.colorScheme.onSurface, style = style, maxLines = 2, overflow = TextOverflow.Ellipsis)
                if (entry.info != null) Text(entry.info, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
            }
        },
        leadingIcon = entry.icon?.let { icon -> { Sym(icon, null, tint = color ?: MaterialTheme.colorScheme.onSurfaceVariant) } },
        trailingIcon = when {
            trailing != null -> trailing
            entry.children.isNotEmpty() -> ({ Sym(R.drawable.ic_chevron_right, null) })
            entry.checked == true -> ({ Sym(R.drawable.ic_check, null, tint = MaterialTheme.colorScheme.primary) })
            else -> null
        },
        modifier = if (entry.checked != null) modifier.semantics { selected = entry.checked } else modifier,
        // One line is less high than the least there is. Two of them, as with large text, do not touch the next entry.
        contentPadding = PaddingValues(horizontal = inset, vertical = 8.dp),
        onClick = onClick,
    )
}

/** "More" with what opens under it. All of that comes into view, also when a submenu leads back to it. */
@Composable
private fun MoreLines(entry: MenuEntry, isOpen: Boolean, style: TextStyle, onToggle: () -> Unit, line: @Composable (MenuEntry) -> Unit) {
    val view = remember { BringIntoViewRequester() }
    val isStill = LocalReduceMotion.current
    val turn by animateFloatAsState(if (isOpen) 180f else 0f, if (isStill) snap() else tween(200), label = "more")
    Column(Modifier.bringIntoViewRequester(view)) {
        MenuLine(
            entry, style, INSET,
            Modifier.semantics { if (isOpen) collapse { onToggle(); true } else expand { onToggle(); true } },
            trailing = { Sym(R.drawable.ic_expand_more, null, Modifier.rotate(turn)) },
            onClick = onToggle,
        )
        AnimatedVisibility(
            isOpen,
            enter = if (isStill) fadeIn(snap()) else expandVertically(tween(200)) + fadeIn(tween(200)),
            exit = if (isStill) fadeOut(snap()) else shrinkVertically(tween(200)) + fadeOut(tween(120)),
        ) {
            Column { for (child in entry.children) line(child) }
            // It has its whole height by then.
            LaunchedEffect(transition.isRunning) { if (isOpen && !transition.isRunning) view.bringIntoView() }
        }
    }
}

/** The picture of an image item in its menu. A tap shows it large, like the entry below it, which is the one for TalkBack and the keyboard. */
@Composable
private fun MenuPicture(image: ItemImage, onClick: () -> Unit) {
    val px = with(LocalDensity.current) { MENU_PICTURE.roundToPx() }
    val picture by produceState<Bitmap?>(null, image.id) { value = withContext(ImageTools.decoding) { ImageTools.thumbnail(image.id, px, image.read) } }
    Box(
        Modifier
            .padding(start = INSET, end = INSET, bottom = 8.dp)
            .fillMaxWidth()
            .height(MENU_PICTURE)
            .clip(RoundedCornerShape(8.dp))
            .background(MaterialTheme.colorScheme.surfaceContainerHighest)
            .focusProperties { canFocus = false }
            .clickable(onClick = onClick)
            .clearAndSetSemantics {},
        contentAlignment = Alignment.Center,
    ) {
        picture?.let { Image(it.asImageBitmap(), null, Modifier.fillMaxSize(), contentScale = ContentScale.Fit) }
    }
}

private val MENU_PICTURE = 144.dp
