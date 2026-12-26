import hashlib
import os
import sys
import tempfile
import types
import unittest
from pathlib import Path
from unittest.mock import patch

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
sys.modules.setdefault("jwt", types.ModuleType("jwt"))  # only signs the requests, and there are none here
import appstore_listing


class Connect:
    """The part of App Store Connect with the pictures of one language."""
    dry_run = False

    def __init__(self, display=None, pictures=()):
        self.sets = {"set": display} if display else {}
        self.pictures = {str(n): {"id": str(n), "attributes": {"fileName": name, "sourceFileChecksum": hashlib.md5(data).hexdigest(), "assetDeliveryState": {"state": state}}}
                         for n, (name, data, state) in enumerate(pictures)}
        self.order, self.changes, self.refusals, self.lost = list(self.pictures), [], [], []

    def call(self, method, path, body=None, params=None):
        kind, *rest = path.strip("/").split("/")
        if method == "GET" and kind == "appStoreVersionLocalizations":
            return {"data": [{"id": i, "attributes": {"screenshotDisplayType": d}} for i, d in self.sets.items()]}
        if method == "GET" and kind == "appScreenshotSets":
            return {"data": [self.pictures[i] for i in self.order]}
        if method == "GET":
            return {"data": self.pictures[rest[0]]}
        self.changes.append((method, path))
        if path.endswith("/relationships/appScreenshots") and self.refusals:
            raise appstore_listing.ApiError("refused", self.refusals.pop())
        if method == "DELETE":
            del self.pictures[rest[0]]
            self.order.remove(rest[0])
        elif path == "/appScreenshotSets":
            self.sets["new"] = body["data"]["attributes"]["screenshotDisplayType"]
            return {"data": {"id": "new"}}
        elif path == "/appScreenshots":
            made = str(100 + len(self.pictures))
            self.pictures[made] = {"id": made, "attributes": body["data"]["attributes"] | {"uploadOperations": [{"offset": 0, "length": 2}, {"offset": 2, "length": 9}]}}
            if body["data"]["attributes"]["fileName"] in self.lost:
                self.lost.remove(body["data"]["attributes"]["fileName"])
            else:
                self.order.append(made)
            return {"data": self.pictures[made]}
        elif path.endswith("/relationships/appScreenshots"):
            self.order = [picture["id"] for picture in body["data"]]
        elif kind == "appScreenshots":
            self.pictures[rest[0]]["attributes"] |= body["data"]["attributes"] | {"assetDeliveryState": {"state": "COMPLETE"}}
        return {"data": {}}


class PicturesTest(unittest.TestCase):
    def setUp(self):
        self.root = Path(tempfile.mkdtemp())
        self.sent = []

    def files(self, **contents):
        for name, data in contents.items():
            (self.root / f"{name}.png").write_bytes(data)
        return sorted(self.root.glob("*.png"))

    def set(self, connect, files):
        with patch.object(appstore_listing, "send", lambda operation, data: self.sent.append(data[operation["offset"]:operation["offset"] + operation["length"]])):
            return appstore_listing.set_pictures(connect, {"id": "l"}, "APP_DESKTOP", files)

    def names(self, connect):
        return [connect.pictures[i]["attributes"]["fileName"] for i in connect.order]

    def test_a_new_set_gets_the_pictures_in_their_order(self):
        connect = Connect()
        self.assertEqual(self.set(connect, self.files(a=b"first", b=b"second")), 2)
        self.assertEqual((connect.sets, self.names(connect)), ({"new": "APP_DESKTOP"}, ["a.png", "b.png"]))
        self.assertEqual(self.sent, [b"fi", b"rst", b"se", b"cond"])
        self.assertEqual([p["attributes"]["sourceFileChecksum"] for p in connect.pictures.values()], [hashlib.md5(d).hexdigest() for d in (b"first", b"second")])

    def test_what_is_there_stays_and_the_rest_goes(self):
        connect = Connect("APP_DESKTOP", [("old.png", b"old", "COMPLETE"), ("b.png", b"second", "COMPLETE"), ("a.png", b"first", "FAILED")])
        self.assertEqual(self.set(connect, self.files(a=b"first", b=b"second")), 1)
        self.assertEqual(self.names(connect), ["a.png", "b.png"])
        self.assertIn("1", connect.order)
        connect.changes = []
        self.assertEqual(self.set(connect, self.files()), 0)
        self.assertEqual(connect.changes, [], "nothing changes the second time")

    def test_the_order_is_set_again_while_the_set_still_changes(self):
        files = self.files(a=b"first", b=b"second")
        with patch.object(appstore_listing.time, "sleep"):
            connect = Connect("APP_DESKTOP", [("b.png", b"second", "COMPLETE")])
            connect.refusals = [409, 409]
            self.assertEqual(self.set(connect, files), 1)
            self.assertEqual(self.names(connect), ["a.png", "b.png"])
            for refusals in ([422], [409] * 100):
                connect = Connect("APP_DESKTOP", [("b.png", b"second", "COMPLETE")])
                connect.refusals = refusals
                with self.assertRaises(SystemExit):
                    self.set(connect, files)

    def test_a_picture_that_does_not_get_into_the_set_is_sent_again(self):
        files = self.files(a=b"first", b=b"second", c=b"third")
        with patch.object(appstore_listing.time, "sleep"):
            connect = Connect()
            connect.lost = ["b.png"]
            self.assertEqual(self.set(connect, files), 4)
            self.assertEqual(self.names(connect), ["a.png", "b.png", "c.png"])
            connect = Connect()
            connect.lost = ["b.png"] * 9
            with self.assertRaises(SystemExit):
                self.set(connect, files)

    def test_an_order_that_is_right_already_stays(self):
        connect = Connect("APP_DESKTOP", [("a.png", b"first", "COMPLETE")])
        self.assertEqual(self.set(connect, self.files(a=b"first", b=b"second")), 1)
        self.assertEqual(self.names(connect), ["a.png", "b.png"])
        self.assertFalse([path for _, path in connect.changes if path.endswith("/relationships/appScreenshots")])

    def test_too_many_pictures_are_an_error(self):
        with self.assertRaises(SystemExit):
            self.set(Connect(), [self.root / "x.png"] * 11)

    def test_the_folder_of_a_language(self):
        (self.root / "mac/zh-Hans").mkdir(parents=True)
        (self.root / "mac/es").mkdir()
        for name in ("mac/zh-Hans/02-b.png", "mac/zh-Hans/01-a.png", "mac/es/01-a.png"):
            (self.root / name).write_bytes(b"x")
        self.assertEqual([p.name for p in appstore_listing.pictures(self.root, "mac", "zh-Hans")], ["01-a.png", "02-b.png"])
        self.assertEqual(len(appstore_listing.pictures(self.root, "mac", "es-MX")), 1)
        self.assertEqual(appstore_listing.pictures(self.root, "mac", "ja") + appstore_listing.pictures(None, "mac", "ja"), [])


class TextsTest(unittest.TestCase):
    def test_only_what_differs_is_sent(self):
        texts = {"descriptionIOS": "phone", "descriptionMac": "mac", "keywords": "k", "promotionalText": "p"}
        connect = Connect()
        known = {"id": "l", "attributes": {"description": "mac", "keywords": "k", "promotionalText": "before"}}
        self.assertEqual(appstore_listing.set_texts(connect, known, texts, "MAC_OS"), ["promotionalText"])
        self.assertEqual(appstore_listing.set_texts(connect, known | {"attributes": {"description": "mac", "keywords": "k", "promotionalText": "p"}}, texts, "MAC_OS"), [])
        self.assertEqual(len(connect.changes), 1)


if __name__ == "__main__":
    unittest.main()
