#!/usr/bin/env python3
"""Sets the texts and the pictures of the app in Google Play, in every language (Google Play Developer API).

    PLAY_SERVICE_ACCOUNT_JSON=... python3 tools/release/play_listing.py --texts docs/store/google-play.json --pictures promo/out/google-play [--dry-run]

--pictures is the folder that promo/stores.sh fills: <set>/<language>/NN-name.png. Pictures that are there already stay, everything else in a set goes. Without a
folder for a language its pictures stay as they are. Everything is one edit, so that either all of it changes or nothing. Needs: pip install pyjwt cryptography
"""
import argparse, hashlib, json, os, sys, time, urllib.error, urllib.parse, urllib.request
from pathlib import Path

import jwt

API = "https://androidpublisher.googleapis.com"
SETS = {"phone": "phoneScreenshots", "tablet-7": "sevenInchScreenshots", "tablet-10": "tenInchScreenshots", "feature": "featureGraphic"}
LANGUAGES = {"ko-KR": "ko", "en-US": "en", "ja-JP": "ja", "zh-CN": "zh-Hans", "zh-TW": "zh-Hant", "es-ES": "es", "es-419": "es", "de-DE": "de"}
TEXTS = ("title", "shortDescription", "fullDescription")
MOST = {"featureGraphic": 1}


def request(method, url, token=None, body=None, data=None, kind="application/json", tries=4):
    headers = {"Authorization": "Bearer " + token} if token else {}
    if body is not None:
        data = json.dumps(body).encode()
    if data is not None:
        headers["Content-Type"] = kind
    for attempt in range(tries):
        try:
            with urllib.request.urlopen(urllib.request.Request(url, data=data, method=method, headers=headers), timeout=180) as response:
                raw = response.read()
                return json.loads(raw) if raw else {}
        except urllib.error.HTTPError as problem:
            answer = problem.read().decode(errors="replace")[:1500]
            if problem.code < 500 and problem.code != 429 or attempt == tries - 1:
                raise SystemExit(f"{method} {url.split('?')[0]} -> HTTP {problem.code}: {answer}")
        except (urllib.error.URLError, TimeoutError) as problem:
            if attempt == tries - 1:
                raise SystemExit(f"{method} {url.split('?')[0]}: {problem}")
        time.sleep(5 * (attempt + 1))


def sign_in(account):
    now = int(time.time())
    claim = jwt.encode({"iss": account["client_email"], "scope": "https://www.googleapis.com/auth/androidpublisher", "aud": account["token_uri"], "iat": now, "exp": now + 3000},
                       account["private_key"], algorithm="RS256")
    form = urllib.parse.urlencode({"grant_type": "urn:ietf:params:oauth:grant-type:jwt-bearer", "assertion": claim}).encode()
    return request("POST", account["token_uri"], data=form, kind="application/x-www-form-urlencoded")["access_token"]


def pictures(folder, name, language):
    return sorted((Path(folder) / name / LANGUAGES[language]).glob("*.png")) if folder else []


def set_pictures(call, listing, kind, files):
    """The listing gets exactly these pictures, in this order. Returns whether that changed anything."""
    most = MOST.get(kind, 8)
    if len(files) > most:
        raise SystemExit(f"{len(files)} pictures as {kind}, Google Play takes {most}")
    there = [image.get("sha256") for image in call("GET", f"{listing}/{kind}").get("images", [])]
    if there == [hashlib.sha256(file.read_bytes()).hexdigest() for file in files]:
        return False
    call("DELETE", f"{listing}/{kind}")
    for file in files:
        call("POST", f"{listing}/{kind}", file.read_bytes())
    return True


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--texts", required=True)
    ap.add_argument("--pictures")
    ap.add_argument("--dry-run", action="store_true", help="does everything in the edit and throws it away")
    args = ap.parse_args()
    texts = json.loads(Path(args.texts).read_text("utf-8"))
    token = sign_in(json.loads(os.environ["PLAY_SERVICE_ACCOUNT_JSON"]))
    edits = f"/androidpublisher/v3/applications/{texts['packageName']}/edits"

    def call(method, path, body=None):
        if isinstance(body, bytes):
            return request(method, f"{API}/upload{path}?uploadType=media", token, data=body, kind="image/png")
        return request(method, API + path, token, body)

    edit = f"{edits}/{call('POST', edits, {})['id']}"
    known = {listing["language"]: listing for listing in call("GET", f"{edit}/listings").get("listings", [])}
    for language in LANGUAGES:
        wanted = known.get(language, {"language": language}) | {key: texts[language][key] for key in TEXTS}
        changed = [key for key in TEXTS if known.get(language, {}).get(key) != wanted[key]]
        if changed:
            call("PUT", f"{edit}/listings/{language}", wanted)
        for name, kind in SETS.items():
            if (files := pictures(args.pictures, name, language)) and set_pictures(call, f"{edit}/listings/{language}", kind, files):
                changed.append(f"{len(files)} {kind}")
        print(f"  {language}: {', '.join(changed) or 'as it was'}", flush=True)
    if args.dry_run:
        call("DELETE", edit)
        print("nothing was saved")
    else:
        call("POST", f"{edit}:validate")
        call("POST", f"{edit}:commit")
        print("saved, Google Play looks at it now")
    return 0


if __name__ == "__main__":
    sys.exit(main())
