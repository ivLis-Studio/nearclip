package studio.ivlis.nearclip.ui

import android.content.ClipData
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.provider.DocumentsContract
import android.provider.DocumentsContract.Document
import android.provider.OpenableColumns
import android.text.format.Formatter
import android.view.View
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.clickable
import androidx.compose.foundation.draganddrop.dragAndDropSource
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.Card
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.IconButton
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TopAppBar
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draganddrop.DragAndDropTransferData
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.pluralStringResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.core.net.toUri
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import studio.ivlis.nearclip.R
import studio.ivlis.nearclip.core.engine.EngineSnapshot
import studio.ivlis.nearclip.core.engine.FileTransfer
import studio.ivlis.nearclip.core.engine.NearclipEngine
import studio.ivlis.nearclip.core.model.MemberRecord
import studio.ivlis.nearclip.runtime.ClipFileProvider
import studio.ivlis.nearclip.ui.home.NearclipDrag
import studio.ivlis.nearclip.ui.components.Sym

@Composable
fun SendDeviceDialog(
    devices: List<MemberRecord>,
    onDismiss: () -> Unit,
    onDevice: (MemberRecord) -> Unit,
    onAll: (() -> Unit)? = null,
) {
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text(stringResource(R.string.transfer_choose_device)) },
        text = {
            LazyColumn {
                if (onAll != null) item {
                    TextButton(onClick = onAll) { Text(stringResource(R.string.transfer_all_devices)) }
                }
                items(devices, key = { it.id }) { device ->
                    TextButton(onClick = { onDevice(device) }, modifier = Modifier.fillMaxWidth()) {
                        Text(device.name, maxLines = 1, overflow = TextOverflow.Ellipsis)
                    }
                }
            }
        },
        confirmButton = { TextButton(onClick = onDismiss) { Text(stringResource(android.R.string.cancel)) } },
    )
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun FileTransferScreen(snapshot: EngineSnapshot, engine: NearclipEngine, onBack: () -> Unit) {
    val context = LocalContext.current
    val resolver = context.contentResolver
    val scope = rememberCoroutineScope()
    var chooseDevice by remember { mutableStateOf(false) }
    var target by remember { mutableStateOf<String?>(null) }
    var exporting by remember { mutableStateOf<String?>(null) }
    var busy by remember { mutableStateOf(false) }
    var message by remember { mutableStateOf<Int?>(null) }
    var confirmingDelete by remember { mutableStateOf<FileTransfer?>(null) }

    val pick = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocument()) { uri ->
        val peer = target
        target = null
        if (uri != null && peer != null) {
            busy = true
            message = null
            scope.launch {
                val success = withContext(Dispatchers.IO) {
                    runCatching {
                        val name = resolver.query(uri, arrayOf(OpenableColumns.DISPLAY_NAME), null, null, null)?.use {
                            if (it.moveToFirst()) it.getString(0) else null
                        } ?: "File"
                        checkNotNull(resolver.openInputStream(uri)).use { engine.queueFile(it, name, peer) }
                    }.isSuccess
                }
                busy = false
                if (!success) message = R.string.transfer_queue_failed
            }
        }
    }
    val save = rememberLauncherForActivityResult(ActivityResultContracts.CreateDocument("application/octet-stream")) { uri ->
        val id = exporting
        exporting = null
        if (uri != null && id != null) scope.launch {
            val success = withContext(Dispatchers.IO) {
                runCatching {
                    checkNotNull(resolver.openOutputStream(uri, "wt")).use { output -> engine.exportReceivedFile(id, output) }
                }.isSuccess
            }
            message = if (success) R.string.transfer_file_saved else R.string.transfer_save_failed
        }
    }

    Scaffold(topBar = {
        TopAppBar(
            title = { Text(stringResource(R.string.file_transfers)) },
            navigationIcon = {
                IconButton(onClick = onBack) { Sym(R.drawable.ic_arrow_back, stringResource(R.string.transfer_back)) }
            },
        )
    }) { padding ->
        LazyColumn(contentPadding = PaddingValues(16.dp), verticalArrangement = Arrangement.spacedBy(10.dp),
            modifier = Modifier.padding(padding)) {
            item {
                Button(onClick = { chooseDevice = true }, enabled = !busy && !snapshot.paused && snapshot.otherMembers.isNotEmpty()) {
                    Text(stringResource(R.string.transfer_send_file))
                }
            }
            if (busy) item { LinearProgressIndicator(Modifier.fillMaxWidth()) }
            item { message?.let { Text(stringResource(it), color = MaterialTheme.colorScheme.onSurfaceVariant) } }
            if (snapshot.fileTransfers.isEmpty()) item {
                Text(stringResource(R.string.transfer_empty), color = MaterialTheme.colorScheme.onSurfaceVariant)
            }
            // A copied batch that waits for the user is one row, answered as a whole (PROTOCOL §12.7, DESIGN §7.3).
            val waiting = snapshot.fileTransfers.filter { !it.outgoing && it.batch != null && it.status == "offered" }.groupBy { it.batch!! }
            val transfers = snapshot.fileTransfers.filterNot { it.hidden || it.batch in waiting.keys && it.status == "offered" }
            val library = snapshot.fileTransfers.filter { it.inLibrary }
            items(waiting.entries.toList(), key = { "batch:" + it.key }) { (batch, files) ->
                val first = files.first()
                val device = snapshot.members.firstOrNull { it.id == first.peer }?.name ?: stringResource(R.string.unknown_device)
                BatchCard(
                    count = maxOf(first.batchCount, files.size),
                    device = device,
                    size = Formatter.formatFileSize(context, maxOf(first.batchTotal, files.sumOf { it.size })),
                    waitsForWifi = files.any { it.waitReason == "wifi" },
                    onReceive = {
                        scope.launch {
                            val accepted = withContext(Dispatchers.IO) { engine.acceptBatch(batch) }
                            if (accepted.any { !it.second }) message = R.string.transfer_accept_failed
                        }
                    },
                    onDecline = { scope.launch { withContext(Dispatchers.IO) { engine.declineBatch(batch) } } },
                )
            }
            if (transfers.isNotEmpty()) item {
                Text(stringResource(R.string.file_transfers), style = MaterialTheme.typography.titleMedium)
            }
            items(transfers, key = { "transfer:" + it.id }) { item ->
                TransferCard(item, snapshot, engine, library = false,
                    onFailure = { message = it }, onDelete = { confirmingDelete = item },
                    onSave = { exporting = item.id; save.launch(item.name) })
            }
            if (library.isNotEmpty()) item {
                Text(stringResource(R.string.transfer_library), style = MaterialTheme.typography.titleMedium)
            }
            items(library, key = { "received:" + it.id }) { item ->
                // Long press drags the file out into another app (DESIGN §7.1); it is decrypted while it is read.
                Column(Modifier.dragAndDropSource { _ ->
                    DragAndDropTransferData(
                        ClipData.newUri(resolver, item.name, ClipFileProvider.receivedUri(context, item)), localState = NearclipDrag,
                        flags = View.DRAG_FLAG_GLOBAL or View.DRAG_FLAG_GLOBAL_URI_READ,
                    )
                }) {
                    TransferCard(item, snapshot, engine, library = true,
                        onFailure = { message = it }, onDelete = { confirmingDelete = item },
                        onSave = { exporting = item.id; save.launch(item.name) })
                }
            }
        }
    }

    confirmingDelete?.let { item ->
        AlertDialog(
            onDismissRequest = { confirmingDelete = null },
            title = { Text(stringResource(R.string.transfer_delete_title)) },
            text = { Text(stringResource(R.string.transfer_delete_body)) },
            confirmButton = { TextButton(onClick = {
                confirmingDelete = null
                if (!engine.deleteReceivedFile(item.id)) message = R.string.transfer_delete_failed
            }) { Text(stringResource(R.string.transfer_delete_file)) } },
            dismissButton = { TextButton(onClick = { confirmingDelete = null }) { Text(stringResource(android.R.string.cancel)) } },
        )
    }

    if (chooseDevice) SendDeviceDialog(snapshot.otherMembers, { chooseDevice = false }, { member ->
        chooseDevice = false
        target = member.id
        pick.launch(arrayOf("*/*"))
    })
}

/** "2 files copied on MacBook Pro · 4.5 MB" with Receive and Decline. One that waits for Wi-Fi starts by itself there (DESIGN §9.14). */
@Composable
private fun BatchCard(count: Int, device: String, size: String, waitsForWifi: Boolean, onReceive: () -> Unit, onDecline: () -> Unit) {
    Card {
        Column(Modifier.fillMaxWidth().padding(14.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            Text(pluralStringResource(R.plurals.copied_batch, count, count, device, size), style = MaterialTheme.typography.titleMedium)
            if (waitsForWifi) Text(stringResource(R.string.transfer_wait_wifi), style = MaterialTheme.typography.labelMedium)
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                Button(onClick = onReceive) { Text(stringResource(if (waitsForWifi) R.string.receive_now else R.string.batch_receive)) }
                TextButton(onClick = onDecline) { Text(stringResource(R.string.decline)) }
            }
        }
    }
}

@Composable
private fun TransferCard(item: FileTransfer, snapshot: EngineSnapshot, engine: NearclipEngine, library: Boolean,
                 onFailure: (Int) -> Unit, onDelete: () -> Unit, onSave: () -> Unit) {
    val context = LocalContext.current
    val peer = snapshot.otherMembers.firstOrNull { it.id == item.peer }
    FileTransferCard(item, peer?.name ?: stringResource(R.string.unknown_device), item.peer in snapshot.online && !snapshot.paused,
        unsupported = item.peer in snapshot.online && engine.supportsFiles(item.peer) == false,
        library = library,
        onAccept = {
            // The rest of a copied batch waits for the same reason.
            val accepted = item.batch?.let { batch -> engine.acceptBatch(batch).all { it.second } } ?: engine.acceptFile(item.id)
            if (!accepted) onFailure(R.string.transfer_accept_failed)
        },
        onCancel = { engine.cancelFile(item.id) },
        onRemove = { engine.dismissFile(item.id) },
        onRetry = { if (!engine.retryFile(item.id)) onFailure(R.string.transfer_queue_failed) },
        onDelete = onDelete, onSave = onSave,
        onOpen = item.savedTo?.let { place -> { if (!openSaved(context, place.toUri())) onFailure(R.string.file_open_failed) } },
    )
}

/** Opens a file in the folder the user chose (DESIGN §9.13), or shows the folder when no app opens such files. False when it is gone. */
private fun openSaved(context: Context, file: Uri): Boolean {
    fun open(uri: Uri, type: String?) = runCatching {
        context.startActivity(Intent(Intent.ACTION_VIEW).setDataAndType(uri, type).addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION))
    }.isSuccess
    val type = runCatching { context.contentResolver.getType(file) }.getOrNull() ?: return false
    return open(file, type) || open(DocumentsContract.buildDocumentUriUsingTree(file, DocumentsContract.getTreeDocumentId(file)), Document.MIME_TYPE_DIR)
}

@Composable
private fun FileTransferCard(
    item: FileTransfer,
    device: String,
    online: Boolean,
    unsupported: Boolean,
    library: Boolean,
    onAccept: () -> Unit,
    onCancel: () -> Unit,
    onRemove: () -> Unit,
    onRetry: () -> Unit,
    onDelete: () -> Unit,
    onSave: () -> Unit,
    /** It is in the folder the user chose, and Nearclip has no copy of it. */
    onOpen: (() -> Unit)?,
) {
    val waitsForWifi = item.waitReason == "wifi"
    val detail = when (item.waitReason) {
        "policy" -> R.string.transfer_policy_paused
        "peer_policy" -> R.string.transfer_peer_paused
        "wifi" -> R.string.transfer_wait_wifi
        "stalled" -> R.string.transfer_checking
        else -> when (item.status) {
        "waiting" -> if (unsupported) R.string.transfer_update else if (online) R.string.transfer_waiting_acceptance else R.string.transfer_waiting_device
        "offered" -> R.string.transfer_incoming
        "active" -> if (online) R.string.transfer_active else R.string.transfer_resume
        "completed" -> R.string.transfer_received
        "declined" -> R.string.transfer_declined
        "cancelled" -> R.string.transfer_cancelled
        else -> R.string.transfer_error
        }
    }
    val format = Formatter.formatFileSize(LocalContext.current, item.size)
    Card {
        Column(
            Modifier
                .then(if (onOpen == null) Modifier else Modifier.clickable(onClickLabel = stringResource(R.string.action_open, item.name), role = Role.Button, onClick = onOpen))
                .fillMaxWidth()
                .padding(14.dp),
            verticalArrangement = Arrangement.spacedBy(5.dp),
        ) {
            Text(item.name, style = MaterialTheme.typography.titleMedium, maxLines = 2, overflow = TextOverflow.Ellipsis)
            Text("$device · $format", style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
            if (item.status == "active" && item.size > 0) {
                LinearProgressIndicator(progress = { (item.bytes.toDouble() / item.size).toFloat().coerceIn(0f, 1f) }, modifier = Modifier.fillMaxWidth())
                val transferred = Formatter.formatFileSize(LocalContext.current, item.bytes)
                Text("$transferred / $format", style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
            }
            if (onOpen == null) Text(stringResource(detail), style = MaterialTheme.typography.labelMedium)
            else Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                Sym(R.drawable.ic_open_in_new, null, Modifier.size(16.dp), tint = MaterialTheme.colorScheme.primary)
                Text(stringResource(R.string.file_saved_to, item.savedIn.orEmpty()), color = MaterialTheme.colorScheme.primary, style = MaterialTheme.typography.labelMedium)
            }
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                if (item.status == "offered") {
                    Button(onClick = onAccept) { Text(stringResource(if (waitsForWifi) R.string.receive_now else R.string.transfer_accept)) }
                    TextButton(onClick = onCancel) { Text(stringResource(R.string.transfer_decline)) }
                } else if (!item.terminal) {
                    if (waitsForWifi) Button(onClick = onAccept) { Text(stringResource(R.string.receive_now)) }
                    TextButton(onClick = onCancel) { Text(stringResource(android.R.string.cancel)) }
                } else {
                    if (library) {
                        Button(onClick = onSave) { Text(stringResource(R.string.transfer_save)) }
                    }
                    if (item.outgoing && item.status == "failed") {
                        TextButton(onClick = onRetry) { Text(stringResource(R.string.transfer_retry)) }
                    }
                    if (library) TextButton(onClick = onDelete) { Text(stringResource(R.string.transfer_delete_file)) }
                    else TextButton(onClick = onRemove) { Text(stringResource(R.string.transfer_hide)) }
                }
            }
        }
    }
}
