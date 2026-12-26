#!/usr/bin/env python3
"""Attaches an uploaded Nearclip build to its App Store version and submits it for review (App Store Connect API).

    python3 tools/release/appstore_submit.py --version 1.4.0 --platform IOS --platform MAC_OS \
        --notes docs/releases/1.4.0/app-store --review-notes docs/store/app-store.json \
        --key AuthKey_XXXX.p8 --key-id XXXX --issuer <issuer id> [--dry-run]

--notes is a directory with one <locale>.txt per App Store locale (en-US.txt, ko.txt): the "What's New" text. The files in a folder IOS or MAC_OS in it are for
that platform alone.
--review-notes is the file with the notes for App Review (shared.reviewNotes). Contact details stay as they are in App Store Connect.
The build must already be uploaded (the release workflow exports with destination upload); the script waits until
App Store Connect has processed it. Export compliance is copied from the platform's previous build, never guessed.
App Store Connect has room for one version on its way per platform. An earlier one that was not submitted or was rejected
becomes this one. With --replace-waiting, so does one that still waits for review: its submission is taken back first.
--dry-run reads everything and prints the changes it would make. Needs: pip install pyjwt cryptography
"""
import argparse, json, os, re, sys, time, urllib.error, urllib.parse, urllib.request

import jwt

API = "https://api.appstoreconnect.apple.com/v1"
ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
NOT_EDITABLE = {"WAITING_FOR_REVIEW", "IN_REVIEW", "PENDING_DEVELOPER_RELEASE", "PROCESSING_FOR_APP_STORE",
                "READY_FOR_SALE", "PENDING_APPLE_RELEASE", "READY_FOR_DISTRIBUTION"}
EDITABLE = {"PREPARE_FOR_SUBMISSION", "DEVELOPER_REJECTED", "REJECTED", "METADATA_REJECTED", "INVALID_BINARY"}
OUT = {"READY_FOR_SALE", "READY_FOR_DISTRIBUTION", "REPLACED_WITH_NEW_VERSION", "REMOVED_FROM_SALE",
       "DEVELOPER_REMOVED_FROM_SALE", "NOT_APPLICABLE"}


class ApiError(SystemExit):
    """What App Store Connect has refused. It ends the script unless somebody knows what to do about it."""

    def __init__(self, text, status):
        super().__init__(text)
        self.status = status


class Api:
    def __init__(self, key_path, key_id, issuer, dry_run):
        with open(key_path, encoding="utf-8") as f:
            self.key = f.read()
        self.key_id, self.issuer, self.dry_run = key_id, issuer, dry_run
        self.token, self.expires = None, 0

    def bearer(self):
        now = int(time.time())
        if not self.token or now > self.expires - 60:
            self.expires = now + 1100
            self.token = jwt.encode({"iss": self.issuer, "iat": now, "exp": self.expires, "aud": "appstoreconnect-v1"},
                                    self.key, algorithm="ES256", headers={"kid": self.key_id, "typ": "JWT"})
        return self.token

    def call(self, method, path, body=None, params=None):
        url = path if path.startswith("http") else API + path
        if params:
            url += "?" + urllib.parse.urlencode(params)
        if method != "GET" and self.dry_run:
            print(f"  [dry run] {method} {url} {json.dumps(body, ensure_ascii=False)[:400] if body else ''}")
            return {"data": {"id": "dry-run", "attributes": {}}}
        data = None if body is None else json.dumps(body).encode()
        for pause in (5, 20, 60, None):
            request = urllib.request.Request(url, data=data, method=method,
                                             headers={"Authorization": "Bearer " + self.bearer(), "Content-Type": "application/json"})
            try:
                with urllib.request.urlopen(request, timeout=60) as response:
                    raw = response.read()
                    return json.loads(raw) if raw else {}
            except urllib.error.HTTPError as e:
                problem = ApiError(f"{method} {url} -> HTTP {e.code}: {e.read().decode(errors='replace')[:2000]}", e.code)
                is_busy = e.code == 429 or e.code >= 500 and method != "POST"
            except (urllib.error.URLError, TimeoutError) as e:
                problem, is_busy = ApiError(f"{method} {url} -> {e}", None), method != "POST"
            # A POST that was not answered may have made something already.
            if not is_busy or pause is None:
                raise problem
            time.sleep(pause)


def project_build_number():
    with open(os.path.join(ROOT, "apple/project.yml"), encoding="utf-8") as f:
        match = re.search(r'CURRENT_PROJECT_VERSION:\s*"?(\d+)"?', f.read())
    if not match:
        raise SystemExit("CURRENT_PROJECT_VERSION not found in apple/project.yml")
    return match.group(1)


def wait_for_build(api, app, version, build, platform, timeout):
    params = {"filter[app]": app, "filter[version]": build, "filter[preReleaseVersion.version]": version,
              "filter[preReleaseVersion.platform]": platform, "limit": 5}
    deadline = time.time() + timeout
    while True:
        found = api.call("GET", "/builds", params=params)["data"]
        state = found[0]["attributes"].get("processingState") if found else None
        if state == "VALID":
            return found[0]
        if state in ("FAILED", "INVALID"):
            raise SystemExit(f"{platform} build {version} ({build}) is {state} in App Store Connect")
        if time.time() > deadline:
            raise SystemExit(f"{platform} build {version} ({build}) not processed in time (state: {state or 'not uploaded'})")
        print(f"  {platform}: build {version} ({build}) is {state or 'not visible yet'}; waiting")
        time.sleep(30)


def ensure_export_compliance(api, app, platform, build):
    if build["attributes"].get("usesNonExemptEncryption") is not None:
        return
    previous = api.call("GET", "/builds", params={"filter[app]": app, "filter[preReleaseVersion.platform]": platform,
                                                   "sort": "-uploadedDate", "limit": 20})["data"]
    answer = next((b["attributes"]["usesNonExemptEncryption"] for b in previous
                   if b["id"] != build["id"] and b["attributes"].get("usesNonExemptEncryption") is not None), None)
    if answer is None:
        raise SystemExit(f"{platform}: no earlier build has an export-compliance answer; answer it once in App Store Connect")
    print(f"  {platform}: export compliance usesNonExemptEncryption={answer} (as in the previous build)")
    api.call("PATCH", f"/builds/{build['id']}", {"data": {"type": "builds", "id": build["id"],
                                                         "attributes": {"usesNonExemptEncryption": answer}}})


def state_of(version):
    return version["attributes"].get("appStoreState") or version["attributes"].get("appVersionState")


def take_back(api, app, platform, version, timeout=900, pause=15):
    """Cancels the submission a version waits in, and waits until the version can be changed."""
    waiting = api.call("GET", "/reviewSubmissions", params={
        "filter[app]": app, "filter[platform]": platform, "filter[state]": "WAITING_FOR_REVIEW", "limit": 5})["data"]
    if not waiting:
        raise SystemExit(f"{platform}: no submission waits for review")
    for submission in waiting:
        api.call("PATCH", f"/reviewSubmissions/{submission['id']}", {"data": {
            "type": "reviewSubmissions", "id": submission["id"], "attributes": {"canceled": True}}})
    if api.dry_run:
        return
    deadline = time.time() + timeout
    while state_of(api.call("GET", f"/appStoreVersions/{version['id']}")["data"]) not in EDITABLE:
        if time.time() > deadline:
            raise SystemExit(f"{platform}: the submission was cancelled, but the version cannot be changed yet. Run this again later.")
        time.sleep(pause)


def ensure_version(api, app, platform, version, replace_waiting=False):
    found = api.call("GET", f"/apps/{app}/appStoreVersions",
                     params={"filter[platform]": platform, "filter[versionString]": version, "limit": 1})["data"]
    if found:
        state = state_of(found[0])
        if state in NOT_EDITABLE:
            raise SystemExit(f"{platform} {version} is already {state}")
        return found[0]["id"]
    recent = api.call("GET", f"/apps/{app}/appStoreVersions", params={"filter[platform]": platform, "limit": 10})["data"]
    for other in recent:
        state, name = state_of(other), other["attributes"]["versionString"]
        if state in OUT:
            continue
        if state == "WAITING_FOR_REVIEW" and replace_waiting:
            print(f"  {platform}: taking {name} back, it still waits for review")
            take_back(api, app, platform, other)
        elif state not in EDITABLE:
            raise SystemExit(f"{platform} {name} is {state}, so {version} has to wait until it is out")
        print(f"  {platform}: version {name} becomes {version}")
        api.call("PATCH", f"/appStoreVersions/{other['id']}", {"data": {
            "type": "appStoreVersions", "id": other["id"], "attributes": {"versionString": version}}})
        return other["id"]
    print(f"  {platform}: creating App Store version {version}")
    created = api.call("POST", "/appStoreVersions", {"data": {
        "type": "appStoreVersions", "attributes": {"platform": platform, "versionString": version},
        "relationships": {"app": {"data": {"type": "apps", "id": app}}}}})
    return created["data"]["id"]


def set_whats_new(api, version_id, platform, notes_dir):
    if version_id == "dry-run":
        return
    for loc in api.call("GET", f"/appStoreVersions/{version_id}/appStoreVersionLocalizations", params={"limit": 50})["data"]:
        locale = loc["attributes"]["locale"]
        path = os.path.join(notes_dir, platform, f"{locale}.txt")
        if not os.path.exists(path):
            path = os.path.join(notes_dir, f"{locale}.txt")
        if not os.path.exists(path):
            print(f"  no notes for {locale} ({path}); left as is")
            continue
        with open(path, encoding="utf-8") as f:
            text = f.read().strip()
        if len(text) > 4000:
            raise SystemExit(f"{path} is longer than 4000 characters")
        api.call("PATCH", f"/appStoreVersionLocalizations/{loc['id']}", {"data": {
            "type": "appStoreVersionLocalizations", "id": loc["id"], "attributes": {"whatsNew": text}}})


def set_review_notes(api, version_id, version, path):
    if version_id == "dry-run":
        return
    with open(path, encoding="utf-8") as f:
        text = json.load(f)["shared"]["reviewNotes"].strip()
    if len(text) > 4000:
        raise SystemExit(f"reviewNotes in {path} are longer than 4000 characters")
    if version not in text:
        print(f"  reviewNotes in {path} are about another version than {version}")
    detail = api.call("GET", f"/appStoreVersions/{version_id}/appStoreReviewDetail").get("data")
    if not detail:
        print("  App Store Connect has no review details for this version; add the contact there once")
    elif detail["attributes"].get("notes") != text:
        api.call("PATCH", f"/appStoreReviewDetails/{detail['id']}", {"data": {
            "type": "appStoreReviewDetails", "id": detail["id"], "attributes": {"notes": text}}})
        print("  notes for App Review updated")


def submit(api, app, platform, version_id):
    open_submissions = api.call("GET", "/reviewSubmissions", params={
        "filter[app]": app, "filter[platform]": platform, "filter[state]": "READY_FOR_REVIEW", "limit": 1})["data"]
    if open_submissions:
        submission = open_submissions[0]["id"]
    else:
        submission = api.call("POST", "/reviewSubmissions", {"data": {
            "type": "reviewSubmissions", "attributes": {"platform": platform},
            "relationships": {"app": {"data": {"type": "apps", "id": app}}}}})["data"]["id"]
    api.call("POST", "/reviewSubmissionItems", {"data": {"type": "reviewSubmissionItems", "relationships": {
        "reviewSubmission": {"data": {"type": "reviewSubmissions", "id": submission}},
        "appStoreVersion": {"data": {"type": "appStoreVersions", "id": version_id}}}}})
    api.call("PATCH", f"/reviewSubmissions/{submission}", {"data": {
        "type": "reviewSubmissions", "id": submission, "attributes": {"submitted": True}}})
    print(f"  {platform}: submitted for review (submission {submission})")


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--version", required=True)
    ap.add_argument("--build", help="build number (default: CURRENT_PROJECT_VERSION in apple/project.yml)")
    ap.add_argument("--platform", action="append", choices=["IOS", "MAC_OS"], required=True)
    ap.add_argument("--notes", required=True, help="directory with <locale>.txt files")
    ap.add_argument("--review-notes", help="file with the notes for App Review, docs/store/app-store.json")
    ap.add_argument("--app", default="6826568136")
    ap.add_argument("--key", required=True)
    ap.add_argument("--key-id", required=True)
    ap.add_argument("--issuer", required=True)
    ap.add_argument("--timeout", type=int, default=3600, help="seconds to wait for build processing")
    ap.add_argument("--replace-waiting", action="store_true", help="take back an earlier version that still waits for review")
    ap.add_argument("--dry-run", action="store_true")
    args = ap.parse_args()
    api = Api(args.key, args.key_id, args.issuer, args.dry_run)
    build_number = args.build or project_build_number()
    for platform in args.platform:
        print(f"{platform} {args.version} ({build_number})")
        build = wait_for_build(api, args.app, args.version, build_number, platform, args.timeout)
        ensure_export_compliance(api, args.app, platform, build)
        version_id = ensure_version(api, args.app, platform, args.version, args.replace_waiting)
        api.call("PATCH", f"/appStoreVersions/{version_id}/relationships/build",
                 {"data": {"type": "builds", "id": build["id"]}})
        set_whats_new(api, version_id, platform, args.notes)
        if args.review_notes:
            set_review_notes(api, version_id, args.version, args.review_notes)
        submit(api, args.app, platform, version_id)
    return 0


if __name__ == "__main__":
    sys.exit(main())

