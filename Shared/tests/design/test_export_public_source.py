# SPDX-License-Identifier: MPL-2.0
"""Boundary cases for the genuinely bound shared approved provider.

Fixtures approve only their own temporary source controls. They use the real
reviewed shared implementation, never a fake exporter or an implicit skip.
Before coherent binding/adoption, setup fails with an actionable hold.
"""
import builtins
import hashlib
import json
import os
import shutil
import subprocess
import sys
import tempfile
import unittest
import types
from contextlib import contextmanager
from unittest.mock import patch
from pathlib import Path, PureWindowsPath

SOURCE_ROOT = Path(__file__).resolve().parents[3]


class PublicExportTests(unittest.TestCase):
    def setUp(self):
        # A normal trusted in-process loader must not create fixture caches.
        # This suite-owned policy is restored for the surrounding test process.
        bytecode_policy = patch.object(sys, "dont_write_bytecode", True)
        bytecode_policy.start(); self.addCleanup(bytecode_policy.stop)
        temporary = tempfile.TemporaryDirectory(prefix="aquavelle-public-export-")
        self.addCleanup(temporary.cleanup)
        self.fixture = Path(temporary.name).resolve()
        self.root = self.fixture / "source"
        self.script = self.root / "Shared/scripts/export-public-source.py"
        selector_environment = patch.dict(os.environ)
        selector_environment.start(); self.addCleanup(selector_environment.stop)
        os.environ.pop("INNVT_FRAMEWORK_ROOT", None)
        self.script.parent.mkdir(parents=True)
        shutil.copyfile(SOURCE_ROOT / "Shared/scripts/export-public-source.py", self.script)
        for name in ("innvt-public-source.py", "public-source.json"):
            shutil.copyfile(SOURCE_ROOT / "Shared/scripts" / name, self.script.parent / name)
        self.consumer = json.loads((self.script.parent / "public-source.json").read_text())
        if not isinstance(self.consumer.get("frameworkControlSha256"), str) or not all(type(row.get("size")) is int and isinstance(row.get("sha256"), str) for row in self.consumer.get("toolPins", [])):
            raise RuntimeError("Bind and review the coherent shared tooling before running the export boundary cases")
        self.delivery_parent = self.fixture / "delivery"
        self.delivery_parent.mkdir(mode=0o700)
        self.destination = self.delivery_parent / "export"
        self.files = {"App/LICENSE": "fixture licence", "Shared/LICENSE": "fixture licence", "App/THIRD_PARTY_NOTICES.md": "fixture notices", "Shared/release/public-client-ci.yml": "fixture workflow", "App/src/public.cs": "// public source", "App/scripts/package.py": "# required build input", "Shared/web/NOTICE": "fixture sidecar", "Shared/locale-packs/README.md": "fixture local pack contract", "Shared/native/android/values/colors.xml": "<resources />"}
        self.files.update({
            "Dependencies/InnvtFramework/LICENSE": "fixture Framework licence",
            "Dependencies/InnvtFramework/NOTICE": "fixture Framework notices",
            "Dependencies/InnvtFramework/Innvt.Framework.slnx": "<Solution />",
            "Dependencies/InnvtFramework/eng/Consumer.props": "<Project />",
            "Dependencies/InnvtFramework/eng/Packages.props": "<Project />",
            "Dependencies/InnvtFramework/eng/Versions.props": "<Project />",
            "Dependencies/InnvtFramework/design/tokens.json": '{"schemaVersion":1}',
            "Dependencies/InnvtFramework/design/icons.json": '{"schemaVersion":1}',
            "Dependencies/InnvtFramework/scripts/design/design_engine.py": "# required canonical generator input",
            "Dependencies/InnvtFramework/scripts/run-dotnet.py": "# required consumer SDK entrypoint",
            "Dependencies/InnvtFramework/scripts/sync-toolchain.py": "# required consumer toolchain authoring input",
            "Dependencies/InnvtFramework/scripts/framework_root.py": "# MPL-2.0 canonical source-root selector fixture",
            "Dependencies/InnvtFramework/scripts/owned_process.py": "# required canonical process/source custody",
            "Dependencies/InnvtFramework/scripts/owned_windows.py": "# MIT canonical Windows process/file adapter fixture",
            "Dependencies/InnvtFramework/scripts/bootstrap-owned-sdk.py": "# required isolated consumer SDK feed input",
            "Dependencies/InnvtFramework/scripts/sdk_phase.py": "# MIT canonical prepared SDK phase input fixture",
            "Dependencies/InnvtFramework/scripts/sdk-build-output.py": "# MIT canonical retained prepared SDK artifact metadata input fixture",
            "Dependencies/InnvtFramework/src/Innvt.Framework.Design/source.cs": "// required neutral source",
            "Dependencies/InnvtFramework/eng/SqlCipher.Native.targets": "<Project />",
            "Dependencies/InnvtFramework/LICENSES/SqlCipher-Producer-MIT.txt": "fixture producer licence",
            "Dependencies/InnvtFramework/scripts/native/sqlcipher/sources.json": '{"schemaVersion":1}',
            "Dependencies/InnvtFramework/scripts/native/sqlcipher/build_sqlcipher.py": "# required native producer input",
            "Dependencies/InnvtFramework/scripts/native/sqlcipher/windows_sqlcipher.py": "# MIT canonical optional Windows native recipe fixture",
            "Dependencies/InnvtFramework/scripts/native/sqlcipher/os_entropy.c": "/* required native entropy source */",
            "Dependencies/InnvtFramework/scripts/native/sqlcipher/innvt_sqlite_static_exports.h": "/* required native static export header fixture */",
            "Dependencies/InnvtFramework/scripts/native/sqlcipher/innvt_sqlite_static_exports.c": "/* required native static export source fixture */",
            "Dependencies/InnvtFramework/scripts/native/sqlcipher/README.md": "fixture native producer requirements",
            "Dependencies/InnvtFramework/scripts/native/android/verify-native-page-alignment.py": "# required alignment input",
            "Dependencies/InnvtFramework/tests/Innvt.Framework.Avalonia.Tests/SharedPresentationCleanupTests.cs": "// one canonical common cleanup case source",
            "Dependencies/InnvtFramework/tests/Innvt.Framework.Avalonia.Tests/TestAppBuilder.cs": "// standalone headless test bootstrap",
            "Dependencies/InnvtFramework/tests/Innvt.Framework.Avalonia.Tests/Innvt.Framework.Avalonia.Tests.csproj": "<Project />",
        })
        self.files.update({
            'Dependencies/InnvtFramework/third_party/SQLitePCLRaw.Core/Directory.Build.props': '<Project />',
            'Dependencies/InnvtFramework/third_party/SQLitePCLRaw.Core/IGetFunctionPointer.cs': '// synthetic owned Core source fixture',
            'Dependencies/InnvtFramework/third_party/SQLitePCLRaw.Core/LICENSE.TXT': 'fixture Apache-2.0 licence',
            'Dependencies/InnvtFramework/third_party/SQLitePCLRaw.Core/LinkerDefinition.xml': '<linker />',
            'Dependencies/InnvtFramework/third_party/SQLitePCLRaw.Core/NOTICE.TXT': 'fixture SourceGear and Innvt notices',
            'Dependencies/InnvtFramework/third_party/SQLitePCLRaw.Core/NuGet.config': '<configuration />',
            'Dependencies/InnvtFramework/third_party/SQLitePCLRaw.Core/OwnedBridgeAssemblyInfo.cs': '// synthetic owned Core source fixture',
            'Dependencies/InnvtFramework/third_party/SQLitePCLRaw.Core/PROVENANCE.md': 'fixture Apache-2.0 owned-source descendant; no produced package claim',
            'Dependencies/InnvtFramework/third_party/SQLitePCLRaw.Core/SQLitePCLRaw.core.PublicKey.snk': 'synthetic public-only strong-name key fixture; not a private credential',
            'Dependencies/InnvtFramework/third_party/SQLitePCLRaw.Core/SQLitePCLRaw.core.csproj': '<Project />',
            'Dependencies/InnvtFramework/third_party/SQLitePCLRaw.Core/attributes.cs': '// synthetic owned Core source fixture',
            'Dependencies/InnvtFramework/third_party/SQLitePCLRaw.Core/callbacks.cs': '// synthetic owned Core source fixture',
            'Dependencies/InnvtFramework/third_party/SQLitePCLRaw.Core/handles.cs': '// synthetic owned Core source fixture',
            'Dependencies/InnvtFramework/third_party/SQLitePCLRaw.Core/isqlite3.cs': '// synthetic owned Core source fixture',
            'Dependencies/InnvtFramework/third_party/SQLitePCLRaw.Core/raw.NativeOwnership.cs': '// synthetic owned Core source fixture',
            'Dependencies/InnvtFramework/third_party/SQLitePCLRaw.Core/raw.Ownership.Key.cs': '// synthetic owned Core source fixture',
            'Dependencies/InnvtFramework/third_party/SQLitePCLRaw.Core/raw.Ownership.ReadControls.cs': '// synthetic owned Core source fixture',
            'Dependencies/InnvtFramework/third_party/SQLitePCLRaw.Core/raw.Ownership.cs': '// synthetic owned Core source fixture',
            'Dependencies/InnvtFramework/third_party/SQLitePCLRaw.Core/raw.Provider.cs': '// synthetic owned Core source fixture',
            'Dependencies/InnvtFramework/third_party/SQLitePCLRaw.Core/raw.ProviderObservation.cs': '// synthetic owned Core source fixture',
            'Dependencies/InnvtFramework/third_party/SQLitePCLRaw.Core/raw.cs': '// synthetic owned Core source fixture',
            'Dependencies/InnvtFramework/third_party/SQLitePCLRaw.Core/utf8z.cs': '// synthetic owned Core source fixture',
            'Dependencies/InnvtFramework/third_party/SQLitePCLRaw.Core/util.cs': '// synthetic owned Core source fixture',
        })
        # Copy reviewed helper source into the fixture, without importing it here.
        canonical_helper = SOURCE_ROOT / "Dependencies/InnvtFramework/scripts/framework_root.py"
        if not canonical_helper.exists() and not canonical_helper.is_symlink():
            canonical_helper = SOURCE_ROOT.parents[1] / "Framework/scripts/framework_root.py"
        canonical_root = canonical_helper.parents[1]
        framework_control_bytes = (canonical_root / "eng/PublicSource.json").read_bytes()
        self.assertEqual(self.consumer["frameworkControlSha256"], hashlib.sha256(framework_control_bytes).hexdigest(), "Fixture tooling must first match the coherent consumer binding")
        self.framework_version = json.loads(framework_control_bytes)["version"]
        for pin in self.consumer["toolPins"]:
            body = (canonical_root / pin["path"]).read_bytes()
            self.assertEqual(pin["size"], len(body)); self.assertEqual(pin["sha256"], hashlib.sha256(body).hexdigest())
            self.files["Dependencies/InnvtFramework/" + pin["path"]] = body.decode("utf-8")
        self.files["Dependencies/InnvtFramework/eng/Versions.props"] = (canonical_root / "eng/Versions.props").read_text(encoding="utf-8")
        for relative, text in self.files.items():
            path = self.root / relative
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_text(text)
        (self.root / "Website").mkdir()
        (self.root / "Website/private.ts").write_text("must remain private")
        (self.root / "Server").mkdir()
        (self.root / "Server/private.cs").write_text("must remain private")
        self.framework = self.root / "Dependencies/InnvtFramework"
        self.installed_framework = self.fixture / "installed/Framework"
        (self.installed_framework / "scripts").mkdir(parents=True)
        shutil.copyfile(canonical_root / "scripts/framework_root.py", self.installed_framework / "scripts/framework_root.py")
        thin = self.root / "Shared/scripts/innvt-public-source.py"
        original_assignment = 'DEVELOPMENT_FRAMEWORK = Path(__file__).absolute().parents[2].parent.parent / "Framework"'
        self.assertEqual(1, thin.read_text().count(original_assignment))
        thin.write_text(thin.read_text().replace(original_assignment,
            "DEVELOPMENT_FRAMEWORK = Path(" + repr(str(self.installed_framework)) + ")"))
        # The test's real starting carrier modification is part of its own
        # subsequently approved source; it is not a production override flag.
        self.approve()

    @staticmethod
    def canonical(value):
        return json.dumps(value, ensure_ascii=True, sort_keys=True, separators=(",", ":")).encode("ascii") + b"\n"

    def approve(self, complete=True):
        # Test-only, explicitly owned approval. It never blesses current product inputs.
        framework_names = sorted(name.removeprefix("Dependencies/InnvtFramework/") for name in self.files if name.startswith("Dependencies/InnvtFramework/"))
        framework_rows = [{"path": name, "mode": "100644", "size": (self.framework / name).stat().st_size,
                           "sha256": hashlib.sha256((self.framework / name).read_bytes()).hexdigest()}
                          for name in framework_names]
        directories = {""}
        for name in framework_names:
            parts = name.split("/")
            directories.update("/".join(parts[:index]) for index in range(1, len(parts)))
        exclusions = [{"path": (name + "/" if name else "") + ".DS_Store", "kind": "file"} for name in sorted(set(directories))]
        exclusions.extend([{"path": "artifacts", "kind": "directory"}, {"path": ".artifacts", "kind": "directory"}, {"path": "scripts/__pycache__", "kind": "directory"}])
        control = {"schemaVersion": 1, "authority": "approved-files-v1", "version": self.framework_version, "repository": None,
                   "files": framework_rows, "licenses": ["LICENSE"], "provenance": ["NOTICE"],
                   "dependencies": ["eng/Versions.props", "scripts/framework_root.py", "scripts/owned_process.py", "scripts/public_source.py"],
                   "excluded": exclusions, "controlPolicy": "externally-bound-excludes-own-recursive-hash"}
        raw_control = self.canonical(control)
        (self.framework / "eng/PublicSource.json").write_bytes(raw_control)
        consumer = dict(self.consumer)
        consumer["frameworkControlSha256"] = hashlib.sha256(raw_control).hexdigest()
        (self.script.parent / "public-source.json").write_bytes(self.canonical(consumer))
        framework_entries = [{"path": row["path"], "sha256": row["sha256"]} for row in framework_rows]
        framework_entries.append({"path": "eng/PublicSource.json", "sha256": hashlib.sha256(raw_control).hexdigest()})
        framework_entries.sort(key=lambda row: row["path"])
        (self.root / "Shared/release/framework-source.json").write_bytes(self.canonical({"schemaVersion": 1, "files": framework_entries}))
        entries = [{"path": path.relative_to(self.root).as_posix(), "sha256": hashlib.sha256(path.read_bytes()).hexdigest()}
                   for path in sorted(self.root.rglob("*")) if path.is_file() and path.parts[len(self.root.parts)] in {"App", "Shared"}
                   and path.name not in {"readiness.json", "source-files.json"}]
        entries.extend({"path": "Dependencies/InnvtFramework/" + row["path"], "sha256": row["sha256"]} for row in framework_entries)
        entries.sort(key=lambda row: row["path"])
        self.save_public({"schemaVersion": 1, "sourceVersion": "0.2.0", "files": entries}, complete=complete)

    def save_public(self, value, complete=True):
        raw = self.canonical(value)
        (self.root / "Shared/release/source-files.json").write_bytes(raw)
        ready = {"schemaVersion": 1, "codingComplete": complete, "sourceVersion": "0.2.0", "sourceRepository": None,
                 "sourceArchive": None, "license": "MPL-2.0", "sourceManifestSha256": hashlib.sha256(raw).hexdigest()}
        (self.root / "Shared/release/readiness.json").write_bytes(self.canonical(ready))
        self.refresh_approval()

    def refresh_approval(self):
        self.approved_digest = hashlib.sha256((self.root / "Shared/release/readiness.json").read_bytes()).hexdigest()

    def arguments(self, destination=None, framework_root=None):
        args = ["--destination", str(destination or self.destination), "--version", "0.2.0", "--approved-readiness-sha256", self.approved_digest]
        if framework_root is not None: args += ["--framework-root", str(framework_root)]
        return args

    def export(self, destination=None, framework_root=None):
        return subprocess.run([sys.executable, "-B", str(self.script), *self.arguments(destination, framework_root)],
                              capture_output=True, text=True, timeout=30, check=False)

    def load_facade(self):
        module = types.ModuleType("fixture_aquavelle_public_facade")
        module.__file__ = str(self.script)
        sys.modules[module.__name__] = module
        self.addCleanup(lambda: sys.modules.pop(module.__name__, None))
        exec(compile(self.script.read_bytes(), str(self.script), "exec"), module.__dict__)
        return module

    @contextmanager
    def watched(self, facade, forbidden=(), before_read=None, after_capture=None, forbid_dynamic=False, after_initial=None):
        """Observe the real shared owner, not an App capture implementation."""
        reads, visited, dynamic_loads = [], [], []
        forbidden = {Path(path) for path in forbidden}
        namespaces = ("framework_root", "owned_process", "public_source")
        # Never remove a namespace belonging to another operation or fixture.
        if any(name in sys.modules for name in namespaces):
            raise RuntimeError("The isolated fixture requires unused shared namespaces")
        try:
            adapter = facade._load_adapter()
            shared = adapter.load_installed_framework()
            if not callable(getattr(shared, "bootstrap_approved_workspace", None)) or not hasattr(shared, "SourceRoot"):
                raise RuntimeError("Tests require the real admitted promoted shared bootstrap")
            if after_initial: after_initial()
            real_read, real_open = shared.SourceRoot.read, shared.SourceRoot._open_payload_directory
            real_exec = builtins.exec
            def observed_read(owner, row, *args, **kwargs):
                path = owner.root / row["path"]
                # Record attempted reads before an injected marker, so rejection
                # cannot turn forbidden execution into a passing negative case.
                reads.append(path)
                if path in forbidden: raise AssertionError("Unapproved candidate body was read")
                if before_read: before_read(path)
                result = real_read(owner, row, *args, **kwargs)
                if after_capture: after_capture(path)
                return result
            # Ancestry opens precede directory_map. Observe the genuine payload
            # seam, where declared and newly selected parents are retained;
            # an unexpected unmapped payload parent must still fail.
            def observed_open(owner, parent_fd, name):
                parent = next(relative for relative, fd in owner.directory_map.items() if fd == parent_fd)
                visited.append(owner.root / parent / name)
                return real_open(owner, parent_fd, name)
            def observed_exec(code, globals=None, locals=None, **kwargs):
                filename = getattr(code, "co_filename", "")
                if Path(filename).name in ("owned_process.py", "public_source.py"):
                    dynamic_loads.append(filename)
                    if forbid_dynamic: raise AssertionError("Unapproved dynamic helper executed")
                return real_exec(code, globals, locals, **kwargs)
            with patch.object(facade, "_load_adapter", return_value=adapter), patch.object(shared.SourceRoot, "read", observed_read), patch.object(shared.SourceRoot, "_open_payload_directory", observed_open), patch.object(builtins, "exec", observed_exec):
                yield reads, visited
            self.assertFalse(forbidden.intersection(reads))
            if forbid_dynamic: self.assertEqual([], dynamic_loads)
        finally:
            # Test-owned namespace teardown only. Production App code neither
            # removes modules nor owns the common dynamic registry/close state.
            for name in namespaces: sys.modules.pop(name, None)

    def rejected(self, facade, args=None):
        with self.assertRaises(Exception) as observed: facade.main(args or self.arguments())
        self.assertFalse(self.destination.exists())
        return observed.exception

    def manifest(self, destination=None):
        destination = destination or self.destination
        value = json.loads(destination.with_name(destination.name + ".manifest.json").read_text())
        self.assertEqual(3, value["schemaVersion"]); self.assertEqual(3, value["exporterProtocol"])
        self.assertEqual("aquavelle", value["consumerId"]); self.assertFalse(value["published"])
        self.assertEqual([], value["checkers"]); self.assertEqual(2, len(value["components"]))
        for component in value["components"]:
            self.assertIsNone(component["sourceCommit"]); self.assertIsNone(component["sourceTree"]); self.assertIsNone(component["objectFormat"])
        for row in value["files"]:
            self.assertIsNone(row["gitOid"])
            self.assertEqual({"kind", "sourcePath"}, set(row["origin"]))
            self.assertEqual(row["size"], (destination / row["path"]).stat().st_size)
            self.assertEqual(row["sha256"], hashlib.sha256((destination / row["path"]).read_bytes()).hexdigest())
        return value

    def test_exact_approved_source_exports_build_inputs_without_private_trees(self):
        result = self.export(); self.assertEqual(0, result.returncode, result.stderr)
        self.assertFalse((self.destination / "Website").exists()); self.assertFalse((self.destination / "Server").exists())
        for name in ("App/scripts/package.py", "Shared/locale-packs/README.md", "Shared/native/android/values/colors.xml"):
            self.assertTrue((self.destination / name).is_file())
        for name in self.files:
            self.assertEqual((self.root / name).read_bytes(), (self.destination / name).read_bytes())
        self.assertEqual((self.root / "Shared/release/public-client-ci.yml").read_bytes(), (self.destination / ".github/workflows/public-client.yml").read_bytes())
        manifest = self.manifest()
        self.assertEqual(len(json.loads((self.root / "Shared/release/source-files.json").read_text())["files"]) + 3, len(manifest["files"]))
        self.assertFalse((self.destination / "SOURCE_MANIFEST.json").exists())

    def test_empty_selected_directories_and_nested_branches_preserve_approved_files(self):
        empty_names = (
            "App/src/Aquavelle.Platform.Android/Resources/drawable-night-v31",
            "App/src/Aquavelle.Platform.Android/Resources/drawable-v31",
            "App/src/Aquavelle.Platform.Android/Resources/values-night",
            "App/src/Aquavelle.UI/Assets",
            "App/src/Aquavelle.UI/ViewModels",
            "App/src/empty-selected/branch/leaf",
        )
        for name in empty_names: (self.root / name).mkdir(parents=True)
        source_manifest = (self.root / "Shared/release/source-files.json").read_bytes()
        readiness = (self.root / "Shared/release/readiness.json").read_bytes()
        result = self.export(); self.assertEqual(0, result.returncode, result.stderr)
        manifest = self.manifest()
        self.assertEqual(len(json.loads(source_manifest)["files"]) + 3, len(manifest["files"]))
        self.assertEqual(source_manifest, (self.root / "Shared/release/source-files.json").read_bytes())
        self.assertEqual(readiness, (self.root / "Shared/release/readiness.json").read_bytes())
        emitted_paths = {row["path"] for row in manifest["files"]}
        for name in empty_names:
            self.assertTrue((self.root / name).is_dir())
            self.assertEqual([], list((self.root / name).iterdir()))
            self.assertFalse((self.destination / name).exists())
            self.assertNotIn(name, emitted_paths)
        self.assertTrue((self.root / "App/src/empty-selected/branch").is_dir())
        self.assertFalse((self.destination / "App/src/empty-selected").exists())

    def test_closed_gate_creates_no_destination(self):
        self.approve(False)
        facade = self.load_facade()
        with self.watched(facade, forbid_dynamic=True):
            error = self.rejected(facade)
            self.assertNotIsInstance(error, (AssertionError, SyntaxError))
            self.assertNotIn("Unapproved dynamic helper executed", str(error))
        ready = self.root / "Shared/release/readiness.json"
        value = json.loads(ready.read_text()); value["codingComplete"] = True; ready.write_bytes(self.canonical(value))
        # The supplied old digest is stale even though this new body says true.
        facade = self.load_facade()
        with self.watched(facade, forbid_dynamic=True):
            error = self.rejected(facade)
            self.assertNotIsInstance(error, (AssertionError, SyntaxError))
            self.assertNotIn("Unapproved dynamic helper executed", str(error))
        with patch.object(facade, "_load_adapter", side_effect=AssertionError("Missing approval reached starting carrier")) as load:
            with self.assertRaises(SystemExit): facade.main(["--destination", str(self.destination), "--version", "0.2.0"])
            load.assert_not_called()

    def test_source_drift_or_new_unreviewed_file_stops_before_copy(self):
        (self.root / "App/src/public.cs").write_text("changed after approval")
        self.assertEqual(2, self.export().returncode); self.assertFalse(self.destination.exists())
        self.approve(); (self.root / "App/src/extra.cs").write_text("unreviewed")
        facade = self.load_facade(); unexpected = self.root / "App/src/extra.cs"
        with self.watched(facade, forbidden=(unexpected,)) as (reads, _): self.rejected(facade)
        self.assertNotIn(unexpected, reads)

    def test_existing_destination_is_preserved(self):
        self.destination.mkdir(); marker = self.destination / "keep.txt"; marker.write_text("existing user file")
        result = self.export(); self.assertEqual(2, result.returncode)
        self.assertEqual("existing user file", marker.read_text()); self.assertEqual(["keep.txt"], sorted(p.name for p in self.destination.iterdir()))

    def test_unapproved_innocuous_name_is_rejected_before_any_candidate_read(self):
        unexpected = self.root / "App/src/notes.txt"; unexpected.write_text("unapproved fixture bytes")
        facade = self.load_facade()
        with self.watched(facade, forbidden=(unexpected,)) as (reads, _): self.rejected(facade)
        self.assertNotIn(unexpected, reads); self.assertNotIn(self.root / "App/src/public.cs", reads)

    def test_link_and_secret_file_cannot_enter_even_approved_export(self):
        target = self.root / "App/src/link.cs"; target.symlink_to(self.root / "Server/private.cs")
        self.assertEqual(2, self.export().returncode); self.assertFalse(self.destination.exists())
        target.unlink(); secret = self.root / "App/src/private.key"; secret.write_text("synthetic marker")
        self.approve(); facade = self.load_facade()
        with self.watched(facade, forbidden=(secret,)) as (reads, _): self.rejected(facade)
        self.assertNotIn(secret, reads)

    def test_unknown_framework_source_is_rejected_before_candidate_content_reads(self):
        unexpected = self.framework / "src/Innvt.Framework.Design/notes.txt"; unexpected.write_text("not admitted")
        facade = self.load_facade()
        with self.watched(facade, forbidden=(unexpected,)) as (reads, _): self.rejected(facade)
        self.assertNotIn(unexpected, reads); self.assertNotIn(self.framework / "src/Innvt.Framework.Design/source.cs", reads)

    def test_framework_dependency_drift_link_and_secret_are_rejected(self):
        source = self.framework / "src/Innvt.Framework.Design/source.cs"; source.write_text("drift after approval")
        self.assertEqual(2, self.export().returncode); self.assertFalse(self.destination.exists())
        self.approve(); source.unlink(); source.symlink_to(self.root / "Server/private.cs")
        self.assertEqual(2, self.export().returncode); self.assertFalse(self.destination.exists())
        source.unlink(); source.write_text("// restored fixture")
        secret = self.framework / "design/private.key"; secret.write_text("synthetic marker")
        self.approve(); facade = self.load_facade()
        with self.watched(facade, forbidden=(secret,)) as (reads, _): self.rejected(facade)
        self.assertNotIn(secret, reads)

    def test_explicit_external_framework_uses_portable_destination_identity(self):
        explicit = self.fixture / "external-framework"; shutil.copytree(self.framework, explicit); shutil.rmtree(self.framework)
        result = self.export(framework_root=explicit); self.assertEqual(0, result.returncode, result.stderr)
        manifest = self.manifest()
        self.assertTrue((self.destination / "Dependencies/InnvtFramework/scripts/design/design_engine.py").is_file())
        self.assertTrue(all(not row["path"].startswith(str(explicit)) for row in manifest["files"]))

    def test_unknown_external_root_input_stops_before_candidate_body_read(self):
        explicit = self.fixture / "external-framework"; shutil.copytree(self.framework, explicit)
        unexpected = explicit / "notes.txt"; unexpected.write_text("unknown external source")
        facade = self.load_facade()
        with self.watched(facade, forbidden=(unexpected,)) as (reads, _): self.rejected(facade, self.arguments(framework_root=explicit))
        self.assertNotIn(unexpected, reads)

    def test_export_cannot_write_inside_external_framework_or_escape_source_guard(self):
        explicit = self.fixture / "external-framework"; shutil.copytree(self.framework, explicit)
        self.assertEqual(2, self.export(destination=explicit / "new-export", framework_root=explicit).returncode)
        self.assertFalse((explicit / "new-export").exists())
        self.assertEqual(2, self.export(self.fixture / "other/../source/new-export").returncode)
        self.assertFalse((self.root / "new-export").exists())

    def test_framework_inventory_requires_nonempty_exact_safe_unique_entries(self):
        inventory = self.root / "Shared/release/framework-source.json"; original = json.loads(inventory.read_text())
        cases = [{"schemaVersion": 1, "files": []}, {"schemaVersion": True, "files": original["files"]},
                 {"schemaVersion": 1, "files": [original["files"][0], original["files"][0]]},
                 {"schemaVersion": 1, "files": [{"path": "../private.cs", "sha256": "a" * 64}]},
                 {"schemaVersion": 1, "files": [{"path": "/absolute/private.cs", "sha256": "a" * 64}]}]
        facade = self.load_facade()
        for value in cases:
            with self.subTest(value=value):
                inventory.write_bytes(self.canonical(value)); public = json.loads((self.root / "Shared/release/source-files.json").read_text())
                for row in public["files"]:
                    if row["path"] == "Shared/release/framework-source.json": row["sha256"] = hashlib.sha256(inventory.read_bytes()).hexdigest()
                self.save_public(public)
                facade = self.load_facade()
                with self.watched(facade): self.rejected(facade)

    def test_manifest_race_preserves_existing_source_and_creates_no_destination(self):
        source = self.root / "App/src/public.cs"; calls = 0
        def mutate(path):
            nonlocal calls
            if path == source:
                calls += 1
                if calls == 2: source.write_text("changed between admission and payload")
        facade = self.load_facade()
        with self.watched(facade, before_read=mutate): self.rejected(facade)
        self.assertGreaterEqual(calls, 2); self.assertEqual("changed between admission and payload", source.read_text())
        # Any retained stage/sidecar/reservation remains owned diagnostic evidence.

    def test_manifest_identities_keep_posix_semantics_independent_of_native_path_flavour(self):
        facade = self.load_facade()
        with patch.object(facade, "Path", PureWindowsPath):
            self.assertTrue(facade.safe_relative("Dependencies/InnvtFramework/src/source.cs"))
            for name in ("App\\src\\source.cs", "C:/private.cs", "App/../private.cs"): self.assertFalse(facade.safe_relative(name))
        result = self.export(); self.assertEqual(0, result.returncode, result.stderr)
        manifest = self.manifest(); self.assertTrue(all("\\" not in row["path"] for row in manifest["files"]))
        self.assertIn("Dependencies/InnvtFramework/scripts/run-dotnet.py", {row["path"] for row in manifest["files"]})

    def test_missing_posix_file_guards_refuse_before_any_control_or_candidate_read(self):
        facade = self.load_facade()
        for flag, value in [("name", "nt"), ("O_NOFOLLOW", None), ("O_NONBLOCK", None)]:
            with patch.object(facade.os, flag, value, create=True), patch.object(facade, "bounded_bytes", side_effect=AssertionError("Unsupported host read input")):
                with self.assertRaisesRegex(ValueError, "requires POSIX"): facade.main(self.arguments())
        self.assertFalse(self.destination.exists())

    def test_ordinary_finder_metadata_is_omitted_without_candidate_body_reads(self):
        metadata = [self.root / name for name in ("Dependencies/InnvtFramework/.DS_Store", "Dependencies/InnvtFramework/design/.DS_Store", "Dependencies/InnvtFramework/tests/.DS_Store", "App/src/.DS_Store", "Shared/design/.DS_Store")]
        for path in metadata: path.parent.mkdir(parents=True, exist_ok=True); path.write_text("disposable fixture metadata")
        facade = self.load_facade()
        with self.watched(facade, forbidden=metadata) as (reads, _): facade.main(self.arguments())
        for path in metadata:
            self.assertTrue(path.is_file()); self.assertNotIn(path, reads); self.assertFalse((self.destination / path.relative_to(self.root)).exists())
        self.assertFalse(any(Path(row["path"]).name == ".DS_Store" for row in self.manifest()["files"]))

    def test_finder_metadata_links_directories_and_fifos_are_rejected_without_body_reads(self):
        facade = self.load_facade()
        for relative in ("Dependencies/InnvtFramework/.DS_Store", "App/src/.DS_Store", "Shared/design/.DS_Store"):
            for shape in ("link", "directory", "fifo"):
                with self.subTest(path=relative, shape=shape):
                    path = self.root / relative; path.parent.mkdir(parents=True, exist_ok=True)
                    if shape == "link": path.symlink_to(self.root / "Server/private.cs")
                    elif shape == "directory": path.mkdir()
                    else: os.mkfifo(path)
                    try:
                        facade = self.load_facade()
                        with self.watched(facade, forbidden=(path,)) as (reads, _): self.rejected(facade)
                        self.assertNotIn(path, reads)
                    finally:
                        if shape == "directory": path.rmdir()
                        else: path.unlink()

    def test_unreviewed_owned_core_or_third_party_sibling_stops_before_body_read(self):
        facade = self.load_facade()
        for relative in ("third_party/SQLitePCLRaw.Core/unreviewed.cs", "third_party/SQLitePCLRaw.Core/unreviewed.PublicKey.snk", "scripts/owned_windows_unreviewed.py", "scripts/native/sqlcipher/windows_sqlcipher_unreviewed.py", "third_party/Unrelated/source.cs"):
            with self.subTest(path=relative):
                unexpected = self.framework / relative; unexpected.parent.mkdir(parents=True, exist_ok=True); unexpected.write_text("synthetic unreviewed source")
                try:
                    facade = self.load_facade()
                    with self.watched(facade, forbidden=(unexpected,)) as (reads, _): self.rejected(facade)
                    self.assertNotIn(unexpected, reads)
                finally:
                    unexpected.unlink()
                    if relative.startswith("third_party/Unrelated/"): unexpected.parent.rmdir()

    def test_environment_target_and_explicit_override_use_canonical_policy(self):
        explicit = self.fixture / "external-framework"; shutil.copytree(self.framework, explicit)
        (self.framework / "notes.txt").write_text("An ignored root must not replace the configured target")
        with patch.dict(os.environ, {"INNVT_FRAMEWORK_ROOT": str(explicit)}): result = self.export()
        self.assertEqual(0, result.returncode, result.stderr)
        parent = self.fixture / "second-delivery"; parent.mkdir(mode=0o700)
        with patch.dict(os.environ, {"INNVT_FRAMEWORK_ROOT": str(self.fixture / "missing-environment")}):
            result = self.export(parent / "export", explicit)
        self.assertEqual(0, result.returncode, result.stderr); self.assertTrue((parent / "export/Dependencies/InnvtFramework/Innvt.Framework.slnx").is_file())

    def test_broken_environment_and_raw_explicit_inputs_do_not_fall_back(self):
        for value in ("", str(self.fixture / "missing-environment")):
            with self.subTest(environment=value), patch.dict(os.environ, {"INNVT_FRAMEWORK_ROOT": value}):
                self.assertEqual(2, self.export().returncode); self.assertFalse(self.destination.exists())
        for value in ("", "Dependencies/InnvtFramework", str(self.root / "other/../Dependencies/InnvtFramework")):
            with self.subTest(explicit=value): self.assertEqual(2, self.export(framework_root=value).returncode); self.assertFalse(self.destination.exists())
        broken = self.fixture / "broken-explicit"; broken.mkdir()
        self.assertEqual(2, self.export(framework_root=broken).returncode); self.assertFalse(self.destination.exists())

    def test_selector_identity_precedes_helper_body_or_execution(self):
        inventory = self.root / "Shared/release/framework-source.json"; public = self.root / "Shared/release/source-files.json"
        helper = self.framework / "scripts/framework_root.py"; controls = {p: p.read_bytes() for p in (inventory, public, helper)}
        facade = self.load_facade()
        for shape in ("missing-inventory-pin", "different-public-pin", "changed-helper-body"):
            with self.subTest(shape=shape):
                for path, body in controls.items(): path.write_bytes(body)
                catalogue = json.loads(inventory.read_text()); approved = json.loads(public.read_text())
                if shape == "missing-inventory-pin": catalogue["files"] = [row for row in catalogue["files"] if row["path"] != "scripts/framework_root.py"]
                elif shape == "different-public-pin":
                    for row in approved["files"]:
                        if row["path"] == "Dependencies/InnvtFramework/scripts/framework_root.py": row["sha256"] = "0" * 64
                # Starting installed code is initialized before the selected
                # correspondence body changes; that captured body is never execed.
                inventory.write_bytes(self.canonical(catalogue))
                for row in approved["files"]:
                    if row["path"] == "Shared/release/framework-source.json": row["sha256"] = hashlib.sha256(inventory.read_bytes()).hexdigest()
                self.save_public(approved)
                forbidden = () if shape == "changed-helper-body" else (helper,)
                mutate = (lambda: helper.write_text('raise AssertionError("Unauthenticated helper executed")\n')) if shape == "changed-helper-body" else None
                facade = self.load_facade()
                with self.watched(facade, forbidden=forbidden, after_initial=mutate) as (reads, _): error = self.rejected(facade)
                self.assertNotIsInstance(error, (AssertionError, SyntaxError))
                self.assertNotIn("Unauthenticated helper executed", str(error))
                if forbidden: self.assertNotIn(helper, reads)
                self.assertFalse((helper.parent / "__pycache__").exists())

    def test_selector_executes_authenticated_capture_without_loader_reread(self):
        helper = self.framework / "scripts/framework_root.py"; calls = 0
        def replace_after_capture(path):
            nonlocal calls
            if path == helper:
                calls += 1
                if calls == 1: helper.write_text('raise AssertionError("Path loader reread unapproved replacement")\n')
        facade = self.load_facade()
        with self.watched(facade, after_capture=replace_after_capture): error = self.rejected(facade)
        self.assertNotIsInstance(error, (AssertionError, SyntaxError))
        self.assertNotIn("Path loader reread unapproved replacement", str(error))
        self.assertGreaterEqual(calls, 1); self.assertFalse((helper.parent / "__pycache__").exists())
        self.assertIn("unapproved replacement", helper.read_text())

    def test_framework_root_generated_artifacts_are_opaque_and_excluded(self):
        generated = self.framework / "artifacts"; private = generated / "native/sqlcipher/private.key"; unknown = generated / "native/sqlcipher/unreviewed.cs"
        private.parent.mkdir(parents=True); private.write_text("synthetic private-shaped output"); unknown.write_text("synthetic generated output")
        facade = self.load_facade()
        with self.watched(facade, forbidden=(private, unknown)) as (reads, visited): facade.main(self.arguments())
        self.assertFalse(any(path.is_relative_to(generated) for path in reads + visited))
        self.assertTrue(private.is_file()); self.assertTrue(unknown.is_file()); self.assertFalse((self.destination / "Dependencies/InnvtFramework/artifacts").exists())
        self.assertFalse(any(row["path"].startswith("Dependencies/InnvtFramework/artifacts/") for row in self.manifest()["files"]))

    def test_unknown_root_and_nested_artifacts_directories_stop_before_body_read(self):
        facade = self.load_facade()
        for relative in ("unreviewed-output", "third_party/SQLitePCLRaw.Core/artifacts"):
            directory = self.framework / relative; unexpected = directory / "unreviewed.txt"; directory.mkdir(); unexpected.write_text("synthetic output")
            try:
                facade = self.load_facade()
                with self.watched(facade, forbidden=(unexpected,)) as (reads, visited): self.rejected(facade)
                self.assertFalse(any(path.is_relative_to(directory) for path in reads + visited))
            finally: unexpected.unlink(); directory.rmdir()

    def test_framework_root_artifacts_requires_an_ordinary_directory_before_pruning(self):
        generated = self.framework / "artifacts"; facade = self.load_facade()
        for shape in ("link", "file", "fifo"):
            if shape == "link": generated.symlink_to(self.root / "Server", target_is_directory=True)
            elif shape == "file": generated.write_text("synthetic unreviewed file")
            else: os.mkfifo(generated)
            try:
                facade = self.load_facade()
                with self.watched(facade, forbidden=(generated,)) as (reads, _): self.rejected(facade)
                self.assertNotIn(generated, reads)
            finally: generated.unlink()

    def test_unknown_initial_namespace_refuses_without_reloading_selected_code(self):
        facade = self.load_facade(); adapter = facade._load_adapter()
        self.assertNotIn("framework_root", sys.modules)
        entry = adapter._installed_entry()
        spec = adapter.importlib.util.spec_from_file_location("framework_root", entry)
        forged = adapter.importlib.util.module_from_spec(spec)
        forged.resolve_framework_root = lambda **kwargs: self.framework
        # Name, __file__, __spec__ and SourceFileLoader all match. None proves load.
        sys.modules["framework_root"] = forged
        try:
            with patch.object(adapter.importlib.util, "spec_from_file_location", side_effect=AssertionError("Unknown namespace reloaded")) as load:
                with self.assertRaisesRegex(ValueError, "Preexisting.*provenance"):
                    adapter.load_installed_framework()
                load.assert_not_called()
                sys.modules.pop("framework_root")
                with self.assertRaisesRegex(ValueError, "incomplete or failed"):
                    adapter.load_installed_framework()
                load.assert_not_called()
        finally: sys.modules.pop("framework_root", None)

    def test_real_token_has_one_reached_operation_and_no_second_destination(self):
        facade = self.load_facade(); adapter = facade._load_adapter()
        self.assertNotIn("framework_root", sys.modules)
        try:
            initial = adapter.load_installed_framework()
            selected = initial.resolve_framework_root(included_roots=(self.framework,),
                required_markers=("scripts/framework_root.py",))
            token = initial.bootstrap_approved_workspace(self.root, selected, source_version="0.2.0", approved_readiness_sha256=self.approved_digest)
            token.export(str(self.destination))
            second = self.destination.parent / "second-export"
            with self.assertRaises(Exception) as observed: token.export(str(second))
            self.assertNotIsInstance(observed.exception, (AssertionError, SyntaxError))
            self.assertFalse(second.exists()); self.manifest()
        finally:
            for name in ("framework_root", "owned_process", "public_source"): sys.modules.pop(name, None)


    def test_framework_source_selection_passes_real_resolved_path_to_bootstrap(self):
        explicit = self.fixture / "external-framework"
        shutil.copytree(self.framework, explicit)
        facade = self.load_facade()
        cases = (("included", None, None, self.framework),
                 ("environment", None, str(explicit), explicit),
                 ("explicit", explicit, str(self.fixture / "missing-environment"), explicit))
        for label, argument, environment, expected in cases:
            with self.subTest(selection=label), patch.dict(os.environ):
                os.environ.pop("INNVT_FRAMEWORK_ROOT", None)
                if environment is not None: os.environ["INNVT_FRAMEWORK_ROOT"] = environment
                parent = self.delivery_parent / label
                parent.mkdir(mode=0o700)
                destination = parent / "export"
                facade = self.load_facade()
                with self.watched(facade):
                    initial = sys.modules["framework_root"]
                    with patch.object(initial, "bootstrap_approved_workspace", wraps=initial.bootstrap_approved_workspace) as bootstrap:
                        facade.main(self.arguments(destination, argument))
                        bootstrap.assert_called_once()
                        workspace, selected = bootstrap.call_args.args
                        self.assertEqual(self.root, workspace)
                        self.assertIsInstance(selected, Path)
                        self.assertTrue(selected.is_absolute())
                        self.assertEqual(expected, selected)
                self.manifest(destination)

    def test_raw_explicit_framework_refuses_before_installed_selector_load(self):
        facade = self.load_facade(); adapter = facade._load_adapter()
        for value in ("", "Dependencies/InnvtFramework", str(self.root / "other/../Dependencies/InnvtFramework")):
            with self.subTest(explicit=value), patch.object(facade, "_load_adapter", return_value=adapter):
                with patch.object(adapter, "load_installed_framework", side_effect=AssertionError("Invalid source data loaded initial code")) as load:
                    with self.assertRaisesRegex(ValueError, "absolute ordinary root"):
                        facade.main(self.arguments(framework_root=value))
                    load.assert_not_called()
                self.assertFalse(self.destination.exists())


    def test_actual_starting_objects_repeat_without_any_second_loader(self):
        facade = self.load_facade(); adapter = facade._load_adapter()
        self.assertNotIn("framework_root", sys.modules)
        try:
            initial = adapter.load_installed_framework()
            with patch.object(facade.importlib.util, "spec_from_file_location", side_effect=AssertionError("Starting object recreated")) as load:
                self.assertIs(adapter, facade._load_adapter())
                self.assertIs(initial, adapter.load_installed_framework())
                self.assertIs(initial, sys.modules["framework_root"])
                load.assert_not_called()
        finally: sys.modules.pop("framework_root", None)

    def test_deleted_or_replaced_initial_namespace_cannot_be_readmitted(self):
        for shape in ("deleted", "replaced", "none"):
            with self.subTest(namespace=shape):
                facade = self.load_facade(); adapter = facade._load_adapter()
                self.assertNotIn("framework_root", sys.modules)
                try:
                    initial = adapter.load_installed_framework()
                    if shape == "deleted": sys.modules.pop("framework_root")
                    elif shape == "none": sys.modules["framework_root"] = None
                    else:
                        forged = types.ModuleType("framework_root")
                        forged.__file__, forged.__spec__ = initial.__file__, initial.__spec__
                        forged.resolve_framework_root = initial.resolve_framework_root
                        sys.modules["framework_root"] = forged
                    with patch.object(adapter.importlib.util, "spec_from_file_location", side_effect=AssertionError("Lost namespace reloaded")) as load:
                        with self.assertRaisesRegex(ValueError, "deleted or replaced"):
                            adapter.load_installed_framework()
                        sys.modules["framework_root"] = initial
                        with self.assertRaisesRegex(ValueError, "incomplete or failed"):
                            adapter.load_installed_framework()
                        load.assert_not_called()
                finally: sys.modules.pop("framework_root", None)

    def test_failed_initial_loader_retains_actual_partial_object_and_no_retry(self):
        facade = self.load_facade(); adapter = facade._load_adapter()
        self.assertNotIn("framework_root", sys.modules)
        try:
            with patch.object(adapter.importlib.machinery.SourceFileLoader, "exec_module", side_effect=RuntimeError("Fixture initial load failure")) as execute:
                with self.assertRaisesRegex(RuntimeError, "^Fixture initial load failure$"):
                    adapter.load_installed_framework()
                partial = sys.modules["framework_root"]
                self.assertIsInstance(partial, types.ModuleType)
                with self.assertRaisesRegex(ValueError, "incomplete or failed"):
                    adapter.load_installed_framework()
                sys.modules.pop("framework_root")
                with self.assertRaisesRegex(ValueError, "incomplete or failed"):
                    adapter.load_installed_framework()
                execute.assert_called_once()
        finally: sys.modules.pop("framework_root", None)

    def test_new_starting_carrier_copy_cannot_approve_an_existing_initial_object(self):
        facade = self.load_facade(); adapter = facade._load_adapter()
        self.assertNotIn("framework_root", sys.modules)
        try:
            initial = adapter.load_installed_framework()
            other = self.load_facade()._load_adapter()
            with patch.object(other.importlib.util, "spec_from_file_location", side_effect=AssertionError("Unknown copy reloaded initial code")) as load:
                with self.assertRaisesRegex(ValueError, "Preexisting.*provenance"):
                    other.load_installed_framework()
                load.assert_not_called()
                self.assertIs(initial, adapter.load_installed_framework())
        finally: sys.modules.pop("framework_root", None)

    def test_initial_loader_must_leave_its_actual_object_registered(self):
        facade = self.load_facade(); adapter = facade._load_adapter()
        self.assertNotIn("framework_root", sys.modules)
        real_execute = adapter.importlib.machinery.SourceFileLoader.exec_module
        def unregister(loader, module):
            real_execute(loader, module)
            sys.modules.pop("framework_root")
        try:
            with patch.object(adapter.importlib.machinery.SourceFileLoader, "exec_module", unregister):
                with self.assertRaisesRegex(ValueError, "changed during its genuine load"):
                    adapter.load_installed_framework()
            with patch.object(adapter.importlib.util, "spec_from_file_location", side_effect=AssertionError("Unregistered load retried")) as load:
                with self.assertRaisesRegex(ValueError, "incomplete or failed"):
                    adapter.load_installed_framework()
                load.assert_not_called()
        finally: sys.modules.pop("framework_root", None)
