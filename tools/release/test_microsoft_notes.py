import json
import os
import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import microsoft_notes


class MicrosoftNotesTest(unittest.TestCase):
    def draft(self):
        return {"id": "115", "applicationPackages": [{"fileName": "Nearclip.msixbundle", "fileStatus": "PendingUpload"}],
                "listings": {code: {"baseListing": {"description": code, "releaseNotes": "old"}, "platformOverrides": {}} for code in ("en-us", "ko-kr", "fr-fr")}}

    def test_only_the_release_notes_change(self):
        submission = self.draft()
        own, english = microsoft_notes.apply(submission, {"en-us": "new", "ko-kr": "새 기능"})
        self.assertEqual((own, english), (["en-us", "ko-kr"], ["fr-fr"]))
        expected = self.draft()
        for code, text in (("en-us", "new"), ("ko-kr", "새 기능"), ("fr-fr", "new")):
            expected["listings"][code]["baseListing"]["releaseNotes"] = text
        self.assertEqual(submission, expected)

    def test_texts_are_read_and_limited(self):
        with tempfile.TemporaryDirectory() as folder:
            folder = Path(folder)
            with self.assertRaises(SystemExit):
                microsoft_notes.notes(folder)
            (folder / "whatsnew-en-US").write_text("English\n", encoding="utf-8")
            self.assertEqual(microsoft_notes.notes(folder), {"en-us": "English"})
            (folder / "whatsnew-ko-KR").write_text("가" * 1501, encoding="utf-8")
            with self.assertRaises(SystemExit):
                microsoft_notes.notes(folder)

    def test_a_version_may_have_its_own_texts(self):
        with tempfile.TemporaryDirectory() as release:
            release = Path(release)
            self.assertEqual(microsoft_notes.folder_of(release), release / "play")
            (release / "microsoft").mkdir()
            self.assertEqual(microsoft_notes.folder_of(release), release / "microsoft")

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
        with patch.object(microsoft_notes, "request", request), patch.dict(os.environ, env), \
                patch.object(microsoft_notes, "notes", lambda folder: {"en-us": "new\n• a"}), \
                patch.object(sys, "argv", ["x", "--version", "1.6.0", "--app", "APP"]):
            return microsoft_notes.main(), state

    def test_updates_the_draft(self):
        code, state = self.run_main()
        self.assertEqual(code, 0)
        self.assertEqual([m for m, _ in state["calls"]], ["POST", "GET", "GET", "PUT", "GET"])
        self.assertTrue(all(l["baseListing"]["releaseNotes"] == "new\n• a" for l in state["draft"]["listings"].values()))
        self.assertEqual(state["draft"]["applicationPackages"], self.draft()["applicationPackages"])

    def test_notices_when_nothing_was_saved(self):
        with self.assertRaises(SystemExit):
            self.run_main(saved_texts=False)


if __name__ == "__main__":
    unittest.main()
