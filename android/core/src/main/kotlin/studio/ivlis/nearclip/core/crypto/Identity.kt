package studio.ivlis.nearclip.core.crypto

import java.security.MessageDigest
import java.security.PrivateKey
import java.security.interfaces.ECPrivateKey

/**
 * The key pair of this installation (PROTOCOL §16.2). Every member of a group knows its key, also one that was removed, so with the identity a
 * device shows which one it is. spec/devices.py is the reference; spec/devices.json has the vectors.
 */
class Identity(private val secret: PrivateKey, private val public: ByteArray) {
    /** The public key as it stands in the member record. */
    val key: String = B64u.encode(public)

    /** What shows it in one session, to the device that made the key [ephemeral] for it. [transcript]: TH of §4.1. */
    fun proof(ephemeral: ByteArray, transcript: ByteArray): String = B64u.encode(sign(P256.ecdh(secret, ephemeral), transcript))

    /** Both keys, the public one first (X9.63). */
    fun encode(): ByteArray = concat(public, P256.fixed32((secret as ECPrivateKey).s))

    companion object {
        private const val PUBLIC_BYTES = 65

        fun generate(): Identity = P256.generate().let { Identity(it.private, it.publicX963) }

        /** Throws when these are no such keys. */
        fun decode(bytes: ByteArray): Identity {
            require(bytes.size == PUBLIC_BYTES + 32) { "identity size" }
            val public = bytes.copyOf(PUBLIC_BYTES)
            P256.decode(public)
            return Identity(P256.privateFromScalar(bytes.copyOfRange(PUBLIC_BYTES, bytes.size)), public)
        }

        /** The public key of another device in the form that is stored and compared, or null when it is no point of the curve. */
        fun validKey(key: String?): String? {
            val bytes = B64u.decodeOrNull(key?.takeIf { it.length <= 100 }) ?: return null
            return try { P256.decode(bytes); B64u.encode(bytes) } catch (_: Exception) { null }
        }

        /** Whether [proof] comes from the device with the public key [key], in the session for which this one made the key [ephemeral]. */
        fun isShown(key: String, proof: String?, ephemeral: PrivateKey, transcript: ByteArray): Boolean {
            val shown = B64u.decodeOrNull(proof) ?: return false
            return try { MessageDigest.isEqual(shown, sign(P256.ecdh(ephemeral, B64u.decode(key)), transcript)) } catch (_: Exception) { false }
        }

        private fun sign(shared: ByteArray, transcript: ByteArray) = Crypto.hmacSha256(Crypto.derive(shared, "identity", 32), transcript)
    }
}
