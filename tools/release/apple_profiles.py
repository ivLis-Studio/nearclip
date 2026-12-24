"""Install matching App Store profiles for an ephemeral Xcode runner and pin export signing."""
import base64
import json
import os
from pathlib import Path
import plistlib
import subprocess
import tempfile

from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.serialization import pkcs12

from appstore_submit import Api

APP = "studio.ivlis.nearclip"
TARGETS = {
    "IOS": {"NearclipiOS": APP, "NearclipShare": APP + ".share", "NearclipWidgets": APP + ".widgets"},
    "MAC_OS": {"NearclipAppStore": APP, "NearclipAppStoreShare": APP + ".share"},
}


def identity(variable):
    _, cert, _ = pkcs12.load_key_and_certificates(
        base64.b64decode(os.environ[variable]), os.environ["ASC_SIGNING_PASSWORD"].encode())
    if cert is None:
        raise SystemExit(f"{variable} contains no certificate")
    return cert


def fingerprint(cert):
    # Xcode accepts the SHA-1 fingerprint as a certificate selector.
    return cert.fingerprint(hashes.SHA1()).hex().upper()


def profile_for(api, bundle, platform, team, signer):
    records = api.call("GET", "/bundleIds", params={"filter[identifier]": bundle})["data"]
    bundle_id, = [r["id"] for r in records if r["attributes"]["identifier"] == bundle]
    kind = "IOS_APP_STORE" if platform == "IOS" else "MAC_APP_STORE"
    profiles = api.call("GET", f"/bundleIds/{bundle_id}/profiles", params={"limit": 100})["data"]
    for record in sorted(profiles, key=lambda p: p["attributes"]["expirationDate"], reverse=True):
        attrs = record["attributes"]
        if attrs["profileType"] != kind or attrs["profileState"] != "ACTIVE":
            continue
        raw = base64.b64decode(attrs["profileContent"])
        profile = plistlib.loads(subprocess.check_output(["security", "cms", "-D"], input=raw))
        ent = profile["Entitlements"]
        app_id = ent.get("application-identifier") or ent.get("com.apple.application-identifier")
        if app_id != f"{team}.{bundle}" or profile["TeamIdentifier"] != [team]:
            continue
        if signer.public_bytes(serialization.Encoding.DER) not in profile["DeveloperCertificates"]:
            continue
        if platform == "IOS" and "group." + APP not in ent.get("com.apple.security.application-groups", []):
            continue
        return profile["UUID"], raw
    raise SystemExit(f"No active {kind} profile for {bundle} matching the distribution identity and entitlements")


def configure(api, platform, output, profiles_dir):
    with open("tools/release/ExportOptions-AppStore.plist", "rb") as f:
        options = plistlib.load(f)
    team = options["teamID"]
    cert = identity("ASC_DISTRIBUTION_P12_B64")
    options.update(signingStyle="manual", signingCertificate=fingerprint(cert), provisioningProfiles={})
    if platform == "MAC_OS":
        options["installerSigningCertificate"] = fingerprint(identity("ASC_INSTALLER_P12_B64"))
    targets = {}
    profiles_dir.mkdir(exist_ok=True, parents=True)
    for target, bundle in TARGETS[platform].items():
        uuid, raw = profile_for(api, bundle, platform, team, cert)
        suffix = "mobileprovision" if platform == "IOS" else "provisionprofile"
        (profiles_dir / f"{uuid}.{suffix}").write_bytes(raw)
        options["provisioningProfiles"][bundle] = uuid
        targets[target] = {"settings": {"base": {
            "CODE_SIGN_STYLE": "Manual", "CODE_SIGN_IDENTITY": "Apple Distribution",
            "DEVELOPMENT_TEAM": team, "PROVISIONING_PROFILE_SPECIFIER": uuid,
        }}}
        print(f"Verified App Store profile for {bundle}")
    # Scope signing changes to these targets on this runner. Local builds stay automatic.
    with tempfile.NamedTemporaryFile(mode="w", suffix=".json", dir="apple") as spec:
        json.dump({"include": ["project.yml"], "targets": targets}, spec)
        spec.flush()
        subprocess.run(["xcodegen", "generate", "--spec", spec.name], check=True)
    with output.open("wb") as f:
        plistlib.dump(options, f)


if __name__ == "__main__":
    client = Api(os.environ["ASC_KEY_PATH"], os.environ["ASC_KEY_ID"], os.environ["ASC_ISSUER_ID"], True)
    configure(client, os.environ["PLATFORM"], Path(os.environ["RUNNER_TEMP"]) / "ManualExport.plist",
              Path.home() / "Library/Developer/Xcode/UserData/Provisioning Profiles")
