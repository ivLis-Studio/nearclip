package studio.ivlis.nearclip.ui.settings

import android.icu.text.DisplayContext
import android.icu.text.ListFormatter
import android.icu.text.LocaleDisplayNames
import android.icu.util.ULocale
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Checkbox
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.unit.dp
import studio.ivlis.nearclip.R
import studio.ivlis.nearclip.runtime.OcrLanguage

/** "Korean and English", in the language of the app. */
@Composable
fun languageNames(languages: Set<OcrLanguage>): String {
    val locale = LocalConfiguration.current.locales[0]
    val names = languageNamesIn(ULocale.forLocale(locale))
    // Some languages write them in lower case, except at the beginning.
    return ListFormatter.getInstance(locale).format(languages.sorted().map { names.localeDisplayName(it.tag) }).replaceFirstChar { it.titlecase(locale) }
}

/** "Simplified Chinese" rather than "Chinese (Simplified)". */
private fun languageNamesIn(locale: ULocale, vararg more: DisplayContext) = LocaleDisplayNames.getInstance(locale, DisplayContext.DIALECT_NAMES, *more)

/** "Languages in images" (DESIGN §9.17). At least one stays on. */
@Composable
fun LanguagesDialog(current: Set<OcrLanguage>, onDismiss: () -> Unit, onChoose: (Set<OcrLanguage>) -> Unit) {
    val names = languageNamesIn(ULocale.forLocale(LocalConfiguration.current.locales[0]), DisplayContext.CAPITALIZATION_FOR_UI_LIST_OR_MENU)
    var chosen by rememberSaveable { mutableStateOf(current.toList()) }
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text(stringResource(R.string.ocr_languages)) },
        text = {
            Column(Modifier.verticalScroll(rememberScrollState())) {
                Text(stringResource(R.string.ocr_languages_info), style = MaterialTheme.typography.bodyMedium)
                Spacer(Modifier.height(12.dp))
                for (language in OcrLanguage.entries) {
                    val on = language in chosen
                    val changeable = !on || chosen.size > 1
                    Row(
                        Modifier
                            .fillMaxWidth()
                            .toggleable(on, enabled = changeable, role = Role.Checkbox) { chosen = if (it) chosen + language else chosen - language }
                            .padding(vertical = 12.dp),
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        Checkbox(checked = on, onCheckedChange = null, enabled = changeable)
                        Spacer(Modifier.width(12.dp))
                        Text(names.localeDisplayName(language.tag), style = MaterialTheme.typography.bodyLarge)
                    }
                }
            }
        },
        confirmButton = { TextButton(onClick = { onChoose(chosen.toSet()); onDismiss() }) { Text(stringResource(R.string.ok)) } },
        dismissButton = { TextButton(onClick = onDismiss) { Text(stringResource(R.string.cancel)) } },
    )
}
