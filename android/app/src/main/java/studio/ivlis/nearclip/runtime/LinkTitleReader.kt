package studio.ivlis.nearclip.runtime

import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import studio.ivlis.nearclip.core.engine.NearclipEngine
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.model.LinkTitles

/**
 * Titles for the links that are copied on this phone, while "Show titles of links" is on (DESIGN §9.7, PROTOCOL §14.4). The other
 * devices get them from here and never open the page.
 */
class LinkTitleReader(
    private val engine: NearclipEngine,
    private val pages: PageReader,
    private val scope: CoroutineScope,
    /** When the network fails, it is tried once more after this time. */
    private val retryMs: Long = 60_000,
    private val isOn: () -> Boolean,
) {
    /** A clip was made on this phone. */
    fun onCopied(clip: Clip) {
        val link = clip.text ?: return
        if (!isOn() || !clip.isLink || clip.snippet || clip.isCode || clip.isSensitive || clip.localOnly) return
        val address = LinkTitles.addressToRead(link) ?: return
        scope.launch(Dispatchers.Default) {
            (known(link) ?: read(address, clip.id))?.let { engine.setTitle(clip.id, it) }
        }
    }

    /** The same link was copied before. */
    private fun known(link: String): String? = engine.state.value.history.firstOrNull { it.title != null && it.text == link }?.title

    private suspend fun read(address: String, id: String): String? {
        val first = pages.read(address)
        if (first is PageReader.Answer.Page) return first.title
        delay(retryMs)
        if (!isOn() || engine.state.value.history.none { it.id == id && it.title == null }) return null
        return (pages.read(address) as? PageReader.Answer.Page)?.title
    }
}
