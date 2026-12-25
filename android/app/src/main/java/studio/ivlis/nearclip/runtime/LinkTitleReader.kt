package studio.ivlis.nearclip.runtime

import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import studio.ivlis.nearclip.core.engine.NearclipEngine
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.model.LinkTitles

/**
 * Titles and pictures for the links that are copied on this phone, while "Show previews of links" is on (DESIGN §10.3, PROTOCOL §14.4,
 * §15.3). The other devices get them from here and never open the page.
 */
class LinkTitleReader(
    private val engine: NearclipEngine,
    private val pages: PageReader,
    private val scope: CoroutineScope,
    /** When the network fails, it is tried once more after this time. */
    private val retryMs: Long = 60_000,
    /** Makes the small JPEG that is kept out of the file of a picture; null when it is none. */
    private val reduce: (ByteArray) -> ByteArray?,
    private val isOn: () -> Boolean,
) {
    /** A clip was made on this phone. */
    fun onCopied(clip: Clip) {
        val link = clip.text ?: return
        if (!isOn() || !clip.isLink || clip.snippet || clip.isCode || clip.isSensitive || clip.localOnly) return
        val address = LinkTitles.addressToRead(link) ?: return
        scope.launch(Dispatchers.Default) { preview(clip.id, link, address) }
    }

    private suspend fun preview(id: String, link: String, address: String) {
        val copies = engine.state.value.history.filter { it.text == link && it.id != id }
        copies.firstNotNullOfOrNull { it.title }?.let { engine.setTitle(id, it) }
        // Somebody has looked for its picture, here or on another device, so the page is not opened again.
        val read = copies.firstOrNull { it.linkPicture != null }
        if (read != null) {
            engine.setLinkPicture(id, engine.linkPicture(read))
            return
        }
        val page = read(address, id) ?: return
        engine.setTitle(id, page.title)
        // Whether there is one stays open when the network fails. It is not tried again for this copy.
        val picture = page.picture?.let { pages.picture(it) ?: return }
        engine.setLinkPicture(id, picture?.let(reduce))
    }

    private suspend fun read(address: String, id: String): PageReader.Answer.Page? {
        val first = pages.read(address)
        if (first is PageReader.Answer.Page) return first
        delay(retryMs)
        if (!isOn() || engine.state.value.history.none { it.id == id }) return null
        return pages.read(address) as? PageReader.Answer.Page
    }
}
