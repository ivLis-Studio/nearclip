package studio.ivlis.nearclip.core

import kotlinx.serialization.json.JsonNull
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.jsonArray
import kotlinx.serialization.json.jsonPrimitive
import studio.ivlis.nearclip.core.model.SensitiveText
import studio.ivlis.nearclip.core.proto.Wire
import java.io.File
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertNull
import kotlin.test.assertTrue

/** Every case in spec/sensitive-vectors.json (PROTOCOL §12.6; spec/sensitive.py is the reference). */
class SensitiveTextTest {
    @Test
    fun vectors() {
        val path = System.getProperty("nearclip.sensitiveVectors") ?: "../../spec/sensitive-vectors.json"
        val cases = Wire.parseObject(File(path).readText())["cases"]!!.jsonArray
        assertTrue(cases.size >= 70)
        val failures = cases.mapNotNull { e ->
            val o = e as JsonObject
            val text = o["text"]!!.jsonPrimitive.content
            val want = o["kind"].let { if (it == null || it is JsonNull) null else it.jsonPrimitive.content }
            val got = SensitiveText.detect(text)
            if (got == want) null else "${o["name"]!!.jsonPrimitive.content}: want $want, got $got"
        }
        assertEquals(emptyList(), failures)
    }

    @Test
    fun cardLastDigits() {
        assertEquals("4242", SensitiveText.cardLast4("카드번호는 4242-4242-4242-4242 입니다"))
        assertEquals("0005", SensitiveText.cardLast4("3782 822463 10005"))
        assertNull(SensitiveText.cardLast4("4111 1111 1111 1112"))
    }
}
