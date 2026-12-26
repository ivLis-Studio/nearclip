package studio.ivlis.nearclip.core.nearby

import studio.ivlis.nearclip.core.crypto.B64u
import studio.ivlis.nearclip.core.crypto.Crypto
import studio.ivlis.nearclip.core.engine.Conn
import studio.ivlis.nearclip.core.engine.NearclipEngine
import studio.ivlis.nearclip.core.model.Endpoint
import java.io.Closeable
import java.io.IOException
import java.io.InputStream
import java.io.OutputStream
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.ServerSocket
import java.net.Socket
import java.util.concurrent.LinkedBlockingQueue
import kotlin.concurrent.thread

/** A connection over Bluetooth: values of a few hundred bytes that arrive whole and in order (PROTOCOL §16.10). */
interface NearbyLink {
    /** The most bytes in one value. It can grow once both sides have agreed on more. */
    val capacity: Int

    /** Returns when the next value may follow. False: nothing goes any more, which also is so when it is closed meanwhile. */
    fun send(value: ByteArray): Boolean

    /** Ends the connection, without waiting for it. */
    fun close()

    /** The engine knows who is at the other end of a connection that this device has opened. It can be another member than the one it was opened for. */
    fun met(member: String) {}
}

/**
 * Carries bytes between the engine and Bluetooth (PROTOCOL §16.10). To the engine it is like the bridge of the tailnet (§10.1): it listens on a port of the loopback
 * address, where a line asks for a member, and connects to the engine when another device calls. Each connection has two threads, so nothing here keeps a callback of
 * the system waiting. [open] opens a connection to a member that was found and may take its time. Null: not now.
 */
class NearbyBridge(private val engine: NearclipEngine, private val open: (String) -> NearbyLink?) : Closeable {
    internal val token = B64u.encode(Crypto.random(18))
    private val listener = loopback()
    internal val port: Int = listener.localPort
    private val pipes = HashMap<NearbyLink, Pipe>()
    /** Those of the devices that have called this one, by what the system calls each. */
    private val callers = HashMap<String, Pipe>()
    private var isOver = false
    /** Where the engine takes the connections that others open. */
    private val enginePort = engine.setNearby(port, token, ::met)

    init {
        start("accept") {
            while (true) {
                val socket = try { listener.accept() } catch (_: IOException) { break }
                start("out") { takeRequest(socket) }
            }
        }
    }

    override fun close() {
        val open = synchronized(pipes) {
            if (isOver) return
            isOver = true
            pipes.values.toList()
        }
        listener.close()
        engine.endNearby(token)
        open.forEach { end(it) }
    }

    // ---- from the engine ----

    /** "NCBT1 <token> <member id>\n", answered with one byte as in §10.1. */
    private fun takeRequest(socket: Socket) {
        try {
            Conn.tune(socket)
            val member = readRequest(socket)
            val link = member?.let(open)
            if (link == null) socket.getOutputStream().write(if (member == null) 1 else 2)
            else carry(join(Pipe(link, answer = byteArrayOf(0), port = socket.port)), socket)
        } catch (_: Exception) {
            // Not now: the engine tries it again.
        } finally {
            socket.close()
        }
    }

    private fun readRequest(socket: Socket): String? {
        socket.soTimeout = 5_000
        val line = StringBuilder()
        val input = socket.getInputStream()
        while (true) {
            val c = input.read()
            if (c == '\n'.code) break
            if (c < 0 || line.length >= LONGEST_REQUEST) return null
            line.append(c.toChar())
        }
        socket.soTimeout = 0
        val words = line.split(' ')
        return words.getOrNull(2)?.takeIf { words.size == 3 && words[0] == "NCBT1" && words[1] == token }
    }

    /** [port]: the one that the engine uses for the connection. */
    private fun met(port: Int, member: String) {
        synchronized(pipes) { pipes.values.firstOrNull { it.port == port } }?.link?.met(member)
    }

    // ---- from Bluetooth ----

    /** A value has come over a connection that this device has opened. One that does not follow the last one ends it. */
    fun received(link: NearbyLink, value: ByteArray) {
        val pipe = synchronized(pipes) { pipes[link] } ?: return
        if (!pipe.take(value)) end(pipe)
    }

    /** The system says that a connection is over. */
    fun closed(link: NearbyLink) {
        synchronized(pipes) { pipes[link] }?.let { end(it) }
    }

    /**
     * A value has come from a device that has called this one: [caller] is what the system calls that device, and [answers] makes the way back to it. The first one
     * opens the connection, because the caller speaks first. False: the value belongs to no connection, or it ends one.
     */
    fun receivedFrom(caller: String, value: ByteArray, answers: () -> NearbyLink): Boolean {
        val known = synchronized(pipes) { callers[caller] }
        if (known?.take(value) == true) return true
        // It has come back, and nobody has noticed that it was gone. Ending the last connection would end this one.
        val isBack = NearbyValues.isFirst(value)
        if (known != null) end(known, hangsUp = !isBack)
        if (!isBack) return false
        val pipe = join(Pipe(answers(), caller = caller))
        pipe.take(value)
        start("in") {
            try {
                Conn.connect(Endpoint(LOOPBACK, enginePort), 5_000).use { carry(pipe, it) }
            } catch (_: Exception) {
                end(pipe)
            }
        }
        return true
    }

    /** A device that has called this one has gone. */
    fun left(caller: String) {
        synchronized(pipes) { callers[caller] }?.let { end(it, hangsUp = false) }
    }

    // ---- connections ----

    private fun join(pipe: Pipe): Pipe {
        val isLate = synchronized(pipes) {
            pipes[pipe.link] = pipe
            pipe.caller?.let { callers[it] = pipe }
            isOver
        }
        if (isLate) end(pipe)
        return pipe
    }

    /** [hangsUp]: not when the other side has done so already. */
    private fun end(pipe: Pipe, hangsUp: Boolean = true) {
        synchronized(pipes) {
            if (pipes.remove(pipe.link) == null) return
            if (pipe.caller != null && callers[pipe.caller] === pipe) callers.remove(pipe.caller)
        }
        pipe.end()
        if (hangsUp) pipe.link.close()
    }

    /** Carries the bytes until one of the two sides is through. */
    private fun carry(pipe: Pipe, socket: Socket) {
        val writer = start("bytes") {
            try {
                pipe.writeTo(socket.getOutputStream())
            } catch (_: IOException) {
            } finally {
                // The other thread waits for the engine.
                socket.close()
            }
        }
        try {
            pipe.readFrom(socket.getInputStream())
        } catch (_: IOException) {
        }
        end(pipe)
        // What came before the end still reaches the engine.
        writer.join()
    }

    /** The two ends of one connection. [answer]: what the engine hears first. [port]: the one of the engine, when the engine has asked for it. */
    private class Pipe(val link: NearbyLink, val caller: String? = null, private val answer: ByteArray? = null, val port: Int = 0) {
        private val values = NearbyValues()
        /** What has come and waits for the engine. An empty piece is the end. */
        private val arrived = LinkedBlockingQueue<ByteArray>()
        @Volatile private var isOver = false

        /** False: the value does not follow the last one, or the connection is over. */
        fun take(value: ByteArray): Boolean = synchronized(arrived) {
            val piece = values.take(value)
            !isOver && piece != null && arrived.add(piece)
        }

        fun end() = synchronized(arrived) {
            isOver = true
            arrived.add(ByteArray(0))
        }

        fun writeTo(engine: OutputStream) {
            answer?.let(engine::write)
            while (true) {
                val piece = arrived.take()
                if (piece.isEmpty()) return
                engine.write(piece)
            }
        }

        /** Takes as much from the engine as fits into a value, whenever the one before is gone. */
        fun readFrom(engine: InputStream) {
            val piece = ByteArray(NearbyValues.LARGEST)
            while (!isOver) {
                val length = engine.read(piece, 0, (link.capacity - 1).coerceIn(1, piece.size))
                if (length <= 0 || !link.send(values.next(piece, length))) return
            }
        }
    }

    companion object {
        private const val LOOPBACK = "127.0.0.1"
        private const val LONGEST_REQUEST = 200

        /** Nothing from outside gets there. */
        internal fun loopback() = ServerSocket().apply { bind(InetSocketAddress(InetAddress.getByName(LOOPBACK), 0), 50) }

        private fun start(name: String, run: () -> Unit): Thread = thread(isDaemon = true, name = "nearclip-bt-$name", block = run)
    }
}
