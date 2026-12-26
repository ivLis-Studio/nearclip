package studio.ivlis.nearclip

import android.content.ClipboardManager
import androidx.test.platform.app.InstrumentationRegistry
import org.junit.Assert.fail
import studio.ivlis.nearclip.core.engine.EngineConfig
import studio.ivlis.nearclip.core.engine.FileTransfer
import studio.ivlis.nearclip.core.engine.NearclipEngine
import studio.ivlis.nearclip.core.model.Platform
import studio.ivlis.nearclip.core.pairing.PairingUri
import studio.ivlis.nearclip.core.store.FileStore
import studio.ivlis.nearclip.core.store.Store
import java.io.File

/** An engine of its own in [dir], reachable from this device only. [version]: of the app that it says it is. [store]: another way to use that folder. */
fun testEngine(dir: File, name: String, platform: String = Platform.CLI, model: String? = null, version: String? = null, store: Store = FileStore(dir)): NearclipEngine = NearclipEngine(
    store,
    EngineConfig(platform, name, model, version, port = 0, tickMs = 200, dialIntervalMs = 500, localAddresses = { listOf("127.0.0.1") }),
)

fun until(what: String, check: () -> Boolean) {
    // An emulator without a graphics card takes its time.
    val end = System.nanoTime() + 60_000_000_000
    while (!check()) {
        if (System.nanoTime() > end) fail("$what: not within 60 s")
        Thread.sleep(20)
    }
}

/** The system's clipboard. Before Android 9 only a thread with a looper can ask for it first. */
fun systemClipboard(): ClipboardManager {
    val instrumentation = InstrumentationRegistry.getInstrumentation()
    lateinit var clipboard: ClipboardManager
    instrumentation.runOnMainSync { clipboard = instrumentation.targetContext.getSystemService(ClipboardManager::class.java) }
    return clipboard
}

/** A computer that sends files to a phone. */
class TestPair(dir: File) {
    val computer = testEngine(File(dir, "computer"), "Computer")
    val phone = testEngine(File(dir, "phone"), "Phone")

    init {
        computer.start()
        phone.start()
        phone.joinWithUri(PairingUri.parse(computer.createTicket().uri)!!)
        until("connected") { listOf(computer, phone).all { it.state.value.onlineCount == 1 } }
    }

    fun file(name: String): FileTransfer? = phone.state.value.fileTransfers.firstOrNull { it.name == name }

    /** Returns when all of it is on the phone. */
    fun send(name: String, content: ByteArray): FileTransfer {
        computer.queueFile(content.inputStream(), name, phone.deviceId)
        until("$name arrives") { file(name)?.status == "completed" }
        return file(name)!!
    }

    fun stop() {
        computer.shutdown()
        phone.shutdown()
    }
}
