package studio.ivlis.nearclip.core

import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonNull
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put
import studio.ivlis.nearclip.core.crypto.B64u
import studio.ivlis.nearclip.core.crypto.Hex
import studio.ivlis.nearclip.core.crypto.Identity
import studio.ivlis.nearclip.core.crypto.P256
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.model.HistoryDigest
import studio.ivlis.nearclip.core.model.newId
import studio.ivlis.nearclip.core.nearby.NearbyNames
import studio.ivlis.nearclip.core.pairing.PairingUri
import studio.ivlis.nearclip.core.proto.Wire
import studio.ivlis.nearclip.core.proto.arr
import studio.ivlis.nearclip.core.proto.long
import studio.ivlis.nearclip.core.proto.obj
import studio.ivlis.nearclip.core.proto.objects
import studio.ivlis.nearclip.core.proto.str
import java.io.File
import kotlin.test.Test
import kotlin.test.assertContentEquals
import kotlin.test.assertEquals
import kotlin.test.assertFails
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue

/** Every case in spec/devices.json (PROTOCOL §16.2, §16.3, §16.9, §16.10; spec/devices.py is the reference). */
class DevicesVectorsTest {
    private val vectors = Wire.parseObject(File(System.getProperty("nearclip.devices") ?: "../../spec/devices.json").readText())

    private fun cases(vararg path: String): List<JsonObject> =
        assertNotNull(path.dropLast(1).fold(vectors) { o, name -> o.obj(name)!! }.arr(path.last())).objects().also { assertTrue(it.isNotEmpty()) }

    @Test
    fun proofs() {
        val v = assertNotNull(vectors.obj("identity"))
        val (public, ephemeral) = listOf("public_b64u", "ephemeral_public_b64u").map { B64u.decode(v.str(it)!!) }
        val transcript = Hex.decode(v.str("transcript")!!)
        val identity = Identity(P256.privateFromScalar(Hex.decode(v.str("private")!!)), public)
        assertEquals(v.str("public_b64u"), identity.key)
        assertEquals(v.str("proof_b64u"), identity.proof(ephemeral, transcript))
        val own = P256.privateFromScalar(Hex.decode(v.str("ephemeral_private")!!))
        assertTrue(Identity.isShown(identity.key, v.str("proof_b64u"), own, transcript))
        // Another device, another session, and what is no proof.
        assertFalse(Identity.isShown(Identity.generate().key, v.str("proof_b64u"), own, transcript))
        assertFalse(Identity.isShown(identity.key, v.str("proof_b64u"), P256.generate().private, transcript))
        assertFalse(Identity.isShown(identity.key, v.str("proof_b64u"), own, transcript.reversedArray()))
        for (bad in listOf(null, "", "!", "AAAA", v.str("proof_b64u")!!.dropLast(1))) assertFalse(Identity.isShown(identity.key, bad, own, transcript), bad)
    }

    @Test
    fun identitiesAreKeptAndChecked() {
        val identity = Identity.generate()
        val kept = Identity.decode(identity.encode())
        assertEquals(identity.key, kept.key)
        val session = P256.generate()
        assertEquals(identity.proof(session.publicX963, ByteArray(32)), kept.proof(session.publicX963, ByteArray(32)))
        for (bad in listOf(ByteArray(0), ByteArray(97), identity.encode().copyOf(96))) assertFails { Identity.decode(bad) }

        assertEquals(identity.key, Identity.validKey(identity.key + "="))
        val public = B64u.decode(identity.key)
        val elsewhere = public.clone().also { it[64] = (it[64] + 1).toByte() }
        val outside = byteArrayOf(4) + ByteArray(64) { -1 }
        for (bad in listOf(null, "", "no key!", B64u.encode(public.copyOf(64)), B64u.encode(elsewhere), B64u.encode(outside), B64u.encode(ByteArray(65)), "A".repeat(1_000_000)))
            assertNull(Identity.validKey(bad), bad?.take(20))
    }

    @Test
    fun days() {
        for (case in cases("days")) {
            val clips = case.arr("clips")!!.objects().map { Clip(it.str("id")!!, it.long("ts")!!, newId(), "text", groupId = "") }
            val days = HistoryDigest.days(clips.shuffled())
            assertEquals(case["out"], buildJsonObject {
                put("all", HistoryDigest.all(days))
                put("items", JsonArray(days.map { buildJsonObject { put("d", it.day); put("n", it.count); put("x", it.value) } }))
            })
        }
        assertEquals(-1, HistoryDigest.dayOf(-1), "before 1970 it goes on the same way")
    }

    @Test
    fun pairingLinks() {
        for (case in cases("links", "make")) assertEquals(case.str("out"), PairingUri.link(case.str("in")!!))
        for (case in cases("links", "read")) {
            val read = PairingUri.fields(case.str("in")!!)?.let { all -> JsonObject(all.mapValues { JsonPrimitive(it.value) }) } ?: JsonNull
            assertEquals(case["out"], read, case.str("in"))
        }
        val uri = PairingUri(newId(), "준서의 Mac & co #1", "mac", listOf("192.168.0.12", "10.0.0.5"), 45821, ByteArray(16) { it.toByte() })
        assertEquals(uri, PairingUri.parse(uri.build()))
        assertEquals(uri, PairingUri.parse(" " + uri.link() + "\n"))
        assertEquals("50% off", PairingUri.parse(uri.build().replace(Regex("nm=[^&]*"), "nm=50% off"))?.name, "what is no code stays")
        for (bad in listOf("p=0", "p=65536", "p=x", "s=AAAA", "s=", "id=x", "v=2")) assertNull(PairingUri.parse(uri.link() + "&" + bad), bad)
    }

    @Test
    fun namesOverBluetooth() {
        for (case in cases("nearby")) {
            val key = Hex.decode(case.str("key")!!)
            val before = key.clone()
            assertEquals(case.str("service"), NearbyNames.service(key, case.long("day")!!))
            assertEquals(case.str("tag"), NearbyNames.tag(key, case.long("day")!!, case.str("device")!!))
            assertContentEquals(before, key)
        }
    }
}
