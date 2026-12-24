package studio.ivlis.nearclip.runtime

import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch

/** What the user took out of the history last and can still bring back (DESIGN §9.9). */
sealed interface Removal {
    /** Items. [rows]: how many the user saw go; a row stands for every copy of the same content. */
    data class Items(val ids: Set<String>, val rows: Int) : Removal

    /** A folder, whose items stay pinned (DESIGN §9.5). */
    data class Folder(val name: String) : Removal
}

/** What does not show any more, although the engine still has it. */
data class Hidden(val clips: Set<String> = emptySet(), val folders: Set<String> = emptySet())

/**
 * Deleting hides at once and becomes final after a while (DESIGN §9.9). One removal waits at a time: the next one makes it final,
 * and so does leaving the app. Main thread.
 */
class Removals(private val scope: CoroutineScope, private val waitMs: () -> Long, private val makeFinal: suspend (Removal) -> Unit) {
    private val _waiting = MutableStateFlow<Removal?>(null)
    /** Can be undone. */
    val waiting: StateFlow<Removal?> = _waiting.asStateFlow()
    private val _hidden = MutableStateFlow(Hidden())
    val hidden: StateFlow<Hidden> = _hidden.asStateFlow()
    private var timer: Job? = null

    fun start(removal: Removal) {
        // A swiped row can report the same swipe more than once.
        if (removal == _waiting.value) return
        finish()
        _hidden.update { it + removal }
        _waiting.value = removal
        timer = scope.launch {
            delay(waitMs())
            finish()
        }
    }

    fun undo() {
        val removal = take() ?: return
        _hidden.update { it - removal }
    }

    /** Makes the waiting removal final now. It stays hidden until the history has caught up. */
    fun finish() {
        val removal = take() ?: return
        scope.launch {
            makeFinal(removal)
            _hidden.update { it - removal }
        }
    }

    private fun take(): Removal? {
        timer?.cancel()
        return _waiting.value.also { _waiting.value = null }
    }

    private operator fun Hidden.plus(r: Removal) = when (r) {
        is Removal.Items -> copy(clips = clips + r.ids)
        is Removal.Folder -> copy(folders = folders + r.name)
    }

    private operator fun Hidden.minus(r: Removal) = when (r) {
        is Removal.Items -> copy(clips = clips - r.ids)
        is Removal.Folder -> copy(folders = folders - r.name)
    }

    companion object {
        const val WAIT_MS = 5_000L
    }
}
