"""Validate Linux .deb, AUR, and AppStream metainfo packaging scripts."""

import hashlib
import json
from pathlib import Path
import subprocess
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[2]


class LinuxPackagingScriptTests(unittest.TestCase):
    def setUp(self):
        self.directory = tempfile.TemporaryDirectory()
        self.addCleanup(self.directory.cleanup)
        self.work = Path(self.directory.name)

    def test_render_metainfo_injects_release_version_and_github_tag(self):
        output = self.work / "rendered.metainfo.xml"
        result = subprocess.run(
            [
                "python3",
                str(ROOT / "scripts/Render-LinuxMetainfo.py"),
                str(ROOT / "packaging/linux/io.github.fenris159.SrvSurvey.metainfo.xml"),
                str(output),
                "2.1.3.0-rc.77.30",
                "xp2-v2.1.3.0-rc.77.30",
                "2026-12-01",
            ],
            capture_output=True,
            text=True,
            check=False,
            timeout=10,
        )
        self.assertEqual(0, result.returncode, result.stderr)
        xml = output.read_text(encoding="utf-8")
        self.assertIn('version="2.1.3.0~rc.77.30" type="development" date="2026-12-01"', xml)
        self.assertIn("https://github.com/Fenris159/SrvSurvey/releases/tag/xp2-v2.1.3.0-rc.77.30", xml)
        self.assertIn("<url type=\"homepage\">https://github.com/Fenris159/SrvSurvey</url>", xml)

        invalid = subprocess.run(
            [
                "python3",
                str(ROOT / "scripts/Render-LinuxMetainfo.py"),
                str(ROOT / "packaging/linux/io.github.fenris159.SrvSurvey.metainfo.xml"),
                str(self.work / "bad.xml"),
                "not-a-version",
                "xp2-vbad",
                "2026-12-01",
            ],
            capture_output=True,
            text=True,
            check=False,
            timeout=10,
        )
        self.assertEqual(2, invalid.returncode)

    def test_aur_script_generates_valid_rc_and_stable_pkgbuild_and_srcinfo(self):
        tarball = self.work / "SrvSurvey-XP-2.1.3.0-rc.77.30-linux-x64.tar.gz"
        tarball.write_bytes(b"synthetic-tarball-rc")
        expected_sha = hashlib.sha256(tarball.read_bytes()).hexdigest()

        rc_dir = self.work / "aur-rc"
        rc_result = subprocess.run(
            [
                "bash",
                str(ROOT / "scripts/New-LinuxAurPackage.sh"),
                "2.1.3.0-rc.77.30",
                "xp2-v2.1.3.0-rc.77.30",
                str(tarball),
                str(rc_dir),
            ],
            capture_output=True,
            text=True,
            check=False,
            timeout=10,
        )
        self.assertEqual(0, rc_result.returncode, rc_result.stderr)
        rc_pkgbuild = (rc_dir / "PKGBUILD").read_text(encoding="utf-8")
        rc_srcinfo = (rc_dir / ".SRCINFO").read_text(encoding="utf-8")
        self.assertIn("pkgname=srvsurvey-rc-bin", rc_pkgbuild)
        self.assertIn("pkgver=2.1.3.0rc77.30", rc_pkgbuild)
        self.assertIn("url='https://github.com/Fenris159/SrvSurvey'", rc_pkgbuild)
        self.assertIn("license=('GPL-3.0-only')", rc_pkgbuild)
        self.assertIn("options=('!strip' '!debug')", rc_pkgbuild)
        self.assertIn(f"sha256sums=('{expected_sha}')", rc_pkgbuild)
        self.assertIn('"packageManager": "aur"', rc_pkgbuild)
        self.assertIn("pkgbase = srvsurvey-rc-bin", rc_srcinfo)
        self.assertIn("\tconflicts = srvsurvey-bin", rc_srcinfo)
        self.assertIn(f"\tsha256sums = {expected_sha}", rc_srcinfo)

        stable_tarball = self.work / "SrvSurvey-XP-2.1.3.0-linux-x64.tar.gz"
        stable_tarball.write_bytes(b"synthetic-tarball-stable")
        stable_dir = self.work / "aur-stable"
        stable_result = subprocess.run(
            [
                "bash",
                str(ROOT / "scripts/New-LinuxAurPackage.sh"),
                "2.1.3.0",
                "xp2-v2.1.3.0",
                str(stable_tarball),
                str(stable_dir),
            ],
            capture_output=True,
            text=True,
            check=False,
            timeout=10,
        )
        self.assertEqual(0, stable_result.returncode, stable_result.stderr)
        stable_pkgbuild = (stable_dir / "PKGBUILD").read_text(encoding="utf-8")
        stable_srcinfo = (stable_dir / ".SRCINFO").read_text(encoding="utf-8")
        self.assertIn("pkgname=srvsurvey-bin", stable_pkgbuild)
        self.assertIn("pkgver=2.1.3.0", stable_pkgbuild)
        self.assertIn("pkgbase = srvsurvey-bin", stable_srcinfo)
        self.assertIn("\tconflicts = srvsurvey-rc-bin", stable_srcinfo)

    def test_deb_script_packages_metadata_marker_and_rc_version_ordering(self):
        publish_dir = self.work / "publish"
        openxr_dir = publish_dir / "OpenXR"
        openxr_dir.mkdir(parents=True)
        for exe in ("SrvSurvey.Desktop", "SrvSurvey.ReplayController"):
            path = publish_dir / exe
            path.write_text("#!/bin/sh\nexit 0\n", encoding="utf-8")
            path.chmod(0o755)
        (publish_dir / "release-package.json").write_text("{}", encoding="utf-8")
        for oxr in (
            "libSrvSurveyLinuxOpenXrOverlay.so",
            "libopenxr_loader.so.1",
            "Khronos-OpenXR-LICENSE",
            "JsonCpp-LICENSE",
        ):
            (openxr_dir / oxr).write_text(oxr, encoding="utf-8")
        icon = self.work / "srvsurvey.png"
        icon.write_bytes(b"\x89PNG\r\n\x1a\nfake")
        deb_output = self.work / "SrvSurvey-XP-2.1.3.0-rc.77.30-amd64.deb"

        result = subprocess.run(
            [
                "bash",
                str(ROOT / "scripts/New-LinuxDebPackage.sh"),
                str(publish_dir),
                "2.1.3.0-rc.77.30",
                str(icon),
                str(deb_output),
            ],
            capture_output=True,
            text=True,
            check=False,
            timeout=20,
        )
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertTrue(deb_output.is_file())

        deb_version = subprocess.check_output(
            ["dpkg-deb", "--field", str(deb_output), "Version"], text=True
        ).strip()
        self.assertEqual("2.1.3.0~rc.77.30", deb_version)
        cmp_result = subprocess.run(
            ["dpkg", "--compare-versions", deb_version, "lt", "2.1.3.0"], check=False
        )
        self.assertEqual(0, cmp_result.returncode, "RC .deb version must sort strictly before final release.")

        homepage = subprocess.check_output(
            ["dpkg-deb", "--field", str(deb_output), "Homepage"], text=True
        ).strip()
        self.assertEqual("https://github.com/Fenris159/SrvSurvey", homepage)

        extracted = self.work / "extracted"
        subprocess.run(["dpkg-deb", "-x", str(deb_output), str(extracted)], check=True)
        marker = json.loads(
            (extracted / "usr/lib/srvsurvey/linux-package-manager.json").read_text(encoding="utf-8")
        )
        self.assertEqual(
            {
                "schemaVersion": 1,
                "packageManager": "deb",
                "packageName": "srvsurvey",
                "launcherPath": "/usr/bin/srvsurvey",
            },
            marker,
        )
        self.assertTrue((extracted / "usr/bin/srvsurvey").is_file())
        self.assertTrue((extracted / "usr/share/doc/srvsurvey/copyright").is_file())


if __name__ == "__main__":
    unittest.main()
