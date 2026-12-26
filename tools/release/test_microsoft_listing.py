import json
import os
import sys
import tempfile
import unittest
import zipfile
from pathlib import Path
from unittest.mock import patch

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import microsoft_listing


class MicrosoftListingTest(unittest.TestCase):
    def draft(self):
        return {"id": "115", "applicationPackages": [{"fileName": "Nearclip.msixbundle", "fileStatus": "PendingUpload"}],
                "listings": {code: {"baseListing": {"description": code, "releaseNotes": "old"}, "platformOverrides": {}} for code in ("en-us", "ko-kr", "fr-fr")}}

    def test_only_the_release_notes_change(self):
        submission = self.draft()
        own, english = microsoft_listing.apply(submission, {"en-us": "new", "ko-kr": "새 기능"})
        self.assertEqual((own, english), (["en-us", "ko-kr"], ["fr-fr"]))
        expected = self.draft()
        for code, text in (("en-us", "new"), ("ko-kr", "새 기능"), ("fr-fr", "new")):
            expected["listings"][code]["baseListing"]["releaseNotes"] = text
        self.assertEqual(submission, expected)

    def test_texts_are_read_and_limited(self):
        with tempfile.TemporaryDirectory() as folder:
            folder = Path(folder)
            with self.assertRaises(SystemExit):
                microsoft_listing.notes(folder)
            (folder / "whatsnew-en-US").write_text("English\n", encoding="utf-8")
            self.assertEqual(microsoft_listing.notes(folder), {"en-us": "English"})
            (folder / "whatsnew-ko-KR").write_text("가" * 1501, encoding="utf-8")
            with self.assertRaises(SystemExit):
                microsoft_listing.notes(folder)

    def test_a_version_may_have_its_own_texts(self):
        with tempfile.TemporaryDirectory() as release:
            release = Path(release)
            self.assertEqual(microsoft_listing.folder_of(release), release / "play")
            (release / "microsoft").mkdir()
            self.assertEqual(microsoft_listing.folder_of(release), release / "microsoft")

    def run_main(self, saved_texts=True):
        state = {"draft": self.draft(), "calls": []}

        def request(method, url, token=None, body=None, form=None):
            state["calls"].append((method, url))
            if form:
                return {"access_token": "t"}
            self.assertEqual(token, "t")
            if method == "PUT":
                if saved_texts:
                    state["draft"] = json.loads(json.dumps(body))
                return body
            # A copy, as from the network.
            return json.loads(json.dumps(state["draft"])) if "/submissions/" in url else {"pendingApplicationSubmission": {"id": "115"}}

        env = {"MS_TENANT_ID": "tenant", "MS_CLIENT_ID": "c", "MS_CLIENT_SECRET": "s"}
        with patch.object(microsoft_listing, "request", request), patch.dict(os.environ, env), \
                patch.object(microsoft_listing, "notes", lambda folder: {"en-us": "new\n• a"}), \
                patch.object(sys, "argv", ["x", "--version", "1.6.0", "--app", "APP"]):
            return microsoft_listing.main(), state

    def test_updates_the_draft(self):
        code, state = self.run_main()
        self.assertEqual(code, 0)
        self.assertEqual([m for m, _ in state["calls"]], ["POST", "GET", "GET", "PUT", "GET"])
        self.assertTrue(all(l["baseListing"]["releaseNotes"] == "new\n• a" for l in state["draft"]["listings"].values()))
        self.assertEqual(state["draft"]["applicationPackages"], self.draft()["applicationPackages"])

    def test_notices_when_nothing_was_saved(self):
        with self.assertRaises(SystemExit):
            self.run_main(saved_texts=False)

    TEXTS = {code: {"description": "d " + code, "shortDescription": "s", "features": ["f"], "searchTerms": ["t"], "screenshotCaptions": ["one", "two"], "trailerTitle": "title " + code} for code in ("en-us", "ko-kr")}

    def folder(self, root):
        """What promo/stores.sh leaves, for two languages, and one film."""
        for name in ("screenshots/en/01-here.png", "screenshots/en/02-code.png", "screenshots/ko/01-here.png", "screenshots/ko/02-code.png", "art/StoreLogo-300x300.png",
                     "trailer/Nearclip-trailer-en.mp4", "trailer/Nearclip-trailer-en-thumbnail.png", "Nearclip.msixbundle"):
            (root / name).parent.mkdir(parents=True, exist_ok=True)
            (root / name).write_text(name, encoding="utf-8")
        return root

    def test_texts_change_only_where_there_are_some(self):
        submission = self.draft()
        microsoft_listing.apply_texts(submission, self.TEXTS)
        self.assertEqual(submission["listings"]["ko-kr"]["baseListing"], {"description": "d ko-kr", "shortDescription": "s", "features": ["f"], "keywords": ["t"], "releaseNotes": "old"})
        self.assertEqual(submission["listings"]["fr-fr"], self.draft()["listings"]["fr-fr"])

    def test_pictures_take_the_place_of_the_old_ones(self):
        with tempfile.TemporaryDirectory() as root:
            submission, folder = self.draft(), self.folder(Path(root))
            for listing in submission["listings"].values():
                listing["baseListing"]["images"] = [{"id": "1", "imageType": "Screenshot", "fileStatus": "Uploaded"}, {"id": "2", "imageType": "StoreLogo9x16", "fileStatus": "Uploaded"}]
            submission["trailers"] = [{"id": "7", "videoFileName": "old.mp4"}]
            files = microsoft_listing.apply_pictures(submission, folder, self.TEXTS)
            images = submission["listings"]["ko-kr"]["baseListing"]["images"]
            self.assertEqual([(i.get("id"), i["fileStatus"]) for i in images[:2]], [("1", "PendingDelete"), ("2", "Uploaded")], "what has no successor stays")
            self.assertEqual([(i["fileName"], i["imageType"], i["description"]) for i in images[2:]],
                             [("ko-01-here.png", "Screenshot", "one"), ("ko-02-code.png", "Screenshot", "two"), ("StoreLogo-300x300.png", "Icon", "")])
            self.assertEqual(len(submission["listings"]["fr-fr"]["baseListing"]["images"]), 2)
            [trailer] = submission["trailers"]
            self.assertEqual((trailer["videoFileName"], sorted(trailer["trailerAssets"])), ("Nearclip-trailer-en.mp4", ["en-us", "fr-fr", "ko-kr"]))
            self.assertEqual(trailer["trailerAssets"]["ko-kr"], {"title": "title ko-kr", "imageList": [{"fileName": "Nearclip-trailer-en-thumbnail.png"}]})
            self.assertEqual(set(files), {"en-01-here.png", "en-02-code.png", "ko-01-here.png", "ko-02-code.png", "StoreLogo-300x300.png", "Nearclip-trailer-en.mp4",
                                          "Nearclip-trailer-en-thumbnail.png"})
            microsoft_listing.pack(folder / "all.zip", files | {"Nearclip.msixbundle": folder / "Nearclip.msixbundle"})
            with zipfile.ZipFile(folder / "all.zip") as archive:
                self.assertEqual(archive.read("ko-02-code.png"), b"screenshots/ko/02-code.png")
                self.assertIn("Nearclip.msixbundle", archive.namelist())

    def test_every_screenshot_has_a_caption(self):
        with tempfile.TemporaryDirectory() as root:
            texts = json.loads(json.dumps(self.TEXTS))
            texts["ko-kr"]["screenshotCaptions"].append("three")
            with self.assertRaises(SystemExit):
                microsoft_listing.apply_pictures(self.draft(), self.folder(Path(root)), texts)

    def test_uploads_in_blocks_and_keeps_the_address_to_itself(self):
        calls = []
        with tempfile.TemporaryDirectory() as root, patch.object(microsoft_listing, "BLOCK", 4), patch.object(microsoft_listing, "put", lambda url, data, tries: calls.append((url, data))):
            (Path(root) / "a.zip").write_bytes(b"0123456789")
            microsoft_listing.upload("https://x/y?sig=1", Path(root) / "a.zip")
        self.assertEqual([data for _, data in calls[:3]], [b"0123", b"4567", b"89"])
        self.assertTrue(all(url.startswith("https://x/y?sig=1&comp=block&blockid=") for url, _ in calls[:3]))
        self.assertEqual(calls[3][0], "https://x/y?sig=1&comp=blocklist")
        self.assertEqual(calls[3][1].count(b"<Latest>"), 3)


if __name__ == "__main__":
    unittest.main()
