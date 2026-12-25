package studio.ivlis.nearclip

import androidx.core.net.toUri
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.filters.SdkSuppress
import androidx.test.platform.app.InstrumentationRegistry
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.cancel
import org.junit.After
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import studio.ivlis.nearclip.runtime.FilesFolder
import studio.ivlis.nearclip.runtime.ReceivedFiles
import studio.ivlis.nearclip.runtime.SettingsStore
import java.io.File
import java.nio.file.Files
import kotlin.random.Random

/** Received files go to the folder the user chose (DESIGN §9.13), and none is lost or overwritten on the way. */
@RunWith(AndroidJUnit4::class)
@SdkSuppress(minSdkVersion = 29) // ContentResolver.wrap()
class ReceivedFilesTest {
    private val app = InstrumentationRegistry.getInstrumentation().targetContext
    private val dir = Files.createTempDirectory(app.cacheDir.toPath(), "received-files").toFile()
    private val scope = CoroutineScope(Dispatchers.Default)
    private val pair = TestPair(dir)
    private val content = Random(1).nextBytes(300_000)

    @After
    fun clean() {
        scope.cancel()
        pair.stop()
        dir.deleteRecursively()
    }

    private inner class Saving(authority: String = TestFolder.LOCAL) {
        val folder = TestFolder(app, File(dir, "folder"), authority)
        private val context = TestContext(app, folder)
        val settings = SettingsStore(context).also { s ->
            s.update { it.copy(filesFolder = FilesFolder(folder.tree.toString(), "Downloads", System.currentTimeMillis())) }
        }

        fun start() = ReceivedFiles(context, pair.phone, settings, scope)
    }

    private fun isSaved(name: String) = pair.file(name)?.savedTo != null

    @Test
    fun aFileGetsAFreeNameAndLeavesNearclip() {
        val before = pair.send("Before.txt", content)
        val saving = Saving()
        File(saving.folder.root, "Report.pdf").writeText("mine")
        saving.start()
        pair.send("Report.pdf", content)
        until("saved") { isSaved("Report.pdf") }
        assertEquals(setOf("Report.pdf", "Report (1).pdf"), saving.folder.names())
        assertEquals("mine", File(saving.folder.root, "Report.pdf").readText())
        assertArrayEquals(content, File(saving.folder.root, "Report (1).pdf").readBytes())
        val saved = pair.file("Report.pdf")!!
        assertEquals("Downloads", saved.savedIn)
        assertEquals(saving.folder.document("Report (1).pdf"), saved.savedTo!!.toUri())
        assertFalse(saved.inLibrary)
        // It had another name until it was complete.
        assertEquals(listOf("Report.pdf.part"), saving.folder.made)
        assertTrue("what came before stays where it is", pair.file(before.name)!!.inLibrary)
        assertNull(saving.settings.unfinishedFile)
    }

    @Test
    fun aFolderThatIsGoneOrFullLosesNothing() {
        val saving = Saving()
        val files = saving.start()
        saving.folder.root.deleteRecursively()
        pair.send("One.txt", content)
        until("failing") { files.failing.value }
        assertTrue(pair.file("One.txt")!!.inLibrary)

        saving.folder.root.mkdirs()
        saving.folder.full = true
        files.retry()
        until("tried again") { saving.folder.made.isNotEmpty() && saving.settings.unfinishedFile == null && saving.folder.names().isEmpty() }
        assertTrue(files.failing.value)
        assertTrue(pair.file("One.txt")!!.inLibrary)

        saving.folder.full = false
        pair.send("Two.txt", content)
        until("both saved") { isSaved("One.txt") && isSaved("Two.txt") && !files.failing.value }
        assertEquals(setOf("One.txt", "Two.txt"), saving.folder.names())
        assertArrayEquals(content, File(saving.folder.root, "One.txt").readBytes())
    }

    @Test
    fun oneFileTheFolderDoesNotTakeStopsNoOther() {
        val saving = Saving()
        saving.folder.refuses = { it.startsWith("Huge") }
        val files = saving.start()
        pair.send("Huge.iso", content)
        until("failing") { files.failing.value }
        pair.send("Small.txt", content)
        until("saved") { isSaved("Small.txt") && !files.failing.value }
        assertTrue(pair.file("Huge.iso")!!.inLibrary)
    }

    @Test
    fun whatNearclipLeftHalfWrittenGoesAtTheNextStart() {
        val saving = Saving()
        File(saving.folder.root, "Report.pdf.part").writeText("half")
        File(saving.folder.root, "Other.pdf.part").writeText("not ours")
        saving.settings.unfinishedFile = saving.folder.document("Report.pdf.part").toString()
        saving.start()
        until("deleted") { saving.settings.unfinishedFile == null }
        assertEquals(setOf("Other.pdf.part"), saving.folder.names())
    }

    /** Not every provider can rename. */
    @Test
    fun aCloudGetsTheNameAtOnce() {
        val saving = Saving("studio.ivlis.nearclip.test.cloud")
        val files = saving.start()
        saving.folder.full = true
        pair.send("Report.pdf", content)
        until("failing") { files.failing.value }
        assertEquals("half a file is none", emptySet<String>(), saving.folder.names())
        saving.folder.full = false
        files.retry()
        until("saved") { isSaved("Report.pdf") }
        assertEquals(setOf("Report.pdf"), saving.folder.made.toSet())
        assertArrayEquals(content, File(saving.folder.root, "Report.pdf").readBytes())
    }
}
