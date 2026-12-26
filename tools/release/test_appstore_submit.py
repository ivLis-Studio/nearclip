import json
import os
import sys
import tempfile
import types
import unittest
from unittest.mock import patch

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
sys.modules.setdefault("jwt", types.ModuleType("jwt"))  # only signs the requests, and there are none here
import appstore_submit


class Connect:
    """The part of App Store Connect that ensure_version talks to."""
    dry_run = False

    def __init__(self, *versions):
        self.versions = {str(i): {"id": str(i), "attributes": {"versionString": name, "appStoreState": state}}
                         for i, (name, state) in enumerate(versions)}
        self.changes = []

    def call(self, method, path, body=None, params=None):
        params = params or {}
        if method == "GET" and path.endswith("/appStoreVersions"):
            wanted = params.get("filter[versionString]")
            return {"data": [v for v in self.versions.values() if wanted in (None, v["attributes"]["versionString"])]}
        if method == "GET" and path == "/reviewSubmissions":
            waiting = any(v["attributes"]["appStoreState"] == "WAITING_FOR_REVIEW" for v in self.versions.values())
            return {"data": [{"id": "s"}] if waiting else []}
        if method == "GET":
            return {"data": self.versions[path.rsplit("/", 1)[-1]]}
        attributes = body["data"]["attributes"]
        self.changes.append((method, path, attributes))
        if path == "/reviewSubmissions/s":
            for v in self.versions.values():
                if v["attributes"]["appStoreState"] == "WAITING_FOR_REVIEW":
                    v["attributes"]["appStoreState"] = "DEVELOPER_REJECTED"
        elif method == "PATCH":
            self.versions[path.rsplit("/", 1)[-1]]["attributes"].update(attributes)
        return {"data": {"id": "new"}}


@patch("builtins.print")
class EnsureVersionTest(unittest.TestCase):
    def ensure(self, connect, **options):
        return appstore_submit.ensure_version(connect, "app", "IOS", "1.7.0", **options)

    def test_creates_a_version_when_none_is_on_its_way(self, _):
        connect = Connect(("1.6.0", "READY_FOR_SALE"), ("1.5.0", "REPLACED_WITH_NEW_VERSION"))
        self.assertEqual(self.ensure(connect), "new")
        self.assertEqual([c[:2] for c in connect.changes], [("POST", "/appStoreVersions")])

    def test_uses_the_version_that_is_there(self, _):
        connect = Connect(("1.7.0", "PREPARE_FOR_SUBMISSION"), ("1.6.0", "READY_FOR_SALE"))
        self.assertEqual(self.ensure(connect), "0")
        self.assertEqual(connect.changes, [])

    def test_a_rejected_version_becomes_this_one(self, _):
        connect = Connect(("1.6.0", "REJECTED"), ("1.5.0", "READY_FOR_SALE"))
        self.assertEqual(self.ensure(connect), "0")
        self.assertEqual(connect.changes, [("PATCH", "/appStoreVersions/0", {"versionString": "1.7.0"})])

    def test_a_waiting_version_is_only_taken_back_when_asked(self, _):
        connect = Connect(("1.6.0", "WAITING_FOR_REVIEW"), ("1.5.0", "READY_FOR_SALE"))
        with self.assertRaises(SystemExit):
            self.ensure(connect)
        self.assertEqual(connect.changes, [])
        self.assertEqual(self.ensure(connect, replace_waiting=True), "0")
        self.assertEqual(connect.changes, [("PATCH", "/reviewSubmissions/s", {"canceled": True}),
                                           ("PATCH", "/appStoreVersions/0", {"versionString": "1.7.0"})])

    def test_a_version_in_review_is_left_alone(self, _):
        for state in ("IN_REVIEW", "PENDING_DEVELOPER_RELEASE", "PROCESSING_FOR_APP_STORE"):
            connect = Connect(("1.6.0", state), ("1.5.0", "READY_FOR_SALE"))
            with self.assertRaises(SystemExit):
                self.ensure(connect, replace_waiting=True)
            self.assertEqual(connect.changes, [])


class ReviewDetail:
    dry_run = False

    def __init__(self, detail):
        self.detail, self.changes = detail, []

    def call(self, method, path, body=None, params=None):
        if method == "GET":
            assert path == "/appStoreVersions/v/appStoreReviewDetail", path
            return {"data": self.detail}
        self.changes.append((method, path, body["data"]["attributes"]))
        return {"data": self.detail}


@patch("builtins.print")
class WhatsNewTest(unittest.TestCase):
    def test_a_platform_can_have_news_of_its_own(self, _):
        changes = []

        class Texts:
            def call(self, method, path, body=None, params=None):
                if method == "GET":
                    return {"data": [{"id": x, "attributes": {"locale": x}} for x in ("en-US", "ko", "fr-FR")]}
                changes.append((path.rsplit("/", 1)[-1], body["data"]["attributes"]["whatsNew"]))
        with tempfile.TemporaryDirectory() as folder:
            os.mkdir(os.path.join(folder, "IOS"))
            for name, text in (("en-US", "both"), ("ko", "둘 다\n"), ("IOS/en-US", "iPhone")):
                with open(os.path.join(folder, name + ".txt"), "w", encoding="utf-8") as f:
                    f.write(text)
            for platform, expected in (("IOS", "iPhone"), ("MAC_OS", "both")):
                changes.clear()
                appstore_submit.set_whats_new(Texts(), "v", platform, folder)
                self.assertEqual(changes, [("en-US", expected), ("ko", "둘 다")])


@patch("builtins.print")
class ReviewNotesTest(unittest.TestCase):
    def set(self, connect, notes):
        with tempfile.TemporaryDirectory() as folder:
            path = os.path.join(folder, "app-store.json")
            with open(path, "w", encoding="utf-8") as f:
                json.dump({"shared": {"reviewNotes": notes}}, f)
            appstore_submit.set_review_notes(connect, "v", "1.7.0", path)

    def test_changes_only_the_notes(self, _):
        connect = ReviewDetail({"id": "d", "attributes": {"notes": "About 1.6.0", "contactPhone": "1"}})
        self.set(connect, "About 1.7.0\n")
        self.assertEqual(connect.changes, [("PATCH", "/appStoreReviewDetails/d", {"notes": "About 1.7.0"})])

    def test_leaves_the_same_notes_alone(self, _):
        connect = ReviewDetail({"id": "d", "attributes": {"notes": "About 1.7.0"}})
        self.set(connect, "About 1.7.0")
        self.assertEqual(connect.changes, [])

    def test_does_not_make_up_a_contact(self, _):
        connect = ReviewDetail(None)
        self.set(connect, "About 1.7.0")
        self.assertEqual(connect.changes, [])

    def test_stops_when_the_notes_are_too_long(self, _):
        with self.assertRaises(SystemExit):
            self.set(ReviewDetail({"id": "d", "attributes": {}}), "1.7.0" + "x" * 4000)

    def test_the_notes_in_the_repository_fit(self, _):
        with open(os.path.join(appstore_submit.ROOT, "docs/store/app-store.json"), encoding="utf-8") as f:
            self.assertLessEqual(len(json.load(f)["shared"]["reviewNotes"]), 4000)


if __name__ == "__main__":
    unittest.main()
