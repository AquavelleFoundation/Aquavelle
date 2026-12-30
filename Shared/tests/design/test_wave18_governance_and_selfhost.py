# SPDX-License-Identifier: MPL-2.0
import hashlib
import json
import pathlib
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[3]
FRAMEWORK_PUBLIC_SOURCE = ROOT.parents[1] / "Framework/eng/PublicSource.json"


class Wave18GovernanceAndSelfHostTests(unittest.TestCase):
    def test_r1023_r1030_service_source_manifest_has_zero_drift_and_complete_contracts(self):
        manifest_path = ROOT / "Server/release/service-source.json"
        data = json.loads(manifest_path.read_text(encoding="utf-8"))

        expected_framework_sha = hashlib.sha256(FRAMEWORK_PUBLIC_SOURCE.read_bytes()).hexdigest()
        self.assertEqual(expected_framework_sha, data["framework"]["controlSha256"])

        listed = set()
        for row in data["rows"]:
            rel = row["path"]
            listed.add(rel)
            fp = ROOT / rel
            self.assertTrue(fp.is_file(), f"Missing listed file: {rel}")
            raw = fp.read_bytes()
            self.assertEqual(row["size"], len(raw), f"Size drift in {rel}")
            self.assertEqual(row["sha256"], hashlib.sha256(raw).hexdigest(), f"SHA-256 drift in {rel}")

        contracts_dir = ROOT / "Shared/src/Aquavelle.Platform.Contracts"
        for cs_file in contracts_dir.rglob("*.cs"):
            rel = cs_file.relative_to(ROOT).as_posix()
            if "/obj/" in rel or "/bin/" in rel:
                continue
            self.assertIn(rel, listed, f"Unlisted platform contract: {rel}")

        for required_contract in (
            "Shared/src/Aquavelle.Platform.Contracts/ExternalDependencyCatalog.cs",
            "Shared/src/Aquavelle.Platform.Contracts/GroveResourceDiscussionPolicy.cs",
            "Shared/src/Aquavelle.Platform.Contracts/InteroperabilitySyncPolicy.cs",
        ):
            self.assertIn(required_contract, listed)

    def test_r1023_r1028_self_host_baseline_compose_env_and_guides_are_complete(self):
        compose = (ROOT / "Server/deploy/self-host/compose.yml").read_text(encoding="utf-8")
        env_example = (ROOT / "Server/deploy/self-host/operator.env.example").read_text(encoding="utf-8")
        guide = (ROOT / "Server/deploy/self-host/README.md").read_text(encoding="utf-8")
        server_readme = (ROOT / "Server/README.md").read_text(encoding="utf-8")
        dockerfile = (ROOT / "Server/Dockerfile").read_text(encoding="utf-8")

        for service in ("gateway:", "identity:", "community:", "content:", "appservices:", "postgres:", "clamav:"):
            self.assertIn(service, compose)
        for required_var in (
            "AQUAVELLE_INSTANCE=",
            "AQUAVELLE_PUBLIC_HOST=",
            "AQUAVELLE_POSTGRES_PASSWORD=",
            "AQUAVELLE_SIGNING_PASSWORD=",
            "AQUAVELLE_ENCRYPTION_PASSWORD=",
        ):
            self.assertIn(required_var, env_example)

        for topic in ("TLS", "restore", "upgrade", "lost", "operator"):
            self.assertIn(topic.lower(), (guide + "\n" + server_readme).lower())

        self.assertIn("COPY Dependencies/InnvtFramework/ Dependencies/InnvtFramework/", dockerfile)
        self.assertIn("HEALTHCHECK", dockerfile)
        self.assertIn("USER $APP_UID", dockerfile)

    def test_r814_r885_r1034_figma_reconciliation_and_shared_feature_register(self):
        coverage = json.loads((ROOT / "docs/redesign/FIGMA_DESIGN_COVERAGE.json").read_text(encoding="utf-8"))
        self.assertEqual(34, len(coverage["screenFamilies"]))
        self.assertEqual(35, len(coverage["websiteRoutes"]))
        for tag in ("Pending", "Completed", "Approved", "Published"):
            self.assertIn(tag, coverage["designStatusContract"])

        rec = coverage["wave18Reconciliation"]
        self.assertEqual("5XXiRwpfXGwyaZ4be0i24A", rec["figmaFileKey"])
        self.assertEqual("PASS_SPOT_CHECK_20261125", rec["coordinatorSpotCheck"])
        self.assertEqual("APPROVED_PHASE1_DESIGN_20261208", rec["humanPhase1Approval"])
        self.assertTrue(rec["canvasUntouchedSinceApproval"])
        self.assertTrue(rec["wave17RuntimeParityPassed"])
        self.assertEqual(["Pending", "Completed", "Approved", "Published"], rec["fourTagContractVerified"])

        register = (ROOT / "docs/platform/SHARED_FEATURE_REGISTER.md").read_text(encoding="utf-8")
        for expected in ("Aquavelle", "Tapal", "Kanakkupilla", "Innvt.Framework.Modules.Chat", "Innvt.Framework.AI.Ava", "5XXiRwpfXGwyaZ4be0i24A"):
            self.assertIn(expected, register)


if __name__ == "__main__":
    unittest.main()
