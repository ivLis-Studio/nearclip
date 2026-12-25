package studio.ivlis.nearclip.core.nearby

import studio.ivlis.nearclip.core.crypto.Crypto
import studio.ivlis.nearclip.core.crypto.Hex
import kotlin.experimental.and
import kotlin.experimental.or

/**
 * What the devices of a group call themselves over Bluetooth on a day, counted from 1970 in UTC (PROTOCOL §16.10). It changes every day, so that nobody
 * can follow them by it. spec/devices.py is the reference; spec/devices.json has the vectors.
 */
object NearbyNames {
    /** The service all of them offer, a UUID. */
    fun service(groupKey: ByteArray, day: Long): String {
        val b = Crypto.derive(groupKey, "nearby-$day", 16)
        b[6] = b[6] and 0x0F or 0x40
        b[8] = b[8] and 0x3F or 0x80.toByte()
        val hex = Hex.encode(b)
        return listOf(0..7, 8..11, 12..15, 16..19, 20..31).joinToString("-") { hex.substring(it) }
    }

    /** What one of them adds to it, so that the others know which one it is. */
    fun tag(groupKey: ByteArray, day: Long, device: String): String = Hex.encode(Crypto.derive(groupKey, "nearby-$day-$device", 4))
}
