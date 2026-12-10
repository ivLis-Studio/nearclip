#!/usr/bin/env python3
"""1.4 on the Mac (DESIGN.md §7, PROTOCOL.md §12) with an isolated copy of the app.

Runs the Debug build with its own state directory, port 45900, defaults suite and a private pasteboard, so the
Nearclip you use is untouched, and pairs three CLI peers. Through the private pasteboard and the peers it checks that
a formatted clip comes in with its HTML and RTF and a formatted copy goes out with them, that copied files go out as
one batch (a folder as .zip) and that a batch from another computer lands on the pasteboard as files marked as
Nearclip's own. Then a peer that was away misses a key rotation, and the app draws the panel and the changed Settings
pages into PNGs itself (NC_SNAPSHOT, Debug builds; no screen recording needed).

  python3 apple/tools/mac_history14.py --dd /tmp/nc-dd-main --out /tmp/nc-mac14 [--lang ko]

Needs the Debug build of the Nearclip scheme in --dd.
"""
import argparse, json, os, shlex, subprocess, sys, tempfile, time, uuid

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
sys.path.insert(0, ROOT)
from tools.interop.run import Peer, local_uri

CLI = shlex.quote(os.path.join(ROOT, "apple/NearclipKit/.build/debug/nearclip-cli"))
PASTEBOARD = "studio.ivlis.nearclip.history14-pasteboard"


class App:
    def __init__(self, base, binary, lang):
        self.base, self.binary, self.lang, self.proc = base, binary, lang, None
        self.state = os.path.join(base, "mac")
        self.ticket = os.path.join(base, "ticket.txt")
        self.suite = "studio.ivlis.nearclip.history14-" + lang

    def start(self, show, snapshot=None):
        env = dict(os.environ, NC_STATE_DIR=self.state, NC_PORT="45900", NC_SHOW=show, NC_TICKET_FILE=self.ticket,
                   NC_DEFAULTS_SUITE=self.suite, NC_PASTEBOARD=PASTEBOARD)
        if snapshot:
            env["NC_SNAPSHOT"] = snapshot
        locales = {"ko": "ko_KR", "ja": "ja_JP", "zh-Hans": "zh_CN", "zh-Hant": "zh_TW", "es": "es_ES", "de": "de_DE"}
        args = [self.binary, "-AppleLanguages", f"({self.lang})", "-AppleLocale", locales.get(self.lang, "en_US")]
        self.proc = subprocess.Popen(args, env=env, stdout=open(os.path.join(self.base, "app.log"), "a"), stderr=subprocess.STDOUT)

    def stop(self):
        if self.proc and self.proc.poll() is None:
            self.proc.terminate()
            self.proc.wait(10)


def wait_file(path, timeout=30, other_than=None):
    end = time.time() + timeout
    while time.time() < end:
        if os.path.exists(path):
            s = open(path).read().strip()
            if s and s != other_than:
                return s
        time.sleep(0.2)
    raise SystemExit(f"no {path}")


def read_pasteboard(tool, check, what, timeout=30):
    end = time.time() + timeout
    out = ""
    while time.time() < end:
        out = subprocess.run([tool, PASTEBOARD, "read"], capture_output=True, text=True).stdout
        if check(out):
            print("ok:", what, flush=True)
            return out
        time.sleep(0.3)
    raise SystemExit(f"{what}: pasteboard holds\n{out}")


def wait_snapshot(path, timeout=20):
    end = time.time() + timeout
    while time.time() < end:
        if os.path.exists(path) and os.path.getsize(path) > 0:
            time.sleep(0.3)
            print("captured", path, flush=True)
            return
        time.sleep(0.2)
    raise SystemExit(f"no snapshot {path}")


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--dd", default=os.path.join(ROOT, "apple/build/dd"))
    ap.add_argument("--lang", choices=["en", "ko", "ja", "zh-Hans", "zh-Hant", "es", "de"], default="en")
    ap.add_argument("--out", required=True)
    args = ap.parse_args()
    out = os.path.abspath(args.out)
    os.makedirs(out, exist_ok=True)
    base = tempfile.mkdtemp(prefix="nearclip-mac-history14-")
    tools = {}
    for name in ("pbtest",):
        tools[name] = os.path.join(base, name)
        subprocess.run(["swiftc", "-O", "-o", tools[name], os.path.join(ROOT, f"apple/tools/{name}.swift")], check=True)
    app = App(base, os.path.join(args.dd, "Build/Products/Debug/Nearclip.app/Contents/MacOS/Nearclip"), args.lang)
    subprocess.run(["defaults", "delete", app.suite], capture_output=True)
    os.makedirs(app.state, exist_ok=True)
    with open(os.path.join(app.state, "state.json"), "w") as f:
        json.dump({"deviceId": str(uuid.uuid4()), "deviceName": "MacBook Pro", "groupId": str(uuid.uuid4()),
                   "joinedAt": int(time.time() * 1000), "members": [], "endpoints": {}, "lastSeen": {}, "tombstones": {}}, f)
    app.start("add")
    peers = {
        "phone": Peer("swift", CLI + " --platform ios", "iPhone", state=os.path.join(base, "phone")),
        "mini": Peer("swift", CLI + " --platform mac", "Mac mini", state=os.path.join(base, "mini")),
        "pad": Peer("swift", CLI + " --platform ios", "iPad", state=os.path.join(base, "pad")),
    }
    phone, mini, pad = peers["phone"], peers["mini"], peers["pad"]
    try:
        last = None
        for p in peers.values():
            uri = wait_file(app.ticket, other_than=last)
            last = uri
            p.send(cmd="pair_qr", uri=local_uri(uri))
            p.expect("paired", lambda e: e.get("ev") == "paired", 30)
            time.sleep(0.8)
        time.sleep(2)
        mini.send(cmd="snippet", text="Wi-Fi: Nearclip-Guest / 2026guest")
        phone.send(cmd="send_text", text="4242 4242 4242 4242")
        # Clips from two devices at once are ordered by when they arrive; let the card come in first.
        read_pasteboard(tools["pbtest"], lambda o: "text: 4242 4242 4242 4242" in o, "a live clip is written to the clipboard")
        time.sleep(0.5)
        rtf = os.path.join(base, "copy.rtf")
        with open(rtf, "wb") as f:
            f.write(b"{\\rtf1\\ansi {\\b Bold} from the Mac}")
        import base64
        pad.send(cmd="send_text", text="Formatted hello", html="<b>Formatted</b> hello",
                 rtf=base64.urlsafe_b64encode(b"{\\rtf1\\ansi {\\b Formatted} hello}").decode().rstrip("="))
        read_pasteboard(tools["pbtest"], lambda o: "text: Formatted hello" in o and "html: <b>Formatted</b>" in o and "rtf bytes:" in o,
                        "a formatted clip is written with its HTML and RTF")
        time.sleep(1)
        for p in peers.values():
            p.mark()
        subprocess.run([tools["pbtest"], PASTEBOARD, "write-rich", "Bold from the Mac", "<b>Bold</b> from the Mac", rtf], check=True)
        ev = mini.expect("formatted copy", lambda e: e.get("ev") == "clip" and e.get("text") == "Bold from the Mac", 15)
        assert ev.get("html") == "<b>Bold</b> from the Mac" and ev.get("rtf"), ev
        print("ok: a formatted copy goes out with its HTML and RTF", flush=True)

        folder = os.path.join(base, "Project")
        os.makedirs(os.path.join(folder, "src"), exist_ok=True)
        for rel, size in (("README.md", 2_000), ("src/main.swift", 40_000)):
            with open(os.path.join(folder, rel), "wb") as f:
                f.write(os.urandom(size))
        notes = os.path.join(base, "Notes.txt")
        with open(notes, "w") as f:
            f.write("Copied in Finder\n")
        mini.mark()
        subprocess.run([tools["pbtest"], PASTEBOARD, "write-files", folder, notes], check=True)
        batch = mini.expect("copied batch", lambda e: e.get("ev") == "file_batch", 60)
        assert sorted(f["name"] for f in batch["files"]) == ["Notes.txt", "Project.zip"], batch
        print("ok: copied files go out as one batch, the folder as Project.zip", flush=True)

        sent = []
        for name, size in (("Invoice.pdf", 120_000), ("Diagram.png", 300_000)):
            path = os.path.join(base, name)
            with open(path, "wb") as f:
                f.write(os.urandom(size))
            sent.append(path)
        mini.send(cmd="copy_files", paths=sent)
        read_pasteboard(tools["pbtest"], lambda o: o.count("file: ") == 2 and "Invoice.pdf" in o and "studio.ivlis.nearclip.marker" in o,
                        "a batch from another computer is on the pasteboard as files", 60)

        # A device that is away when the key changes needs pairing again (after the 30 s grace period).
        phone.quit()
        pad.mark()
        mini.send(cmd="remove", peer=pad.id)
        pad.expect("removed", lambda e: e.get("ev") == "left", 30)
        time.sleep(35)
        for show, name in [("panel", "panel.png"), ("settings:devices", "devices.png"), ("settings:general", "general.png"),
                           ("settings:privacy", "privacy.png"), ("settings:history", "history.png")]:
            app.stop()
            mini.mark()
            shot = os.path.join(out, name)
            if os.path.exists(shot):
                os.remove(shot)
            app.start(show, snapshot=shot)
            try:
                mini.expect("reconnect", lambda e: e.get("ev") == "peer_up", 30)
            except AssertionError:
                pass
            wait_snapshot(shot)
    finally:
        app.stop()
        for p in peers.values():
            p.quit()
        subprocess.run(["defaults", "delete", app.suite], capture_output=True)
    print("state", base, "shots", out, sorted(os.listdir(out)), flush=True)


if __name__ == "__main__":
    main()
