package studio.ivlis.nearclip.core.model

import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonNull
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put
import studio.ivlis.nearclip.core.proto.normalizeId
import studio.ivlis.nearclip.core.proto.str
import studio.ivlis.nearclip.core.proto.strings
import studio.ivlis.nearclip.core.proto.time

/**
 * A folder that fills itself (PROTOCOL §16.4): what is copied and fits goes into [folder] and is pinned. All that is asked for has to fit, of each
 * list one thing. A list that is null is not asked for, and one that is empty fits nothing. Without a [folder] the rule was deleted. [at]: when it
 * was made.
 */
data class AutoFolder(
    val id: String,
    val folder: String = "",
    val at: Long = 0,
    val kinds: List<ItemKind>? = null,
    val words: List<String>? = null,
    val apps: List<String>? = null,
    /** Devices it was copied on. */
    val src: List<String>? = null,
) {
    val isDeleted: Boolean get() = folder.isEmpty()

    /** The lists that are asked for, by their name. */
    private val lists: List<Pair<String, List<String>>>
        get() = listOfNotNull(kinds?.let { all -> "kinds" to all.map { it.wire } }, words?.let { "words" to it }, apps?.let { "apps" to it }, src?.let { "src" to it })

    /** Decides between two changes of the same moment: the one with the greater key in UTF-8 byte order wins. */
    val key: String get() = (listOf(folder) + lists.map { (name, items) -> name + "=" + items.joinToString("\t") }).joinToString("\n")

    fun toJson(): JsonObject = buildJsonObject {
        put("id", id)
        if (!isDeleted) {
            put("folder", folder)
            put("at", at)
            lists.forEach { (name, items) -> put(name, JsonArray(items.map(::JsonPrimitive))) }
        }
    }

    /** What a rule looks at: what an item is, what can be read in it, and the app and the device it was copied from. The [texts] are only asked for by a rule with words. */
    class Item(val kinds: Set<ItemKind>, texts: () -> List<String>, app: String?, val src: String) {
        internal val texts by lazy(LazyThreadSafetyMode.NONE) { texts().map(Search::fold) }
        internal val app = Search.fold(app.orEmpty())
    }

    fun fits(item: Item): Boolean = !isDeleted &&
        (kinds == null || kinds.any { it in item.kinds }) &&
        (words == null || words.any { w -> Search.fold(w).let { word -> item.texts.any { word in it } } }) &&
        (apps == null || apps.any { Search.fold(it) == item.app }) &&
        (src == null || item.src in src)

    companion object {
        const val MAX_WORD = 60
        /** Entries of a list. */
        const val MOST = 10

        /** The rule that an item follows: of those that fit the one that names more, then the one that was made first. */
        fun choose(rules: Collection<AutoFolder>, item: Item): AutoFolder? =
            rules.filter { it.fits(item) }.minWithOrNull(compareBy({ -it.lists.size }, { it.at }, { it.id }))

        /** What a clip of the history is to a rule. */
        fun itemOf(clip: Clip, kinds: Set<ItemKind> = TextKinds.of(clip)) = Item(kinds, { listOfNotNull(clip.text, clip.title, clip.imageText) }, clip.app, clip.src)

        /** A rule without what this version does not know, one without a folder when it was deleted, or null when it is malformed. */
        fun clean(item: JsonObject): AutoFolder? {
            val id = normalizeId(item.str("id")) ?: return null
            val folder = GroupRules.folderName(item.str("folder").orEmpty())
            if (folder.isEmpty()) return AutoFolder(id)
            val rule = AutoFolder(
                id, folder, item.time("at") ?: 0,
                kinds = (list(item, "kinds") ?: return null).items?.let { given -> ItemKind.entries.filter { k -> given.any { it == JsonPrimitive(k.wire) } } },
                words = (list(item, "words") ?: return null).cleaned { GroupRules.oneLine(it, MAX_WORD) },
                apps = (list(item, "apps") ?: return null).cleaned(GroupRules::appName),
                src = (list(item, "src") ?: return null).cleaned { normalizeId(it).orEmpty() },
            )
            return rule.takeIf { it.lists.isNotEmpty() }
        }

        /** What stands under a name: nothing, or a list. */
        private class Given(val items: JsonArray?) {
            /** The first ones count, and none twice. */
            fun cleaned(clean: (String) -> String): List<String>? {
                val kept = LinkedHashMap<String, String>()
                for (s in items?.strings() ?: return null) {
                    if (kept.size == MOST) break
                    val text = clean(s)
                    if (text.isNotEmpty()) kept.putIfAbsent(Search.fold(text), text)
                }
                return kept.values.toList()
            }
        }

        /** Null for something else than a list, and for names that are no strings. */
        private fun list(item: JsonObject, name: String): Given? = when (val given = item[name]) {
            null, JsonNull -> Given(null)
            is JsonArray -> Given(given).takeIf { name == "kinds" || given.all { it is JsonPrimitive && it.isString } }
            else -> null
        }
    }
}

/** A rule as it is kept and sent (PROTOCOL §16.4), with the time of its last change. */
data class AutoFolderItem(val ts: Long, val rule: AutoFolder) {
    fun toJson(): JsonObject = JsonObject(mapOf("ts" to JsonPrimitive(ts)) + rule.toJson())

    /** Whether this change takes the place of the one that is known: it is newer, or of the same moment with the greater key. */
    fun wins(known: AutoFolderItem?): Boolean =
        known == null || ts > known.ts || ts == known.ts && GroupRules.isGreater(rule.key, known.rule.key)

    companion object {
        fun fromJson(obj: JsonObject): AutoFolderItem? = AutoFolderItem(obj.time("ts") ?: return null, AutoFolder.clean(obj) ?: return null)
    }
}
