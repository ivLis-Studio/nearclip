package studio.ivlis.nearclip.runtime

import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.ParcelFileDescriptor
import android.provider.DocumentsContract
import androidx.annotation.StringRes
import androidx.compose.foundation.text.input.TextFieldState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.core.net.toUri
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import studio.ivlis.nearclip.R
import studio.ivlis.nearclip.core.engine.Backup
import studio.ivlis.nearclip.core.engine.BackupContents
import studio.ivlis.nearclip.core.engine.BackupError
import studio.ivlis.nearclip.core.engine.BackupException
import studio.ivlis.nearclip.core.engine.NearclipEngine
import studio.ivlis.nearclip.core.engine.RestoreResult
import java.io.IOException
import java.time.LocalDate

/** What the sheet for backups shows (DESIGN §9.11). */
sealed interface BackupStep {
    /** Asks for the password of a new backup, which holds [all] or, without images, [texts]. */
    class Create(private val all: BackupContents, private val texts: BackupContents, failed: Boolean = false) : BackupStep {
        val password = TextFieldState()
        val repeated = TextFieldState()
        var images by mutableStateOf(true)
        /** The file could not be written. What was typed is still there for another try. */
        var failed by mutableStateOf(failed)

        val contents: BackupContents get() = if (images) all else texts
        val imageBytes: Long get() = all.imageBytes
        val longEnough: Boolean get() = Character.codePointCount(password.text, 0, password.text.length) >= MIN_PASSWORD
        val same: Boolean get() = password.text.contentEquals(repeated.text)
        val ready: Boolean get() = longEnough && same && contents.items > 0
    }
    data class Running(val restoring: Boolean, val progress: Float) : BackupStep
    data class Created(val items: Int) : BackupStep

    /** Asks for the password of the backup in [file]. */
    class Open(val file: Uri) : BackupStep {
        val password = TextFieldState()
        /** The file is being read, first to see whether it is a backup and later with the password. */
        var checking by mutableStateOf(true)
        var wrong by mutableStateOf(false)
    }
    /** All of the file was checked, and nothing was restored yet. */
    data class Ready(val backup: Backup) : BackupStep
    data class Restored(val result: RestoreResult) : BackupStep
    data class Failed(@param:StringRes val message: Int) : BackupStep

    companion object {
        const val MIN_PASSWORD = 8
    }
}

/**
 * Backing up and restoring step by step (DESIGN §9.11). It goes on through a rotation and while the system's file dialogs are open.
 * A password is only in memory, so it does not survive the process. Main thread.
 */
class Backups(private val context: Context, private val engine: NearclipEngine, private val settings: SettingsStore, private val scope: CoroutineScope) {
    private val resolver get() = context.contentResolver
    private var job: Job? = null

    private val _step = MutableStateFlow<BackupStep?>(null)
    /** Null: no sheet. */
    val step: StateFlow<BackupStep?> = _step.asStateFlow()

    private val _requested = MutableStateFlow<Uri?>(null)
    /** A file another app opened with Nearclip. It waits until the user confirmed App lock. */
    val requested: StateFlow<Uri?> = _requested.asStateFlow()

    /** What the system's dialog suggests. */
    val fileName: String get() = "Nearclip ${LocalDate.now()}.nearclip"

    init {
        // Nearclip ended while it wrote this one.
        settings.unfinishedBackup?.let { file -> scope.launch(Dispatchers.IO) { discard(file.toUri()) } }
    }

    fun request(file: Uri?) {
        _requested.value = file
    }

    fun create() = next { form() }

    private fun form(failed: Boolean = false) = BackupStep.Create(engine.backupContents(), engine.backupContents(includeImages = false), failed)

    /** Writes the backup into the file from the system's dialog: a new and empty one, or an old one the user wants to replace. */
    fun write(file: Uri) {
        val form = _step.value as? BackupStep.Create
        if (form == null) {
            // Nearclip was closed while the dialog was open, and the password is gone with it.
            next {
                if (isEmpty(file)) delete(file)
                form(failed = true)
            }
            return
        }
        _step.value = BackupStep.Running(restoring = false, progress = 0f)
        next {
            try {
                val items = write(form, file) { show(it) }
                BackupStep.Created(items)
            } catch (e: CancellationException) {
                throw e
            } catch (e: Exception) {
                engine.log("cannot write the backup: ${e.message ?: e.javaClass.simpleName}")
                form.also { it.failed = true }
            }
        }
    }

    private fun write(form: BackupStep.Create, file: Uri, progress: (Float) -> Unit): Int {
        val output = try {
            resolver.openFileDescriptor(file, "wt") ?: throw IOException("no file")
        } catch (e: Exception) {
            // An old backup is still whole.
            if (isEmpty(file)) delete(file)
            throw e
        }
        // Half a backup is none, so it goes when something fails, and at the next start when Nearclip ends.
        runCatching { resolver.takePersistableUriPermission(file, WRITING) }
        settings.unfinishedBackup = file.toString()
        try {
            val written = ParcelFileDescriptor.AutoCloseOutputStream(output).use { out ->
                val buffered = out.buffered(BUFFER)
                engine.writeBackup(buffered, form.password.text.toString(), form.images, progress).also {
                    buffered.flush()
                    syncFile(out.fd)
                }
            }
            forget(file)
            return written.items
        } catch (e: Exception) {
            discard(file)
            throw e
        }
    }

    fun open(file: Uri) {
        val form = BackupStep.Open(file)
        _step.value = form
        next {
            reading {
                // Nobody should have to type a password for a file that is no backup.
                Backup.probe { stream(file) }
                form.also { it.checking = false }
            }
        }
    }

    fun unlock(form: BackupStep.Open) {
        form.checking = true
        form.wrong = false
        next {
            reading {
                try {
                    BackupStep.Ready(Backup.read(form.password.text.toString(), progress = { ensureActive() }) { stream(form.file) })
                } catch (e: BackupException) {
                    if (e.error != BackupError.PASSWORD) throw e
                    form.also {
                        it.wrong = true
                        it.checking = false
                    }
                }
            }
        }
    }

    fun restore(backup: Backup) {
        _step.value = BackupStep.Running(restoring = true, progress = 0f)
        next {
            // Pinned items go to the other devices right away.
            engine.start()
            try {
                BackupStep.Restored(engine.restoreBackup(backup) { show(it) })
            } catch (e: CancellationException) {
                throw e
            } catch (e: Exception) {
                // What came before is restored, and the next try adds the rest.
                failed(R.string.restore_incomplete, e)
            }
        }
    }

    /** Closes the sheet and stops what is running. A backup that is not complete is deleted, and what was restored stays. */
    fun close() {
        job?.cancel()
        _step.value = null
    }

    /** Works in the background and then goes on to the step that comes out, unless the sheet was closed meanwhile. */
    private fun next(work: suspend CoroutineScope.() -> BackupStep) {
        job?.cancel()
        job = scope.launch { _step.value = withContext(Dispatchers.IO, work) }
    }

    /** Shows the progress of what is running, and ends it when the sheet was closed. */
    private fun CoroutineScope.show(progress: Float) {
        ensureActive()
        _step.update { if (it is BackupStep.Running) it.copy(progress = progress) else it }
    }

    private inline fun reading(read: () -> BackupStep): BackupStep = try {
        read()
    } catch (e: CancellationException) {
        throw e
    } catch (e: BackupException) {
        failed(
            when (e.error) {
                BackupError.FORMAT -> R.string.restore_not_backup
                BackupError.VERSION -> R.string.restore_newer
                BackupError.PASSWORD, BackupError.DAMAGED -> R.string.restore_damaged
            },
            e,
        )
    } catch (e: Exception) {
        failed(R.string.file_open_failed, e)
    }

    private fun failed(@StringRes message: Int, e: Exception): BackupStep {
        engine.log("cannot restore the backup: ${e.message ?: e.javaClass.simpleName}")
        return BackupStep.Failed(message)
    }

    private fun stream(file: Uri) = resolver.openInputStream(file) ?: throw IOException("no file")

    private fun isEmpty(file: Uri): Boolean = runCatching { resolver.openFileDescriptor(file, "r")?.use { it.statSize == 0L } }.getOrNull() ?: false

    private fun discard(file: Uri) {
        delete(file)
        forget(file)
    }

    private fun delete(file: Uri) {
        runCatching { DocumentsContract.deleteDocument(resolver, file) }
    }

    /** It is complete or gone: nothing is left to tidy up. */
    private fun forget(file: Uri) {
        settings.unfinishedBackup = null
        runCatching { resolver.releasePersistableUriPermission(file, WRITING) }
    }

    private companion object {
        const val WRITING = Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_GRANT_WRITE_URI_PERMISSION
        const val BUFFER = 256 * 1024
    }
}
