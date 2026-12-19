import io
import json
import subprocess
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

import website_version as site


class WebsiteVersionTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.assets = Path(temp.name)
        self.version = "3.0.0+build"
        self.name = "AniMeido_setup_3.0.0+build.exe"
        self.binary = b"MZ" + bytes(100)
        (self.assets / self.name).write_bytes(self.binary)
        self.release = {"channel": "stable", "version": self.version, "notes": "升级说明"}
        self.legacy = {"latestVersion": "3.0.0", "downloadUrl": "https://dl.animeido.com/" + self.name,
                       "minAppVersion": "1.0.0", "releaseNotes": "升级说明"}
        self.write("release.json", self.release)
        self.write("version.json", self.legacy)

    def write(self, name, obj):
        path = self.assets / name
        path.write_text(json.dumps(obj), encoding="utf-8")
        return path

    def verify(self, installer, manifest=None):
        def fetch(request, **_):
            self.assertEqual(f"AniMeido-ReleaseVerifier/{self.version}", request.get_header("User-agent"))
            url = request.full_url
            if url == self.legacy["downloadUrl"]:
                if isinstance(installer, Exception):
                    raise installer
                return io.BytesIO(installer)
            self.assertEqual("https://dl.animeido.com/updates/win-x64/stable/release.json", url)
            return io.BytesIO((self.assets / "release.json").read_bytes() if manifest is None else manifest)
        with patch.object(site, "urlopen", side_effect=fetch):
            site.verify_public(self.version, self.assets)

    def test_public_installer_must_match_the_build(self):
        self.verify(self.binary)
        for body in [b"", self.binary[:-1], self.binary + b"extra", b"<html>not found</html>", OSError("404")]:
            with self.subTest(body=body), self.assertRaises((ValueError, OSError)):
                self.verify(body)

    def test_old_run_cannot_advertise_after_channel_has_advanced(self):
        with self.assertRaises(ValueError):
            self.verify(self.binary, b'{"version":"3.0.1"}')

    def test_preview_or_mismatched_url_or_notes_rejected_before_request(self):
        for file, obj in [("release.json", dict(self.release, channel="preview")),
                          ("version.json", dict(self.legacy, downloadUrl="https://example.org/test")),
                          ("version.json", dict(self.legacy, releaseNotes="unrelated"))]:
            with self.subTest(obj=obj), patch.object(site, "urlopen") as get:
                self.write(file, obj)
                with self.assertRaises(ValueError):
                    site.verify_public(self.version, self.assets)
                get.assert_not_called()
                self.write(file, self.release if file == "release.json" else self.legacy)

    def test_promote_copies_generated_file_and_identical_rerun_is_a_noop(self):
        dest = self.write("website.json", {"latestVersion": "2.1.1"})
        site.promote(self.version, self.assets, dest)
        self.assertEqual((self.assets / "version.json").read_bytes(), dest.read_bytes())
        dest.write_text(json.dumps(self.legacy, indent=4), encoding="utf-8")
        before = dest.read_bytes()
        site.promote(self.version, self.assets, dest)
        self.assertEqual(before, dest.read_bytes())

    def test_never_overwrite_newer_or_conflicting_or_invalid_entry(self):
        for version in ("3.1.0", "3.0.0", "bad"):
            dest = self.write("website.json", {"latestVersion": version})
            before = dest.read_bytes()
            with self.assertRaises(ValueError):
                site.promote(self.version, self.assets, dest)
            self.assertEqual(before, dest.read_bytes())

    @patch("shutil.which", return_value="apksigner")
    @patch("subprocess.run")
    def test_android_handoff_requires_the_published_apk_and_leaves_windows_alone(self, run, _):
        run.return_value.stdout = "package: name='com.animeido.mobile' versionCode='2' versionName='0.1.1'\n"
        apk = self.assets / "AniMeido-0.1.1-android.apk"
        apk.write_bytes(b"PK" + bytes(1024))
        dest = self.write("android.json", {"latestVersion": None, "downloadUrl": None})
        before = dest.read_bytes()
        for response in [OSError("404"), b"<html>not found</html>", b"PK", apk.read_bytes() + b"extra"]:
            result = response if isinstance(response, OSError) else io.BytesIO(response)
            with self.subTest(response=str(response)[:12]), patch.object(site, "urlopen", side_effect=[result]):
                with self.assertRaises((ValueError, OSError)):
                    site.promote_android("0.1.1", apk, dest)
                self.assertEqual(before, dest.read_bytes())
        with patch.object(site, "urlopen", side_effect=lambda *a, **kw: io.BytesIO(apk.read_bytes())) as request:
            site.promote_android("0.1.1", apk, dest)
            site.promote_android("0.1.1", apk, dest)
        url = "https://dl.animeido.com/AniMeido-0.1.1-android.apk"
        self.assertEqual(url, request.call_args.args[0].full_url)
        self.assertEqual({"latestVersion": "0.1.1", "versionCode": 2, "downloadUrl": url}, site.read(dest))
        self.assertEqual(self.legacy, site.read(self.assets / "version.json"))

    @patch("subprocess.run")
    def test_android_preflight_uses_the_built_apk_and_checks_both_versions(self, run):
        apk = self.assets / "aligned.apk"
        feed = self.write("android.json", {"latestVersion": None, "downloadUrl": None})
        valid = "package: name='com.animeido.mobile' versionCode='2' versionName='0.1.1'\n"
        run.return_value.stdout = valid
        self.assertEqual("0.1.1", site.prepare_android(apk, feed))
        for bad in (valid.replace("0.1.1", "0.1.1-preview"), valid.replace("mobile", "mobile.debug"),
                    valid.replace("Code='2'", "Code='0'"), valid.replace("Code='2'", "Code='invalid'"),
                    valid + "application-debuggable\n"):
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                run.return_value.stdout = bad
                site.prepare_android(apk, feed)
        run.return_value.stdout = valid
        for previous, code in [("0.1.0", 1), ("0.1.0", 2), ("0.1.0", 3), ("0.1.1", 2),
                               ("0.1.2", 1), ("invalid", 1), ("0.1.0", None)]:
            feed = self.write("android.json", {"latestVersion": previous, "versionCode": code,
                              "downloadUrl": f"{site.CDN}/AniMeido-{previous}-android.apk"})
            before = feed.read_bytes()
            with self.subTest(previous=previous, code=code):
                if (previous, code) == ("0.1.0", 1):
                    self.assertEqual("0.1.1", site.prepare_android(apk, feed))
                else:
                    with self.assertRaises(ValueError):
                        site.prepare_android(apk, feed)
                self.assertEqual(before, feed.read_bytes())

    @patch("subprocess.run")
    def test_android_promotion_rechecks_version_code_if_website_advanced(self, run):
        apk = self.assets / "AniMeido-0.1.2-android.apk"
        run.return_value.stdout = "package: name='com.animeido.mobile' versionCode='2' versionName='0.1.2'\n"
        dest = self.write("android.json", {"latestVersion": "0.1.1", "versionCode": 2,
                          "downloadUrl": f"{site.CDN}/AniMeido-0.1.1-android.apk"})
        before = dest.read_bytes()
        with patch.object(site, "urlopen") as download, self.assertRaises(ValueError):
            site.promote_android("0.1.2", apk, dest)
        download.assert_not_called()
        self.assertEqual(before, dest.read_bytes())

    @patch("shutil.which", return_value="apksigner")
    @patch("subprocess.run")
    def test_android_rejects_renamed_debug_wrong_version_and_unsigned_packages(self, run, _):
        apk = self.assets / "AniMeido-0.1.1-android.apk"
        apk.write_bytes(b"PK")
        dest = self.write("android.json", {"latestVersion": None, "downloadUrl": None})
        before = dest.read_bytes()
        valid = "package: name='com.animeido.mobile' versionCode='2' versionName='0.1.1'\n"
        with patch.object(site, "urlopen", side_effect=lambda *a, **kw: io.BytesIO(apk.read_bytes())) as request:
            for output in (valid.replace("mobile", "mobile.debug"), valid.replace("0.1.1", "0.1.0"),
                           valid + "application-debuggable\n"):
                run.return_value.stdout = output
                with self.subTest(output=output), self.assertRaises(ValueError):
                    site.promote_android("0.1.1", apk, dest)
            run.side_effect = [subprocess.CompletedProcess([], 0, valid), subprocess.CalledProcessError(1, "apksigner")]
            with self.assertRaises(subprocess.CalledProcessError):
                site.promote_android("0.1.1", apk, dest)
            self.assertEqual(["apksigner", "verify", apk.name], run.call_args.args[0])
            self.assertTrue(run.call_args.kwargs["check"])
            request.assert_not_called()
            self.assertEqual(before, dest.read_bytes())

    @patch("subprocess.run")
    def test_android_handoff_rejects_wrong_package_feed_and_downgrade_before_download(self, run):
        run.return_value.stdout = "package: name='com.animeido.mobile' versionCode='2' versionName='0.1.1'\n"
        apk = self.assets / "AniMeido-0.1.1-android.apk"
        apk.write_bytes(b"PK")
        dest = self.write("android.json", {"latestVersion": "0.1.2", "versionCode": 3, "downloadUrl": "existing"})
        with patch.object(site, "urlopen") as request:
            for version, file, target in [
                ("0.1.1", apk, dest),
                ("0.1.1", apk, self.assets / "version.json"),
                ("0.1.2", self.assets / "AniMeido-0.1.2-android.apk", dest),
                ("0.1.3", apk, dest),
                ("0.1.3-debug", self.assets / "AniMeido-0.1.3-debug-android.apk", dest),
                ("0.1.3", self.assets / "com.animeido.mobile.debug-Signed.apk", dest),
            ]:
                with self.subTest(version=version, file=file), self.assertRaises(ValueError):
                    site.promote_android(version, file, target)
            request.assert_not_called()
