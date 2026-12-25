package studio.ivlis.nearclip.core.engine

import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put
import kotlinx.serialization.json.putJsonArray
import kotlinx.serialization.json.putJsonObject
import studio.ivlis.nearclip.core.crypto.B64u
import studio.ivlis.nearclip.core.crypto.Crypto
import studio.ivlis.nearclip.core.crypto.readU32
import studio.ivlis.nearclip.core.crypto.utf8
import studio.ivlis.nearclip.core.model.AutoFolderItem
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.model.DayDigest
import studio.ivlis.nearclip.core.model.Endpoint
import studio.ivlis.nearclip.core.model.Formats
import studio.ivlis.nearclip.core.model.Group
import studio.ivlis.nearclip.core.model.MemberRecord
import studio.ivlis.nearclip.core.model.RuleItem
import studio.ivlis.nearclip.core.model.Tombstone
import studio.ivlis.nearclip.core.proto.Wire
import java.util.Locale

/** Builders for the JSON messages of PROTOCOL §4–§6. */
internal object Msg {
    val PING: JsonObject = buildJsonObject { put("t", "ping") }
    val PONG: JsonObject = buildJsonObject { put("t", "pong") }
    val PAIR_DECLINE: JsonObject = buildJsonObject { put("t", "pair_decline") }

    const val IMAGE_TEXT = "imgtext1"
    /** welcome.features (PROTOCOL §6.8, §11, §12.1, §13.1, §14.1, §15.1, §16.1). */
    val FEATURES = listOf("policy1", "rekey1", "file1", "filewindow1", "freshhistory1", "clipreceipt1", "clear1", "receipt2", "pin1", "fileclip1", "merge1",
        "open1", "status1", IMAGE_TEXT, "folder1", "title1", "rules1", "keyword1", "linkpic1", "identity1", "days1", "autofolder1")

    /**
     * [proof] shows which device this is. [tag], on a session that uses an old key: the one of the key this device has now, and [moved] when that is the key
     * of another group (PROTOCOL §16.2).
     */
    fun welcome(
        device: MemberRecord, members: List<MemberRecord>, addrs: List<Endpoint>, features: List<String>, proof: String? = null, tag: String? = null, moved: Boolean = false,
    ) = buildJsonObject {
        put("t", "welcome")
        putJsonArray("features") { features.forEach { add(JsonPrimitive(it)) } }
        put("device", device.toJson())
        putJsonArray("members") { members.forEach { add(it.toJson()) } }
        putJsonArray("addrs") { addrs.forEach { add(it.toJson()) } }
        proof?.let { put("proof", it) }
        tag?.let { put("gt", it) }
        if (moved) put("moved", true)
    }

    fun members(list: List<MemberRecord>) = buildJsonObject {
        put("t", "members")
        putJsonArray("members") { list.forEach { add(it.toJson()) } }
    }

    /**
     * [pin]: the stored pin state for a pin1 peer (PROTOCOL §12.4). [folder]: its folder for a folder1 peer (§14.3). [keywords]: its
     * keywords for a keyword1 peer (§15.2).
     */
    fun clip(
        c: Clip, live: Boolean, ageMs: Long? = null, pin: Boolean = false, folder: Boolean = false, keywords: Boolean = false,
        formats: Formats = Formats.NONE,
    ) = buildJsonObject {
        put("t", "clip")
        put("live", live)
        ageMs?.let { put("ageMs", it) }
        if (pin && c.pinTs > 0) putJsonObject("pin") { put("pinned", c.pinned); put("ts", c.pinTs) }
        if (folder && c.folderTs > 0) putJsonObject("folder") { put("name", c.folder); put("ts", c.folderTs) }
        if (keywords && c.keywordsTs > 0) putJsonObject("keywords") { put("words", JsonArray(c.keywords.map(::JsonPrimitive))); put("ts", c.keywordsTs) }
        put("clip", c.wireJson(formats))
    }

    fun clipReceipt(id: String) = buildJsonObject {
        put("t", "clip_receipt")
        put("id", id)
    }

    /** The recipient did not store a manual clip because of its own settings (PROTOCOL §12.3). */
    fun clipRefused(id: String, reason: String) = buildJsonObject {
        put("t", "clip_receipt")
        put("id", id)
        put("refused", reason)
    }

    /** [all]: one value for the whole history, for a days1 peer (PROTOCOL §16.3). */
    fun inv(clips: List<JsonObject>, dels: List<Tombstone>, clear: JsonObject? = null, all: String? = null) = buildJsonObject {
        put("t", "inv")
        putJsonArray("clips") { clips.forEach { add(it) } }
        putJsonArray("dels") { dels.forEach { add(it.toJson()) } }
        clear?.let { put("clear", it) }
        all?.let { put("all", it) }
    }

    /** Clear history on every device (PROTOCOL §12.2). */
    fun clear(id: String, ageMs: Long) = buildJsonObject {
        put("t", "clear")
        put("id", id)
        put("ageMs", ageMs)
    }

    /** Pin changes (PROTOCOL §12.4). */
    fun pin(items: List<Clip>) = buildJsonObject {
        put("t", "pin")
        putJsonArray("items") {
            items.forEach { c -> add(buildJsonObject { put("id", c.id); put("pinned", c.pinned); put("ts", c.pinTs) }) }
        }
    }

    /** [mark]: the peer names it when the last of these clips is out (PROTOCOL §16.3). */
    fun want(ids: List<String>, mark: Int? = null) = buildJsonObject {
        put("t", "want")
        putJsonArray("ids") { ids.forEach { add(JsonPrimitive(it)) } }
        mark?.let { put("mark", it) }
    }

    fun wanted(mark: JsonElement) = buildJsonObject {
        put("t", "wanted")
        put("mark", mark)
    }

    /** Asks for the days of a history, or for what is in some of them (PROTOCOL §16.3). */
    fun wantDays(list: List<Long>? = null) = buildJsonObject {
        put("t", "want_days")
        list?.let { days -> putJsonArray("list") { days.forEach { add(JsonPrimitive(it)) } } }
    }

    fun days(items: List<DayDigest>) = buildJsonObject {
        put("t", "days")
        putJsonArray("items") { items.forEach { add(buildJsonObject { put("d", it.day); put("n", it.count); put("x", it.value) }) } }
    }

    fun day(day: Long, clips: List<JsonObject>, last: Boolean) = buildJsonObject {
        put("t", "day")
        put("d", day)
        putJsonArray("clips") { clips.forEach { add(it) } }
        if (last) put("last", true)
    }

    fun del(items: List<Tombstone>) = buildJsonObject {
        put("t", "del")
        putJsonArray("items") { items.forEach { add(it.toJson()) } }
    }

    /** A live image is on its way (PROTOCOL §6.6). */
    fun incoming(id: String) = buildJsonObject {
        put("t", "incoming")
        put("id", id)
        put("kind", "image")
    }

    /** The announced image will not be sent after all. */
    fun incomingCancel(id: String) = buildJsonObject {
        put("t", "incoming")
        put("id", id)
        put("cancel", true)
    }

    fun error(code: String) = buildJsonObject { put("t", "error"); put("code", code) }

    /** Asks a device to open a link (PROTOCOL §13.2). */
    fun open(id: String, url: String) = buildJsonObject {
        put("t", "open")
        put("id", id)
        put("url", url)
        put("ageMs", 0)
    }

    fun openResult(id: String, result: OpenResult) = buildJsonObject {
        put("t", "open_result")
        put("id", id)
        put("result", result.wire)
    }

    /** This device's battery (PROTOCOL §13.3). */
    fun status(battery: Battery) = buildJsonObject {
        put("t", "status")
        put("battery", battery.level)
        put("charging", battery.charging)
    }

    /** Recognized text of images (PROTOCOL §13.4). */
    fun imageText(clips: List<Clip>) = buildJsonObject {
        put("t", "imgtext")
        putJsonArray("items") { clips.forEach { c -> add(buildJsonObject { put("id", c.id); put("text", c.imageText) }) } }
    }

    /** Folder changes (PROTOCOL §14.3). */
    fun folder(clips: List<Clip>) = buildJsonObject {
        put("t", "folder")
        putJsonArray("items") {
            clips.forEach { c -> add(buildJsonObject { put("id", c.id); put("name", c.folder); put("ts", c.folderTs) }) }
        }
    }

    /** Titles of links (PROTOCOL §14.4). */
    fun title(clips: List<Clip>) = buildJsonObject {
        put("t", "title")
        putJsonArray("items") { clips.forEach { c -> add(buildJsonObject { put("id", c.id); put("title", c.title) }) } }
    }

    /** Keyword changes (PROTOCOL §15.2). */
    fun keywords(clips: List<Clip>) = buildJsonObject {
        put("t", "keywords")
        putJsonArray("items") {
            clips.forEach { c -> add(buildJsonObject { put("id", c.id); put("words", JsonArray(c.keywords.map(::JsonPrimitive))); put("ts", c.keywordsTs) }) }
        }
    }

    /** The picture of a link (PROTOCOL §15.3). */
    fun linkPicture(id: String, jpeg: ByteArray) = buildJsonObject {
        put("t", "linkpic")
        put("id", id)
        put("data", B64u.encode(jpeg))
    }

    /** What the devices of the group get (PROTOCOL §14.5). */
    fun rules(items: List<RuleItem>) = buildJsonObject {
        put("t", "rules")
        putJsonArray("items") { items.forEach { add(it.toJson()) } }
    }

    /** The folders that fill themselves (PROTOCOL §16.4). */
    fun autoFolders(items: List<AutoFolderItem>) = buildJsonObject {
        put("t", "autofolders")
        putJsonArray("items") { items.forEach { add(it.toJson()) } }
    }

    /** [group] and [roster] let the other side see what the sender would lose by joining (PROTOCOL §5.3). */
    fun pairRequest(device: MemberRecord, offer: Boolean = false, roster: List<MemberRecord> = emptyList(), group: String? = null) = buildJsonObject {
        group?.let { put("group", it) }
        if (roster.isNotEmpty()) putJsonArray("roster") { roster.forEach { add(it.toJson()) } }
        put("t", if (offer) "pair_offer" else "pair_request")
        put("device", device.toJson())
    }

    /** Gives members that use the key with the tag [previous] the one of [group]: another one of the same group (PROTOCOL §11), or with [merge] of the one they move to (§5.3). */
    fun newKey(previous: String, group: Group, members: List<MemberRecord>, merge: Boolean) = buildJsonObject {
        put("t", if (merge) "group_merge" else "rekey")
        put("previous", previous)
        put("groupId", group.id)
        put("key", B64u.encode(group.key))
        putJsonArray("members") { members.forEach { add(it.toJson()) } }
    }

    fun pairAccept(groupId: String, key: ByteArray, device: MemberRecord, members: List<MemberRecord>) = buildJsonObject {
        put("t", "pair_accept")
        putJsonObject("group") {
            put("id", groupId)
            put("key", B64u.encode(key))
        }
        put("device", device.toJson())
        putJsonArray("members") { members.forEach { add(it.toJson()) } }
    }

    fun pairNonce(n: ByteArray): ByteArray = ("{\"t\":\"pair_nonce\",\"n\":" + Wire.quote(B64u.encode(n)) + "}").utf8
}

/** The short authentication string of code pairing (PROTOCOL §5.2 step 5). */
object Sas {
    fun compute(transcriptHash: ByteArray): String {
        val h = Crypto.sha256("nearclip-sas".utf8, transcriptHash)
        val word = readU32(h, 0)
        return String.format(Locale.ROOT, "%06d", word % 1_000_000L)
    }

    /** "123456" → "123 456". */
    fun display(sas: String): String = if (sas.length == 6) sas.substring(0, 3) + " " + sas.substring(3) else sas
}

internal class HandshakeError(val code: String) : Exception(code)

internal class PairError(val reason: String) : Exception(reason)
