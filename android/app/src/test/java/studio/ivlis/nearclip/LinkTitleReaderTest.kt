package studio.ivlis.nearclip

import com.sun.net.httpserver.HttpExchange
import com.sun.net.httpserver.HttpServer
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import org.junit.jupiter.api.AfterEach
import org.junit.jupiter.api.Assertions.assertArrayEquals
import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Assertions.assertFalse
import org.junit.jupiter.api.Assertions.assertNull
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
import java.net.InetSocketAddress
import java.net.URL
import java.util.Collections
import java.util.Locale
import java.util.concurrent.Executors
import java.util.concurrent.atomic.AtomicLong

/** Reading the titles and pictures of links (DESIGN §10.3, PROTOCOL §14.4, §15.3) without a network, or from a server on this computer. */
class LinkTitleReaderTest {
    private class Page(
        val status: Int = 200, val type: String? = "text/html; charset=utf-8", val location: String? = null,
        val body: () -> InputStream = { ByteArrayInputStream(ByteArray(0)) },
    )

    private fun html(title: String, picture: String? = null) =
        Page { ByteArrayInputStream(("<html><head><title>$title</title>" + picture?.let { "<meta property='og:image' content='$it'>" }.orEmpty()).toByteArray()) }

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
        var given = 0L
        fun endless(start: String) = object : InputStream() {
            private val head = start.toByteArray()
            private var at = 0
            override fun read(): Int = (if (at < head.size) head[at].toInt() else 'x'.code).also { at++; given++ }
        }
        fun readPage(start: String): PageReader.Answer {
            given = 0
            pages["https://example.com/a"] = Page { endless(start) }
            return read("https://example.com/a")
        }
        // An endless page with its title at the beginning, and one with the title behind the limit.
        assertEquals(PageReader.Answer.Page("Endless"), readPage("<title>Endless</title>"))
        assertTrue(given in 2_000_000..2_097_152, "$given bytes")
        assertEquals(PageReader.Answer.Page(""), readPage(" ".repeat(2_097_152) + "<title>Late</title>"))
        // Nothing that follows can change these, so they are not read to the end.
        val card = "<meta property=og:title content=Card><meta property=og:image content=/a.png>"
        assertEquals(PageReader.Answer.Page("Card", "https://example.com/a.png"), readPage(card))
        assertTrue(given <= 32 * 1024, "$given bytes")
        assertEquals(PageReader.Answer.Page("Card", "https://example.com/a.png"), readPage(" ".repeat(900_000) + card))
        assertTrue(given <= 1_048_576, "$given bytes")
        assertEquals(PageReader.Answer.Page("No card"), readPage("<title>No card</title><body>"))
        assertTrue(given <= 32 * 1024, "$given bytes")
    }

    /** The address of a picture is completed with the one the page came from in the end. */
    @Test
    fun aPictureBelongsToThePageBehindTheRedirects() {
        pages["https://example.com/a"] = Page(status = 301, location = "https://www.example.org/news/b?x=1")
        pages["https://www.example.org/news/b?x=1"] = html("There", "img/1.png")
        assertEquals(PageReader.Answer.Page("There", "https://www.example.org/news/img/1.png"), read("https://example.com/a"))
        pages["https://example.com/a"] = html("Not from here", "http://192.168.0.1/a.png")
        assertEquals(PageReader.Answer.Page("Not from here"), read("https://example.com/a"))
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

    // ---- pictures ----

    private val png = "image/png"

    /** The files of a server on this computer. The reader believes that they come from https://pictures.example. */
    private fun <T> served(files: Map<String, (HttpExchange) -> Unit>, use: ((String, Long) -> ByteArray?) -> T): T {
        val threads = Executors.newCachedThreadPool()
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0).apply {
            executor = threads
            createContext("/") { exchange -> exchange.use { files[exchange.requestURI.path]?.invoke(exchange) ?: exchange.sendResponseHeaders(404, -1) } }
            start()
        }
        val reader = { totalMs: Long ->
            PageReader({ listOf(Locale.KOREA) }, totalMs) { url ->
                assertEquals("https" to "pictures.example", url.protocol to url.host)
                URL("http://127.0.0.1:${server.address.port}" + url.file).openConnection() as HttpURLConnection
            }
        }
        try {
            return use { path, totalMs -> runBlocking { reader(totalMs).picture("https://pictures.example$path") } }
        } finally {
            server.stop(0)
            threads.shutdownNow()
        }
    }

    /** [announced]: the length in the header, 0 for one that comes in pieces. */
    private fun file(bytes: ByteArray, type: String? = png, announced: Long = bytes.size.toLong(), status: Int = 200) = { exchange: HttpExchange ->
        if (type != null) exchange.responseHeaders.add("Content-Type", type)
        exchange.sendResponseHeaders(status, announced)
        exchange.responseBody.write(bytes)
    }

    private fun to(location: String) = { exchange: HttpExchange ->
        exchange.responseHeaders.add("Location", location)
        exchange.sendResponseHeaders(302, -1)
    }

    @Test
    fun aPictureIsWhatSaysThatItIsOne() {
        val bytes = ByteArray(100_000) { it.toByte() }
        val asked = Collections.synchronizedList(ArrayList<Map<String, List<String>>>())
        val good = file(bytes)
        served(
            mapOf(
                "/good" to { exchange -> asked.add(exchange.requestHeaders.toMap()); good(exchange) },
                "/pieces" to file(bytes, "Image/WebP; q=1", announced = 0), "/jpeg" to file(bytes, "image/jpeg"), "/gif" to file(bytes, "image/gif"),
                "/svg" to file(bytes, "image/svg+xml"), "/html" to file(bytes, "text/html"), "/nothing" to file(bytes, null), "/gone" to file(bytes, status = 410),
            ),
        ) { picture ->
            for (path in listOf("/good", "/pieces", "/jpeg", "/gif")) assertArrayEquals(bytes, picture(path, 8_000), path)
            for (path in listOf("/svg", "/html", "/nothing", "/gone", "/missing")) assertEquals(0, picture(path, 8_000)?.size, path)
        }
        val headers = asked.single()
        assertEquals(listOf("image/jpeg,image/png,image/webp,image/gif"), headers["Accept"])
        assertEquals(listOf("Mozilla/5.0 (compatible; Nearclip; +https://ivlis-studio.github.io/nearclip/)"), headers["User-agent"])
        assertTrue(headers.keys.none { it.lowercase() in listOf("accept-language", "cookie", "referer", "authorization") }, headers.toString())
    }

    @Test
    fun aPictureThatIsCutOffOrTooLargeIsNone() {
        val most = 5 * 1024 * 1024
        val sent = AtomicLong()
        val endless = { exchange: HttpExchange ->
            exchange.responseHeaders.add("Content-Type", png)
            exchange.sendResponseHeaders(200, 0)
            val part = ByteArray(64 * 1024)
            runCatching { while (true) { exchange.responseBody.write(part); sent.addAndGet(part.size.toLong()) } }
            Unit
        }
        served(
            mapOf(
                "/largest" to file(ByteArray(most)), "/larger" to file(ByteArray(most + 1)), "/largest-in-pieces" to file(ByteArray(most), announced = 0),
                "/larger-in-pieces" to file(ByteArray(most + 1), announced = 0), "/endless" to endless, "/cut" to file(ByteArray(9_000), announced = 10_000),
            ),
        ) { picture ->
            for (path in listOf("/largest", "/largest-in-pieces")) assertEquals(most, picture(path, 8_000)?.size, path)
            for (path in listOf("/larger", "/larger-in-pieces", "/endless")) assertEquals(0, picture(path, 8_000)?.size, path)
            assertTrue(sent.get() < 4L * most, "${sent.get()} bytes of an endless one")
            assertTrue(picture("/cut", 8_000)?.size in listOf(0, null))
        }
    }

    @Test
    fun aPictureIsNotFollowedIntoThisNetwork() {
        val good = file(ByteArray(10))
        val many = (0..9).associate { "/$it" to to("/${it + 1}") }
        val forbidden = listOf("https://192.168.0.1/a.png", "https://nas.local/a.png", "https://192.168.0.\uFF11/", "https://pictures.example:8443/", "file:///etc/hosts", "ftp://pictures.example/a.png")
        served(
            many + forbidden.withIndex().associate { (i, address) -> "/bad$i" to to(address) } +
                mapOf("/good" to good, "/there" to to("good"), "/key" to to("https://pictures.example/token/550e8400-e29b-41d4-a716-446655440000"), "/token/550e8400-e29b-41d4-a716-446655440000" to good, "/plain" to to("http://pictures.example/good")),
        ) { picture ->
            // It may look like a key, and http becomes https.
            for (path in listOf("/there", "/key", "/plain")) assertEquals(10, picture(path, 8_000)?.size, path)
            // The server is asked once for each: the reader would have failed on any other address.
            for (i in forbidden.indices) assertTrue(picture("/bad$i", 8_000)?.size in listOf(0, null), forbidden[i])
            assertEquals(0, picture("/0", 8_000)?.size, "after five redirects it gives up")
        }
    }

    @Test
    fun aPictureThatTakesTooLongIsLeftOut() {
        val slow = { exchange: HttpExchange ->
            exchange.responseHeaders.add("Content-Type", png)
            exchange.sendResponseHeaders(200, 0)
            runCatching { repeat(200) { exchange.responseBody.write(1); exchange.responseBody.flush(); Thread.sleep(20) } }
            Unit
        }
        served(mapOf("/slow" to slow)) { picture ->
            val started = System.nanoTime()
            assertNull(picture("/slow", 300))
            assertTrue(System.nanoTime() - started < 3_000_000_000)
        }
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

    /** Keeps what passes for a small JPEG here; a file that says "broken" is no picture. */
    private fun reduced(file: ByteArray): ByteArray? = if (file.isEmpty() || String(file) == "broken") null else jpeg(String(file))
    private fun jpeg(name: String) = byteArrayOf(0xFF.toByte(), 0xD8.toByte(), 0xFF.toByte()) + name.toByteArray()

    private fun titles(on: Boolean = true) = LinkTitleReader(engine, reader(), scope, retryMs = 50, ::reduced) { on }
    private fun copy(text: String, detect: Boolean = false): Clip = engine.sendText(text, detectSensitive = detect).clip!!
    private fun stored(clip: Clip) = engine.state.value.history.first { it.id == clip.id }
    private fun title(clip: Clip) = stored(clip).title
    private fun await(clip: Clip, isThere: (Clip) -> Boolean): Clip = runBlocking {
        withTimeout(5_000) { engine.state.first { snap -> snap.history.any { it.id == clip.id && isThere(it) } } }
        stored(clip)
    }
    private fun awaitTitle(clip: Clip): String = await(clip) { it.title != null }.title!!
    private fun picture(content: String) = Page(type = png) { ByteArrayInputStream(content.toByteArray()) }

    @Test
    fun aCopiedLinkGetsItsTitle() {
        pages["https://example.com/a"] = html("A page")
        val link = copy("https://example.com/a?utm_source=mail")
        titles().onCopied(link)
        assertEquals("A page", awaitTitle(link))
        assertEquals("", await(link) { it.linkPicture != null }.linkPicture)
        // The same link again: the page is not opened twice.
        val again = copy("https://example.com/a?utm_source=mail")
        titles().onCopied(again)
        assertEquals("A page" to "", await(again) { it.linkPicture != null }.let { it.title to it.linkPicture })
        assertEquals(1, asked.size)
    }

    @Test
    fun aCopiedLinkGetsItsPicture() {
        val link = "https://example.com/a"
        pages[link] = html("A page", "/a.png")
        pages["https://example.com/a.png"] = picture("first")
        val first = copy(link)
        titles().onCopied(first)
        assertArrayEquals(jpeg("first"), engine.linkPicture(await(first) { it.hasLinkPicture }))
        assertEquals(listOf(link, "https://example.com/a.png"), asked.map { it.url.toString() })
        // A copy has a picture of its own, which stays when the other one goes.
        val again = copy(link)
        titles().onCopied(again)
        await(again) { it.hasLinkPicture }
        engine.delete(listOf(first.id))
        runBlocking { withTimeout(5_000) { engine.state.first { snap -> snap.history.none { it.id == first.id } } } }
        assertArrayEquals(jpeg("first"), engine.linkPicture(stored(again)))
        assertEquals("A page", title(again))
        assertEquals(2, asked.size)

        // One that is no picture is remembered like a page without one.
        val broken = "https://example.com/b"
        pages[broken] = html("Broken", "/b.png")
        pages["https://example.com/b.png"] = picture("broken")
        repeat(2) { copy(broken).let { titles().onCopied(it); assertEquals("", await(it) { c -> c.linkPicture != null }.linkPicture) } }
        assertEquals(4, asked.size)
    }

    /** The title is known from a version without pictures, or the network failed after the page was read. */
    @Test
    fun aPageIsOpenedAgainForThePictureItMayHave() {
        val link = "https://example.com/a"
        val old = copy(link)
        engine.setTitle(old.id, "From before")
        awaitTitle(old)
        pages[link] = html("Another title", "/a.png")
        val first = copy(link)
        titles().onCopied(first)
        assertEquals("From before", awaitTitle(first))
        while (asked.size < 2) Thread.sleep(5)
        Thread.sleep(200)
        assertEquals(2, asked.size, "the picture is not asked for twice")
        assertNull(stored(first).linkPicture)
        pages["https://example.com/a.png"] = picture("later")
        val second = copy(link)
        titles().onCopied(second)
        assertArrayEquals(jpeg("later"), engine.linkPicture(await(second) { it.hasLinkPicture }))
        assertEquals("From before", title(second))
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
