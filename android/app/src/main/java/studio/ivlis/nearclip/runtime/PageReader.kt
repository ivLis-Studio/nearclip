package studio.ivlis.nearclip.runtime

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import studio.ivlis.nearclip.core.model.LinkTitles
import java.io.ByteArrayOutputStream
import java.io.IOException
import java.io.InputStream
import java.net.HttpURLConnection
import java.net.URL
import java.util.Locale

/**
 * Opens a page once to read its title (PROTOCOL §14.4): one GET without cookies, credentials, referrer or cache, 8 s in all with
 * at most 5 redirects, and 1 MiB of the page. No script runs and nothing else is loaded. The last two are different in tests.
 */
class PageReader(
    private val languages: () -> List<Locale>,
    private val totalMs: Long = 8_000,
    private val open: (URL) -> HttpURLConnection = { it.openConnection() as HttpURLConnection },
) {
    sealed interface Answer {
        /** The title, "" when the page has none or is something else. */
        data class Page(val title: String) : Answer

        /** The network failed, so another try may work. */
        data object Unreachable : Answer
    }

    /** [address]: from LinkTitles.addressToRead. */
    suspend fun read(address: String): Answer = withContext(Dispatchers.IO) {
        val visit = Visit()
        // The timeouts of a connection count for one step each; this one is for the whole way.
        val limit = launch {
            delay(totalMs)
            visit.stop()
        }
        try {
            Answer.Page(visit.titleOf(address))
        } catch (_: Exception) {
            Answer.Unreachable
        } finally {
            limit.cancel()
        }
    }

    private inner class Visit {
        private val end = System.nanoTime() + totalMs * 1_000_000
        @Volatile private var connection: HttpURLConnection? = null
        @Volatile private var stopped = false

        fun stop() {
            stopped = true
            connection?.disconnect()
        }

        fun titleOf(address: String): String {
            var url = address
            repeat(MAX_REDIRECTS + 1) {
                val page = connect(url)
                try {
                    val status = page.responseCode
                    if (status in REDIRECTS) {
                        // Each stop has to be an address that may be opened, as it is.
                        url = URL(URL(url), page.getHeaderField("Location") ?: return "").toString().takeIf(LinkTitles::isReadable) ?: return ""
                        return@repeat
                    }
                    val type = page.contentType.orEmpty()
                    if (status != 200 || type.substringBefore(';').trim().lowercase() !in PAGES) return ""
                    return LinkTitles.pageTitle(page.inputStream.use(::beginning), type)
                } finally {
                    page.disconnect()
                }
            }
            return ""
        }

        private fun connect(url: String): HttpURLConnection {
            val left = ((end - System.nanoTime()) / 1_000_000).toInt()
            if (stopped || left <= 0) throw IOException("took too long")
            return open(URL(url)).also {
                it.connectTimeout = left
                it.readTimeout = left
                it.instanceFollowRedirects = false
                it.useCaches = false
                it.setRequestProperty("Accept", "text/html")
                it.setRequestProperty("Accept-Language", acceptedLanguages(languages()))
                it.setRequestProperty("User-Agent", AGENT)
                connection = it
                if (stopped) throw IOException("took too long")
            }
        }

        private fun beginning(page: InputStream): ByteArray {
            val out = ByteArrayOutputStream()
            val buffer = ByteArray(16 * 1024)
            while (out.size() < LinkTitles.MAX_PAGE_BYTES) {
                val n = page.read(buffer, 0, minOf(buffer.size, LinkTitles.MAX_PAGE_BYTES - out.size()))
                if (n < 0) break
                out.write(buffer, 0, n)
            }
            if (stopped) throw IOException("took too long")
            return out.toByteArray()
        }
    }

    companion object {
        private const val MAX_REDIRECTS = 5
        private const val AGENT = "Mozilla/5.0 (compatible; Nearclip; +https://ivlis-studio.github.io/nearclip/)"
        private val REDIRECTS = setOf(301, 302, 303, 307, 308)
        private val PAGES = setOf("text/html", "application/xhtml+xml")

        /** "ko-KR, en-US;q=0.9": the first language is the one wanted most. */
        internal fun acceptedLanguages(languages: List<Locale>): String =
            languages.map { it.toLanguageTag() }.distinct().take(5).mapIndexed { i, tag -> if (i == 0) tag else "$tag;q=0.${10 - i}" }.joinToString(", ")
    }
}
