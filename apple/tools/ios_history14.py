#!/usr/bin/env python3
"""1.4 history surfaces on the iOS simulator (DESIGN.md §7, PROTOCOL.md §12).

Runs a CLI peer ("MacBook Pro") and the UI test NearclipFlowTests/testHistoryAdditions, which pairs through the
peer's link. Once paired, the peer saves a snippet and sends a card number, a formatted text and a copied batch of two
files. The test checks the masked card number and Show, a new snippet, the batch row with Receive and the new settings,
and saves screenshots.

  python3 apple/tools/ios_history14.py --sim <udid> [--lang ko] [--dd <derived data>]
"""
import argparse, base64, os, shlex, subprocess, sys, tempfile, time

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
sys.path.insert(0, ROOT)
from tools.interop.run import Peer, local_uri

CLI = os.path.join(ROOT, "apple/NearclipKit/.build/debug/nearclip-cli")


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--lang", default="en")
    ap.add_argument("--sim", required=True)
    ap.add_argument("--dd", default=os.path.join(ROOT, "apple/build/dd"))
    args = ap.parse_args()
    base = tempfile.mkdtemp(prefix="nearclip-ios-history14-")
    shots = os.path.join(base, "shots")
    files = []
    for name, size in (("Quarterly report.pdf", 180_000), ("Photos.zip", 1_200_000)):
        path = os.path.join(base, name)
        with open(path, "wb") as f:
            f.write(os.urandom(size))
        files.append(path)
    mac = Peer("swift", shlex.quote(CLI) + " --platform mac", "MacBook Pro", state=os.path.join(base, "mac"))
    mac.send(cmd="ticket")
    link = local_uri(mac.expect("ticket", lambda e: e.get("ev") == "ticket")["uri"])
    env = dict(os.environ, TEST_RUNNER_NC_PAIR_LINK=link, TEST_RUNNER_NC_SHOTS=shots, TEST_RUNNER_NC_LANG=args.lang)
    cmd = ["xcodebuild", "test", "-project", os.path.join(ROOT, "apple/Nearclip.xcodeproj"), "-scheme", "NearclipiOS",
           "-derivedDataPath", args.dd, "-destination", f"id={args.sim}",
           "-only-testing:NearclipiOSUITests/NearclipFlowTests/testHistoryAdditions",
           "-test-timeouts-enabled", "YES", "-maximum-test-execution-time-allowance", "420"]
    log = open(os.path.join(base, "xcodebuild.log"), "w")
    test = subprocess.Popen(cmd, env=env, stdout=log, stderr=subprocess.STDOUT)
    print("state", base, flush=True)
    try:
        mac.expect("paired", lambda e: e.get("ev") == "paired", 400)
        phone = mac.expect("peer up", lambda e: e.get("ev") == "peer_up", 60)["id"]
        print("paired with the iPhone", flush=True)
        time.sleep(3)
        mac.send(cmd="snippet", text="Office: 1 Infinite Loop, Cupertino")
        mac.send(cmd="send_text", text="4242 4242 4242 4242")
        rtf = base64.urlsafe_b64encode(b"{\\rtf1\\ansi {\\b Formatted} hello}").decode().rstrip("=")
        mac.send(cmd="send_text", text="Formatted hello", html="<b>Formatted</b> hello", rtf=rtf)
        mac.mark()
        mac.send(cmd="copy_files", paths=files)
        queued = mac.expect("batch queued", lambda e: e.get("ev") == "batch_queued")
        assert len(queued["ids"]) == 2, queued
        print("copied batch", queued["batch"], "offered to", phone, flush=True)
    except AssertionError as e:
        print("peer:", e, flush=True)
    rc = test.wait()
    mac.mark()
    mac.send(cmd="list_files")
    listed = mac.expect("files", lambda e: e.get("ev") == "files", 10)["files"]
    print("sender sees", sorted(f["status"] for f in listed), flush=True)
    print("xcodebuild exit", rc, "shots", shots, flush=True)
    os.system(f"grep -E 'Test Case|error:|failed|passed' {shlex.quote(os.path.join(base, 'xcodebuild.log'))} | tail -8")
    mac.quit()


if __name__ == "__main__":
    main()
