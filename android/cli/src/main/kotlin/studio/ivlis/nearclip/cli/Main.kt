package studio.ivlis.nearclip.cli

import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonNull
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.contentOrNull
import kotlinx.serialization.json.put
import studio.ivlis.nearclip.core.crypto.B64u
import studio.ivlis.nearclip.core.crypto.Hex
import studio.ivlis.nearclip.core.crypto.Identity
import studio.ivlis.nearclip.core.crypto.P256
import studio.ivlis.nearclip.core.engine.Backup
import studio.ivlis.nearclip.core.engine.BackupError
import studio.ivlis.nearclip.core.engine.BackupException
import studio.ivlis.nearclip.core.engine.EngineConfig
import studio.ivlis.nearclip.core.engine.EngineEvent
import studio.ivlis.nearclip.core.engine.EngineSnapshot
import studio.ivlis.nearclip.core.engine.FileTransfer
import studio.ivlis.nearclip.core.engine.NearclipEngine
import studio.ivlis.nearclip.core.engine.OpenResult
import studio.ivlis.nearclip.core.model.AutoFolder
import studio.ivlis.nearclip.core.model.AutoFolderItem
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.model.DayDigest
import studio.ivlis.nearclip.core.model.DeviceRule
import studio.ivlis.nearclip.core.model.Endpoint
import studio.ivlis.nearclip.core.model.Formats
import studio.ivlis.nearclip.core.model.GroupRules
import studio.ivlis.nearclip.core.model.HistoryDigest
import studio.ivlis.nearclip.core.model.ItemKind
import studio.ivlis.nearclip.core.model.LinkTitles
import studio.ivlis.nearclip.core.model.Meaning
import studio.ivlis.nearclip.core.model.MemberRecord
import studio.ivlis.nearclip.core.model.Platform
import studio.ivlis.nearclip.core.model.RuleItem
import studio.ivlis.nearclip.core.model.RuleKind
import studio.ivlis.nearclip.core.model.Search
import studio.ivlis.nearclip.core.model.SearchQuery
import studio.ivlis.nearclip.core.model.SensitiveText
import studio.ivlis.nearclip.core.model.TextKinds
import studio.ivlis.nearclip.core.model.TextTools
import studio.ivlis.nearclip.core.model.composed
import studio.ivlis.nearclip.core.nearby.NearbyNames
import studio.ivlis.nearclip.core.pairing.PairingUri
import studio.ivlis.nearclip.core.proto.Wire
import studio.ivlis.nearclip.core.proto.arr
import studio.ivlis.nearclip.core.proto.bool
import studio.ivlis.nearclip.core.proto.int
import studio.ivlis.nearclip.core.proto.long
import studio.ivlis.nearclip.core.proto.obj
import studio.ivlis.nearclip.core.proto.objects
import studio.ivlis.nearclip.core.proto.str
import studio.ivlis.nearclip.core.proto.strings
import studio.ivlis.nearclip.core.store.FileStore
import studio.ivlis.nearclip.core.tailnet.TailnetOptions
import studio.ivlis.nearclip.core.tailnet.TailnetStatus
import java.io.BufferedReader
import java.io.File
import java.io.FileDescriptor
import java.io.FileNotFoundException
import java.io.FileOutputStream
import java.io.IOException
import java.io.InputStreamReader
import java.io.PrintStream
import java.nio.file.Files
import java.nio.file.StandardCopyOption
import java.time.Instant
import java.time.LocalDate
import java.time.LocalDateTime
import java.time.ZoneId
import java.time.ZoneOffset
import java.util.Base64
import kotlin.system.exitProcess

/**
 * Headless Nearclip peer for cross-implementation tests (PROTOCOL.md §9).
 * stdout: one JSON event per line ({"ev": …}); stdin: one JSON command per line ({"cmd": …}); stderr: logs.
 */
private val out = PrintStream(FileOutputStream(FileDescriptor.out), false, "UTF-8")
private val err = PrintStream(FileOutputStream(FileDescriptor.err), true, "UTF-8")

private fun emit(obj: JsonObject) {
    synchronized(out) {
        out.print(obj.toString())
        out.print('\n')
        out.flush()
    }
}

private fun log(s: String) = synchronized(err) { err.println(s) }

private fun strings(list: List<String>) = JsonArray(list.map(::JsonPrimitive))

/** [history]: the extra fields of a history entry (PROTOCOL §9, §12 to §14). */
private fun clipJson(c: Clip, formats: Formats, live: Boolean?, ev: String?, history: Boolean = false) = buildJsonObject {
    if (ev != null) put("ev", ev)
    put("id", c.id)
    if (c.delivered) put("delivered", true)
    put("src", c.src)
    put("kind", c.kind)
    put("ts", c.ts)
    if (live != null) put("live", live)
    c.text?.let { put("text", it) }
    c.size?.let { put("size", it) }
    c.sha?.let { put("sha", it) }
    c.mime?.let { put("mime", it) }
    if (c.isCode) put("otp", true)
    formats.html?.let { put("html", it) }
    formats.rtf?.let { put("rtf", it) }
    c.sensitive?.let { put("sensitive", it) }
    if (c.snippet) put("snippet", true)
    if (c.pinned) put("pinned", true)
    c.app?.let { put("app", it) }
    c.replaces?.let { put("replaces", it) }
    if (c.folder.isNotEmpty()) put("folder", c.folder)
    c.title?.let { put("title", it) }
    if (c.keywords.isNotEmpty()) put("keywords", strings(c.keywords))
    if (c.hasLinkPicture) put("linkPicture", c.linkPicture)
    if (history) {
        c.refused?.let { put("refused", it) }
        c.imageText?.let { put("imageText", it) }
        if (c.restoredAt > 0) put("restored", true)
    }
}

private fun membersJson(list: List<MemberRecord>, now: EngineSnapshot) = buildJsonObject {
    put("ev", "members")
    put("members", JsonArray(list.map { m ->
        JsonObject(m.toJson() + listOfNotNull(now.repair[m.id]?.let { "repair" to JsonPrimitive(it) }, if (m.id in now.waiting) "waiting" to JsonPrimitive(true) else null))
    }))
}

private fun usage(): Nothing {
    log("usage: cli --state <dir> --name <name> [--port <n>] [--live-retry <seconds>] [--tailnet <dir> [--tailnet-control <url>]] [--local-time <weekday>,<minute>,<second>] [--retention <text>,<images>] [--platform <pf>] [--model <name>]")
    exitProcess(2)
}

/** A text tool's result in the form of spec/text-tools.json (PROTOCOL §13.7). */
private fun textTool(o: JsonObject): JsonElement {
    val text = requireNotNull(o.str("text")) { "text_tools needs text" }
    return when (val fn = o.str("fn")) {
        "link" -> TextTools.cleanLink(text)?.let(::JsonPrimitive) ?: JsonNull
        "color" -> TextTools.color(text)?.let { c -> buildJsonObject { put("hex", c.hex); put("rgb", c.rgb); put("hsl", c.hsl) } } ?: JsonNull
        "fill" -> JsonPrimitive(TextTools.fill(text, o.obj("values").orEmpty().mapValues { (_, v) -> (v as? JsonPrimitive)?.contentOrNull.orEmpty() }))
        "actions" -> {
            val today = o.str("today")?.let(LocalDate::parse) ?: LocalDate.now()
            JsonArray(TextTools.actions(text, today).map { a -> buildJsonObject { put("kind", a.kind.wire); put("value", a.value) } })
        }
        else -> throw IllegalArgumentException("unknown text tool $fn")
    }
}

/** A function of PROTOCOL §14.2 to §14.6, §15 and §16 in the form of the vectors in spec. */
private fun vector(o: JsonObject): JsonElement {
    fun arg(name: String): String = requireNotNull(o.str(name)) { "vector needs $name" }
    fun number(name: String): Int = requireNotNull(o.int(name)) { "vector needs $name" }
    fun list(name: String): List<String> = requireNotNull(o.arr(name)) { "vector needs $name" }.strings()
    fun rule(): DeviceRule? = GroupRules.cleanRule(requireNotNull(o.obj("rule")) { "vector needs rule" })
    fun autoFolder(): AutoFolder? = AutoFolder.clean(requireNotNull(o.obj("rule")) { "vector needs rule" })
    fun item(): JsonObject = requireNotNull(o.obj("item")) { "vector needs item" }
    fun kinds(item: JsonObject): Set<ItemKind> = item.arr("kinds")?.strings().orEmpty().let { names -> ItemKind.entries.filter { it.wire in names }.toSet() }
    return when (val fn = o.str("fn")) {
        "folder_name" -> JsonPrimitive(GroupRules.folderName(arg("text")))
        "is_link" -> JsonPrimitive(GroupRules.isLink(arg("text")))
        "to_read" -> LinkTitles.addressToRead(arg("text"))?.let(::JsonPrimitive) ?: JsonNull
        "clean_rule" -> rule()?.toJson() ?: JsonNull
        "allows" -> {
            val kind = RuleKind.entries.first { it.wire == o.str("kind") }
            JsonPrimitive(GroupRules.allows(requireNotNull(rule()), kind, number("weekday"), number("minute"), o.int("slack") ?: 0))
        }
        "reception" -> JsonPrimitive(GroupRules.reception(requireNotNull(o.long("size")), o.bool("metered") == true, o.long("wifi"), o.long("mobile")).wire)
        "older" -> JsonPrimitive(GroupRules.isOlder(o.str("app"), arg("than")))
        "page_title" -> JsonPrimitive(LinkTitles.pageTitle(Base64.getDecoder().decode(arg("body")), arg("type")))
        "page_picture" -> JsonPrimitive(LinkTitles.pagePicture(Base64.getDecoder().decode(arg("body")), arg("type"), arg("page")))
        "picture_address" -> JsonPrimitive(LinkTitles.pictureAddress(arg("text"), arg("page")))
        "legible" -> JsonPrimitive(LinkTitles.legible(arg("text")))
        "clean_keywords" -> strings(Search.cleanKeywords(list("words")))
        "find" -> JsonPrimitive(Search.find(arg("word"), arg("text")))
        "rank" -> JsonPrimitive(Search.rank(arg("query"), list("keywords"), list("fields")))
        "kinds" -> strings(TextKinds.of(arg("text")).map { it.wire })
        "pieces" -> strings(TextKinds.pieces(arg("text")))
        "clean_autofolder" -> autoFolder()?.toJson() ?: JsonNull
        "autofolder_key" -> JsonPrimitive(autoFolder()?.key.orEmpty())
        "choose_autofolder" -> {
            val item = item()
            val rules = requireNotNull(o.arr("rules")) { "vector needs rules" }.objects().mapNotNull(AutoFolder::clean)
            JsonPrimitive(AutoFolder.choose(rules, AutoFolder.Item(kinds(item), { item.arr("texts")?.strings().orEmpty() }, item.str("app"), item.str("src").orEmpty()))?.id)
        }
        "terms" -> JsonArray(Meaning.terms(arg("query").split(' ').filter { it.isNotEmpty() }, LocalDate.parse(arg("today")), number("first")).map { term ->
            buildJsonObject {
                put("words", strings(term.words))
                term.kind?.let { put("kind", it.wire) }
                term.days?.let { put("from", it.start.toString()); put("to", it.endInclusive.toString()) }
            }
        })
        "rank_item" -> {
            val item = item()
            fun texts(name: String) = item.arr(name)?.strings().orEmpty().map { it.composed() }
            JsonPrimitive(SearchQuery(arg("query"), LocalDate.parse(arg("today")), number("first")).rank(texts("keywords"), texts("fields"), { kinds(item) }, { LocalDate.parse(item.str("day")) }))
        }
        "digests" -> {
            val clips = requireNotNull(o.arr("clips")) { "vector needs clips" }.objects()
            val days = HistoryDigest.days(clips.map { Clip(it.str("id").orEmpty(), it.long("ts") ?: 0, src = "", kind = "", groupId = "") })
            buildJsonObject { put("all", HistoryDigest.all(days)); put("items", JsonArray(days.map(::dayJson))) }
        }
        // The public half of the identity is not needed to show it.
        "proof" -> JsonPrimitive(Identity(P256.privateFromScalar(Hex.decode(arg("private"))), ByteArray(0)).proof(B64u.decode(arg("ephemeral")), Hex.decode(arg("transcript"))))
        "pairing_link" -> JsonPrimitive(PairingUri.link(arg("uri")))
        "read_pairing_link" -> PairingUri.fields(arg("text"))?.let { fields -> JsonObject(fields.mapValues { JsonPrimitive(it.value) }) } ?: JsonNull
        "nearby" -> {
            val key = Hex.decode(arg("key"))
            val day = requireNotNull(o.long("day")) { "vector needs day" }
            buildJsonObject { put("service", NearbyNames.service(key, day)); put("tag", NearbyNames.tag(key, day, arg("device"))) }
        }
        else -> throw IllegalArgumentException("unknown function $fn")
    }
}

private fun dayJson(d: DayDigest) = buildJsonObject { put("d", d.day); put("n", d.count); put("x", d.value) }

/** The clock rules go by (PROTOCOL §9 local_time): the one of this computer, or one that was set to a time of the week and runs on. */
private object LocalClock {
    @Volatile private var shift: Long? = null

    fun set(weekday: Int?, minute: Int?, second: Int?) {
        // The first Monday after the epoch.
        val monday = 4 * 86_400_000L
        shift = if (weekday == null || minute == null) null
            else monday + ((weekday - 1) * 1440L + minute) * 60_000 + (second ?: 0) * 1000L - System.currentTimeMillis()
    }

    fun at(ts: Long): LocalDateTime = shift.let { by ->
        if (by == null) LocalDateTime.ofInstant(Instant.ofEpochMilli(ts), ZoneId.systemDefault())
        else LocalDateTime.ofInstant(Instant.ofEpochMilli(ts + by), ZoneOffset.UTC)
    }
}

/** Writes the file next to its final name and moves it when it is complete, as the apps do (DESIGN §9.11). */
private fun writeBackup(engine: NearclipEngine, path: String, password: String, images: Boolean) = buildJsonObject {
    put("ev", "backup")
    val target = File(path).absoluteFile
    val part = File(target.parentFile, target.name + ".part")
    try {
        val made = part.outputStream().buffered().use { engine.writeBackup(it, password, images) }
        Files.move(part.toPath(), target.toPath(), StandardCopyOption.REPLACE_EXISTING)
        put("clips", made.items)
        put("images", made.images)
    } catch (e: IOException) {
        part.delete()
        put("error", e.message ?: "cannot write the file")
    }
}

private fun restoreBackup(engine: NearclipEngine, path: String, password: String) = buildJsonObject {
    put("ev", "restored")
    try {
        val result = engine.restoreBackup(Backup.read(password) { File(path).inputStream() })
        put("added", result.added)
        put("known", result.known)
        put("skipped", result.skipped)
    } catch (e: BackupException) {
        put("error", e.error.wire)
    } catch (_: FileNotFoundException) {
        put("error", BackupError.FORMAT.wire)
    }
}

private fun rulesJson(rules: List<RuleItem>) = buildJsonObject {
    put("ev", "rules")
    put("items", JsonArray(rules.map { it.toJson() }))
}

private fun autoFoldersJson(items: List<AutoFolderItem>) = buildJsonObject {
    put("ev", "autofolders")
    put("items", JsonArray(items.map { it.toJson() }))
}

/** An item of the command fill (PROTOCOL §9). */
private fun filling(o: JsonObject) = NearclipEngine.Filling(
    at = requireNotNull(o.long("ts")) { "an item needs ts" }, text = o.str("text").orEmpty(), image = o.str("path")?.let { File(it).readBytes() },
    mime = o.str("mime") ?: "image/png", width = o.int("w"), height = o.int("h"), app = o.str("app"), src = o.str("src"),
)

private fun tailnetJson(st: TailnetStatus) = buildJsonObject {
    put("ev", "tailnet")
    put("state", st.state)
    put("ip", st.ip ?: "")
    put("peers", st.peers.size)
}

/** Decrypted copies of a copied batch for the harness (PROTOCOL §9 file_batch), written into the state directory. */
private fun exportBatch(engine: NearclipEngine, dir: File, batch: String, files: List<FileTransfer>): JsonArray {
    val target = File(File(dir, "batches"), batch).apply { mkdirs() }
    return JsonArray(files.map { f ->
        val name = f.name.takeUnless { n -> files.any { it !== f && it.name == n } } ?: "${f.id}-${f.name}"
        val out = File(target, name)
        val path = runCatching { out.outputStream().use { engine.exportReceivedFile(f.id, it) }; out.absolutePath }
            .getOrElse { out.delete(); "" }
        buildJsonObject { put("id", f.id); put("name", f.name); put("size", f.size); put("sha", f.sha); put("path", path) }
    })
}

fun main(args: Array<String>) {
    var stateDir: String? = null
    var name = "Nearclip CLI"
    var port = 0
    var tailnetDir: String? = null
    var tailnetControl: String? = null
    var liveRetry = 0L
    var retention = 30 to 30
    // For demos: looks like that device to the others.
    var platform = Platform.CLI
    var model: String? = null
    var i = 0
    while (i < args.size) {
        when (args[i]) {
            "--state" -> stateDir = args.getOrNull(++i) ?: usage()
            "--name" -> name = args.getOrNull(++i) ?: usage()
            "--port" -> port = args.getOrNull(++i)?.toIntOrNull()?.takeIf { it in 0..65535 } ?: usage()
            "--tailnet" -> tailnetDir = args.getOrNull(++i) ?: usage()
            "--tailnet-control" -> tailnetControl = args.getOrNull(++i) ?: usage()
            "--live-retry" -> liveRetry = args.getOrNull(++i)?.toLongOrNull() ?: usage()
            "--local-time" -> {
                val time = args.getOrNull(++i)?.split(',')?.map { it.toIntOrNull() ?: usage() }?.takeIf { it.size == 3 } ?: usage()
                LocalClock.set(time[0], time[1], time[2])
            }
            "--retention" -> {
                val days = args.getOrNull(++i)?.split(',')?.map { it.toIntOrNull() ?: usage() }?.takeIf { it.size == 2 } ?: usage()
                retention = days[0] to days[1]
            }
            "--platform" -> platform = args.getOrNull(++i) ?: usage()
            "--model" -> model = args.getOrNull(++i) ?: usage()
            else -> usage()
        }
        i++
    }
    val dir = File(stateDir ?: usage())
    if (!dir.isDirectory && !dir.mkdirs()) {
        log("cannot create state directory ${dir}")
        exitProcess(1)
    }

    val tailnet = tailnetDir?.let {
        val d = File(it)
        TailnetOptions(d, controlUrl = tailnetControl, logPath = File(d, "tailnet.log").absolutePath, testMode = tailnetControl != null)
    }
    val engine = try {
        NearclipEngine(FileStore(dir), EngineConfig(platform = platform, defaultName = name, model = model, appVersion = "1.10.0", port = port,
            retentionDays = retention.first, imageRetentionDays = retention.second,
            tailnet = tailnet, repairGraceMs = 0, liveRetryMs = liveRetry * 1000, localTime = LocalClock::at))
    } catch (e: Exception) {
        log("init failed: ${e}")
        exitProcess(1)
    }

    var lastTailnet = ""
    // How this peer answers when it is asked to open a link (PROTOCOL §9 open_answer).
    var openAnswer = OpenResult.OPENED
    engine.listener = { ev ->
        when (ev) {
            is EngineEvent.Ready -> emit(buildJsonObject {
                put("ev", "ready"); put("id", engine.deviceId); put("port", ev.port); put("group", ev.groupId); put("gt", ev.groupTag)
            })
            is EngineEvent.TicketCreated -> emit(buildJsonObject { put("ev", "ticket"); put("uri", ev.ticket.uri); put("link", ev.ticket.link) })
            is EngineEvent.PairSas -> emit(buildJsonObject { put("ev", "pair_sas"); put("sas", ev.sas); put("confirmOffer", ev.confirmOffer); put("merge", ev.merge) })
            is EngineEvent.PairPrompt -> emit(buildJsonObject {
                put("ev", "pair_prompt"); put("peer", ev.prompt.peerId); put("name", ev.prompt.name); put("sas", ev.prompt.sas)
                put("waiting", kotlinx.serialization.json.JsonArray(ev.prompt.waiting.map { kotlinx.serialization.json.JsonPrimitive(it) }))
            })
            is EngineEvent.Paired -> emit(buildJsonObject { put("ev", "paired"); put("group", ev.groupId); put("peer", ev.peerId) })
            is EngineEvent.PairFailed -> emit(buildJsonObject { put("ev", "pair_failed"); put("reason", ev.reason) })
            is EngineEvent.PeerUp -> emit(buildJsonObject {
                put("ev", "peer_up"); put("id", ev.record.id); put("name", ev.record.name); put("route", ev.route.wire)
            })
            is EngineEvent.PeerDown -> emit(buildJsonObject { put("ev", "peer_down"); put("id", ev.id) })
            is EngineEvent.ClipAdded -> if (!ev.local) emit(JsonObject(clipJson(ev.clip, engine.formats(ev.clip), ev.live, "clip") + ("apply" to JsonPrimitive(ev.apply))))
            is EngineEvent.ClipsCaughtUp -> ev.clips.forEach { c -> emit(JsonObject(clipJson(c, engine.formats(c), false, "clip") + ("apply" to JsonPrimitive(false)))) }
            is EngineEvent.HistoryReceived -> emit(buildJsonObject {
                put("ev", "history_progress"); put("peer", ev.peer); put("received", ev.progress.received); put("total", ev.progress.total)
                if (ev.done) put("done", true)
            })
            is EngineEvent.Transfer -> emit(buildJsonObject {
                val t = ev.transfer
                put("ev", "transfer"); put("id", t.id); put("from", t.from); put("state", t.state.wire)
                put("received", t.received); put("total", t.total)
                t.reason?.let { put("reason", it) }
            })
            is EngineEvent.ClipsDeleted -> ev.ids.forEach { id -> emit(buildJsonObject { put("ev", "deleted"); put("id", id) }) }
            is EngineEvent.TakenBack -> emit(buildJsonObject { put("ev", "taken_back"); put("ids", strings(ev.ids)) })
            is EngineEvent.MembersChanged -> emit(membersJson(ev.members, engine.snapshot()))
            is EngineEvent.FileBatchReceived -> {
                Thread {
                    val files = exportBatch(engine, dir, ev.batch, ev.files)
                    emit(buildJsonObject { put("ev", "file_batch"); put("batch", ev.batch); put("from", ev.from); put("apply", ev.apply); put("files", files) })
                }.start()
            }
            is EngineEvent.Left -> emit(buildJsonObject { put("ev", "left"); put("reason", ev.reason) })
            is EngineEvent.OpenRequest -> {
                emit(buildJsonObject { put("ev", "open_request"); put("from", ev.from); put("url", ev.url) })
                engine.answerOpen(ev.id, openAnswer)
            }
            is EngineEvent.PeerStatus -> emit(buildJsonObject {
                put("ev", "peer_status"); put("id", ev.id); put("battery", ev.battery?.level); put("charging", ev.battery?.charging)
            })
            is EngineEvent.ImageTextStored -> emit(buildJsonObject { put("ev", "image_text"); put("id", ev.id); put("text", ev.text) })
            is EngineEvent.FolderChanged -> emit(buildJsonObject { put("ev", "folder"); put("id", ev.id); put("name", ev.name) })
            is EngineEvent.TitleStored -> emit(buildJsonObject { put("ev", "title"); put("id", ev.id); put("title", ev.title) })
            is EngineEvent.KeywordsChanged -> emit(buildJsonObject { put("ev", "keywords"); put("id", ev.id); put("words", strings(ev.words)) })
            is EngineEvent.LinkPictureStored -> emit(buildJsonObject { put("ev", "link_picture"); put("id", ev.id); put("sha", ev.sha) })
            is EngineEvent.RulesChanged -> emit(rulesJson(ev.rules))
            is EngineEvent.AutoFoldersChanged -> emit(autoFoldersJson(engine.autoFolders()))
            is EngineEvent.TooLarge -> emit(buildJsonObject { put("ev", "error"); put("msg", "too large: ${ev.kind}") })
            is EngineEvent.TailnetChanged -> {
                val key = "${ev.status.state}|${ev.status.ip}|${ev.status.peers.size}"
                if (key != lastTailnet) {
                    lastTailnet = key
                    emit(tailnetJson(ev.status))
                }
            }
            is EngineEvent.Log -> log(ev.message)
            else -> Unit
        }
    }

    if (engine.snapshot().deviceName != name) engine.rename(name)
    if (tailnet != null) engine.setRemoteEnabled(true)
    engine.start()

    fun quit(): Nothing {
        engine.shutdown()
        synchronized(out) { out.flush() }
        exitProcess(0)
    }

    val input = BufferedReader(InputStreamReader(System.`in`, Charsets.UTF_8))
    while (true) {
        val line = input.readLine() ?: break
        val trimmed = line.trim()
        if (trimmed.isEmpty()) continue
        val o = try { Wire.parseObject(trimmed) } catch (e: Exception) { null }
        val cmd = o?.str("cmd")
        if (o == null || cmd == null) {
            emit(buildJsonObject { put("ev", "error"); put("msg", "bad command") })
            continue
        }
        try {
            when (cmd) {
                "ticket" -> engine.createTicket()
                "pair_qr" -> {
                    val uri = o.str("uri")?.let { PairingUri.parse(it) }
                    if (uri == null) emit(buildJsonObject { put("ev", "pair_failed"); put("reason", "bad_uri") })
                    else engine.joinWithUri(uri, includeHistory = o.bool("includeHistory") ?: true)
                }
                "pair_code" -> {
                    val host = o.str("host")
                    val p = o.int("port")
                    if (host == null || p == null || p !in 1..65535) {
                        emit(buildJsonObject { put("ev", "error"); put("msg", "pair_code needs host and port") })
                    } else {
                        engine.pairWithCode(listOf(Endpoint(host, p)), includeHistory = o.bool("includeHistory") ?: true)
                    }
                }
                "confirm_offer" -> o.str("sas")?.let { engine.confirmOffer(it) }
                "cancel_join" -> engine.cancelJoin()
                "leave" -> engine.leaveGroup()
                "accept" -> engine.answerPairPrompt(true)
                "decline" -> engine.answerPairPrompt(false)
                "connect" -> {
                    val host = o.str("host")
                    val p = o.int("port")
                    if (host != null && p != null && p in 1..65535) engine.connect(Endpoint(host, p))
                    else emit(buildJsonObject { put("ev", "error"); put("msg", "connect needs host and port") })
                }
                "policy" -> o.str("peer")?.let { id ->
                    engine.setPolicy(id, studio.ivlis.nearclip.core.model.SyncPolicy(o.bool("send") ?: true, o.bool("receive") ?: true,
                        o.bool("images") ?: true, o.bool("codes") ?: true))
                    emit(buildJsonObject { put("ev", "policy"); put("peer", id) })
                }
                // The CLI always runs the sensitive-text detector (PROTOCOL §9, §12.6).
                "send_text" -> o.str("text")?.let {
                    engine.sendText(it, otp = o.bool("otp") == true, recipient = o.str("peer"), requestReceipt = o.bool("receipt") == true,
                        html = o.str("html"), rtf = o.str("rtf"), detectSensitive = true, app = o.str("app"))
                }
                "clear" -> engine.clearHistory()
                "pin" -> {
                    val id = o.str("id")
                    val pinned = o.bool("pinned")
                    if (id == null || pinned == null) emit(buildJsonObject { put("ev", "error"); put("msg", "pin needs id and pinned") })
                    else engine.setPinned(id, pinned)
                }
                "snippet", "edit_snippet" -> o.str("text")?.let { text ->
                    val clip = (if (cmd == "snippet") engine.saveSnippet(text) else engine.editSnippet(o.str("id").orEmpty(), text)).clip
                    if (clip == null) emit(buildJsonObject { put("ev", "error"); put("msg", "cannot save the snippet") })
                    else emit(buildJsonObject { put("ev", "snippet"); put("id", clip.id) })
                }
                "copy_files" -> {
                    val paths = o.arr("paths")?.mapNotNull { (it as? JsonPrimitive)?.takeIf { p -> p.isString }?.content }.orEmpty()
                    val batch = engine.offerCopiedFiles(paths.map(::File))
                    emit(buildJsonObject { put("ev", "batch_queued"); put("batch", batch.batch); put("ids", JsonArray(batch.ids.map(::JsonPrimitive))) })
                }
                "accept_batch" -> o.str("batch")?.let { batch ->
                    for ((id, accepted) in engine.acceptBatch(batch)) {
                        emit(buildJsonObject { put("ev", "file_answered"); put("id", id); put("accepted", accepted) })
                    }
                }
                "usage" -> {
                    val u = engine.storageUsage()
                    emit(buildJsonObject { put("ev", "usage"); put("files", u.files); put("fileBytes", u.fileBytes); put("images", u.images); put("imageBytes", u.imageBytes) })
                }
                "detect" -> {
                    val kind = o.str("text")?.let(SensitiveText::detect)
                    emit(buildJsonObject { put("ev", "detected"); put("kind", kind?.let(::JsonPrimitive) ?: JsonNull) })
                }
                "send_image" -> {
                    val path = o.str("path")
                    val bytes = path?.let { runCatching { File(it).readBytes() }.getOrNull() }
                    if (bytes == null) emit(buildJsonObject { put("ev", "error"); put("msg", "cannot read image") })
                    else engine.sendImage(bytes, o.str("mime") ?: "image/png", id = o.str("id"), recipient = o.str("peer"), requestReceipt = o.bool("receipt") == true)
                }
                "retry_clip" -> {
                    val ok = o.str("id")?.let(engine::retryClip) ?: false
                    emit(buildJsonObject { put("ev", "clip_retried"); put("ok", ok) })
                }
                "send_file" -> {
                    val path = File(requireNotNull(o.str("path")))
                    val peer = requireNotNull(o.str("peer"))
                    val id = path.inputStream().use { engine.queueFile(it, path.name, peer) }
                    emit(buildJsonObject { put("ev", "file_queued"); put("id", id) })
                }
                "list_files" -> {
                    val files = engine.snapshot().fileTransfers.map { file -> buildJsonObject {
                        put("id", file.id); put("peer", file.peer); put("name", file.name)
                        put("size", file.size); put("bytes", file.bytes); put("status", file.status)
                        put("inLibrary", file.inLibrary); put("hidden", file.hidden); put("wait", file.waitReason)
                    } }
                    emit(buildJsonObject { put("ev", "files"); put("files", JsonArray(files)) })
                }
                "accept_file" -> o.str("id")?.let { id ->
                    val accepted = engine.acceptFile(id)
                    emit(buildJsonObject { put("ev", "file_answered"); put("id", id); put("accepted", accepted) })
                }
                "cancel_file" -> o.str("id")?.let(engine::cancelFile)
                "hide_file" -> o.str("id")?.let(engine::dismissFile)
                "delete_file" -> o.str("id")?.let(engine::deleteReceivedFile)
                "received_file" -> o.str("id")?.let { id ->
                    val path = if (engine.hasReceivedFile(id)) {
                        val export = File.createTempFile("file-export-", ".bin", dir)
                        runCatching { export.outputStream().use { engine.exportReceivedFile(id, it) }; export.absolutePath }
                            .getOrElse { export.delete(); "" }
                    } else ""
                    emit(buildJsonObject { put("ev", "file_path"); put("id", id); put("path", path) })
                }
                "announce_image" -> {
                    val id = engine.announceImage()
                    emit(buildJsonObject { put("ev", "announced"); put("id", id) })
                }
                "cancel_image" -> o.str("id")?.let { engine.cancelImage(it) }
                "open" -> {
                    val peer = o.str("peer")
                    val url = o.str("url")
                    if (peer == null || url == null) emit(buildJsonObject { put("ev", "error"); put("msg", "open needs peer and url") })
                    else engine.openLink(url, on = peer) { emit(buildJsonObject { put("ev", "open_result"); put("result", it.wire) }) }
                }
                "open_answer" -> openAnswer = OpenResult.of(o.str("result"))
                "open_links" -> o.bool("on")?.let(engine::setOpensLinks)
                "battery" -> engine.setBattery(o.int("level"), o.bool("charging") == true)
                "image_text" -> {
                    val id = o.str("id")
                    val text = o.str("text")
                    if (id == null || text == null) emit(buildJsonObject { put("ev", "error"); put("msg", "image_text needs id and text") })
                    else engine.storeImageText(text, id)
                }
                "photo_location" -> o.bool("remove")?.let(engine::setRemovesPhotoLocation)
                "check" -> engine.checkConnections { members ->
                    emit(buildJsonObject {
                        put("ev", "check")
                        put("members", JsonArray(members.map { m ->
                            buildJsonObject { put("id", m.id); put("state", m.state.wire); m.route?.let { put("route", it.wire) } }
                        }))
                    })
                }
                "text_tools" -> emit(buildJsonObject { put("ev", "text_tools"); put("out", textTool(o)) })
                "folder" -> engine.setFolder(o.arr("ids")?.mapNotNull { (it as? JsonPrimitive)?.contentOrNull }.orEmpty(), o.str("name").orEmpty())
                "title" -> {
                    val id = o.str("id")
                    val title = o.str("title")
                    if (id == null || title == null) emit(buildJsonObject { put("ev", "error"); put("msg", "title needs id and title") })
                    else engine.setTitle(id, title)
                }
                "keywords" -> engine.setKeywords(o.arr("ids")?.strings().orEmpty(), o.arr("words")?.strings().orEmpty())
                "link_picture" -> {
                    val id = o.str("id")
                    val data = o.str("data")
                    if (id == null || data == null) emit(buildJsonObject { put("ev", "error"); put("msg", "link_picture needs id and data") })
                    else engine.setLinkPicture(id, Base64.getDecoder().decode(data))
                }
                "rule" -> {
                    val device = o.str("device")
                    val rule = GroupRules.cleanRule(o)
                    if (device == null || rule == null) emit(buildJsonObject { put("ev", "error"); put("msg", "rule needs a device and a valid rule") })
                    else engine.setRule(device, rule)
                }
                "rules" -> emit(rulesJson(engine.rules()))
                "whole_history" -> engine.getWholeHistory()
                "autofolder" -> {
                    val rule = o.obj("rule")?.let(AutoFolder::clean)
                    if (rule != null) engine.setAutoFolder(rule)
                    emit(autoFoldersJson(engine.autoFolders()))
                }
                "autofolders" -> emit(autoFoldersJson(engine.autoFolders()))
                "sort_history" -> {
                    val count = engine.sortHistory(o.str("id").orEmpty())
                    emit(buildJsonObject { put("ev", "sorted"); put("count", count) })
                }
                "fill" -> {
                    val items = o.arr("items")?.objects()
                    if (items == null) {
                        val count = o.int("count") ?: 0
                        engine.fill(count, o.int("days") ?: 1)
                        emit(buildJsonObject { put("ev", "filled"); put("count", count) })
                    } else {
                        val ids = engine.fill(items.map(::filling))
                        emit(buildJsonObject { put("ev", "filled"); put("count", ids.size); put("ids", strings(ids)) })
                    }
                }
                "count" -> {
                    val clips = engine.snapshot().history
                    val unpinned = clips.filter { !it.pinned }
                    emit(buildJsonObject {
                        put("ev", "count"); put("texts", unpinned.count { it.isText }); put("images", unpinned.count { it.isImage }); put("pinned", clips.size - unpinned.size)
                        put("x", HistoryDigest.all(HistoryDigest.days(clips)))
                    })
                }
                "local_time" -> LocalClock.set(o.int("weekday"), o.int("minute"), o.int("second"))
                "retention" -> engine.setRetention(o.int("text") ?: 0, o.int("images") ?: 0)
                "auto_receive" -> engine.setAutoReceive(o.long("wifi"), o.long("mobile"))
                "metered" -> engine.setMetered(o.bool("on") == true, everySession = true)
                "backup" -> emit(writeBackup(engine, requireNotNull(o.str("path")), requireNotNull(o.str("password")), o.bool("images") ?: true))
                "restore" -> emit(restoreBackup(engine, requireNotNull(o.str("path")), requireNotNull(o.str("password"))))
                "vector" -> emit(buildJsonObject { put("ev", "vector"); put("out", vector(o)) })
                "delete" -> o.str("id")?.let { engine.delete(listOf(it), back = o.bool("back") == true) }
                "remove" -> o.str("peer")?.let { engine.removeMember(it) }
                "rename" -> o.str("name")?.let { engine.rename(it) }
                "list" -> {
                    val snap = engine.snapshot()
                    val clips = snap.history.filter { it.groupId == snap.groupId }.map { clipJson(it, engine.formats(it), null, null, history = true) }
                    emit(buildJsonObject { put("ev", "history"); put("clips", JsonArray(clips)) })
                }
                "members" -> engine.snapshot().let { emit(membersJson(it.members, it)) }
                "tailnet" -> emit(tailnetJson(engine.snapshot().tailnet))
                "quit" -> quit()
                else -> emit(buildJsonObject { put("ev", "error"); put("msg", "unknown command ${cmd}") })
            }
        } catch (e: Exception) {
            emit(buildJsonObject { put("ev", "error"); put("msg", e.message ?: e.javaClass.simpleName) })
        }
    }
    quit()
}
