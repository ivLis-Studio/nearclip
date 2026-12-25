package studio.ivlis.nearclip

import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import org.junit.jupiter.api.AfterEach
import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Assertions.assertFalse
import org.junit.jupiter.api.Assertions.assertTrue
import org.junit.jupiter.api.Test
import org.junit.jupiter.api.io.TempDir
import studio.ivlis.nearclip.core.engine.EngineConfig
import studio.ivlis.nearclip.core.engine.NearclipEngine
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.store.FileStore
import studio.ivlis.nearclip.runtime.LinkTitleReader
import studio.ivlis.nearclip.runtime.PageReader
import java.io.ByteArrayInputStream
import java.io.File
import java.io.IOException
import java.io.InputStream
import java.net.HttpURLConnection
import java.net.URL
import java.util.Collections
import java.util.Locale

/** Reading the titles of links (DESIGN §9.7, PROTOCOL §14.4) without a network. */
class LinkTitleReaderTest {
    private class Page(
        val status: Int = 200, val type: String? = "text/html; charset=utf-8", val location: String? = null,
        val body: () -> InputStream = { ByteArrayInputStream(ByteArray(0)) },
    )

    private fun html(title: String) = Page { ByteArrayInputStream("<html><head><title>$title</title>".toByteArray()) }

    /** Answers from [pages]; an address that is not there cannot be reached. */
    private class Site(url: URL, private val page: Page?) : HttpURLConnection(url) {
        var closed = false
        override fun connect() = Unit
        override fun usingProxy() = false
        override fun disconnect() {
            closed = true
        }
        override fun getResponseCode() = page?.status ?: throw IOException("unreachable")
        override fun getContentType() = page?.type
        override fun getHeaderField(name: String?) = if (name == "Location") page?.location else null
        override fun getInputStream() = page!!.body()
    }

    private val pages = HashMap<String, Page>()
    private val asked: MutableList<Site> = Collections.synchronizedList(ArrayList())

    private fun reader(totalMs: Long = 8_000) = PageReader({ listOf(Locale.KOREA, Locale.US) }, totalMs) { url -> Site(url, pages[url.toString()]).also(asked::add) }
    private fun read(address: String, totalMs: Long = 8_000) = runBlocking { reader(totalMs).read(address) }

    @Test
    fun asksOnceAndTellsNothingElse() {
        pages["https://example.com/a"] = html("  A  page ")
        assertEquals(PageReader.Answer.Page("A page"), read("https://example.com/a"))
        val site = asked.single()
        assertEquals("GET", site.requestMethod)
        assertFalse(site.instanceFollowRedirects)
        assertFalse(site.useCaches)
        assertTrue(site.closed)
        assertEquals(setOf("Accept", "Accept-Language", "User-Agent"), site.requestProperties.keys)
        assertEquals("text/html", site.getRequestProperty("Accept"))
        assertEquals("ko-KR, en-US;q=0.9", site.getRequestProperty("Accept-Language"))
        assertEquals("Mozilla/5.0 (compatible; Nearclip; +https://ivlis-studio.github.io/nearclip/)", site.getRequestProperty("User-Agent"))
    }

    @Test
    fun followsRedirectsOnlyWhereALinkMayBeOpened() {
        pages["https://example.com/a"] = Page(status = 301, location = "/b?x=1")
        pages["https://example.com/b?x=1"] = Page(status = 302, location = "https://www.example.com/c")
        pages["https://www.example.com/c"] = html("There")
        assertEquals(PageReader.Answer.Page("There"), read("https://example.com/a"))
        assertEquals(3, asked.size)
        for (elsewhere in listOf("http://example.com/", "https://192.168.0.1/", "https://printer.local/", "https://example.com/login", "file:///etc/hosts", null)) {
            asked.clear()
            pages["https://example.com/a"] = Page(status = 303, location = elsewhere)
            assertEquals(PageReader.Answer.Page(""), read("https://example.com/a"), elsewhere)
            assertEquals(1, asked.size)
        }
    }

    @Test
    fun givesUpAfterFiveRedirects() {
        for (i in 0..9) pages["https://example.com/$i"] = Page(status = 307, location = "/${i + 1}")
        pages["https://example.com/5"] = html("Five")
        assertEquals(PageReader.Answer.Page("Five"), read("https://example.com/0"))
        pages["https://example.com/5"] = Page(status = 307, location = "/6")
        pages["https://example.com/6"] = html("Six")
        assertEquals(PageReader.Answer.Page(""), read("https://example.com/0"))
    }

    @Test
    fun onlyPagesCount() {
        pages["https://example.com/a"] = Page(status = 404) { html("Not found").body() }
        assertEquals(PageReader.Answer.Page(""), read("https://example.com/a"))
        for (type in listOf("image/png", "application/json", null, "text/html-ish")) {
            pages["https://example.com/a"] = Page(type = type, body = { html("No page").body() })
            assertEquals(PageReader.Answer.Page(""), read("https://example.com/a"), type)
        }
        pages["https://example.com/a"] = Page(type = "Application/XHTML+xml;charset=utf-8", body = { html("XHTML").body() })
        assertEquals(PageReader.Answer.Page("XHTML"), read("https://example.com/a"))
    }

    @Test
    fun readsNoMoreThanItMay() {
        // An endless page with its title at the beginning, and one with the title behind the limit.
        var given = 0L
        fun endless(start: String) = object : InputStream() {
            private val head = start.toByteArray()
            private var at = 0
            override fun read(): Int = (if (at < head.size) head[at].toInt() else 'x'.code).also { at++; given++ }
        }
        pages["https://example.com/a"] = Page { endless("<title>Endless</title>") }
        assertEquals(PageReader.Answer.Page("Endless"), read("https://example.com/a"))
        assertTrue(given <= 1_048_576, "$given bytes")
        pages["https://example.com/a"] = Page { endless(" ".repeat(1_048_576) + "<title>Late</title>") }
        assertEquals(PageReader.Answer.Page(""), read("https://example.com/a"))
    }

    @Test
    fun stopsWhenItTakesTooLong() {
        assertEquals(PageReader.Answer.Unreachable, read("https://example.com/missing"))
        // Trickles a byte now and then, so no single step ever times out.
        val slow = object : InputStream() {
            override fun read(): Int = ' '.code.also { Thread.sleep(20) }
        }
        pages["https://example.com/a"] = Page { slow }
        val started = System.nanoTime()
        assertEquals(PageReader.Answer.Unreachable, runBlocking {
            PageReader({ emptyList() }, totalMs = 300) { url ->
                object : HttpURLConnection(url) {
                    @Volatile var closed = false
                    override fun connect() = Unit
                    override fun usingProxy() = false
                    override fun disconnect() { closed = true }
                    override fun getResponseCode() = 200
                    override fun getContentType() = "text/html"
                    override fun getInputStream() = object : InputStream() {
                        override fun read(): Int = if (closed) throw IOException("closed") else slow.read()
                    }
                }
            }.read("https://example.com/a")
        })
        assertTrue(System.nanoTime() - started < 3_000_000_000)
    }

    // ---- which clips ----

    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Default)

    @TempDir
    lateinit var folder: File
    private val engine by lazy { NearclipEngine(FileStore(folder), EngineConfig(platform = "android", defaultName = "Phone", port = 0)) }

    @AfterEach
    fun stop() {
        scope.cancel()
        engine.shutdown()
    }

    private fun titles(on: Boolean = true) = LinkTitleReader(engine, reader(), scope, retryMs = 50) { on }
    private fun copy(text: String, detect: Boolean = false): Clip = engine.sendText(text, detectSensitive = detect).clip!!
    private fun title(clip: Clip) = engine.state.value.history.first { it.id == clip.id }.title
    private fun awaitTitle(clip: Clip): String = runBlocking {
        withTimeout(5_000) { engine.state.first { snap -> snap.history.any { it.id == clip.id && it.title != null } } }
        title(clip)!!
    }

    @Test
    fun aCopiedLinkGetsItsTitle() {
        pages["https://example.com/a"] = html("A page")
        val link = copy("https://example.com/a?utm_source=mail")
        titles().onCopied(link)
        assertEquals("A page", awaitTitle(link))
        // The same link again: the page is not opened twice.
        val again = copy("https://example.com/a?utm_source=mail")
        titles().onCopied(again)
        assertEquals("A page", awaitTitle(again))
        assertEquals(1, asked.size)
    }

    @Test
    fun aFailureIsTriedOnceMore() {
        val link = copy("https://example.com/later")
        titles().onCopied(link)
        while (asked.isEmpty()) Thread.sleep(5)
        pages["https://example.com/later"] = html("Back again")
        assertEquals("Back again", awaitTitle(link))
        val gone = copy("https://example.com/never")
        asked.clear()
        titles().onCopied(gone)
        Thread.sleep(400)
        assertEquals(2, asked.size)
        assertEquals(null, title(gone))
    }

    @Test
    fun nothingIsOpenedThatShouldNotBe() {
        for (address in listOf("https://example.com/a", "https://example.com/b")) pages[address] = html("Opened")
        titles(on = false).onCopied(copy("https://example.com/a"))
        for (text in listOf("see https://example.com/a", "http://example.com/a", "https://example.com/reset-password?user=1", "https://nas.local/a", "https://example.com/a https://example.com/b")) {
            titles().onCopied(copy(text))
        }
        titles().onCopied(engine.saveSnippet("https://example.com/a").clip!!)
        titles().onCopied(copy("https://example.com/b?AKIAABCDEFGHIJKLMNOP", detect = true))
        titles().onCopied(engine.sendText("https://example.com/b", otp = true).clip!!)
        Thread.sleep(300)
        assertEquals(emptyList<String>(), asked.map { it.url.toString() })
    }
}
