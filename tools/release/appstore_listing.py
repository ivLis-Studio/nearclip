#!/usr/bin/env python3
"""Sets the texts and the pictures of a version in App Store Connect, in every language (App Store Connect API).

    python3 tools/release/appstore_listing.py --version 1.9.0 --platform IOS --platform MAC_OS \
        --texts docs/store/app-store.json --pictures promo/out/app-store \
        --key AuthKey_XXXX.p8 --key-id XXXX --issuer <issuer id> [--replace-waiting] [--dry-run]

Run it before the version is submitted (appstore_submit.py): afterwards nothing can be changed. The version is made when it is not there yet, and an
earlier one on its way becomes this one in the same way as there. --pictures is the folder that promo/stores.sh fills: <set>/<language>/NN-name.png.
A picture that is there already with the same content stays, everything else in a set goes. Without a folder for a language its pictures stay as they are.
"""
import argparse, hashlib, json, sys, time, urllib.error, urllib.request
from pathlib import Path

from appstore_submit import Api, ApiError, ensure_version

# The sets in the folder, their platform and what App Store Connect calls the display. The other sizes are made from these.
SETS = {"iphone-69": ("IOS", "APP_IPHONE_67"), "iphone-63": ("IOS", "APP_IPHONE_61"), "ipad-13": ("IOS", "APP_IPAD_PRO_3GEN_129"), "mac": ("MAC_OS", "APP_DESKTOP")}
LANGUAGES = {"en-US": "en", "es-ES": "es", "es-MX": "es", "de-DE": "de"}
MOST = 10


def pictures(folder, name, locale):
    return sorted((Path(folder) / name / LANGUAGES.get(locale, locale)).glob("*.png")) if folder else []


def texts_of(texts, platform):
    return {"description": texts["descriptionIOS" if platform == "IOS" else "descriptionMac"], "keywords": texts["keywords"], "promotionalText": texts["promotionalText"]}


def set_texts(api, localization, texts, platform):
    known = localization["attributes"]
    changed = {key: text for key, text in texts_of(texts, platform).items() if known.get(key) != text}
    if changed:
        api.call("PATCH", f"/appStoreVersionLocalizations/{localization['id']}", {"data": {
            "type": "appStoreVersionLocalizations", "id": localization["id"], "attributes": changed}})
    return sorted(changed)


def send(operation, data, tries=4):
    """One part of a picture goes where App Store Connect wants it."""
    part = data[operation["offset"]:operation["offset"] + operation["length"]]
    headers = {header["name"]: header["value"] for header in operation["requestHeaders"]}
    for attempt in range(tries):
        try:
            with urllib.request.urlopen(urllib.request.Request(operation["url"], data=part, method=operation["method"], headers=headers), timeout=180):
                return
        except (urllib.error.URLError, TimeoutError) as problem:
            if attempt == tries - 1:
                raise SystemExit(f"a part of a picture was not taken: {problem}")
            time.sleep(5 * (attempt + 1))


def upload(api, holder, file):
    data = file.read_bytes()
    made = api.call("POST", "/appScreenshots", {"data": {
        "type": "appScreenshots", "attributes": {"fileName": file.name, "fileSize": len(data)},
        "relationships": {"appScreenshotSet": {"data": {"type": "appScreenshotSets", "id": holder}}}}})["data"]
    for operation in made["attributes"].get("uploadOperations") or []:
        send(operation, data)
    api.call("PATCH", f"/appScreenshots/{made['id']}", {"data": {
        "type": "appScreenshots", "id": made["id"], "attributes": {"uploaded": True, "sourceFileChecksum": hashlib.md5(data).hexdigest()}}})
    return made["id"]


def wait_for(api, ids, timeout=900, pause=5):
    """Until App Store Connect has looked at the pictures."""
    if api.dry_run:
        return
    deadline, left = time.time() + timeout, list(ids)
    while left:
        for picture in list(left):
            state = api.call("GET", f"/appScreenshots/{picture}")["data"]["attributes"].get("assetDeliveryState") or {}
            if state.get("state") == "FAILED":
                raise SystemExit(f"a picture was refused: {state.get('errors')}")
            if state.get("state") == "COMPLETE":
                left.remove(picture)
        if left and time.time() > deadline:
            raise SystemExit(f"{len(left)} pictures are not ready after {timeout} s")
        if left:
            time.sleep(pause)


def pictures_in(api, holder):
    return api.call("GET", f"/appScreenshotSets/{holder}/appScreenshots", params={"limit": 50})["data"]


def put_in_order(api, holder, order, tries=12, pause=5):
    """The pictures of a set in this order. False when App Store Connect has lost one of them. It refuses an order while it is still adding or removing a picture."""
    for left in reversed(range(1 if api.dry_run else tries)):
        there = None if api.dry_run else [picture["id"] for picture in pictures_in(api, holder)]
        if there == order:
            return True
        if api.dry_run or sorted(there) == sorted(order):
            try:
                api.call("PATCH", f"/appScreenshotSets/{holder}/relationships/appScreenshots", {"data": [{"type": "appScreenshots", "id": picture} for picture in order]})
                return True
            except ApiError as problem:
                if problem.status != 409 or not left:
                    raise
        time.sleep(pause)
    return False


def set_pictures(api, localization, display, files, tries=3):
    """The set of a display gets exactly these pictures, in this order. Returns how many were uploaded. Now and then App Store Connect takes a picture, but does not
    put it into the set. That one is sent again."""
    if len(files) > MOST:
        raise SystemExit(f"{len(files)} pictures for {display}, the App Store takes {MOST}")
    sets = api.call("GET", f"/appStoreVersionLocalizations/{localization['id']}/appScreenshotSets", params={"include": "appScreenshots", "limit": 50})
    holder = next((s["id"] for s in sets["data"] if s["attributes"]["screenshotDisplayType"] == display), None)
    if not holder:
        holder = api.call("POST", "/appScreenshotSets", {"data": {
            "type": "appScreenshotSets", "attributes": {"screenshotDisplayType": display},
            "relationships": {"appStoreVersionLocalization": {"data": {"type": "appStoreVersionLocalizations", "id": localization["id"]}}}}})["data"]["id"]
    wanted, sent = {hashlib.md5(file.read_bytes()).hexdigest(): file for file in files}, 0
    for _ in range(tries):
        there, kept = [] if holder == "dry-run" else pictures_in(api, holder), {}
        for picture in there:
            checksum = picture["attributes"].get("sourceFileChecksum")
            is_done = (picture["attributes"].get("assetDeliveryState") or {}).get("state") == "COMPLETE"
            if checksum in wanted and checksum not in kept and is_done:
                kept[checksum] = picture["id"]
            else:
                api.call("DELETE", f"/appScreenshots/{picture['id']}")
        order = [kept.get(checksum) or upload(api, holder, file) for checksum, file in wanted.items()]
        new = [picture for picture in order if picture not in kept.values()]
        sent += len(new)
        wait_for(api, new)
        if order == [picture["id"] for picture in there] or put_in_order(api, holder, order):
            return sent
    raise SystemExit(f"App Store Connect does not keep all the pictures for {display}")


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--version", required=True)
    ap.add_argument("--platform", action="append", choices=["IOS", "MAC_OS"], required=True)
    ap.add_argument("--texts", required=True, help="docs/store/app-store.json")
    ap.add_argument("--pictures", help="folder with the pictures; without it only the texts are set")
    ap.add_argument("--languages", help="only these locales, separated by commas")
    ap.add_argument("--app", default="6826568136")
    ap.add_argument("--key", required=True)
    ap.add_argument("--key-id", required=True)
    ap.add_argument("--issuer", required=True)
    ap.add_argument("--replace-waiting", action="store_true", help="take back an earlier version that still waits for review")
    ap.add_argument("--dry-run", action="store_true")
    args = ap.parse_args()
    api, texts = Api(args.key, args.key_id, args.issuer, args.dry_run), json.loads(Path(args.texts).read_text("utf-8"))
    only = args.languages.split(",") if args.languages else None
    for platform in args.platform:
        version = ensure_version(api, args.app, platform, args.version, args.replace_waiting)
        if version == "dry-run":
            continue
        for localization in api.call("GET", f"/appStoreVersions/{version}/appStoreVersionLocalizations", params={"limit": 50})["data"]:
            locale = localization["attributes"]["locale"]
            if locale not in texts or (only and locale not in only):
                continue
            changed, sent = set_texts(api, localization, texts[locale], platform), {}
            for name, (of, display) in SETS.items():
                if of == platform and (files := pictures(args.pictures, name, locale)):
                    sent[name] = set_pictures(api, localization, display, files)
            print(f"  {platform} {locale}: texts {', '.join(changed) or 'as they were'}; uploaded {sent or 'no pictures'}", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
