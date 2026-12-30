# SPDX-License-Identifier: MPL-2.0
# Copyright Aquavelle contributors
"""Behavioral source-export regressions; run only after the final verification gate."""

import hashlib
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import unittest
import types
from unittest.mock import patch
from pathlib import Path
from xml.etree import ElementTree


SOURCE_ROOT = Path(__file__).resolve().parents[3]
FRAMEWORK_SOURCE = SOURCE_ROOT / "Dependencies/InnvtFramework"
if not FRAMEWORK_SOURCE.exists():
    FRAMEWORK_SOURCE = SOURCE_ROOT.parents[1] / "Framework"
EXPECTED_OUTPUTS = (
    "Shared/web/styles/design-tokens.css",
    "Shared/src/Aquavelle.Presentation/Themes/DesignTokens.axaml",
    "Shared/src/Aquavelle.Presentation/Design/DesignMetrics.g.cs",
    "Shared/web/design/metrics.generated.json",
    "Shared/src/Aquavelle.Presentation/Design/BrandMarkGeometry.g.cs",
    "Shared/src/Aquavelle.Presentation/Design/IconGeometry.g.cs",
    "Shared/web/design/icons.generated.json",
    "Shared/web/brand/aquavelle-mark.svg",
    "Shared/web/localization/website.en.generated.json",
    "Shared/web/localization/policy.generated.mjs",
    "Shared/web/localization/localization-runtime.mjs",
    "Shared/web/localization/localization-runtime.d.mts",
    "Shared/web/localization/common.generated.mjs",
    "Shared/native/android/values/colors.xml",
    "Shared/native/android/values-night/colors.xml",
    "Shared/native/ios/LaunchPalette.xcassets/Contents.json",
    "Shared/native/ios/LaunchPalette.xcassets/AquavelleLaunchBackground.colorset/Contents.json",
    "Shared/native/ios/LaunchPalette.xcassets/AquavelleLaunchText.colorset/Contents.json",
)


class DesignGeneratorTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory(prefix="aquavelle-design-test-")
        self.addCleanup(self.temporary.cleanup)
        self.fixture = Path(self.temporary.name).resolve()
        self.root = self.fixture / "Repositories"
        self.environment = dict(os.environ)
        self.environment.pop("INNVT_FRAMEWORK_ROOT", None)
        self.shared = self.root / "Shared"
        for relative in (
            "Shared/scripts/generate-design.py",
            "Shared/scripts/innvt-public-source.py",
            "Shared/design/tokens.json",
            "Shared/design/icons.json",
            "Shared/design/brand/aquavelle-mark.svg",
            "Shared/locale-packs/reference/website.en.json",
        ):
            target = self.root / relative
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(SOURCE_ROOT / relative, target)
        self.framework = self.root / "Dependencies/InnvtFramework"
        for relative in ("scripts/framework_root.py", "Innvt.Framework.slnx", "eng/Consumer.props", "eng/Versions.props",
                         "scripts/design/design_engine.py", "scripts/design/generate-design.py", "design/tokens.json", "design/icons.json",
                         "src/Innvt.Framework.Core/Localization/localization.policy.json", "src/Innvt.Framework.Core/Localization/common.original.en.json",
                         "src/Innvt.Framework.Core/Localization/sources/cldr-46-scriptMetadata.txt", "LICENSES/Unicode-3.0.txt",
                         "web/localization/policy.generated.mjs",
                         "web/localization/localization-runtime.mjs", "web/localization/localization-runtime.d.mts",
                         "web/localization/common.generated.mjs"):
            target = self.framework / relative
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(FRAMEWORK_SOURCE / relative, target)
        self.script = self.shared / "scripts/generate-design.py"
        # Test-owned installed starting code is separate from every selectable
        # data root. It is an exact copied real selector, never a fake provider.
        self.installed_selector = self.fixture / "installed/Framework/scripts/framework_root.py"
        self.installed_selector.parent.mkdir(parents=True)
        shutil.copyfile(FRAMEWORK_SOURCE / "scripts/framework_root.py", self.installed_selector)
        # Only the isolated test-owned copy changes its assigned development
        # installation constant; production has no override for executable origin.
        thin = self.shared / "scripts/innvt-public-source.py"
        assignment = 'DEVELOPMENT_FRAMEWORK = Path(__file__).absolute().parents[2].parent.parent / "Framework"'
        self.assertEqual(1, thin.read_text().count(assignment))
        thin.write_text(thin.read_text().replace(assignment,
            "DEVELOPMENT_FRAMEWORK = Path(" + repr(str(self.installed_selector.parents[1])) + ")"))

    def generate(self, *arguments, framework_environment=None):
        # Parent configuration cannot retarget the isolated fixture's inputs.
        environment = dict(self.environment)
        if framework_environment is not None:
            environment["INNVT_FRAMEWORK_ROOT"] = framework_environment
        return subprocess.run(
            [sys.executable, "-B", str(self.script), *arguments], cwd=self.root,
            capture_output=True, text=True, timeout=10, check=False, env=environment,
        )

    def source(self, name):
        return json.loads((self.shared / "design" / name).read_text(encoding="utf-8"))

    def write_source(self, name, value):
        (self.shared / "design" / name).write_text(json.dumps(value), encoding="utf-8")

    def framework_source(self, name):
        return json.loads((self.framework / "design" / name).read_text(encoding="utf-8"))

    def write_framework_source(self, name, value):
        (self.framework / "design" / name).write_text(json.dumps(value), encoding="utf-8")

    def generate_framework(self, *arguments):
        return subprocess.run([sys.executable, str(self.framework / "scripts/design/generate-design.py"), *arguments],
                              cwd=self.framework, capture_output=True, text=True, timeout=10, check=False)

    def capture(self):
        # Compare bytes, paths and mtimes to detect an unintended write during --check.
        return {
            path.relative_to(self.fixture).as_posix():
                (hashlib.sha256(path.read_bytes()).hexdigest(), path.stat().st_mtime_ns)
            for path in self.fixture.rglob("*") if path.is_file()
        }

    def assert_rejected(self, result):
        self.assertEqual(2, result.returncode, result.stdout + result.stderr)
        self.assertIn("Design generation failed:", result.stderr)
        self.assertNotIn("Traceback", result.stderr)

    def test_requested_framework_selector_is_data_not_initial_executable_code(self):
        for via_environment in (False, True):
            with self.subTest(environment=via_environment):
                selected = self.fixture / ("environment-data" if via_environment else "explicit-data")
                shutil.copytree(self.framework, selected)
                sentinel = self.fixture / ("environment-selector-executed" if via_environment else "explicit-selector-executed")
                (selected / "scripts/framework_root.py").write_text(
                    "from pathlib import Path\nPath(" + repr(str(sentinel)) + ").write_text('forbidden')\n"
                    "raise AssertionError('Selected data selector executed')\n")
                result = self.generate(framework_environment=str(selected)) if via_environment else self.generate("--framework-root", str(selected))
                self.assertEqual(0, result.returncode, result.stderr)
                self.assertFalse(sentinel.exists())
                self.assertNotIn("Selected data selector executed", result.stderr)
                self.assertFalse((selected / "scripts/__pycache__").exists())
                metrics = json.loads((self.shared / "web/design/metrics.generated.json").read_text())
                self.assertEqual(self.framework_source("tokens.json")["numbers"], metrics["numbers"])

    def test_missing_installed_selector_refuses_instead_of_loading_requested_code(self):
        # A configured valid data root cannot supply missing starting code.
        selected = self.fixture / "selected-data"
        shutil.copytree(self.framework, selected)
        sentinel = self.fixture / "selected-selector-must-not-run"
        (selected / "scripts/framework_root.py").write_text(
            "from pathlib import Path\nPath(" + repr(str(sentinel)) + ").write_text('forbidden')\n"
            "raise AssertionError('Selected data selector executed')\n")
        (self.framework / "scripts/framework_root.py").unlink()
        before = self.capture()
        result = self.generate("--framework-root", str(selected))
        self.assert_rejected(result)
        self.assertNotIn("Selected data selector executed", result.stderr)
        self.assertFalse(sentinel.exists()); self.assertEqual(before, self.capture())

    def test_browser_release_projection_does_not_depend_on_its_own_manifest_digest(self):
        release = {"schemaVersion": 1, "codingComplete": False, "sourceVersion": "0.2.0",
                   "sourceRepository": "https://example.invalid/source/v0.2.0",
                   "sourceArchive": "https://example.invalid/archive/v0.2.0.zip",
                   "license": "MPL-2.0", "sourceManifestSha256": "a" * 64}
        readiness = self.shared / "release/readiness.json"
        readiness.parent.mkdir()
        readiness.write_text(json.dumps(release))
        website = self.root / "Website"
        website.mkdir()
        (website / "package.json").write_text('{"private":true}')
        result = self.generate("--website-root", str(website))
        self.assertEqual(0, result.returncode, result.stderr)
        adapter = self.shared / "web/design/release.generated.json"
        mirror = website / "src/design/release.generated.json"
        original = adapter.read_bytes()
        projected = json.loads(original)
        self.assertEqual({key: value for key, value in release.items() if key != "sourceManifestSha256"}, projected)
        self.assertEqual(original, mirror.read_bytes())
        # Updating a manifest which includes the adapter must not change that adapter again.
        release["sourceManifestSha256"] = "b" * 64
        readiness.write_text(json.dumps(release))
        before = self.capture()
        result = self.generate("--check", "--website-root", str(website))
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual([], json.loads(result.stdout)["changed"])
        self.assertEqual(before, self.capture())
        self.assertEqual(original, adapter.read_bytes())
        self.assertEqual(original, mirror.read_bytes())

    def test_packaged_welcome_set_exports_and_explicitly_mirrors_exact_bytes(self):
        import base64
        raw = base64.b64decode("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aX9kAAAAASUVORK5CYII=")
        names = ("water-garden", "wetland", "forest-stream", "urban-garden", "mangrove", "marine")
        welcome = self.shared / "design/welcome"
        welcome.mkdir()
        entries = []
        for name in names:
            (welcome / (name + ".png")).write_bytes(raw)
            entries.append({"id": name, "file": name + ".png", "bytes": len(raw), "sha256": hashlib.sha256(raw).hexdigest(), "width": 1, "height": 1})
        (welcome / "scenes.json").write_text(json.dumps({"schemaVersion": 1, "scenes": entries}))
        website = self.root / "Website"
        website.mkdir()
        (website / "package.json").write_text("{}")
        result = self.generate("--website-root", str(website))
        self.assertEqual(0, result.returncode, result.stderr)
        for name in names:
            self.assertEqual(raw, (self.shared / "web/welcome" / (name + ".png")).read_bytes())
            self.assertEqual(raw, (website / "public/welcome" / (name + ".png")).read_bytes())
        before = self.capture()
        self.assertEqual(0, self.generate("--check", "--website-root", str(website)).returncode)
        self.assertEqual(before, self.capture())
        (welcome / "wetland.png").write_bytes(raw + b"drift")
        self.assert_rejected(self.generate())

    def test_normal_generation_is_self_contained_and_exports_the_exact_local_brand(self):
        self.assertFalse((self.fixture / "Logo").exists())
        result = self.generate()
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual(len(EXPECTED_OUTPUTS), json.loads(result.stdout)["outputs"])
        self.assertCountEqual(EXPECTED_OUTPUTS, json.loads(result.stdout)["changed"])
        for relative in EXPECTED_OUTPUTS:
            generated = self.root / relative
            self.assertTrue(generated.is_file(), relative)
            if relative.endswith(".g.cs"):
                self.assertRegex(generated.read_text(), r"(?m)^#nullable enable$", relative)
        self.assertEqual(
            (self.shared / "design/brand/aquavelle-mark.svg").read_bytes(),
            (self.root / "Shared/web/brand/aquavelle-mark.svg").read_bytes(),
        )

    def test_clean_check_needs_no_outer_logo_and_writes_nothing(self):
        self.assertEqual(0, self.generate().returncode)
        before = self.capture()
        result = self.generate("--check")
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual([], json.loads(result.stdout)["changed"])
        self.assertEqual(before, self.capture())
        self.assertFalse((self.fixture / "Logo").exists())

    def test_native_launch_palette_uses_changed_canonical_background_and_text(self):
        original = (self.shared / "design/brand/aquavelle-mark.svg").read_bytes()
        tokens = self.framework_source("tokens.json")
        tokens["colours"]["Background"] = {"light": "#010203", "dark": "#f0e0d0"}
        tokens["colours"]["Text"] = {"light": "#171819", "dark": "#fbfcfd"}
        self.write_framework_source("tokens.json", tokens)
        result = self.generate()
        self.assertEqual(0, result.returncode, result.stderr)
        for mode, directory in (("light", "values"), ("dark", "values-night")):
            xml = ElementTree.parse(self.shared / "native/android" / directory / "colors.xml")
            self.assertEqual(tokens["colours"]["Background"][mode], xml.getroot().find("color").text)
        for name in ("Background", "Text"):
            asset = json.loads((self.shared / f"native/ios/LaunchPalette.xcassets/AquavelleLaunch{name}.colorset/Contents.json").read_text())
            self.assertEqual(2, len(asset["colors"]))
            for index, mode in enumerate(("light", "dark")):
                item = asset["colors"][index]
                components = item["color"]["components"]
                self.assertEqual(tokens["colours"][name][mode].upper(), "#" + "".join(components[channel][2:] for channel in ("red", "green", "blue")))
                self.assertEqual("1.000", components["alpha"])
                if mode == "dark": self.assertEqual([{"appearance": "luminosity", "value": "dark"}], item["appearances"])
                else: self.assertNotIn("appearances", item)
        self.assertEqual(original, (self.shared / "design/brand/aquavelle-mark.svg").read_bytes())

    def test_native_launch_palette_rejects_missing_or_translucent_required_colours(self):
        original = self.framework_source("tokens.json")
        for name in ("Background", "Text"):
            for missing in (True, False):
                tokens = json.loads(json.dumps(original))
                if missing: del tokens["colours"][name]
                else: tokens["colours"][name]["light"] = "#11223388"
                self.write_framework_source("tokens.json", tokens)
                self.assert_rejected(self.generate())
                self.assertFalse((self.shared / "native").exists())

    def test_drift_check_reports_exact_drift_without_repairing_it(self):
        self.assertEqual(0, self.generate().returncode)
        css = self.root / "Shared/web/styles/design-tokens.css"
        css.write_text("intentional fixture drift\n", encoding="utf-8")
        before = self.capture()
        result = self.generate("--check")
        self.assertEqual(1, result.returncode, result.stderr)
        self.assertEqual(["Shared/web/styles/design-tokens.css"], json.loads(result.stdout)["changed"])
        self.assertEqual(before, self.capture())

    def test_multi_second_duration_literals_match_milliseconds(self):
        tokens = self.framework_source("tokens.json")
        tokens["motionMilliseconds"] = {"Fast": 1250, "Page": 2000, "Swim": 1560}
        self.write_framework_source("tokens.json", tokens)
        result = self.generate()
        self.assertEqual(0, result.returncode, result.stderr)
        xaml = (self.shared / "src/Aquavelle.Presentation/Themes/DesignTokens.axaml").read_text()
        self.assertIn('x:Key="AquaMotionFast">0:00:01.250</x:TimeSpan>', xaml)
        self.assertIn('x:Key="AquaMotionPage">0:00:02.000</x:TimeSpan>', xaml)
        self.assertIn('x:Key="AquaMotionSwim">0:00:01.560</x:TimeSpan>', xaml)
        css = (self.root / "Shared/web/styles/design-tokens.css").read_text()
        self.assertIn("--aqua-motion-fast: 1250ms;", css)
        metrics = (self.shared / "src/Aquavelle.Presentation/Design/DesignMetrics.g.cs").read_text()
        self.assertIn("Fast = global::Innvt.Framework.Design.DesignMetrics.Motion.Fast;", metrics)
        self.assertIn("Page = global::Innvt.Framework.Design.DesignMetrics.Motion.Page;", metrics)
        browser = json.loads((self.root / "Shared/web/design/metrics.generated.json").read_text())
        self.assertEqual(tokens["motionMilliseconds"], browser["motionMilliseconds"])
        result = self.generate_framework()
        self.assertEqual(0, result.returncode, result.stderr)
        canonical = (self.framework / "src/Innvt.Framework.Design/Design/DesignMetrics.g.cs").read_text()
        self.assertIn("global::System.TimeSpan Fast = global::System.TimeSpan.FromMilliseconds(1250);", canonical)
        self.assertIn("global::System.TimeSpan Page = global::System.TimeSpan.FromMilliseconds(2000);", canonical)


    def test_numeric_metrics_and_provenance_follow_the_canonical_source(self):
        tokens = self.framework_source("tokens.json")
        tokens["numbers"].update(FontBody=19.5, CompactBreakpoint=700, ExpandedBreakpoint=1100)
        self.write_framework_source("tokens.json", tokens)
        token_hash = hashlib.sha256((self.framework / "design/tokens.json").read_bytes()).hexdigest()
        result = self.generate()
        self.assertEqual(0, result.returncode, result.stderr)
        native = (self.shared / "src/Aquavelle.Presentation/Design/DesignMetrics.g.cs").read_text()
        self.assertIn("public const double FontBody = global::Innvt.Framework.Design.DesignMetrics.FontBody;", native)
        self.assertIn("public const double CompactBreakpoint = global::Innvt.Framework.Design.DesignMetrics.CompactBreakpoint;", native)
        self.assertIn(token_hash, native)
        browser = json.loads((self.root / "Shared/web/design/metrics.generated.json").read_text())
        self.assertEqual(tokens["numbers"], browser["numbers"])
        self.assertEqual(token_hash, browser["frameworkSourceSha256"])
        self.assertNotEqual(token_hash, browser["sourceSha256"])
        result = self.generate_framework()
        self.assertEqual(0, result.returncode, result.stderr)
        canonical = (self.framework / "src/Innvt.Framework.Design/Design/DesignMetrics.g.cs").read_text()
        self.assertIn("public const double FontBody = 19.5;", canonical)
        self.assertIn("public const double CompactBreakpoint = 700;", canonical)


    def test_fractional_dimensions_keep_precision_in_native_css_and_browser_adapters(self):
        tokens = self.framework_source("tokens.json")
        tokens["numbers"]["FontBody"] = 16.123456789
        tokens["corners"]["Small"] = 10.234567891
        tokens["padding"]["Small"] = 8.345678912
        self.write_framework_source("tokens.json", tokens)
        result = self.generate()
        self.assertEqual(0, result.returncode, result.stderr)
        css = (self.root / "Shared/web/styles/design-tokens.css").read_text()
        self.assertIn("--aqua-font-body: 16.123456789px;", css)
        self.assertIn("--aqua-corner-small: 10.234567891px;", css)
        self.assertIn("--aqua-padding-small: 8.345678912px;", css)
        native = self.shared / "src/Aquavelle.Presentation"
        xaml = (native / "Themes/DesignTokens.axaml").read_text()
        self.assertIn('x:Key="AquaFontBody">16.123456789</x:Double>', xaml)
        self.assertIn('x:Key="AquaCornerSmall">10.234567891</CornerRadius>', xaml)
        self.assertIn('x:Key="AquaPaddingSmall">8.345678912</Thickness>', xaml)
        self.assertIn("public const double FontBody = global::Innvt.Framework.Design.DesignMetrics.FontBody;", (native / "Design/DesignMetrics.g.cs").read_text())
        browser = json.loads((self.root / "Shared/web/design/metrics.generated.json").read_text())
        self.assertEqual(tokens["numbers"]["FontBody"], browser["numbers"]["FontBody"])
        result = self.generate_framework()
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertIn("public const double FontBody = 16.123456789;",
                      (self.framework / "src/Innvt.Framework.Design/Design/DesignMetrics.g.cs").read_text())


    def test_brand_adapter_preserves_every_original_polygon_gradient_and_stop(self):
        source = self.shared / "design/brand/aquavelle-mark.svg"
        document = ElementTree.fromstring(source.read_bytes())
        ns = "{http://www.w3.org/2000/svg}"
        result = self.generate()
        self.assertEqual(0, result.returncode, result.stderr)
        native = (self.shared / "src/Aquavelle.Presentation/Design/BrandMarkGeometry.g.cs").read_text()
        self.assertIn(hashlib.sha256(source.read_bytes()).hexdigest(), native)
        for name, value in zip(("ViewBoxX", "ViewBoxY", "Width", "Height"), document.attrib["viewBox"].split()):
            self.assertIn(f"public const double {name} = {value};", native)
        polygons = document.findall(ns + "polygon")
        self.assertEqual(9, len(polygons))
        polygon_section = native.split("public static IReadOnlyList<BrandPolygon>", 1)[1]
        native_polygons = re.findall(r'new\("([^"]+)", "([^"]+)"\)', polygon_section)
        expected = []
        for polygon in polygons:
            points = polygon.attrib["points"].split()
            expected.append(("M " + " L ".join(points) + " Z", polygon.attrib["fill"][5:-1]))
        self.assertEqual(expected, native_polygons)  # Paint order and every original coordinate.
        gradients = document.find(ns + "defs").findall(ns + "linearGradient")
        self.assertEqual(9, len(gradients))
        for gradient in gradients:
            self.assertEqual("userSpaceOnUse", gradient.attrib["gradientUnits"])
            header = 'new("' + gradient.attrib["id"] + '", ' + ", ".join(
                gradient.attrib[key] for key in ("x1", "y1", "x2", "y2")) + ","
            self.assertIn(header, native)
            stops = ", ".join('new(' + stop.attrib["offset"] + ', "' + stop.attrib["stop-color"] + '")'
                              for stop in gradient.findall(ns + "stop"))
            self.assertIn("Array.AsReadOnly(new BrandGradientStop[] { " + stops + " })", native)
        self.assertEqual(source.read_bytes(), (self.root / "Shared/web/brand/aquavelle-mark.svg").read_bytes())

    def test_fractional_brand_coordinates_gradients_and_icon_stroke_keep_precision(self):
        source = self.shared / "design/brand/aquavelle-mark.svg"
        raw = source.read_text().replace('viewBox="57 272 1140 790"',
            'viewBox="57.123456789 -272.987654321 1140.234567891 790.345678912"')
        raw = raw.replace('points="57,417', 'points="-57.123456789,417.987654321', 1)
        raw = raw.replace('x1="360"', 'x1="-360.123456789"', 1)
        raw = raw.replace('offset="0.55"', 'offset="0.550123456789"', 1)
        source.write_text(raw)
        icons = self.framework_source("icons.json")
        icons["strokeWidth"] = 2.123456789
        self.write_framework_source("icons.json", icons)
        result = self.generate()
        self.assertEqual(0, result.returncode, result.stderr)
        native = (self.shared / "src/Aquavelle.Presentation/Design/BrandMarkGeometry.g.cs").read_text()
        for fragment in ("ViewBoxX = 57.123456789;", "ViewBoxY = -272.987654321;",
                         "Width = 1140.234567891;", "Height = 790.345678912;",
                         "M -57.123456789,417.987654321", 'new("wingDarkL", -360.123456789,',
                         'new(0.550123456789, "#52D3DF")'):
            self.assertIn(fragment, native)
        self.assertEqual(source.read_bytes(), (self.root / "Shared/web/brand/aquavelle-mark.svg").read_bytes())
        icon_native = (self.shared / "src/Aquavelle.Presentation/Design/IconGeometry.g.cs").read_text()
        self.assertIn("StrokeWidth = global::Innvt.Framework.Design.IconGeometry.StrokeWidth;", icon_native)
        browser = json.loads((self.root / "Shared/web/design/icons.generated.json").read_text())
        self.assertEqual(icons["strokeWidth"], browser["strokeWidth"])
        result = self.generate_framework()
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertIn("StrokeWidth = 2.123456789;", (self.framework / "src/Innvt.Framework.Design/Design/IconGeometry.g.cs").read_text())


    def test_rgba_alpha_is_converted_only_for_native_outputs(self):
        tokens = self.framework_source("tokens.json")
        tokens["colours"]["Glass"]["light"] = "#12345678"
        self.write_framework_source("tokens.json", tokens)
        brand = self.shared / "design/brand/aquavelle-mark.svg"
        brand.write_text(brand.read_text().replace("#0A6AC4", "#23456789", 1))
        result = self.generate()
        self.assertEqual(0, result.returncode, result.stderr)
        native = self.shared / "src/Aquavelle.Presentation"
        self.assertIn('Color="#78123456"', (native / "Themes/DesignTokens.axaml").read_text())
        self.assertIn('"#89234567"', (native / "Design/BrandMarkGeometry.g.cs").read_text())
        self.assertIn("#12345678", (self.root / "Shared/web/styles/design-tokens.css").read_text())
        self.assertIn('stop-color="#23456789"', (self.root / "Shared/web/brand/aquavelle-mark.svg").read_text())

    def test_schema_versions_must_be_the_supported_integer(self):
        for name in ("tokens.json", "icons.json"):
            source = self.source(name)
            for value in (True, False, 2, "1", None):
                with self.subTest(source=name, schema=value):
                    self.write_source(name, {**source, "schemaVersion": value})
                    self.assert_rejected(self.generate())
            self.write_source(name, source)

    def test_malformed_shapes_fail_with_a_safe_diagnostic(self):
        tokens = self.source("tokens.json")
        invalid_sources = [[], {**tokens, "unsupported": 1}, {**tokens, "numbers": []}]
        for value in invalid_sources:
            with self.subTest(source=value):
                self.write_source("tokens.json", value)
                self.assert_rejected(self.generate())

    def test_native_metrics_reject_reserved_enclosing_member_names(self):
        tokens = self.framework_source("tokens.json")
        for group, name in (
            ("numbers", "Motion"), ("numbers", "DesignMetrics"),
            ("motionMilliseconds", "Motion"), ("motionMilliseconds", "ToString"),
        ):
            with self.subTest(group=group, name=name):
                changed = {**tokens, group: {**tokens[group], name: 100}}
                self.write_framework_source("tokens.json", changed)
                before = self.capture()
                self.assert_rejected(self.generate())
                self.assertEqual(before, self.capture())


    def test_cross_group_keys_cannot_generate_the_same_resource_or_css_variable(self):
        tokens = self.framework_source("tokens.json")
        for name in ("CornerSmall", "Text"):
            with self.subTest(name=name):
                changed = {**tokens, "numbers": {**tokens["numbers"], name: 100}}
                self.write_framework_source("tokens.json", changed)
                before = self.capture()
                self.assert_rejected(self.generate())
                self.assertEqual(before, self.capture())


    def test_duplicate_json_keys_are_rejected_instead_of_silently_overwriting(self):
        source = self.framework / "design/tokens.json"
        tokens = self.framework_source("tokens.json")
        raw = json.dumps(tokens)
        marker = '"FontBody": ' + json.dumps(tokens["numbers"]["FontBody"])
        source.write_text(raw.replace(marker, marker + ", " + marker, 1), encoding="utf-8")
        before = self.capture()
        result = self.generate()
        self.assert_rejected(result)
        self.assertIn("Duplicate JSON key", result.stderr)
        self.assertEqual(before, self.capture())


    def test_nonfinite_and_invalid_dimensions_are_rejected(self):
        tokens = self.framework_source("tokens.json")
        for value in (float("nan"), float("inf"), float("-inf"), True, 0, -1):
            with self.subTest(dimension=value):
                changed = {**tokens, "numbers": {**tokens["numbers"], "FontBody": value}}
                self.write_framework_source("tokens.json", changed)
                self.assert_rejected(self.generate())


    def test_motion_requires_positive_finite_whole_milliseconds(self):
        tokens = self.framework_source("tokens.json")
        for value in (1.5, 0.000001, 0, 10000, True):
            with self.subTest(duration=value):
                self.write_framework_source("tokens.json", {**tokens, "motionMilliseconds": {"Fast": value}})
                self.assert_rejected(self.generate())


    def test_icon_stroke_width_must_be_finite_positive_and_bounded(self):
        icons = self.framework_source("icons.json")
        for value in (float("nan"), float("inf"), 0, -1, True, 24, 100):
            with self.subTest(stroke=value):
                self.write_framework_source("icons.json", {**icons, "strokeWidth": value})
                self.assert_rejected(self.generate())


    def test_oversized_json_integers_fail_safely_without_writing_existing_outputs(self):
        tokens = self.framework_source("tokens.json")
        icons = self.framework_source("icons.json")
        self.assertEqual(0, self.generate().returncode)
        oversized = 10 ** 400  # Valid JSON integer, too large for a float conversion.
        cases = (
            ("numbers", "FontBody", oversized, "Invalid design dimension"),
            ("corners", "Small", oversized, "Invalid design dimension"),
            ("padding", "Small", oversized, "Invalid design dimension"),
            ("motionMilliseconds", "Fast", oversized, "Invalid design dimension"),
            (None, "strokeWidth", oversized, "Invalid icon stroke width"),
            (None, "strokeWidth", -oversized, "Invalid icon stroke width"),
        )
        for group, name, value, diagnostic in cases:
            with self.subTest(group=group, name=name, positive=value > 0):
                changed_tokens = {**tokens}
                changed_icons = {**icons}
                if group in tokens:
                    changed_tokens[group] = {**tokens[group], name: value}
                else:
                    changed_icons[name] = value
                self.write_framework_source("tokens.json", changed_tokens)
                self.write_framework_source("icons.json", changed_icons)
                before = self.capture()
                result = self.generate()
                self.assert_rejected(result)
                self.assertIn(diagnostic, result.stderr)
                self.assertEqual(before, self.capture())


    def test_explicit_brand_import_preserves_the_outer_master(self):
        original = self.fixture / "Logo/Aquavelle.svg"
        original.parent.mkdir()
        master = (self.shared / "design/brand/aquavelle-mark.svg").read_bytes().replace(
            b"Origami bird logo", b"Fixture master update")
        original.write_bytes(master)
        original_time = original.stat().st_mtime_ns
        result = self.generate("--import-brand")
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual(master, (self.shared / "design/brand/aquavelle-mark.svg").read_bytes())
        self.assertEqual(master, (self.root / "Shared/web/brand/aquavelle-mark.svg").read_bytes())
        self.assertEqual(master, original.read_bytes())
        self.assertEqual(original_time, original.stat().st_mtime_ns)

    def test_import_and_check_combination_rejects_before_any_write(self):
        original = self.fixture / "Logo/Aquavelle.svg"
        original.parent.mkdir()
        original.write_text('<svg xmlns="http://www.w3.org/2000/svg"><title>New fixture</title></svg>')
        before = self.capture()
        self.assert_rejected(self.generate("--import-brand", "--check"))
        self.assertEqual(before, self.capture())

    def test_malformed_local_xml_is_reported_without_a_traceback(self):
        (self.shared / "design/brand/aquavelle-mark.svg").write_text("<svg>")
        before = self.capture()
        self.assert_rejected(self.generate())
        self.assertEqual(before, self.capture())

    def test_malformed_import_does_not_clobber_the_local_brand(self):
        original = self.fixture / "Logo/Aquavelle.svg"
        original.parent.mkdir()
        original.write_text("<svg>")
        before = self.capture()
        self.assert_rejected(self.generate("--import-brand"))
        self.assertEqual(before, self.capture())

    def test_missing_local_import_does_not_implicitly_read_the_outer_logo(self):
        (self.shared / "design/brand/aquavelle-mark.svg").unlink()
        original = self.fixture / "Logo/Aquavelle.svg"
        original.parent.mkdir()
        original.write_text('<svg xmlns="http://www.w3.org/2000/svg" />')
        before = self.capture()
        self.assert_rejected(self.generate())
        self.assertEqual(before, self.capture())

    def test_icon_catalogue_exports_every_path_alias_and_style_without_geometry_duplication(self):
        icons = self.framework_source("icons.json")
        product = self.source("icons.json")
        result = self.generate()
        self.assertEqual(0, result.returncode, result.stderr)
        browser = json.loads((self.root / "Shared/web/design/icons.generated.json").read_text())
        self.assertEqual(icons["icons"], browser["icons"])
        self.assertEqual({**icons["aliases"], **product["aliases"]}, browser["aliases"])
        self.assertEqual([0, 0, 24, 24], browser["viewBox"])
        self.assertEqual("round", browser["strokeLinecap"])
        self.assertEqual("round", browser["strokeLinejoin"])
        source_hash = hashlib.sha256((self.framework / "design/icons.json").read_bytes()).hexdigest()
        self.assertEqual(source_hash, browser["frameworkSourceSha256"])
        self.assertEqual(hashlib.sha256((self.shared / "design/icons.json").read_bytes()).hexdigest(), browser["productSourceSha256"])
        self.assertEqual(hashlib.sha256((self.framework / "scripts/design/design_engine.py").read_bytes()).hexdigest(), browser["engineSourceSha256"])
        facade = (self.shared / "src/Aquavelle.Presentation/Design/IconGeometry.g.cs").read_text()
        self.assertIn(source_hash, facade)
        self.assertIn("Data => global::Innvt.Framework.Design.IconGeometry.Data", facade)
        for name, target in product["aliases"].items():
            self.assertIn(f'aliases.Add("{name}", "{target}");', facade)
        for symbol in icons["icons"].values():
            self.assertNotIn(json.dumps(" ".join(symbol["paths"])), facade)
            for path in symbol["paths"]:
                self.assertNotIn(json.dumps(path), facade)
        canonical = self.generate_framework()
        self.assertEqual(0, canonical.returncode, canonical.stderr)
        native = (self.framework / "src/Innvt.Framework.Design/Design/IconGeometry.g.cs").read_text()
        native_data, native_aliases = native.split("public static IReadOnlyDictionary<string, string> Aliases", 1)
        self.assertEqual(1, native_data.count("public static IReadOnlyDictionary<string, IconDefinition> Definitions"))
        entries = re.findall(
            r'^\s*\[("(?:[^"\\]|\\.)*")\]\s*=\s*new\(IconDrawingMode\.(Outline|Fill),\s*IconFillRule\.(NonZero|EvenOdd),\s*(.+)\),\s*$',
            native_data, re.MULTILINE,
        )
        definitions = {json.loads(identifier): (mode, rule, json.loads("[" + paths + "]"))
                       for identifier, mode, rule, paths in entries}
        self.assertEqual(len(entries), len(definitions), "Native definition IDs must be unique")
        expected = {identifier: (
            "Fill" if symbol.get("drawingMode", "outline") == "fill" else "Outline",
            "EvenOdd" if symbol.get("fillRule", "nonzero") == "evenodd" else "NonZero",
            symbol["paths"],
        ) for identifier, symbol in icons["icons"].items()}
        self.assertEqual(expected, definitions)
        self.assertIn("Paths = Array.AsReadOnly((string[])paths.Clone());", native_data)
        self.assertIn("Data { get; } = CreateData();", native_data)
        self.assertIn('foreach (var item in Definitions) data.Add(item.Key, string.Join(" ", item.Value.Paths));', native_data)
        for identifier, target in icons["aliases"].items():
            self.assertIn("[" + json.dumps(identifier) + "] = " + json.dumps(target) + ",", native_aliases)
            self.assertNotIn("[" + json.dumps(identifier) + "] =", native_data)

    def test_invalid_icon_shapes_paths_and_aliases_fail_before_existing_outputs_change(self):
        icons = self.framework_source("icons.json")
        self.assertEqual(0, self.generate().returncode)
        changes = [
            {"viewBox": [0, 0, 48, 48]}, {"viewBox": [False, 0, 24, 24]},
            {"icons": {}}, {"icons": []}, {"icons": {"home": {"paths": []}}},
            {"icons": {"bad id": {"paths": ["M 2,2 L 3,3"]}}},
            {"icons": {"home": {"paths": [1]}}},
            {"icons": {"home": {"paths": ["M 2,2 l 3,3"]}}},
            {"icons": {"home": {"paths": ["M 2,,2 L 3,3"]}}},
            {"icons": {"home": {"paths": ["M,2,2 L 3,3"]}}},
            {"icons": {"home": {"paths": ["M 2,2 L 3,3,"]}}},
            {"icons": {"home": {"paths": ["M 2"]}}},
            {"icons": {"home": {"paths": ["M 2,2 L 25,3"]}}},
            {"icons": {"home": {"paths": ["M 2,2 L 1e400,3"]}}},
            {"icons": {"home": {"paths": ["M 2,2 A 2,2 0 2 0 5,5"]}}},
            {"icons": {"home": {"paths": ["M 2,2 L 3,3"], "fill": "red"}}},
            {"aliases": {"missing": "unknown"}}, {"aliases": {"home": "profile"}},
            {"aliases": {"house": "home", "chained": "house"}},
            {"aliases": {"house": []}}, {"aliases": []},
        ]
        for index, change in enumerate(changes):
            with self.subTest(case=index):
                self.write_framework_source("icons.json", {**icons, **change})
                before = self.capture()
                self.assert_rejected(self.generate())
                self.assertEqual(before, self.capture())


    def test_unsupported_or_unfaithful_svg_features_fail_before_existing_outputs_change(self):
        source = self.shared / "design/brand/aquavelle-mark.svg"
        original = source.read_text()
        self.assertEqual(0, self.generate().returncode)
        changes = [
            original.replace('viewBox="57 272 1140 790"', 'viewBox="57 272 -1140 790"'),
            original.replace('viewBox="57 272 1140 790"', 'viewBox="57 272 1e400 790"'),
            original.replace('<svg viewBox=', '<svg transform="scale(2)" viewBox=', 1),
            original.replace('gradientUnits="userSpaceOnUse"', 'gradientUnits="objectBoundingBox"', 1),
            original.replace('id="wingDarkR"', 'id="wingDarkL"', 1),
            original.replace('offset="0.5"', 'offset="1.5"', 1),
            original.replace('stop-color="#0A6AC4"', 'stop-color="invalid"', 1),
            original.replace('fill="url(#wingDarkL)"', 'fill="url(#missing)"', 1),
            original.replace('points="57,417 469,272 304,510"', 'points="57,417 469"', 1),
            original.replace('points="57,417 469,272 304,510"', 'points="57,,417 469,272 304,510"', 1),
            original.replace('<polygon points=', '<polygon opacity="0.5" points=', 1),
        ]
        for index, raw in enumerate(changes):
            with self.subTest(case=index):
                source.write_text(raw)
                before = self.capture()
                self.assert_rejected(self.generate())
                self.assertEqual(before, self.capture())

    def test_private_website_is_never_created_implicitly_and_explicit_mirror_is_exact(self):
        self.assertEqual(0, self.generate().returncode)
        website = self.root / "Website"
        self.assertFalse(website.exists())
        website.mkdir()
        (website / "package.json").write_text('{"private":true}')
        result = self.generate("--website-root", str(website))
        self.assertEqual(0, result.returncode, result.stderr)
        for source, destination in (
            ("styles/design-tokens.css", "src/styles/design-tokens.css"),
            ("design/metrics.generated.json", "src/design/metrics.generated.json"),
            ("design/icons.generated.json", "src/design/icons.generated.json"),
            ("brand/aquavelle-mark.svg", "public/brand/aquavelle-mark.svg"),
            ("localization/website.en.generated.json", "src/design/website.en.generated.json"),
            ("localization/policy.generated.mjs", "src/design/localization/policy.generated.mjs"),
            ("localization/localization-runtime.mjs", "src/design/localization/localization-runtime.mjs"),
            ("localization/localization-runtime.d.mts", "src/design/localization/localization-runtime.d.mts"),
        ):
            self.assertEqual((self.shared / "web" / source).read_bytes(), (website / destination).read_bytes())
        before = self.capture()
        self.assertEqual(0, self.generate("--check", "--website-root", str(website)).returncode)
        self.assertEqual(before, self.capture())

    def test_explicit_mirror_rejects_symlink_parent_without_touching_destination(self):
        website = self.root / "Website"
        website.mkdir()
        (website / "package.json").write_text('{"private":true}')
        outside = self.fixture / "outside"
        outside.mkdir()
        (website / "src").symlink_to(outside, target_is_directory=True)
        before = self.capture()
        self.assert_rejected(self.generate("--website-root", str(website)))
        self.assertEqual(before, self.capture())

    def test_reference_catalogue_hash_tracks_exact_source_bytes(self):
        source = self.shared / "locale-packs/reference/website.en.json"
        source.write_bytes(source.read_bytes() + b"\n")
        result = self.generate()
        self.assertEqual(0, result.returncode, result.stderr)
        adapter = json.loads((self.shared / "web/localization/website.en.generated.json").read_text())
        self.assertEqual(hashlib.sha256(source.read_bytes()).hexdigest(), adapter["sourceSha256"])

    def test_invalid_plural_reference_stops_before_output_writes(self):
        source = self.shared / "locale-packs/reference/website.en.json"
        catalog = json.loads(source.read_text())
        catalog["plurals"]["publicationCount"]["forms"].pop("other")
        source.write_text(json.dumps(catalog))
        before = self.capture()
        self.assert_rejected(self.generate())
        self.assertEqual(before, self.capture())

    def test_superseded_native_artwork_is_removed_without_private_tree_dependency(self):
        self.assertEqual(0, self.generate().returncode)
        obsolete = self.shared / "src/Aquavelle.Presentation/Companion/CompanionGeometry.g.cs"
        obsolete.parent.mkdir(parents=True, exist_ok=True)
        obsolete.write_text("superseded fixture\n")
        before = self.capture()
        result = self.generate("--check")
        self.assertEqual(1, result.returncode, result.stderr)
        self.assertEqual([str(obsolete.relative_to(self.root))], json.loads(result.stdout)["changed"])
        self.assertEqual(before, self.capture())
        self.assertEqual(0, self.generate().returncode)
        self.assertFalse(obsolete.exists())
        self.assertFalse((self.root / "Website").exists())

    def test_invalid_icons_do_not_clobber_an_explicit_brand_import(self):
        original = self.fixture / "Logo/Aquavelle.svg"
        original.parent.mkdir()
        original.write_bytes((self.shared / "design/brand/aquavelle-mark.svg").read_bytes().replace(
            b"Origami bird logo", b"Intentional owner fixture update"))
        icons = self.framework_source("icons.json")
        self.write_framework_source("icons.json", {**icons, "strokeWidth": True})
        before = self.capture()
        self.assert_rejected(self.generate("--import-brand"))
        self.assertEqual(before, self.capture())


    def test_local_brand_symlink_cannot_modify_or_implicitly_use_the_outer_master(self):
        local = self.shared / "design/brand/aquavelle-mark.svg"
        original = self.fixture / "Logo/Aquavelle.svg"
        original.parent.mkdir()
        original.write_bytes(local.read_bytes())
        local.unlink()
        local.symlink_to(original)
        before = self.capture()
        self.assert_rejected(self.generate())
        self.assertEqual(before, self.capture())
        self.assert_rejected(self.generate("--import-brand"))
        self.assertEqual(before, self.capture())


    def test_portable_included_framework_generates_without_organization_checkout(self):
        self.assertFalse((self.fixture / "Framework").exists())
        result = self.generate()
        self.assertEqual(0, result.returncode, result.stderr)
        metrics = json.loads((self.shared / "web/design/metrics.generated.json").read_text())
        self.assertEqual(self.framework_source("tokens.json")["numbers"], metrics["numbers"])
        self.assertNotIn(str(FRAMEWORK_SOURCE), (self.shared / "src/Aquavelle.Presentation/Design/DesignMetrics.g.cs").read_text())

    def test_explicit_framework_root_overrides_portable_and_missing_override_never_falls_back(self):
        explicit = self.fixture / "explicit-framework"
        shutil.copytree(self.framework, explicit)
        tokens = json.loads((explicit / "design/tokens.json").read_text())
        tokens["numbers"]["FontBody"] = 21
        (explicit / "design/tokens.json").write_text(json.dumps(tokens))
        result = self.generate("--framework-root", str(explicit))
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual(21, json.loads((self.shared / "web/design/metrics.generated.json").read_text())["numbers"]["FontBody"])
        before = self.capture()
        self.assert_rejected(self.generate("--framework-root", str(self.fixture / "missing-framework")))
        self.assertEqual(before, self.capture())
        self.assert_rejected(self.generate("--framework-root", "relative/framework"))
        self.assert_rejected(self.generate("--framework-root", "", framework_environment=str(explicit)))
        self.assertEqual(before, self.capture())

    def test_generator_uses_canonical_environment_and_explicit_precedence(self):
        configured = self.fixture / "configured-framework"
        shutil.copytree(self.framework, configured)
        tokens_path = configured / "design/tokens.json"
        tokens = json.loads(tokens_path.read_text())
        tokens["numbers"]["FontBody"] = 23
        tokens_path.write_text(json.dumps(tokens))
        result = self.generate(framework_environment=str(configured))
        self.assertEqual(0, result.returncode, result.stderr)
        metrics = self.shared / "web/design/metrics.generated.json"
        self.assertEqual(23, json.loads(metrics.read_text())["numbers"]["FontBody"])
        result = self.generate("--framework-root", str(self.framework), framework_environment=str(configured))
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual(self.framework_source("tokens.json")["numbers"]["FontBody"],
                         json.loads(metrics.read_text())["numbers"]["FontBody"])
        before = self.capture()
        for value in ("", str(self.fixture / "missing-configured-framework")):
            with self.subTest(environment=value):
                self.assert_rejected(self.generate(framework_environment=value))
                self.assertEqual(before, self.capture())

    def test_organization_relative_framework_fallback_is_explicitly_portable(self):
        # Each fixture gets its own organization parent; no outside real checkout is consulted.
        organization = self.fixture / "organization"
        aqua = organization / "Aquavelle/Repositories"
        aqua.parent.mkdir(parents=True)
        shutil.copytree(self.root, aqua)
        target = organization / "Framework"
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.move(str(aqua / "Dependencies/InnvtFramework"), target)
        script = aqua / "Shared/scripts/generate-design.py"
        result = subprocess.run([sys.executable, str(script)], cwd=aqua, capture_output=True, text=True, timeout=10, check=False, env=self.environment)
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertTrue((aqua / "Shared/web/design/icons.generated.json").is_file())

    def test_nonordinary_included_framework_is_rejected_without_external_fallback(self):
        outside = self.fixture / "outside-framework"
        shutil.move(str(self.framework), outside)
        self.framework.symlink_to(outside, target_is_directory=True)
        before = self.capture()
        self.assert_rejected(self.generate())
        self.assertEqual(before, self.capture())

    def test_framework_engine_and_input_links_fail_before_output_writes(self):
        for relative in ("scripts/design/design_engine.py", "design/tokens.json", "design/icons.json",
                         "src/Innvt.Framework.Core/Localization/localization.policy.json", "web/localization/policy.generated.mjs",
                         "web/localization/localization-runtime.mjs", "web/localization/localization-runtime.d.mts"):
            with self.subTest(input=relative):
                path = self.framework / relative
                payload = path.read_bytes()
                outside = self.fixture / "outside-input"
                outside.write_bytes(payload)
                path.unlink(); path.symlink_to(outside)
                before = self.capture()
                self.assert_rejected(self.generate())
                self.assertEqual(before, self.capture())
                path.unlink(); path.write_bytes(payload); outside.unlink()

    def test_framework_schema_and_unknown_input_fields_are_rejected_without_writes(self):
        for name in ("tokens.json", "icons.json"):
            original = self.framework_source(name)
            for value in (True, 2, "1", None):
                with self.subTest(input=name, schema=value):
                    self.write_framework_source(name, {**original, "schemaVersion": value})
                    before = self.capture()
                    self.assert_rejected(self.generate()); self.assertEqual(before, self.capture())
            self.write_framework_source(name, {**original, "unsupported": "not silently ignored"})
            before = self.capture()
            self.assert_rejected(self.generate()); self.assertEqual(before, self.capture())
            self.write_framework_source(name, original)

    def test_product_palette_cannot_override_neutral_dimensions_or_change_role_set(self):
        original = self.source("tokens.json")
        invalid = [{**original, "numbers": {"FontBody": 99}},
                   {**original, "motionMilliseconds": {"Fast": 9}},
                   {**original, "colours": {**original["colours"], "Unknown": {"light": "#123456", "dark": "#123456"}}},
                   {**original, "colours": {key: value for key, value in original["colours"].items() if key != "OnAccent"}}]
        for value in invalid:
            self.write_source("tokens.json", value); before = self.capture()
            self.assert_rejected(self.generate()); self.assertEqual(before, self.capture())

    def test_product_aliases_cannot_replace_or_chain_canonical_geometry(self):
        original = self.source("icons.json")
        canonical = self.framework_source("icons.json")
        neutral_alias = next(iter(canonical["aliases"]))
        invalid = [{**original, "icons": {"home": {"paths": ["M 1,1 L 2,2"]}}},
                   {**original, "strokeWidth": 1},
                   {**original, "aliases": {"home": "profile"}},
                   {**original, "aliases": {neutral_alias: "home"}},
                   {**original, "aliases": {"product": neutral_alias}},
                   {**original, "aliases": {"product": "home", "chained": "product"}},
                   {**original, "aliases": {"unknown": "absent"}}]
        for value in invalid:
            self.write_source("icons.json", value); before = self.capture()
            self.assert_rejected(self.generate()); self.assertEqual(before, self.capture())

    def test_product_brushes_override_both_legacy_and_framework_roles_in_each_theme(self):
        self.assertEqual(0, self.generate().returncode)
        xml = ElementTree.parse(self.shared / "src/Aquavelle.Presentation/Themes/DesignTokens.axaml")
        namespaces = {"a": "https://github.com/avaloniaui"}
        key = "{http://schemas.microsoft.com/winfx/2006/xaml}Key"
        for theme in xml.getroot().find("a:ResourceDictionary.ThemeDictionaries", namespaces):
            mode = theme.attrib[key].lower()
            brushes = {brush.attrib[key]: brush.attrib["Color"] for brush in theme}
            for name, variants in self.source("tokens.json")["colours"].items():
                value = variants[mode]
                expected = "#" + value[7:] + value[1:7] if len(value) == 9 else value
                self.assertEqual(expected, brushes["Aqua" + name + "Brush"])
                self.assertEqual(expected, brushes["Innvt" + name + "Brush"])

    def test_combined_identity_changes_for_neutral_and_product_source_revisions(self):
        self.assertEqual(0, self.generate().returncode)
        output = self.shared / "web/design/metrics.generated.json"
        original = json.loads(output.read_text())
        overlay = self.shared / "design/tokens.json"
        overlay.write_bytes(overlay.read_bytes() + b"\n")
        self.assertEqual(0, self.generate().returncode)
        changed = json.loads(output.read_text())
        self.assertNotEqual(original["sourceSha256"], changed["sourceSha256"])
        self.assertEqual(original["frameworkSourceSha256"], changed["frameworkSourceSha256"])
        self.assertNotEqual(original["productSourceSha256"], changed["productSourceSha256"])
        neutral = self.framework / "design/tokens.json"
        neutral.write_bytes(neutral.read_bytes() + b"\n")
        self.assertEqual(0, self.generate().returncode)
        final = json.loads(output.read_text())
        self.assertNotEqual(changed["frameworkSourceSha256"], final["frameworkSourceSha256"])
        self.assertNotEqual(changed["sourceSha256"], final["sourceSha256"])


    def test_framework_duplicate_json_and_input_size_are_rejected_without_writes(self):
        source = self.framework / "design/tokens.json"
        original = source.read_bytes()
        tokens = self.framework_source("tokens.json")
        raw = json.dumps(tokens)
        marker = '"FontBody": ' + json.dumps(tokens["numbers"]["FontBody"])
        source.write_text(raw.replace(marker, marker + ", " + marker, 1))
        before = self.capture()
        result = self.generate(); self.assert_rejected(result)
        self.assertIn("Duplicate JSON key", result.stderr); self.assertEqual(before, self.capture())
        engine = self.framework / "scripts/design/design_engine.py"
        interpreted = self.fixture / "unexpected-engine-interpretation"
        engine.write_bytes(engine.read_bytes() + ("\nfrom pathlib import Path\nPath(" + repr(str(interpreted)) + ").write_text('must not execute')\n").encode())
        source.write_bytes(original + b" " * 1048576)
        before = self.capture()
        self.assert_rejected(self.generate()); self.assertEqual(before, self.capture())
        self.assertFalse(interpreted.exists())
        # A missing canonical identity marker also closes admission before the engine.
        source.write_bytes(original)
        (self.framework / "eng/Versions.props").unlink()
        before = self.capture()
        self.assert_rejected(self.generate()); self.assertEqual(before, self.capture())
        self.assertFalse(interpreted.exists())

    def test_product_alias_and_geometry_budgets_are_bounded(self):
        product = self.source("icons.json")
        self.write_source("icons.json", {**product, "aliases": {f"product-{index}": "home" for index in range(513)}})
        before = self.capture()
        self.assert_rejected(self.generate()); self.assertEqual(before, self.capture())
        self.write_source("icons.json", product)
        canonical = self.framework_source("icons.json")
        for paths in (["M 2,2 L 3,3"] * 17, ["M 2,2 " + "L 3,3 " * 2000]):
            self.write_framework_source("icons.json", {**canonical, "icons": {**canonical["icons"], "oversized": {"paths": paths}}})
            before = self.capture()
            self.assert_rejected(self.generate()); self.assertEqual(before, self.capture())


    def test_localization_backend_copies_exact_owner_bytes_and_check_reports_drift(self):
        self.assertEqual(0, self.generate().returncode)
        for name in ("policy.generated.mjs", "localization-runtime.mjs", "localization-runtime.d.mts"):
            self.assertEqual((self.framework / "web/localization" / name).read_bytes(),
                             (self.shared / "web/localization" / name).read_bytes())
        backend = self.shared / "web/localization/localization-runtime.mjs"
        backend.write_bytes(backend.read_bytes() + b"\n// stale consumer copy\n")
        before = self.capture()
        result = self.generate("--check")
        self.assertEqual(1, result.returncode, result.stderr)
        self.assertIn("Shared/web/localization/localization-runtime.mjs", json.loads(result.stdout)["changed"])
        self.assertEqual(before, self.capture())

    def test_localization_policy_mismatch_is_rejected_before_outputs(self):
        policy = self.framework / "web/localization/policy.generated.mjs"
        policy.write_bytes(policy.read_bytes() + b"\n// unmatched published policy\n")
        before = self.capture()
        self.assert_rejected(self.generate())
        self.assertEqual(before, self.capture())

    def test_last_localization_input_metadata_is_admitted_before_engine_body(self):
        engine = self.framework / "scripts/design/design_engine.py"
        sentinel = self.fixture / "engine-must-not-run"
        engine.write_bytes(engine.read_bytes() + ("\nfrom pathlib import Path\nPath(" + repr(str(sentinel)) + ").write_text('unexpected')\n").encode())
        declaration = self.framework / "web/localization/localization-runtime.d.mts"
        declaration.write_bytes(b" " * 1048577)
        before = self.capture()
        self.assert_rejected(self.generate())
        self.assertFalse(sentinel.exists())
        self.assertEqual(before, self.capture())



    def load_generator_fixture(self):
        self.assertNotIn("framework_root", sys.modules)
        module = types.ModuleType("fixture_current_design_generator")
        module.__file__ = str(self.script)
        exec(compile(self.script.read_bytes(), str(self.script), "exec"), module.__dict__)
        self.addCleanup(lambda: sys.modules.pop("framework_root", None))
        return module

    def test_repeated_generator_api_retains_genuine_starting_carrier_and_selector(self):
        with patch.object(sys, "dont_write_bytecode", True):
            generator = self.load_generator_fixture()
            initial = generator.load_framework_root_selector()
            with patch.object(generator.importlib.util, "spec_from_file_location", side_effect=AssertionError("Generator recreated starting carrier")) as load:
                self.assertIs(initial, generator.load_framework_root_selector())
                self.assertIs(initial, sys.modules["framework_root"])
                load.assert_not_called()

    def test_generator_observed_namespace_loss_refuses_even_after_same_object_restore(self):
        with patch.object(sys, "dont_write_bytecode", True):
            generator = self.load_generator_fixture()
            initial = generator.load_framework_root_selector()
            sys.modules.pop("framework_root")
            with patch.object(generator.importlib.util, "spec_from_file_location", side_effect=AssertionError("Generator reloaded lost selector")) as load:
                with self.assertRaisesRegex(ValueError, "deleted or replaced"):
                    generator.load_framework_root_selector()
                sys.modules["framework_root"] = initial
                with self.assertRaisesRegex(ValueError, "incomplete or failed"):
                    generator.load_framework_root_selector()
                load.assert_not_called()


if __name__ == "__main__":
    unittest.main()
