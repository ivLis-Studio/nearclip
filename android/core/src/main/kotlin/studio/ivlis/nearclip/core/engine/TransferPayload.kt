package studio.ivlis.nearclip.core.engine

import studio.ivlis.nearclip.core.crypto.Hex
import studio.ivlis.nearclip.core.proto.Plain
import java.io.EOFException
import java.io.File
import java.io.FileOutputStream
import java.io.InputStream
import java.io.OutputStream
import java.io.RandomAccessFile
import java.nio.file.Files
import java.nio.file.StandardCopyOption
import java.security.MessageDigest
import javax.crypto.Cipher
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec

/** Independent authenticated records keep seeks and resumptions bounded to one chunk. */
internal class TransferPayload(private val root: File, private val key: SecretKey) {
    private companion object {
        val CHUNK = Plain.CHUNK_SIZE.toLong()
        const val NONCE = 12
        const val OVERHEAD = 28
        val RECORD = CHUNK + OVERHEAD
    }

    private val migration = Any()
    private fun sealed(id: String) = File(root, "$id.sealed")
    private fun old(id: String) = File(root, "$id.data")
    fun exists(id: String) = sealed(id).isFile || old(id).isFile
    fun delete(id: String) = synchronized(migration) { sealed(id).delete(); old(id).delete() }

    /** What is stored under none of these [ids], and files that were not taken in completely. */
    fun leftovers(ids: Set<String>): List<File> =
        root.listFiles().orEmpty().filter { it.extension in setOf("sealed", "data", "part") && it.nameWithoutExtension !in ids }

    private fun aad(id: String, index: Long) = "nearclip-transfer-v1:$id:$index".toByteArray(Charsets.UTF_8)

    private fun seal(bytes: ByteArray, from: Int, count: Int, id: String, index: Long): ByteArray {
        val c = Cipher.getInstance("AES/GCM/NoPadding")
        c.init(Cipher.ENCRYPT_MODE, key)
        c.updateAAD(aad(id, index))
        return c.iv + c.doFinal(bytes, from, count)
    }

    private fun decode(record: ByteArray, id: String, index: Long): ByteArray {
        val c = Cipher.getInstance("AES/GCM/NoPadding")
        c.init(Cipher.DECRYPT_MODE, key, GCMParameterSpec(128, record, 0, NONCE))
        c.updateAAD(aad(id, index))
        return c.doFinal(record, NONCE, record.size - NONCE)
    }

    fun stage(input: InputStream, id: String, maximum: Long): Pair<Long, String> =
        sealFile(input, id, maximum, null)

    private fun sealFile(input: InputStream, id: String, maximum: Long, exact: Long?): Pair<Long, String> {
        val scratch = File.createTempFile("sealed-", ".part", root)
        try {
            val hash = MessageDigest.getInstance("SHA-256")
            var length = 0L
            FileOutputStream(scratch).use { out ->
                val buf = ByteArray(Plain.CHUNK_SIZE)
                while (exact == null || length < exact) {
                    val expected = if (exact == null) buf.size else minOf(CHUNK, exact - length).toInt()
                    var n = 0
                    while (n < expected) {
                        val got = input.read(buf, n, expected - n)
                        if (got < 0) break
                        if (got == 0) continue
                        n += got
                    }
                    if (exact != null && n != expected) throw EOFException("transfer source ended early")
                    if (n == 0) break
                    require(length + n <= maximum) { "unsupported transfer size" }
                    hash.update(buf, 0, n)
                    out.write(seal(buf, 0, n, id, length / CHUNK))
                    length += n
                }
                out.fd.sync()
            }
            Files.move(scratch.toPath(), sealed(id).toPath(), StandardCopyOption.ATOMIC_MOVE)
            return length to Hex.encode(hash.digest())
        } finally {
            scratch.delete()
        }
    }

    fun migrate(item: FileTransfer) {
        val id = item.storageId
        val old = old(id)
        if (!old.isFile) return
        synchronized(migration) {
            if (!old.isFile) return
            if (!sealed(id).isFile) {
                val length = old.length()
                require(length <= item.size) { "transfer archive has excess data" }
                val exact = if (length == item.size) length else length / CHUNK * CHUNK
                old.inputStream().use { sealFile(it, id, item.size, exact) }
            }
            Files.delete(old.toPath())
        }
    }

    fun length(item: FileTransfer, recover: Boolean = false): Long {
        migrate(item)
        val archive = sealed(item.storageId)
        val disk = archive.length()
        val whole = disk / RECORD * CHUNK
        val tail = item.size - whole
        val length = if (tail in 1 until CHUNK && disk % RECORD == tail + OVERHEAD) item.size else minOf(whole, item.size)
        if (!recover || length == 0L) return length
        val index = (length - 1) / CHUNK
        return runCatching { RandomAccessFile(archive, "r").use { read(it, item.storageId, index, length) }; length }
            .getOrDefault(index * CHUNK)
    }

    private fun read(input: RandomAccessFile, id: String, index: Long, length: Long): ByteArray {
        val remaining = length - index * CHUNK
        require(remaining > 0) { "transfer index is out of range" }
        input.seek(index * RECORD)
        val record = ByteArray((minOf(remaining, CHUNK) + OVERHEAD).toInt())
        input.readFully(record)
        return decode(record, id, index)
    }

    fun read(item: FileTransfer, index: Long): ByteArray {
        migrate(item)
        return RandomAccessFile(sealed(item.storageId), "r").use { read(it, item.storageId, index, item.size) }
    }

    fun append(item: FileTransfer, index: Long, data: ByteArray, from: Int, length: Int) {
        RandomAccessFile(sealed(item.storageId), "rw").use { output ->
            val offset = index * RECORD
            output.setLength(offset)
            output.seek(offset)
            output.write(seal(data, from, length, item.storageId, index))
        }
    }

    fun verify(item: FileTransfer): Boolean {
        val digest = MessageDigest.getInstance("SHA-256")
        stream(item) { digest.update(it) }
        return Hex.encode(digest.digest()) == item.sha
    }

    fun export(item: FileTransfer, out: OutputStream) = stream(item) { out.write(it) }

    private fun stream(item: FileTransfer, chunk: (ByteArray) -> Unit) {
        migrate(item)
        if (item.size == 0L) return
        RandomAccessFile(sealed(item.storageId), "r").use { input ->
            var offset = 0L
            while (offset < item.size) {
                val bytes = read(input, item.storageId, offset / CHUNK, item.size)
                chunk(bytes)
                offset += bytes.size
            }
        }
    }
}
