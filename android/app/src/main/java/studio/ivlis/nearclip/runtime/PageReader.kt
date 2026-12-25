package studio.ivlis.nearclip.runtime

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import studio.ivlis.nearclip.core.model.LinkTitles
import java.io.IOException
import java.io.InputStream
import java.net.HttpURLConnection
import java.net.URL
import java.util.Locale

/**
 * Opens a page once for its title, and then the picture it names (PROTOCOL §14.4, §15.3): one GET for each without cookies, credentials,
 * referrer or cache, 8 s in all with at most 5 redirects, and 2 MiB of the page or 5 MiB of the picture. No script runs and nothing else
 * is loaded. The last two are different in tests.
 */
class PageReader(
    private val languages: () -> List<Locale>,
    private val totalMs: Long = 8_000,
    private val open: (URL) -> HttpURLConnection = { it.openConnection() as HttpURLConnection },
) {
    sealed interface Answer {
        /** The title, "" when the page has none or is something else, and the address of its picture. */
        data class Page(val title: String, val picture: String? = null) : Answer

        /** The network failed, so another try may work. */
        data object Unreachable : Answer
    }

    /** [address]: from LinkTitles.addressToRead. */
    suspend fun read(address: String): Answer = visit { page(address) } ?: Answer.Unreachable

    /** The file of the picture at the [address] that a page named: empty when there is none, null when the network failed. */
    suspend fun picture(address: String): ByteArray? = visit { picture(address) }

    private suspend fun <T : Any> visit(read: Visit.() -> T): T? = withContext(Dispatchers.IO) {
        val visit = Visit()
        // The timeouts of a connection count for one step each; this one is for the whole way.
        val limit = launch {
            delay(totalMs)
            visit.stop()
        }
        try {
            visit.read()
        } catch (_: Exception) {
            null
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

        fun page(address: String): Answer.Page {
            val headers = mapOf("Accept" to "text/html", "Accept-Language" to acceptedLanguages(languages()))
            val preview = follow(address, headers, PAGES, { it.takeIf(LinkTitles::isReadable) }, ::preview)
            return Answer.Page(preview?.title.orEmpty(), preview?.picture)
        }

        fun picture(address: String): ByteArray =
            follow(address, mapOf("Accept" to PICTURES.joinToString(",")), PICTURES, { LinkTitles.pictureAddress(it, it) }) { file, _ ->
                val size = file.contentLengthLong
                // One that is cut off is none.
                if (size > MAX_PICTURE_BYTES) null else file.inputStream.use(::all)?.takeIf { it.size >= size }
            } ?: ByteArray(0)

        /**
         * Goes from [address] to where redirects lead, as long as [allowed] gives an address for the next stop, and reads what is there. Null
         * when that is none of the [types].
         */
        private fun <T : Any> follow(
            address: String, headers: Map<String, String>, types: List<String>, allowed: (String) -> String?, read: (HttpURLConnection, String) -> T?,
        ): T? {
            var url = address
            repeat(MAX_REDIRECTS + 1) {
                val answer = connect(url, headers)
                try {
                    val status = answer.responseCode
                    if (status in REDIRECTS) {
                        url = answer.getHeaderField("Location")?.let { allowed(URL(URL(url), it).toString()) } ?: return null
                        return@repeat
                    }
                    val type = answer.contentType.orEmpty().substringBefore(';').trim().lowercase()
                    return if (status == 200 && type in types) read(answer, url) else null
                } finally {
                    answer.disconnect()
                }
            }
            return null
        }

        private fun connect(url: String, headers: Map<String, String>): HttpURLConnection {
            val left = ((end - System.nanoTime()) / 1_000_000).toInt()
            if (stopped || left <= 0) throw IOException("took too long")
            return open(URL(url)).also {
                it.connectTimeout = left
                it.readTimeout = left
                it.instanceFollowRedirects = false
                it.useCaches = false
                for ((name, value) in headers) it.setRequestProperty(name, value)
                it.setRequestProperty("User-Agent", AGENT)
                connection = it
                if (stopped) throw IOException("took too long")
            }
        }

        /** Reads as much of a page as it takes to know its title and picture. It looks whenever there is twice as much of it. */
        private fun preview(page: HttpURLConnection, url: String): LinkTitles.Preview = page.inputStream.use { input ->
            val type = page.contentType.orEmpty()
            var bytes = ByteArray(FIRST_BYTES)
            var size = fill(bytes, 0, input)
            while (size == bytes.size && size < LinkTitles.MAX_PAGE_BYTES) {
                LinkTitles.preview(bytes, size, type, url, more = true)?.let { return it }
                bytes = bytes.copyOf(size * 2)
                size = fill(bytes, size, input)
            }
            checkNotNull(LinkTitles.preview(bytes, size, type, url, more = false))
        }

        /** All of a picture, or null when it is too large. */
        private fun all(picture: InputStream): ByteArray? {
            var bytes = ByteArray(FIRST_BYTES)
            var size = fill(bytes, 0, picture)
            while (size == bytes.size && size <= MAX_PICTURE_BYTES) {
                bytes = bytes.copyOf(minOf(size * 2, MAX_PICTURE_BYTES + 1))
                size = fill(bytes, size, picture)
            }
            return if (size > MAX_PICTURE_BYTES) null else bytes.copyOf(size)
        }

        /** Reads on until [bytes] are full or there is no more, and returns how many there are. [size]: those that were here before. */
        private fun fill(bytes: ByteArray, size: Int, input: InputStream): Int {
            var filled = size
            while (filled < bytes.size) {
                val n = input.read(bytes, filled, bytes.size - filled)
                if (stopped) throw IOException("took too long")
                if (n < 0) break
                filled += n
            }
            return filled
        }
    }

    companion object {
        private const val MAX_REDIRECTS = 5
        private const val MAX_PICTURE_BYTES = 5 * 1024 * 1024
        /** Doubled until it is all of the 2 MiB. */
        private const val FIRST_BYTES = 32 * 1024
        private const val AGENT = "Mozilla/5.0 (compatible; Nearclip; +https://ivlis-studio.github.io/nearclip/)"
        private val REDIRECTS = setOf(301, 302, 303, 307, 308)
        private val PAGES = listOf("text/html", "application/xhtml+xml")
        private val PICTURES = listOf("image/jpeg", "image/png", "image/webp", "image/gif")

        /** "ko-KR, en-US;q=0.9": the first language is the one wanted most. */
        internal fun acceptedLanguages(languages: List<Locale>): String =
            languages.map { it.toLanguageTag() }.distinct().take(5).mapIndexed { i, tag -> if (i == 0) tag else "$tag;q=0.${10 - i}" }.joinToString(", ")
    }
}
