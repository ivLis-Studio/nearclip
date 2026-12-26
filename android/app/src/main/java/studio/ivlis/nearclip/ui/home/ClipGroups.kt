package studio.ivlis.nearclip.ui.home

import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.model.ContentKey
import java.util.concurrent.ConcurrentHashMap

/**
 * History as rows (DESIGN §4.4): the same content copied more than once shows once, as its newest copy, pinned when any
 * copy is; pinning or deleting the row covers every copy. Making it goes through the whole history, so not on the main thread (§11.2).
 */
class ClipGroups private constructor(
    val clips: List<Clip>,
    /** The row of every clip. */
    private val places: Map<String, Int>,
    /** Every clip behind a row that has more than one. */
    private val copies: Map<String, Set<String>>,
    private val receipts: Map<String, List<Clip>>,
    private val pictures: Map<String, Clip>,
) {
    /** Every clip id behind a row. */
    fun idsOf(clip: Clip): Set<String> = copies[clip.id] ?: setOf(clip.id)

    /** The row that shows the clip [id], which may be an older copy of the same content by now. */
    fun rowOf(id: String): Clip? = places[id]?.let(clips::get)

    fun receiptsOf(clip: Clip): List<Clip> = receipts[clip.id].orEmpty()

    /** The copy that has the picture of the page behind a link (DESIGN §10.3), or null when none has. */
    fun pictured(clip: Clip): Clip? = pictures[clip.id]

    companion object {
        /** Content keys by clip id. More than a history has: most of them are gone by then. */
        private val keys = ConcurrentHashMap<String, String>()
        private const val MOST_KEYS = 30_000

        private fun keyOf(c: Clip): String = keys[c.id] ?: (ContentKey.of(c) ?: ("id:" + c.id)).also {
            if (keys.size > MOST_KEYS) keys.clear()
            keys[c.id] = it
        }

        /** [history] is newest first. */
        fun of(history: List<Clip>, groupId: String? = null, deviceId: String? = null): ClipGroups {
            val index = HashMap<String, Int>()
            val clips = ArrayList<Clip>(history.size)
            val places = HashMap<String, Int>()
            /** By row: the ids of the others behind it. */
            val others = HashMap<Int, ArrayList<String>>()
            val receipts = HashMap<Int, LinkedHashMap<String, Clip>>()
            val pictures = HashMap<String, Clip>()
            for (c in history) {
                val i = index.getOrPut(keyOf(c)) { clips.size }
                places[c.id] = i
                val peer = c.recipients?.singleOrNull()
                if (c.receipt && c.src == deviceId && c.groupId == groupId && peer != null) receipts.getOrPut(i) { LinkedHashMap() }.putIfAbsent(peer, c)
                if (i == clips.size) {
                    clips.add(c)
                    if (c.hasLinkPicture) pictures[c.id] = c
                    continue
                }
                others.getOrPut(i) { ArrayList() }.add(c.id)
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
                clips, places, others.entries.associate { (i, ids) -> clips[i].id to ids.toSet() + clips[i].id },
                receipts.entries.associate { (i, sent) -> clips[i].id to sent.values.toList() }, pictures,
            )
        }
    }
}
