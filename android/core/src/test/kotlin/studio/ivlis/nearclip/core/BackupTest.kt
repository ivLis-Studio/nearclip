package studio.ivlis.nearclip.core

import kotlinx.serialization.json.JsonObjectBuilder
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.add
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put
import kotlinx.serialization.json.putJsonArray
import kotlinx.serialization.json.putJsonObject
import studio.ivlis.nearclip.core.crypto.B64u
import studio.ivlis.nearclip.core.crypto.Crypto
import studio.ivlis.nearclip.core.crypto.Hex
import studio.ivlis.nearclip.core.crypto.concat
import studio.ivlis.nearclip.core.crypto.u32
import studio.ivlis.nearclip.core.crypto.u64
import studio.ivlis.nearclip.core.crypto.utf8
import studio.ivlis.nearclip.core.engine.Backup
import studio.ivlis.nearclip.core.engine.BackupContents
import studio.ivlis.nearclip.core.engine.BackupError
import studio.ivlis.nearclip.core.engine.BackupException
import studio.ivlis.nearclip.core.engine.BackupWriter
import studio.ivlis.nearclip.core.engine.EngineEvent
import studio.ivlis.nearclip.core.engine.Msg
import studio.ivlis.nearclip.core.engine.NearclipEngine
import studio.ivlis.nearclip.core.engine.RestoreResult
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.model.ClipKind
import studio.ivlis.nearclip.core.model.ClipText
import studio.ivlis.nearclip.core.model.Formats
import studio.ivlis.nearclip.core.model.newId
import studio.ivlis.nearclip.core.pairing.PairingUri
import studio.ivlis.nearclip.core.proto.Plain
import studio.ivlis.nearclip.core.proto.Wire
import studio.ivlis.nearclip.core.proto.arr
import studio.ivlis.nearclip.core.proto.bool
import studio.ivlis.nearclip.core.proto.int
import studio.ivlis.nearclip.core.proto.long
import studio.ivlis.nearclip.core.proto.obj
import studio.ivlis.nearclip.core.proto.objects
import studio.ivlis.nearclip.core.proto.str
import studio.ivlis.nearclip.core.proto.strings
import java.io.ByteArrayOutputStream
import java.io.File
import java.io.InputStream
import java.util.Base64
import javax.crypto.Cipher
import javax.crypto.SecretKeyFactory
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.PBEKeySpec
import javax.crypto.spec.SecretKeySpec
import kotlin.random.Random
import kotlin.test.Test
import kotlin.test.assertContentEquals
import kotlin.test.assertEquals
import kotlin.test.assertFailsWith
import kotlin.test.assertFalse
import kotlin.test.assertNotEquals
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue

/** PROTOCOL §14.7: spec/backup-vectors.json, files that are cut off, changed or made by hand, and what restoring does. */
class BackupTest : EngineTest() {
    private val password = "correct horse"

    private fun error(bytes: ByteArray, password: String = this.password): BackupError? =
        try { Backup.read(password) { bytes.inputStream() }; null } catch (e: BackupException) { e.error }

    private fun Node.backUp(images: Boolean = true): ByteArray =
        ByteArrayOutputStream().also { engine.writeBackup(it, password, images) }.toByteArray()

    private fun Node.restore(bytes: ByteArray, password: String = this@BackupTest.password): RestoreResult =
        engine.restoreBackup(Backup.read(password) { bytes.inputStream() })

    private fun Node.image(seed: Int, size: Int = 3_000): Clip = assertNotNull(engine.sendImage(Random(seed).nextBytes(size), "image/png").clip)

    // ---- files made by hand ----

    private fun json(build: JsonObjectBuilder.() -> Unit) = Plain.json(buildJsonObject(build))

    private val manifest = json { put("t", "backup"); put("v", 1); put("created", 7) }

    private fun end(items: Int) = json { put("t", "end"); put("clips", items) }

    private fun text(id: String = newId(), text: String = "text $id", more: JsonObjectBuilder.() -> Unit = {}, clip: JsonObjectBuilder.() -> Unit = {}) = json {
        put("t", "clip")
        putJsonObject("clip") { put("id", id); put("ts", 5); put("src", newId()); put("kind", "text"); put("text", text); clip() }
        put("at", 5)
        more()
    }

    private fun image(id: String, bytes: ByteArray, size: Long = bytes.size.toLong()) = json {
        put("t", "clip")
        putJsonObject("clip") {
            put("id", id); put("ts", 5); put("src", newId()); put("kind", "image"); put("mime", "image/png"); put("size", size); put("sha", Hex.encode(Crypto.sha256(bytes)))
        }
    }

    private val salt = ByteArray(16) { it.toByte() }

    private fun header(iterations: Any = 1, salt: ByteArray = this.salt, kdf: String = "pbkdf2-sha256") =
        """{"kdf":"$kdf","iterations":$iterations,"salt":"${B64u.encode(salt)}"}""".utf8

    /** Sealed with the cipher itself, so that the engine's writer and reader cannot agree on a mistake. */
    private fun file(vararg records: ByteArray, header: ByteArray = header()): ByteArray {
        val key = SecretKeyFactory.getInstance("PBKDF2WithHmacSHA256").generateSecret(PBEKeySpec(password.toCharArray(), salt, 1, 256)).encoded
        val sealed = records.withIndex().map { (n, plain) ->
            val c = Cipher.getInstance("AES/GCM/NoPadding")
            c.init(Cipher.ENCRYPT_MODE, SecretKeySpec(key, "AES"), GCMParameterSpec(128, concat(ByteArray(4), u64(n.toLong()))))
            c.updateAAD(header)
            c.doFinal(plain).let { concat(u32(it.size.toLong()), it) }
        }
        return concat("NCBK".utf8, byteArrayOf(1), u32(header.size.toLong()), header, *sealed.toTypedArray())
    }

    // ---- reading ----

    @Test
    fun everyFileOfTheVectorsGivesItsItemsOrItsError() {
        val vectors = Wire.parseObject(File(System.getProperty("nearclip.backupVectors") ?: "../../spec/backup-vectors.json").readText())
        val cases = assertNotNull(vectors.arr("cases")).objects()
        assertTrue(cases.size >= 12)
        for (case in cases) {
            val bytes = Base64.getDecoder().decode(case.str("file"))
            val out = assertNotNull(case.obj("out"))
            val name = case.str("name")
            assertEquals(out.str("error"), error(bytes, assertNotNull(case.str("password")))?.wire, name)
            if (out.str("error") != null) continue
            val opened = Backup.read(assertNotNull(case.str("password"))) { bytes.inputStream() }
            val told = assertNotNull(out.obj("manifest"))
            assertEquals(told.long("created"), opened.created)
            assertEquals(listOf(told.int("clips"), told.int("pinned"), told.int("images")), opened.contents.let { listOf(it.items, it.pinned, it.images) })
            val a = Node("Restores $name")
            val entries = assertNotNull(out.arr("clips")).objects()
            assertEquals(RestoreResult(entries.size, 0, 0), a.engine.restoreBackup(opened))
            for (e in entries) {
                val want = assertNotNull(e.obj("clip"))
                val got = assertNotNull(a.stored(assertNotNull(want.str("id"))))
                assertEquals(want, got.copy(historyFor = null).wireJson(a.engine.formats(got)))
                assertEquals(e.long("at"), got.orderingTs)
                assertEquals((e.obj("pin")?.bool("pinned") ?: false) to (e.obj("pin")?.long("ts") ?: 0), got.pinned to got.pinTs)
                assertEquals(e.obj("folder")?.str("name").orEmpty() to (e.obj("folder")?.long("ts") ?: 0), got.folder to got.folderTs)
                assertEquals(listOf("title", "imageText", "srcName", "srcPlatform").map(e::str), listOf(got.title, got.imageText, got.sourceName, got.sourcePlatform))
                e.str("blob")?.let { assertContentEquals(Base64.getDecoder().decode(it), a.engine.blobFile(got).readBytes()) }
            }
        }
    }

    @Test
    fun aFileThatIsCutOffOrChangedAnywhereIsNoBackup() {
        val picture = Random(1).nextBytes(500)
        val id = newId()
        val whole = file(manifest, text(), image(id, picture), Plain.chunk(id, 0, picture), text(), end(3))
        assertNull(error(whole))
        val firstRecord = 9 + header().size
        for (length in whole.indices) {
            val want = if (length < 9) BackupError.FORMAT else BackupError.DAMAGED
            assertEquals(want, error(whole.copyOf(length)), "cut off at $length")
        }
        for (at in whole.indices) {
            val got = error(whole.copyOf().also { it[at] = (it[at].toInt() xor 1).toByte() })
            when {
                at < 4 -> assertEquals(BackupError.FORMAT, got)
                at == 4 -> assertEquals(BackupError.VERSION, got)
                // A changed salt gives another key, and a changed length moves everything behind it.
                at < firstRecord + 4 + manifest.size + 16 -> assertTrue(got == BackupError.PASSWORD || got == BackupError.DAMAGED, "changed at $at")
                else -> assertEquals(BackupError.DAMAGED, got, "changed at $at")
            }
        }
        assertEquals(BackupError.DAMAGED, error(whole + 0))
        assertEquals(BackupError.PASSWORD, error(whole, "Correct horse"))
        assertEquals(BackupError.PASSWORD, error(whole, ""))
    }

    @Test
    fun recordsThatMakeNoSenseAreDamage() {
        val id = newId()
        val picture = Random(2).nextBytes(Plain.CHUNK_SIZE + 10)
        val first = Plain.chunk(id, 0, picture, 0, Plain.CHUNK_SIZE)
        val second = Plain.chunk(id, 1, picture, Plain.CHUNK_SIZE, 10)
        assertNull(error(file(manifest, image(id, picture), first, second, end(1))))
        val bad = mapOf(
            "nothing" to file(), "no manifest" to file(end(0)), "no end" to file(manifest), "an item first" to file(text(), manifest, end(1)),
            "a wrong count" to file(manifest, text(), end(2)), "something after the end" to file(manifest, end(0), text()), "two ends" to file(manifest, end(0), end(0)),
            "a chunk of nothing" to file(manifest, first, end(0)), "a chunk of a text" to file(manifest, text(id), Plain.chunk(id, 0, ByteArray(5)), end(1)),
            "another id" to file(manifest, image(newId(), picture), first, second, end(1)), "chunks out of order" to file(manifest, image(id, picture), second, first, end(1)),
            "a chunk twice" to file(manifest, image(id, picture), first, first, second, end(1)), "a chunk too few" to file(manifest, image(id, picture), first, end(1)),
            "no chunk" to file(manifest, image(id, picture), text(), end(2)), "too many bytes" to file(manifest, image(id, picture), first, second, Plain.chunk(id, 2, ByteArray(1)), end(1)),
            "other bytes" to file(manifest, image(id, picture), first, Plain.chunk(id, 1, ByteArray(10)), end(1)),
            "a size that is not kept" to file(manifest, image(id, picture, size = Long.MAX_VALUE), first, second, end(1)),
            "a negative size" to file(manifest, image(id, picture, size = -1), first, second, end(1)),
            "an empty chunk" to file(manifest, image(id, ByteArray(0)), first.copyOf(Plain.CHUNK_HEADER), end(1)),
            "no clip" to file(manifest, json { put("t", "clip") }, end(1)), "no kind" to file(manifest, json { put("t", "clip"); putJsonObject("clip") {} }, end(1)),
            "no JSON" to file(manifest, concat(byteArrayOf(1), "{\"t\":".utf8), end(0)), "a list" to file(manifest, concat(byteArrayOf(1), "[]".utf8), end(0)),
            "no iterations" to file(manifest, end(0), header = header(iterations = 0)), "too many" to file(manifest, end(0), header = header(iterations = 5_000_001)),
            "words" to file(manifest, end(0), header = header(iterations = "\"1\"")), "a short salt" to file(manifest, end(0), header = header(salt = ByteArray(7))),
            "a long salt" to file(manifest, end(0), header = header(salt = ByteArray(65))), "another function" to file(manifest, end(0), header = header(kdf = "none")),
            "no header" to file(manifest, end(0), header = "{}".utf8), "a long header" to file(manifest, end(0), header = header() + ByteArray(5_000) { ' '.code.toByte() }),
            "a header that is none" to file(manifest, end(0), header = "x".utf8),
        )
        for ((name, bytes) in bad) assertEquals(BackupError.DAMAGED, error(bytes), name)
        // The size of a record is checked before anything of it is read.
        val start = file()
        for (size in listOf(0L, 16L, 17_825_793L, 0xFFFFFFFFL)) assertEquals(BackupError.DAMAGED, error(concat(start, u32(size), ByteArray(20))), "a record of $size")
        // What a later version adds is left alone.
        val later = file(manifest, json { put("t", "settings") }, byteArrayOf(9, 9), manifest, text(id), end(1))
        assertEquals(BackupContents(1, 0, 0, 0), Backup.read(password) { later.inputStream() }.contents)
    }

    @Test
    fun itemsOfAHandMadeFileAreCheckedLikeMessages() {
        val a = Node("Careful phone")
        val (plain, future, unpinned, hologram, long) = List(5) { newId() }
        val huge = 1L shl 53
        val result = a.restore(file(
            manifest,
            text(plain, "no link", more = {
                put("title", "Not a link"); put("imageText", "Not an image"); put("srcName", "x".repeat(500)); put("srcPlatform", "y".repeat(500))
                putJsonObject("pin") { put("pinned", true); put("ts", huge) }
                putJsonObject("folder") { put("name", "A\n\u202Efolder" + "z".repeat(99)); put("ts", 9) }
                putJsonObject("keywords") { putJsonArray("words") { add("#a\nword"); add(7); repeat(9) { add("$it") } }; put("ts", 9) }
            }, clip = { put("app", "  Safari\n"); put("html", "x".repeat(Formats.MAX_BYTES + 1)); put("rtf", "e30"); put("receipt", true) }),
            text(future, "https://example.com", more = { put("at", Long.MAX_VALUE); put("title", " A\ttitle ") }),
            text(unpinned, "a folder and keywords without a time", more = {
                put("at", -5); putJsonObject("folder") { put("name", "None") }; putJsonObject("keywords") { putJsonArray("words") { add("none") } }
            }),
            text(hologram, clip = { put("kind", "hologram") }), text(long, "x".repeat(Clip.MAX_TEXT_BYTES + 1)), text("nonsense"),
            text(text = "482915", clip = { put("otp", true) }), text(text = "4242 4242 4242 4242", clip = { put("sensitive", "card") }),
            end(8),
        ))
        assertEquals(RestoreResult(3, 0, 5), result)
        val p = assertNotNull(a.stored(plain))
        assertEquals(listOf(null, null, Formats(null, "e30"), "Safari"), listOf(p.title, p.imageText, a.engine.formats(p), p.app))
        assertTrue(p.pinned && p.pinTs == 1L && !p.receipt && p.sourceName?.length == 64 && p.sourcePlatform?.length == 16)
        assertEquals("A folder" + "z".repeat(32) to 9L, p.folder to p.folderTs)
        assertEquals(listOf("a word", "0", "1", "2", "3", "4", "5", "6") to 9L, p.keywords to p.keywordsTs)
        val f = assertNotNull(a.stored(future))
        assertTrue(f.orderingTs <= System.currentTimeMillis())
        assertEquals("A title", f.title)
        assertEquals(listOf(0L, "", 0L, emptyList<String>(), 0L), a.stored(unpinned)?.let { listOf(it.orderingTs, it.folder, it.folderTs, it.keywords, it.keywordsTs) })
    }

    @Test
    fun theBeginningTellsWhetherItIsABackup() {
        fun probe(bytes: ByteArray) = try { Backup.probe { bytes.inputStream() }; null } catch (e: BackupException) { e.error }
        val good = file(manifest, end(0))
        assertNull(probe(good))
        assertNull(probe(good.copyOf(good.size - 5)), "only all of the file tells what is missing")
        assertEquals(BackupError.FORMAT, probe("NCBK".utf8))
        assertEquals(BackupError.FORMAT, probe("PDF-1.7 and so on".utf8))
        assertEquals(BackupError.VERSION, probe(good.clone().also { it[4] = 2 }))
        assertEquals(BackupError.DAMAGED, probe(file(manifest, end(0), header = header(kdf = "scrypt"))))
    }

    /** Closing the sheet of the app does not wait for the rest of a large file. */
    @Test
    fun checkingABackupCanBeStopped() {
        val bytes = file(manifest, text(), text(), end(2))
        val read = ArrayList<Long>()
        Backup.read(password, { read.add(it) }) { bytes.inputStream() }
        assertEquals(2, read.size)
        assertTrue(read[0] < read[1] && read[1] < bytes.size)
        assertFailsWith<InterruptedException> { Backup.read(password, { throw InterruptedException() }) { bytes.inputStream() } }
    }

    // ---- writing ----

    @Test
    fun aBackupHasTheHistoryWithoutItsSecrets() {
        val a = Node("Mac")
        val b = Node("Phone")
        pairQr(a, b)
        val link = assertNotNull(a.engine.sendText("https://example.com/a", app = "Safari").clip)
        a.engine.setTitle(link.id, "Example")
        a.engine.setLinkPicture(link.id, byteArrayOf(0xFF.toByte(), 0xD8.toByte(), 0xFF.toByte()))
        val rich = assertNotNull(a.engine.sendText("rich", html = "<b>rich</b>", rtf = B64u.encode("{\\rtf1 rich}".utf8)).clip)
        val image = a.image(1, 2 * Plain.CHUNK_SIZE + 7)
        a.engine.storeImageText("Invoice", image.id)
        val snippet = assertNotNull(a.engine.saveSnippet("Baker Street").clip)
        a.engine.setFolder(listOf(snippet.id), "Addresses")
        a.engine.setKeywords(listOf(snippet.id), listOf("home"))
        val hand = assertNotNull(a.engine.sendText("by hand", recipient = b.id, requestReceipt = true).clip)
        a.engine.sendText("482915", otp = true)
        a.engine.sendText("4242 4242 4242 4242", detectSensitive = true)
        a.engine.sendText("x".repeat(Clip.MAX_TEXT_BYTES + 1))
        a.engine.leaveGroup() // the history of the group it was in is still its history
        val progress = ArrayList<Float>()
        val out = ByteArrayOutputStream()
        val contents = a.engine.writeBackup(out, password) { progress.add(it) }
        assertEquals(BackupContents(5, 1, 1, 2L * Plain.CHUNK_SIZE + 7), contents)
        assertEquals(contents, a.engine.backupContents())
        assertEquals(BackupContents(4, 1, 0, 0), a.engine.backupContents(includeImages = false))
        assertEquals(1f, progress.last())
        assertEquals(progress.sorted(), progress)
        assertEquals(BackupContents(4, 1, 0, 0), Backup.read(password) { a.backUp(images = false).inputStream() }.contents)

        // Read without the engine's reader.
        val bytes = out.toByteArray()
        val length = bytes[8].toInt()
        val head = bytes.copyOfRange(9, 9 + length)
        val info = Wire.parseObject(head)
        assertEquals(listOf("kdf", "iterations", "salt"), info.keys.toList())
        assertEquals(600_000, info.int("iterations"))
        val key = SecretKeyFactory.getInstance("PBKDF2WithHmacSHA256").generateSecret(PBEKeySpec(password.toCharArray(), B64u.decode(assertNotNull(info.str("salt"))), 600_000, 256)).encoded
        val records = ArrayList<ByteArray>()
        bytes.inputStream(9 + length, bytes.size).let { input ->
            while (input.available() > 0) {
                val sealed = input.readNBytes(java.nio.ByteBuffer.wrap(input.readNBytes(4)).int)
                val c = Cipher.getInstance("AES/GCM/NoPadding")
                c.init(Cipher.DECRYPT_MODE, SecretKeySpec(key, "AES"), GCMParameterSpec(128, concat(ByteArray(4), u64(records.size.toLong()))))
                c.updateAAD(head)
                records.add(c.doFinal(sealed))
            }
        }
        val messages = records.filter { it[0] == Plain.TYPE_JSON }.map { Wire.parseObject(it, 1) }
        assertEquals(listOf("backup") + List(5) { "clip" } + "end", messages.map { it.str("t") })
        assertEquals(listOf("1", "cli", "5", "1", "1"), listOf("v", "platform", "clips", "pinned", "images").map { (messages[0][it] as JsonPrimitive).content })
        assertEquals(5, messages.last().int("clips"))
        val entries = messages.drop(1).dropLast(1).associateBy { it.obj("clip")?.str("id") }
        assertEquals(setOf(link, rich, image, snippet, hand).map { it.id }.toSet(), entries.keys)
        assertTrue(entries.values.none { e -> assertNotNull(e.obj("clip")).keys.any { it in listOf("historyFor", "recipients", "receipt") } })
        assertEquals(setOf("t", "clip", "at", "srcName", "srcPlatform"), entries[rich.id]?.keys, "nothing without a value")
        assertEquals("Example" to "Safari", entries[link.id]?.let { it.str("title") to it.obj("clip")?.str("app") })
        assertEquals(setOf("t", "clip", "at", "title", "srcName", "srcPlatform"), entries[link.id]?.keys, "the picture of a link is in no backup")
        assertEquals(listOf("home") to a.stored(snippet.id)?.keywordsTs, entries[snippet.id]?.obj("keywords")?.let { it.arr("words")?.strings() to it.long("ts") })
        val chunks = records.filter { it[0] == Plain.TYPE_CHUNK }
        assertEquals(3, chunks.size)
        assertEquals(image.id, Wire.parseObject(records[records.indexOf(chunks[0]) - 1], 1).obj("clip")?.str("id"), "the chunks come right after their image")
    }

    @Test
    fun aPictureThatCannotBeReadDoesNotCostTheRest() {
        val a = Node("Mac")
        val good = a.image(1)
        val bad = a.image(2)
        a.copy("text")
        File(a.dir, "blobs/${bad.id}.png").apply { writeBytes(readBytes().also { it[it.size - 1] = (it[it.size - 1].toInt() xor 1).toByte() }) }
        val contents = a.engine.writeBackup(ByteArrayOutputStream(), password)
        assertEquals(2 to 1, contents.items to contents.images)
        val b = Node("Phone")
        assertEquals(RestoreResult(2, 0, 0), b.restore(a.backUp()))
        assertContentEquals(Random(1).nextBytes(3_000), b.engine.blobFile(assertNotNull(b.stored(good.id))).readBytes())
    }

    /** Control characters take six bytes each in JSON, so a text can be a clip and still not fit a record with its formats. */
    @Test
    fun anItemThatDoesNotFitARecordLosesItsFormatsFirst() {
        val out = ByteArrayOutputStream()
        val writer = BackupWriter(out, password, iterations = 1)
        val fits = Clip(newId(), 5, newId(), ClipKind.TEXT, ClipText("\u0001".repeat(2_500_000)), groupId = "")
        writer.begin(7, "1.7.0", "cli", BackupContents(1, 0, 0, 0))
        assertTrue(writer.item(fits, Formats(html = "\u0001".repeat(1_500_000)), null))
        assertFalse(writer.item(fits.copy(id = newId(), body = ClipText("\u0001".repeat(4_000_000))), Formats.NONE, null))
        writer.end()
        val a = Node("Phone")
        assertEquals(RestoreResult(1, 0, 0), a.restore(out.toByteArray()))
        assertEquals(fits.text to Formats.NONE, a.stored(fits.id)?.let { it.text to a.engine.formats(it) })
    }

    // ---- restoring ----

    @Test
    fun whatIsHereAlreadyIsKnownAndGetsPinned() {
        val a = Node("Old Mac")
        val b = Node("New Mac")
        val pinned = a.copy("An address\r\n")
        a.engine.setPinned(pinned.id, true)
        a.engine.setFolder(listOf(pinned.id), "Addresses")
        val picture = a.image(1)
        val plain = a.copy("plain")
        val bytes = a.backUp()
        assertEquals(RestoreResult(0, 3, 0), a.restore(bytes), "everything is still here")
        // The same content under other ids; the copy that is pinned already stands for the others.
        val copied = b.copy("An address")
        val same = b.image(1)
        val twice = b.copy("plain")
        b.engine.setPinned(twice.id, true)
        b.copy("plain")
        val peer = RawPeer(b, Msg.FEATURES)
        peer.next("inv")
        assertEquals(RestoreResult(0, 3, 0), b.restore(bytes))
        assertEquals(setOf(copied.id, twice.id), b.history().filter { it.pinned }.map { it.id }.toSet())
        assertNull(b.stored(picture.id))
        assertNotNull(b.stored(same.id))
        assertNull(b.stored(plain.id))
        assertEquals("Addresses", b.stored(copied.id)?.folder)
        assertEquals(listOf(copied.id), ids(peer.next("pin"), "items"))
        assertEquals(listOf(copied.id), ids(peer.next("folder"), "items"))
        // A folder that was changed after the backup stays.
        b.engine.setFolder(listOf(copied.id), "")
        assertEquals(RestoreResult(0, 3, 0), b.restore(bytes))
        assertEquals("", b.stored(copied.id)?.folder)
    }

    @Test
    fun whatIsHereGetsKeywordsOnlyWhenItNeverHadAny() {
        val a = Node("Old Mac")
        for (text in listOf("never had any", "had some once", "not pinned")) a.engine.setKeywords(listOf(a.copy(text).id), listOf("from the backup"))
        a.engine.setPinned(a.history().first { it.text == "not pinned" }.id, false)
        val b = Node("New Mac")
        val (never, once, unpinned) = listOf("never had any", "had some once", "not pinned").map { b.copy(it).id }
        b.engine.setPinned(never, true)
        b.engine.setKeywords(listOf(once), listOf("a word"))
        b.engine.setKeywords(listOf(once), emptyList())
        val peer = RawPeer(b, Msg.FEATURES).connected()
        assertEquals(RestoreResult(0, 3, 0), b.restore(a.backUp()))
        assertEquals(listOf(listOf("from the backup"), emptyList(), emptyList()), listOf(never, once, unpinned).map { b.stored(it)?.keywords })
        assertEquals(listOf(never), peer.drain().items("keywords").map { it.str("id") })
    }

    @Test
    fun anItemThatWasDeletedComesBackAsANewOne() {
        val a = Node("Mac")
        val peer = RawPeer(a, Msg.FEATURES)
        peer.next("inv")
        val snippet = assertNotNull(a.engine.saveSnippet("Baker Street").clip)
        val image = a.image(1)
        val bytes = a.backUp()
        a.engine.delete(listOf(snippet.id, image.id))
        a.until("deleted") { a.history().isEmpty() }
        peer.drain()
        val started = System.currentTimeMillis()
        assertEquals(RestoreResult(2, 0, 0), a.restore(bytes))
        val back = assertNotNull(a.history().singleOrNull { it.snippet })
        val picture = assertNotNull(a.history().singleOrNull { it.isImage })
        assertNotEquals(snippet.id, back.id)
        assertTrue(back.pinned && back.pinTs >= started && back.orderingTs == snippet.orderingTs)
        assertNotEquals(image.id, picture.id)
        assertContentEquals(Random(1).nextBytes(3_000), a.engine.blobFile(picture).readBytes())
        assertFalse(File(a.dir, "blobs/${image.id}.png").exists())
        val sent = peer.drain().filter { it.str("t") == "clip" }
        assertEquals(listOf(back.id to back.pinTs), sent.map { it.obj("clip")?.str("id") to it.obj("pin")?.long("ts") })
        assertEquals(RestoreResult(0, 2, 0), a.restore(bytes), "it is known by its content now")
        a.engine.delete(listOf(back.id))
        a.until("deleted again") { a.stored(back.id) == null }
    }

    /** Two devices that were apart: one deleted an item, the other restored it later and only then hears of the deletion. */
    @Test
    fun aDeletionFromBeforeTheRestoreDoesNotTakeTheItemAway() {
        val a = Node("Old Mac")
        val snippet = assertNotNull(a.engine.saveSnippet("Baker Street").clip)
        val image = a.image(1)
        val b = Node("New Mac")
        b.restore(a.backUp())
        val before = System.currentTimeMillis() - 60_000
        val peer = RawPeer(b, Msg.FEATURES)
        val watcher = RawPeer(b, Msg.FEATURES)
        for (p in listOf(peer, watcher)) p.next("inv")
        fun deletion(type: String, key: String, id: String, ts: Long) = buildJsonObject {
            put("t", type)
            put(key, kotlinx.serialization.json.JsonArray(listOf(buildJsonObject { put("id", id); put("ts", ts) })))
        }
        peer.send(deletion("inv", "dels", snippet.id, before))
        peer.send(deletion("del", "items", image.id, before))
        b.until("both deletions are known") { b.stored(snippet.id) == null && b.stored(image.id) == null }
        val (text, picture) = b.history().partition { it.isText }.let { (t, i) -> t.single() to i.single() }
        assertTrue(text.snippet && text.pinned && text.pinTs > before && !text.keptHere)
        assertTrue(picture.keptHere)
        assertContentEquals(Random(1).nextBytes(3_000), b.engine.blobFile(picture).readBytes())
        assertEquals(listOf(text.id), watcher.drain().filter { it.str("t") == "clip" }.map { it.obj("clip")?.str("id") }, "the pinned one goes out again")
        b.restart()
        RawPeer(b, Msg.FEATURES, id = peer.id).run {
            next("inv")
            send(deletion("del", "items", text.id, before))
        }
        b.until("nobody knew the new id before, so this deletion counts even from a clock that is behind") { b.stored(text.id) == null }
        assertEquals(listOf(picture.id), b.history().map { it.id })
        b.engine.delete(listOf(picture.id))
        b.until("and one from here") { b.history().isEmpty() }
    }

    /** The picture of a link is in no backup, but one can come from another device before the link gets its new id. */
    @Test
    fun aLinkTakesItsPictureAlongToItsNewId() {
        val a = Node("Old Mac")
        val link = a.copy("https://example.com/a")
        val picture = byteArrayOf(0xFF.toByte(), 0xD8.toByte(), 0xFF.toByte()) + Random(1).nextBytes(500)
        a.engine.setPinned(link.id, true)
        a.engine.setLinkPicture(link.id, picture)
        val b = Node("New Mac")
        b.restore(a.backUp())
        assertNull(assertNotNull(b.stored(link.id)).linkPicture)
        b.engine.setLinkPicture(link.id, picture)
        val peer = RawPeer(b, Msg.FEATURES).connected()
        peer.send(message("del", listOf(item("id" to link.id, "ts" to System.currentTimeMillis() - 60_000))))
        b.until("deleted under the old id") { b.stored(link.id) == null }
        val back = b.history().single()
        assertContentEquals(picture, b.engine.linkPicture(back))
        assertEquals(listOf("${back.id}.link"), File(b.dir, "blobs").list().orEmpty().toList())
        assertEquals(back.id, peer.next("linkpic").str("id"))
    }

    @Test
    fun restoredHistoryStaysHereUntilItIsPinned() {
        val a = Node("Old Mac")
        val link = a.copy("https://example.com/a")
        val image = a.image(1)
        val b = Node("New Mac")
        assertEquals(RestoreResult(2, 0, 0), b.restore(a.backUp()))
        val peer = RawPeer(b, Msg.FEATURES)
        assertTrue(ids(peer.next("inv"), "clips").isEmpty())
        peer.send(Msg.want(listOf(link.id, image.id)))
        b.engine.setTitle(link.id, "Example")
        b.engine.storeImageText("Invoice", image.id)
        b.engine.setFolder(listOf(link.id, image.id), "Work")
        assertTrue(peer.drain(want = listOf(link.id, image.id)).none { it.str("t") in listOf("clip", "title", "imgtext", "folder", "pin") })
        b.restart()
        assertTrue(b.history().all { it.restoredAt > 0 && it.keptHere })

        val again = RawPeer(b, Msg.FEATURES)
        assertTrue(ids(again.next("inv"), "clips").isEmpty())
        b.engine.setPinned(link.id, true)
        val clip = again.next("clip")
        assertEquals(listOf("https://example.com/a", "Work", "true", "false"),
            listOf(clip.obj("clip")?.str("text"), clip.obj("folder")?.str("name"), clip.obj("pin")?.bool("pinned").toString(), clip.bool("live").toString()))
        assertEquals("Example", again.next("title").arr("items")?.objects()?.single()?.str("title"))
        b.engine.setPinned(image.id, true)
        assertEquals("Invoice", again.next("imgtext").arr("items")?.objects()?.single()?.str("text"))
        assertEquals(1, again.chunks)
        b.engine.setPinned(link.id, false)
        assertEquals(listOf(link.id), ids(again.next("pin"), "items"), "from now on it is like any other")
        assertEquals(setOf(link.id, image.id), ids(RawPeer(b, Msg.FEATURES).next("inv"), "clips").toSet())
    }

    @Test
    fun pinnedItemsReachTheOtherDevicesLikeSnippets() {
        val a = Node("Old Mac")
        val pinned = a.copy("Baker Street")
        a.engine.setFolder(listOf(pinned.id), "Addresses")
        a.engine.setKeywords(listOf(pinned.id), listOf("home"))
        a.copy("plain")
        val bytes = a.backUp()
        val b = Node("New Mac")
        val c = Node("Phone")
        // The phone asked for new copies only, and what is restored now is new to it.
        c.engine.joinWithUri(PairingUri.parse(b.engine.createTicket().uri)!!, includeHistory = false)
        for (n in listOf(b, c)) n.await<EngineEvent.PeerUp>("up") { it is EngineEvent.PeerUp }
        c.engine.sendText("copied on the phone")
        b.clip("copied on the phone")
        val order = b.engine.clipboardOrder()
        assertEquals(RestoreResult(2, 0, 0), b.restore(bytes))
        val got = c.clip("Baker Street")
        assertFalse(got.live || got.apply)
        assertEquals(Triple(true, a.stored(pinned.id)?.pinTs, "Addresses"), Triple(got.clip.pinned, got.clip.pinTs, got.clip.folder))
        assertEquals(listOf("home") to a.stored(pinned.id)?.keywordsTs, got.clip.keywords to got.clip.keywordsTs)
        assertEquals(order, b.engine.clipboardOrder(), "restoring is no clipboard action")
        b.engine.sendText("after it")
        c.clip("after it")
        assertTrue(c.history().none { it.text == "plain" })
    }

    @Test
    fun restoredItemsAreAsOldAsTheirReturn() {
        var skew = 0L
        val clock = { System.currentTimeMillis() + skew }
        val a = Node("Mac", clock = clock)
        val old = a.copy("from long ago")
        val bytes = a.backUp()
        skew = 100 * NearclipEngine.DAY
        val b = Node("New Mac", clock = clock)
        b.copy("cleared")
        b.engine.clearHistory()
        b.until("cleared") { b.history().isEmpty() }
        skew += 60 * 60_000L
        assertEquals(RestoreResult(1, 0, 0), b.restore(bytes))
        assertEquals(old.orderingTs, b.stored(old.id)?.orderingTs)
        skew += 29 * NearclipEngine.DAY
        b.restart()
        assertNotNull(b.stored(old.id), "neither the marker nor the retention of 30 days removes it")
        // A clear from before it was restored, by a device that was away.
        val peer = RawPeer(b, Msg.FEATURES)
        peer.send(buildJsonObject { put("t", "clear"); put("id", newId()); put("ageMs", 29 * NearclipEngine.DAY + 30 * 60_000L) })
        peer.drain()
        assertNotNull(b.stored(old.id))
        skew += 2 * NearclipEngine.DAY
        b.until("30 days after its return") { b.history().isEmpty() }

        assertEquals(1, b.restore(bytes).added)
        peer.send(buildJsonObject { put("t", "clear"); put("id", newId()); put("ageMs", 0) })
        b.until("a later clear includes it") { b.history().isEmpty() }
    }

    @Test
    fun restoredItemsDoNotPushOutTheOthers() {
        var skew = 0L
        val clock = { System.currentTimeMillis() + skew }
        val a = Node("Mac", clock = clock)
        val old = List(8) { skew += 1_000; a.copy("old $it") }
        val bytes = a.backUp()
        val b = Node("Phone", clock = clock, tune = { it.copy(maxTexts = 5) })
        val own = List(5) { skew += 1_000; b.copy("own $it") }
        assertEquals(8, b.restore(bytes).added)
        assertEquals((own + old.takeLast(5)).map { it.text }.toSet(), b.history().map { it.text }.toSet())
        skew += 1_000
        b.copy("own 5")
        assertEquals(10, b.history().size)
        assertNull(b.stored(own[0].id))
    }

    @Test
    fun theSameContentIsInABackupOnce() {
        val a = Node("Mac")
        val pinned = a.copy("copied often")
        a.engine.setPinned(pinned.id, true)
        a.copy("copied often\n")
        repeat(3) { a.image(1) }
        val newest = a.history().first { it.isImage }
        a.engine.storeImageText("Invoice", newest.id)
        assertEquals(BackupContents(2, 1, 1, 3_000), a.engine.backupContents())
        a.engine.rename("Studio")
        val b = Node("Phone")
        b.engine.setReadsImageText(false)
        assertEquals(RestoreResult(2, 0, 0), b.restore(a.backUp()))
        assertEquals(setOf(pinned.id, newest.id), b.history().map { it.id }.toSet())
        assertEquals(setOf("Studio"), b.history().map { it.sourceName }.toSet(), "the name the device has now")
        assertNull(b.stored(newest.id)?.imageText, "text in images is not searched on this phone")
    }

    /** The file can go away between checking and restoring, on a USB stick for example. */
    @Test
    fun aFileThatGoesAwayHalfWayIsRestoredTheNextTime() {
        val a = Node("Mac")
        repeat(3) { a.image(it, 200_000) }
        val bytes = a.backUp()
        val b = Node("Phone")
        var gone = false
        val opened = Backup.read(password) { (if (gone) bytes.copyOf(bytes.size - 150_000) else bytes).inputStream() }
        gone = true
        assertEquals(BackupError.DAMAGED, assertFailsWith<BackupException> { b.engine.restoreBackup(opened) }.error)
        assertEquals(2, b.history().size)
        gone = false
        assertEquals(RestoreResult(1, 2, 0), b.engine.restoreBackup(opened))
        // Another file under the same name.
        val other = Backup.read(password) { (if (gone) a.backUp() else bytes).inputStream() }
        gone = true
        assertFailsWith<BackupException> { b.engine.restoreBackup(other) }
        assertFailsWith<java.io.IOException> { Backup.read(password) { object : InputStream() { override fun read() = throw java.io.IOException("unplugged") } } }
    }

    @Test
    fun aBackupNeedsAPassword() {
        val a = Node("Mac")
        val out = ByteArrayOutputStream()
        assertFailsWith<IllegalArgumentException> { a.engine.writeBackup(out, "") }
        assertEquals(0, out.size())
        // Composed and decomposed letters are the same password.
        a.copy("text")
        val file = ByteArrayOutputStream().also { a.engine.writeBackup(it, "비밀번호 é") }.toByteArray()
        assertNull(error(file, java.text.Normalizer.normalize("비밀번호 é", java.text.Normalizer.Form.NFD)))
    }
}
