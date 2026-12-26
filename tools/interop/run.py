#!/usr/bin/env python3
"""Cross-implementation interop tests for Nearclip (PROTOCOL.md section 9).

Drives headless peers (Swift, Kotlin, C#) over localhost and checks that every
implementation pairs, syncs, catches up, deletes and removes with every other.

  python3 tools/interop/run.py                      # auto-detects built CLIs
  python3 tools/interop/run.py --impl swift=/path/to/cli --impl kotlin="/path/to/cli"
  python3 tools/interop/run.py --only swift,kotlin  # restrict to some implementations
"""
import argparse, base64, hashlib, itertools, json, os, queue, random, shlex, shutil, socket, subprocess, sys, tempfile, threading, time, uuid
from urllib.parse import urlsplit, parse_qsl, urlencode, urlunsplit, quote

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
TAILNET_LIB = os.path.join(ROOT, "tailnet/out/desktop/libnctailnet.dylib")
TESTCONTROL = os.path.join(ROOT, "tailnet/out/nctestcontrol")

# The Kotlin and C# CLIs load the embedded Tailscale library from here (the Swift CLI links it statically).
os.environ.setdefault("NEARCLIP_TAILNET_LIB", TAILNET_LIB)

_control = {}

def control_url():
    """Starts tailnet/out/nctestcontrol once (a throwaway Tailscale control server that approves every node)."""
    if "url" not in _control:
        if not os.path.exists(TESTCONTROL):
            subprocess.run([os.path.join(ROOT, "tailnet/build.sh"), "testcontrol"], check=True)
        proc = subprocess.Popen([TESTCONTROL], stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True)
        _control["proc"] = proc
        _control["url"] = json.loads(proc.stdout.readline())["controlURL"]
    return _control["url"]

def detect():
    found = {}
    for path in ["apple/NearclipKit/.build/release/nearclip-cli", "apple/NearclipKit/.build/debug/nearclip-cli"]:
        p = os.path.join(ROOT, path)
        if os.path.exists(p):
            found["swift"] = shlex.quote(p); break
    for path in ["android/cli/build/install/cli/bin/cli", "android/cli/build/install/nearclip-cli/bin/nearclip-cli"]:
        p = os.path.join(ROOT, path)
        if os.path.exists(p):
            found["kotlin"] = shlex.quote(p); break
    for path in ["windows/artifacts/cli/Nearclip.Cli", "windows/src/Nearclip.Cli/bin/Release/net10.0/Nearclip.Cli",
                 "windows/src/Nearclip.Cli/bin/Debug/net10.0/Nearclip.Cli"]:
        p = os.path.join(ROOT, path) + (".exe" if os.name == "nt" else "")
        if os.path.exists(p):
            found["dotnet"] = shlex.quote(p); break
    return found

def free_port():
    """A port that nobody uses on 127.0.0.1. A program that picks one for all addresses can get one that another program (the Tailscale
    app, for example) already has there, and connections to 127.0.0.1 would go to that one. It is none of those that the system gives to
    connections: one of them could have it when the program starts again."""
    while True:
        with socket.socket() as s:
            port = random.randrange(20000, 32000)
            try:
                s.bind(("127.0.0.1", port))
                return port
            except OSError:
                pass

class Peer:
    def __init__(self, impl, cmd, name, state=None, tailnet=False, port=0, extra=()):
        self.impl, self.cmd, self.name = impl, cmd, name
        self.state = state or tempfile.mkdtemp(prefix=f"nearclip-{impl}-")
        self.tailnet = tailnet
        self.extra = list(extra)
        self.listen = port
        self.events = []
        self.cond = threading.Condition()
        self.cursor = 0
        self.log = []
        self.start()

    def start(self):
        args = shlex.split(self.cmd) + ["--state", self.state, "--name", self.name, "--port", str(self.listen or free_port()), *self.extra]
        if self.tailnet:
            args += ["--tailnet", os.path.join(self.state, "tailnet"), "--tailnet-control", control_url()]
        self.proc = subprocess.Popen(args, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                                     stderr=subprocess.PIPE, encoding="utf-8", bufsize=1)
        threading.Thread(target=self._read, args=(self.proc.stdout, False), daemon=True).start()
        threading.Thread(target=self._read, args=(self.proc.stderr, True), daemon=True).start()
        ready = self.expect("ready", lambda e: e.get("ev") == "ready", timeout=60)
        self.id, self.port, self.gt = ready["id"], ready["port"], ready["gt"]

    def _read(self, stream, is_err):
        for line in stream:
            line = line.rstrip("\n")
            if is_err:
                self.log.append(line)
                continue
            try:
                ev = json.loads(line)
            except ValueError:
                self.log.append("(non-json stdout) " + line)
                continue
            with self.cond:
                self.events.append(ev)
                self.cond.notify_all()

    def send(self, **cmd):
        self.proc.stdin.write(json.dumps(cmd, ensure_ascii=False) + "\n")
        self.proc.stdin.flush()

    def expect(self, what, pred, timeout=20):
        deadline = time.time() + timeout
        with self.cond:
            while True:
                for i in range(self.cursor, len(self.events)):
                    if pred(self.events[i]):
                        return self.events[i]
                left = deadline - time.time()
                if left <= 0 or self.proc.poll() is not None:
                    tail = "\n      ".join(self.log[-15:])
                    raise AssertionError(f"{self.name}: no '{what}' within {timeout}s (exit={self.proc.poll()})\n      stderr tail:\n      {tail}")
                self.cond.wait(min(left, 0.2))

    def mark(self):
        with self.cond:
            self.cursor = len(self.events)

    def quit(self):
        if self.proc.poll() is None:
            try:
                self.send(cmd="quit")
                self.proc.wait(timeout=10)
            except Exception:
                self.proc.kill()

    def restart(self, tailnet=None):
        self.quit()
        if tailnet is not None:
            self.tailnet = tailnet
        self.events, self.cursor = [], 0
        self.start()

def local_uri(uri):
    parts = urlsplit(uri)
    q = [(k, "127.0.0.1" if k == "h" else v) for k, v in parse_qsl(parts.query, keep_blank_values=True)]
    return urlunsplit((parts.scheme, parts.netloc, parts.path, urlencode(q, quote_via=quote), ""))

def is_clip(cid=None, text=None, live=None):
    def p(e):
        if e.get("ev") != "clip": return False
        if cid is not None and e.get("id") != cid: return False
        if text is not None and e.get("text") != text: return False
        if live is not None and e.get("live") != live: return False
        return True
    return p

def history_ids(peer):
    peer.mark()
    peer.send(cmd="list")
    return peer.expect("history", lambda e: e.get("ev") == "history")["clips"]

def pair_qr(inviter, joiner, include_history=True):
    inviter.mark(); joiner.mark()
    inviter.send(cmd="ticket")
    uri = inviter.expect("ticket", lambda e: e.get("ev") == "ticket")["uri"]
    joiner.send(cmd="pair_qr", uri=local_uri(uri), includeHistory=include_history)
    done = joiner.expect("paired (joiner)", lambda e: e.get("ev") == "pair_failed" or e.get("ev") == "paired" and e.get("peer") == inviter.id)
    assert done["ev"] == "paired", f"{joiner.name}: {done}"
    inviter.expect("paired (inviter)", lambda e: e.get("ev") == "paired" and e.get("peer") == joiner.id)
    joiner.expect("peer_up", lambda e: e.get("ev") == "peer_up" and e.get("id") == inviter.id)
    inviter.expect("peer_up", lambda e: e.get("ev") == "peer_up" and e.get("id") == joiner.id)

def pair_code(inviter, joiner, accept=True, include_history=True):
    inviter.mark(); joiner.mark()
    joiner.send(cmd="pair_code", host="127.0.0.1", port=inviter.port, includeHistory=include_history)
    prompt = inviter.expect("pair_prompt", lambda e: e.get("ev") == "pair_prompt")
    sas = joiner.expect("pair_sas", lambda e: e.get("ev") == "pair_sas")["sas"]
    assert prompt["sas"] == sas, f"codes differ: inviter {prompt['sas']} joiner {sas}"
    assert prompt.get("peer") == joiner.id, "prompt peer id mismatch"
    if not accept:
        inviter.send(cmd="decline", peer=joiner.id)
        r = joiner.expect("pair_failed", lambda e: e.get("ev") == "pair_failed")
        assert r.get("reason") == "declined", f"reason {r.get('reason')}"
        return
    inviter.send(cmd="accept", peer=joiner.id)
    joiner.expect("paired (joiner)", lambda e: e.get("ev") == "paired" and e.get("peer") == inviter.id)
    joiner.expect("peer_up", lambda e: e.get("ev") == "peer_up" and e.get("id") == inviter.id)

def scenario_pair(x_impl, x_cmd, y_impl, y_cmd, tmp):
    """X invites Y by QR; live text both ways; multi-chunk image; delete; restart catch-up; removal."""
    x = Peer(x_impl, x_cmd, f"{x_impl}-inviter"); y = Peer(y_impl, y_cmd, f"{y_impl}-joiner")
    try:
        pair_qr(x, y)
        for a, b in ((x, y), (y, x)):
            b.mark()
            text = f"hello {a.impl}->{b.impl} 안녕 ✓ {random.randint(0, 1 << 30)}"
            a.send(cmd="send_text", text=text)
            ev = b.expect("live text", is_clip(text=text))
            assert ev.get("live") is True and ev.get("src") == a.id and ev.get("kind") == "text", ev
        img = os.urandom(2_621_440 + 123)
        path = os.path.join(tmp, f"img-{x_impl}-{y_impl}.png"); open(path, "wb").write(img)
        sha = hashlib.sha256(img).hexdigest()
        y.mark()
        x.send(cmd="send_image", path=path, mime="image/png")
        ev = y.expect("image", lambda e: e.get("ev") == "clip" and e.get("kind") == "image" and e.get("sha") == sha, timeout=30)
        assert ev.get("size") == len(img) and ev.get("live") is True, ev
        image_id = ev["id"]
        # delete propagates
        y.mark()
        x.send(cmd="delete", id=image_id)
        y.expect("deleted", lambda e: e.get("ev") == "deleted" and e.get("id") == image_id)
        assert all(c["id"] != image_id for c in history_ids(y)), "deleted clip still in history"
        # catch-up after restart
        y.quit()
        away = f"while away {random.randint(0, 1 << 30)}"
        x.mark()
        x.send(cmd="send_text", text=away)
        y.restart()
        y.expect("catch-up", is_clip(text=away, live=False), timeout=60)
        # removal
        x.expect("peer back", lambda e: e.get("ev") == "peer_up" and e.get("id") == y.id, timeout=60)
        y.mark()
        x.send(cmd="remove", peer=y.id)
        y.expect("left", lambda e: e.get("ev") == "left" and e.get("reason") == "removed", timeout=30)
    finally:
        x.quit(); y.quit()

def scenario_just_copied(x_impl, x_cmd, y_impl, y_cmd, tmp):
    """6.2: what X copied last, a moment before Y connects, reaches the clipboard of Y. What it copied before that is history, and so is a copy that is older."""
    x = Peer(x_impl, x_cmd, f"{x_impl}-sender"); y = Peer(y_impl, y_cmd, f"{y_impl}-late")
    path = os.path.join(tmp, f"late-{x_impl}-{y_impl}.png"); open(path, "wb").write(os.urandom(300_000))

    def copied_while_away(*commands, rest=0):
        y.quit()
        x.expect("Y away", lambda e: e.get("ev") == "peer_down" and e.get("id") == y.id)
        for command in commands: x.send(**command)
        time.sleep(rest)
        y.restart()
        x.mark()
        return [y.expect("what was copied", lambda e: e.get("ev") == "clip" and (e.get("text") == command.get("text") if "text" in command else e.get("kind") == "image"), timeout=60)
                for command in commands]

    try:
        pair_qr(x, y)
        text = lambda name: {"cmd": "send_text", "text": f"{name} {tag()}"}
        x.extra = ["--live-retry", "50"]
        x.restart()
        x.expect("Y again", lambda e: e.get("ev") == "peer_up" and e.get("id") == y.id, timeout=60)
        first, last = copied_while_away(text("first"), text("last"))
        assert (last["live"], last["apply"]) == (True, True), last
        assert (first["live"], first["apply"]) == (False, False), first
        _, image = copied_while_away(text("before"), {"cmd": "send_image", "path": path, "mime": "image/png"})
        assert (image["live"], image["apply"]) == (True, True), image
        code, = copied_while_away({"cmd": "send_text", "text": "482915", "otp": True})
        assert not code["apply"], code
        x.extra = ["--live-retry", "2"]
        x.restart()
        x.expect("Y again", lambda e: e.get("ev") == "peer_up" and e.get("id") == y.id, timeout=60)
        old, = copied_while_away(text("old"), rest=2.5)
        assert (old["live"], old["apply"]) == (False, False), old
    finally:
        x.quit(); y.quit()

def scenario_clip_receipts(x_impl, x_cmd, y_impl, y_cmd, tmp):
    x = Peer(x_impl, x_cmd, f"{x_impl}-sender")
    y = Peer(y_impl, y_cmd, f"{y_impl}-protected", state=tempfile.mkdtemp(dir=tmp))
    z = Peer(y_impl, y_cmd, f"{y_impl}-import", state=tempfile.mkdtemp(dir=tmp))
    try:
        before = "Copied before pairing"
        x.send(cmd="send_text", text=before)
        pair_qr(x, y, include_history=False)
        pair_code(x, z)
        z.expect("opt-in history", is_clip(text=before, live=False))
        x.send(cmd="send_text", text="Live after pairing")
        y.expect("new live clip", is_clip(text="Live after pairing", live=True))
        assert all(c.get("text") != before for c in history_ids(y)), "pairing history opt-out ignored"

        y.send(cmd="policy", peer=x.id, receive=False)
        y.expect("receive disabled", lambda e: e.get("ev") == "policy")
        x.send(cmd="send_text", text="Tried twice", peer=y.id, receipt=True)
        pending = next(c for c in history_ids(x) if c.get("text") == "Tried twice")
        cid = pending["id"]
        assert not pending.get("delivered"), pending

        y.mark()
        y.send(cmd="policy", peer=x.id, receive=True)
        y.expect("receive enabled", lambda e: e.get("ev") == "policy")
        x.send(cmd="retry_clip", id=cid)
        assert x.expect("retry queued", lambda e: e.get("ev") == "clip_retried")["ok"]
        y.expect("retry with original id", is_clip(cid=cid, text="Tried twice"))

        path = os.path.join(tmp, f"receipt-{x_impl}-{y_impl}.png")
        image = os.urandom(2_097_123)
        with open(path, "wb") as f:
            f.write(image)
        sha = hashlib.sha256(image).hexdigest()
        y.mark()
        y.send(cmd="policy", peer=x.id, images=False)
        y.expect("image receiving disabled", lambda e: e.get("ev") == "policy")
        x.send(cmd="send_image", path=path, mime="image/png", peer=y.id, receipt=True)
        image = next(c for c in history_ids(x) if c.get("sha") == sha)
        assert not image.get("delivered"), image
        # A later live text on the same session proves the rejected image was already processed.
        x.send(cmd="send_text", text="After rejected image", peer=y.id)
        y.expect("image was processed", is_clip(text="After rejected image"))
        y.mark()
        y.send(cmd="policy", peer=x.id, images=True)
        y.expect("image receiving enabled", lambda e: e.get("ev") == "policy")
        x.send(cmd="retry_clip", id=image["id"])
        assert x.expect("image retry queued", lambda e: e.get("ev") == "clip_retried")["ok"]
        received_image = y.expect("fully received image", lambda e: e.get("ev") == "clip" and e.get("sha") == sha)
        image_id = received_image["id"]

        def wait_delivered(ids):
            deadline = time.monotonic() + 10
            while time.monotonic() < deadline:
                delivered = {c["id"] for c in history_ids(x) if c.get("delivered")}
                if ids <= delivered:
                    return
                time.sleep(0.05)
            raise AssertionError(f"missing delivery confirmations: {ids - delivered}")

        wait_delivered({cid, image_id})
        assert {cid, image_id}.isdisjoint(c["id"] for c in history_ids(z)), "targeted send reached another member"

        x.mark()
        y.quit()
        x.expect("receiver offline", lambda e: e.get("ev") == "peer_down" and e.get("id") == y.id)
        x.send(cmd="send_text", text="Copied after pairing while offline", peer=y.id, receipt=True)
        away = next(c["id"] for c in history_ids(x) if c.get("text") == "Copied after pairing while offline")
        y.restart()
        y.expect("catch-up after pairing", is_clip(cid=away, live=False))
        wait_delivered({away})
        x.restart()
        wait_delivered({cid, image_id, away})
        assert all(c.get("text") != before for c in history_ids(y)), "previous history leaked after restart"
    finally:
        x.quit(); y.quit(); z.quit()


def scenario_code(x_impl, x_cmd, y_impl, y_cmd, tmp):
    """X invites Y by numeric comparison: decline once, then accept; catch-up of earlier clip; rename gossip."""
    x = Peer(x_impl, x_cmd, f"{x_impl}-codehost"); y = Peer(y_impl, y_cmd, f"{y_impl}-codejoin")
    try:
        early = f"before pairing {random.randint(0, 1 << 30)}"
        x.send(cmd="send_text", text=early)
        pair_code(x, y, accept=False)
        pair_code(x, y, accept=True)
        y.expect("catch-up of earlier clip", is_clip(text=early, live=False), timeout=30)
        x.mark()
        y.send(cmd="rename", name=f"{y_impl} renamed")
        x.expect("rename gossip", lambda e: e.get("ev") == "members" and any(m.get("id") == y.id and m.get("name") == f"{y_impl} renamed" for m in e.get("members", [])))
    finally:
        x.quit(); y.quit()

def scenario_readd(impls, tmp):
    """A removes C; B is offline while C is re-added via A; A goes away; C must stay in the group when it meets B
    (B still holds C's old tombstone). Found by the Android worker; PROTOCOL §4.3 merges welcomes first."""
    (ia, ca), (ib, cb), (ic, cc) = impls
    a = Peer(ia, ca, f"{ia}-A"); b = Peer(ib, cb, f"{ib}-B"); c = Peer(ic, cc, f"{ic}-C")
    try:
        pair_qr(a, b)
        pair_qr(a, c)
        a.mark(); b.mark(); c.mark()
        a.send(cmd="remove", peer=c.id)
        c.expect("left after removal", lambda e: e.get("ev") == "left")
        b.expect("B stores C's tombstone", lambda e: e.get("ev") == "members" and any(m.get("id") == c.id and m.get("removed") for m in e.get("members", [])))
        b.quit()
        pair_qr(a, c)
        a.quit()
        b.restart()
        c.mark(); b.mark()
        c.send(cmd="connect", host="127.0.0.1", port=b.port)
        b.expect("B meets the re-added C", lambda e: e.get("ev") == "peer_up" and e.get("id") == c.id, timeout=20)
        try:
            ev = c.expect("no second removal", lambda e: e.get("ev") == "left", timeout=3)
            raise AssertionError("re-added device was removed again: " + json.dumps(ev))
        except AssertionError as err:
            if "re-added" in str(err):
                raise
        text = f"after re-add {random.randint(0, 1 << 30)}"
        c.send(cmd="send_text", text=text)
        b.expect("clip from the re-added device", is_clip(text=text), timeout=15)
    finally:
        a.quit(); b.quit(); c.quit()

def scenario_merge(impls, tmp, qr=False):
    """Merge two pairs, keeping both sides' pre-merge history private."""
    x, a, b, y = peers = [Peer(impl, cmd, name, state=tempfile.mkdtemp(dir=tmp))
                          for (impl, cmd), name in zip(impls, ("Windows", "A", "B", "Mac"))]

    try:
        pair_qr(x, a)
        pair_qr(y, b)
        left = deliver(x, a)
        right = deliver(y, b)
        pair_code(b, a, accept=False)
        assert members(a) == {x.id, a.id} and members(b) == {y.id, b.id}
        a.mark(); b.mark()
        if qr:
            b.send(cmd="ticket")
            uri = b.expect("merge ticket", lambda e: e["ev"] == "ticket")["uri"]
            a.send(cmd="pair_qr", uri=local_uri(uri), includeHistory=True)
        else:
            a.send(cmd="pair_code", host="127.0.0.1", port=b.port, includeHistory=False)
        prompt = b.expect("merge prompt", lambda e: e["ev"] == "pair_prompt", timeout=5)
        assert all(p.name in prompt["name"] for p in peers), prompt
        assert not prompt.get("waiting"), prompt
        sas = prompt["sas"]
        assert a.expect("matching codes", lambda e: e.get("ev") == "pair_sas")["sas"] == sas
        b.send(cmd="accept", peer=a.id)
        a.expect("local merge confirmation", lambda e: e.get("confirmOffer") and e["sas"] == sas, timeout=5)
        assert members(a) == {x.id, a.id} and members(b) == {y.id, b.id}
        amark, bmark = len(a.events), len(b.events)
        a.send(cmd="confirm_offer", sas=sas)
        b.expect("merge completed on B", lambda e: e["ev"] == "paired" and e["peer"] == a.id, timeout=10)
        wait_until("four members", lambda: all(members(p) == {q.id for q in peers} for p in peers), timeout=10)
        # The membership queries above advance each event cursor. Restore the
        # boundary after the initial sessions, before the merge.
        a.cursor = amark
        b.cursor = bmark
        a.expect("merged A-B", lambda e: e["ev"] == "peer_up" and e["id"] == b.id, timeout=16)
        b.expect("merged B-Y", lambda e: e["ev"] == "peer_up" and e["id"] == y.id, timeout=16)
        deliver(x, y)
        deliver(y, x)
        for p, private in ((a,right), (x,right), (b,left), (y,left)):
            assert private not in {item.get("text") for item in history_ids(p)}, "pre-merge content escaped"
        for p in peers: p.quit()
        for p in peers: p.restart()
        for p in peers: assert members(p) == {q.id for q in peers}
        x.send(cmd="connect", host="127.0.0.1", port=y.port)
        x.expect("outer peers reconnect directly", lambda e: e["ev"] == "peer_up" and e["id"] == y.id)
        deliver(x, y)
        deliver(y, x)
    finally:
        for p in peers: p.quit()


def members(p):
    return {m["id"] for m in query(p, "members", "members")["members"] if not m.get("removed")}

def deliver(src, dst):
    dst.mark()
    text = str(uuid.uuid4())
    src.send(cmd="send_text", text=text)
    dst.expect("delivery across the group", is_clip(text=text), timeout=20)
    return text

def go_offline(p, *others):
    for o in others: o.mark()
    p.quit()
    for o in others: o.expect(f"{p.name} offline", lambda e: e["ev"] == "peer_down" and e["id"] == p.id, timeout=15)

def approve(a, b, merge=True):
    """a starts by code, b accepts, a confirms: a's group stays. Returns b's prompt."""
    a.mark(); b.mark()
    a.send(cmd="pair_code", host="127.0.0.1", port=b.port, includeHistory=False)
    prompt = b.expect("prompt", lambda e: e["ev"] == "pair_prompt", timeout=8)
    b.send(cmd="accept", peer=a.id)
    confirm = a.expect("local confirmation", lambda e: e.get("confirmOffer"), timeout=8)
    assert confirm["sas"] == prompt["sas"] and bool(confirm.get("merge")) == merge, confirm
    a.send(cmd="confirm_offer", sas=confirm["sas"])
    a.expect("paired (initiator)", lambda e: e["ev"] == "paired" and e["peer"] == b.id, timeout=10)
    b.expect("paired (acceptor)", lambda e: e["ev"] == "paired" and e["peer"] == a.id, timeout=10)
    return prompt

def scenario_merge_away(impls, tmp):
    """PROTOCOL 5.3: a member of the moving group is off during the merge. It follows by itself when it comes back,
    also after the device that moved was restarted, whichever of the two can reach the other."""
    for dialer in ("late", "moved"):
        x, a, b, y = peers = [Peer(impl, cmd, name, state=tempfile.mkdtemp(dir=tmp), port=free_port())
                              for (impl, cmd), name in zip(impls, ("Windows", "A", "B", "Phone"))]
        everyone = {p.id for p in peers}
        try:
            pair_qr(x, a)
            pair_qr(y, b)
            left, right = deliver(x, a), deliver(y, b)
            go_offline(y, b)
            prompt = approve(a, b)
            assert all(p.name in prompt["name"] for p in peers), prompt
            assert prompt["waiting"] == ["Phone"], prompt
            wait_until("merged without the phone", lambda: all(members(p) == everyone for p in (x, a, b)), timeout=15)
            deliver(x, b)
            # Only one direction works afterwards: the other device's remembered port is dead.
            (b if dialer == "moved" else y).listen = free_port()
            b.restart()
            y.restart()
            wait_until("phone followed", lambda: members(y) == everyone, timeout=60)
            wait_until("phone connected", lambda: any(e["ev"] == "peer_up" and e["id"] == b.id for e in y.events), timeout=30)
            deliver(b, y)
            deliver(y, b)
            assert left not in {c.get("text") for c in history_ids(y)}, "pre-merge content escaped"
            assert right not in {c.get("text") for p in (a, x) for c in history_ids(p)}, "pre-merge content escaped"
            # The old key is gone once nobody waits for it, and everything survives another restart.
            for p in peers: p.restart()
            assert all(members(p) == everyone for p in peers)
        finally:
            for p in peers: p.quit()

def scenario_merge_known(impls, tmp):
    """PROTOCOL 5.3: old records do not stand in the way of a merge: a device removed earlier, and one that is still
    listed in a group it left, with either side starting."""
    for case in ("removed", "left", "left, old group starts"):
        x, a, b, y = peers = [Peer(impl, cmd, name, state=tempfile.mkdtemp(dir=tmp))
                              for (impl, cmd), name in zip(impls, ("Windows", "A", "B", "Mac"))]
        everyone = {p.id for p in peers}
        try:
            pair_qr(b, a)
            pair_qr(b, y)
            if case == "removed":
                a.mark()
                b.send(cmd="remove", peer=a.id)
                a.expect("left", lambda e: e["ev"] == "left", timeout=15)
                b.mark()
                y.send(cmd="connect", host="127.0.0.1", port=b.port)
                b.expect("Y back with the new key", lambda e: e["ev"] == "peer_up" and e["id"] == y.id, timeout=20)
            else:
                go_offline(b, a, y)
                y.quit()
                a.mark()
                a.send(cmd="leave")
                a.expect("left", lambda e: e["ev"] == "left", timeout=15)
                b.restart(); y.restart()
                y.send(cmd="connect", host="127.0.0.1", port=b.port)
                b.expect("Y connected again", lambda e: e["ev"] == "peer_up" and e["id"] == y.id, timeout=15)
                assert a.id in members(b), "B should not know yet that A left"
            pair_qr(x, a)
            first, second = (b, a) if case.endswith("starts") else (a, b)
            prompt = approve(first, second)
            names = prompt["name"].split(", ")
            assert sorted(names) == sorted(p.name for p in peers), prompt
            wait_until(f"four members ({case})", lambda: all(members(p) == everyone for p in peers), timeout=20)
            for p in peers: p.mark()
            for p in peers: p.restart()
            hub = first
            for p in peers:
                if p is hub: continue
                p.send(cmd="connect", host="127.0.0.1", port=hub.port)
                p.expect("connected", lambda e: e["ev"] == "peer_up" and e["id"] == hub.id, timeout=20)
            deliver(x, y)
            deliver(y, x)
            assert all(members(p) == everyone for p in peers), "an old record removed somebody"
            assert not any(e["ev"] == "left" for p in peers for e in p.events)
        finally:
            for p in peers: p.quit()

def scenario_merge_removed(impls, tmp):
    """PROTOCOL 5.3: the key of the group that was left stops working as soon as somebody who knows it is removed."""
    a, b, y, z = peers = [Peer(impl, cmd, name, state=tempfile.mkdtemp(dir=tmp))
                          for (impl, cmd), name in zip(impls, ("A", "B", "Removed", "Late"))]
    try:
        x = Peer(*impls[0], "Windows", state=tempfile.mkdtemp(dir=tmp)); peers.append(x)
        pair_qr(x, a)
        pair_qr(b, y)
        pair_qr(b, z)
        go_offline(z, b)
        go_offline(y, b)
        # Somebody who kept the old group's key.
        copy = tempfile.mkdtemp(dir=tmp); shutil.copytree(y.state, copy, dirs_exist_ok=True)
        prompt = approve(a, b)
        assert sorted(prompt["waiting"]) == ["Late", "Removed"], prompt
        wait_until("merged", lambda: members(b) == {p.id for p in peers}, timeout=15)
        b.send(cmd="remove", peer=y.id)
        wait_until("removed", lambda: y.id not in members(b), timeout=10)
        since = len(b.events)
        old = Peer(y.impl, y.cmd, "Removed", state=copy); peers.append(old)
        before = members(old)
        for attempt in range(3):
            old.send(cmd="connect", host="127.0.0.1", port=b.port)
            time.sleep(1)
        assert members(old) == before and x.id not in before, "a removed device was handed the group"
        assert not any(e["ev"] == "peer_up" and e["id"] == old.id for e in b.events[since:]), "a removed device connected"
    finally:
        for p in peers: p.quit()

def scenario_rejoin(impls, tmp):
    """PROTOCOL 5.3: the device with the current key starts pairing with a member that missed the rotation. The group
    keeps the current key, and the device that was removed stays removed."""
    a, b, c = peers = [Peer(impl, cmd, name, state=tempfile.mkdtemp(dir=tmp))
                       for (impl, cmd), name in zip(impls, ("A", "Behind", "Removed"))]
    try:
        pair_qr(a, b)
        pair_qr(a, c)
        wait_until("three members", lambda: all(len(members(p)) == 3 for p in peers), timeout=15)
        go_offline(b, a)
        a.send(cmd="remove", peer=c.id)
        c.expect("left", lambda e: e["ev"] == "left", timeout=15)
        time.sleep(0.2)
        b.restart()
        approve(a, b, merge=False)
        a.expect("connected", lambda e: e["ev"] == "peer_up" and e["id"] == b.id, timeout=15)
        for p in (a, b):
            wait_until("removed device stays out", lambda: members(p) == {a.id, b.id}, timeout=10)
        deliver(a, b)
        deliver(b, a)
    finally:
        for p in peers: p.quit()


def scenario_add_device(impls, tmp):
    """A and B are paired. B initiates adding C without moving into C's group."""
    a, b, c = peers = [Peer(impl, cmd, name, state=tempfile.mkdtemp(dir=tmp))
                       for (impl, cmd), name in zip(impls, ("Mac", "Windows", "Phone"))]

    def members(peer):
        return {m["id"] for m in query(peer, "members", "members")["members"] if not m.get("removed")}

    def deliver(src, dst):
        dst.mark()
        text = str(uuid.uuid4())
        src.send(cmd="send_text", text=text)
        dst.expect("live delivery", is_clip(text=text, live=True), timeout=10)
        return text

    try:
        pair_qr(a, b, include_history=False)
        gid = b.expect("group", lambda e: e.get("ev") == "paired")["group"]
        old = deliver(a, b)
        # A scanned link from a new peer must not move an existing member or consume the ticket.
        c.send(cmd="ticket")
        uri = c.expect("ticket", lambda e: e.get("ev") == "ticket")["uri"]
        b.mark()
        b.send(cmd="pair_qr", uri=local_uri(uri))
        b.expect("keep group", lambda e: e.get("ev") == "pair_failed" and e["reason"] == "invite_here", timeout=5)
        assert members(b) == {a.id, b.id} and members(c) == {c.id}
        pair_code(c, b, accept=False)
        deliver(b, a)
        mark = len(b.events)
        c.mark()
        b.send(cmd="pair_code", host="127.0.0.1", port=c.port, includeHistory=True)
        prompt = c.expect("incoming offer", lambda e: e.get("ev") == "pair_prompt")
        sas = prompt["sas"]
        c.send(cmd="accept", peer=b.id)
        b.expect("local confirmation", lambda e: e.get("confirmOffer") and e["sas"] == sas, timeout=5)
        b.send(cmd="confirm_offer", sas="invalid")
        assert members(b) == {a.id, b.id} and members(c) == {c.id}
        b.send(cmd="confirm_offer", sas=sas)
        for p in (b, c):
            assert p.expect("group unchanged", lambda e: e.get("ev") == "paired", timeout=6)["group"] == gid
        b.expect("B connected to C", lambda e: e.get("ev") == "peer_up" and e["id"] == c.id, timeout=12)
        wait_until("membership converges", lambda: all(members(p) == {a.id, b.id, c.id} for p in peers), timeout=8)
        for src, dst in ((a, b), (b, a), (c, a), (a, c)):
            deliver(src, dst)
        assert old not in {x.get("text") for x in history_ids(c)}
        assert not any(e["ev"] == "peer_down" and e["id"] == a.id for e in b.events[mark:])
        b.restart()
        assert members(b) == {a.id, b.id, c.id}
        for p in (a, c):
            b.send(cmd="connect", host="127.0.0.1", port=p.port)
            b.expect("reconnected", lambda e: e.get("ev") == "peer_up" and e["id"] == p.id, timeout=12)
        deliver(a, c)
    finally:
        for p in peers: p.quit()


def scenario_mesh(impls, tmp):
    """A (impl0) <-QR- B (impl1) <-code- C (impl2). A and C have no direct link: clips must be forwarded by B."""
    (ia, ca), (ib, cb), (ic, cc) = impls
    a = Peer(ia, ca, f"{ia}-A"); b = Peer(ib, cb, f"{ib}-B"); c = Peer(ic, cc, f"{ic}-C")
    try:
        pair_qr(a, b)
        pair_code(b, c)
        a.expect("A learns C via gossip", lambda e: e.get("ev") == "members" and any(m.get("id") == c.id for m in e.get("members", [])), timeout=30)
        for src, dst in ((a, c), (c, a)):
            dst.mark()
            text = f"mesh {src.impl}->{dst.impl} {random.randint(0, 1 << 30)}"
            src.send(cmd="send_text", text=text)
            ev = dst.expect("forwarded clip", is_clip(text=text), timeout=30)
            assert ev.get("src") == src.id, ev
        # a verification code keeps its mark on the way through B (PROTOCOL.md §6.7)
        b.mark(); c.mark()
        code = str(random.randint(100000, 999999))
        a.send(cmd="send_text", text=code, otp=True)
        assert c.expect("forwarded code", is_clip(text=code), timeout=30).get("otp") is True, "C lost the otp mark"
        assert b.expect("code at B", is_clip(text=code)).get("otp") is True, "B lost the otp mark"
        # deletion from C reaches A through B
        cid = history_ids(a)[0]["id"]
        a.mark()
        c.send(cmd="delete", id=cid)
        a.expect("forwarded delete", lambda e: e.get("ev") == "deleted" and e.get("id") == cid, timeout=30)
    finally:
        a.quit(); b.quit(); c.quit()

def scenario_remote(x_impl, x_cmd, y_impl, y_cmd, tmp):
    """PROTOCOL §10: X and Y pair on the LAN with remote connection off, then restart with it on and new ports.
    Their remembered LAN endpoints are dead and hold no tailnet address, so they can only meet through tailnet
    discovery and the bridge; the session must be remote and carry clips both ways."""
    x = Peer(x_impl, x_cmd, f"{x_impl}-home"); y = Peer(y_impl, y_cmd, f"{y_impl}-away")
    try:
        pair_qr(x, y)
        x.restart(tailnet=True); y.restart(tailnet=True)
        for p in (x, y):
            st = p.expect("tailnet running", lambda e: e.get("ev") == "tailnet" and e.get("state") == "running", timeout=60)
            assert st.get("ip", "").startswith("100."), st
        for a, b in ((x, y), (y, x)):
            up = a.expect("remote peer_up", lambda e: e.get("ev") == "peer_up" and e.get("id") == b.id, timeout=60)
            assert up.get("route") == "remote", f"{a.name} reached {b.name} via {up.get('route')}"
        for a, b in ((x, y), (y, x)):
            b.mark()
            text = f"remote {a.impl}->{b.impl} 원격 {random.randint(0, 1 << 30)}"
            a.send(cmd="send_text", text=text)
            ev = b.expect("live text over the tailnet", is_clip(text=text), timeout=30)
            assert ev.get("live") is True and ev.get("src") == a.id, ev
    finally:
        x.quit(); y.quit()

def transfer_events(peer, cid):
    """Transfer events for one clip since the last mark, in arrival order."""
    with peer.cond:
        return [e for e in peer.events[peer.cursor:] if e.get("ev") == "transfer" and e.get("id") == cid]

def check_progress(events, size):
    """receiving events: total = size, received starts at 0, never goes back, ends at size; nothing failed."""
    rec = [e for e in events if e.get("state") == "receiving"]
    assert rec, f"no receiving events: {events}"
    assert all(e.get("total") == size for e in rec), f"total != {size}: {rec}"
    got = [e.get("received") for e in rec]
    assert got[0] == 0 and got == sorted(got) and got[-1] == size, f"progress {got}"
    assert not any(e.get("state") == "failed" for e in events), f"failed: {events}"

def scenario_transfer(x_impl, x_cmd, y_impl, y_cmd, tmp):
    """PROTOCOL §6.6: announced image (preparing -> receiving progress -> clip), image without a notice, cancel,
    sender gone mid-announcement; catch-up images report no progress."""
    x = Peer(x_impl, x_cmd, f"{x_impl}-sender"); y = Peer(y_impl, y_cmd, f"{y_impl}-receiver")
    try:
        pair_qr(x, y)
        img = os.urandom(3 * 1_048_576 + 524_288 + 77)  # 4 chunks
        path = os.path.join(tmp, f"xfer-{x_impl}-{y_impl}.png"); open(path, "wb").write(img)
        sha = hashlib.sha256(img).hexdigest()
        # 1. announced, then sent with the announced id
        y.mark(); x.mark()
        x.send(cmd="announce_image")
        cid = x.expect("announced", lambda e: e.get("ev") == "announced")["id"]
        prep = y.expect("preparing", lambda e: e.get("ev") == "transfer" and e.get("id") == cid)
        assert prep.get("state") == "preparing" and prep.get("from") == x.id and prep.get("total") == 0, prep
        x.send(cmd="send_image", path=path, mime="image/png", id=cid)
        clip = y.expect("announced image", is_clip(cid=cid), timeout=30)
        assert clip.get("sha") == sha and clip.get("live") is True and clip.get("src") == x.id, clip
        events = transfer_events(y, cid)
        assert events[0].get("state") == "preparing", events
        check_progress(events, len(img))
        # 2. no notice (older senders, or a clip message that came first): progress starts at the clip message
        y.mark()
        img2 = os.urandom(2 * 1_048_576 + 5); path2 = path + ".2"; open(path2, "wb").write(img2)
        x.send(cmd="send_image", path=path2, mime="image/png")
        clip2 = y.expect("image without notice", lambda e: e.get("ev") == "clip" and e.get("sha") == hashlib.sha256(img2).hexdigest(), timeout=30)
        check_progress(transfer_events(y, clip2["id"]), len(img2))
        # 3. cancelled announcement
        y.mark(); x.mark()
        x.send(cmd="announce_image")
        gone = x.expect("announced", lambda e: e.get("ev") == "announced")["id"]
        y.expect("preparing", lambda e: e.get("ev") == "transfer" and e.get("id") == gone and e.get("state") == "preparing")
        x.send(cmd="cancel_image", id=gone)
        end = y.expect("cancelled", lambda e: e.get("ev") == "transfer" and e.get("id") == gone and e.get("state") == "failed")
        assert end.get("reason") == "cancelled", end
        # 4. catch-up images carry no progress
        y.quit()
        img3 = os.urandom(1_048_576 + 9); path3 = path + ".3"; open(path3, "wb").write(img3)
        x.send(cmd="send_image", path=path3, mime="image/png")
        y.restart()
        late = y.expect("catch-up image", lambda e: e.get("ev") == "clip" and e.get("sha") == hashlib.sha256(img3).hexdigest(), timeout=60)
        assert late.get("live") is False and not transfer_events(y, late["id"]), late
        # 5. the sender goes away while the receiver waits for the image
        x.expect("peer back", lambda e: e.get("ev") == "peer_up" and e.get("id") == y.id, timeout=60)
        y.mark(); x.mark()
        x.send(cmd="announce_image")
        lost = x.expect("announced", lambda e: e.get("ev") == "announced")["id"]
        y.expect("preparing", lambda e: e.get("ev") == "transfer" and e.get("id") == lost and e.get("state") == "preparing")
        x.quit()
        end = y.expect("disconnected", lambda e: e.get("ev") == "transfer" and e.get("id") == lost and e.get("state") == "failed", timeout=30)
        assert end.get("reason") == "disconnected", end
    finally:
        x.quit(); y.quit()

def scenario_files(x_impl, x_cmd, y_impl, y_cmd, tmp):
    """Pending file offers survive a restart, honor the recipient, resume and confirm verified storage."""
    with tempfile.TemporaryDirectory(dir=tmp, prefix="files-") as root:
        if x_impl == "swift":
            x_cmd += " --pace 6291456"
        x = Peer(x_impl, x_cmd, "files sender", state=os.path.join(root, "sender"))
        y = Peer(y_impl, y_cmd, "files recipient", state=os.path.join(root, "recipient"))
        z = Peer(y_impl, y_cmd, "files untargeted", state=os.path.join(root, "untargeted"))

        def list_files(p):
            p.mark()
            p.send(cmd="list_files")
            return p.expect("file journal", lambda e: e.get("ev") == "files", timeout=5)["files"]

        def wait_file(p, cid, check, description):
            limit = time.monotonic() + 25
            while time.monotonic() < limit:
                for item in list_files(p):
                    if item["id"] == cid and check(item):
                        return item
                time.sleep(0.02)
            raise AssertionError(f"{p.name}: {description} for {cid} not observed")

        def offer(path):
            x.mark()
            x.send(cmd="send_file", path=path, peer=y.id)
            return x.expect("file queued", lambda e: e.get("ev") == "file_queued", timeout=15)["id"]

        def check_received(path, cid):
            wait_file(x, cid, lambda f: f["status"] == "completed", "receiver-confirmed completion")
            y.mark()
            y.send(cmd="received_file", id=cid)
            received = y.expect("received path", lambda e: e.get("ev") == "file_path" and e["id"] == cid)["path"]
            with open(received, "rb") as result, open(path, "rb") as source:
                assert hashlib.file_digest(result, "sha256").digest() == hashlib.file_digest(source, "sha256").digest()

        try:
            pair_qr(x, y)
            pair_qr(x, z)
            z.mark()
            y.mark()
            selected_text = "file test - selected recipient only"
            x.send(cmd="send_text", text=selected_text, peer=y.id)
            y.expect("targeted text", is_clip(text=selected_text, live=True))
            assert all(item.get("text") != selected_text for item in history_ids(z))

            data = os.path.join(root, "Quarterly archive.zip")
            with open(data, "wb") as file:
                for _ in range(30):
                    file.write(os.urandom(1_048_576))
            # 31,457,280 bytes exceeds the 30,000,000-byte approval threshold.
            y.quit()
            x.expect("receiver offline", lambda e: e.get("ev") == "peer_down" and e.get("id") == y.id)
            cid = offer(data)
            offline_image = os.path.join(root, "offline-image.png")
            with open(offline_image, "wb") as file:
                file.truncate(24 * 1_048_576)
            image_id = str(uuid.uuid4())
            x.send(cmd="send_image", path=offline_image, id=image_id, peer=y.id)
            assert any(c["id"] == image_id for c in history_ids(x))
            wait_file(x, cid, lambda f: f["status"] == "waiting", "offline queue")
            x.restart()
            y.restart()
            y.send(cmd="connect", host="127.0.0.1", port=x.port)
            offered = wait_file(y, cid, lambda f: f["status"] == "offered", "approval request")
            assert offered["bytes"] == 0 and offered["name"] == os.path.basename(data)
            assert not any(os.path.exists(os.path.join(y.state, "transfers", cid + suffix))
                           for suffix in (".data", ".sealed"))
            assert all(f["id"] != cid for f in list_files(z))
            y.cursor = 0
            y.expect("targeted 24 MiB offline image caught up", is_clip(cid=image_id, live=False), timeout=25)
            assert all(c["id"] != image_id for c in history_ids(z))

            y.mark()
            y.send(cmd="accept_file", id=cid)
            assert y.expect("accepted", lambda e: e.get("ev") == "file_answered" and e["id"] == cid)["accepted"]
            if x_impl == "swift":
                active = wait_file(y, cid, lambda f: f["status"] == "active" and f["bytes"] > 0, "partial progress")
                y.quit()
                partial = os.path.join(y.state, "transfers", cid + ".sealed")
                assert active["bytes"] <= os.path.getsize(partial) < offered["size"]
                y.restart()
            check_received(data, cid)

            declined_id = offer(data)
            wait_file(y, declined_id, lambda f: f["status"] == "offered", "second approval request")
            y.send(cmd="cancel_file", id=declined_id)
            wait_file(x, declined_id, lambda f: f["status"] == "declined", "decline on sender")

            small = os.path.join(root, "exactly 30 MB.pdf")
            with open(small, "wb") as file:
                file.truncate(30_000_000)
            small_id = offer(small)
            check_received(small, small_id)
            assert all(f["id"] != small_id for f in list_files(z))
        finally:
            x.quit()
            y.quit()
            z.quit()

def scenario_file_recovery(x_impl, x_cmd, y_impl, y_cmd, tmp):
    """Resume with the same session, then preserve, migrate, export and remove an old group's received file."""
    with tempfile.TemporaryDirectory(dir=tmp, prefix="file-recovery-") as root:
        x = Peer(x_impl, x_cmd + " --pace 4194304", "policy sender", state=os.path.join(root, "sender"))
        y = Peer(y_impl, y_cmd, "policy recipient", state=os.path.join(root, "recipient"))
        z = None

        def query(node, command, event, **args):
            node.mark()
            node.send(cmd=command, **args)
            return node.expect(event, lambda e: e.get("ev") == event, timeout=5)

        def wait_item(peer, cid, condition):
            until = time.monotonic() + 30
            while time.monotonic() < until:
                for item in query(peer, "list_files", "files")["files"]:
                    if item["id"] == cid and condition(item):
                        return item
                time.sleep(0.04)
            raise AssertionError(f"{peer.name}: condition not reached for {cid}")

        def export():
            return query(y, "received_file", "file_path", id=cid)["path"]

        try:
            pair_qr(x, y)
            source = os.path.join(root, "Private archive.bin")
            marker = b"Nearclip on-device encryption test marker" * 8
            with open(source, "wb") as file:
                file.write(marker)
                file.truncate(32 * 1_048_576 + 17)
            cid = query(x, "send_file", "file_queued", peer=y.id, path=source)["id"]
            wait_item(y, cid, lambda f: f["status"] == "offered")
            assert query(y, "accept_file", "file_answered", id=cid)["accepted"]
            wait_item(y, cid, lambda f: 0 < f["bytes"] < f["size"])
            with y.cond:
                session_event = len(y.events)
            query(y, "policy", "policy", peer=x.id, receive=False)
            parked = wait_item(y, cid, lambda f: f["wait"] == "policy")
            wait_item(x, cid, lambda f: f["wait"] == "peer_policy")
            query(y, "policy", "policy", peer=x.id, receive=True)
            wait_item(y, cid, lambda f: f["bytes"] > parked["bytes"])
            query(x, "policy", "policy", peer=y.id, send=False)
            parked = wait_item(y, cid, lambda f: f["wait"] == "peer_policy")
            query(y, "policy", "policy", peer=x.id, receive=False)
            # The receiver observes the sender's fresh offer while its own permission remains off.
            query(x, "policy", "policy", peer=y.id, send=True)
            query(y, "policy", "policy", peer=x.id, receive=True)
            wait_item(y, cid, lambda f: f["bytes"] > parked["bytes"])
            wait_item(x, cid, lambda f: f["status"] == "completed")
            with y.cond:
                assert all(e["ev"] != "peer_down" for e in y.events[session_event:]), "reconnected when restoring policy"
            stage = os.path.join(y.state, "transfers", cid)
            with open(stage + ".sealed", "rb") as file:
                assert file.read(len(marker)) != marker
            assert not os.path.exists(stage + ".data")
            y.send(cmd="hide_file", id=cid)
            wait_item(y, cid, lambda f: f["hidden"] and f["inLibrary"])
            z = Peer(x_impl, x_cmd, "new group", state=os.path.join(root, "new-group"))
            y.send(cmd="leave")
            y.expect("leave current group", lambda e: e.get("ev") == "left")
            pair_qr(z, y)
            wait_item(y, cid, lambda f: f["hidden"] and f["inLibrary"])
            y.quit()
            # Emulate the previous on-disk format while preserving the original journal.
            os.remove(stage + ".sealed")
            shutil.copyfile(source, stage + ".data")
            y.restart()
            result = export()
            assert result, "could not export after migrating an older stored file"
            with open(result, "rb") as migrated, open(source, "rb") as original:
                assert hashlib.file_digest(migrated, "sha256").digest() == hashlib.file_digest(original, "sha256").digest()
            sealed = stage + ".sealed"
            assert not os.path.exists(stage + ".data") and os.path.isfile(sealed)
            with open(sealed, "r+b") as file:
                file.seek(-1, os.SEEK_END)
                byte = file.read(1)
                file.seek(-1, os.SEEK_END)
                file.write(bytes([byte[0] ^ 1]))
            assert not export(), "a damaged authentication tag was accepted"
            y.send(cmd="delete_file", id=cid)
            assert not export(), "deleted file could still be exported"
            assert not os.path.exists(stage + ".sealed")
        finally:
            x.quit()
            y.quit()
            if z: z.quit()

# ---- PROTOCOL.md section 12 (1.4) ----

def wait_until(what, check, timeout=20, step=0.1):
    deadline = time.monotonic() + timeout
    last = None
    while time.monotonic() < deadline:
        last = check()
        if last:
            return last
        time.sleep(step)
    raise AssertionError(f"timed out waiting for {what} (last: {last!r})")

def history_by_text(peer):
    return {c.get("text"): c for c in history_ids(peer) if c.get("kind") == "text"}

def query(node, command, event, timeout=10, **args):
    node.mark()
    node.send(cmd=command, **args)
    return node.expect(event, lambda e: e.get("ev") == event, timeout=timeout)

def tag():
    return random.randint(0, 1 << 30)

def b64u(data):
    return base64.urlsafe_b64encode(data).decode().rstrip("=")

def entry_with(peer, text, field):
    entry = history_by_text(peer).get(text)
    return entry if entry and entry.get(field) else None

def scenario_clear(x_impl, x_cmd, y_impl, y_cmd, tmp):
    """12.2: X clears history while Y holds a clip X never had. After they meet again the clip is gone on both, the
    pinned clip stays, X never asks for Y's old clip, and a clip copied after the clear still syncs."""
    x = Peer(x_impl, x_cmd, f"{x_impl}-clearer", state=tempfile.mkdtemp(dir=tmp))
    y = Peer(y_impl, y_cmd, f"{y_impl}-holder", state=tempfile.mkdtemp(dir=tmp))
    try:
        pair_qr(x, y)
        keep, shared = f"pinned {tag()}", f"shared {tag()}"
        for text in (keep, shared):
            y.mark()
            x.send(cmd="send_text", text=text)
            y.expect("synced clip", is_clip(text=text))
        keep_id = history_by_text(x)[keep]["id"]
        x.send(cmd="pin", id=keep_id, pinned=True)
        wait_until("pin on Y", lambda: entry_with(y, keep, "pinned"))
        y.mark()
        x.quit()
        y.expect("X offline", lambda e: e.get("ev") == "peer_down" and e.get("id") == x.id, timeout=30)
        only_y = f"only on {y_impl} {tag()}"
        y.send(cmd="send_text", text=only_y)
        wait_until("Y stores its own clip", lambda: only_y in history_by_text(y))
        y.quit()
        x.restart()
        x.send(cmd="clear")
        wait_until("X keeps only the pinned clip", lambda: set(history_by_text(x)) == {keep})
        y.restart()
        x.mark()
        y.send(cmd="connect", host="127.0.0.1", port=x.port)
        x.expect("Y back", lambda e: e.get("ev") == "peer_up" and e.get("id") == y.id, timeout=30)
        wait_until("Y applies the clear", lambda: set(history_by_text(y)) == {keep})
        assert history_by_text(y)[keep].get("pinned"), "the pinned clip lost its pin on Y"
        time.sleep(1.5)
        assert set(history_by_text(x)) == {keep}, f"X took cleared clips back: {sorted(history_by_text(x))}"
        after = f"after clear {tag()}"
        x.mark()
        y.send(cmd="send_text", text=after)
        x.expect("clip after the clear", is_clip(text=after, live=True))
    finally:
        x.quit(); y.quit()

def scenario_clear_pins(x_impl, x_cmd, y_impl, y_cmd, tmp):
    """12.2 with 12.4: Y pins a clip while X is offline, then X clears its history before they meet again. X's clear
    must not delete the clip Y pinned (its tombstone stays out of X's inventory for Y), while it still removes Y's
    unpinned clips, and deleting a pinned clip on purpose still removes it on the other device."""
    x = Peer(x_impl, x_cmd, f"{x_impl}-clearer", state=tempfile.mkdtemp(dir=tmp))
    y = Peer(y_impl, y_cmd, f"{y_impl}-pinner", state=tempfile.mkdtemp(dir=tmp))
    try:
        pair_qr(x, y)
        keep, drop = f"pinned offline {tag()}", f"cleared {tag()}"
        for text in (keep, drop):
            y.mark()
            x.send(cmd="send_text", text=text)
            y.expect("synced clip", is_clip(text=text))
        keep_id = history_by_text(y)[keep]["id"]
        y.mark()
        x.quit()
        y.expect("X offline", lambda e: e.get("ev") == "peer_down" and e.get("id") == x.id, timeout=30)
        y.send(cmd="pin", id=keep_id, pinned=True)
        wait_until("pinned on Y", lambda: entry_with(y, keep, "pinned"))
        y.quit()
        x.restart()
        x.send(cmd="clear")
        wait_until("X cleared both clips", lambda: not ({keep, drop} & set(history_by_text(x))))
        y.restart()
        x.mark()
        y.send(cmd="connect", host="127.0.0.1", port=x.port)
        x.expect("Y back", lambda e: e.get("ev") == "peer_up" and e.get("id") == y.id, timeout=30)
        wait_until("Y applies the clear", lambda: drop not in history_by_text(y))
        time.sleep(1.5)
        held = history_by_text(y)
        assert keep in held, f"X's clear deleted the clip Y pinned: {sorted(held)}"
        assert held[keep].get("pinned"), "the clip Y pinned lost its pin"
        deliberate = f"pinned then deleted {tag()}"
        y.mark()
        x.send(cmd="send_text", text=deliberate)
        y.expect("clip", is_clip(text=deliberate))
        did = history_by_text(x)[deliberate]["id"]
        x.send(cmd="pin", id=did, pinned=True)
        wait_until("pinned on Y", lambda: entry_with(y, deliberate, "pinned"))
        x.send(cmd="delete", id=did)
        wait_until("a deliberate delete removes the pinned clip on Y", lambda: deliberate not in history_by_text(y))
    finally:
        x.quit(); y.quit()

def scenario_pins(x_impl, x_cmd, y_impl, y_cmd, tmp):
    """12.4: pins sync live and through catch-up; snippets arrive pinned and are not applied; codes are never pinned."""
    x = Peer(x_impl, x_cmd, f"{x_impl}-pins", state=tempfile.mkdtemp(dir=tmp))
    y = Peer(y_impl, y_cmd, f"{y_impl}-pins", state=tempfile.mkdtemp(dir=tmp))
    try:
        pair_qr(x, y)
        text = f"pin me {tag()}"
        y.mark()
        x.send(cmd="send_text", text=text)
        y.expect("clip", is_clip(text=text))
        cid = history_by_text(x)[text]["id"]
        x.send(cmd="pin", id=cid, pinned=True)
        wait_until("pinned on Y", lambda: entry_with(y, text, "pinned"))
        y.send(cmd="pin", id=cid, pinned=False)
        wait_until("unpinned on X", lambda: text in history_by_text(x) and not history_by_text(x)[text].get("pinned"))
        x.mark()
        y.quit()
        x.expect("Y offline", lambda e: e.get("ev") == "peer_down" and e.get("id") == y.id, timeout=30)
        x.send(cmd="pin", id=cid, pinned=True)
        wait_until("pinned on X", lambda: entry_with(x, text, "pinned"))
        y.restart()
        y.send(cmd="connect", host="127.0.0.1", port=x.port)
        wait_until("pin change caught up", lambda: entry_with(y, text, "pinned"), timeout=30)
        snippet = f"Snippet {tag()} · 서울특별시 중구 세종대로 110"
        y.mark()
        sid = query(x, "snippet", "snippet", text=snippet)["id"]
        ev = y.expect("snippet", is_clip(cid=sid, text=snippet))
        assert ev.get("live") is False and ev.get("snippet") is True, ev
        entry = wait_until("snippet pinned on Y", lambda: entry_with(y, snippet, "pinned"))
        assert entry.get("snippet") is True, entry
        code = str(random.randint(100000, 999999))
        y.mark()
        x.send(cmd="send_text", text=code, otp=True)
        y.expect("code", is_clip(text=code))
        x.send(cmd="pin", id=history_by_text(x)[code]["id"], pinned=True)
        time.sleep(1.0)
        assert not history_by_text(x)[code].get("pinned"), "a verification code was pinned"
        assert not history_by_text(y)[code].get("pinned"), "a verification code pin was synced"
    finally:
        x.quit(); y.quit()

def scenario_refused(x_impl, x_cmd, y_impl, y_cmd, tmp):
    """12.3: a recipient that blocks the sender answers with a refusal; a retry after unblocking is delivered."""
    x = Peer(x_impl, x_cmd, f"{x_impl}-sender", state=tempfile.mkdtemp(dir=tmp))
    y = Peer(y_impl, y_cmd, f"{y_impl}-blocker", state=tempfile.mkdtemp(dir=tmp))
    try:
        pair_qr(x, y)
        query(y, "policy", "policy", peer=x.id, receive=False)
        text = f"refuse me {tag()}"
        x.send(cmd="send_text", text=text, peer=y.id, receipt=True)
        item = wait_until("refusal", lambda: entry_with(x, text, "refused"))
        assert item["refused"] == "policy" and not item.get("delivered"), item
        query(y, "policy", "policy", peer=x.id, receive=True)
        y.mark()
        assert query(x, "retry_clip", "clip_retried", id=item["id"])["ok"]
        y.expect("retried clip", is_clip(cid=item["id"], text=text))
        done = wait_until("delivery", lambda: entry_with(x, text, "delivered"))
        assert not done.get("refused"), done
        query(y, "policy", "policy", peer=x.id, images=False)
        path = os.path.join(tmp, f"refused-{x_impl}-{y_impl}.png")
        data = os.urandom(300_000)
        with open(path, "wb") as f:
            f.write(data)
        sha = hashlib.sha256(data).hexdigest()
        x.send(cmd="send_image", path=path, mime="image/png", peer=y.id, receipt=True)
        image = wait_until("image refusal", lambda: next((c for c in history_ids(x) if c.get("sha") == sha and c.get("refused")), None))
        assert image["refused"] == "policy", image
    finally:
        x.quit(); y.quit()

def scenario_rich(x_impl, x_cmd, y_impl, y_cmd, tmp):
    """12.5: html and rtf travel with the plain text; an oversized format is dropped while the text still syncs."""
    x = Peer(x_impl, x_cmd, f"{x_impl}-rich", state=tempfile.mkdtemp(dir=tmp))
    y = Peer(y_impl, y_cmd, f"{y_impl}-rich", state=tempfile.mkdtemp(dir=tmp))
    try:
        pair_qr(x, y)
        text = f"Bold and link {tag()} 한글"
        html = f'<p><b>Bold</b> and <a href="https://ivlis.kr">link</a> · {text}</p>'
        rtf = b64u(b"{\\rtf1\\ansi {\\b Bold} and link}")
        y.mark()
        x.send(cmd="send_text", text=text, html=html, rtf=rtf)
        ev = y.expect("formatted clip", is_clip(text=text))
        assert ev.get("html") == html and ev.get("rtf") == rtf, ev
        entry = history_by_text(y)[text]
        assert entry.get("html") == html and entry.get("rtf") == rtf, entry
        big = f"big format {tag()}"
        y.mark()
        x.send(cmd="send_text", text=big, html="<p>" + "x" * (2 * 1024 * 1024 + 10) + "</p>")
        ev = y.expect("plain text despite an oversized format", is_clip(text=big), timeout=30)
        assert not ev.get("html"), "the oversized html was not dropped"
    finally:
        x.quit(); y.quit()

def scenario_sensitive(x_impl, x_cmd, y_impl, y_cmd, tmp):
    """12.6: every CLI agrees with spec/sensitive-vectors.json; the origin's mark travels; marked clips are not pinned."""
    with open(os.path.join(ROOT, "spec/sensitive-vectors.json"), encoding="utf-8") as f:
        vectors = json.load(f)["cases"]
    x = Peer(x_impl, x_cmd, f"{x_impl}-sensitive", state=tempfile.mkdtemp(dir=tmp))
    y = Peer(y_impl, y_cmd, f"{y_impl}-sensitive", state=tempfile.mkdtemp(dir=tmp))
    try:
        for case in vectors:
            got = query(x, "detect", "detected", text=case["text"]).get("kind")
            assert got == case["kind"], f"{x_impl} detect({case['name']}) = {got!r}, expected {case['kind']!r}"
        pair_qr(x, y)
        card = "4242 4242 4242 4242"
        y.mark()
        x.send(cmd="send_text", text=card)
        ev = y.expect("sensitive clip", is_clip(text=card))
        assert ev.get("sensitive") == "card", ev
        assert history_by_text(x)[card].get("sensitive") == "card", history_by_text(x)[card]
        y.send(cmd="pin", id=ev["id"], pinned=True)
        time.sleep(1.0)
        assert not history_by_text(y)[card].get("pinned"), "a sensitive clip was pinned"
        plain = f"plain {tag()}"
        y.mark()
        x.send(cmd="send_text", text=plain)
        assert not y.expect("plain clip", is_clip(text=plain)).get("sensitive")
    finally:
        x.quit(); y.quit()

def scenario_fileclip(x_impl, x_cmd, y_impl, y_cmd, tmp):
    """12.7: a copied batch arrives whole and ready to paste; a large batch waits for approval and is not applied
    after a newer clipboard action."""
    with tempfile.TemporaryDirectory(dir=tmp, prefix="fileclip-") as root:
        x = Peer(x_impl, x_cmd, f"{x_impl}-copier", state=os.path.join(root, "x"))
        y = Peer(y_impl, y_cmd, f"{y_impl}-paster", state=os.path.join(root, "y"))
        try:
            pair_qr(x, y)
            small = []
            for name, size in (("notes.txt", 12_345), ("사진 1.jpg", 1_500_000)):
                p = os.path.join(root, name)
                with open(p, "wb") as f:
                    f.write(os.urandom(size))
                small.append(p)
            y.mark()
            queued = query(x, "copy_files", "batch_queued", paths=small)
            assert len(queued["ids"]) == 2, queued
            batch = y.expect("batch arrived", lambda e: e.get("ev") == "file_batch" and e.get("batch") == queued["batch"], timeout=30)
            assert batch["apply"] is True and batch.get("from") == x.id, batch
            got = {f["name"]: f for f in batch["files"]}
            for p in small:
                item = got[os.path.basename(p)]
                with open(p, "rb") as a, open(item["path"], "rb") as b:
                    assert a.read() == b.read(), f"content differs for {item['name']}"
            usage = query(y, "usage", "usage")
            assert usage["files"] >= 2 and usage["fileBytes"] >= 1_512_345, usage
            large = os.path.join(root, "video.mov")
            with open(large, "wb") as f:
                f.truncate(31_000_000)
            queued = query(x, "copy_files", "batch_queued", paths=[large])
            wait_until("offered batch", lambda: any(f["id"] in queued["ids"] and f["status"] == "offered"
                                                    for f in query(y, "list_files", "files")["files"]))
            newer = f"copied after the batch {tag()}"
            y.mark()
            x.send(cmd="send_text", text=newer)
            y.expect("newer clip", is_clip(text=newer, live=True))
            y.mark()
            y.send(cmd="accept_batch", batch=queued["batch"])
            y.expect("accepted", lambda e: e.get("ev") == "file_answered" and e.get("accepted"))
            late = y.expect("large batch arrived", lambda e: e.get("ev") == "file_batch" and e.get("batch") == queued["batch"], timeout=90)
            assert late["apply"] is False, "a batch copied before a newer clip was applied"
        finally:
            x.quit(); y.quit()

def scenario_repair(x_impl, x_cmd, y_impl, y_cmd, tmp):
    """12.8: a member that was offline during a key rotation needs pairing again until it re-pairs."""
    a = Peer(x_impl, x_cmd, f"{x_impl}-A", state=tempfile.mkdtemp(dir=tmp))
    b = Peer(x_impl, x_cmd, f"{x_impl}-B", state=tempfile.mkdtemp(dir=tmp))
    c = Peer(y_impl, y_cmd, f"{y_impl}-C", state=tempfile.mkdtemp(dir=tmp))

    def repair_of(peer, member):
        found = next((m for m in query(peer, "members", "members")["members"] if m.get("id") == member), {})
        return found.get("repair")

    try:
        pair_qr(a, b)
        pair_qr(a, c)
        a.mark()
        c.quit()
        a.expect("C offline", lambda e: e.get("ev") == "peer_down" and e.get("id") == c.id, timeout=30)
        b.mark()
        a.send(cmd="remove", peer=b.id)
        b.expect("B left", lambda e: e.get("ev") == "left", timeout=30)
        wait_until("C flagged", lambda: repair_of(a, c.id) == "rekey", timeout=15)
        c.restart()
        c.send(cmd="connect", host="127.0.0.1", port=a.port)
        time.sleep(2)
        assert repair_of(a, c.id) == "rekey", "the flag cleared without pairing again"
        pair_qr(a, c)
        wait_until("flag cleared after pairing again", lambda: repair_of(a, c.id) is None, timeout=15)
    finally:
        a.quit(); b.quit(); c.quit()

# ---- PROTOCOL.md section 13 (1.6) ----

def vectors(name):
    with open(os.path.join(ROOT, "spec", name), encoding="utf-8") as f:
        return json.load(f)

def scenario_text_tools(impl, cmd, tmp):
    """13.7: the CLI gives the results of spec/text-tools.json."""
    x = Peer(impl, cmd, f"{impl}-tools", state=tempfile.mkdtemp(dir=tmp))
    data = vectors("text-tools.json")
    fill, actions = data["placeholders"], data["actions"]
    cases = [("link", c, {}) for c in data["links"]] + [("color", c, {}) for c in data["colors"]] + \
            [("fill", c, {"values": fill["values"]}) for c in fill["cases"]] + [("actions", c, {"today": actions["today"]}) for c in actions["cases"]]
    try:
        for fn, case, extra in cases:
            got = query(x, "text_tools", "text_tools", fn=fn, text=case["in"], **extra).get("out")
            assert got == case["out"], f"{fn}({case['in']!r}) = {got!r}, expected {case['out']!r}"
    finally:
        x.quit()

def scenario_open(x_impl, x_cmd, y_impl, y_cmd, tmp):
    """13.2: X asks Y to open a link. Y answers, refuses what is not a web link or a call for a phone, and has the last word."""
    x = Peer(x_impl, x_cmd, f"{x_impl}-asker", state=tempfile.mkdtemp(dir=tmp))
    y = Peer(y_impl, y_cmd, f"{y_impl}-opener", state=tempfile.mkdtemp(dir=tmp))

    def ask(url):
        y.mark()
        return query(x, "open", "open_result", peer=y.id, url=url)["result"]

    def asked():
        return [e for e in y.events[y.cursor:] if e.get("ev") == "open_request"]

    def answer(result):
        y.send(cmd="open_answer", result=result)
        query(y, "members", "members")   # Y has read the line above before X asks

    try:
        pair_qr(x, y)
        phone = next(m for m in query(x, "members", "members")["members"] if m["id"] == y.id)["platform"] in ("android", "ios")
        link = f"https://example.com/기사?id={tag()}&q=a%20b#part"
        assert ask(link) == "opened"
        ev = y.expect("request", lambda e: e.get("ev") == "open_request")
        assert ev.get("url") == link and ev.get("from") == x.id, ev
        answer("tap")
        assert ask("http://example.com") == "tap"
        answer("opened")
        got = ask("tel:+82105550123")
        assert (got, len(asked())) == (("opened", 1) if phone else ("refused", 0)), f"tel: {got}, {asked()}"
        for bad in ("file:///etc/passwd", "javascript:alert(1)", "https://", "https://example.com/a b", "nearclip://pair?v=1", "tel:1;2", "https://example.com/" + "a" * 8200):
            got = ask(bad)
            assert got in ("refused", "failed") and not asked(), f"{bad[:40]}: {got}, {asked()}"
        assert not any(c.get("text") == link for p in (x, y) for c in history_ids(p)), "an opened link became a clip"
        y.send(cmd="open_links", on=False)
        time.sleep(0.2)
        assert ask(link) == "refused" and not asked(), "opened although the setting is off"
        y.send(cmd="open_links", on=True)
        query(y, "policy", "policy", peer=x.id, receive=False)
        assert ask(link) == "refused" and not asked(), "opened although receiving from X is off"
        query(y, "policy", "policy", peer=x.id, receive=True)
        answers = [ask(f"https://example.com/{i}") for i in range(12)]
        assert answers[-1] == "refused", f"no limit: {answers}"
        x.mark()
        y.quit()
        x.expect("Y offline", lambda e: e.get("ev") == "peer_down" and e.get("id") == y.id, timeout=15)
        assert ask(link) == "failed", "asked a device that is not connected"
    finally:
        x.quit(); y.quit()

def scenario_battery(x_impl, x_cmd, y_impl, y_cmd, tmp):
    """13.3: a level reaches the other device, small changes do not, and a new session starts with the current one."""
    x = Peer(x_impl, x_cmd, f"{x_impl}-battery", state=tempfile.mkdtemp(dir=tmp))
    y = Peer(y_impl, y_cmd, f"{y_impl}-watcher", state=tempfile.mkdtemp(dir=tmp))

    def status():
        return y.expect("battery", lambda e: e.get("ev") == "peer_status" and e.get("id") == x.id and e.get("battery") is not None, timeout=10)

    try:
        x.send(cmd="battery", level=82, charging=False)
        pair_qr(x, y)
        ev = status()
        assert (ev["battery"], ev["charging"]) == (82, False), ev
        y.mark()
        x.send(cmd="battery", level=80, charging=False)
        deliver(x, y)
        assert not any(e.get("ev") == "peer_status" for e in y.events[y.cursor:]), "a change of 2 % was sent"
        y.mark()
        x.quit()
        y.expect("X offline", lambda e: e.get("ev") == "peer_down" and e.get("id") == x.id, timeout=15)
        x.restart()
        y.mark()
        x.send(cmd="battery", level=35, charging=True)
        x.send(cmd="connect", host="127.0.0.1", port=y.port)
        ev = status()
        assert (ev["battery"], ev["charging"]) == (35, True), ev
    finally:
        x.quit(); y.quit()

PHOTO = None

def photo_with_location():
    """A small real JPEG whose EXIF block has coordinates, and the same picture without them."""
    global PHOTO
    if PHOTO is None:
        sys.path.insert(0, os.path.join(ROOT, "spec"))
        import image_location
        case = next(c for c in vectors("image-location-vectors.json")["cases"] if c["name"] == "jpeg exif big endian")
        PHOTO = (base64.b64decode(case["in"]), base64.b64decode(case["out"]))
        assert image_location.without_location(PHOTO[0]) == PHOTO[1] != PHOTO[0]
    return PHOTO

def send_image(src, dst, data, tmp, mime="image/png", **more):
    """Sends image bytes from src and returns the clip event on dst."""
    path = os.path.join(tmp, f"{uuid.uuid4()}.bin")
    with open(path, "wb") as f:
        f.write(data)
    dst.mark()
    src.send(cmd="send_image", path=path, mime=mime, **more)
    return dst.expect("image", lambda e: e.get("ev") == "clip" and e.get("kind") == "image", timeout=30)

def scenario_photo(x_impl, x_cmd, y_impl, y_cmd, tmp):
    """13.5: a copied photo arrives without its location; with the setting off it arrives as it is."""
    x = Peer(x_impl, x_cmd, f"{x_impl}-photo", state=tempfile.mkdtemp(dir=tmp))
    y = Peer(y_impl, y_cmd, f"{y_impl}-viewer", state=tempfile.mkdtemp(dir=tmp))
    original, clean = photo_with_location()
    try:
        pair_qr(x, y)
        ev = send_image(x, y, original, tmp, mime="image/jpeg")
        assert (ev["sha"], ev["size"]) == (hashlib.sha256(clean).hexdigest(), len(clean)), "the location was sent"
        assert all(c.get("sha") != hashlib.sha256(original).hexdigest() for c in history_ids(x)), "the location stays in the history"
        x.send(cmd="photo_location", remove=False)
        ev = send_image(x, y, original, tmp, mime="image/jpeg")
        assert ev["sha"] == hashlib.sha256(original).hexdigest(), "changed although the setting is off"
    finally:
        x.quit(); y.quit()

def image_text(peer, cid):
    return next((c.get("imageText") for c in history_ids(peer) if c["id"] == cid), None)

def scenario_image_text(impls, tmp):
    """13.4 on A - B - C, where A and C never connect: a result travels through B, also to a device that was away, and
    anything sensitive in it is dropped before it leaves."""
    a, b, c = peers = [Peer(impl, cmd, name, state=tempfile.mkdtemp(dir=tmp)) for (impl, cmd), name in zip(impls, ("A", "B", "C"))]
    try:
        pair_qr(b, a)
        go_offline(a, b)
        pair_qr(b, c)
        c.listen = free_port(); c.restart()          # A never learns where C is
        a.restart()
        a.send(cmd="connect", host="127.0.0.1", port=b.port)
        c.send(cmd="connect", host="127.0.0.1", port=b.port)
        for p in (a, c):
            b.expect(f"{p.name} up", lambda e: e.get("ev") == "peer_up" and e.get("id") == p.id)
        cid = send_image(a, c, os.urandom(40_000), tmp)["id"]
        c.mark()
        a.send(cmd="image_text", id=cid, text="Invoice 2026-113\r\nTotal 42,000원")
        ev = c.expect("text of the image", lambda e: e.get("ev") == "image_text" and e.get("id") == cid)
        assert ev["text"] == "Invoice 2026-113\nTotal 42,000원", ev
        assert all(image_text(p, cid) == ev["text"] for p in peers)
        a.send(cmd="image_text", id=cid, text="another result")
        time.sleep(0.5)
        assert image_text(c, cid) == ev["text"], "a result was replaced"
        card = send_image(a, c, os.urandom(40_000), tmp)["id"]
        c.mark()
        a.send(cmd="image_text", id=card, text="Card\n4242 4242 4242 4242\nJunseo")
        assert c.expect("empty result", lambda e: e.get("ev") == "image_text" and e.get("id") == card)["text"] == "", "sensitive text left the device"
        long = send_image(a, c, os.urandom(40_000), tmp)["id"]
        c.mark()
        a.send(cmd="image_text", id=long, text="가" * 5000)
        assert c.expect("cut result", lambda e: e.get("ev") == "image_text" and e.get("id") == long)["text"] == "가" * 2730
        # C misses a result and gets it when it is back, and keeps it.
        go_offline(c, b)
        away = send_image(a, b, os.urandom(40_000), tmp)["id"]
        a.send(cmd="image_text", id=away, text="while away")
        wait_until("result on B", lambda: image_text(b, away) == "while away", timeout=10)
        c.restart()
        c.send(cmd="connect", host="127.0.0.1", port=b.port)
        wait_until("result on C", lambda: image_text(c, away) == "while away", timeout=20)
        c.restart()
        assert image_text(c, cid) == ev["text"], "the result was not stored"
    finally:
        for p in peers: p.quit()

def scenario_check(impls, tmp):
    """13.6: the check names connected devices, ones that are off, ones that need pairing again and ones that follow a merge. Since 1.9 a device that
    was away while the key changed comes back by itself (16.2)."""
    a, b, c = [Peer(impl, cmd, name, state=tempfile.mkdtemp(dir=tmp)) for (impl, cmd), name in zip(impls, ("A", "B", "C"))]
    peers = [a, b, c]

    def check(p):
        t0 = time.monotonic()
        found = {m["id"]: m for m in query(p, "check", "check", timeout=15)["members"]}
        return found, time.monotonic() - t0

    try:
        pair_qr(a, b); pair_qr(a, c)
        found, took = check(a)
        assert {m["state"] for m in found.values()} == {"connected"} and set(found) == {b.id, c.id}, found
        assert found[b.id].get("route") == "lan" and took < 3, (found, took)
        go_offline(c, a)
        found, took = check(a)
        assert (found[b.id]["state"], found[c.id]["state"]) == ("connected", "missing") and took < 9, (found, took)
        # C is back but nobody dialed it yet: the check itself reconnects it.
        c.listen = c.port; c.restart()
        found, _ = check(a)
        assert found[c.id]["state"] == "connected", found
        go_offline(c, a)
        a.send(cmd="remove", peer=b.id)
        b.expect("left", lambda e: e.get("ev") == "left", timeout=15)
        c.restart()
        found, _ = check(a)
        assert found[c.id]["state"] == ("pairing" if is_old(impls[0][0]) or is_old(impls[2][0]) else "connected"), found
        # A device that was away during a merge.
        x = Peer(*impls[1], "X", state=tempfile.mkdtemp(dir=tmp)); y = Peer(*impls[2], "Y", state=tempfile.mkdtemp(dir=tmp))
        peers += [x, y]
        pair_qr(x, y)
        go_offline(y, x)
        c.quit(); a.send(cmd="remove", peer=c.id)
        pair_qr(a, b)
        approve(a, x)
        found, _ = check(x)
        assert found[y.id]["state"] == "waiting" and found[a.id]["state"] == "connected", found
    finally:
        for p in peers: p.quit()

# ---- PROTOCOL.md section 14 (1.7) ----

def scenario_vectors(impl, cmd, tmp):
    """14.2 to 14.6 and 15.2 to 15.4: the CLI gives the results of spec/group-rules.json, spec/link-titles.json and spec/search.json."""
    x = Peer(impl, cmd, f"{impl}-vectors", state=tempfile.mkdtemp(dir=tmp))
    rules, titles, search = vectors("group-rules.json"), vectors("link-titles.json"), vectors("search.json")
    cases = [("folder_name", {"text": c["in"]}, c["out"]) for c in rules["folderNames"]] + [("is_link", {"text": c["in"]}, c["out"]) for c in rules["links"]] + \
            [("clean_rule", {"rule": c["in"]}, c["out"]) for c in rules["clean"]] + \
            [("allows", {**{k: c[k] for k in ("rule", "kind", "weekday", "minute")}, "slack": slack}, c[out])
             for c in rules["allows"] for slack, out in ((0, "out"), (2, "slack2"))] + \
            [("reception", {k: c[k] for k in ("size", "metered", "wifi", "mobile")}, c["out"]) for c in rules["reception"]] + \
            [("older", {"app": c["app"], "than": c["than"]}, c["out"]) for c in rules["older"]] + \
            [("to_read", {"text": c["in"]}, c["open"]) for c in titles["links"]] + \
            [("page_title", {"body": c["body"], "type": c["type"]}, c["title"]) for c in titles["pages"]] + \
            [("page_picture", {"body": c["body"], "type": c["type"], "page": titles["page"]}, c["picture"]) for c in titles["pages"]] + \
            [("picture_address", {"text": c["in"], "page": titles["page"]}, c["out"]) for c in titles["pictures"]] + \
            [("legible", {"text": c["in"]}, c["out"]) for c in titles["addresses"]] + \
            [("find", {"word": c["word"], "text": c["text"]}, c["out"]) for c in search["find"]] + \
            [("rank", {k: c[k] for k in ("query", "keywords", "fields")}, c["out"]) for c in search["rank"]] + \
            [("clean_keywords", {"words": c["in"]}, c["out"]) for c in search["keywords"]]
    try:
        wrong = []
        for fn, args, want in cases:
            got = query(x, "vector", "vector", fn=fn, **args).get("out")
            if got != want:
                wrong.append(f"{fn}({json.dumps(args, ensure_ascii=False)[:160]}) = {got!r}, expected {want!r}")
        assert not wrong, f"{len(wrong)} of {len(cases)}:\n      " + "\n      ".join(wrong[:12])
    finally:
        x.quit()

def scenario_source(x_impl, x_cmd, y_impl, y_cmd, tmp):
    """14.1: the app travels with a clip, but not with codes, sensitive text and snippets; an edited snippet names the old one."""
    x = Peer(x_impl, x_cmd, f"{x_impl}-source", state=tempfile.mkdtemp(dir=tmp))
    y = Peer(y_impl, y_cmd, f"{y_impl}-sees", state=tempfile.mkdtemp(dir=tmp))
    try:
        pair_qr(x, y)
        def got(text, **more):
            y.mark()
            x.send(cmd="send_text", text=text, **more)
            return y.expect(text, is_clip(text=text))
        assert got(f"from an app {tag()}", app="Safari").get("app") == "Safari"
        text = f"long name {tag()}"
        assert got(text, app="  A\tvery\u202e long name " + "x" * 80).get("app") == ("A very long name " + "x" * 80)[:60]
        assert entry_with(y, text, "app")["app"] == entry_with(x, text, "app")["app"], "history without the app"
        assert "app" not in got(str(random.randint(100000, 999999)), otp=True, app="Messages")
        assert "app" not in got("4242 4242 4242 4242", app="Safari")
        first = f"Snippet {tag()}"
        old = query(x, "snippet", "snippet", text=first)["id"]
        x.send(cmd="folder", ids=[old], name="Replies")
        wait_until("folder on Y", lambda: (entry_with(y, first, "folder") or {}).get("folder") == "Replies")
        y.mark()
        second = f"Edited {tag()}"
        new = query(x, "edit_snippet", "snippet", id=old, text=second)["id"]
        ev = y.expect("edited snippet", is_clip(cid=new, text=second))
        assert ev.get("replaces") == old and ev.get("snippet") is True, ev
        entry = wait_until("edited snippet on Y", lambda: entry_with(y, second, "folder"))
        assert entry["folder"] == "Replies" and entry.get("pinned"), entry
        wait_until("the old one is gone", lambda: first not in history_by_text(y))
    finally:
        x.quit(); y.quit()

def scenario_folders(impls, tmp):
    """14.3 on A - B - C, where A and C never connect: folders travel through B and to a device that was away, the newest change wins,
    an unpinned clip keeps its folder."""
    a, b, c = peers = chain(impls, tmp)

    def folder(peer, text): return history_by_text(peer).get(text, {}).get("folder", "")

    try:
        text = f"address {tag()}"
        c.mark()
        a.send(cmd="send_text", text=text)
        c.expect("clip", is_clip(text=text))
        cid = history_by_text(a)[text]["id"]
        a.send(cmd="pin", id=cid, pinned=True)
        c.mark()
        a.send(cmd="folder", ids=[cid], name="  집\t주소 ")
        ev = c.expect("folder", lambda e: e.get("ev") == "folder" and e.get("id") == cid)
        assert ev["name"] == "집 주소", ev
        wait_until("everywhere", lambda: [folder(p, text) for p in peers] == ["집 주소"] * 3)
        c.send(cmd="folder", ids=[cid], name="Home")
        wait_until("renamed on A", lambda: folder(a, text) == "Home")
        go_offline(c, b)
        a.send(cmd="folder", ids=[cid], name="Travel")
        wait_until("renamed on B", lambda: folder(b, text) == "Travel")
        a.send(cmd="pin", id=cid, pinned=False)
        wait_until("unpinned on B", lambda: not history_by_text(b)[text].get("pinned"))
        c.restart()
        c.send(cmd="connect", host="127.0.0.1", port=b.port)
        wait_until("caught up on C", lambda: folder(c, text) == "Travel" and not history_by_text(c)[text].get("pinned"))
        c.send(cmd="pin", id=cid, pinned=True)
        wait_until("pinned again on A in its folder", lambda: entry_with(a, text, "pinned") and folder(a, text) == "Travel")
        # A folder that arrives with the clip.
        go_offline(c, b)
        late = query(a, "snippet", "snippet", text=f"late {tag()}")["id"]
        a.send(cmd="folder", ids=[late, cid], name="Trips")
        wait_until("both on B", lambda: sorted(e.get("folder", "") for e in history_ids(b) if e["id"] in (late, cid)) == ["Trips", "Trips"])
        c.restart()
        c.send(cmd="connect", host="127.0.0.1", port=b.port)
        wait_until("both on C", lambda: sorted(e.get("folder", "") for e in history_ids(c) if e["id"] in (late, cid)) == ["Trips", "Trips"])
        c.send(cmd="folder", ids=[cid], name="")
        wait_until("out of the folder on A", lambda: folder(a, text) == "")
        for p in peers: p.quit()
        a.restart()
        assert next(e for e in history_ids(a) if e["id"] == late)["folder"] == "Trips", "the folder was not stored"
    finally:
        for p in peers: p.quit()

def chain(impls, tmp):
    """A - B - C, where A and C never learn where the other one is."""
    a, b, c = [Peer(impl, cmd, name, state=tempfile.mkdtemp(dir=tmp)) for (impl, cmd), name in zip(impls, ("A", "B", "C"))]
    pair_qr(b, a)
    go_offline(a, b)
    pair_qr(b, c)
    c.listen = free_port(); c.restart()
    a.restart()
    a.send(cmd="connect", host="127.0.0.1", port=b.port)
    c.send(cmd="connect", host="127.0.0.1", port=b.port)
    for p in (a, c):
        b.expect(f"{p.name} up", lambda e: e.get("ev") == "peer_up" and e.get("id") == p.id)
    return a, b, c

def scenario_titles(impls, tmp):
    """14.4 on A - B - C: a title travels through B, also to a device that was away, is one clean line, and is never replaced."""
    a, b, c = peers = chain(impls, tmp)

    def title(peer, text): return history_by_text(peer).get(text, {}).get("title")

    try:
        link, plain = f"https://example.com/{tag()}", f"no link {tag()}"
        for text in (link, plain):
            c.mark()
            a.send(cmd="send_text", text=text)
            c.expect("clip", is_clip(text=text))
        ids = {t: history_by_text(a)[t]["id"] for t in (link, plain)}
        a.send(cmd="title", id=ids[plain], title="Not a link")
        c.mark()
        a.send(cmd="title", id=ids[link], title=" Nearclip:\n one\u202e clipboard \u200b")
        ev = c.expect("title", lambda e: e.get("ev") == "title" and e.get("id") == ids[link])
        assert ev["title"] == "Nearclip: one clipboard", ev
        assert [title(p, link) for p in peers] == [ev["title"]] * 3
        c.send(cmd="title", id=ids[link], title="Another title")
        a.send(cmd="title", id=ids[link], title="Another title")
        time.sleep(0.5)
        assert [title(p, link) for p in peers] == [ev["title"]] * 3, "a title was replaced"
        assert [title(p, plain) for p in peers] == [None] * 3, "a text that is no link has a title"
        go_offline(c, b)
        away = f"https://example.org/{tag()}"
        a.send(cmd="send_text", text=away)
        wait_until("link on B", lambda: away in history_by_text(b))
        a.send(cmd="title", id=history_by_text(a)[away]["id"], title="가" * 300)
        wait_until("title on B", lambda: title(b, away) == "가" * 200)
        c.restart()
        c.send(cmd="connect", host="127.0.0.1", port=b.port)
        wait_until("title on C", lambda: title(c, away) == "가" * 200)
        c.restart()
        assert title(c, link) == ev["title"], "the title was not stored"
    finally:
        for p in peers: p.quit()

def rule_of(peer, device):
    return next((r for r in query(peer, "rules", "rules")["items"] if r["device"] == device), {})

def scenario_rules(impls, tmp):
    """14.5 on A - B - C: a rule for C reaches every device and holds for live clips, for what C missed and through B. What is sent to C by
    hand goes there anyway, and C itself still sends everything."""
    a, b, c = peers = chain(impls, tmp)

    def send(src, text, **more):
        src.send(cmd="send_text", text=text, **more)
        return text

    try:
        a.send(cmd="rule", device=c.id, kinds=["link"])
        for p in peers:
            wait_until(f"rule on {p.name}", lambda: rule_of(p, c.id).get("kinds") == ["link"])
        c.mark(); b.mark()
        text, link = send(a, f"text {tag()}"), send(a, f"https://example.com/{tag()}")
        b.expect("text on B", is_clip(text=text))
        c.expect("link on C", is_clip(text=link, live=True))
        own = send(b, f"text of B {tag()}")
        image = os.path.join(tmp, f"rule-{uuid.uuid4()}.png")
        with open(image, "wb") as f: f.write(os.urandom(300_000))
        b.send(cmd="send_image", path=image, mime="image/png")
        code = send(a, str(random.randint(100000, 999999)), otp=True)
        last = send(a, f"https://example.com/last-{tag()}")
        c.expect("last link", is_clip(text=last))
        held = history_ids(c)
        assert not {text, own, code} & {e.get("text") for e in held} and all(e["kind"] == "text" for e in held), held
        assert not [e for e in c.events if e.get("ev") == "transfer"], "an image was announced to C"
        # C still gives everything.
        a.mark()
        mine = send(c, f"text of C {tag()}")
        a.expect("text of C", is_clip(text=mine, live=True))
        # By hand.
        b.mark(); c.mark()
        hand = send(b, f"by hand {tag()}", peer=c.id, receipt=True)
        c.expect("by hand", is_clip(text=hand, live=True))
        wait_until("receipt", lambda: entry_with(b, hand, "delivered"))
        # What C missed.
        go_offline(c, b)
        text2, link2 = send(a, f"away {tag()}"), send(a, f"https://example.org/{tag()}")
        wait_until("both on B", lambda: {text2, link2} <= set(history_by_text(b)))
        c.restart()
        assert rule_of(c, c.id).get("kinds") == ["link"], "C forgot its rule"
        c.send(cmd="connect", host="127.0.0.1", port=b.port)
        wait_until("link caught up", lambda: link2 in history_by_text(c), timeout=30)
        time.sleep(0.8)
        assert text2 not in history_by_text(c), "a text was caught up in spite of the rule"
        # Without the rule everything flows again.
        c.send(cmd="rule", device=c.id)
        wait_until("rule gone on A", lambda: "kinds" not in rule_of(a, c.id))
        c.mark()
        c.expect("text without a rule", is_clip(text=send(a, f"free {tag()}")))
    finally:
        for p in peers: p.quit()

def scenario_schedule(impls, tmp):
    """14.5: what is copied outside the hours never reaches the device, not live, not after it was away and not through another device."""
    a, b, c = peers = chain(impls, tmp)
    work = {"days": [1, 2, 3, 4, 5], "from": 540, "to": 1080}
    try:
        b.send(cmd="rule", device=c.id, when=work)
        for p in peers:
            wait_until(f"rule on {p.name}", lambda: rule_of(p, c.id).get("when") == work)
        for p in peers: p.send(cmd="local_time", weekday=1, minute=530, second=0)
        early, snippet = f"before work {tag()}", f"snippet {tag()}"
        a.send(cmd="send_text", text=early)
        a.send(cmd="snippet", text=snippet)
        wait_until("both on B", lambda: {early, snippet} <= set(history_by_text(b)))
        wait_until("a snippet is not copied, so it goes there", lambda: snippet in history_by_text(c))
        assert early not in history_by_text(c), "copied before the hours, but C has it"
        go_offline(c, b)
        for p in (a, b): p.send(cmd="local_time", weekday=1, minute=539, second=57)
        time.sleep(4)
        during = f"at work {tag()}"
        a.send(cmd="send_text", text=during)
        wait_until("on B", lambda: during in history_by_text(b))
        c.extra = ["--local-time", "1,540,2"]   # before it dials, because C applies its own rule too
        c.restart()
        c.send(cmd="connect", host="127.0.0.1", port=b.port)
        wait_until("copied during the hours", lambda: during in history_by_text(c), timeout=30)
        time.sleep(0.8)
        assert early not in history_by_text(c), "copied before the hours, but C has it now"
        for p in peers: p.send(cmd="local_time", weekday=6, minute=600, second=0)
        weekend = f"weekend {tag()}"
        a.send(cmd="send_text", text=weekend)
        wait_until("on B", lambda: weekend in history_by_text(b))
        time.sleep(0.8)
        assert weekend not in history_by_text(c), "copied on Saturday, but C has it"
    finally:
        for p in peers: p.quit()

def scenario_reception(x_impl, x_cmd, y_impl, y_cmd, tmp):
    """14.6: the limits for files, waiting for Wi-Fi and going on there, and accepting over mobile data."""
    with tempfile.TemporaryDirectory(dir=tmp, prefix="reception-") as root:
        x = Peer(x_impl, x_cmd + (" --pace 3000000" if x_impl == "swift" else ""), f"{x_impl}-sender", state=os.path.join(root, "x"))
        y = Peer(y_impl, y_cmd, f"{y_impl}-receiver", state=os.path.join(root, "y"))

        def status(cid):
            return next((f for f in query(y, "list_files", "files")["files"] if f["id"] == cid), {})

        def offer(size):
            path = os.path.join(root, f"{uuid.uuid4()}.bin")
            with open(path, "wb") as f: f.write(os.urandom(size))
            cid = query(x, "send_file", "file_queued", path=path, peer=y.id)["id"]
            wait_until("the offer", lambda: status(cid))
            return cid

        def settled(cid, want, wait=None):
            time.sleep(0.5)
            now = status(cid)
            assert now["status"] == want and now.get("wait") == wait, (want, wait, now)

        try:
            pair_qr(x, y)
            y.send(cmd="auto_receive", wifi=2_000_000, mobile=500_000)
            small, large = offer(1_500_000), offer(2_500_000)
            wait_until("small file taken", lambda: status(small)["status"] == "completed")
            settled(large, "offered")
            y.send(cmd="metered", on=True)
            tiny = offer(400_000)
            wait_until("tiny file taken over mobile data", lambda: status(tiny)["status"] == "completed")
            waiting, chosen = offer(1_200_000), offer(1_300_000)
            settled(waiting, "offered", "wifi"); settled(chosen, "offered", "wifi"); settled(large, "offered")
            y.mark()
            y.send(cmd="accept_file", id=chosen)
            assert y.expect("accepted", lambda e: e.get("ev") == "file_answered" and e["id"] == chosen)["accepted"]
            wait_until("accepted over mobile data", lambda: status(chosen)["status"] == "completed")
            settled(waiting, "offered", "wifi")
            y.restart()
            y.send(cmd="connect", host="127.0.0.1", port=x.port)
            y.send(cmd="auto_receive", wifi=20_000_000, mobile=0)
            wait_until("goes on by itself on Wi-Fi", lambda: status(waiting)["status"] == "completed", timeout=30)
            wait_until("a higher limit takes what waited", lambda: status(large)["status"] == "completed", timeout=30)
            batch = os.path.join(root, "copied.bin")
            with open(batch, "wb") as f: f.write(os.urandom(700_000))
            y.send(cmd="metered", on=True)
            ids = query(x, "copy_files", "batch_queued", paths=[batch])["ids"]
            wait_until("a copied batch waits too", lambda: status(ids[0]).get("wait") == "wifi")
            y.mark()
            y.send(cmd="metered", on=False)
            y.expect("the batch arrives", lambda e: e.get("ev") == "file_batch", timeout=30)
            if x_impl == "swift":   # paced, so there is time to lose the Wi-Fi half way
                y.send(cmd="auto_receive", wifi=20_000_000, mobile=0)
                slow = offer(9_000_000)
                wait_until("on its way", lambda: status(slow)["bytes"] > 0)
                y.send(cmd="metered", on=True)
                wait_until("paused", lambda: status(slow).get("wait") == "wifi")
                time.sleep(1.5)
                held = status(slow)["bytes"]
                time.sleep(1.5)
                assert status(slow)["bytes"] == held < 9_000_000, "it went on over mobile data"
                y.send(cmd="metered", on=False)
                wait_until("finished", lambda: status(slow)["status"] == "completed", timeout=30)
        finally:
            x.quit(); y.quit()

def scenario_backup_vectors(impl, cmd, tmp):
    """14.7: every file of spec/backup-vectors.json gives its items or its error, and items older than the retention stay."""
    x = Peer(impl, cmd, f"{impl}-restore", state=tempfile.mkdtemp(dir=tmp))
    try:
        for case in vectors("backup-vectors.json")["cases"]:
            path = os.path.join(tmp, f"{uuid.uuid4()}.nearclip")
            with open(path, "wb") as f: f.write(base64.b64decode(case["file"]))
            got, want = query(x, "restore", "restored", path=path, password=case["password"], timeout=30), case["out"]
            if "error" in want:
                assert got.get("error") == want["error"], f"{case['name']}: {got}, expected {want['error']}"
                continue
            assert "error" not in got and got["added"] + got["known"] == len(want["clips"]) and got["skipped"] == 0, f"{case['name']}: {got}"
            held = {e["id"]: e for e in history_ids(x)}
            for entry in want["clips"]:
                clip, e = entry["clip"], held[entry["clip"]["id"]]
                assert [e.get(k) for k in ("text", "sha", "app", "html", "rtf")] == [clip.get(k) for k in ("text", "sha", "app", "html", "rtf")], e
                assert bool(e.get("pinned")) == entry.get("pin", {}).get("pinned", False), e
                assert e.get("folder", "") == entry.get("folder", {}).get("name", "") and e.get("title") == entry.get("title"), e
        x.send(cmd="retention", text=1, images=1)
        x.restart()
        assert set(held) == {e["id"] for e in history_ids(x)}, "restored items older than a day were removed"
    finally:
        x.quit()

def scenario_backup(x_impl, x_cmd, y_impl, y_cmd, tmp):
    """14.7: a backup of X restores on Y. Twice changes nothing, a deleted item comes back under a new id, only pinned items reach Y's
    other devices, and nothing secret is in it. An item that is pinned there already gets its keywords (15.2)."""
    x = Peer(x_impl, x_cmd, f"{x_impl}-old", state=tempfile.mkdtemp(dir=tmp))
    y = Peer(y_impl, y_cmd, f"{y_impl}-new", state=tempfile.mkdtemp(dir=tmp))
    z = Peer(x_impl, x_cmd, f"{x_impl}-other", state=tempfile.mkdtemp(dir=tmp))
    has_it = Peer(y_impl, y_cmd, f"{y_impl}-has-it", state=tempfile.mkdtemp(dir=tmp))
    path, password = os.path.join(tmp, f"{uuid.uuid4()}.nearclip"), "비밀번호 1234"
    try:
        texts = {k: f"{k} {tag()}" for k in ("plain", "pinned", "rich")}
        texts["link"] = f"https://example.com/{tag()}"
        x.send(cmd="send_text", text=texts["plain"], app="Safari")
        x.send(cmd="send_text", text=texts["pinned"])
        x.send(cmd="send_text", text=texts["rich"], html=f"<b>{texts['rich']}</b>")
        x.send(cmd="send_text", text=texts["link"])
        x.send(cmd="send_text", text="482915", otp=True)
        x.send(cmd="send_text", text="4242 4242 4242 4242")
        picture = os.urandom(2_500_000)
        image = os.path.join(tmp, f"{uuid.uuid4()}.png")
        with open(image, "wb") as f: f.write(picture)
        x.send(cmd="send_image", path=image, mime="image/png")
        wait_until("history on X", lambda: len(history_ids(x)) == 7)
        ids = {k: history_by_text(x)[t]["id"] for k, t in texts.items()}
        x.send(cmd="pin", id=ids["pinned"], pinned=True)
        x.send(cmd="folder", ids=[ids["pinned"]], name="주소")
        x.send(cmd="title", id=ids["link"], title="Example")
        x.send(cmd="keywords", ids=[ids["pinned"]], words=["집"])
        wait_until("folder, title and keyword", lambda: entry_with(x, texts["pinned"], "folder") and entry_with(x, texts["link"], "title")
                   and entry_with(x, texts["pinned"], "keywords"))
        made = query(x, "backup", "backup", path=path, password=password, timeout=30)
        assert (made.get("clips"), made.get("images")) == (5, 1), made
        with open(path, "rb") as f: raw = f.read()
        assert raw[:5] == b"NCBK\x01" and not any(t.encode() in raw for t in texts.values()) and picture[:64] not in raw
        assert query(y, "restore", "restored", path=path, password=password + "5", timeout=30).get("error") == "password"
        assert not history_ids(y)
        done = query(y, "restore", "restored", path=path, password=password, timeout=30)
        assert (done["added"], done["known"], done["skipped"]) == (5, 0, 0), done
        held = history_by_text(y)
        assert {held[t]["id"] for t in texts.values()} == set(ids.values()) and len(history_ids(y)) == 5
        assert held[texts["plain"]].get("app") == "Safari" and held[texts["rich"]].get("html") == f"<b>{texts['rich']}</b>"
        assert held[texts["pinned"]].get("folder") == "주소" and held[texts["pinned"]].get("pinned") and held[texts["link"]].get("title") == "Example"
        assert held[texts["pinned"]].get("keywords") == ["집"], held[texts["pinned"]]
        assert held[texts["plain"]].get("restored") is True
        assert next(e for e in history_ids(y) if e["kind"] == "image")["sha"] == hashlib.sha256(picture).hexdigest()
        done = query(y, "restore", "restored", path=path, password=password, timeout=30)
        assert (done["added"], done["known"]) == (0, 5), done
        has_it.send(cmd="send_text", text=texts["pinned"])
        own = wait_until("its own copy", lambda: history_by_text(has_it).get(texts["pinned"]))["id"]
        has_it.send(cmd="pin", id=own, pinned=True)
        wait_until("its own pin", lambda: entry_with(has_it, texts["pinned"], "pinned"))
        done = query(has_it, "restore", "restored", path=path, password=password, timeout=30)
        assert (done["added"], done["known"]) == (4, 1), done
        wait_until("keywords for its own copy", lambda: entry_with(has_it, texts["pinned"], "keywords") == {**history_by_text(has_it)[texts["pinned"]], "id": own, "keywords": ["집"]})
        y.send(cmd="delete", id=ids["plain"])
        wait_until("deleted on Y", lambda: texts["plain"] not in history_by_text(y))
        done = query(y, "restore", "restored", path=path, password=password, timeout=30)
        assert (done["added"], done["known"]) == (1, 4) and history_by_text(y)[texts["plain"]]["id"] != ids["plain"], done
        # Only what is pinned goes to the other devices, and "Clear history" there includes what was restored here.
        pair_qr(y, z)
        wait_until("pinned item on Z", lambda: entry_with(z, texts["pinned"], "pinned"))
        assert history_by_text(z)[texts["pinned"]].get("folder") == "주소" and history_by_text(z)[texts["pinned"]].get("keywords") == ["집"]
        time.sleep(0.8)
        assert len(history_ids(z)) == 1, f"restored history left Y: {history_ids(z)}"
        z.send(cmd="clear")
        wait_until("cleared on Y", lambda: [e["id"] for e in history_ids(y)] == [ids["pinned"]])
        small = query(x, "backup", "backup", path=path, password=password, images=False, timeout=30)
        assert (small["clips"], small["images"]) == (4, 0), small
        assert query(x, "backup", "backup", path=os.path.join(tmp, "missing", "x.nearclip"), password=password, timeout=30).get("error")
    finally:
        x.quit(); y.quit(); z.quit(); has_it.quit()

# ---- PROTOCOL.md section 15 (1.8) ----

def scenario_keywords(impls, tmp):
    """15.2 on A - B - C, where A and C never connect: keywords travel through B and to a device that was away, pin the item, and the newest
    change wins. Codes and sensitive text have none, and an edited snippet keeps them."""
    a, b, c = peers = chain(impls, tmp)

    def words(peer, text): return history_by_text(peer).get(text, {}).get("keywords", [])

    try:
        text = f"110-000-{tag()}"
        c.mark()
        a.send(cmd="send_text", text=text)
        c.expect("clip", is_clip(text=text))
        cid = history_by_text(a)[text]["id"]
        c.mark()
        a.send(cmd="keywords", ids=[cid], words=["  #계좌 ", "국민\n 은행", "계좌"])
        ev = c.expect("keywords", lambda e: e.get("ev") == "keywords" and e.get("id") == cid)
        assert ev["words"] == ["계좌", "국민 은행"], ev
        wait_until("everywhere, and pinned", lambda: [(words(p, text), bool(entry_with(p, text, "pinned"))) for p in peers] == [(ev["words"], True)] * 3)
        c.send(cmd="keywords", ids=[cid], words=["Account"])
        wait_until("changed on A", lambda: words(a, text) == ["Account"])
        # What cannot be pinned has no keywords.
        for secret, more in (("4242 4242 4242 4242", {}), (str(random.randint(100000, 999999)), {"otp": True})):
            c.mark()
            a.send(cmd="send_text", text=secret, **more)
            c.expect("clip", is_clip(text=secret))
            for p in (a, c): p.send(cmd="keywords", ids=[history_by_text(p)[secret]["id"]], words=["secret"])
            time.sleep(0.4)
            assert [words(p, secret) for p in peers] == [[]] * 3, "a secret has a keyword"
        # A device that was away. Unpinning keeps the keywords.
        go_offline(c, b)
        a.send(cmd="keywords", ids=[cid], words=["여행", "Trip"])
        wait_until("changed on B", lambda: words(b, text) == ["여행", "Trip"])
        a.send(cmd="pin", id=cid, pinned=False)
        wait_until("unpinned on B", lambda: not history_by_text(b)[text].get("pinned"))
        late = f"late {tag()}"
        snippet = query(a, "snippet", "snippet", text=late)["id"]
        a.send(cmd="keywords", ids=[snippet], words=[str(n) for n in range(9)])
        wait_until("eight of them on B", lambda: words(b, late) == [str(n) for n in range(8)])
        c.restart()
        c.send(cmd="connect", host="127.0.0.1", port=b.port)
        wait_until("caught up on C", lambda: words(c, text) == ["여행", "Trip"] and not history_by_text(c)[text].get("pinned") and words(c, late) == words(a, late))
        # An edited snippet keeps them, and taking all of them away does not unpin it.
        edited = f"edited {tag()}"
        new = query(a, "edit_snippet", "snippet", id=snippet, text=edited)["id"]
        wait_until("edited on C", lambda: words(c, edited) == words(a, edited) != [] and late not in history_by_text(c))
        c.send(cmd="keywords", ids=[new], words=[])
        wait_until("none on A", lambda: words(a, edited) == [] and history_by_text(a)[edited].get("pinned"))
        for p in peers: p.quit()
        a.restart()
        assert words(a, text) == ["여행", "Trip"] and words(a, edited) == [], "the keywords were not stored"
    finally:
        for p in peers: p.quit()

def scenario_link_pictures(impls, tmp):
    """15.3 on A - B - C: the picture of a link travels through B, also to a device that was away, is a small JPEG of a link, and is never
    replaced."""
    a, b, c = peers = chain(impls, tmp)

    def jpeg(size): return b"\xff\xd8\xff\xe0" + os.urandom(size - 4)
    def picture(peer, text): return history_by_text(peer).get(text, {}).get("linkPicture")
    def store(peer, text, data): peer.send(cmd="link_picture", id=history_by_text(peer)[text]["id"], data=base64.b64encode(data).decode())

    try:
        link, other, plain = f"https://example.com/{tag()}", f"https://example.net/{tag()}", f"no link {tag()}"
        for text in (link, other, plain):
            c.mark()
            a.send(cmd="send_text", text=text)
            c.expect("clip", is_clip(text=text))
        first = jpeg(60_000)
        sha = hashlib.sha256(first).hexdigest()
        store(a, plain, first)
        for wrong in (b"\x89PNG\r\n\x1a\n" + os.urandom(500), jpeg(100_001), b""): store(a, other, wrong)
        c.mark()
        store(a, link, first)
        ev = c.expect("picture", lambda e: e.get("ev") == "link_picture")
        assert (ev["id"], ev["sha"]) == (history_by_text(a)[link]["id"], sha), ev
        assert [picture(p, link) for p in peers] == [sha] * 3
        for p in (a, c): store(p, link, jpeg(2_000))
        time.sleep(0.5)
        assert [picture(p, link) for p in peers] == [sha] * 3, "a picture was replaced"
        assert [picture(p, text) for p in peers for text in (other, plain)] == [None] * 6, "a picture that should not be there"
        go_offline(c, b)
        away, largest = f"https://example.org/{tag()}", jpeg(100_000)
        a.send(cmd="send_text", text=away)
        wait_until("link on B", lambda: away in history_by_text(b))
        store(a, away, largest)
        wait_until("picture on B", lambda: picture(b, away) == hashlib.sha256(largest).hexdigest())
        c.restart()
        c.send(cmd="connect", host="127.0.0.1", port=b.port)
        wait_until("picture on C", lambda: picture(c, away) == picture(b, away))
        c.restart()
        assert picture(c, link) == sha, "the picture was not stored"
    finally:
        for p in peers: p.quit()

# ---- PROTOCOL.md section 16 (1.9) ----

def is_old(impl):
    """A CLI of a version before 1.9, passed as --impl old=… to see that both get along."""
    return impl.startswith("old")

def member(peer, id):
    return next((m for m in query(peer, "members", "members")["members"] if m.get("id") == id), {})

def scenario_new_vectors(impl, cmd, tmp):
    """16.2 to 16.10: the CLI gives the results of spec/kinds.json, spec/meaning.json and spec/devices.json."""
    x = Peer(impl, cmd, f"{impl}-vectors", state=tempfile.mkdtemp(dir=tmp))
    kinds, meaning, devices = vectors("kinds.json"), vectors("meaning.json"), vectors("devices.json")
    identity = devices["identity"]
    cases = [("kinds", {"text": c["in"]}, c["out"]) for c in kinds["kinds"]] + [("pieces", {"text": c["in"]}, c["out"]) for c in kinds["pieces"]] + \
            [("clean_autofolder", {"rule": c["in"]}, c["out"]) for c in kinds["clean"]] + [("autofolder_key", {"rule": c["in"]}, c["key"]) for c in kinds["clean"]] + \
            [("choose_autofolder", {"rules": c["rules"], "item": c["item"]}, c["out"]) for c in kinds["choose"]] + \
            [("choose_autofolder", {"rules": [{**c["rule"], "id": str(uuid.UUID(int=7))}], "item": c["item"]}, str(uuid.UUID(int=7)) if c["out"] else None) for c in kinds["fits"]] + \
            [("terms", {k: c[k] for k in ("query", "today", "first")}, c["out"]) for c in meaning["terms"]] + \
            [("terms", {"query": d["word"], "today": meaning["today"], "first": 1}, [{"words": d["word"].split(" "), "from": d["from"], "to": d["to"]}]) for d in meaning["days"]] + \
            [("terms", {"query": w, "today": meaning["today"], "first": 1}, [{"words": w.split(" "), "kind": kind}]) for kind, all in meaning["words"].items() for w in all] + \
            [("rank_item", {"query": c["query"], "item": c["item"], "today": meaning["today"], "first": 1}, c["out"]) for c in meaning["rank"]] + \
            [("digests", {"clips": c["clips"]}, c["out"]) for c in devices["days"]] + \
            [("proof", {"private": identity["private"], "ephemeral": identity["ephemeral_public_b64u"], "transcript": identity["transcript"]}, identity["proof_b64u"]),
             ("proof", {"private": identity["ephemeral_private"], "ephemeral": identity["public_b64u"], "transcript": identity["transcript"]}, identity["proof_b64u"])] + \
            [("read_pairing_link", {"text": c["in"]}, c["out"]) for c in devices["links"]["read"]] + \
            [("nearby", {k: c[k] for k in ("key", "day", "device")}, {"service": c["service"], "tag": c["tag"]}) for c in devices["nearby"]]
    try:
        wrong = []
        for fn, args, want in cases:
            got = query(x, "vector", "vector", fn=fn, **args).get("out")
            if got != want:
                wrong.append(f"{fn}({json.dumps(args, ensure_ascii=False)[:160]}) = {got!r}, expected {want!r}")
        assert not wrong, f"{len(wrong)} of {len(cases)}:\n      " + "\n      ".join(wrong[:12])
    finally:
        x.quit()

def scenario_away(x_impl, x_cmd, y_impl, y_cmd, tmp):
    """16.2: a member that was off when another one was removed comes back by itself, whichever side dials. The one that was removed does not."""
    a, gone, second, y = peers = [Peer(impl, cmd, name, state=tempfile.mkdtemp(dir=tmp), port=free_port())
                                  for impl, cmd, name in ((x_impl, x_cmd, "A"), (y_impl, y_cmd, "Gone"), (x_impl, x_cmd, "Second"), (y_impl, y_cmd, "Away"))]
    try:
        for p in (gone, second, y): pair_qr(a, p)
        wait_until("four members", lambda: all(len(members(p)) == 4 for p in peers))
        # The devices that joined earlier hear of the ones after them, and who they are.
        time.sleep(1)
        go_offline(gone, a)
        go_offline(y, a)
        a.mark()
        a.send(cmd="remove", peer=gone.id)
        wait_until("away and expected", lambda: member(a, y.id).get("waiting") is True and not member(a, y.id).get("repair"), timeout=15)
        since = len(a.events)
        a.expect("the others with the new key", lambda e: e["ev"] == "peer_up" and e["id"] == second.id, timeout=30)
        gone.restart()
        for _ in range(3):
            gone.send(cmd="connect", host="127.0.0.1", port=a.port)
            time.sleep(0.7)
        assert not any(e["ev"] == "peer_up" and e["id"] == gone.id for e in a.events[since:]), "a removed device connected"
        assert len(members(gone)) == 4, "a removed device was handed something"
        gone.quit()
        a.mark()
        y.restart()
        y.send(cmd="connect", host="127.0.0.1", port=a.port)
        a.expect("back by itself", lambda e: e["ev"] == "peer_up" and e["id"] == y.id, timeout=30)
        wait_until("nobody is removed any more", lambda: members(y) == {a.id, second.id, y.id})
        deliver(a, y); deliver(y, a)
        # The next time the other side finds it.
        go_offline(y, a)
        a.send(cmd="remove", peer=second.id)
        second.expect("left", lambda e: e["ev"] == "left", timeout=15)
        a.restart()
        a.mark()
        y.restart()
        a.send(cmd="connect", host="127.0.0.1", port=y.port)
        a.expect("found", lambda e: e["ev"] == "peer_up" and e["id"] == y.id, timeout=30)
        assert members(y) == members(a) == {a.id, y.id}
        deliver(a, y); deliver(y, a)
        wait_until("nobody is expected any more", lambda: not member(a, y.id).get("waiting"))
    finally:
        for p in peers: p.quit()

def scenario_both_removed(x_impl, x_cmd, y_impl, y_cmd, tmp):
    """16.2: two devices each remove another one while they are apart, and find together without pairing."""
    a, b, c, d = peers = [Peer(impl, cmd, name, state=tempfile.mkdtemp(dir=tmp), port=free_port())
                          for impl, cmd, name in ((x_impl, x_cmd, "A"), (y_impl, y_cmd, "B"), (x_impl, x_cmd, "C"), (y_impl, y_cmd, "D"))]
    try:
        for p in (b, c, d): pair_qr(a, p)
        wait_until("four members", lambda: all(len(members(p)) == 4 for p in peers))
        time.sleep(1)
        for p in (c, d): go_offline(p, a)
        go_offline(b, a)
        a.send(cmd="remove", peer=c.id)
        wait_until("removed", lambda: c.id not in members(a))
        a.quit()
        b.restart()
        b.send(cmd="remove", peer=d.id)
        wait_until("removed", lambda: d.id not in members(b))
        b.restart()
        a.restart()
        apart = {a.gt, b.gt}
        assert len(apart) == 2, "the key was not changed"
        # They know each other's addresses and names, like devices that see each other on the network.
        a.expect("together", lambda e: e["ev"] == "peer_up" and e["id"] == b.id, timeout=40)
        wait_until("the same members", lambda: members(a) == members(b) == {a.id, b.id})
        deliver(a, b); deliver(b, a)
        for p in (c, d):
            p.restart()
            for q in (a, b): p.send(cmd="connect", host="127.0.0.1", port=q.port)
        time.sleep(2)
        assert members(a) == members(b) == {a.id, b.id}, "a removed device is back"
        for p in (c, d): assert len(members(p)) == 4
        # Each of the two removed devices may have known the key of the side that had not heard of its removal.
        for p in (a, b): p.restart()
        assert a.gt == b.gt and a.gt not in apart, "the key was not changed once more"
    finally:
        for p in peers: p.quit()

def counts(peer):
    c = query(peer, "count", "count")
    return c["texts"], c["images"], c["pinned"], c["x"]

def scenario_whole_history(x_impl, x_cmd, y_impl, y_cmd, tmp):
    """16.3: a new device gets the whole history, a device that was away what it missed however old it is, and one that joined without the history can get it later."""
    x, y, z = peers = [Peer(impl, cmd, name, state=tempfile.mkdtemp(dir=tmp), extra=["--retention", "0,0"])
                       for impl, cmd, name in ((x_impl, x_cmd, "Has"), (y_impl, y_cmd, "New"), (x_impl, x_cmd, "Later"))]
    try:
        query(x, "fill", "filled", count=1300, days=300)
        path = os.path.join(tmp, f"old-{x_impl}-{y_impl}.png"); open(path, "wb").write(os.urandom(90_000))
        x.send(cmd="send_image", path=path, mime="image/png")
        wait_until("image", lambda: counts(x)[1] == 1)
        oldest = min((c for c in history_ids(x) if c["kind"] == "text"), key=lambda c: c["ts"])
        x.send(cmd="pin", id=oldest["id"], pinned=True)
        wait_until("pinned", lambda: counts(x)[2] == 1)
        # With what the QR code holds since 1.9.
        ticket = query(x, "ticket", "ticket")
        start, _, values = ticket["link"].partition("#")
        assert start == "https://ivlis-studio.github.io/nearclip/pair/" and ticket["uri"].startswith("nearclip://pair?"), ticket
        y.send(cmd="pair_qr", uri=start + "#" + urlsplit(local_uri("nearclip://pair?" + values)).query)
        done = y.expect("all of it", lambda e: e["ev"] == "history_progress" and e.get("done"), timeout=90)
        assert done["peer"] == x.id, done
        wait_until("the same", lambda: counts(x) == counts(y), timeout=30)
        there = next(c for c in history_ids(y) if c["id"] == oldest["id"])
        assert (there["text"], there["ts"], there.get("pinned")) == (oldest["text"], oldest["ts"], True), there
        assert all(e.get("live") is False and not e.get("apply") for e in y.events if e["ev"] == "clip"), "something old was taken for new"
        # Nothing comes twice.
        y.restart()
        y.send(cmd="connect", host="127.0.0.1", port=x.port)
        y.expect("back", lambda e: e["ev"] == "peer_up", timeout=30)
        deliver(x, y); deliver(y, x)
        time.sleep(1)
        assert not any(e["ev"] == "history_progress" and e.get("received") for e in y.events), "it came again"
        # What both got while they were apart.
        go_offline(x, y)
        query(y, "fill", "filled", count=450, days=200)
        y.send(cmd="delete", id=history_ids(y)[300]["id"])
        x.restart()
        x.send(cmd="connect", host="127.0.0.1", port=y.port)
        wait_until("the same again", lambda: counts(x) == counts(y), timeout=60)
        pair_qr(x, z, include_history=False)
        text = deliver(x, z)
        assert [c["text"] for c in history_ids(z)] == [text], "it did not want what was before"
        z.send(cmd="whole_history")
        wait_until("the third one, too", lambda: counts(z) == counts(x), timeout=60)
    finally:
        for p in peers: p.quit()

def scenario_autofolders(impls, tmp):
    """16.4 on A - B - C, where A and C never connect: rules travel, the device where something is copied applies them, and the newest change wins."""
    a, b, c = peers = chain(impls, tmp)
    def folder(peer, text):
        entry = history_by_text(peer).get(text, {})
        return entry.get("folder"), bool(entry.get("pinned"))
    def folders(peer): return {i["id"]: i.get("folder") for i in query(peer, "autofolders", "autofolders")["items"]}
    links, work = str(uuid.uuid4()), str(uuid.uuid4())
    try:
        a.send(cmd="autofolder", rule={"id": links, "at": 1, "folder": " Links\n", "kinds": ["link", "video"]})
        a.send(cmd="autofolder", rule={"id": work, "at": 2, "folder": "Work", "kinds": ["link"], "words": ["github.com"]})
        a.send(cmd="autofolder", rule={"id": str(uuid.uuid4()), "at": 3, "folder": "Nothing"})
        for p in peers: wait_until("rules", lambda: folders(p) == {links: "Links", work: "Work"})
        for p, q in ((c, a), (a, c), (b, c)):
            texts = [f"https://GitHub.com/{tag()}", f"https://example.com/{tag()}", f"see github.com {tag()}"]
            for text in texts: p.send(cmd="send_text", text=text)
            wait_until("sorted", lambda: [folder(q, t) for t in texts] == [("Work", True), ("Links", True), (None, False)])
        # What is known later, and what was there before.
        text = f"https://example.org/{tag()}"
        a.send(cmd="autofolder", rule={"id": links})
        for p in peers: wait_until("deleted", lambda: not folders(p).get(links))
        c.send(cmd="send_text", text=text)
        wait_until("not sorted", lambda: folder(a, text) == (None, False) and text in history_by_text(a))
        c.send(cmd="autofolder", rule={"id": work, "at": 2, "folder": "Work", "words": ["invoice", "example.org"]})
        wait_until("changed", lambda: next(i for i in query(a, "autofolders", "autofolders")["items"] if i["id"] == work)["words"] == ["invoice", "example.org"])
        assert query(a, "sort_history", "sorted", id=work)["count"] == 1
        wait_until("sorted on C", lambda: folder(c, text) == ("Work", True))
        link = f"https://example.net/{tag()}"
        a.send(cmd="send_text", text=link)
        wait_until("link", lambda: link in history_by_text(a))
        a.send(cmd="title", id=history_by_text(a)[link]["id"], title="Your invoice")
        wait_until("sorted by its title", lambda: folder(c, link) == ("Work", True))
        for p in peers: p.quit()
        b.restart()
        assert folders(b)[work] == "Work" and not folders(b).get(links), "the rules were not stored"
    finally:
        for p in peers: p.quit()

def scenario_take_back(impls, tmp):
    """16.8 on A - B - C: what was taken back is gone everywhere, and every device clears its clipboard, also one that connects later."""
    a, b, c = peers = chain(impls, tmp)
    back = lambda id: lambda e: e.get("ev") == "taken_back" and id in e["ids"]
    try:
        text = f"wrong {tag()}"
        c.mark()
        a.send(cmd="send_text", text=text)
        cid = c.expect("clip", is_clip(text=text))["id"]
        for p in peers: p.mark()
        a.send(cmd="delete", id=cid, back=True)
        for p in peers:
            p.expect("taken back", back(cid))
            assert text not in history_by_text(p)
        # Deleted is not taken back. That can still follow.
        plain = f"plain {tag()}"
        a.send(cmd="send_text", text=plain)
        cid = c.expect("clip", is_clip(text=plain))["id"]
        go_offline(c, b)
        a.send(cmd="delete", id=cid)
        wait_until("deleted", lambda: plain not in history_by_text(b))
        assert not any(back(cid)(e) for p in (a, b) for e in p.events)
        b.mark()
        a.send(cmd="delete", id=cid, back=True)
        b.expect("taken back after all", back(cid))
        c.restart()
        c.send(cmd="connect", host="127.0.0.1", port=b.port)
        c.expect("taken back later", back(cid), timeout=30)
        assert plain not in history_by_text(c)
    finally:
        for p in peers: p.quit()

def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--impl", action="append", default=[], help="name=command")
    ap.add_argument("--only", default="")
    ap.add_argument("--scenarios", default="", help="comma-separated subset: pair,just-copied,code,clip-receipts,transfer,files,file-recovery,merge,merge-away,merge-known,merge-removed,rejoin,add-device,mesh,readd,remote,"
                                                    "clear,clear-pins,pins,refused,rich,sensitive,fileclip,repair,text-tools,open,battery,photo,image-text,check,"
                                                    "vectors,source,folders,titles,rules,schedule,reception,backup-vectors,backup,keywords,link-pictures,"
                                                    "new-vectors,away,both-removed,whole-history,autofolders,take-back")
    ap.add_argument("--keep", action="store_true", help="keep temp state dirs")
    args = ap.parse_args()
    impls = detect()
    for spec in args.impl:
        k, _, v = spec.partition("=")
        impls[k] = v
    if args.only:
        impls = {k: v for k, v in impls.items() if k in args.only.split(",")}
    if not impls:
        print("no CLIs found; build them first (see tools/interop/README.md)"); return 2
    print("implementations:", ", ".join(f"{k}={v}" for k, v in impls.items()))
    tmp = tempfile.mkdtemp(prefix="nearclip-interop-")
    results = []
    names = list(impls.items())
    cases = []
    for (xi, xc), (yi, yc) in itertools.product(names, names):
        cases.append((f"pair-qr+sync  {xi:>6} invites {yi:<6}", scenario_pair, (xi, xc, yi, yc, tmp)))
        cases.append((f"just copied   {xi:>6} for     {yi:<6}", scenario_just_copied, (xi, xc, yi, yc, tmp)))
        cases.append((f"pair-code     {xi:>6} invites {yi:<6}", scenario_code, (xi, xc, yi, yc, tmp)))
        cases.append((f"clip receipts {xi:>6} sends   {yi:<6}", scenario_clip_receipts, (xi, xc, yi, yc, tmp)))
        cases.append((f"transfer      {xi:>6} sends   {yi:<6}", scenario_transfer, (xi, xc, yi, yc, tmp)))
        cases.append((f"files         {xi:>6} sends   {yi:<6}", scenario_files, (xi, xc, yi, yc, tmp)))
        if xi == "swift":
            cases.append((f"file recovery {xi:>6} sends   {yi:<6}", scenario_file_recovery, (xi, xc, yi, yc, tmp)))
        cases.append((f"remote        {xi:>6} meets   {yi:<6}", scenario_remote, (xi, xc, yi, yc, tmp)))
        cases.append((f"clear         {xi:>6} clears  {yi:<6}", scenario_clear, (xi, xc, yi, yc, tmp)))
        cases.append((f"clear+pins    {xi:>6} clears  {yi:<6}", scenario_clear_pins, (xi, xc, yi, yc, tmp)))
        cases.append((f"pins          {xi:>6} pins    {yi:<6}", scenario_pins, (xi, xc, yi, yc, tmp)))
        cases.append((f"refused       {xi:>6} sends   {yi:<6}", scenario_refused, (xi, xc, yi, yc, tmp)))
        cases.append((f"rich text     {xi:>6} sends   {yi:<6}", scenario_rich, (xi, xc, yi, yc, tmp)))
        cases.append((f"sensitive     {xi:>6} sends   {yi:<6}", scenario_sensitive, (xi, xc, yi, yc, tmp)))
        cases.append((f"copied files  {xi:>6} copies  {yi:<6}", scenario_fileclip, (xi, xc, yi, yc, tmp)))
        if is_old(xi) or is_old(yi):
            cases.append((f"repair        {xi:>6} rotates {yi:<6}", scenario_repair, (xi, xc, yi, yc, tmp)))
        else:
            cases.append((f"away          {xi:>6} removes {yi:<6}", scenario_away, (xi, xc, yi, yc, tmp)))
            cases.append((f"both removed  {xi:>6} and     {yi:<6}", scenario_both_removed, (xi, xc, yi, yc, tmp)))
            cases.append((f"whole history {xi:>6} for     {yi:<6}", scenario_whole_history, (xi, xc, yi, yc, tmp)))
        cases.append((f"open link     {xi:>6} asks    {yi:<6}", scenario_open, (xi, xc, yi, yc, tmp)))
        cases.append((f"battery       {xi:>6} tells   {yi:<6}", scenario_battery, (xi, xc, yi, yc, tmp)))
        cases.append((f"photo         {xi:>6} sends   {yi:<6}", scenario_photo, (xi, xc, yi, yc, tmp)))
        cases.append((f"source app    {xi:>6} sends   {yi:<6}", scenario_source, (xi, xc, yi, yc, tmp)))
        cases.append((f"reception     {xi:>6} sends   {yi:<6}", scenario_reception, (xi, xc, yi, yc, tmp)))
        cases.append((f"backup        {xi:>6} for     {yi:<6}", scenario_backup, (xi, xc, yi, yc, tmp)))
        if xi == yi:
            cases.append((f"text tools    {xi:>6}", scenario_text_tools, (xi, xc, tmp)))
            cases.append((f"vectors       {xi:>6}", scenario_vectors, (xi, xc, tmp)))
            cases.append((f"backup files  {xi:>6}", scenario_backup_vectors, (xi, xc, tmp)))
            if not is_old(xi):
                cases.append((f"new vectors   {xi:>6}", scenario_new_vectors, (xi, xc, tmp)))
    if len(names) >= 3:
        for perm in itertools.permutations(names, 3):
            cases.append(("mesh forward  " + " -> ".join(p[0] for p in perm), scenario_mesh, (list(perm), tmp)))
            cases.append(("re-add        " + " / ".join(p[0] for p in perm), scenario_readd, (list(perm), tmp)))
    elif len(names) == 2:
        cases.append(("mesh forward  " + " -> ".join([names[0][0], names[1][0], names[0][0]]), scenario_mesh, ([names[0], names[1], names[0]], tmp)))
        cases.append(("re-add        " + " / ".join([names[0][0], names[1][0], names[0][0]]), scenario_readd, ([names[0], names[1], names[0]], tmp)))
    else:
        cases.append(("mesh forward  " + names[0][0] + " x3", scenario_mesh, ([names[0]] * 3, tmp)))
        cases.append(("re-add        " + names[0][0] + " x3", scenario_readd, ([names[0]] * 3, tmp)))
    for perm in (itertools.permutations(names, 3) if len(names) >= 3 else itertools.product(names, repeat=3)):
        group = (*perm, perm[0])
        for qr in (False, True):
            title = "merge qr      " if qr else "merge code    "
            cases.append((title + " / ".join(p[0] for p in group), scenario_merge, (group, tmp, qr)))
        cases.append(("add device    " + " / ".join(p[0] for p in perm), scenario_add_device, (list(perm), tmp)))
        cases.append(("merge away    " + " / ".join(p[0] for p in group), scenario_merge_away, (group, tmp)))
        cases.append(("merge known   " + " / ".join(p[0] for p in group), scenario_merge_known, (group, tmp)))
        cases.append(("merge removed " + " / ".join(p[0] for p in group), scenario_merge_removed, (group, tmp)))
        cases.append(("rejoin        " + " / ".join(p[0] for p in perm), scenario_rejoin, (list(perm), tmp)))
        cases.append(("image text    " + " - ".join(p[0] for p in perm), scenario_image_text, (list(perm), tmp)))
        cases.append(("check         " + " / ".join(p[0] for p in perm), scenario_check, (list(perm), tmp)))
        cases.append(("folders       " + " - ".join(p[0] for p in perm), scenario_folders, (list(perm), tmp)))
        cases.append(("titles        " + " - ".join(p[0] for p in perm), scenario_titles, (list(perm), tmp)))
        cases.append(("rules         " + " - ".join(p[0] for p in perm), scenario_rules, (list(perm), tmp)))
        cases.append(("schedule      " + " - ".join(p[0] for p in perm), scenario_schedule, (list(perm), tmp)))
        cases.append(("keywords      " + " - ".join(p[0] for p in perm), scenario_keywords, (list(perm), tmp)))
        cases.append(("link pictures " + " - ".join(p[0] for p in perm), scenario_link_pictures, (list(perm), tmp)))
        if not any(is_old(p[0]) for p in perm):
            cases.append(("autofolders   " + " - ".join(p[0] for p in perm), scenario_autofolders, (list(perm), tmp)))
            cases.append(("take back     " + " - ".join(p[0] for p in perm), scenario_take_back, (list(perm), tmp)))
    if args.scenarios:
        wanted = {"merge": scenario_merge, "merge-away": scenario_merge_away, "merge-known": scenario_merge_known,
                  "merge-removed": scenario_merge_removed, "rejoin": scenario_rejoin, "add-device": scenario_add_device, "pair": scenario_pair, "code": scenario_code, "transfer": scenario_transfer, "mesh": scenario_mesh,
                  "readd": scenario_readd, "remote": scenario_remote, "files": scenario_files, "file-recovery": scenario_file_recovery, "just-copied": scenario_just_copied,
                  "clip-receipts": scenario_clip_receipts, "clear": scenario_clear, "clear-pins": scenario_clear_pins, "pins": scenario_pins,
                  "refused": scenario_refused, "rich": scenario_rich, "sensitive": scenario_sensitive,
                  "fileclip": scenario_fileclip, "repair": scenario_repair, "text-tools": scenario_text_tools, "open": scenario_open,
                  "battery": scenario_battery, "photo": scenario_photo, "image-text": scenario_image_text, "check": scenario_check,
                  "vectors": scenario_vectors, "source": scenario_source, "folders": scenario_folders, "titles": scenario_titles, "rules": scenario_rules,
                  "schedule": scenario_schedule, "reception": scenario_reception, "backup-vectors": scenario_backup_vectors, "backup": scenario_backup,
                  "keywords": scenario_keywords, "link-pictures": scenario_link_pictures, "new-vectors": scenario_new_vectors, "away": scenario_away,
                  "both-removed": scenario_both_removed, "whole-history": scenario_whole_history, "autofolders": scenario_autofolders, "take-back": scenario_take_back}
        keep = {wanted[s] for s in args.scenarios.split(",") if s in wanted}
        cases = [c for c in cases if c[1] in keep]
    failed = 0
    for title, fn, fargs in cases:
        t0 = time.time()
        try:
            fn(*fargs)
            print(f"PASS  {title}  ({time.time() - t0:.1f}s)", flush=True)
        except Exception as e:
            failed += 1
            print(f"FAIL  {title}  ({time.time() - t0:.1f}s)\n      {e}", flush=True)
    print(f"\n{len(cases) - failed}/{len(cases)} passed")
    if "proc" in _control:
        _control["proc"].stdin.close()
    if not args.keep:
        shutil.rmtree(tmp, ignore_errors=True)
    return 1 if failed else 0

if __name__ == "__main__":
    sys.exit(main())

