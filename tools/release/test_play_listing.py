import hashlib
import json
import os
import sys
import tempfile
import types
import unittest
from pathlib import Path
from unittest.mock import patch

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
sys.modules.setdefault("jwt", types.ModuleType("jwt"))  # only signs the request for the token, and there is none here
import play_listing


class PlayListingTest(unittest.TestCase):
    def setUp(self):
        self.root = Path(tempfile.mkdtemp())
        texts = {"title": "Nearclip", "shortDescription": "short", "fullDescription": "full"}
        self.texts = self.root / "texts.json"
        self.texts.write_text(json.dumps({"packageName": "p"} | {language: texts for language in play_listing.LANGUAGES}), "utf-8")
        for name in ("phone/ko/01.png", "phone/ko/02.png", "feature/ko/01.png"):
            (self.root / name).parent.mkdir(parents=True, exist_ok=True)
            (self.root / name).write_text(name, "utf-8")

    def run_main(self, *options, images=()):
        """images: the contents of the pictures that the Korean listing has already."""
        calls = []

        def request(method, url, token=None, body=None, data=None, kind="application/json", tries=4):
            path = url.split("/edits", 1)[1]
            calls.append((method, path, body, data))
            if path == "":
                return {"id": "7"}
            if method == "GET" and path == "/7/listings":
                return {"listings": [{"language": "ko-KR", "title": "Nearclip", "shortDescription": "short", "fullDescription": "before", "video": "https://film"}]}
            if method == "GET":
                return {"images": [{"sha256": hashlib.sha256(i).hexdigest()} for i in images] if "/ko-KR/phoneScreenshots" in path else []}
            return {}
        with patch.object(play_listing, "request", request), patch.object(play_listing, "sign_in", lambda account: "t"), patch.dict(os.environ, {"PLAY_SERVICE_ACCOUNT_JSON": "{}"}), \
                patch.object(sys, "argv", ["x", "--texts", str(self.texts), "--pictures", str(self.root), *options]), patch("builtins.print"):
            self.assertEqual(play_listing.main(), 0)
        return calls

    def test_texts_and_pictures_in_one_edit(self):
        calls = self.run_main()
        sent = {path: body for method, path, body, _ in calls if method == "PUT"}
        self.assertEqual(len(sent), len(play_listing.LANGUAGES))
        self.assertEqual(sent["/7/listings/ko-KR"], {"language": "ko-KR", "title": "Nearclip", "shortDescription": "short", "fullDescription": "full", "video": "https://film"})
        uploads = [(path, data) for method, path, _, data in calls if method == "POST" and data]
        self.assertEqual(uploads, [("/7/listings/ko-KR/phoneScreenshots?uploadType=media", b"phone/ko/01.png"), ("/7/listings/ko-KR/phoneScreenshots?uploadType=media", b"phone/ko/02.png"),
                                   ("/7/listings/ko-KR/featureGraphic?uploadType=media", b"feature/ko/01.png")])
        self.assertEqual([(m, p) for m, p, _, _ in calls[-2:]], [("POST", "/7:validate"), ("POST", "/7:commit")])
        self.assertFalse(any(m == "DELETE" and "/ja-JP/" in p for m, p, _, _ in calls), "a language without a folder keeps its pictures")

    def test_the_same_pictures_stay(self):
        calls = self.run_main(images=[b"phone/ko/01.png", b"phone/ko/02.png"])
        self.assertFalse(any("phoneScreenshots" in p for m, p, _, _ in calls if m != "GET"))

    def test_a_dry_run_throws_the_edit_away(self):
        self.assertEqual(self.run_main("--dry-run")[-1][:2], ("DELETE", "/7"))


if __name__ == "__main__":
    unittest.main()
