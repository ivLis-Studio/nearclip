package studio.ivlis.nearclip.ui.home

import android.graphics.Bitmap
import android.telephony.PhoneNumberUtils
import android.telephony.TelephonyManager
import androidx.annotation.DrawableRes
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.produceState
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.selected
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.core.net.toUri
import kotlinx.coroutines.withContext
import studio.ivlis.nearclip.R
import studio.ivlis.nearclip.core.engine.OpenUrl
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.model.GroupRules
import studio.ivlis.nearclip.core.model.MemberRecord
import studio.ivlis.nearclip.core.model.TextAction
import studio.ivlis.nearclip.core.model.TextTools
import studio.ivlis.nearclip.runtime.ImageTools
import studio.ivlis.nearclip.ui.ClipLook
import studio.ivlis.nearclip.ui.Format
import studio.ivlis.nearclip.ui.components.Sym
import java.time.LocalDate

/** What can be done with an item of the history (DESIGN §8.1); null where it does not apply to the item. */
class ItemActions(
    val copy: () -> Boolean,
    /** The whole item on the whole screen (DESIGN §9.3). */
    val viewLarge: () -> Unit,
    /** Without the formatting it was copied with. */
    val copyPlain: () -> Boolean,
    /** Something made from the item: a clean link, a color in another format, what its QR code says. */
    val copyMade: (String) -> Boolean,
    val perform: (TextAction) -> Unit,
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
    /** One of several choices, and whether it applies. */
    val checked: Boolean? = null,
    /** What happens, under the label. */
    val info: String? = null,
    val onClick: () -> Unit = {},
)

/**
 * The menu of an item, in the one order all apps use (DESIGN §8.1). [open]: only then the text is searched for phone numbers,
 * addresses and dates, which takes a moment for a long one. [copied]: shows that a copy worked.
 */
@Composable
fun menuOf(clip: Clip, look: ClipLook, masked: Boolean, open: Boolean, receipts: List<ClipReceiptRow>, actions: ItemActions, copied: (Boolean) -> Unit): List<MenuEntry> {
    val out = ArrayList<MenuEntry>()
    out.add(MenuEntry(stringResource(R.string.action_copy), R.drawable.ic_content_copy) { copied(actions.copy()) })
    out.add(MenuEntry(stringResource(R.string.view_large), R.drawable.ic_open_in_full, onClick = actions.viewLarge))
    if (clip.hasFormats) {
        out.add(MenuEntry(stringResource(R.string.copy_plain), R.drawable.ic_format_clear) { copied(actions.copyPlain()) })
    }
    val clean = remember(look) { if (look is ClipLook.Link) TextTools.cleanLink(look.url) else null }
    if (clean != null) out.add(MenuEntry(stringResource(R.string.copy_clean), R.drawable.ic_cleaning_services) { copied(actions.copyMade(clean)) })
    if (look is ClipLook.ColorCode) {
        val formats = listOf(look.formats.hex, look.formats.rgb, look.formats.hsl)
        out.add(MenuEntry(stringResource(R.string.copy_as), R.drawable.ic_palette, children = formats.map { MenuEntry(it) { copied(actions.copyMade(it)) } }))
    }
    if (actions.copyText != null) out.add(MenuEntry(stringResource(R.string.action_copy_text), R.drawable.ic_notes, onClick = actions.copyText))
    if (actions.qrCode != null) {
        out.add(MenuEntry(stringResource(R.string.qr_copy), R.drawable.ic_qr_code_scanner, onClick = actions.copyQrCode))
        val host = remember(actions.qrCode) { linkHost(actions.qrCode) }
        if (host != null) out.add(MenuEntry(stringResource(R.string.qr_open, host), R.drawable.ic_open_in_new) { actions.openLink(actions.qrCode.trim()) })
    }
    if (clip.isSensitive) {
        out.add(MenuEntry(stringResource(if (masked) R.string.action_show else R.string.action_hide), R.drawable.ic_lock, onClick = actions.toggleReveal))
    }
    if (actions.edit != null) out.add(MenuEntry(stringResource(R.string.action_edit), R.drawable.ic_edit, onClick = actions.edit))
    if (open && look is ClipLook.Text && !masked && !clip.isCode) {
        // A text with more in it than this offers nothing, and stays in its file.
        val found = remember(clip.id, clip.body) {
            if ((clip.body?.bytes ?: 0) > TextTools.MAX_ACTION_BYTES) emptyList() else TextTools.actions(clip.text.orEmpty(), LocalDate.now()).take(MAX_TEXT_ACTIONS)
        }
        for (action in found) out.add(entryOf(action, actions))
    }
    if (look is ClipLook.Link) {
        out.add(MenuEntry(stringResource(R.string.action_open_link), R.drawable.ic_open_in_new) { actions.openLink(look.url) })
        if (actions.openTargets.isNotEmpty() && OpenUrl.isLink(look.url)) {
            out.add(MenuEntry(stringResource(R.string.open_on), R.drawable.ic_devices, children = actions.openTargets.map { MenuEntry(it.name) { actions.openOn(look.url, it) } }))
        }
    }
    if (actions.showQr != null) out.add(MenuEntry(stringResource(R.string.show_qr), R.drawable.ic_qr_code_2, onClick = actions.showQr))
    if (actions.sendToDevice != null) out.add(MenuEntry(stringResource(R.string.transfer_send_to_device), R.drawable.ic_send, onClick = actions.sendToDevice))
    for (receipt in receipts) if (receipt.retry != null) out.add(MenuEntry(receipt.retry, R.drawable.ic_sync) { actions.retry(receipt.id) })
    // Codes and sensitive text cannot be pinned (PROTOCOL §12.4), and so have no keywords (§15.2).
    if (clip.pinnable) {
        out.add(MenuEntry(stringResource(if (clip.pinned) R.string.action_unpin else R.string.action_pin),
            if (clip.pinned) R.drawable.ic_push_pin_filled else R.drawable.ic_push_pin, onClick = actions.togglePin))
        if (clip.pinned) out.add(MenuEntry(stringResource(R.string.folder_move), R.drawable.ic_drive_file_move, children = actions.folders))
        out.add(MenuEntry(stringResource(if (clip.keywords.isEmpty()) R.string.keywords_add else R.string.keywords_edit), R.drawable.ic_tag, onClick = actions.keywords))
    }
    out.add(MenuEntry(stringResource(R.string.action_share), R.drawable.ic_share, onClick = actions.share))
    if (clip.isImage) out.add(MenuEntry(stringResource(R.string.action_save_image), R.drawable.ic_download, onClick = actions.saveImage))
    if (actions.select != null) out.add(MenuEntry(stringResource(R.string.select), R.drawable.ic_select_check_box, onClick = actions.select))
    if (actions.showAround != null) out.add(MenuEntry(stringResource(R.string.show_around), R.drawable.ic_history, onClick = actions.showAround))
    out.add(MenuEntry(stringResource(R.string.action_delete), R.drawable.ic_delete, destructive = true, onClick = actions.delete))
    if (actions.takeBack != null) out.add(MenuEntry(stringResource(R.string.take_back), R.drawable.ic_undo, destructive = true, onClick = actions.takeBack))
    return out
}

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

/** The menu over an item, with its [picture] on top. A submenu takes the place of the list and leads back to it. */
@Composable
fun ClipMenu(entries: List<MenuEntry>, expanded: Boolean, onDismiss: () -> Unit, picture: ItemImage? = null, onPicture: () -> Unit = {}) {
    var submenu by remember(expanded) { mutableStateOf<String?>(null) }
    val parent = entries.firstOrNull { it.children.isNotEmpty() && it.label == submenu }
    DropdownMenu(expanded = expanded, onDismissRequest = onDismiss) {
        if (parent != null) {
            DropdownMenuItem(
                text = { Text(parent.label, style = MaterialTheme.typography.titleSmall) },
                leadingIcon = { Sym(R.drawable.ic_arrow_back, stringResource(R.string.back)) },
                onClick = { submenu = null },
            )
            HorizontalDivider()
        } else if (picture != null) {
            MenuPicture(picture, onClick = { onDismiss(); onPicture() })
        }
        for (entry in parent?.children ?: entries) {
            val color = if (entry.destructive) MaterialTheme.colorScheme.error else null
            DropdownMenuItem(
                text = {
                    Column {
                        Text(entry.label, color = color ?: MaterialTheme.colorScheme.onSurface, maxLines = 2, overflow = TextOverflow.Ellipsis)
                        if (entry.info != null) Text(entry.info, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
                    }
                },
                leadingIcon = entry.icon?.let { icon -> { Sym(icon, null, tint = color ?: MaterialTheme.colorScheme.onSurfaceVariant) } },
                trailingIcon = when {
                    entry.children.isNotEmpty() -> ({ Sym(R.drawable.ic_chevron_right, null) })
                    entry.checked == true -> ({ Sym(R.drawable.ic_check, null, tint = MaterialTheme.colorScheme.primary) })
                    else -> null
                },
                modifier = if (entry.checked != null) Modifier.semantics { selected = entry.checked } else Modifier,
                onClick = {
                    if (entry.children.isNotEmpty()) submenu = entry.label else {
                        onDismiss()
                        entry.onClick()
                    }
                },
            )
        }
    }
}

/** The picture of an image item in its menu. A tap shows it large, like the entry below it, which is the one TalkBack reads. */
@Composable
private fun MenuPicture(image: ItemImage, onClick: () -> Unit) {
    val px = with(LocalDensity.current) { MENU_PICTURE.roundToPx() }
    val picture by produceState<Bitmap?>(null, image.id) { value = withContext(ImageTools.decoding) { ImageTools.thumbnail(image.id, px, image.read) } }
    Box(
        Modifier
            .padding(start = 12.dp, end = 12.dp, bottom = 8.dp)
            .fillMaxWidth()
            .height(MENU_PICTURE)
            .clip(RoundedCornerShape(8.dp))
            .background(MaterialTheme.colorScheme.surfaceContainerHighest)
            .clickable(onClick = onClick)
            .clearAndSetSemantics {},
        contentAlignment = Alignment.Center,
    ) {
        picture?.let { Image(it.asImageBitmap(), null, Modifier.fillMaxSize(), contentScale = ContentScale.Fit) }
    }
}

private val MENU_PICTURE = 144.dp
