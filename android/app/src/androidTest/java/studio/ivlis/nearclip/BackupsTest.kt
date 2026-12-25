package studio.ivlis.nearclip

import android.net.Uri
import androidx.compose.foundation.text.input.setTextAndPlaceCursorAtEnd
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.filters.SdkSuppress
import androidx.test.platform.app.InstrumentationRegistry
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.cancel
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import studio.ivlis.nearclip.core.engine.BackupContents
import studio.ivlis.nearclip.core.engine.NearclipEngine
import studio.ivlis.nearclip.core.engine.RestoreResult
import studio.ivlis.nearclip.runtime.BackupStep
import studio.ivlis.nearclip.runtime.Backups
import studio.ivlis.nearclip.runtime.SettingsStore
import java.io.File
import java.nio.file.Files
import kotlin.random.Random

/** Backing up into a document and restoring from it, step by step (DESIGN §9.11). */
@RunWith(AndroidJUnit4::class)
@SdkSuppress(minSdkVersion = 29) // ContentResolver.wrap()
class BackupsTest {
    private val app = InstrumentationRegistry.getInstrumentation().targetContext
    private val dir = Files.createTempDirectory(app.cacheDir.toPath(), "backups").toFile()
    // One after the other, like the main thread.
    @OptIn(ExperimentalCoroutinesApi::class)
    private val scope = CoroutineScope(Dispatchers.Default.limitedParallelism(1))
    private val folder = TestFolder(app, File(dir, "folder"))
    private val context = TestContext(app, folder)
    private val settings = SettingsStore(context).apply { unfinishedBackup = null }
    private val engine = testEngine(File(dir, "engine"), "Phone")
    private val other = testEngine(File(dir, "other"), "New phone")

    @After
    fun clean() {
        scope.cancel()
        engine.shutdown()
        other.shutdown()
        dir.deleteRecursively()
    }

    private fun backups(engine: NearclipEngine = this.engine) = Backups(context, engine, settings, scope)

    private inline fun <reified T : BackupStep> Backups.reaches(crossinline check: (T) -> Boolean = { true }): T {
        until(T::class.java.simpleName) { step.value.let { it is T && check(it) } }
        return step.value as T
    }

    private fun Backups.form(password: String = PASSWORD): BackupStep.Create {
        create()
        return reaches<BackupStep.Create>().also {
            it.password.setTextAndPlaceCursorAtEnd(password)
            it.repeated.setTextAndPlaceCursorAtEnd(password)
        }
    }

    /** What the system's dialog returns: a new and empty file. */
    private fun newFile(name: String = "Nearclip.nearclip"): Uri = folder.document(name).also { File(folder.root, name).createNewFile() }

    private fun fill() {
        repeat(3) { engine.sendText("Text $it") }
        engine.saveSnippet("Baker Street")
        engine.sendImage(Random(1).nextBytes(400_000), "image/png")
    }

    @Test
    fun aBackupComesBackOnAnotherPhone() {
        fill()
        val writing = backups()
        val form = writing.form()
        assertEquals(BackupContents(5, 1, 1, 400_000), form.contents)
        val file = newFile()
        writing.write(file)
        assertEquals(5, writing.reaches<BackupStep.Created>().items)
        assertNull(settings.unfinishedBackup)

        val reading = backups(other)
        reading.open(file)
        val open = reading.reaches<BackupStep.Open> { !it.checking }
        open.password.setTextAndPlaceCursorAtEnd("wrong horse")
        reading.unlock(open)
        reading.reaches<BackupStep.Open> { it.wrong && !it.checking }
        open.password.setTextAndPlaceCursorAtEnd(PASSWORD)
        reading.unlock(open)
        val ready = reading.reaches<BackupStep.Ready>()
        assertEquals(form.contents, ready.backup.contents)
        reading.restore(ready.backup)
        assertEquals(RestoreResult(5, 0, 0), reading.reaches<BackupStep.Restored>().result)
        assertEquals(engine.snapshot().history.map { it.id }.toSet(), other.snapshot().history.map { it.id }.toSet())
        reading.close()
        assertNull(reading.step.value)
    }

    @Test
    fun imagesCanStayOut() {
        fill()
        val writing = backups()
        writing.form().images = false
        writing.write(newFile())
        assertEquals(4, writing.reaches<BackupStep.Created>().items)
    }

    /** Without room for it nothing stays behind, and another try does not begin with the password. */
    @Test
    fun halfABackupIsNone() {
        fill()
        val writing = backups()
        val form = writing.form()
        folder.full = true
        writing.write(newFile())
        assertTrue(writing.reaches<BackupStep.Create>().failed)
        assertEquals(emptySet<String>(), folder.names())
        assertTrue(form.ready)
        folder.full = false
        writing.write(newFile())
        writing.reaches<BackupStep.Created>()
    }

    @Test
    fun anOlderBackupThatCannotBeReplacedStays() {
        fill()
        val file = newFile("Old.nearclip")
        File(folder.root, "Old.nearclip").writeText("older backup")
        val writing = backups()
        writing.form()
        folder.locked = true
        writing.write(file)
        assertTrue(writing.reaches<BackupStep.Create>().failed)
        assertEquals("older backup", File(folder.root, "Old.nearclip").readText())
    }

    /** Android ended Nearclip while the system's dialog was open or while it was writing. */
    @Test
    fun whatIsLeftAfterTheProcessEndedGoes() {
        val unknown = backups()
        unknown.write(newFile())
        val form = unknown.reaches<BackupStep.Create>()
        assertTrue(form.failed)
        assertEquals("", form.password.text.toString())
        assertEquals(emptySet<String>(), folder.names())

        val half = newFile("Half.nearclip")
        File(folder.root, "Half.nearclip").writeText("half")
        settings.unfinishedBackup = half.toString()
        backups()
        until("deleted") { settings.unfinishedBackup == null }
        assertEquals(emptySet<String>(), folder.names())
    }

    @Test
    fun otherFilesAreToldApart() {
        File(folder.root, "Photo.jpg").writeText("no backup")
        val reading = backups()
        reading.open(folder.document("Photo.jpg"))
        assertEquals(R.string.restore_not_backup, reading.reaches<BackupStep.Failed>().message)
        reading.open(folder.document("Gone.nearclip"))
        assertEquals(R.string.file_open_failed, reading.reaches<BackupStep.Failed> { it.message != R.string.restore_not_backup }.message)

        val writing = backups()
        writing.form()
        val file = newFile()
        writing.write(file)
        writing.reaches<BackupStep.Created>()
        File(folder.root, "Nearclip.nearclip").run { writeBytes(readBytes().dropLast(3).toByteArray()) }
        reading.open(file)
        val open = reading.reaches<BackupStep.Open> { !it.checking }
        open.password.setTextAndPlaceCursorAtEnd(PASSWORD)
        reading.unlock(open)
        assertEquals(R.string.restore_damaged, reading.reaches<BackupStep.Failed>().message)
    }

    @Test
    fun passwordsNeedEightCharacters() {
        fill()
        val writing = backups()
        assertTrue(writing.form("비밀번호여덟자리").ready)
        assertFalse("four symbols are four characters", writing.form("😀😀😀😀").ready)
        val form = writing.form()
        form.repeated.setTextAndPlaceCursorAtEnd("correct hors")
        assertFalse(form.ready)
    }

    private companion object {
        const val PASSWORD = "correct horse"
    }
}
