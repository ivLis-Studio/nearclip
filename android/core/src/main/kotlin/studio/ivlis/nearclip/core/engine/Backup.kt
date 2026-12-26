package studio.ivlis.nearclip.core.engine

import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put
import kotlinx.serialization.json.putJsonObject
import studio.ivlis.nearclip.core.crypto.AesGcm
import studio.ivlis.nearclip.core.crypto.B64u
import studio.ivlis.nearclip.core.crypto.Crypto
import studio.ivlis.nearclip.core.crypto.Hex
import studio.ivlis.nearclip.core.crypto.concat
import studio.ivlis.nearclip.core.crypto.readU32
import studio.ivlis.nearclip.core.crypto.u32
import studio.ivlis.nearclip.core.crypto.utf8
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.model.ClipKind
import studio.ivlis.nearclip.core.model.Formats
import studio.ivlis.nearclip.core.model.GroupRules
import studio.ivlis.nearclip.core.model.ImageText
import studio.ivlis.nearclip.core.model.Search
import studio.ivlis.nearclip.core.proto.Plain
import studio.ivlis.nearclip.core.proto.ProtocolException
import studio.ivlis.nearclip.core.proto.Wire
import studio.ivlis.nearclip.core.proto.arr
import studio.ivlis.nearclip.core.proto.bool
import studio.ivlis.nearclip.core.proto.long
import studio.ivlis.nearclip.core.proto.obj
import studio.ivlis.nearclip.core.proto.str
import studio.ivlis.nearclip.core.proto.strings
import studio.ivlis.nearclip.core.proto.time
import java.io.InputStream
import java.io.OutputStream
import java.security.GeneralSecurityException
import java.security.MessageDigest
import java.text.Normalizer
import javax.crypto.Cipher
import javax.crypto.SecretKey
import javax.crypto.SecretKeyFactory
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.PBEKeySpec
import javax.crypto.spec.SecretKeySpec

/** Why a backup cannot be restored (PROTOCOL §14.7). */
enum class BackupError(val wire: String) {
    /** It is no backup. */
    FORMAT("format"),
    /** A newer Nearclip made it. */
    VERSION("version"),
    PASSWORD("password"),
    /** It was cut off or changed. */
    DAMAGED("damaged"),
}

class BackupException(val error: BackupError) : Exception(error.wire)

/** What a backup holds: the number of [items], how many of them are [pinned] and how many are [images], with their size. */
data class BackupContents(val items: Int, val pinned: Int, val images: Int, val imageBytes: Long)

/** What became of the items of a backup. [known]: they were here already. [skipped]: codes, sensitive text and what this version does not know. */
data class RestoreResult(val added: Int, val known: Int, val skipped: Int)

/** An item of a backup, a text with its [formats] and an image with its [picture]. */
internal class BackupItem(val clip: Clip, val formats: Formats, val picture: ByteArray?)

/**
 * A backup that was checked from the first to the last byte (PROTOCOL §14.7), ready for [NearclipEngine.restoreBackup]. [created]
 * is when it was made, 0 when it does not say.
 */
class Backup private constructor(
    val created: Long, val contents: BackupContents,
    private val header: ByteArray, private val key: SecretKey, private val size: Long, private val open: () -> InputStream,
) {
    /**
     * Reads the file again, item after item, with one picture in memory at a time. An item that is not restored comes as null.
     * [progress] goes from 0 to 1.
     */
    internal fun forEach(now: Long, progress: (Float) -> Unit, use: (BackupItem?) -> Unit) = open().use { input ->
        val file = BackupReader(input)
        // Another file has taken its place.
        if (!file.header.contentEquals(header)) throw BackupException(BackupError.DAMAGED)
        file.read(key, pictures = true) { entry, picture ->
            use(BackupEntry.clip(entry, now)?.let { BackupItem(it, Formats.fromWire(entry.obj("clip")!!), picture) })
            progress((file.position.toFloat() / size).coerceAtMost(1f))
        }
    }

    companion object {
        /** Reads only the beginning, so that nobody has to type a password for a file that is no backup. Throws like [read]. */
        fun probe(open: () -> InputStream) {
            open().use { BackupReader(it) }
        }

        /**
         * Checks all of a backup and restores nothing. Runs on the caller's thread and takes a moment, because the password is hashed
         * many times on purpose. [open] is called again to restore it. [progress] gets the bytes read so far after every item.
         * Throws [BackupException], or what reading the file throws.
         */
        fun read(password: String, progress: (Long) -> Unit = {}, open: () -> InputStream): Backup = open().use { input ->
            val file = BackupReader(input)
            val key = file.key(password)
            var items = 0
            var pinned = 0
            var images = 0
            var imageBytes = 0L
            val created = file.read(key, pictures = false) { entry, _ ->
                val clip = entry.obj("clip")
                items++
                if (entry.obj("pin")?.bool("pinned") == true) pinned++
                if (clip?.str("kind") == ClipKind.IMAGE) {
                    images++
                    imageBytes += clip.long("size") ?: 0
                }
                progress(file.position)
            }
            Backup(created, BackupContents(items, pinned, images, imageBytes), file.header, key, file.position, open)
        }
    }
}

/** An item of a backup with everything that is stored with it (PROTOCOL §14.7), except for the picture of a link (§15.3). */
internal object BackupEntry {
    fun json(c: Clip, formats: Formats = Formats.NONE): JsonObject = buildJsonObject {
        put("t", "clip")
        put("clip", c.copy(recipients = null, historyFor = null, receipt = false).wireJson(formats))
        put("at", c.orderingTs)
        if (c.pinTs > 0) putJsonObject("pin") { put("pinned", c.pinned); put("ts", c.pinTs) }
        if (c.folderTs > 0) putJsonObject("folder") { put("name", c.folder); put("ts", c.folderTs) }
        if (c.keywordsTs > 0) putJsonObject("keywords") { put("words", JsonArray(c.keywords.map(::JsonPrimitive))); put("ts", c.keywordsTs) }
        c.title?.let { put("title", it) }
        c.imageText?.let { put("imageText", it) }
        c.sourceName?.let { put("srcName", it) }
        c.sourcePlatform?.let { put("srcPlatform", it) }
    }

    /** The clip of an entry, or null when it is not restored. The file can come from anywhere, so it is checked like a message. */
    fun clip(entry: JsonObject, now: Long): Clip? {
        val c = Clip.fromWire(entry.obj("clip"), groupId = "", now)?.takeIf { it.pinnable } ?: return null
        val at = (entry.long("at") ?: c.ts).coerceIn(0, now)
        val pin = entry.obj("pin")
        val pinned = pin?.bool("pinned") == true
        val folder = entry.obj("folder")
        val folderTs = folder?.time("ts") ?: 0
        val keywords = entry.obj("keywords")
        val keywordsTs = keywords?.time("ts") ?: 0
        return c.copy(
            recipients = null, historyFor = null, receipt = false, receivedAt = at, localOrder = at,
            pinned = pinned, pinTs = pin?.time("ts") ?: if (pinned) 1 else 0,
            folder = if (folderTs > 0) GroupRules.folderName(folder?.str("name").orEmpty()) else "", folderTs = folderTs,
            keywords = if (keywordsTs > 0) Search.cleanKeywords(keywords?.arr("words")?.strings().orEmpty()) else emptyList(), keywordsTs = keywordsTs,
            title = entry.str("title")?.takeIf { c.isLink }?.let { GroupRules.oneLine(it, GroupRules.MAX_TITLE) }?.takeIf { it.isNotEmpty() },
            imageText = entry.str("imageText")?.takeIf { c.isImage }?.let(ImageText::normalize),
            sourceName = entry.str("srcName")?.let { GroupRules.oneLine(it, 64) }, sourcePlatform = entry.str("srcPlatform")?.let { GroupRules.oneLine(it, 16) },
        )
    }
}

/** The file format of PROTOCOL §14.7. spec/backup.py is the reference; spec/backup-vectors.json has files every implementation must read. */
private object BackupFormat {
    val MAGIC = "NCBK".utf8
    const val VERSION: Byte = 1
    const val KDF = "pbkdf2-sha256"
    const val ITERATIONS = 600_000
    /** A file cannot keep a device busy for minutes. */
    const val MAX_ITERATIONS = 5_000_000
    const val MAX_HEADER = 4096
    const val MAX_RECORD = 17_825_792
    const val TAG_BYTES = 16

    fun key(password: String, salt: ByteArray, iterations: Int): SecretKey {
        val spec = PBEKeySpec(Normalizer.normalize(password, Normalizer.Form.NFC).toCharArray(), salt, iterations, 256)
        return SecretKeySpec(SecretKeyFactory.getInstance("PBKDF2WithHmacSHA256").generateSecret(spec).encoded, "AES")
    }

    fun cipher(mode: Int, key: SecretKey, record: Long, header: ByteArray): Cipher = Cipher.getInstance("AES/GCM/NoPadding").apply {
        init(mode, key, GCMParameterSpec(TAG_BYTES * 8, AesGcm.nonce(record)))
        updateAAD(header)
    }
}

/** Writes a backup record by record. Their plaintexts look like the messages and image chunks of a session (PROTOCOL §3). */
internal class BackupWriter(private val out: OutputStream, password: String, salt: ByteArray = Crypto.random(16), iterations: Int = BackupFormat.ITERATIONS) {
    private val header = Wire.encode(buildJsonObject { put("kdf", BackupFormat.KDF); put("iterations", iterations); put("salt", B64u.encode(salt)) })
    private val key = BackupFormat.key(password, salt, iterations)
    private var records = 0L
    private var items = 0

    init {
        out.write(concat(BackupFormat.MAGIC, byteArrayOf(BackupFormat.VERSION), u32(header.size.toLong()), header))
    }

    fun begin(created: Long, app: String?, platform: String, contents: BackupContents) = record(Plain.json(buildJsonObject {
        put("t", "backup")
        put("v", 1)
        put("created", created)
        app?.let { put("app", it) }
        put("platform", platform)
        put("clips", contents.items)
        put("pinned", contents.pinned)
        put("images", contents.images)
    }))

    /** Writes an item, an image with its [picture]. False when it does not fit a record even without its formats. */
    fun item(c: Clip, formats: Formats, picture: ByteArray?): Boolean {
        val plain = sequenceOf(formats, Formats.NONE).map { Plain.json(BackupEntry.json(c, it)) }
            .firstOrNull { it.size + BackupFormat.TAG_BYTES <= BackupFormat.MAX_RECORD } ?: return false
        record(plain)
        if (picture != null) for ((index, from) in (picture.indices step Plain.CHUNK_SIZE).withIndex()) {
            record(Plain.chunk(c.id, index, picture, from, minOf(Plain.CHUNK_SIZE, picture.size - from)))
        }
        items++
        return true
    }

    fun end() {
        record(Plain.json(buildJsonObject { put("t", "end"); put("clips", items) }))
        out.flush()
    }

    private fun record(plain: ByteArray) {
        val sealed = BackupFormat.cipher(Cipher.ENCRYPT_MODE, key, records++, header).doFinal(plain)
        out.write(u32(sealed.size.toLong()))
        out.write(sealed)
    }
}

/** Reads a backup record by record and checks everything it says about itself. */
internal class BackupReader(input: InputStream) {
    private val input = input.buffered(64 * 1024)
    /** Bytes read so far. */
    var position = 0L
        private set
    /** Says how the key is made. Every record depends on these bytes. */
    val header: ByteArray
    private val salt: ByteArray
    private val iterations: Int

    /** An image whose chunks are coming. [bytes] is null when nobody wants the picture. */
    private class Picture(val entry: JsonObject, val id: String, val size: Long, val sha: String, val bytes: ByteArray?) {
        val digest: MessageDigest = MessageDigest.getInstance("SHA-256")
        var received = 0L
    }

    init {
        val start = upTo(9)
        if (start.size < 9 || !start.copyOf(4).contentEquals(BackupFormat.MAGIC)) throw BackupException(BackupError.FORMAT)
        if (start[4] != BackupFormat.VERSION) throw BackupException(BackupError.VERSION)
        val length = readU32(start, 5)
        verify(length in 2..BackupFormat.MAX_HEADER)
        header = upTo(length.toInt())
        verify(header.size.toLong() == length)
        val info = json(header, 0)
        salt = B64u.decodeOrNull(info.str("salt")) ?: damaged()
        iterations = info.long("iterations")?.takeIf { it in 1..BackupFormat.MAX_ITERATIONS }?.toInt() ?: damaged()
        verify(info.str("kdf") == BackupFormat.KDF && salt.size in 8..64)
    }

    /** No backup is made without a password, so an empty one is wrong. */
    fun key(password: String): SecretKey =
        if (password.isEmpty()) throw BackupException(BackupError.PASSWORD) else BackupFormat.key(password, salt, iterations)

    /**
     * Reads to the end of the file and calls [onItem] for every item once it is complete, an image with its picture when [pictures]
     * are wanted. Returns when the backup was made.
     */
    fun read(key: SecretKey, pictures: Boolean, onItem: (JsonObject, ByteArray?) -> Unit): Long {
        var created: Long? = null
        var items = 0L
        var picture: Picture? = null
        var ended = false

        fun finishPicture() {
            val p = picture ?: return
            verify(p.received == p.size && Hex.encode(p.digest.digest()) == p.sha)
            onItem(p.entry, p.bytes)
            picture = null
        }

        fun message(o: JsonObject) {
            when (o.str("t")) {
                "backup" -> if (created == null) created = o.time("created") ?: 0
                "clip" -> {
                    verify(created != null)
                    finishPicture()
                    items++
                    val clip = o.obj("clip") ?: damaged()
                    if ((clip.str("kind") ?: damaged()) == ClipKind.IMAGE) {
                        val size = clip.long("size") ?: damaged()
                        val bytes = if (pictures && size in 1..Clip.MAX_IMAGE_BYTES) ByteArray(size.toInt()) else null
                        picture = Picture(o, clip.str("id") ?: damaged(), size, clip.str("sha") ?: damaged(), bytes)
                    } else onItem(o, null)
                }
                "end" -> {
                    finishPicture()
                    verify(o.long("clips") == items)
                    ended = true
                }
            }
        }

        fun chunk(plain: ByteArray) {
            val p = picture ?: damaged()
            val length = plain.size - Plain.CHUNK_HEADER
            verify(length > 0 && String(plain, 1, 36, Charsets.US_ASCII) == p.id)
            verify(readU32(plain, 37) * Plain.CHUNK_SIZE == p.received && p.received + length <= p.size)
            p.digest.update(plain, Plain.CHUNK_HEADER, length)
            p.bytes?.let { System.arraycopy(plain, Plain.CHUNK_HEADER, it, p.received.toInt(), length) }
            p.received += length
        }

        records(key) { plain ->
            verify(!ended)
            when (plain[0]) {
                Plain.TYPE_JSON -> message(json(plain, 1))
                Plain.TYPE_CHUNK -> chunk(plain)
                else -> Unit // of a later version
            }
        }
        verify(ended)
        return created ?: damaged()
    }

    private fun records(key: SecretKey, use: (ByteArray) -> Unit) {
        var number = 0L
        while (true) {
            val prefix = upTo(4)
            if (prefix.isEmpty()) return
            verify(prefix.size == 4)
            val size = readU32(prefix, 0)
            verify(size in BackupFormat.TAG_BYTES + 1..BackupFormat.MAX_RECORD)
            val sealed = upTo(size.toInt())
            verify(sealed.size.toLong() == size)
            val plain = try {
                BackupFormat.cipher(Cipher.DECRYPT_MODE, key, number, header).doFinal(sealed)
            } catch (_: GeneralSecurityException) {
                throw BackupException(if (number == 0L) BackupError.PASSWORD else BackupError.DAMAGED)
            }
            number++
            use(plain)
        }
    }

    /** The next [count] bytes, or fewer at the end of the file. */
    private fun upTo(count: Int): ByteArray {
        val out = ByteArray(count)
        var n = 0
        while (n < count) {
            val got = input.read(out, n, count - n)
            if (got < 0) break
            n += got
        }
        position += n
        return if (n == count) out else out.copyOf(n)
    }

    private fun json(bytes: ByteArray, offset: Int): JsonObject = try { Wire.parseObject(bytes, offset) } catch (_: ProtocolException) { damaged() }

    private fun verify(intact: Boolean) { if (!intact) damaged() }

    private fun damaged(): Nothing = throw BackupException(BackupError.DAMAGED)
}
