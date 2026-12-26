package studio.ivlis.nearclip.core.nearby

/**
 * Cuts a stream into the values that Bluetooth carries, and puts them together again (PROTOCOL §16.10). The first byte of each is a counter: when one is missing,
 * everything after it is worth nothing.
 */
class NearbyValues {
    private var sent: Byte = 0
    private var expected: Byte = 0
    private var isOver = false

    /** The next value, with the first [length] bytes of [piece], which has to be shorter than the largest value. */
    fun next(piece: ByteArray, length: Int = piece.size): ByteArray {
        val value = ByteArray(length + 1)
        value[0] = sent++
        piece.copyInto(value, 1, 0, length)
        return value
    }

    /** The piece of the stream in a value that has come. Null: the connection is over, because the other side wants that or a value is missing. */
    fun take(value: ByteArray): ByteArray? {
        if (value.size < 2 || value[0] != expected) isOver = true
        if (isOver) return null
        expected++
        return value.copyOfRange(1, value.size)
    }

    companion object {
        /** The most a characteristic can hold. */
        internal const val LARGEST = 512

        /** Asks the other side to end the connection. Not every system lets the one that was called do that itself. */
        val END: ByteArray get() = byteArrayOf(0)

        /**
         * The most bytes in one value. Longer ones would be sent in parts, each with an answer of its own. [mtu]: what both sides have agreed on. The system needs
         * three bytes of it.
         */
        fun sizeFor(mtu: Int): Int = minOf(mtu - 3, LARGEST)

        /** Whether a value can be the first one of a connection. */
        fun isFirst(value: ByteArray): Boolean = value.size > 1 && value[0] == 0.toByte()
    }
}
