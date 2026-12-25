#!/usr/bin/env python3
"""The devices and the history in the pictures of the stores (promo/screens.json), made with command line peers.

Each platform has a script that shows them in its app and takes the pictures. In short:

    demo = Demo("swift", "path/to/nearclip-cli", "apple", me="phone", language="ko")
    uri = demo.invite()     # the app opens this address and joins with the whole history
    demo.first()            # round 1: the items, without folders and keywords
    demo.second()           # round 2: folders with a rule each, and keywords
    demo.quit()

The app has to run in the time zone of demo.zone (an environment variable TZ where that works): there it is afternoon, and yesterday was yesterday."""
import base64, datetime, json, struct, sys, time, uuid
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT))
from tools.interop.run import Peer, free_port, history_ids, local_uri, pair_qr, query

PLAN = json.loads((ROOT / "promo/screens.json").read_text("utf-8"))
#: What the plan calls the platform whose app is this device of this group.
PLATFORMS = {("apple", "mac"): "mac", ("apple", "phone"): "iphone", ("apple", "tablet"): "ipad",
             ("all", "work"): "windows", ("all", "phone"): "android", ("all", "tablet"): "android-tablet"}


def afternoon(now=None):
    """A time zone without daylight saving in which it is about four in the afternoon. The signs of these names are the other way round: Etc/GMT-9 is Seoul."""
    ahead = (16 - datetime.datetime.fromtimestamp(now or time.time(), datetime.timezone.utc).hour + 12) % 24 - 12
    return f"Etc/GMT{-ahead:+d}" if ahead else "Etc/GMT"


def size_of(jpeg):
    """Width and height of a JPEG."""
    data, at = Path(jpeg).read_bytes(), 2
    while data[at + 1] not in (0xC0, 0xC1, 0xC2):
        at += 2 + struct.unpack(">H", data[at + 2:at + 4])[0]
    height, width = struct.unpack(">HH", data[at + 5:at + 9])
    return width, height


class Demo:
    def __init__(self, impl, command, group, me, language, name=None):
        """The devices of a group without the app, which is `me`: "mac", "work", "phone" or "tablet". `name`: what the app calls itself, when that is not the name in the plan."""
        self.texts, self.me = PLAN["texts"][language], me
        self.names, self.devices = dict(self.texts[group]), PLAN["groups"][group]
        self.apps = {**self.texts["apps"], **PLAN["apps"][group]}
        # In the pictures of some platforms an item is from another device.
        self.items = [item | item.get("on", {}).get(PLATFORMS[group, me], {}) for item in PLAN["items"]]
        self.name = name or self.names[me]
        self.zone = afternoon()
        # The port stays the same when a peer starts again, so the others find it at once.
        self.peers = {role: Peer(impl, f"{command} --platform {device['platform']}" + (f" --model '{device['model']}'" if "model" in device else ""), self.names[role], port=free_port())
                      for role, device in self.devices.items() if role != me}
        self.host, *others = self.peers.values()
        for peer in others:
            pair_qr(self.host, peer)
        self.ids = {role: peer.id for role, peer in self.peers.items()}
        self.clips = {}
        self.battery()

    def battery(self):
        for role, peer in self.peers.items():
            if "battery" in self.devices[role]:
                peer.send(cmd="battery", level=self.devices[role]["battery"], charging=False)

    def text(self, item):
        return item.get("url") or item.get("text") or self.texts["items"][item["id"]]

    def invite(self, address="127.0.0.1"):
        """The address that lets the app join. It is good for half an hour."""
        self.host.mark()
        self.host.send(cmd="ticket")
        return local_uri(self.host.expect("ticket", lambda e: e.get("ev") == "ticket")["uri"]).replace("127.0.0.1", address)

    def joined(self, timeout=120):
        """Waits until the app is a member."""
        self.ids[self.me] = self.host.expect("the app", lambda e: e.get("ev") == "paired" and e.get("peer") not in self.ids.values(), timeout)["peer"]
        return self.ids[self.me]

    def moment(self, item, now):
        """When an item was copied, in milliseconds."""
        if "days" not in item:
            return int((now - item["minutes"] * 60) * 1000)
        here = datetime.timezone(datetime.timedelta(hours=-int(self.zone.removeprefix("Etc/GMT") or 0)))
        day = datetime.datetime.fromtimestamp(now, here).date() - datetime.timedelta(item["days"])
        return int(datetime.datetime.combine(day, datetime.time.fromisoformat(item["time"]), here).timestamp() * 1000)

    def first(self):
        """Round 1. The items are stored by one peer in the name of the devices they are from. It starts again, and the others get them as what they missed."""
        if self.me not in self.ids:
            self.joined()
        now, filling = time.time(), []
        for item in self.items:
            fill = {"ts": self.moment(item, now), "src": self.ids[item["from"]]}
            if item.get("kind") == "image":
                path = ROOT / item["file"]
                fill |= dict(zip(("path", "mime", "w", "h"), (str(path), "image/jpeg", *size_of(path))))
            else:
                fill["text"] = self.text(item)
            if item.get("app"):
                fill["app"] = self.apps[item["app"]]
            filling.append(fill)
        ids = query(self.host, "fill", "filled", items=filling)["ids"]
        self.clips = {item["id"]: clip for item, clip in zip(self.items, ids)}
        for item in self.items:
            if item.get("kind") == "link":
                self.host.send(cmd="title", id=self.clips[item["id"]], title=self.texts["items"][item["id"]])
                self.host.send(cmd="link_picture", id=self.clips[item["id"]], data=base64.b64encode((ROOT / item["picture"]).read_bytes()).decode())
        history_ids(self.host)
        self.again()

    def again(self):
        """Ends the connections of the first peer and opens them again."""
        self.host.restart()
        self.battery()
        for role in self.ids:
            self.host.expect(f"'{role}' again", lambda e: e.get("ev") == "peer_up" and e.get("id") == self.ids[role] or self.ids[role] == self.host.id, 60)

    def is_up(self, peer):
        """Whether the app has a connection with this peer."""
        told = [e["ev"] for e in list(peer.events) if e.get("ev") in ("peer_up", "peer_down") and e.get("id") == self.ids[self.me]]
        return told[-1:] == ["peer_up"]

    def connect(self, host, port, timeout=60):
        """Connects all peers with the app, which listens there. They do not look for anybody themselves."""
        end = time.time() + timeout
        while missing := [peer for peer in self.peers.values() if not self.is_up(peer)]:
            if time.time() > end:
                raise AssertionError(f"not connected: {[peer.name for peer in missing]}")
            for peer in missing:
                peer.send(cmd="connect", host=host, port=port)
            time.sleep(2)
        self.battery()

    def second(self):
        """Round 2. A folder that comes with a rule is closed at first, so each gets one before its items go in."""
        folders = {}
        for item in self.items:
            if "folder" in item:
                folders.setdefault(item["folder"], []).append(self.clips[item["id"]])
        rules = {"accounts": {"words": [self.texts["items"]["account"].splitlines()[0]]}, "colors": {"kinds": ["color"]}, "contacts": {"kinds": ["phone"]},
                 "receipts": {"words": [self.texts["items"]["receipt"].split(" ")[0]]}}
        for name, clips in folders.items():
            self.host.send(cmd="autofolder", rule={"id": str(uuid.uuid4()), "folder": self.texts["folders"][name], **rules[name]})
        for name, clips in folders.items():
            for clip in clips:
                self.host.send(cmd="pin", id=clip, pinned=True)
            self.host.send(cmd="folder", ids=clips, name=self.texts["folders"][name])
        for item in self.items:
            if item.get("keywords"):
                self.host.send(cmd="keywords", ids=[self.clips[item["id"]]], words=self.texts["keywords"])
        history_ids(self.host)

    def missing(self, peer, second=False):
        """What this peer does not have yet. With `second` also the folders and keywords of round 2."""
        there = {clip["id"]: clip for clip in history_ids(peer)}
        def lacks(item):
            clip = there.get(self.clips[item["id"]])
            return (clip is None or item.get("kind") == "link" and not clip.get("title") or second and "folder" in item and (not clip.get("pinned") or clip.get("folder") != self.texts["folders"][item["folder"]])
                    or second and item.get("keywords") and not clip.get("keywords"))
        return [item["id"] for item in self.items if lacks(item)]

    def wait_for(self, peer, second=False, timeout=60):
        """Until this peer has everything."""
        end = time.time() + timeout
        while missing := self.missing(peer, second):
            if time.time() > end:
                raise AssertionError(f"{peer.name} does not have {missing}")
            time.sleep(0.5)

    def code(self):
        """The verification code from the phone."""
        self.peers["phone"].send(cmd="send_text", text=self.texts["code"], otp=True)

    def quit(self):
        for peer in self.peers.values():
            peer.quit()
