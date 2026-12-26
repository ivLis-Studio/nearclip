using System.Security.Cryptography;
using System.Text.Json;
using static Nearclip.Core.WireJson;

namespace Nearclip.Core;

public sealed partial class NearclipNode
{
    // ================================================================ clips (PROTOCOL.md §6.1)

    public SyncPolicy PolicyFor(string id) => Q.Invoke(() => _store.State.Policies.GetValueOrDefault(id) ?? new SyncPolicy());
    public void SetPolicy(string id, SyncPolicy policy) => Q.Invoke(() =>
    {
        var old = FilePolicy(id);
        _store.State.Policies[id] = policy;
        _store.SaveNow();
        ForgetDeclined();
        FilePolicyChanged(id, old, policy);
    });
    bool CanSend(Clip c, PeerSession s) => s.PeerId is { } id && !Expired(c) && (s.Route != PeerRoute.Nearby || FitsNearby(c)) &&
        (c.Recipients is null || (s.SupportsPolicies && c.IsAddressedTo(id))) &&
        (_store.Members.GetValueOrDefault(id)?.HistoryToken is not { } token || c.HistoryFor?.Contains(token) == true) &&
        (_store.State.Policies.GetValueOrDefault(id) ?? new SyncPolicy()).Permits(c, true) && RuleAllows(id, c, OrderOf(c));
    bool CanReceive(Clip c) => !c.IsExpired(Now()) && c.IsAddressedTo(DeviceId) &&
        (_store.State.Policies.GetValueOrDefault(c.Src) ?? new SyncPolicy()).Permits(c, false);

    /// <summary>A clip of the group that leaves this device, and that this peer may have.</summary>
    bool MayShare(StoredClip sc, PeerSession s) => sc.GroupId == GroupId && !sc.StaysHere && CanSend(sc.Clip, s);

    /// <summary>The local ordering time (§6.1).</summary>
    long OrderOf(Clip c) => _store.Get(c.Id)?.OrderingTs ?? Math.Min(c.Ts, Now());

    /// <summary>A code past its lifetime (§11), or sensitive text 10 minutes after its local ordering time (§12.6).</summary>
    bool Expired(Clip c, long? order = null)
    {
        var now = Now();
        return c.IsExpired(now) || (c.IsSensitive && (order ?? OrderOf(c)) + Wire.SensitiveLifetimeMs <= now);
    }

    /// <summary>Why this device does not take a clip because of its own settings (PROTOCOL.md §12.3), or null.</summary>
    string? RefusalFor(Clip c)
    {
        var policy = _store.State.Policies.GetValueOrDefault(c.Src) ?? new SyncPolicy();
        if (!policy.Receive) return "policy";
        if (c.IsImage && !_syncImages) return "images";
        return policy.Permits(c, false) ? null : "policy";
    }

    bool InHistoryScope(Clip c, PeerSession s, bool live) =>
        OwnRecord.HistoryToken is not { } token || (c.HistoryFor?.Contains(token) ??
            (!s.SupportsFreshHistory && live && c.Src == s.PeerId && c.Ts >= _store.State.JoinedAt && c.Ts <= Now() + 60_000));

    /// <param name="live">false for a snippet (PROTOCOL.md §12.4): history on the other devices, not a clipboard action
    /// here. A snippet is created pinned.</param>
    /// <param name="folder">The folder of a snippet (§14.3), and its keywords (§15.2).</param>
    StoredClip Produce(Clip c, byte[]? blob, bool live = true, string folder = "", string[]? keywords = null)
    {
        var now = Now();
        c = Address(c, now);
        if (live && !c.IsCode)
        {
            _newestLocalTs = now;
            _store.State.ClipboardOrder = _newestLocalTs;
            _lastCopy = (c.Id, now);
        }
        var sc = new StoredClip(c, GroupId, c.IsSnippet, now, DeviceName, Platform, PinTs: c.IsSnippet ? now : 0, Folder: folder, FolderTs: folder.Length > 0 ? now : 0,
            KeywordsTs: keywords is { Length: > 0 } ? now : 0) { Keywords = keywords ?? [] };
        _store.Add(SortNew(sc), blob);
        sc = _store.Get(c.Id) ?? sc;
        var sent = 0;
        foreach (var s in _online.Values.ToList())
        {
            if (!s.IsMember) continue;
            if (c.IsImage && !_syncImages) continue;
            SendClip(c, blob, live, s);
            sent++;
        }
        Emit(new NodeEvent.ClipAdded(sc, live, false, true));
        Emit(new NodeEvent.Sent(c.Id, sent));
        DropOld();
        return sc;
    }

    /// <summary>Who may have a clip that starts out here: the members as they are now (§6.2), without those the user's settings leave
    /// out (§11). An older version does not know the rule of another device (§14.5) and would pass the clip on to it, so that device is
    /// left out by name.</summary>
    Clip Address(Clip c, long copied)
    {
        var peers = _store.Members.Values.Where(m => !m.Removed && m.Id != DeviceId).ToArray();
        var allowed = peers.Where(m => FilePolicy(m.Id).Permits(c, true) && (!GroupRules.IsOlder(m.App, RulesVersion) || RuleAllows(m.Id, c, copied)))
            .Select(m => m.Id).ToArray();
        c = c with { HistoryFor = _store.Members.Values.Where(m => !m.Removed).Select(m => m.HistoryToken).OfType<string>().ToArray() };
        if (c.Recipients is { } requested) c = c with { Recipients = requested.Where(allowed.Contains).ToArray() };
        else if ((c.Receipt == true && allowed.Length == 1) || allowed.Length != peers.Length) c = c with { Recipients = allowed };
        return c.Recipients?.Length == 1 ? c : c with { Receipt = null };
    }

    /// <param name="c">With its formats (<see cref="NodeStore.WithFormats"/>).</param>
    void SendClip(Clip c, byte[]? blob, bool live, PeerSession s)
    {
        if (!s.IsMember || !CanSend(c, s)) return;
        var now = Now();
        var stored = _store.Get(c.Id);
        var order = stored?.OrderingTs ?? Math.Min(c.Ts, now);
        if (!IsRecentFor(s, order)) return;
        var age = now - Math.Clamp(order, now - s.MaxAgeMs, now);
        var state = c.IsPinnable ? stored?.State.For(s) : null;
        if (c.IsImage)
        {
            if (blob is null) return;
            s.SendJson(ClipMessage(c, live, age, state));
            uint index = 0;
            // Over Bluetooth a piece has to be there before the other side takes the silence for the end (§3).
            var piece = s.Route == PeerRoute.Nearby ? NearbyPiece : Wire.ChunkSize;
            for (var offset = 0; offset < blob.Length; offset += piece, index++)
                s.SendChunk(c.Id, index, blob.AsSpan(offset, Math.Min(piece, blob.Length - offset)));
            if (stored is not null) SendImageText([stored], s);
        }
        else
        {
            if (s.Route == PeerRoute.Nearby) c = ForNearby(c);
            var message = ClipMessage(c, live, age, state);
            // Formats that do not fit in a frame are dropped; the plain text still syncs (§12.5).
            if (message.Length + 17 > Wire.MaxFrame && c.HasFormats) message = ClipMessage(c with { Html = null, Rtf = null }, live, age, state);
            s.SendJson(message);
            if (stored is null) return;
            SendTitles([stored], s);
            SendLinkPicture(stored, s);
        }
    }

    static (bool Pinned, long Ts)? ReadPin(JsonElement o) => Bool(o, "pinned") is { } pinned && ChangeTime(o, "ts") is { } ts ? (pinned, ts) : null;

    /// <summary>What stands next to a clip in a message and in a backup.</summary>
    internal static ClipState ReadState(JsonElement o) =>
        new(Prop(o, "pin") is { } pin ? ReadPin(pin) : null, Prop(o, "folder") is { } folder ? ReadFolder(folder) : null,
            Prop(o, "keywords") is { } keywords ? ReadKeywords(keywords) : null);

    void HandleClip(Clip c, bool live, long? ageMs, ClipState state, PeerSession s)
    {
        if (!c.IsText && !c.IsImage) return;
        s.Requested.Remove(c.Id);
        if (_store.Get(c.Id) is { } existing)
        {
            SendClipReceipt(existing, s);
            // The state of a known clip counts like items about pins, folders and keywords (§12.4, §14.3, §15.2).
            if (state.Pin is var (pinned, pinTs) && ApplyPin(existing.Id, pinned, pinTs) is { } updated) SendPins([updated], s);
            if (state.Folder is var (name, folderTs) && ApplyFolder(existing.Id, name, folderTs) is { } moved) FoldersApplied([moved], s);
            if (state.Keywords is var (words, wordsTs) && ApplyKeywords(existing.Id, words, wordsTs) is { } found) KeywordsApplied([found], s);
            if (c.IsImage) s.SkipBlobs.Add(c.Id);
            return;
        }
        var now = Now();
        var order = OrderFrom(c.Ts, ageMs, now, s);
        if (_store.IsDeleted(c.Id) || !c.IsAddressedTo(DeviceId) || c.IsExpired(now) || Expired(c, order) ||
            !InHistoryScope(c, s, live))
        {
            if (c.IsImage) s.SkipBlobs.Add(c.Id);
            return;
        }
        if (RefusalFor(c) is { } reason)
        {
            // The named recipient of a manual clip says why it does not take it; nothing is stored (§12.3).
            if (s.SupportsReceipt2 && c.Receipt == true && c.Src == s.PeerId && c.Recipients is [var only] && only == DeviceId)
                s.SendJson(ClipReceipt(c.Id, reason));
            if (c.IsImage)
            {
                if (reason == "images") Decline(c.Id);
                s.SkipBlobs.Add(c.Id);
                DropTransfer(c.Id, s, "cancelled");
            }
            return;
        }
        // Nothing at or before the clear marker is stored again, unless it is pinned (§12.2).
        var pinnedThere = state.Pin is { Pinned: true } && c.IsPinnable;
        if (IsCleared(order) && !pinnedThere)
        {
            if (c.IsImage) s.SkipBlobs.Add(c.Id);
            return;
        }
        // An older version sends what the rule of this device leaves out (§14.5), and does not say that something is an image before it is
        // asked for it (§14.1). It goes without a tombstone: this is about this device only. It also cuts ages to 30 days (§6.1), so what is
        // older looks as if it had just reached them.
        if (!RuleAllows(DeviceId, c, order, RuleSlack) || (!live && !pinnedThere && order <= _store.KeptFrom(c.IsImage, now)))
        {
            Decline(c.Id);
            if (c.IsImage) s.SkipBlobs.Add(c.Id);
            DropTransfer(c.Id, s, "cancelled");
            return;
        }
        if (c.IsText)
        {
            if (c.Text is not { } t || System.Text.Encoding.UTF8.GetByteCount(t) > Wire.MaxText) return;
            AcceptClip(c, null, order, live, state, s);
            return;
        }
        if (c.Size is not { } size || size <= 0 || size > Wire.MaxImage || c.Sha is not { Length: 64 })
        {
            s.SkipBlobs.Add(c.Id);
            DropTransfer(c.Id, s, "corrupt");
            return;
        }
        if (s.PendingBlobs.ContainsKey(c.Id)) return;
        // Announcing pictures costs a device nothing, so their number has a limit.
        if (s.PendingBlobs.Count >= PendingLimit)
        {
            DropTransfer(c.Id, s, "cancelled");
            return;
        }
        s.SkipBlobs.Remove(c.Id);
        s.PendingBlobs[c.Id] = new PendingBlob(c, live, order, state);
        if (live) StartTransfer(c, size, s);
    }

    /// <summary>Remembers what is not asked for again, but not without an end.</summary>
    void Decline(string id)
    {
        if (_declined.Count >= 5 * PendingLimit) _declined.Clear();
        _declined.Add(id);
    }

    /// <summary>What was not taken until now, and with that what the histories of other devices were compared for, may be welcome after a change of the settings.</summary>
    void ForgetDeclined()
    {
        _declined.Clear();
        _finished.Clear();
    }

    /// <summary>When something was copied, in this device's clock (§6.1).</summary>
    static long OrderFrom(long ts, long? ageMs, long now, PeerSession s) => ageMs is { } age ? now - Math.Clamp(age, 0, s.MaxAgeMs) : Math.Clamp(ts, 0, now);

    /// <summary>Images of one session that are put together in memory at a time. A device sends the pieces of one after those of another.</summary>
    const int ImagesAtOnce = 8;

    internal void SessionChunk(PeerSession s, string clipId, uint index, ReadOnlyMemory<byte> data)
    {
        if (s.Retired || s.Handover is not null || HandleFileChunk(s, clipId, index, data) || s.SkipBlobs.Contains(clipId) || !s.PendingBlobs.TryGetValue(clipId, out var p)) return;
        // The rest of an attempt that was refused here (§12.3). The one that counts starts from the beginning.
        if (p.Next == 0 && index > 0) return;
        var size = p.Clip.Size ?? 0;
        if (index != p.Next || data.Length == 0 || data.Length > Wire.ChunkSize || p.Received + data.Length > size)
        {
            s.PendingBlobs.Remove(clipId);
            s.SkipBlobs.Add(clipId);
            LogMessage("bad chunk for " + clipId);
            DropTransfer(clipId, s, "corrupt");
            return;
        }
        if (p.Next == 0 && s.PendingBlobs.Where(kv => kv.Value.Next > 0).ToList() is { Count: >= ImagesAtOnce } begun)
        {
            // Room for one more: the one that has waited longest for its next piece is given up.
            var oldest = begun.MinBy(kv => kv.Value.Updated).Key;
            s.PendingBlobs.Remove(oldest);
            DropTransfer(oldest, s, "corrupt");
        }
        p.Append(data.Span);
        NoteProgress(clipId, p.Received, s);
        if (p.Received < size) return;
        s.PendingBlobs.Remove(clipId);
        var blob = p.Data;
        if (Hex.Encode(SHA256.HashData(blob)) != p.Clip.Sha)
        {
            LogMessage("checksum mismatch for " + clipId);
            DropTransfer(clipId, s, "corrupt");
            return;
        }
        if (_store.Has(clipId) || _store.IsDeleted(clipId))
        {
            DropTransfer(clipId, s, "cancelled");
            return;
        }
        AcceptClip(p.Clip, blob, p.Order, p.Live, p.State, s);
    }

    void AcceptClip(Clip c, byte[]? blob, long order, bool live, ClipState state, PeerSession from)
    {
        if (!CanReceive(c) || !InHistoryScope(c, from, live) || Expired(c, order) || RefusalFor(c) is not null || !RuleAllows(DeviceId, c, order, RuleSlack))
        {
            DropTransfer(c.Id, from, "cancelled");
            return;
        }
        _transfers.Remove(c.Id);
        _store.Members.TryGetValue(c.Src, out var src);
        var sc = WithState(new StoredClip(c, GroupId, false, Now(), src?.Name, src?.Platform, LocalOrder: order), state);
        // A marker that arrived while an image was on its way still applies (§12.2).
        if (!sc.Pinned && IsCleared(order))
        {
            DropTransfer(c.Id, from, "cancelled");
            return;
        }
        _store.Add(sc, blob);
        sc = _store.Get(c.Id) ?? sc;
        if (c.Receipt == true && c.Src == from.PeerId && from.SupportsClipReceipts)
        {
            _store.SaveNow();
            SendClipReceipt(sc, from);
        }
        if (!live && NoteCaughtUp(sc, from)) return;
        // Forward to every other open member session so partially connected meshes converge.
        foreach (var other in _online.Values.ToList())
            if (other != from) SendClip(c, blob, live, other);
        // A verification code is offered by the app, not written to the clipboard on its own (§6.7); a snippet never goes
        // to another device's clipboard (§12.4).
        var apply = live && c.Src != DeviceId && order >= Math.Min(_newestLocalTs, Now()) && !c.IsCode && !c.IsSnippet;
        if (apply)
        {
            _newestLocalTs = order;
            _store.State.ClipboardOrder = order;
            _store.SaveSoon();
        }
        Emit(new NodeEvent.ClipAdded(sc, live, apply, false));
        DropOld();
    }

    /// <summary>A new clip with its pin state, folder and keywords: what it came with, or a newer change that was here before it (§12.4, §14.3,
    /// §15.2).</summary>
    StoredClip WithState(StoredClip sc, ClipState state)
    {
        if (!sc.Clip.IsPinnable) return sc;
        var (pinned, pinTs) = state.Pin ?? (false, 0);
        var (folder, folderTs) = state.Folder ?? ("", 0);
        var (words, wordsTs) = state.Keywords ?? ([], 0);
        if (_store.State.PendingPins.Remove(sc.Id, out var pin) && PinWins(pin.Pinned, pin.Ts, pinned, pinTs)) (pinned, pinTs) = (pin.Pinned, pin.Ts);
        if (_store.State.PendingFolders.Remove(sc.Id, out var named) && FolderWins(named.Name, named.Ts, folder, folderTs)) (folder, folderTs) = (named.Name, named.Ts);
        if (_store.State.PendingKeywords.Remove(sc.Id, out var given) && KeywordsWin(given.Words, given.Ts, words, wordsTs)) (words, wordsTs) = (given.Words, given.Ts);
        return sc with { Pinned = pinned, PinTs = pinTs, Folder = folder, FolderTs = folderTs, Keywords = words, KeywordsTs = wordsTs };
    }

    public bool? SupportsClipReceipts(string peer) => Q.Invoke(() => _online.GetValueOrDefault(peer)?.SupportsClipReceipts);

    public bool RetryClip(string id) => Q.Invoke(() =>
    {
        if (_paused || _store.Get(id) is not { } sc || sc.GroupId != GroupId || sc.Clip.Src != DeviceId ||
            sc.Clip.Receipt != true || sc.Delivered == true || sc.Clip.Recipients is not [var peer] ||
            _online.GetValueOrDefault(peer) is not { SupportsClipReceipts: true, IsMember: true } s || !CanSend(sc.Clip, s) || !IsRecentFor(s, sc.OrderingTs))
            return false;
        var blob = sc.Clip.IsImage ? _store.ReadBlob(id) : null;
        if (sc.Clip.IsImage && blob is null) return false;
        // Retrying clears the reason the recipient gave last time (§12.3).
        if (sc.Refused is not null && _store.Replace(sc with { Refused = null }) is { } cleared) Emit(new NodeEvent.ClipUpdated(cleared));
        SendClip(_store.WithFormats(sc), blob, true, s);
        return true;
    });

    void SendClipReceipt(StoredClip sc, PeerSession s)
    {
        if (s.SupportsClipReceipts && sc.GroupId == GroupId && sc.Clip.Receipt == true && sc.Clip.Src == s.PeerId &&
            sc.Clip.Recipients is [var peer] && peer == DeviceId)
            s.SendJson(ClipReceipt(sc.Id));
    }

    void HandleClipReceipt(JsonElement o, PeerSession s)
    {
        // A refusal (§12.3) only from a receipt2 peer; anything else is a delivery confirmation (§6.2).
        var refused = Str(o, "refused");
        if ((refused is null ? !s.SupportsClipReceipts : !s.SupportsReceipt2) || s.PeerId is not { } peer || _online.GetValueOrDefault(peer) != s ||
            _store.Get(Ids.Norm(Str(o, "id"))) is not { } sc || sc.GroupId != GroupId ||
            sc.Clip.Src != DeviceId || sc.Clip.Receipt != true || sc.Delivered == true ||
            sc.Clip.Recipients is not [var recipient] || peer != recipient) return;
        if (refused is not null)
        {
            refused = refused.Length > 32 ? refused[..32] : refused;
            if (sc.Refused != refused && _store.Replace(sc with { Refused = refused }) is { } declined)
                Emit(new NodeEvent.ClipUpdated(declined));
            return;
        }
        if (_store.Replace(sc with { Delivered = true, Refused = null }) is { } updated)
            Emit(new NodeEvent.ClipUpdated(updated));
    }

    // ================================================================ transfers in progress (§6.6)

    sealed class Transfer(string from, long total)
    {
        public string From { get; set; } = from;
        public long Total { get; set; } = total;
        public long Received { get; set; }
        public HashSet<PeerSession> Sessions { get; } = new();
        public DateTime Updated { get; set; } = DateTime.UtcNow;
    }

    /// <summary>A transfer that makes no progress for this long is reported as failed.</summary>
    static readonly TimeSpan TransferTimeout = TimeSpan.FromSeconds(60);

    void HandleIncoming(JsonElement o, PeerSession s)
    {
        var id = Ids.Norm(Str(o, "id"));
        if (s.PeerId is not { } pid || !Guid.TryParseExact(id, "D", out _)) return;
        if (Bool(o, "cancel") == true)
        {
            // Only an announcement can be cancelled; once the clip message came, the chunks decide.
            if (_transfers.TryGetValue(id, out var pending) && pending.Total == 0) DropTransfer(id, s, "cancelled");
            return;
        }
        var policy = _store.State.Policies.GetValueOrDefault(pid) ?? new SyncPolicy();
        if (!policy.Receive || !policy.Images || Str(o, "kind") != "image" || !_syncImages || !RuleAllows(DeviceId, RuleKind.Image, Now(), RuleSlack)) return;
        if (_transfers.ContainsKey(id) || _store.Has(id) || _store.IsDeleted(id)) return;
        var t = new Transfer(pid, 0);
        t.Sessions.Add(s);
        _transfers[id] = t;
        EmitTransfer(id, TransferState.Preparing);
    }

    void StartTransfer(Clip c, long size, PeerSession s)
    {
        if (!_transfers.TryGetValue(c.Id, out var t)) _transfers[c.Id] = t = new Transfer(c.Src, size);
        t.From = c.Src;
        t.Total = size;
        t.Sessions.Add(s);
        t.Updated = DateTime.UtcNow;
        EmitTransfer(c.Id, TransferState.Receiving);
    }

    void NoteProgress(string id, long received, PeerSession s)
    {
        if (!_transfers.TryGetValue(id, out var t) || !t.Sessions.Contains(s) || received <= t.Received) return;
        t.Received = received;
        t.Updated = DateTime.UtcNow;
        EmitTransfer(id, TransferState.Receiving);
    }

    /// <summary>The session will not deliver the clip; the transfer fails once no other session is bringing it.</summary>
    void DropTransfer(string id, PeerSession s, string reason)
    {
        if (!_transfers.TryGetValue(id, out var t) || !t.Sessions.Remove(s) || t.Sessions.Count > 0) return;
        _transfers.Remove(id);
        Emit(new NodeEvent.TransferChanged(new IncomingTransfer(id, t.From, TransferState.Failed, t.Received, t.Total, reason)));
    }

    void EmitTransfer(string id, TransferState state)
    {
        if (_transfers.TryGetValue(id, out var t))
            Emit(new NodeEvent.TransferChanged(new IncomingTransfer(id, t.From, state, t.Received, t.Total)));
    }

    void ExpireTransfers(DateTime now)
    {
        foreach (var (id, t) in _transfers.Where(kv => now - kv.Value.Updated > TransferTimeout).ToList())
        {
            _transfers.Remove(id);
            Emit(new NodeEvent.TransferChanged(new IncomingTransfer(id, t.From, TransferState.Failed, t.Received, t.Total, "timeout")));
        }
        foreach (var id in _announced.Where(kv => now - kv.Value > TimeSpan.FromMinutes(5)).Select(kv => kv.Key).ToList())
            _announced.Remove(id);
    }

    /// <summary>Drops what only stays for minutes, and what is too much.</summary>
    void DropOld()
    {
        var now = Now();
        // Codes and sensitive text go everywhere at once: ordinary tombstones (§11, §12.6).
        var expired = _store.Expired(now).Select(id => new IdTs(id, now)).ToList();
        if (expired.Count > 0) ApplyDeletes(expired, null);
        var over = _store.Trim();
        if (over.Count > 0) Emit(new NodeEvent.ClipsDeleted(over));
    }

    /// <summary>And what stays for days or longer. It goes through the whole history.</summary>
    void Prune()
    {
        DropOld();
        var now = _prunedAt = Now();
        var removed = _store.Prune(now);
        if (removed.Count > 0) Emit(new NodeEvent.ClipsDeleted(removed));
        PrunePending(now);
        PruneFolderRules(now);
        _ = CurrentMarker();
    }

    // ================================================================ inventory & catch-up (§6.2)

    /// <summary>What a peer hears of a clip. clear1 peers get its age (§12.2), pin1 peers its pin state (§12.4), folder1 peers its folder (§14.3), keyword1 peers its keywords
    /// (§15.2). imgtext1, title1 and linkpic1 peers hear which images were read (§13.4) and which links have a title (§14.4) and a picture (§15.3).</summary>
    static InvEntry EntryFor(StoredClip c, PeerSession s, long now) => new(c.Id, c.OrderingTs,
        s.SupportsClear ? now - Math.Min(c.OrderingTs, now) : null,
        s.SupportsPins && c.PinTs > 0 ? c.Pinned : null,
        s.SupportsPins && c.PinTs > 0 ? c.PinTs : null,
        s.SupportsImageText && c.ImageText is { } read ? read.Length > 0 : null,
        c.Clip.IsImage ? true : null,
        s.SupportsFolders && c.FolderTs > 0 ? c.Folder : null,
        s.SupportsFolders && c.FolderTs > 0 ? c.FolderTs : null,
        s.SupportsTitles && c.Title is not null ? true : null,
        s.SupportsKeywords && c.KeywordsTs > 0 ? c.Keywords : null,
        s.SupportsKeywords && c.KeywordsTs > 0 ? c.KeywordsTs : null,
        s.SupportsLinkPictures && c.HasLinkPicture ? true : null);

    void SendInventory(PeerSession s)
    {
        var now = Now();
        // Over Bluetooth only the last ones (§16.10).
        var isNearby = s.Route == PeerRoute.Nearby;
        var eligible = _store.History.Where(c => MayShare(c, s)).ToList();
        var regular = eligible.Where(c => c.OrderingTs >= now - (isNearby ? NearbyAgeMs : 7 * Wire.DayMs)).Take(isNearby ? NearbyClips : 200).ToList();
        var clips = regular.Select(c => EntryFor(c, s, now)).ToList();
        if (s.SupportsPins && !isNearby)
        {
            // Beyond the regular 200: every pinned clip and every recent pin change, newest changes first.
            var listed = regular.Select(c => c.Id).ToHashSet();
            clips.AddRange(eligible
                .Where(c => !listed.Contains(c.Id) && c.Clip.IsPinnable && (c.Pinned || (c.PinTs > 0 && c.PinTs >= now - 30 * Wire.DayMs)))
                .OrderByDescending(c => c.PinTs).Take(500).Select(c => EntryFor(c, s, now)));
        }
        // clear1 peers get the marker instead of its tombstones, so the clips pinned there stay (§12.2).
        var dels = _store.Tombstones.Where(t => t.Ts >= now - (isNearby ? NearbyAgeMs : 30 * Wire.DayMs) && !(s.SupportsClear && t.Clear)).Select(t => new IdTs(t.Id, t.Ts, t.Back)).ToList();
        // Others would take an older marker for one of 30 days ago (§16.3).
        var clear = s.SupportsClear && CurrentMarker() is { } marker && now - marker.At <= s.MaxAgeMs ? (marker.Id, now - Math.Min(marker.At, now)) : ((string, long)?)null;
        s.SendJson(Inventory(clips, dels, clear, s.SupportsDays ? DigestOf(eligible.Where(c => FitsCatchUp(c, s))).All : null));
    }

    /// <summary>The entries of an inventory or of a day. No device lists more in one message.</summary>
    static List<InvEntry> ReadEntries(JsonElement o) =>
        Arr(o, "clips").Take(Wire.MaxDayEntries).Where(x => x.ValueKind == JsonValueKind.Object && Guid.TryParseExact(Str(x, "id"), "D", out _))
            .Select(x => new InvEntry(Ids.Norm(Str(x, "id")), Long(x, "ts") ?? 0, Long(x, "ageMs"), Bool(x, "pinned"), ChangeTime(x, "pinTs"), Bool(x, "txt"),
                Str(x, "k") == "image", Str(x, "folder"), ChangeTime(x, "folderTs"), Bool(x, "ttl"), ReadWords(x), ChangeTime(x, "wordsTs"), Bool(x, "pic")))
            .DistinctBy(x => x.Id).ToList();

    void HandleInventory(JsonElement o, PeerSession s)
    {
        // The clear marker first, then deletions (except pinned clips the marker covers), then clips (§12.2).
        if (s.SupportsClear && Prop(o, "clear") is { ValueKind: JsonValueKind.Object } clear) HandleClear(clear, s);
        ApplyDeletes(ReadIdTs(o, "dels").Where(d => !KeptByMarker(d.Id)).ToList(), s);
        if (OwnRecord.HistoryToken is not null && !s.SupportsFreshHistory) return;
        var all = Str(o, "all");
        var entries = ReadEntries(o);
        // Everything else is compared when this is here (§16.3).
        Request(Compare(entries, s), s, () => { if (all is not null) CompareHistory(new(all), s); });
        SendDetails(entries, s);
        SendBacklog(s);
    }

    /// <summary>Takes over what a peer says about its clips. Returns those that are missing here.</summary>
    /// <param name="ofDay">They are all of a day, and not just the last ones (§16.3).</param>
    List<string> Compare(IReadOnlyList<InvEntry> advertised, PeerSession s, bool ofDay = false)
    {
        var now = Now();
        if (s.SupportsClipReceipts)
            foreach (var entry in advertised)
                if (_store.Get(entry.Id) is { } sc) SendClipReceipt(sc, s);
        if (s.SupportsPins)
        {
            var changed = new List<StoredClip>();
            foreach (var x in advertised)
                if (x is { Pinned: { } pinned, PinTs: { } pinTs } && _store.Has(x.Id) && ApplyPin(x.Id, pinned, pinTs) is { } updated)
                    changed.Add(updated);
            if (changed.Count > 0) SendPins(changed, s);
        }
        if (s.SupportsFolders)
        {
            var moved = new List<StoredClip>();
            foreach (var x in advertised)
                if (x is { Folder: { } folder, FolderTs: { } folderTs } && _store.Has(x.Id) && ApplyFolder(x.Id, GroupRules.FolderName(folder), folderTs) is { } updated)
                    moved.Add(updated);
            FoldersApplied(moved, s);
        }
        if (s.SupportsKeywords)
        {
            var changed = new List<StoredClip>();
            foreach (var x in advertised)
                if (x is { Words: { } words, WordsTs: { } wordsTs } && _store.Has(x.Id) && ApplyKeywords(x.Id, words, wordsTs) is { } updated) changed.Add(updated);
            KeywordsApplied(changed, s);
        }
        if (ofDay)
        {
            // It was away for longer than deletions are listed. One that a clear left does not count for a clip that is pinned there (§12.2).
            var deleted = advertised.Select(x => _store.DeletionOf(x.Id)).OfType<Tombstone>().Where(t => !t.Clear).Select(t => new IdTs(t.Id, t.Ts, t.Back)).ToList();
            if (deleted.Count > 0) s.SendJson(WireJson.Delete(deleted));
        }
        var (texts, images) = (_store.KeptFrom(image: false, now), _store.KeptFrom(image: true, now));
        // A full history has no room for what is older than all of it.
        var (fullTexts, fullImages) = ofDay ? (_store.FullFrom(image: false), _store.FullFrom(image: true)) : (long.MinValue, long.MinValue);
        return advertised
            .Where(x =>
            {
                if (_store.Has(x.Id) || _store.IsDeleted(x.Id) || _declined.Contains(x.Id) || s.Requested.ContainsKey(x.Id) || s.PendingBlobs.ContainsKey(x.Id)) return false;
                // Pinned clips are requested even beyond retention, the 7-day window and the clear marker (§12.4).
                if (s.SupportsPins && x.Pinned == true && x.PinTs > 0) return true;
                var order = OrderFrom(x.Ts, x.AgeMs, now, s);
                // Before 1.7 an entry does not say that it is an image: it is one or the other (§14.1).
                var kept = x.Image == true ? images : s.SupportsRules ? texts : Math.Min(texts, images);
                return order >= kept && order > (x.Image == true ? fullImages : fullTexts) && !IsCleared(order) &&
                    (x.Image != true || RuleAllows(DeviceId, RuleKind.Image, order, RuleSlack));
            })
            .Select(x => x.Id)
            .ToList();
    }

    /// <summary>What a peer lacks about clips that it has.</summary>
    void SendDetails(IReadOnlyList<InvEntry> advertised, PeerSession s)
    {
        // It has these images and no text for them (§13.4), and these links without a title (§14.4).
        SendImageText(advertised.Where(x => x.Read != true)
            .Select(x => _store.Get(x.Id) is { } sc && (x.Read is null || sc.ImageText is not "") ? sc : null).OfType<StoredClip>(), s);
        SendTitles(advertised.Where(x => x.Titled != true).Select(x => _store.Get(x.Id)).OfType<StoredClip>(), s);
        // And these without a picture (§15.3).
        foreach (var x in advertised.Where(x => x.Pictured != true && _store.Get(x.Id) is { HasLinkPicture: true })) s.Pictures.Add(x.Id);
    }

    void HandleWant(JsonElement o, PeerSession s)
    {
        foreach (var raw in Arr(o, "ids").Take(PendingLimit))
            if (Ids.Norm(Text(raw)) is var id && _store.Has(id)) s.Backlog.Add(id);
        if (s.SupportsDays && Long(o, "mark") is { } mark) s.Backlog.Then(() => s.SendJson(Wanted(mark)));
        SendBacklog(s);
    }

    /// <summary>A peer gets more of its backlog while less than this waits to be written.</summary>
    internal const long BacklogBytes = 4 * Wire.ChunkSize;

    /// <summary>Sends the history clips a peer asked for, or gets after a restore, only as fast as it takes them: the pictures of a whole
    /// history would not fit in memory.</summary>
    internal void SendBacklog(PeerSession s)
    {
        while (s.IsMember && s.Queued < BacklogBytes && !s.AwaitsPong && s.Backlog.Next() is { } id)
        {
            if (_store.Get(id) is not { } sc || !MayShare(sc, s) || !IsRecentFor(s, sc.OrderingTs)) continue;
            byte[]? blob = null;
            if (sc.Clip.IsImage && (!FitsCatchUp(sc, s) || (blob = _store.ReadBlob(id)) is null)) continue;
            SendClip(_store.WithFormats(sc), blob, IsJustCopied(id), s);
            if (s.Route == PeerRoute.Nearby) s.AskForPong();
        }
        while (s.IsMember && s.Queued < BacklogBytes && s.Pictures.Next() is { } link)
            if (_store.Get(link) is { } sc) SendLinkPicture(sc, s);
    }

    /// <summary>What was copied here last. It no longer counts when <see cref="_newestLocalTs"/> says that something else came onto the clipboard since.</summary>
    (string Id, long At) _lastCopy = ("", 0);

    /// <summary>Copied here a moment ago, before the other device was connected. It belongs on the other clipboards like any copy.</summary>
    bool IsJustCopied(string id) => _lastCopy.Id == id && _lastCopy.At == _newestLocalTs && Now() - _lastCopy.At < _o.LiveRetry.TotalMilliseconds;

    // ================================================================ deletion (§6.3)

    void ApplyDeletes(IReadOnlyList<IdTs> items, PeerSession? from)
    {
        var now = Now();
        var fresh = new List<IdTs>();
        var deleted = new List<string>();
        foreach (var it in items)
        {
            var id = Ids.Norm(it.Id);
            var known = _store.DeletionOf(id);
            // Taken back (§16.8) counts also for what was deleted already: a clipboard can still hold it.
            if (id.Length == 0 || (known is not null && (known.Back || !it.Back))) continue;
            // From before the clip was restored here (§14.7). Nobody knew a new id before, so a deletion of that one counts, even from a
            // clock that is behind.
            if (from is not null && _store.Get(id) is { RestoredAt: { } restoredAt, Renewed: false } restored && it.Ts < restoredAt) Renew(restored);
            var deletion = new IdTs(id, Math.Max(Math.Min(it.Ts, now), known?.Ts ?? 0), it.Back);
            // One that is forgotten right away and took nothing away here does not go on. It would be new to every device again each time it
            // comes back, and travel in circles for ever.
            if (!_store.Delete(new Tombstone(id, deletion.Ts, deletion.Back), now) && !_store.Has(id)) continue;
            if (known is null) deleted.Add(id);
            _store.State.PendingPins.Remove(id);
            _store.State.PendingFolders.Remove(id);
            _store.State.PendingKeywords.Remove(id);
            fresh.Add(deletion);
        }
        if (fresh.Count == 0) return;
        var removed = _store.Remove(deleted).ToHashSet();
        _store.LimitTombstones();
        // The same for those that there was no room for.
        var news = fresh.Where(d => removed.Contains(d.Id) || _store.IsDeleted(d.Id)).ToList();
        foreach (var other in _online.Values.ToList())
            if (other != from && news.Count > 0) other.SendJson(WireJson.Delete(news));
        if (deleted.Count > 0) Emit(new NodeEvent.ClipsDeleted(deleted));
        var back = fresh.Where(d => d.Back).Select(d => d.Id).ToList();
        if (back.Count > 0) Emit(new NodeEvent.TakenBack(back));
    }

    // ================================================================ members (§1.1, §6.4)

    void MergeMembers(IReadOnlyList<MemberRecord> incoming, PeerSession source)
    {
        var changed = new List<MemberRecord>();
        // What the one that sent them has wrong.
        var corrected = new List<MemberRecord>();
        var mustLeave = false;
        var now = Now();
        foreach (var raw in incoming)
        {
            var r = raw with { Id = Ids.Norm(raw.Id) };
            if (r.Id.Length == 0 || !Wire.IsTime(r.UpdatedAt)) continue;
            if (r.Id == DeviceId)
            {
                var own = OwnRecord;
                if (r.Removed && r.UpdatedAt >= own.UpdatedAt) mustLeave = true;
                // An identity that this device had before, or one that somebody made up. The others only take the right one with a later time (§16.2).
                else if (r.Key is not null && r.Key != _ownKey && now - _correctedAt > CorrectionMs)
                {
                    _correctedAt = now;
                    corrected.Add(own with { AddedAt = TimeOfChange(Math.Max(own.AddedAt, r.AddedAt)), UpdatedAt = TimeOfChange(Math.Max(own.UpdatedAt, r.UpdatedAt)) });
                }
                continue;
            }
            if (_store.Members.TryGetValue(r.Id, out var cur))
            {
                // It was removed, and a record says that it was added again long after today. No clock is that wrong, so the removal has to win everywhere (§16.2).
                if (cur.Removed && !r.Removed && r.UpdatedAt > Math.Max(now + ClocksApartMs, cur.UpdatedAt + 1))
                {
                    corrected.Add(cur with { UpdatedAt = TimeOfChange(r.UpdatedAt) });
                    continue;
                }
                // The identity by itself, also from a record that is not newer: older versions leave it out when they pass one on.
                var identity = WithIdentity(r.KnownAs(cur), cur).Key;
                var next = (r.UpdatedAt > cur.UpdatedAt || (r.UpdatedAt == cur.UpdatedAt && r.Removed && !cur.Removed) ? r : cur) with { Key = identity };
                if (next == cur) continue;
                // Who comes back has the current key (§12.8).
                if (cur.Removed && !next.Removed) _store.State.SessionAt[r.Id] = now;
                _store.Members[r.Id] = next;
                changed.Add(next);
            }
            else if (_store.Members.Count < Wire.MaxMembers)
            {
                _store.Members[r.Id] = r;
                _store.State.SessionAt.TryAdd(r.Id, now);
                changed.Add(r);
            }
        }
        foreach (var r in corrected) _store.Members[r.Id] = r;
        if (corrected.Count > 0) source.SendJson(Members(corrected));
        changed.AddRange(corrected);
        if (changed.Count > 0)
        {
            _store.SaveSoon();
            PruneOldKeys();
            foreach (var r in changed.Where(r => r.Removed))
                if (_online.TryGetValue(r.Id, out var s)) s.Bye("removed");
            foreach (var (pid, s) in _online.ToList())
            {
                if (s == source) continue;
                if (_store.Members.TryGetValue(pid, out var m) && m.Removed) continue;
                s.SendJson(Members(Told(changed)));
            }
            Emit(MembersEvent());
        }
        if (mustLeave) Leave("removed", announce: false);
    }

    /// <summary>The key of the group that is left stays in the secret store until everything is saved.</summary>
    void SwitchGroup(string id, byte[] key)
    {
        _o.SecretStore.Save(key, "group-key-" + id);
        _store.State.GroupId = id;
        _handovers.Clear();
        _finished.Clear();
        _store.State.PairedHere.Clear();
        _store.State.Shown.Clear();
        _store.State.Doubted.Clear();
        DiscardInactiveTransfers();
        _store.State.JoinedAt = Now();
        // The clear marker, early changes of pins, folders and keywords and rotation bookkeeping belong to the old group (§12.2, §12.4, §12.8,
        // §14.3, §15.2).
        _store.State.Clear = null;
        _store.State.PendingPins.Clear();
        _store.State.PendingFolders.Clear();
        _store.State.PendingKeywords.Clear();
        _store.State.RekeyedAt = 0;
        _store.State.SessionAt.Clear();
        SetGroupKey(key);
        _ticket = null;
    }

    /// <summary>Wipes the group key, starts a new solo group, keeps local history (PROTOCOL.md §1.1).</summary>
    void Leave(string reason, bool announce)
    {
        if (announce)
        {
            var me = OwnRecord with { Removed = true, UpdatedAt = TimeOfChange(OwnRecord.UpdatedAt) };
            foreach (var s in _online.Values.ToList()) s.SendJson(Members([me]));
        }
        foreach (var s in _sessions.Where(x => x.Mode == PeerSession.SessionMode.Member).ToList())
        {
            s.Detached = true;
            s.Bye(reason == "removed" ? "shutdown" : "leaving");
        }
        foreach (var id in _online.Keys.ToList()) ForgetSession(id);
        _online.Clear();
        _dialing.Clear();
        _backoff.Clear();
        var left = GroupId;
        ForgetOldKeys();
        SwitchGroup(Ids.New(), NcCrypto.Random(32));
        _store.Members = new Dictionary<string, MemberRecord> { [DeviceId] = NewOwnRecord() };
        _store.State.Endpoints.Clear();
        _store.State.LastSeen.Clear();
        if (_store.SaveNow()) _o.SecretStore.Delete("group-key-" + left);
        RefreshAdvertisement();
        Emit(new NodeEvent.Left(reason));
        Emit(MembersEvent());
        Emit(new NodeEvent.NearbyChanged(NearbyList()));
    }

    // ================================================================ pairing (§5)

    PairingTicket CreateTicketInternal()
    {
        var secret = NcCrypto.Random(16);
        var hosts = _o.AddressProvider().ToList();
        // A joiner in the same tailnet can pair from another network (the node also listens on the LAN port).
        if (_tailnet.IsRunning && _tailnet.Ip is { } tip && !hosts.Contains(tip)) hosts.Add(tip);
        var invite = new PairingInvite(DeviceId, DeviceName, Platform, hosts, _port, secret);
        // Long enough to install the app first (§16.9).
        var t = new Ticket { Secret = secret, Expires = DateTimeOffset.UtcNow.AddMinutes(30) };
        _ticket = t;
        var pt = new PairingTicket(invite, t.Expires);
        Emit(new NodeEvent.TicketCreated(pt));
        return pt;
    }

    internal byte[]? CurrentTicketSecret() =>
        _ticket is { } t && t.Expires > DateTimeOffset.UtcNow ? t.Secret : null;

    internal void TicketDecryptFailed()
    {
        if (_ticket is not { } t) return;
        t.Failures++;
        if (t.Failures >= 10)
        {
            _ticket = null;
            Emit(new NodeEvent.TicketExpired());
        }
    }

    internal bool ReserveQrMerge(PeerSession s)
    {
        if (s.PairSecret is null || CurrentTicketSecret() is not { } token ||
            !CryptographicOperations.FixedTimeEquals(token, s.PairSecret) || !ReserveCodePairing(s)) return false;
        _ticket = null;
        Emit(new NodeEvent.TicketExpired());
        return true;
    }

    internal bool ReserveCodePairing(PeerSession s)
    {
        var now = DateTime.UtcNow;
        _codeAttempts.RemoveAll(t => now - t >= TimeSpan.FromMinutes(1));
        if (_codeSession is { IsClosed: false }) return false;
        if (_codeAttempts.Count >= 10) return false;
        _codeAttempts.Add(now);
        _codeSession = s;
        return true;
    }

    public void ConfirmOffer(string code) => Q.Post(() =>
    {
        if (_joinSession is not { Phase: PeerSession.SessionPhase.ConfirmOffer, IsClosing: false } s ||
            s.Sas != code || !_joining) return;
        if (s.OfferedGroup != GroupId || !RosterMatches(s) || (s.Merging && !ValidMerge(s))) { s.Fail(NearclipException.Remote("group_changed")); return; }
        s.OnPairResult = null;
        _joining = false;
        _joinSession = null;
        InviterAccept(s);
    });

    internal void InviterPrompt(PeerSession s)
    {
        if (_codeSession != s || s.PeerId is not { } pid)
        {
            s.Close();
            return;
        }
        if (s.ReceivedOffer && (_joining || !CanAccept(s)))
        {
            s.SendJson(Error(_joining ? "busy" : "group_changed"), thenClose: true);
            return;
        }
        var rec = s.PeerRecord;
        var name = !string.IsNullOrEmpty(rec?.Name) ? rec!.Name : s.PeerName ?? "";
        var pf = !string.IsNullOrEmpty(rec?.Platform) ? rec!.Platform : s.PeerPlatform ?? "";
        Emit(new NodeEvent.PairPromptShown(new PairPrompt(pid, s.Merging ? MergeNames(s) : name, pf, s.Sas ?? "", s.Merging,
            s.Merging ? WaitingNames(s) : null)));
    }

    internal void InviterAccept(PeerSession s)
    {
        if (s.PeerId is not { } pid || s.PeerRecord is not { } rec)
        {
            s.Close();
            return;
        }
        var now = Now();
        var existing = _store.Members.GetValueOrDefault(pid);
        // Later than any pairing before, so that everybody takes the identity that it has now (§16.2).
        rec = (rec with { Id = pid, AddedAt = TimeOfChange(existing?.AddedAt ?? 0), UpdatedAt = TimeOfChange(existing?.UpdatedAt ?? 0), Removed = false }).KnownAs(existing);
        var added = new List<MemberRecord> { rec };
        if (s.Merging) added.AddRange(s.OtherGroup.Where(m => m.Id != pid).Select(Incoming));
        MemberRecord Incoming(MemberRecord m)
        {
            var known = _store.Members.GetValueOrDefault(m.Id);
            // Listed in both groups: the device may be in this one, so the token it uses here stays (§5.3).
            if (known is { Removed: false })
                return (m.UpdatedAt > known.UpdatedAt ? m : known) with { HistoryToken = known.HistoryToken, AddedAt = known.AddedAt, Key = known.Key ?? m.Key };
            return (m with { AddedAt = TimeOfChange(known?.AddedAt ?? 0), UpdatedAt = Math.Max(m.UpdatedAt, TimeOfChange(known?.UpdatedAt ?? 0)) }).KnownAs(known);
        }
        foreach (var m in added)
        {
            _store.Members[m.Id] = m;
            _store.State.SessionAt[m.Id] = now;
            if (!_store.State.Doubted.ContainsKey(m.Id)) _store.State.PairedHere[m.Id] = m.Key ?? "";
            // Whoever was removed before is a member again.
            foreach (var k in _store.State.OldKeys) k.Gone.Remove(m.Id);
        }
        NotePaired(rec);
        s.SendJson(PairAccept(GroupId, GroupKey, OwnRecord, Told(MemberList())), thenClose: true);
        if (s.Mode == PeerSession.SessionMode.PairQr && s.OfferedGroup == null)
        {
            _ticket = null;
            Emit(new NodeEvent.TicketExpired());
        }
        if (_codeSession == s) _codeSession = null;
        _store.SaveSoon();
        foreach (var (opid, o) in _online.ToList())
            if (opid != pid) o.SendJson(Members(Told(added)));
        Emit(MembersEvent());
        if (s.OfferedGroup != null && s.DialedEndpoint is { } ep) _store.State.Endpoints[pid] = [ep];
        Emit(new NodeEvent.Paired(GroupId, pid, rec.Name, rec.Platform, s.OfferedGroup != null));
        if (s.OfferedGroup != null) DialNow(pid);
    }

    /// <summary>Dials a member whose address was just learned. An attempt at an old address may still be waiting for its
    /// timeout.</summary>
    void DialNow(string pid)
    {
        foreach (var old in _sessions.Where(x => x.Role == PeerSession.SessionRole.Client && x.Mode == PeerSession.SessionMode.Member &&
                     x.ExpectedPeerId == pid && !x.IsMember).ToList()) old.Close();
        _dialing.Remove(pid);
        _backoff.Remove(pid);
        DialMember(pid, DialCandidates(pid));
    }

    internal void JoinerGotCode(PeerSession s) =>
        Emit(new NodeEvent.PairCode(s.Sas ?? "", s.Merging ? MergeNames(s) : s.PeerName ?? "", s.PeerPlatform ?? "", s.Phase == PeerSession.SessionPhase.ConfirmOffer, s.Merging));

    void JoinInternal(PairingInvite invite, bool includeHistory)
    {
        if (_joining)
        {
            Emit(new NodeEvent.PairFailed("busy", invite.Name));
            return;
        }
        if (invite.InviterId == DeviceId)
        {
            Emit(new NodeEvent.PairFailed("self", invite.Name));
            return;
        }
        var targets = new List<Endpoint>();
        if (_discovered.TryGetValue(invite.InviterId, out var d)) targets.AddRange(d.Endpoints);
        targets.AddRange(invite.Hosts.Select(h => new Endpoint(h, invite.Port)));
        if (_tailnet.IsRunning)
        {
            var raw = invite.InviterId.Replace("-", "");
            var id8 = raw[..Math.Min(8, raw.Length)];
            targets.AddRange(_tailnet.Peers.Where(p => p.IdPrefix == id8).Select(p => new Endpoint(p.Ip, invite.Port)));
        }
        var candidates = CandidatesFor(targets);
        if (candidates.Count == 0)
        {
            Emit(new NodeEvent.PairFailed("unreachable", invite.Name));
            return;
        }
        StartJoin(PeerSession.SessionMode.PairQr, invite.Secret, candidates, invite.Name, includeHistory);
    }

    void StartCodeJoin(IReadOnlyList<Endpoint> targets, string? peerName, bool includeHistory)
    {
        if (_joining)
        {
            Emit(new NodeEvent.PairFailed("busy", peerName));
            return;
        }
        var candidates = CandidatesFor(targets, fallback: true);
        if (candidates.Count == 0)
        {
            Emit(new NodeEvent.PairFailed("unreachable", peerName));
            return;
        }
        StartJoin(PeerSession.SessionMode.PairCode, null, candidates, peerName, includeHistory);
    }

    void StartJoin(PeerSession.SessionMode mode, byte[]? secret, IReadOnlyList<DialCandidate> targets, string? peerName, bool includeHistory)
    {
        _joining = true;
        var s = new PeerSession(this, mode, targets) { PairSecret = secret, HistoryToken = includeHistory ? null : Ids.New() };
        s.OnPairResult = outcome =>
        {
            if (outcome.Accept is { } accept)
            {
                CompleteJoin(accept, s);
                return;
            }
            _joining = false;
            var e = outcome.Error ?? NearclipException.Io("closed");
            var reason = e.Kind == ErrorKind.Timeout ? "timeout" : e.Code;
            if (e.Kind == ErrorKind.Io)
            {
                // No address answered → unreachable. After the hello exchange in pair-qr mode the inviter closes
                // silently when it cannot decrypt our request: the ticket was wrong, used or expired → no_ticket.
                if (!s.GotPeerHello) reason = "unreachable";
                else if (s.OfferedGroup != null && s.PeerRecord == null) reason = "invite_here";
                else if (mode == PeerSession.SessionMode.PairQr) reason = "no_ticket";
            }
            Emit(new NodeEvent.PairFailed(reason, s.PeerName ?? peerName));
        };
        _joinSession = s;
        _sessions.Add(s);
        s.Start();
    }

    void CompleteJoin(PairAcceptInfo accept, PeerSession s)
    {
        _joining = false;
        if (!Guid.TryParseExact(accept.GroupId, "D", out _)) { Emit(new NodeEvent.PairFailed("protocol", null)); s.Close(); return; }
        var inviter = accept.Device.Id;
        // Only 1.5.0 accepts a request that would cut off this device's others; newer versions turn it into an offer (§5.3).
        if (accept.GroupId != GroupId && HasOthers(inviter))
        {
            Emit(new NodeEvent.PairFailed("group_conflict", accept.Device.Name));
            return;
        }
        foreach (var o in _sessions.Where(x => x.Mode == PeerSession.SessionMode.Member).ToList())
        {
            o.Detached = true;
            o.Bye("leaving");
        }
        foreach (var id in _online.Keys.ToList()) ForgetSession(id);
        _online.Clear();
        _dialing.Clear();
        _backoff.Clear();
        var left = GroupId;
        ForgetOldKeys();
        SwitchGroup(accept.GroupId, accept.Key);
        var members = new Dictionary<string, MemberRecord>();
        foreach (var raw in accept.Members.Append(accept.Device))
        {
            var r = raw with { Id = Ids.Norm(raw.Id) };
            if (members.TryGetValue(r.Id, out var cur) && cur.UpdatedAt > r.UpdatedAt) continue;
            members[r.Id] = r;
        }
        var me = members.TryGetValue(DeviceId, out var m0) ? m0 : OwnRecord;
        me = me with
        {
            Name = DeviceName, Platform = Platform, Model = _o.Model, App = _o.AppVersion, Removed = false, HistoryToken = s.HistoryToken,
            Key = _ownKey, UpdatedAt = TimeOfChange(me.UpdatedAt),
        };
        members[DeviceId] = me;
        _store.Members = members;
        NotePaired(accept.Device);
        _store.State.Endpoints.Clear();
        if (s.DialedEndpoint is { } a) _store.State.Endpoints[inviter] = [a];
        if (_store.SaveNow() && left != GroupId) _o.SecretStore.Delete("group-key-" + left);
        RefreshAdvertisement();
        Emit(MembersEvent());
        Emit(new NodeEvent.NearbyChanged(NearbyList()));
        Emit(new NodeEvent.Paired(GroupId, inviter, accept.Device.Name, accept.Device.Platform, !s.ReceivedOffer));
        DialMember(inviter, DialCandidates(inviter));
        foreach (var d2 in _discovered.Values.Where(x => x.Gt == GroupTag && x.Id != inviter).ToList()) ConsiderDial(d2);
    }
}
