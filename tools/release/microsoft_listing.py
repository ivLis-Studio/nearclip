#!/usr/bin/env python3
"""Sets the listing of the Microsoft Store draft submission in every language (Partner Center submission API).

    python3 tools/release/microsoft_listing.py --version 1.9.0 --app 9PNQ3Z9S83QS [--texts docs/store/microsoft-listing.json]
        [--pictures promo/out/store --package Nearclip-1.9.0.msixbundle] [--dry-run]

Run it after "msstore publish ... --noCommit" created the draft with the new package, and before the draft is submitted. "What's new" always changes. It is
docs/releases/VERSION/microsoft/whatsnew-*, or the one for Google Play when a version has none of its own, and a language without one gets the English text.
--texts also sets the description, the features and the search terms. --pictures is the folder that promo/stores.sh fills: screenshots/<language>, art and trailer.
Partner Center takes all files of a submission in one ZIP, so with pictures the package goes in there again. Credentials: MS_TENANT_ID, MS_CLIENT_ID, MS_CLIENT_SECRET
(docs/RELEASING.md).
"""
import argparse, base64, json, os, sys, tempfile, time, urllib.error, urllib.parse, urllib.request, zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
API = "https://manage.devcenter.microsoft.com"
LIMIT = 1500
NOTES = {"en-us": "en-US", "ko-kr": "ko-KR", "ja-jp": "ja-JP", "zh-hans": "zh-CN", "zh-hant": "zh-TW", "es-es": "es-ES", "de-de": "de-DE"}
FOLDERS = {"en-us": "en", "ko-kr": "ko", "ja-jp": "ja", "zh-hans": "zh-Hans", "zh-hant": "zh-Hant", "es-es": "es", "de-de": "de"}
ART = {"Icon": "StoreLogo-300x300.png", "StoreLogoSquare": "BoxArt-2160x2160.png", "StoreLogo9x16": "PosterArt-1440x2160.png", "PromotionalArt16x9": "SuperHeroArt-3840x2160.png"}
BLOCK = 4 * 1024 * 1024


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


def apply_texts(submission, texts):
    for language, listing in submission["listings"].items():
        if own := texts.get(language.lower()):
            listing["baseListing"] |= {"description": own["description"], "shortDescription": own["shortDescription"], "features": own["features"], "keywords": own["searchTerms"]}


def apply_pictures(submission, folder, texts):
    """The pictures and films in the folder take the place of the ones that are there. Returns the files by the names they have in the submission."""
    files = {}

    def place(name, path):
        files[name] = path
        return name
    for code, listing in submission["listings"].items():
        language, images = FOLDERS.get(code.lower()), listing["baseListing"].get("images") or []
        if not language:
            continue
        new = []
        shots = sorted((folder / "screenshots" / language).glob("*.png"))
        captions = texts.get(code.lower(), {}).get("screenshotCaptions", [])
        if shots and len(captions) != len(shots):
            raise SystemExit(f"{len(shots)} screenshots and {len(captions)} captions for {code}")
        for shot, caption in zip(shots, captions):
            new.append({"fileName": place(f"{language}-{shot.name}", shot), "fileStatus": "PendingUpload", "description": caption, "imageType": "Screenshot"})
        for kind, name in ART.items():
            path = next((p for p in (folder / "art" / language / name, folder / "art" / name) if p.is_file()), None)
            if path:
                new.append({"fileName": place(f"{language}-{name}" if path.parent.name == language else name, path), "fileStatus": "PendingUpload", "description": "", "imageType": kind})
        replaced = {image["imageType"] for image in new}
        for image in images:
            if image["imageType"] in replaced:
                image["fileStatus"] = "PendingDelete"
        listing["baseListing"]["images"] = images + new
    films = {language: folder / "trailer" / f"Nearclip-trailer-{language}.mp4" for language in FOLDERS.values()}
    films = {language: film for language, film in films.items() if film.is_file()}
    if films:
        assets = {}
        for code in submission["listings"]:
            language = FOLDERS.get(code.lower())
            language = language if language in films else "en"
            still = films[language].with_name(f"Nearclip-trailer-{language}-thumbnail.png")
            assets.setdefault(language, {})[code] = {"title": texts.get(code.lower(), texts["en-us"])["trailerTitle"], "imageList": [{"fileName": place(still.name, still)}]}
        submission["trailers"] = [{"videoFileName": place(films[language].name, films[language]), "trailerAssets": each} for language, each in assets.items()]
    return files


def pack(path, files):
    with zipfile.ZipFile(path, "w", zipfile.ZIP_STORED) as archive:
        for name, file in files.items():
            archive.write(file, name)


def upload(url, path, tries=4):
    """In blocks, as a ZIP of this size is too large for one request."""
    ids = []
    with open(path, "rb") as file:
        while part := file.read(BLOCK):
            ids.append(base64.b64encode(f"{len(ids):08d}".encode()).decode())
            put(f"{url}&comp=block&blockid={urllib.parse.quote(ids[-1], safe='')}", part, tries)
    put(f"{url}&comp=blocklist", ("<?xml version='1.0' encoding='utf-8'?><BlockList>" + "".join(f"<Latest>{i}</Latest>" for i in ids) + "</BlockList>").encode(), tries)


def put(url, data, tries):
    for attempt in range(tries):
        try:
            with urllib.request.urlopen(urllib.request.Request(url, data=data, method="PUT", headers={"Content-Type": "application/octet-stream"}), timeout=180):
                return
        except (urllib.error.URLError, TimeoutError) as problem:
            if attempt == tries - 1:
                # The address carries its own permission, so it is not printed.
                raise SystemExit(f"the upload to Partner Center failed: {getattr(problem, 'code', problem)}")
            time.sleep(5 * (attempt + 1))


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


def same(a, b):
    return (a or "").split() == (b or "").split()


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--version", required=True)
    ap.add_argument("--app", required=True)
    ap.add_argument("--texts", type=Path)
    ap.add_argument("--pictures", type=Path)
    ap.add_argument("--package", type=Path, help="the bundle of the draft, needed with --pictures")
    ap.add_argument("--dry-run", action="store_true")
    args = ap.parse_args()
    news = notes(folder_of(ROOT / "docs/releases" / args.version))
    texts = json.loads(args.texts.read_text("utf-8")) if args.texts else {}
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
    own, english = apply(submission, news)
    apply_texts(submission, texts)
    files = {}
    if args.pictures and args.pictures.is_dir():
        files = apply_pictures(submission, args.pictures, texts)
        waiting = [package["fileName"] for package in submission["applicationPackages"] if package["fileStatus"] == "PendingUpload"]
        if waiting and (not args.package or waiting != [args.package.name]):
            raise SystemExit(f"--package has to be {waiting}")
        files |= {args.package.name: args.package} if waiting else {}
    if args.dry_run:
        print(f"would set What's new in {', '.join(own)}; English in {', '.join(english) or 'none'}; files: {', '.join(files) or 'none'}")
        return 0
    if files:
        with tempfile.TemporaryDirectory() as folder:
            archive = Path(folder) / "submission.zip"
            pack(archive, files)
            upload(submission["fileUploadUrl"], archive)
    request("PUT", draft, token, body=submission)
    saved = request("GET", draft, token)["listings"]
    wrong = [l for l in saved if not same(saved[l]["baseListing"].get("releaseNotes"), news.get(l.lower()) or news["en-us"])
             or l.lower() in texts and not same(saved[l]["baseListing"].get("description"), texts[l.lower()]["description"])]
    if wrong:
        raise SystemExit(f"The listing was not saved for {', '.join(wrong)}")
    print(f"What's new set in {', '.join(own)}; English in {', '.join(english) or 'none'}; {len(files)} files")
    return 0


if __name__ == "__main__":
    sys.exit(main())
