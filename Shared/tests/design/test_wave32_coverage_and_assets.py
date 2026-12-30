# SPDX-License-Identifier: MPL-2.0
# Copyright Aquavelle contributors
"""Verify R364 asset/checklist preservation, R368 Framework single-source reuse, and R322 notices."""

import hashlib
import json
from pathlib import Path
import re
import unittest


REPO_ROOT = Path(__file__).resolve().parents[3]
FW_ROOT = REPO_ROOT.parents[1] / "Framework"
EXPECTED_BRANDMARK_SHA256 = "7a57f88156147983067137730d35a665efe0a44a356cd673bb089931b6b18852"


class Wave32CoverageAndAssetsTests(unittest.TestCase):
    def test_brand_mark_and_checklist_preserved_and_framework_pin_current(self):
        mark_path = REPO_ROOT / "Shared/src/Aquavelle.Presentation/Design/BrandMarkGeometry.g.cs"
        mark_sha = hashlib.sha256(mark_path.read_bytes()).hexdigest()
        self.assertEqual(EXPECTED_BRANDMARK_SHA256, mark_sha)

        checklist_path = REPO_ROOT / "docs/AQUAVELLE_REDESIGN_CHECKLIST.md"
        lines = checklist_path.read_text(encoding="utf-8").splitlines()
        req_count = sum(1 for ln in lines if re.match(r"^- \[( |x)\] R\d+\s*(?:—|-)\s*", ln))
        self.assertEqual(1284, req_count)

        fw_pub_sha = hashlib.sha256((FW_ROOT / "eng/PublicSource.json").read_bytes()).hexdigest()
        pub_pin = json.loads((REPO_ROOT / "Shared/scripts/public-source.json").read_text(encoding="utf-8"))
        srv_pin = json.loads((REPO_ROOT / "Server/release/service-source.json").read_text(encoding="utf-8"))
        self.assertEqual(fw_pub_sha, pub_pin["frameworkControlSha256"])
        self.assertEqual(fw_pub_sha, srv_pin["framework"]["controlSha256"])

        for rel in (
            "Shared/THIRD_PARTY_NOTICES.md",
            "App/THIRD_PARTY_NOTICES.md",
            "Shared/docs/third-party/resolved-platform-dependencies.json",
        ):
            target = REPO_ROOT / rel
            self.assertTrue(target.is_file(), f"Missing third-party inventory {rel}")
            self.assertGreater(target.stat().st_size, 0)

    def test_single_source_framework_reuse_and_zero_legacy_brand_hits(self):
        strict_no_duplicate = re.compile(
            r"\bclass\s+(?:InnvtSpatialShell|PasswordField|LiveTextBlock|AvaUnifiedAiClient|AppUpdateManifestEvaluator|AppUninstallPlanner)\b"
        )
        thin_wrapper_allowed = re.compile(r"\bclass\s+(?:GlassSurface|IconView)\b")
        for src_rel in ("Shared/src", "App/src"):
            for cs in (REPO_ROOT / src_rel).rglob("*.cs"):
                text = cs.read_text(encoding="utf-8", errors="replace")
                self.assertIsNone(
                    strict_no_duplicate.search(text),
                    f"Duplicate Framework control/engine declaration in {cs}",
                )
                if thin_wrapper_allowed.search(text):
                    self.assertIn("Innvt.Framework.Avalonia.Controls.", text, f"Non-delegating wrapper in {cs}")
                    self.assertLessEqual(len(text.splitlines()), 50, f"Unexpected large wrapper in {cs}")
                    self.assertNotIn("ISkiaSharpApiLeaseFeature", text)
                    self.assertNotIn("Geometry.Parse", text)

        legacy_re = re.compile(r"jovith", re.IGNORECASE)
        for target_rel in (
            "Shared/src",
            "Shared/scripts",
            "App/src",
            "App/tests",
            "Website/src",
        ):
            target = REPO_ROOT / target_rel
            files = [target] if target.is_file() else [
                p for p in target.rglob("*")
                if p.is_file() and "node_modules" not in p.parts and ".git" not in p.parts
            ]
            for f in files:
                if f.suffix.lower() in (".png", ".ico", ".icns", ".jpg", ".webp", ".woff2", ".bin", ".a", ".so", ".dylib"):
                    continue
                content = f.read_text(encoding="utf-8", errors="replace")
                self.assertIsNone(legacy_re.search(content), f"Found legacy brand reference in {f}")


if __name__ == "__main__":
    unittest.main()
