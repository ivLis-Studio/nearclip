package studio.ivlis.nearclip.core.engine

import studio.ivlis.nearclip.core.model.AutoFolder
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.model.DeviceRule
import studio.ivlis.nearclip.core.model.Endpoint
import studio.ivlis.nearclip.core.model.MemberRecord
import studio.ivlis.nearclip.core.model.RuleItem
import studio.ivlis.nearclip.core.tailnet.PeerRoute
import studio.ivlis.nearclip.core.tailnet.TailnetStatus

/** [link]: what the QR code holds, the address of a page with the same values (PROTOCOL §16.9). */
data class TicketInfo(val uri: String, val link: String, val expiresAt: Long, val hosts: List<String>, val port: Int)

/** [waiting], when merging: names of this group's members that are away and follow when they reconnect (PROTOCOL §5.3). */
data class PairPromptInfo(
    val peerId: String, val name: String, val platform: String, val sas: String, val merge: Boolean = false,
    val waiting: List<String> = emptyList(),
)

/** A device found with DNS-SD (fed in by the platform layer; the engine itself does not browse). */
data class DiscoveredService(
    val id: String,
    val name: String,
    val platform: String,
    val groupTag: String,
    val pairingMode: Boolean,
    val endpoints: List<Endpoint>,
)

/** Result of a local send. [peers] is the number of member sessions the clip was sent to right away. */
data class SendResult(val clip: Clip?, val peers: Int, val tooLarge: Boolean = false, val paused: Boolean = false)

/** Files offered as one copied batch (PROTOCOL §12.7): [ids] are the file transfers, one per file and member. */
data class CopiedBatch(val batch: String, val ids: List<String>, val peers: Int)

/** Local storage of received files and of images in history (PROTOCOL §12.9). */
data class StorageUsage(val files: Int, val fileBytes: Long, val images: Int, val imageBytes: Long)

/** PROTOCOL §12.8: why a member needs pairing again. */
object Repair {
    const val REKEY = "rekey"
    const val MISMATCH = "mismatch"
}

/** The battery of a device (PROTOCOL §13.3): [level] is 0–100. */
data class Battery(val level: Int, val charging: Boolean)

/** Where a member stands after a connection check (PROTOCOL §13.6); [route] while it is connected. */
data class MemberCheck(val id: String, val state: State, val route: PeerRoute? = null) {
    enum class State(val wire: String) {
        CONNECTED("connected"),
        /** Was away and gets the current key when it connects (§5.3, §16.2). */
        WAITING("waiting"),
        /** Needs pairing again (§12.8). */
        PAIRING("pairing"),
        /** On this network, but no connection opened. */
        BLOCKED("blocked"),
        MISSING("missing"),
    }
}

/**
 * A live image arriving from another device (PROTOCOL §6.6), for progress UI. A transfer ends with the clip's
 * [EngineEvent.ClipAdded] or with [State.FAILED].
 */
data class IncomingTransfer(
    /** Id of the clip being transferred. */
    val id: String,
    /** The device the image was copied on. */
    val from: String,
    val state: State,
    val received: Long,
    /** 0 while the other device is still encoding the image. */
    val total: Long,
    /** [State.FAILED]: cancelled, disconnected, corrupt or timeout. */
    val reason: String? = null,
) {
    enum class State(val wire: String) { PREPARING("preparing"), RECEIVING("receiving"), FAILED("failed") }

    /** 0…1, or null while the size is unknown. */
    val fraction: Float? get() = if (total > 0) minOf(1f, received.toFloat() / total) else null
}

sealed class EngineEvent {
    data class Ready(val port: Int, val groupId: String, val groupTag: String) : EngineEvent()
    data class TicketCreated(val ticket: TicketInfo) : EngineEvent()
    data object TicketExpired : EngineEvent()
    /** Joiner side of code pairing: show this code and wait. */
    data class PairSas(val sas: String, val peerName: String, val peerPlatform: String, val confirmOffer: Boolean = false, val merge: Boolean = false) : EngineEvent()
    /** Inviter side of code pairing: ask the user. */
    data class PairPrompt(val prompt: PairPromptInfo) : EngineEvent()
    data object PairPromptDismissed : EngineEvent()
    data class Paired(val groupId: String, val peerId: String, val peerName: String, val peerPlatform: String, val joined: Boolean) : EngineEvent()
    data class PairFailed(val reason: String, val peerName: String?) : EngineEvent()
    data class PeerUp(val record: MemberRecord, val route: PeerRoute = PeerRoute.LAN) : EngineEvent()
    data class PeerDown(val id: String) : EngineEvent()
    /**
     * A clip entered the history. [local]: produced on this device. [apply]: a live clip from another device
     * that is newer than anything produced or applied here, so it should go to the system clipboard.
     */
    data class ClipAdded(val clip: Clip, val live: Boolean, val apply: Boolean, val local: Boolean, val sentTo: Int) : EngineEvent()
    /** Clips of the earlier history of another device, many at once (PROTOCOL §16.3). Nothing of it is new or for the clipboard. */
    data class ClipsCaughtUp(val clips: List<Clip>) : EngineEvent()
    /** How far the earlier history of [peer] is here (PROTOCOL §16.3). [done]: that is all of it. */
    data class HistoryReceived(val peer: String, val progress: HistoryProgress, val done: Boolean) : EngineEvent()
    /** Progress of a live image from another device (PROTOCOL §6.6). */
    data class Transfer(val transfer: IncomingTransfer) : EngineEvent()
    data class ClipsDeleted(val ids: List<String>) : EngineEvent()
    /** These clips were taken back, here or on another device (PROTOCOL §16.8): a clipboard that still holds one of them is cleared. */
    data class TakenBack(val ids: List<String>) : EngineEvent()
    /**
     * Every file of a copied batch arrived (PROTOCOL §12.7). [apply]: it was copied after the last clipboard action here and
     * syncing is on, so a computer puts the files on its clipboard.
     */
    data class FileBatchReceived(val batch: String, val from: String, val apply: Boolean, val files: List<FileTransfer>) : EngineEvent()
    /** A connected device asks to open a link here (PROTOCOL §13.2). The app answers with [NearclipEngine.answerOpen]. */
    data class OpenRequest(val id: String, val url: String, val from: String) : EngineEvent()
    /** A member told its battery level, or it is not known any more because the session closed (PROTOCOL §13.3). */
    data class PeerStatus(val id: String, val battery: Battery?) : EngineEvent()
    /** The recognized text of an image clip was stored, from here or from another device (PROTOCOL §13.4). */
    data class ImageTextStored(val id: String, val text: String) : EngineEvent()
    /** The folder of a stored clip changed, here or on another device (PROTOCOL §14.3). */
    data class FolderChanged(val id: String, val name: String) : EngineEvent()
    /** The title of a link was stored, from here or from another device (PROTOCOL §14.4). */
    data class TitleStored(val id: String, val title: String) : EngineEvent()
    /** The keywords of a stored clip changed, here or on another device (PROTOCOL §15.2). */
    data class KeywordsChanged(val id: String, val words: List<String>) : EngineEvent()
    /** The picture of a link was stored, from here or from another device (PROTOCOL §15.3): [sha] is the SHA-256 of the JPEG. */
    data class LinkPictureStored(val id: String, val sha: String) : EngineEvent()
    /** What the devices of the group get changed, here or on another device (PROTOCOL §14.5): all rules that are kept now. */
    data class RulesChanged(val rules: List<RuleItem>) : EngineEvent()
    /** A folder that fills itself changed, here or on another device (PROTOCOL §16.4): all that there are now. */
    data class AutoFoldersChanged(val rules: List<AutoFolder>) : EngineEvent()
    data class MembersChanged(val members: List<MemberRecord>) : EngineEvent()
    data class Left(val reason: String) : EngineEvent()
    data class TooLarge(val kind: String) : EngineEvent()
    /** The embedded Tailscale node changed state (remote connection). */
    data class TailnetChanged(val status: TailnetStatus) : EngineEvent()
    data class Log(val message: String) : EngineEvent()
}

data class EngineSnapshot(
    val deviceId: String,
    val deviceName: String,
    val platform: String,
    val groupId: String,
    val groupTag: String,
    /** All member records including this device and tombstones, oldest first. */
    val members: List<MemberRecord>,
    val online: Set<String>,
    val lastSeen: Map<String, Long>,
    /** The history is still being read from the disk, which takes a moment when it is large. */
    val isReading: Boolean,
    /** All local clips (every group), newest first. */
    val history: List<Clip>,
    val nearby: List<DiscoveredService>,
    val port: Int,
    val running: Boolean,
    val paused: Boolean,
    val pairingMode: Boolean,
    val ticket: TicketInfo?,
    val prompt: PairPromptInfo?,
    val joining: Boolean,
    val addresses: List<String>,
    /** Route of every connected member. */
    val routes: Map<String, PeerRoute> = emptyMap(),
    val remoteEnabled: Boolean = false,
    val tailnet: TailnetStatus = TailnetStatus.OFF,
    val fileTransfers: List<FileTransfer> = emptyList(),
    val clipReceiptPeers: Set<String> = emptySet(),
    /** Members that need pairing again, with the reason (PROTOCOL §12.8: [Repair.REKEY] or [Repair.MISMATCH]). */
    val repair: Map<String, String> = emptyMap(),
    /** Members that were away while the key changed and get the current one when they connect (PROTOCOL §5.3, §16.2). */
    val waiting: Set<String> = emptySet(),
    /** Connected members that can be asked to open a link (PROTOCOL §13.2) and that this device sends to. */
    val openPeers: Set<String> = emptySet(),
    /** Battery of the connected members that have one (PROTOCOL §13.3). */
    val batteries: Map<String, Battery> = emptyMap(),
    /** What the devices of the group get, by device id; without an entry everything (PROTOCOL §14.5). */
    val rules: Map<String, DeviceRule> = emptyMap(),
    /** The folders that fill themselves, in the order in which they were made (PROTOCOL §16.4). */
    val autoFolders: List<AutoFolder> = emptyList(),
    /** This device joined without the history of the others and can still get it (PROTOCOL §16.3). */
    val lacksHistory: Boolean = false,
    /** While the earlier history of other devices comes in. */
    val historyProgress: HistoryProgress? = null,
) {
    val me: MemberRecord? get() = members.firstOrNull { it.id == deviceId }
    val otherMembers: List<MemberRecord> get() = members.filter { it.id != deviceId && !it.removed }
    val onlineCount: Int get() = otherMembers.count { it.id in online }
}
