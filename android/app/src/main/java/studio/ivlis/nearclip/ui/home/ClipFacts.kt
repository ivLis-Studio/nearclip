package studio.ivlis.nearclip.ui.home

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.asCoroutineDispatcher
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.withContext
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.model.ItemKind
import studio.ivlis.nearclip.core.model.TextKinds
import studio.ivlis.nearclip.ui.ClipLook
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.Executors

/**
 * What is found out about an item once and is then remembered while Nearclip runs (DESIGN §11.5): whether it shows as a link, and what a text is (PROTOCOL
 * §16.5). Any thread, but not the main one for many of them.
 */
object ClipFacts {
    private class Facts(val isLink: Boolean, val kinds: Set<ItemKind>)

    private val known = ConcurrentHashMap<String, Facts>()
    /** More than a history has: most of them are gone by then. */
    private const val MOST = 30_000
    /** A thread of its own that lets the others go first. One below the normal priority is the one that Android has for work in the background. */
    private val quiet = Executors.newSingleThreadExecutor { work -> Thread(work, "nearclip-facts").apply { isDaemon = true; priority = Thread.NORM_PRIORITY - 1 } }.asCoroutineDispatcher()

    fun isLink(clip: Clip): Boolean = of(clip).isLink

    fun kinds(clip: Clip): Set<ItemKind> = of(clip).kinds

    /**
     * Finds it out before anybody asks. For ten thousand texts that takes seconds on a small phone, and a search that somebody waits for must not stand in line behind
     * it (DESIGN §11.2).
     */
    suspend fun prepare(clips: List<Clip>) = withContext(quiet) {
        for (clip in clips) {
            ensureActive()
            of(clip)
        }
    }

    private fun of(clip: Clip): Facts = known[clip.id] ?: Facts(ClipLook.isLink(clip), TextKinds.of(clip)).also {
        if (known.size > MOST) known.clear()
        known[clip.id] = it
    }
}

/** The same as map, on all processors at once, [part] by part. It ends soon when nobody waits for it any more. */
suspend fun <T, R> List<T>.inParallel(part: Int = 64, work: (T) -> R): List<R> = coroutineScope {
    chunked(part).map { some ->
        async(Dispatchers.Default) {
            ensureActive()
            some.map(work)
        }
    }.awaitAll().flatten()
}
