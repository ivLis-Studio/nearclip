#!/usr/bin/env python3
"""A device is updated: it opens with the new version what the old one has stored. Nothing it had may be lost, and it stays connected without being paired again.
Then somebody goes back to the old version for a while, and updates again.

    python3 tools/interop/updown.py --peer <new CLI> --engine swift=<old CLI>,<new CLI> [--engine kotlin=…,… …]
"""
import argparse, base64, os, shutil, sys, tempfile, time

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from run import Peer, history_ids, pair_qr, query, wait_until

PNG = base64.b64decode("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==")
# What only one of the two versions says about an item.
LEFT_OUT = {"size", "bytes"}

def by_id(peer): return {c["id"]: c for c in history_ids(peer)}

def meet(x, y):
    """The updated device finds the other one, as after every start. It may have done that by itself already."""
    x.send(cmd="connect", host="127.0.0.1", port=y.port)
    wait_until("the other device", lambda: any(e.get("ev") == "peer_up" and e.get("id") == y.id for e in x.events), timeout=30)

def same(what, before, after, keys=None):
    a, b = ({c["id"]: c for c in clips} for clips in (before, after))
    wrong = []
    for id in a.keys() | b.keys():
        x, y = a.get(id), b.get(id)
        shared = (x.keys() & y.keys() if x and y else set()) - LEFT_OUT
        if x is None or y is None or any(x[k] != y[k] for k in shared) or any(x.get(k) and k not in y for k in x.keys() - LEFT_OUT): wrong.append(f"{x} -> {y}")
    assert not wrong, f"{what}:\n        " + "\n        ".join(wrong[:5])
    assert [c["id"] for c in before] == [c["id"] for c in after], f"{what}: another order"

def run(engine, old, new, peer):
    root = tempfile.mkdtemp(prefix="nearclip-updown-")
    state = os.path.join(root, "x")
    os.mkdir(state)
    y = Peer("peer", peer, "Other", state=tempfile.mkdtemp(dir=root))
    x = Peer("old", old, "Updated", state=state)
    def text(p, t, **more):
        p.send(cmd="send_text", text=t, **more)
        wait_until(t, lambda: all(any(c.get("text") == t for c in history_ids(q)) for q in (x, y)))
        return next(c["id"] for c in history_ids(x) if c.get("text") == t)
    try:
        pair_qr(x, y)
        account, link = text(x, "국민은행 000000-00-000000", app="Notes"), text(y, "https://ko.wikipedia.org/wiki/%ED%81%B4%EB%A6%BD", app="Safari")
        text(x, "rich", html="<b>rich</b>" + "<i>text</i>" * 400); text(y, "4242 4242 4242 4242"); text(y, "long " + "글자" * 9000)
        gone = text(x, "deleted before the update")
        x.send(cmd="delete", id=gone)
        x.send(cmd="title", id=link, title="클립 - 위키백과")
        x.send(cmd="link_picture", id=link, data=base64.b64encode(b"\xff\xd8\xff\xe0" + bytes(200)).decode())
        x.send(cmd="keywords", ids=[account], words=["계좌", "은행"])
        reply = query(x, "snippet", "snippet", text="Kind regards")["id"]
        x.send(cmd="folder", ids=[reply], name="Work")
        def settled(p):
            h = by_id(p)
            return h[link].get("title") and h[account].get("keywords") and h.get(reply, {}).get("folder") and gone not in h
        wait_until("all of it on both", lambda: settled(x) and settled(y))
        file = os.path.join(root, "a.png")
        with open(file, "wb") as f: f.write(PNG)
        n = len(history_ids(y))
        x.send(cmd="send_image", path=file, mime="image/png")
        wait_until("image", lambda: len(history_ids(y)) > n)
        for i in range(60): x.send(cmd="send_text", text=f"entry {i}")
        wait_until("sixty more", lambda: len(history_ids(y)) == n + 61)
        first, members = history_ids(x), {m["id"] for m in query(x, "members", "members")["members"]}
        x.quit()
        shutil.copytree(state, os.path.join(root, "as-it-was"))

        x = Peer("new", new, "Updated", state=state)
        same("the new version shows what the old one had", first, history_ids(x))
        assert {m["id"] for m in query(x, "members", "members")["members"]} == members, "other members"
        print("  ok  the new version shows what the old one had")
        meet(x, y)
        after = text(y, "after the update"); text(x, "and back")
        assert gone not in by_id(x), "a deleted item is back"
        x.send(cmd="delete", id=after)
        wait_until("deleted", lambda: after not in by_id(x) and after not in by_id(y))
        x.send(cmd="autofolder", rule={"id": "6fa459ea-ee8a-4ca4-894e-db77e160355e", "at": 1, "folder": "Links", "kinds": ["link"]})
        text(x, "https://example.com/sorted")
        wait_until("sorted", lambda: any(c.get("folder") == "Links" for c in history_ids(y)))
        second = history_ids(x)
        x.restart()
        same("the new version again", second, history_ids(x))
        print("  ok  it is connected without being paired again, and keeps what is new")
        x.quit()

        # Nobody has to do this, but it must not harm anything.
        x = Peer("old", old, "Updated", state=state)
        assert {m["id"] for m in query(x, "members", "members")["members"]} == members, "other members in the old version"
        meet(x, y)
        text(x, "from the old version"); text(y, "to the old version")
        time.sleep(1)
        kept = by_id(y)
        assert all(c["id"] in kept for c in second), "going back to the old version took something away from the other device"
        x.quit()
        x = Peer("new", new, "Updated", state=state)
        meet(x, y)
        wait_until("the same on both", lambda: by_id(x).keys() == by_id(y).keys(), timeout=40)
        lost = [c for c in second if c["id"] not in by_id(x)]
        assert not lost, f"lost: {lost[:3]}"
        assert after not in by_id(x) and gone not in by_id(x), "a deleted item is back"
        print("  ok  going back to the old version and updating again loses nothing")
    finally:
        x.quit(); y.quit()

def main():
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("--peer", required=True)
    p.add_argument("--engine", action="append", required=True)
    failed = 0
    args = p.parse_args()
    for spec in args.engine:
        name, paths = spec.split("=", 1)
        old, new = paths.split(",")
        print(name, flush=True)
        try: run(name, old, new, args.peer)
        except AssertionError as e:
            failed += 1
            print("  FAIL", e)
    return failed

if __name__ == "__main__": sys.exit(main())
