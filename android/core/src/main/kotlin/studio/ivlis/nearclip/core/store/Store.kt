package studio.ivlis.nearclip.core.store

import studio.ivlis.nearclip.core.crypto.B64u
import java.io.File
import java.io.IOException
import java.nio.file.Files
import java.nio.file.StandardCopyOption

/** Protects the group key at rest. The CLI stores it as-is (0600 file); Android wraps it with a Keystore key. */
interface KeyProtector {
    val kind: String
    fun protect(secret: ByteArray): String
    fun unprotect(data: String): ByteArray

    object Plain : KeyProtector {
        override val kind = "plain"
        override fun protect(secret: ByteArray): String = B64u.encode(secret)
        override fun unprotect(data: String): ByteArray = B64u.decode(data)
    }
}

/** Protects each secret once. On Android that is a call to another process, and the state is saved with every copy. */
internal class ProtectedOnce(private val inner: KeyProtector) : KeyProtector {
    private val known = HashMap<String, String>()
    override val kind get() = inner.kind
    override fun protect(secret: ByteArray): String = known.getOrPut(B64u.encode(secret)) { inner.protect(secret) }
    override fun unprotect(data: String): ByteArray = inner.unprotect(data).also { known[B64u.encode(it)] = data }
}

/** Persistence abstraction used by the engine: small JSON documents plus binary side files. */
interface Store {
    val keyProtector: KeyProtector

    /** Returns the document text or null if it does not exist. */
    fun read(name: String): String?

    /** Atomically replaces the document. */
    fun write(name: String, content: String)
    fun remove(name: String)
    /** The names of the documents that begin with [prefix], in their order. */
    fun documents(prefix: String): List<String>

    /** A side file (image blobs, large texts) under the store. */
    fun file(name: String): File
    fun readFile(name: String): ByteArray = file(name).readBytes()
    /** Without [durable] it does not wait for the disk: after a power cut the file can be missing or unreadable, until [sync]. */
    fun writeFile(name: String, data: ByteArray, durable: Boolean = true) { file(name).writeBytes(data) }
    /** Waits until these side files are safely on the disk. */
    fun sync(names: Collection<String>) {}
    fun hasFile(name: String): Boolean = file(name).isFile
    /** The names of all side files. */
    fun files(): List<String>

    fun delete(name: String)

    /** A fresh temporary file on the same volume as [file] (for atomic moves). */
    fun newTempFile(): File

    fun transferDirectory(): File
    fun transferKey(): javax.crypto.SecretKey
}

/** Plain-directory implementation: <root>/<name>.json, <root>/blobs/…, <root>/tmp/…. */
class FileStore(
    val root: File,
    override val keyProtector: KeyProtector = KeyProtector.Plain,
    cleanTemps: Boolean = true,
    migrateBlobs: Boolean = true,
) : Store {
    private companion object { val keyLock = Any() }
    private val blobs = File(root, "blobs")
    private val tmp = File(root, "tmp")
    private val keyFile = File(root, "history-key")
    private val magic = "NCV1".toByteArray()
    private val localKey: javax.crypto.spec.SecretKeySpec

    init {
        if (!blobs.isDirectory && !blobs.mkdirs() && !blobs.isDirectory) throw IOException("cannot create $blobs")
        if (!tmp.isDirectory && !tmp.mkdirs() && !tmp.isDirectory) throw IOException("cannot create $tmp")
        if (cleanTemps) tmp.listFiles()?.forEach { it.deleteRecursively() }
        val key = synchronized(keyLock) {
            if (keyFile.isFile) keyProtector.unprotect(keyFile.readText()) else {
                val bytes = studio.ivlis.nearclip.core.crypto.Crypto.random(32)
                val part = File(root, "history-key.part")
                part.writeText(keyProtector.protect(bytes)); restrict(part)
                Files.move(part.toPath(), keyFile.toPath(), StandardCopyOption.REPLACE_EXISTING)
                bytes
            }
        }
        require(key.size == 32) { "invalid local history key" }
        localKey = javax.crypto.spec.SecretKeySpec(key, "AES")
        // Nearclip ended while it wrote them.
        if (cleanTemps) for (dir in listOf(root, blobs)) dir.listFiles { _, name -> name.endsWith(".part") }?.forEach { it.delete() }
        // Nearclip 1.0 did not encrypt side files. There can be thousands of them, so this only looks once.
        val encrypted = File(root, "blobs-encrypted")
        if (migrateBlobs && !encrypted.isFile) {
            blobs.listFiles()?.filter { it.isFile && !isEncrypted(it) }?.forEach { writeEncrypted(it, it.readBytes()) }
            encrypted.createNewFile()
        }
    }

    /** A document from 1.0 is encrypted when it is read. */
    override fun read(name: String): String? {
        val f = File(root, "$name.json")
        if (!f.isFile) return null
        val bytes = f.readBytes()
        if (isEncrypted(bytes)) return decrypted(f.name, bytes).toString(Charsets.UTF_8)
        writeEncrypted(f, bytes)
        return bytes.toString(Charsets.UTF_8)
    }

    override fun write(name: String, content: String) {
        writeEncrypted(File(root, "$name.json"), content.toByteArray(Charsets.UTF_8))
    }

    override fun remove(name: String) { File(root, "$name.json").delete() }

    override fun documents(prefix: String): List<String> =
        root.list()?.filter { it.startsWith(prefix) && it.endsWith(".json") }?.map { it.removeSuffix(".json") }?.sorted().orEmpty()

    private fun isEncrypted(bytes: ByteArray): Boolean = bytes.size >= magic.size && magic.indices.all { bytes[it] == magic[it] }

    private fun isEncrypted(f: File): Boolean = f.inputStream().use { input -> ByteArray(magic.size).let { input.read(it) == it.size && isEncrypted(it) } }

    private fun decrypted(name: String, bytes: ByteArray): ByteArray {
        require(bytes.size >= 32 && isEncrypted(bytes)) { "truncated history file" }
        val c = javax.crypto.Cipher.getInstance("AES/GCM/NoPadding")
        c.init(javax.crypto.Cipher.DECRYPT_MODE, localKey, javax.crypto.spec.GCMParameterSpec(128, bytes, 4, 12))
        c.updateAAD(name.toByteArray(Charsets.UTF_8))
        return c.doFinal(bytes, 16, bytes.size - 16)
    }

    /** Whoever reads the file meanwhile gets the old one or the new one. */
    private fun writeEncrypted(target: File, plain: ByteArray, durable: Boolean = true) {
        val c = javax.crypto.Cipher.getInstance("AES/GCM/NoPadding")
        c.init(javax.crypto.Cipher.ENCRYPT_MODE, localKey)
        c.updateAAD(target.name.toByteArray(Charsets.UTF_8))
        val part = File(target.parentFile, target.name + "." + java.util.UUID.randomUUID() + ".part")
        try {
            part.outputStream().use { out -> out.write(magic + c.iv + c.doFinal(plain)); if (durable) out.fd.sync() }
            restrict(part)
            try { Files.move(part.toPath(), target.toPath(), StandardCopyOption.REPLACE_EXISTING, StandardCopyOption.ATOMIC_MOVE) }
            catch (_: java.nio.file.AtomicMoveNotSupportedException) { Files.move(part.toPath(), target.toPath(), StandardCopyOption.REPLACE_EXISTING) }
        } catch (e: IOException) {
            // On a full disk what was there stays, and nothing half written is left.
            part.delete()
            throw e
        }
    }

    override fun readFile(name: String): ByteArray = decrypted(name, File(blobs, name).readBytes())
    override fun writeFile(name: String, data: ByteArray, durable: Boolean) {
        writeEncrypted(File(blobs, name), data, durable)
        File(tmp, name).delete()
    }
    override fun sync(names: Collection<String>) {
        for (name in names) File(blobs, name).takeIf { it.isFile }?.let { java.io.RandomAccessFile(it, "r").use { file -> file.fd.sync() } }
    }
    override fun hasFile(name: String): Boolean = File(blobs, name).isFile
    override fun files(): List<String> = blobs.list()?.toList().orEmpty()
    @Synchronized
    override fun file(name: String): File {
        val view = File(tmp, name)
        val raw = File(blobs, name)
        if (!view.exists() && raw.isFile) {
            val part = File(tmp, name + "." + java.util.UUID.randomUUID() + ".part")
            part.writeBytes(readFile(name)); restrict(part)
            Files.move(part.toPath(), view.toPath(), StandardCopyOption.REPLACE_EXISTING)
        }
        return view
    }


    override fun delete(name: String) {
        File(blobs, name).delete()
        File(tmp, name).delete()
    }

    override fun newTempFile(): File = File.createTempFile("rx-", ".part", tmp)

    override fun transferDirectory(): File = File(root, "transfers")

    override fun transferKey(): javax.crypto.SecretKey {
        val mac = javax.crypto.Mac.getInstance("HmacSHA256")
        mac.init(javax.crypto.spec.SecretKeySpec(localKey.encoded, "HmacSHA256"))
        return javax.crypto.spec.SecretKeySpec(mac.doFinal("nearclip-transfer-v1".toByteArray(Charsets.UTF_8)), "AES")
    }

    private fun restrict(f: File) {
        f.setReadable(false, false)
        f.setReadable(true, true)
        f.setWritable(false, false)
        f.setWritable(true, true)
    }
}
