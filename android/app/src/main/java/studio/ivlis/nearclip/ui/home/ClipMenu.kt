package studio.ivlis.nearclip.ui.home

import android.telephony.PhoneNumberUtils
import android.telephony.TelephonyManager
import androidx.annotation.DrawableRes
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.style.TextOverflow
import androidx.core.net.toUri
import studio.ivlis.nearclip.R
import studio.ivlis.nearclip.core.engine.OpenUrl
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.model.MemberRecord
import studio.ivlis.nearclip.core.model.TextAction
import studio.ivlis.nearclip.core.model.TextTools
import studio.ivlis.nearclip.ui.ClipLook
import studio.ivlis.nearclip.ui.Format
import studio.ivlis.nearclip.ui.components.Sym
import java.time.LocalDate

/** What can be done with an item of the history (DESIGN §8.1); null where it does not apply to the item. */
class ItemActions(
    val copy: () -> Boolean,
    /** Without the formatting it was copied with. */
    val copyPlain: () -> Boolean,
    /** Something made from the item: a clean link, a color in another format. */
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
    /** Shows or hides a sensitive item. */
    val toggleReveal: () -> Unit,
    /** Snippets. */
    val edit: (() -> Unit)?,
    /** Images. */
    val copyText: (() -> Unit)?,
    val showQr: (() -> Unit)?,
    val sendToDevice: (() -> Unit)?,
    /** Starts selecting several items with this one. */
    val select: (() -> Unit)?,
)

/** An entry in the menu of an item, or a submenu when it has [children]. */
class MenuEntry(
    val label: String,
    @param:DrawableRes val icon: Int? = null,
    val destructive: Boolean = false,
    val children: List<MenuEntry> = emptyList(),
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
    if (clip.html != null || clip.rtf != null) {
        out.add(MenuEntry(stringResource(R.string.copy_plain), R.drawable.ic_format_clear) { copied(actions.copyPlain()) })
    }
    val clean = remember(clip.id, clip.text) { if (look is ClipLook.Link) TextTools.cleanLink(look.url) else null }
    if (clean != null) out.add(MenuEntry(stringResource(R.string.copy_clean), R.drawable.ic_cleaning_services) { copied(actions.copyMade(clean)) })
    if (look is ClipLook.ColorCode) {
        val formats = listOf(look.formats.hex, look.formats.rgb, look.formats.hsl)
        out.add(MenuEntry(stringResource(R.string.copy_as), R.drawable.ic_palette, children = formats.map { MenuEntry(it) { copied(actions.copyMade(it)) } }))
    }
    if (actions.copyText != null) out.add(MenuEntry(stringResource(R.string.action_copy_text), R.drawable.ic_notes, onClick = actions.copyText))
    if (clip.isSensitive) {
        out.add(MenuEntry(stringResource(if (masked) R.string.action_show else R.string.action_hide), R.drawable.ic_lock, onClick = actions.toggleReveal))
    }
    if (actions.edit != null) out.add(MenuEntry(stringResource(R.string.action_edit), R.drawable.ic_edit, onClick = actions.edit))
    if (open && look is ClipLook.Text && !masked && !clip.isCode) {
        val found = remember(clip.id, clip.text) { TextTools.actions(clip.text.orEmpty(), LocalDate.now()).take(MAX_TEXT_ACTIONS) }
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
    // Codes and sensitive text cannot be pinned (PROTOCOL §12.4).
    if (clip.pinnable) {
        out.add(MenuEntry(stringResource(if (clip.pinned) R.string.action_unpin else R.string.action_pin),
            if (clip.pinned) R.drawable.ic_push_pin_filled else R.drawable.ic_push_pin, onClick = actions.togglePin))
    }
    out.add(MenuEntry(stringResource(R.string.action_share), R.drawable.ic_share, onClick = actions.share))
    if (clip.isImage) out.add(MenuEntry(stringResource(R.string.action_save_image), R.drawable.ic_download, onClick = actions.saveImage))
    if (actions.select != null) out.add(MenuEntry(stringResource(R.string.select), R.drawable.ic_select_check_box, onClick = actions.select))
    out.add(MenuEntry(stringResource(R.string.action_delete), R.drawable.ic_delete, destructive = true, onClick = actions.delete))
    return out
}

private const val MAX_TEXT_ACTIONS = 3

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

/** The menu over an item. A submenu takes the place of the list and leads back to it. */
@Composable
fun ClipMenu(entries: List<MenuEntry>, expanded: Boolean, onDismiss: () -> Unit) {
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
        }
        for (entry in parent?.children ?: entries) {
            val color = if (entry.destructive) MaterialTheme.colorScheme.error else null
            DropdownMenuItem(
                text = { Text(entry.label, color = color ?: MaterialTheme.colorScheme.onSurface, maxLines = 2, overflow = TextOverflow.Ellipsis) },
                leadingIcon = entry.icon?.let { icon -> { Sym(icon, null, tint = color ?: MaterialTheme.colorScheme.onSurfaceVariant) } },
                trailingIcon = if (entry.children.isEmpty()) null else ({ Sym(R.drawable.ic_chevron_right, null) }),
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
