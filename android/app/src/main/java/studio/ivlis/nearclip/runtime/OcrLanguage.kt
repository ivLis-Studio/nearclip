package studio.ivlis.nearclip.runtime

import android.content.Context
import java.util.Locale

/**
 * The languages Nearclip can read in images (DESIGN §9.17), in the order Tesseract gets them. The settings of the first model count
 * for all, and only the East Asian ones know that not every gap is a space. English is last: it reads the letters of the others
 * without their accents. [model]: the file in assets/tessdata, [tag]: for its name.
 */
enum class OcrLanguage(val model: String, val tag: String) {
    KOREAN("kor", "ko"),
    JAPANESE("jpn", "ja"),
    CHINESE_SIMPLIFIED("chi_sim", "zh-Hans"),
    CHINESE_TRADITIONAL("chi_tra", "zh-Hant"),
    SPANISH("spa", "es"),
    GERMAN("deu", "de"),
    ENGLISH("eng", "en");

    companion object {
        /** The user's choice or, before there is one, the languages of the phone. */
        fun chosen(context: Context, settings: AppSettings): Set<OcrLanguage> =
            settings.ocrLanguages ?: context.resources.configuration.locales.let { all -> defaults(List(all.size()) { all[it] }) }

        /** What is on until the user chooses: the ones among the [phone]'s languages, English, and Korean when there is nothing else. */
        fun defaults(phone: List<Locale>): Set<OcrLanguage> {
            val own = phone.mapNotNull(::of).toSet() + ENGLISH
            return if (own.size > 1) own else own + KOREAN
        }

        fun ofModels(models: Collection<String>): Set<OcrLanguage> = entries.filter { it.model in models }.toSet()

        private fun of(locale: Locale): OcrLanguage? = when (locale.language) {
            // Traditional where the script says so or, without one, where it is written.
            "zh" -> if (locale.script == "Hant" || locale.script.isEmpty() && locale.country in setOf("TW", "HK", "MO")) CHINESE_TRADITIONAL else CHINESE_SIMPLIFIED
            "yue" -> if (locale.script == "Hans") CHINESE_SIMPLIFIED else CHINESE_TRADITIONAL
            else -> entries.firstOrNull { it.tag == locale.language }
        }
    }
}
