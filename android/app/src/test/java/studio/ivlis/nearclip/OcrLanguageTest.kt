package studio.ivlis.nearclip

import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Test
import studio.ivlis.nearclip.runtime.ClipboardBridge.Seen
import studio.ivlis.nearclip.runtime.OcrLanguage
import studio.ivlis.nearclip.runtime.OcrLanguage.CHINESE_SIMPLIFIED
import studio.ivlis.nearclip.runtime.OcrLanguage.CHINESE_TRADITIONAL
import studio.ivlis.nearclip.runtime.OcrLanguage.ENGLISH
import studio.ivlis.nearclip.runtime.OcrLanguage.GERMAN
import studio.ivlis.nearclip.runtime.OcrLanguage.JAPANESE
import studio.ivlis.nearclip.runtime.OcrLanguage.KOREAN
import studio.ivlis.nearclip.runtime.OcrLanguage.SPANISH
import studio.ivlis.nearclip.runtime.Secret
import java.util.Locale

/** What is on before the user chooses (DESIGN §9.17). */
class OcrLanguageTest {
    private fun defaults(vararg tags: String) = OcrLanguage.defaults(tags.map(Locale::forLanguageTag))

    @Test
    fun followsTheLanguagesOfThePhone() {
        assertEquals(setOf(KOREAN, ENGLISH), defaults("ko-KR", "en-US"))
        assertEquals(setOf(JAPANESE, ENGLISH), defaults("ja-JP"))
        assertEquals(setOf(SPANISH, GERMAN, ENGLISH), defaults("es-MX", "fr-FR", "de-AT"))
        // As in 1.6 where nothing else is chosen.
        assertEquals(setOf(KOREAN, ENGLISH), defaults("en-GB"))
        assertEquals(setOf(KOREAN, ENGLISH), defaults("fr-FR"))
        assertEquals(setOf(KOREAN, ENGLISH), defaults())
    }

    @Test
    fun knowsWhichChineseIsMeant() {
        for (tag in listOf("zh-CN", "zh-SG", "zh-Hans-CN", "zh-Hans-HK", "zh", "yue-Hans-CN")) assertEquals(setOf(CHINESE_SIMPLIFIED, ENGLISH), defaults(tag), tag)
        for (tag in listOf("zh-TW", "zh-HK", "zh-Hant-TW", "zh-Hant-US", "yue-HK", "yue")) assertEquals(setOf(CHINESE_TRADITIONAL, ENGLISH), defaults(tag), tag)
    }
}

/** What has to be cleared from the clipboard, and only that (PROTOCOL §14.8). */
class SecretTest {
    @Test
    fun onlyAClipboardThatDidNotChangeIsCleared() {
        val copiedHere = Secret(mark = null, stamp = 1_000, due = 0, isCode = false)
        assertEquals(true, copiedHere.isIn(Seen("", 1_000)))
        assertEquals(false, copiedHere.isIn(Seen("", 1_001)))
        // Written in the background, where Android does not tell the time of it.
        val written = Secret(mark = "clip-1", stamp = null, due = 0, isCode = false)
        assertEquals(true, written.isIn(Seen("clip-1", 5_000)))
        assertEquals(false, written.isIn(Seen("clip-2", 5_000)))
        assertEquals(false, written.isIn(Seen("", 5_000)))
        assertEquals(false, Secret(null, null, 0, false).isIn(Seen("", 5_000)))
    }
}
