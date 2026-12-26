package studio.ivlis.nearclip.ui.settings

import android.content.res.Configuration
import android.os.Build
import android.text.ShowSecretsSetting
import android.text.format.Formatter
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.annotation.StringRes
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.text.input.TextFieldState
import androidx.compose.foundation.text.input.TextObfuscationMode
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.IconButton
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.ModalBottomSheetProperties
import androidx.compose.material3.OutlinedSecureTextField
import androidx.compose.material3.SheetValue
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.runtime.snapshotFlow
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.autofill.ContentType
import androidx.compose.ui.draw.clip
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.ui.keepScreenOn
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.contentType
import androidx.compose.ui.semantics.error
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import androidx.fragment.app.FragmentActivity
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import kotlinx.coroutines.flow.drop
import kotlinx.coroutines.launch
import studio.ivlis.nearclip.R
import studio.ivlis.nearclip.core.engine.Backup
import studio.ivlis.nearclip.core.engine.BackupContents
import studio.ivlis.nearclip.runtime.BackupStep
import studio.ivlis.nearclip.runtime.Backups
import studio.ivlis.nearclip.runtime.Nearclip
import studio.ivlis.nearclip.ui.Format
import studio.ivlis.nearclip.ui.components.SwitchRow
import studio.ivlis.nearclip.ui.components.Sym
import studio.ivlis.nearclip.ui.home.findActivity
import studio.ivlis.nearclip.ui.theme.Brand

/** What starts a backup and a restore, and the system's dialog for the new file (DESIGN §9.11). */
class BackupDialogs(val create: () -> Unit, val restore: () -> Unit, val save: () -> Unit)

/** Belongs on every screen: a file can be opened from another app, once nothing [covers] Nearclip any more. */
@Composable
fun rememberBackupDialogs(runtime: Nearclip, covers: Boolean): BackupDialogs {
    val activity = LocalContext.current.findActivity() as? FragmentActivity
    val backups = runtime.backups
    // Their answer can come after Nearclip was closed and opened again, so they do not depend on the sheet.
    val save = rememberLauncherForActivityResult(ActivityResultContracts.CreateDocument("application/octet-stream")) { if (it != null) backups.write(it) }
    val open = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocument()) { if (it != null) backups.open(it) }

    fun confirmed(then: () -> Unit) {
        if (activity != null) runtime.lock.confirm(activity, then)
    }

    val requested by backups.requested.collectAsStateWithLifecycle()
    val step by backups.step.collectAsStateWithLifecycle()
    val busy = step is BackupStep.Running
    LaunchedEffect(requested, covers, busy) {
        val file = requested
        if (file == null || covers || busy) return@LaunchedEffect
        backups.request(null)
        confirmed { backups.open(file) }
    }
    return BackupDialogs(
        create = { confirmed(backups::create) },
        // Other apps do not know what a .nearclip file is, so all files can be chosen.
        restore = { confirmed { runCatching { open.launch(arrayOf("*/*")) } } },
        save = { runCatching { save.launch(backups.fileName) } },
    )
}

/** One sheet from the password to the result. */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun BackupSheet(backups: Backups, onSave: () -> Unit) {
    val current by backups.step.collectAsStateWithLifecycle()
    val step = current ?: return
    // What is running ends with its own button and not with a touch beside the sheet.
    val running = step is BackupStep.Running
    val mayHide by rememberUpdatedState(!running)
    val sheet = rememberModalBottomSheetState(skipPartiallyExpanded = true, confirmValueChange = { it != SheetValue.Hidden || mayHide })
    val scope = rememberCoroutineScope()
    val close: () -> Unit = { scope.launch { sheet.hide() }.invokeOnCompletion { backups.close() } }
    val restoring = when (step) {
        is BackupStep.Create, is BackupStep.Created -> false
        is BackupStep.Running -> step.restoring
        else -> true
    }
    ModalBottomSheet(
        onDismissRequest = backups::close,
        sheetState = sheet,
        sheetGesturesEnabled = !running,
        properties = ModalBottomSheetProperties(shouldDismissOnBackPress = !running, shouldDismissOnClickOutside = !running),
        containerColor = MaterialTheme.colorScheme.surface,
    ) {
        Column(
            Modifier
                .fillMaxWidth()
                .verticalScroll(rememberScrollState())
                .navigationBarsPadding()
                .padding(horizontal = 24.dp)
                .padding(bottom = 16.dp),
        ) {
            Text(stringResource(if (restoring) R.string.restore_button else R.string.backup_title), style = MaterialTheme.typography.headlineSmall)
            Spacer(Modifier.height(16.dp))
            when (step) {
                is BackupStep.Create -> NewPassword(step, onSave, close)
                is BackupStep.Running -> Progress(step, onCancel = backups::close)
                is BackupStep.Created -> Outcome(stringResource(R.string.backup_done, Format.number(LocalContext.current, step.items)), close)
                is BackupStep.Open -> KnownPassword(step, onUnlock = { backups.unlock(step) }, close)
                is BackupStep.Ready -> Contents(step.backup, onRestore = { backups.restore(step.backup) }, close)
                is BackupStep.Restored -> {
                    val context = LocalContext.current
                    Outcome(stringResource(R.string.restore_done, Format.number(context, step.result.added), Format.number(context, step.result.known)), close)
                }
                is BackupStep.Failed -> Outcome(stringResource(step.message), close, failed = true)
            }
        }
    }
}

@Composable
private fun NewPassword(form: BackupStep.Create, onSave: () -> Unit, onCancel: () -> Unit) {
    // Only what the user is through with is called wrong.
    var firstLeft by rememberSaveable { mutableStateOf(false) }
    var secondLeft by rememberSaveable { mutableStateOf(false) }
    val tooShort = firstLeft && form.password.text.isNotEmpty() && !form.longEnough
    val differs = form.repeated.text.isNotEmpty() && !form.same && (secondLeft || !form.password.text.startsWith(form.repeated.text))
    val focus = remember { FocusRequester() }
    // After a failed try all of it is typed already, and the keyboard would cover the button.
    LaunchedEffect(Unit) { if (form.password.text.isEmpty()) focus.requestFocus() }

    if (form.failed) {
        Message(stringResource(R.string.backup_failed), failed = true)
        Spacer(Modifier.height(16.dp))
    }
    PasswordField(
        form.password, R.string.backup_password, stringResource(R.string.backup_password_info), wrong = tooShort, ContentType.NewPassword,
        Modifier.focusRequester(focus), onLeft = { firstLeft = true },
    )
    Spacer(Modifier.height(12.dp))
    PasswordField(
        form.repeated, R.string.backup_repeat, if (differs) stringResource(R.string.backup_mismatch) else null, wrong = differs, ContentType.NewPassword,
        onLeft = { secondLeft = true }, onDone = { if (form.ready) onSave() else secondLeft = true },
    )
    Spacer(Modifier.height(16.dp))
    if (form.imageBytes > 0) {
        Box(Modifier.clip(RoundedCornerShape(24.dp))) {
            val size = Formatter.formatShortFileSize(LocalContext.current, form.imageBytes)
            SwitchRow(stringResource(R.string.backup_images, size), form.images) { form.images = it }
        }
        Spacer(Modifier.height(12.dp))
    }
    Text(itemsLine(form.contents), style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
    Buttons(R.string.save, form.ready, onSave, onCancel)
}

@Composable
private fun KnownPassword(form: BackupStep.Open, onUnlock: () -> Unit, onCancel: () -> Unit) {
    val ready = form.password.text.isNotEmpty() && !form.checking
    val focus = remember { FocusRequester() }
    LaunchedEffect(Unit) { focus.requestFocus() }
    LaunchedEffect(form) { snapshotFlow { form.password.text.toString() }.drop(1).collect { form.wrong = false } }

    Text(stringResource(R.string.restore_open), style = MaterialTheme.typography.bodyMedium)
    Spacer(Modifier.height(16.dp))
    PasswordField(
        form.password, R.string.backup_password, if (form.wrong) stringResource(R.string.restore_wrong_password) else null, wrong = form.wrong, ContentType.Password,
        Modifier.focusRequester(focus), onDone = { if (ready) onUnlock() },
    )
    // All of the file is read, which takes a while when it is large.
    Box(Modifier.padding(top = 12.dp).height(4.dp)) { if (form.checking) LinearProgressIndicator(Modifier.fillMaxWidth().keepScreenOn()) }
    Buttons(R.string.app_lock_unlock, ready, onUnlock, onCancel)
}

@Composable
private fun Contents(backup: Backup, onRestore: () -> Unit, onCancel: () -> Unit) {
    if (backup.created > 0) {
        Text(stringResource(R.string.restore_summary, Format.fullDateTime(LocalContext.current, backup.created)), style = MaterialTheme.typography.titleMedium)
        Spacer(Modifier.height(4.dp))
    }
    Text(itemsLine(backup.contents), style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
    Spacer(Modifier.height(16.dp))
    Text(stringResource(R.string.restore_info), style = MaterialTheme.typography.bodyMedium)
    Buttons(R.string.restore_button, backup.contents.items > 0, onRestore, onCancel)
}

@Composable
private fun Progress(step: BackupStep.Running, onCancel: () -> Unit) {
    Text(
        stringResource(if (step.restoring) R.string.restore_running else R.string.backup_running),
        Modifier.semantics { liveRegion = LiveRegionMode.Polite },
        style = MaterialTheme.typography.bodyLarge,
    )
    Spacer(Modifier.height(16.dp))
    // A phone that goes to sleep would not get further.
    LinearProgressIndicator(progress = { step.progress }, modifier = Modifier.fillMaxWidth().keepScreenOn())
    Spacer(Modifier.height(24.dp))
    CancelButton(onCancel)
}

@Composable
private fun Outcome(text: String, onDone: () -> Unit, failed: Boolean = false) {
    Message(text, failed)
    Spacer(Modifier.height(24.dp))
    MainButton(R.string.done, enabled = true, onDone)
}

@Composable
private fun Message(text: String, failed: Boolean) {
    Row(Modifier.semantics { liveRegion = LiveRegionMode.Polite }, verticalAlignment = Alignment.Top) {
        if (failed) Sym(R.drawable.ic_error_filled, null, Modifier.size(24.dp), tint = MaterialTheme.colorScheme.error)
        else Sym(R.drawable.ic_check_circle_filled, null, Modifier.size(24.dp), tint = Brand.Online)
        Spacer(Modifier.width(16.dp))
        Text(text, Modifier.weight(1f), style = MaterialTheme.typography.bodyLarge)
    }
}

@Composable
private fun itemsLine(contents: BackupContents): String {
    val context = LocalContext.current
    return stringResource(R.string.backup_items, Format.number(context, contents.items), Format.number(context, contents.pinned))
}

@Composable
private fun Buttons(@StringRes label: Int, enabled: Boolean, onClick: () -> Unit, onCancel: () -> Unit) {
    Spacer(Modifier.height(24.dp))
    MainButton(label, enabled, onClick)
    Spacer(Modifier.height(4.dp))
    CancelButton(onCancel)
}

@Composable
private fun MainButton(@StringRes label: Int, enabled: Boolean, onClick: () -> Unit) {
    Button(
        onClick,
        Modifier
            .fillMaxWidth()
            .heightIn(min = 48.dp),
        enabled,
    ) { Text(stringResource(label)) }
}

@Composable
private fun CancelButton(onCancel: () -> Unit) {
    TextButton(
        onCancel,
        Modifier
            .fillMaxWidth()
            .heightIn(min = 48.dp),
    ) { Text(stringResource(R.string.cancel)) }
}

/** The last letter shows for a moment. Android 17 hides that one, too, when it comes from a keyboard, unless the user has set it otherwise. Compose does not ask for that yet. */
@Composable
private fun hidden(): TextObfuscationMode {
    val context = LocalContext.current
    val hasKeyboard = LocalConfiguration.current.hardKeyboardHidden == Configuration.HARDKEYBOARDHIDDEN_NO
    val showsLast = Build.VERSION.SDK_INT < 37 || if (hasKeyboard) ShowSecretsSetting.shouldShowPhysicalInput(context) else ShowSecretsSetting.shouldShowTouchInput(context)
    return if (showsLast) TextObfuscationMode.RevealLastTyped else TextObfuscationMode.Hidden
}

/** [hint] stands under the field and says what is [wrong]. [onDone]: the key at the end of the last field. */
@Composable
private fun PasswordField(
    text: TextFieldState, @StringRes label: Int, hint: String?, wrong: Boolean, type: ContentType, modifier: Modifier = Modifier,
    onLeft: () -> Unit = {}, onDone: (() -> Unit)? = null,
) {
    var visible by rememberSaveable { mutableStateOf(false) }
    var entered by remember { mutableStateOf(false) }
    OutlinedSecureTextField(
        state = text,
        modifier = modifier
            .fillMaxWidth()
            .onFocusChanged {
                if (entered && !it.isFocused) onLeft()
                entered = it.isFocused
            }
            .semantics {
                contentType = type
                if (wrong && hint != null) error(hint)
            },
        label = { Text(stringResource(label)) },
        trailingIcon = {
            IconButton(onClick = { visible = !visible }) {
                Sym(if (visible) R.drawable.ic_visibility_off else R.drawable.ic_visibility, stringResource(if (visible) R.string.action_hide else R.string.action_show))
            }
        },
        supportingText = if (hint == null) null else ({ Text(hint) }),
        isError = wrong,
        textObfuscationMode = if (visible) TextObfuscationMode.Visible else hidden(),
        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Password, imeAction = if (onDone != null) ImeAction.Done else ImeAction.Next),
        onKeyboardAction = { next -> if (onDone != null) onDone() else next() },
    )
}
