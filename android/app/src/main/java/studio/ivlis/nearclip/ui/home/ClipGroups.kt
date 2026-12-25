package studio.ivlis.nearclip.ui.home

import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.model.ContentKey

/**
 * History as rows (DESIGN §4.4): the same content copied more than once shows once, as its newest copy, pinned when any
 * copy is; pinning or deleting the row covers every copy.
 */
class ClipGroups private constructor(
    val clips: List<Clip>, private val ids: Map<String, Set<String>>, private val receipts: Map<String, List<Clip>>, private val pictures: Map<String, Clip>,
) {
    /** Every clip id behind a row. */
    fun idsOf(clip: Clip): Set<String> = ids[clip.id] ?: setOf(clip.id)

    /** The row that shows the clip [id], which may be an older copy of the same content by now. */
    fun rowOf(id: String): Clip? = clips.firstOrNull { it.id == id } ?: clips.firstOrNull { id in idsOf(it) }

    fun receiptsOf(clip: Clip): List<Clip> = receipts[clip.id].orEmpty()

    /** The copy that has the picture of the page behind a link (DESIGN §10.3), or null when none has. */
    fun pictured(clip: Clip): Clip? = pictures[clip.id]

    companion object {
        /** Content keys by clip id (composition runs on the main thread only). */
        private val keys = object : LinkedHashMap<String, String>(256, 0.75f, true) {
            override fun removeEldestEntry(eldest: MutableMap.MutableEntry<String, String>?) = size > 4096
        }

        private fun keyOf(c: Clip): String = keys.getOrPut(c.id) { ContentKey.of(c) ?: ("id:" + c.id) }

        /** [history] is newest first. */
        fun of(history: List<Clip>, groupId: String? = null, deviceId: String? = null): ClipGroups {
            val index = HashMap<String, Int>()
            val clips = ArrayList<Clip>(history.size)
            val ids = ArrayList<LinkedHashSet<String>>(history.size)
            val receipts = HashMap<String, MutableMap<String, Clip>>()
            val pictures = HashMap<String, Clip>()
            for (c in history) {
                val key = keyOf(c)
                if (c.receipt && c.src == deviceId && c.groupId == groupId) {
                    val peer = c.recipients?.singleOrNull()
                    if (peer != null) receipts.getOrPut(key) { linkedMapOf() }.putIfAbsent(peer, c)
                }
                val i = index[key]
                if (i == null) {
                    index[key] = clips.size
                    clips.add(c)
                    ids.add(linkedSetOf(c.id))
                    if (c.hasLinkPicture) pictures[c.id] = c
                    continue
                }
                ids[i].add(c.id)
                val row = clips[i]
                // The row is in the folder that one of its pinned copies was put into last (DESIGN §9.5).
                if (c.pinned && (!row.pinned || c.folderTs > row.folderTs)) clips[i] = clips[i].copy(pinned = true, folder = c.folder, folderTs = c.folderTs)
                // And it has the keywords that were changed last (§10.1).
                if (c.keywordsTs > row.keywordsTs) clips[i] = clips[i].copy(keywords = c.keywords, keywordsTs = c.keywordsTs)
                // The same picture says the same (DESIGN §8.6), and the same link leads to the same page (§9.7).
                if (c.imageText != null && row.imageText == null) clips[i] = clips[i].copy(imageText = c.imageText)
                if (c.title != null && row.title == null) clips[i] = clips[i].copy(title = c.title)
                if (c.hasLinkPicture) pictures.putIfAbsent(row.id, c)
            }
            return ClipGroups(
                clips, clips.indices.associate { clips[it].id to ids[it] },
                clips.associate { it.id to receipts[keyOf(it)]?.values?.toList().orEmpty() }, pictures,
            )
        }
    }
}
