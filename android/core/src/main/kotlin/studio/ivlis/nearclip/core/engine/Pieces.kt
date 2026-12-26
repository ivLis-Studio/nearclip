package studio.ivlis.nearclip.core.engine

import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import studio.ivlis.nearclip.core.proto.Wire
import studio.ivlis.nearclip.core.proto.arr
import studio.ivlis.nearclip.core.proto.objects
import studio.ivlis.nearclip.core.store.Store
import kotlin.math.max

/**
 * Records in many small files, so that a change writes a few kilobytes and not everything (PROTOCOL §7). A record stays in the file it came into: what
 * interrupts a change leaves the others alone. Everything but [write] happens on the engine thread.
 *
 * [prefix]: what the names of the files begin with. [most]: how many records are in one. [weigh]: about how many bytes a record takes.
 */
internal class Pieces<T : Any>(
    private val store: Store,
    private val prefix: String,
    private val most: Int,
    private val weigh: (T) -> Int,
    private val encode: (String, T) -> JsonObject,
) {
    class Piece<T>(val name: String) {
        val records = LinkedHashMap<String, T>()
        var weight = 0
    }

    /** A file and what belongs into it now. */
    class Change<T>(val piece: Piece<T>, val records: List<Pair<String, T>>)

    private val places = HashMap<String, Piece<T>>()
    private val changed = LinkedHashSet<Piece<T>>()
    /** Takes new records until it is full. */
    private var open: Piece<T>? = null
    private var number = 0
    /** A file could not be read. It stays where it is. */
    var isIncomplete = false
        private set

    /** Reads all files. [decode] runs on several threads and returns null for what is not kept. */
    fun load(decode: (JsonObject) -> Pair<String, T>?): Map<String, T> {
        val names = store.documents(prefix)
        val read = HashMap<String, List<Pair<String, T>>>()
        names.parallelStream().map { name -> name to runCatching { read(name, decode) }.getOrNull() }.toArray().forEach {
            @Suppress("UNCHECKED_CAST")
            val (name, records) = it as Pair<String, List<Pair<String, T>>?>
            if (records != null) read[name] = records else isIncomplete = true
        }
        val all = LinkedHashMap<String, T>()
        val pieces = ArrayList<Piece<T>>()
        for (name in names) {
            number = max(number, name.removePrefix(prefix).toIntOrNull() ?: 0)
            val piece = Piece<T>(name).also(pieces::add)
            for ((id, record) in read[name] ?: continue) {
                // It is in two files when Nearclip ended while it moved it.
                if (all.putIfAbsent(id, record) != null) changed.add(piece) else {
                    places[id] = piece
                    piece.records[id] = record
                    piece.weight += weigh(record)
                }
            }
            if (piece.records.isEmpty()) changed.add(piece)
        }
        open = pieces.lastOrNull()?.takeIf { it.name in read }
        pack(pieces.filter { it.records.size in 1 until most / 4 && it !== open })
        return all
    }

    private fun read(name: String, decode: (JsonObject) -> Pair<String, T>?): List<Pair<String, T>> =
        Wire.parseObject(checkNotNull(store.read(name))).arr("items")!!.objects().mapNotNull(decode)

    /** What was deleted leaves gaps. The records of files that are nearly empty move together. */
    private fun pack(sparse: List<Piece<T>>) {
        if (sparse.size < MANY) return
        for (piece in sparse) {
            val records = piece.records.toList()
            piece.records.clear()
            piece.weight = 0
            changed.add(piece)
            for ((id, record) in records) {
                places.remove(id)
                put(id, record)
            }
        }
    }

    fun put(id: String, record: T) {
        val piece = places.getOrPut(id) {
            open?.takeIf { it.records.size < most && it.weight < MAX_WEIGHT } ?: Piece<T>(prefix + (++number).toString().padStart(6, '0')).also { open = it }
        }
        piece.records.put(id, record)?.let { piece.weight -= weigh(it) }
        piece.weight += weigh(record)
        changed.add(piece)
    }

    fun remove(id: String) {
        val piece = places.remove(id) ?: return
        piece.records.remove(id)?.let { piece.weight -= weigh(it) }
        changed.add(piece)
    }

    /** What has to be written now. Files that are empty come last, so that a record that moved is always in one of them. */
    fun takeChanges(): List<Change<T>> = changed.sortedBy { it.records.isEmpty() }.map { Change(it, it.records.toList()) }.also { changed.clear() }

    /** They could not be written, so they are due again. */
    fun putBack(changes: List<Change<T>>) { changes.forEach { changed.add(it.piece) } }

    fun write(change: Change<T>) {
        if (change.records.isEmpty()) store.remove(change.piece.name)
        else store.write(change.piece.name, JsonObject(mapOf("v" to JsonPrimitive(1), "items" to JsonArray(change.records.map { (id, record) -> encode(id, record) }))).toString())
    }

    private companion object {
        /** A file takes no more records once it has about so many bytes. */
        const val MAX_WEIGHT = 48 * 1024
        /** So many files that are nearly empty are worth moving their records. */
        const val MANY = 32
    }
}
