# SPDX-License-Identifier: MPL-2.0
"""Synthetic packager regression source; fixtures are not executable macOS builds."""

import contextlib
import io
import json
from pathlib import Path
import plistlib
import runpy
import sys
import tempfile
import unittest
from unittest import mock


PACKAGER = Path(__file__).resolve().parents[1] / "package-macos.py"
APP_NAME = "Aquavelle.Platform.Desktop"


class MacPackageMetadataTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory(prefix="Aquavelle-package-metadata-tests-")
        self.addCleanup(self.temporary.cleanup)
        self.root = Path(self.temporary.name)
        self.source = self.root / "synthetic-input"
        self.source.mkdir()
        apphost = self.source / APP_NAME
        apphost.write_bytes(b"\xcf\xfa\xed\xfe" + b"synthetic parser fixture; not a native executable")
        apphost.chmod(0o700)
        (self.source / f"{APP_NAME}.runtimeconfig.json").write_text("{}", encoding="utf-8")
        (self.source / "aquavelle.icns").write_bytes(b"synthetic icon parser fixture")
        self.write_versions(["0.2.0"])
        self.output = self.root / "new-output" / "Aquavelle.app"

    def write_versions(self, versions):
        metadata = {"libraries": {f"{APP_NAME}/{version}": {} for version in versions}}
        (self.source / f"{APP_NAME}.deps.json").write_text(json.dumps(metadata), encoding="utf-8")

    def package(self, *options):
        arguments = [str(PACKAGER), "--input", str(self.source), "--output", str(self.output), *options]
        with mock.patch.object(sys, "argv", arguments), contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO()):
            runpy.run_path(str(PACKAGER), run_name="__main__")
        with (self.output / "Contents" / "Info.plist").open("rb") as stream:
            return plistlib.load(stream)

    def test_existing_caller_defaults_to_development_without_changing_bundle_identity(self):
        info = self.package()
        self.assertEqual("development", info["AquavelleReleaseChannel"])
        self.assertEqual("0.2.0", info["AquavelleSourceVersion"])
        self.assertEqual("0.2.0", info["CFBundleVersion"])
        self.assertEqual("0.2.0", info["CFBundleShortVersionString"])
        self.assertEqual("com.innvt.aquavelle", info["CFBundleIdentifier"])
        self.assertNotIn("LSEnvironment", info)
        self.assertNotIn("AquavelleDevelopmentProfile", info)

    def test_pilot_preserves_actual_prerelease_version_and_copies_input_metadata(self):
        version = "0.2.0-pilot.7+source.abc123"
        self.write_versions([version])
        before = (self.source / f"{APP_NAME}.deps.json").read_bytes()
        info = self.package("--release-channel", "pilot")
        self.assertEqual("pilot", info["AquavelleReleaseChannel"])
        self.assertEqual(version, info["AquavelleSourceVersion"])
        self.assertEqual("0.2.0", info["CFBundleVersion"])
        self.assertEqual("0.2.0", info["CFBundleShortVersionString"])
        self.assertEqual(before, (self.output / "Contents" / "MacOS" / f"{APP_NAME}.deps.json").read_bytes())
        self.assertEqual(before, (self.source / f"{APP_NAME}.deps.json").read_bytes())
        self.assertNotIn("LSEnvironment", info)

    def test_build_metadata_is_retained_without_entering_numeric_bundle_version(self):
        self.write_versions(["1.2.3+build.9"])
        info = self.package("--release-channel", "pilot")
        self.assertEqual("1.2.3+build.9", info["AquavelleSourceVersion"])
        self.assertEqual("1.2.3", info["CFBundleVersion"])
        self.assertEqual("1.2.3", info["CFBundleShortVersionString"])

    def test_invalid_channel_is_refused_before_output_is_created(self):
        with self.assertRaises(SystemExit) as error:
            self.package("--release-channel", "production")
        self.assertEqual(2, error.exception.code)
        self.assertFalse(self.output.parent.exists())

    def test_existing_bundle_is_preserved_even_with_a_different_channel(self):
        self.output.mkdir(parents=True)
        marker = self.output / "existing-bundle-marker"
        marker.write_bytes(b"preserve existing complete bundle")
        with self.assertRaises(SystemExit):
            self.package("--release-channel", "pilot")
        self.assertEqual(b"preserve existing complete bundle", marker.read_bytes())
        self.assertEqual([marker], list(self.output.iterdir()))

    def test_missing_or_ambiguous_application_version_cannot_create_a_bundle(self):
        for versions in ([], ["0.2.0", "0.3.0"]):
            with self.subTest(versions=versions):
                self.write_versions(versions)
                with self.assertRaises(SystemExit):
                    self.package("--release-channel", "pilot")
                self.assertFalse(self.output.parent.exists())

    def write_staged_notices(self):
        notices = self.source / "Licences"
        (notices / "framework").mkdir(parents=True, exist_ok=True)
        (notices / "third-party").mkdir(parents=True, exist_ok=True)
        (notices / "LICENSE").write_text("MPL-2.0 fixture license\n", encoding="utf-8")
        (notices / "NOTICE").write_text("Aquavelle fixture notice\n", encoding="utf-8")
        (notices / "THIRD_PARTY_NOTICES.md").write_text("# Third-party notices\n", encoding="utf-8")
        (notices / "framework" / "NOTICE").write_text("Innvt Framework fixture notice\n", encoding="utf-8")
        (notices / "third-party" / "Avalonia-11.3.12-MIT.txt").write_text("MIT fixture\n", encoding="utf-8")

    def test_nonnumeric_application_version_cannot_create_a_bundle(self):
        self.write_versions(["preview-pilot.1"])
        with self.assertRaises(SystemExit):
            self.package()
        self.assertFalse(self.output.parent.exists())

    def test_require_notices_succeeds_and_copies_staged_notices(self):
        self.write_staged_notices()
        info = self.package("--require-notices")
        self.assertEqual("development", info["AquavelleReleaseChannel"])
        bundled = self.output / "Contents" / "MacOS" / "Licences"
        self.assertTrue((bundled / "LICENSE").is_file())
        self.assertTrue((bundled / "NOTICE").is_file())
        self.assertTrue((bundled / "THIRD_PARTY_NOTICES.md").is_file())
        self.assertTrue((bundled / "framework" / "NOTICE").is_file())
        self.assertTrue((bundled / "third-party" / "Avalonia-11.3.12-MIT.txt").is_file())

    def test_require_notices_rejects_missing_notices_or_empty_third_party_dir(self):
        with self.assertRaises(SystemExit) as error:
            self.package("--require-notices")
        self.assertEqual(2, error.exception.code)
        self.assertFalse(self.output.parent.exists())

        for missing in (
            Path("Licences/LICENSE"),
            Path("Licences/NOTICE"),
            Path("Licences/THIRD_PARTY_NOTICES.md"),
            Path("Licences/framework/NOTICE"),
            Path("Licences/third-party/Avalonia-11.3.12-MIT.txt"),
        ):
            with self.subTest(missing=str(missing)):
                staged = self.source / "Licences"
                if staged.exists():
                    for p in sorted(staged.rglob("*"), reverse=True):
                        if p.is_file():
                            p.unlink()
                        elif p.is_dir():
                            p.rmdir()
                    staged.rmdir()
                self.write_staged_notices()
                (self.source / missing).unlink()
                with self.assertRaises(SystemExit) as err:
                    self.package("--require-notices")
                self.assertEqual(2, err.exception.code)
                self.assertFalse(self.output.parent.exists())


if __name__ == "__main__":
    unittest.main()
