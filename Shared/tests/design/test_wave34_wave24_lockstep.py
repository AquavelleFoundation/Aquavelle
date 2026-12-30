# SPDX-License-Identifier: MPL-2.0
# Copyright Aquavelle contributors
"""Verify R645, R767, and Framework Wave 24 lockstep pins and mobile native readiness."""

import hashlib
import json
from pathlib import Path
import re
import unittest
from xml.etree import ElementTree


REPO_ROOT = Path(__file__).resolve().parents[3]
FW_ROOT = REPO_ROOT.parents[1] / "Framework"


class Wave34Wave24LockstepTests(unittest.TestCase):
    def test_r645_r767_framework_wave24_lockstep_and_dependency_disposition(self):
        pub_source = FW_ROOT / "eng/PublicSource.json"
        self.assertTrue(pub_source.is_file(), f"Missing {pub_source}")
        pub_raw = pub_source.read_bytes()
        pub_sha = hashlib.sha256(pub_raw).hexdigest()
        pub_json = json.loads(pub_raw.decode("utf-8"))
        self.assertGreaterEqual(len(pub_json["files"]), 815)

        aq_pub = json.loads((REPO_ROOT / "Shared/scripts/public-source.json").read_text(encoding="utf-8"))
        srv_pub = json.loads((REPO_ROOT / "Server/release/service-source.json").read_text(encoding="utf-8"))
        self.assertEqual(pub_sha, aq_pub["frameworkControlSha256"])
        self.assertEqual(pub_sha, srv_pub["framework"]["controlSha256"])

        disposition = FW_ROOT / "docs/r767-sdk-pkcs-and-mobile-dependency-disposition.md"
        self.assertTrue(disposition.is_file(), f"Missing {disposition}")
        disp_text = disposition.read_text(encoding="utf-8")
        for token in (
            "10.0.401",
            "10.0.12",
            "12.1.4",
            "4.153.1",
            "14.2.1.301",
            "3.0.6-innvt.owned2",
            "Xcode 27.x",
            "27.2",
            "CSSM_ModuleLoad()",
        ):
            self.assertIn(token, disp_text)

        global_json = json.loads((REPO_ROOT / "App/global.json").read_text(encoding="utf-8"))
        versions_text = (FW_ROOT / "eng/Versions.props").read_text(encoding="utf-8")
        sdk_ver = re.search(r"<InnvtDotNetSdkVersion>([^<]+)</InnvtDotNetSdkVersion>", versions_text).group(1)
        workload_ver = re.search(r"<InnvtWorkloadSetVersion>([^<]+)</InnvtWorkloadSetVersion>", versions_text).group(1)
        self.assertEqual(sdk_ver, global_json["sdk"]["version"])
        self.assertEqual(workload_ver, global_json["sdk"]["workloadVersion"])

    def test_zero_direct_pkcs_dependencies_and_staged_ava_mobile_natives(self):
        for rel in (
            "Shared/Directory.Packages.props",
            "App/Directory.Packages.props",
        ):
            xml_text = (REPO_ROOT / rel).read_text(encoding="utf-8")
            self.assertNotIn("System.Security.Cryptography.Pkcs", xml_text, f"Unexpected PKCS pin in {rel}")

        for scope in ("Shared/src", "App/src"):
            for csproj in (REPO_ROOT / scope).rglob("*.csproj"):
                xml_text = csproj.read_text(encoding="utf-8")
                self.assertNotIn("System.Security.Cryptography.Pkcs", xml_text, f"Unexpected PKCS reference in {csproj}")
                # Ensure all Framework PackageVersions remain centrally managed.
                root = ElementTree.fromstring(xml_text)
                for pkg_ref in root.findall(".//PackageReference"):
                    self.assertNotIn("Version", pkg_ref.attrib, f"Inline version override in {csproj}")

        ava_native_root = FW_ROOT / "artifacts/native/ava"
        for rel in (
            "osx-arm64/libava_mobile_ffi.dylib",
            "android-arm64/libava_mobile_ffi.so",
            "android-x64/libava_mobile_ffi.so",
            "AvaMobileFfi.xcframework/Info.plist",
        ):
            candidate = ava_native_root / rel
            self.assertTrue(candidate.is_file(), f"Missing staged Ava native binary: {candidate}")
            self.assertGreater(candidate.stat().st_size, 0)


if __name__ == "__main__":
    unittest.main()
