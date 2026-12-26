package studio.ivlis.nearclip

import org.junit.After
import org.junit.Assume.assumeTrue
import org.junit.Before
import studio.ivlis.nearclip.core.engine.NearclipEngine
import studio.ivlis.nearclip.core.model.Platform
import studio.ivlis.nearclip.core.pairing.PairingUri
import studio.ivlis.nearclip.core.store.FileStore
import studio.ivlis.nearclip.core.store.Store
import java.io.File

/** For tests that use the app together with a computer. That runs in the same process and talks to the app over the network. A phone that has a group is left alone. */
abstract class WithComputer : OnScreen() {
    protected val stamp = System.nanoTime().toString()
    private val dir = File(context.cacheDir, "with-computer-$stamp")
    protected val computer: NearclipEngine by lazy { testEngine(dir, "MacBook", Platform.MAC, "MacBook Pro", "1.9.0", diskOf(dir)) }

    /** The disk of the computer. */
    protected open fun diskOf(dir: File): Store = FileStore(dir)

    @Before
    fun isAlone() = assumeTrue("this device is in a group", runtime.engine.state.value.otherMembers.isEmpty())

    @After
    fun leave() {
        runtime.engine.state.value.history.filter { it.src != runtime.engine.deviceId }.forEach(::made)
        runtime.engine.leaveGroup()
        waitUntil("it is still in the group") { runtime.engine.state.value.otherMembers.isEmpty() }
        computer.shutdown()
        dir.deleteRecursively()
    }

    /** The app joins the group of the computer. */
    protected fun join(includeHistory: Boolean = true) {
        computer.start()
        runtime.engine.start()
        runtime.engine.joinWithUri(PairingUri.parse(computer.createTicket().uri)!!, includeHistory = includeHistory)
        until("connected") { listOf(computer, runtime.engine).all { it.state.value.onlineCount == 1 } }
        // "Connected" stands over everything, also when the app was not on the screen.
        instrumentation.runOnMainSync { runtime.dismissPairing() }
    }

    protected fun has(engine: NearclipEngine, text: String) = engine.state.value.history.any { it.text == text }

    /** What the clipboard holds while the app is in front. */
    protected fun copied(): String? {
        val clipboard = systemClipboard()
        var text: String? = null
        instrumentation.runOnMainSync { text = clipboard.primaryClip?.takeIf { it.itemCount > 0 }?.getItemAt(0)?.text?.toString() }
        return text?.ifEmpty { null }
    }
}
