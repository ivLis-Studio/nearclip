#!/usr/bin/env python3
"""Sets "What's new" in every language of the Microsoft Store draft submission (Partner Center submission API).

    python3 tools/release/microsoft_notes.py --version 1.6.0 --app 9PNQ3Z9S83QS [--dry-run]

Run it after "msstore publish ... --noCommit" created the draft with the new package, and before the draft is submitted. The
texts are docs/releases/VERSION/microsoft/whatsnew-*, or the ones for Google Play when a version has none of its own. A
language without one gets the English text. Nothing else in the draft changes. Credentials: MS_TENANT_ID, MS_CLIENT_ID,
MS_CLIENT_SECRET (docs/RELEASING.md).
"""
import argparse, json, os, sys, urllib.error, urllib.parse, urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
API = "https://manage.devcenter.microsoft.com"
LIMIT = 1500
NOTES = {"en-us": "en-US", "ko-kr": "ko-KR", "ja-jp": "ja-JP", "zh-hans": "zh-CN", "zh-hant": "zh-TW", "es-es": "es-ES", "de-de": "de-DE"}


def notes(folder):
    out = {}
    for language, name in NOTES.items():
        path = folder / ("whatsnew-" + name)
        if path.is_file():
            text = path.read_text(encoding="utf-8").strip()
            if len(text) > LIMIT:
                raise SystemExit(f"{path} has {len(text)} characters, the Store takes {LIMIT}")
            out[language] = text
    if "en-us" not in out:
        raise SystemExit(f"no {folder}/whatsnew-en-US")
    return out


def folder_of(release):
    own = release / "microsoft"
    return own if own.is_dir() else release / "play"


def apply(submission, texts):
    """Changes the release notes in a submission. Returns the languages with their own text and the ones in English."""
    own, english = [], []
    for language, listing in submission["listings"].items():
        text = texts.get(language.lower())
        (own if text else english).append(language)
        listing["baseListing"]["releaseNotes"] = text or texts["en-us"]
    return own, english


def request(method, url, token=None, body=None, form=None):
    headers = {"Accept": "application/json"}
    data = None
    if form is not None:
        data = urllib.parse.urlencode(form).encode()
    elif body is not None:
        data = json.dumps(body).encode()
        headers["Content-Type"] = "application/json; charset=utf-8"
    if token:
        headers["Authorization"] = "Bearer " + token
    try:
        with urllib.request.urlopen(urllib.request.Request(url, data=data, method=method, headers=headers), timeout=120) as response:
            return json.loads(response.read())
    except urllib.error.HTTPError as e:
        # The token request carries the secret; only the answer is printed.
        raise SystemExit(f"{method} {url.split('?')[0]} -> HTTP {e.code}: {e.read().decode(errors='replace')[:1000]}")


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--version", required=True)
    ap.add_argument("--app", required=True)
    ap.add_argument("--dry-run", action="store_true")
    args = ap.parse_args()
    texts = notes(folder_of(ROOT / "docs/releases" / args.version))
    tenant = os.environ["MS_TENANT_ID"]
    token = request("POST", f"https://login.microsoftonline.com/{tenant}/oauth2/token", form={
        "grant_type": "client_credentials", "client_id": os.environ["MS_CLIENT_ID"],
        "client_secret": os.environ["MS_CLIENT_SECRET"], "resource": API})["access_token"]
    app = f"{API}/v1.0/my/applications/{args.app}"
    pending = request("GET", app, token).get("pendingApplicationSubmission")
    if not pending:
        raise SystemExit("there is no draft submission")
    draft = f"{app}/submissions/{pending['id']}"
    submission = request("GET", draft, token)
    own, english = apply(submission, texts)
    if args.dry_run:
        print(f"would set What's new in {', '.join(own)}; English in {', '.join(english) or 'none'}")
        return 0
    request("PUT", draft, token, body=submission)
    saved = request("GET", draft, token)["listings"]
    wrong = [l for l in saved if (saved[l]["baseListing"].get("releaseNotes") or "").split() != (texts.get(l.lower()) or texts["en-us"]).split()]
    if wrong:
        raise SystemExit(f"What's new was not saved for {', '.join(wrong)}")
    print(f"What's new set in {', '.join(own)}; English in {', '.join(english) or 'none'}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
