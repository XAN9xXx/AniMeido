"""Stable Windows and Android download handoff to the website."""
import json
import re
import shutil
import subprocess
import sys
from pathlib import Path
from urllib.request import Request, urlopen

CDN = "https://dl.animeido.com"
NUMBER = r"(?:0|[1-9][0-9]*)"
VERSION = rf"{NUMBER}\.{NUMBER}\.{NUMBER}"


def read(path):
    return json.loads(path.read_bytes())


def website_manifest(version, assets):
    if not re.fullmatch(VERSION + r"(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?", version):
        raise ValueError("The website accepts stable versions only")
    manifest = read(assets / "release.json")
    legacy = read(assets / "version.json")
    expected = {"latestVersion": version.split("+")[0], "downloadUrl": f"{CDN}/AniMeido_setup_{version}.exe",
                "minAppVersion": "1.0.0", "releaseNotes": manifest["notes"]}
    if (manifest["version"] != version or manifest["channel"] != "stable"
            or not isinstance(manifest["notes"], str) or not manifest["notes"].strip() or legacy != expected):
        raise ValueError("Release and website manifest disagree")
    return legacy


def verify_download(artifact, url, headers):
    if not artifact.stat().st_size:
        raise ValueError("Empty release artifact")
    # A 200 HTML error or a partial download must not activate the button.
    with artifact.open("rb") as local, urlopen(Request(url, headers=headers), timeout=45) as public:
        while chunk := local.read(1024 * 1024):
            if public.read(len(chunk)) != chunk:
                raise ValueError("Public download differs from the release artifact")
        if public.read(1):
            raise ValueError("Unexpected bytes after end of download")


def verify_public(version, assets):
    legacy = website_manifest(version, assets)
    headers = {"User-Agent": f"AniMeido-ReleaseVerifier/{version}"}
    verify_download(assets / f"AniMeido_setup_{version}.exe", legacy["downloadUrl"], headers)
    # A failed website-only job can be rerun after another stable release has gone live.
    manifest = (assets / "release.json").read_bytes()
    with urlopen(Request(f"{CDN}/updates/win-x64/stable/release.json", headers=headers), timeout=30) as public:
        if public.read(len(manifest) + 1) != manifest:
            raise ValueError("The public stable channel does not advertise this release")


def promote(version, assets, destination):
    legacy = website_manifest(version, assets)
    if destination.is_symlink():
        raise ValueError("Expected a regular website version.json")
    current = read(destination)
    if current == legacy:
        return
    previous = current["latestVersion"]
    if not re.fullmatch(VERSION, previous):
        raise ValueError("Invalid version in the website feed")
    if tuple(map(int, previous.split("."))) >= tuple(map(int, legacy["latestVersion"].split("."))):
        raise ValueError("Refusing to downgrade or replace an existing website release")
    destination.write_bytes((assets / "version.json").read_bytes())


def android_manifest(apk):
    info = subprocess.run(["aapt2", "dump", "badging", str(apk)], check=True,
                          stdout=subprocess.PIPE, encoding="utf-8").stdout.splitlines()
    if (not info or not info[0].startswith("package: name='com.animeido.mobile' ")
            or "application-debuggable" in info):
        raise ValueError("Expected a non-debuggable com.animeido.mobile APK")
    name = re.search(rf" versionName='({VERSION})'", info[0])
    code = re.search(r" versionCode='([1-9][0-9]*)'", info[0])
    if not name or not code:
        raise ValueError("Expected a stable Android version and a positive versionCode")
    version = name[1]
    return {"latestVersion": version, "versionCode": int(code[1]),
            "downloadUrl": f"{CDN}/AniMeido-{version}-android.apk"}


def require_android_upgrade(current, release):
    if current["latestVersion"] is None and current["downloadUrl"] is None:
        return
    previous = current["latestVersion"]
    code = current.get("versionCode")
    if not isinstance(previous, str) or not re.fullmatch(VERSION, previous) or type(code) is not int or code <= 0:
        raise ValueError("Invalid Android version in the website feed")
    if (tuple(map(int, previous.split("."))) >= tuple(map(int, release["latestVersion"].split(".")))
            or code >= release["versionCode"]):
        raise ValueError("Increase both ApplicationDisplayVersion and ApplicationVersion before releasing")


def prepare_android(apk, feed):
    release = android_manifest(apk)
    require_android_upgrade(read(feed), release)
    return release["latestVersion"]


def verify_android_signature(apk):
    signer = shutil.which("apksigner")
    if not signer:
        raise FileNotFoundError("Add the Android SDK build-tools directory to PATH")
    subprocess.run([signer, "verify", apk.name], cwd=apk.parent, check=True)


def promote_android(version, apk, destination):
    """Publish the link only when the public download matches the signed release artifact."""
    if not re.fullmatch(VERSION, version) or apk.name != f"AniMeido-{version}-android.apk":
        raise ValueError("Expected a versioned stable Android APK")
    if destination.name != "android.json" or destination.is_symlink():
        raise ValueError("Expected the website android.json")
    next_release = android_manifest(apk)
    if next_release["latestVersion"] != version:
        raise ValueError("Expected an APK of the requested version")
    current = read(destination)
    if current != next_release:
        require_android_upgrade(current, next_release)
    verify_android_signature(apk)
    verify_download(apk, next_release["downloadUrl"], {"User-Agent": f"AniMeido-ReleaseVerifier/{version}"})
    if current != next_release:
        destination.write_text(json.dumps(next_release, indent=2) + "\n", encoding="utf-8")


if __name__ == "__main__":
    if len(sys.argv) == 4 and sys.argv[1] == "verify-public":
        verify_public(sys.argv[2], Path(sys.argv[3]))
    elif len(sys.argv) == 5 and sys.argv[1] == "promote":
        promote(sys.argv[2], Path(sys.argv[3]), Path(sys.argv[4]))
    elif len(sys.argv) == 4 and sys.argv[1] == "prepare-android":
        print(prepare_android(Path(sys.argv[2]), Path(sys.argv[3])))
    elif len(sys.argv) == 5 and sys.argv[1] == "promote-android":
        promote_android(sys.argv[2], Path(sys.argv[3]), Path(sys.argv[4]))
    else:
        sys.exit("usage: website_version.py verify-public VERSION ASSETS | promote VERSION ASSETS DESTINATION "
                 "| prepare-android ALIGNED_APK WEBSITE/android.json "
                 "| promote-android VERSION SIGNED_APK WEBSITE/android.json")
