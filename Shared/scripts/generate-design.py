#!/usr/bin/env python3
# SPDX-License-Identifier: MPL-2.0
# Copyright Aquavelle contributors
"""Generate checked-in native/web design adapters from the public canonical source."""

import argparse
import importlib.util
import os
import stat
import types
import hashlib
import json
import math
import re
import sys
import struct
from pathlib import Path
from urllib.parse import urlsplit
from xml.etree import ElementTree

SHARED = Path(__file__).resolve().parents[1]
ROOT = SHARED.parent
FRAMEWORK_INPUTS = ("scripts/design/design_engine.py", "design/tokens.json", "design/icons.json",
    "src/Innvt.Framework.Core/Localization/localization.policy.json", "web/localization/policy.generated.mjs",
    "web/localization/localization-runtime.mjs", "web/localization/localization-runtime.d.mts",
    "src/Innvt.Framework.Core/Localization/common.original.en.json", "web/localization/common.generated.mjs",
    "src/Innvt.Framework.Core/Localization/sources/cldr-46-scriptMetadata.txt", "LICENSES/Unicode-3.0.txt")
_FRAMEWORK_LAUNCHER = None
_FRAMEWORK_LAUNCHER_LOAD_STARTED = False
_FRAMEWORK_LAUNCHER_LOAD_COMPLETE = False


def ordinary(path, directory=False):
    path = Path(path)
    for entry in (path, *path.parents):
        info = entry.lstat()
        if stat.S_ISLNK(info.st_mode) or (entry != path and not stat.S_ISDIR(info.st_mode)):
            raise ValueError("Framework inputs require ordinary self-contained ancestors")
    info = path.lstat()
    if not (stat.S_ISDIR(info.st_mode) if directory else stat.S_ISREG(info.st_mode)):
        raise ValueError("Framework input has an unsupported type")
    return info


def load_framework_root_selector():
    """Retain this caller's genuine starting carrier, then its initial selector."""
    global _FRAMEWORK_LAUNCHER, _FRAMEWORK_LAUNCHER_LOAD_STARTED, _FRAMEWORK_LAUNCHER_LOAD_COMPLETE
    if _FRAMEWORK_LAUNCHER_LOAD_STARTED:
        if not _FRAMEWORK_LAUNCHER_LOAD_COMPLETE or _FRAMEWORK_LAUNCHER is None:
            raise ValueError("Earlier App launcher load is incomplete or failed; no retry")
        launcher = _FRAMEWORK_LAUNCHER
    else:
        _FRAMEWORK_LAUNCHER_LOAD_STARTED = True
        path = SHARED / "scripts/innvt-public-source.py"
        spec = importlib.util.spec_from_file_location("aquavelle_installed_framework_launcher", path)
        if spec is None or spec.loader is None:
            raise ValueError("The installed App launcher is unavailable")
        launcher = importlib.util.module_from_spec(spec)
        _FRAMEWORK_LAUNCHER = launcher
        spec.loader.exec_module(launcher)
        _FRAMEWORK_LAUNCHER_LOAD_COMPLETE = True
    selector = launcher.load_installed_framework()
    if not callable(getattr(selector, "resolve_framework_root", None)):
        raise ValueError("Installed Framework selector lacks its admitted API")
    return selector


def resolve_framework_root(explicit=None):
    # The generator retains its absolute-only CLI contract, including raw empty input.
    if explicit is not None and not Path(explicit).is_absolute():
        raise ValueError("--framework-root requires an absolute ordinary root")
    configured = explicit if explicit is not None else os.environ.get("INNVT_FRAMEWORK_ROOT")
    included = ROOT / "Dependencies/InnvtFramework"
    fallback = ROOT.parent.parent / "Framework"
    selector = load_framework_root_selector()
    inputs = FRAMEWORK_INPUTS
    root = selector.resolve_framework_root(explicit_root=configured,
        included_roots=(included,), fallback_root=fallback, required_markers=inputs)
    # All selected design-input metadata/size checks precede engine or input bodies.
    # Initial installed-code trust is distinct from selected design-input admission.
    ordinary(root, directory=True)
    for relative in inputs:
        info = ordinary(root / relative)
        if info.st_size > 1048576:
            raise ValueError("Framework design input exceeds its source bound")
    return root


def load_framework(explicit=None):
    global ENGINE, FRAMEWORK_ROOT, FRAMEWORK_SOURCE_BYTES, colour, number, literal, shape
    FRAMEWORK_ROOT = resolve_framework_root(explicit)
    # Complete selected metadata admission precedes every captured input body.
    FRAMEWORK_SOURCE_BYTES = {}
    for relative in FRAMEWORK_INPUTS:
        path = FRAMEWORK_ROOT / relative
        before = ordinary(path)
        with os.fdopen(os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK), "rb") as source_file:
            opened = os.fstat(source_file.fileno())
            if not stat.S_ISREG(opened.st_mode) or (before.st_dev, before.st_ino) != (opened.st_dev, opened.st_ino):
                raise ValueError("Framework input identity changed")
            raw = source_file.read(1048577)
        if len(raw) > 1048576:
            raise ValueError("Framework input exceeds its source bound")
        FRAMEWORK_SOURCE_BYTES[relative] = raw
    engine_path = FRAMEWORK_ROOT / "scripts/design/design_engine.py"
    source = FRAMEWORK_SOURCE_BYTES["scripts/design/design_engine.py"]
    ENGINE = types.ModuleType("innvt_design_engine")
    ENGINE.__file__ = str(engine_path)
    exec(compile(source, str(engine_path), "exec"), ENGINE.__dict__)
    for name in ("colour", "number", "literal", "shape"):
        globals()[name] = getattr(ENGINE, name)
    return hashlib.sha256(source).hexdigest()


def localization_outputs():
    policy_path = "src/Innvt.Framework.Core/Localization/localization.policy.json"
    policy, source_hash = ENGINE.load_json(FRAMEWORK_ROOT / policy_path, "Framework localization policy")
    if source_hash != hashlib.sha256(FRAMEWORK_SOURCE_BYTES[policy_path]).hexdigest():
        raise ValueError("Framework localization policy identity changed")
    ENGINE.validate_script_direction_sources(policy["scriptDirection"],
        FRAMEWORK_SOURCE_BYTES["src/Innvt.Framework.Core/Localization/sources/cldr-46-scriptMetadata.txt"],
        FRAMEWORK_SOURCE_BYTES["LICENSES/Unicode-3.0.txt"])
    expected = ENGINE.render_localization_policy(policy, source_hash)["browser"].encode("utf-8")
    if FRAMEWORK_SOURCE_BYTES["web/localization/policy.generated.mjs"] != expected:
        raise ValueError("Framework browser localization policy does not match its canonical source")
    common_path = "src/Innvt.Framework.Core/Localization/common.original.en.json"
    common, common_hash = ENGINE.load_json(FRAMEWORK_ROOT / common_path, "Framework common original")
    if common_hash != hashlib.sha256(FRAMEWORK_SOURCE_BYTES[common_path]).hexdigest():
        raise ValueError("Framework common original identity changed")
    expected_common = ENGINE.render_common_localization(common, common_hash, policy)["browser"].encode("utf-8")
    if FRAMEWORK_SOURCE_BYTES["web/localization/common.generated.mjs"] != expected_common:
        raise ValueError("Framework browser common data does not match its canonical source")
    return {SHARED / "web/localization" / name: FRAMEWORK_SOURCE_BYTES["web/localization/" + name]
        for name in ("policy.generated.mjs", "localization-runtime.mjs", "localization-runtime.d.mts", "common.generated.mjs")}


def load_source(name):
    return ENGINE.load_json(SHARED / "design" / name, name)


def combined_identity(*hashes):
    return hashlib.sha256(json.dumps(list(hashes), separators=(",", ":")).encode()).hexdigest()


def metrics_facade(tokens, source_hash, provenance):
    lines = ["// SPDX-License-Identifier: MPL-2.0", "// Copyright Aquavelle contributors",
             f"// Innvt canonical inputs SHA-256 {source_hash}; {provenance}", "#nullable enable",
             "namespace Aquavelle.Presentation.Design;", "", "public static class DesignMetrics", "{"]
    for name in tokens["numbers"]:
        lines.append(f"    public const double {name} = global::Innvt.Framework.Design.DesignMetrics.{name};")
    lines.extend(["", "    public static class Motion", "    {"])
    for name in tokens["motionMilliseconds"]:
        lines.append(f"        public static readonly global::System.TimeSpan {name} = global::Innvt.Framework.Design.DesignMetrics.Motion.{name};")
    return "\n".join(lines + ["    }", "}", ""])


def icon_facade(icons, product, source_hash, provenance):
    lines = ["// SPDX-License-Identifier: MPL-2.0", "// Copyright Aquavelle contributors",
             f"// Innvt canonical inputs SHA-256 {source_hash}; {provenance}", "#nullable enable",
             "using System.Collections.ObjectModel;", "namespace Aquavelle.Presentation.Design;", "",
             "public static class IconGeometry", "{"]
    for name in ("Width", "Height", "StrokeWidth"):
        lines.append(f"    public const double {name} = global::Innvt.Framework.Design.IconGeometry.{name};")
    lines.extend(["    public static IReadOnlyDictionary<string, string> Data => global::Innvt.Framework.Design.IconGeometry.Data;",
                  "    public static IReadOnlyDictionary<string, string> Aliases { get; } = CreateAliases();",
                  "    private static IReadOnlyDictionary<string, string> CreateAliases()", "    {",
                  "        var aliases = new Dictionary<string, string>(StringComparer.Ordinal);",
                  "        foreach (var item in global::Innvt.Framework.Design.IconGeometry.Aliases) aliases.Add(item.Key, item.Value);"])
    for name, target in product["aliases"].items():
        lines.append(f"        aliases.Add({json.dumps(name)}, {json.dumps(target)});")
    lines.extend(["        return new ReadOnlyDictionary<string, string>(aliases);", "    }", "",
                  "    public static string Get(string id)", "    {", "        ArgumentNullException.ThrowIfNull(id);",
                  "        return global::Innvt.Framework.Design.IconGeometry.Get(Aliases.TryGetValue(id, out var canonical) ? canonical : id);", "    }", "",
                  "    public static bool TryGet(string? id,", "        [global::System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? data)", "    {",
                  "        return global::Innvt.Framework.Design.IconGeometry.TryGet(id is not null && Aliases.TryGetValue(id, out var canonical) ? canonical : id, out data);",
                  "    }", "}", ""])
    return "\n".join(lines)


def token_outputs(canonical, product, canonical_hash, product_hash, engine_hash):
    tokens = ENGINE.merge_tokens(canonical, product)
    source_hash = combined_identity(canonical_hash, product_hash, engine_hash)
    rendered = ENGINE.render_tokens(tokens, source_hash, resource_prefix="Aqua", css_prefix="aqua", namespace="Aquavelle.Presentation.Design")
    # Product brushes override the neutral base theme in the same theme dictionary.
    xaml = rendered["xaml"].splitlines()
    adapted = []
    for line in xaml:
        adapted.append(line)
        if '<SolidColorBrush x:Key="Aqua' in line:
            adapted.append(line.replace('x:Key="Aqua', 'x:Key="Innvt', 1))
    provenance = f"Framework tokens {canonical_hash}; product palette {product_hash}; engine {engine_hash}"
    metrics = json.loads(rendered["browserMetrics"])
    metrics.update(frameworkSourceSha256=canonical_hash, productSourceSha256=product_hash, engineSourceSha256=engine_hash)
    return {
        SHARED / "web/styles/design-tokens.css": rendered["css"],
        SHARED / "src/Aquavelle.Presentation/Themes/DesignTokens.axaml": "\n".join(adapted) + "\n",
        SHARED / "src/Aquavelle.Presentation/Design/DesignMetrics.g.cs": metrics_facade(canonical, source_hash, provenance),
        SHARED / "web/design/metrics.generated.json": json.dumps(metrics, indent=2) + "\n",
    } | launch_palette_outputs(tokens["colours"], source_hash)


def icon_outputs(canonical, product, canonical_hash, product_hash, engine_hash):
    icons = ENGINE.merge_icons(canonical, product)
    source_hash = combined_identity(canonical_hash, product_hash, engine_hash)
    rendered = ENGINE.render_icons(icons, source_hash)
    browser = json.loads(rendered["browser"])
    browser.update(frameworkSourceSha256=canonical_hash, productSourceSha256=product_hash, engineSourceSha256=engine_hash)
    provenance = f"Framework icons {canonical_hash}; product aliases {product_hash}; engine {engine_hash}"
    return {SHARED / "src/Aquavelle.Presentation/Design/IconGeometry.g.cs": icon_facade(icons, product, source_hash, provenance),
            SHARED / "web/design/icons.generated.json": json.dumps(browser, indent=2) + "\n"}


def svg_values(value, count, label):
    if not isinstance(value, str) or not value.strip() or re.search(r",\s*,|^[\s]*,|,[\s]*$", value):
        raise ValueError(f"Invalid {label}")
    pieces = re.split(r"[\s,]+", value.strip())
    if count is not None and len(pieces) != count:
        raise ValueError(f"Invalid {label} value count")
    result = []
    for piece in pieces:
        if not re.fullmatch(r"[+\-]?(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+)(?:[eE][+\-]?[0-9]+)?", piece):
            raise ValueError(f"Invalid {label} numeric content")
        value = float(piece)
        if abs(value) >= 10000 or not math.isfinite(value):
            raise ValueError(f"Invalid {label} coordinate")
        result.append(value)
    return result


def launch_palette_outputs(colours, source_hash):
    """Static OS launch colours use the existing canonical background/text only."""
    for name in ("Background", "Text"):
        if name not in colours or any(len(colour(value)) != 7 for value in colours[name].values()):
            raise ValueError("Native launch background/text need opaque canonical RGB colours")
    outputs = {}
    for mode, directory in (("light", "values"), ("dark", "values-night")):
        outputs[SHARED / "native/android" / directory / "colors.xml"] = (
            '<!-- SPDX-License-Identifier: MPL-2.0 -->\n<!-- Copyright Aquavelle contributors. -->\n'
            f'<!-- Generated by Shared/scripts/generate-design.py; source SHA-256 {source_hash}. -->\n'
            '<resources>\n'
            f'  <color name="splash_background">{colours["Background"][mode]}</color>\n'
            '</resources>\n'
        )
    info = {"author": f"Aquavelle contributors; tokens SHA-256 {source_hash}", "version": 1}
    catalog = SHARED / "native/ios/LaunchPalette.xcassets"
    outputs[catalog / "Contents.json"] = json.dumps({"info": info}, indent=2) + "\n"
    for name in ("Background", "Text"):
        variants = []
        for mode in ("light", "dark"):
            value = colours[name][mode]
            item = {"idiom": "universal", "color": {"color-space": "srgb", "components": {
                "red": "0x" + value[1:3].upper(), "green": "0x" + value[3:5].upper(),
                "blue": "0x" + value[5:7].upper(), "alpha": "1.000"}}}
            if mode == "dark":
                item["appearances"] = [{"appearance": "luminosity", "value": "dark"}]
            variants.append(item)
        outputs[catalog / f"AquavelleLaunch{name}.colorset/Contents.json"] = json.dumps(
            {"colors": variants, "info": info}, indent=2) + "\n"
    return outputs


def brand_outputs(raw):
    """Adapt the original SVG's supported primitives without redesigning its artwork."""
    document = ElementTree.fromstring(raw)
    ns = "{http://www.w3.org/2000/svg}"
    if document.tag != ns + "svg":
        raise ValueError("The brand source must be a namespaced SVG")
    shape(document.attrib, {"viewBox"}, {"role", "aria-label"}, "brand root")
    viewbox = svg_values(document.attrib["viewBox"], 4, "brand viewBox")
    if viewbox[2] <= 0 or viewbox[3] <= 0:
        raise ValueError("Brand viewBox dimensions must be positive")
    children = list(document)
    if not children or children[0].tag != ns + "defs" or children[0].attrib:
        raise ValueError("Brand gradients must be declared in the initial defs element")
    gradients = []
    gradient_ids = set()
    for gradient in children[0]:
        if gradient.tag != ns + "linearGradient":
            raise ValueError("Unsupported brand gradient primitive")
        shape(gradient.attrib, {"id", "gradientUnits", "x1", "y1", "x2", "y2"}, set(), "brand gradient")
        identifier = gradient.attrib["id"]
        if not re.fullmatch(r"[A-Za-z][A-Za-z0-9]*", identifier) or identifier in gradient_ids:
            raise ValueError("Brand gradients need unique supported IDs")
        if gradient.attrib["gradientUnits"] != "userSpaceOnUse":
            raise ValueError("Brand gradients must retain userSpaceOnUse coordinates")
        vector = [svg_values(gradient.attrib[key], 1, "brand gradient")[0] for key in ("x1", "y1", "x2", "y2")]
        stops = []
        for stop in gradient:
            if stop.tag != ns + "stop" or list(stop):
                raise ValueError("Unsupported brand gradient stop")
            shape(stop.attrib, {"offset", "stop-color"}, set(), "brand stop")
            offset = svg_values(stop.attrib["offset"], 1, "brand stop")[0]
            if not 0 <= offset <= 1 or (stops and offset < stops[-1][0]):
                raise ValueError("Brand stop offsets must be ordered within zero and one")
            stops.append((offset, colour(stop.attrib["stop-color"], native=True)))
        if len(stops) < 2:
            raise ValueError("Every brand gradient needs its original stop sequence")
        gradient_ids.add(identifier)
        gradients.append((identifier, vector, stops))
    polygons = []
    for polygon in children[1:]:
        if polygon.tag != ns + "polygon" or list(polygon):
            raise ValueError("Unsupported brand drawing primitive")
        shape(polygon.attrib, {"points", "fill"}, set(), "brand polygon")
        points = svg_values(polygon.attrib["points"], None, "brand polygon")
        if len(points) < 6 or len(points) % 2:
            raise ValueError("Brand polygons need complete coordinate pairs")
        match = re.fullmatch(r"url\(#([A-Za-z][A-Za-z0-9]*)\)", polygon.attrib["fill"])
        if not match or match[1] not in gradient_ids:
            raise ValueError("Brand polygon references an unknown gradient")
        pairs = [f"{literal(points[i])},{literal(points[i + 1])}" for i in range(0, len(points), 2)]
        polygons.append(("M " + " L ".join(pairs) + " Z", match[1]))
    if not gradients or not polygons:
        raise ValueError("The brand source must include gradients and polygons")
    source_hash = hashlib.sha256(raw).hexdigest()
    native = ["// SPDX-License-Identifier: MPL-2.0", "// Copyright Aquavelle contributors", f"// Generated from the exact canonical SVG; source SHA-256 {source_hash}.",
              "#nullable enable", "namespace Aquavelle.Presentation.Design;", "",
              "public sealed record BrandGradientStop(double Offset, string Colour);",
              "public sealed record BrandLinearGradient(string Id, double X1, double Y1, double X2, double Y2,",
              "    IReadOnlyList<BrandGradientStop> Stops);",
              "public sealed record BrandPolygon(string Data, string GradientId);", "",
              "public static class BrandMarkGeometry", "{", f'    public const string SourceSha256 = "{source_hash}";']
    for name, value in zip(("ViewBoxX", "ViewBoxY", "Width", "Height"), viewbox):
        native.append(f"    public const double {name} = {literal(value)};")
    native.extend(["", "    public static IReadOnlyList<BrandLinearGradient> Gradients { get; }",
                   "        = Array.AsReadOnly(new BrandLinearGradient[]", "    {"])
    for identifier, vector, stops in gradients:
        native.append("        new(" + json.dumps(identifier) + ", " + ", ".join(literal(v) for v in vector) + ",")
        native.append("            Array.AsReadOnly(new BrandGradientStop[] { " + ", ".join(
            "new(" + literal(offset) + ", " + json.dumps(value) + ")" for offset, value in stops) + " })),")
    native.extend(["    });", "", "    public static IReadOnlyList<BrandPolygon> Polygons { get; }",
                   "        = Array.AsReadOnly(new BrandPolygon[]", "    {"])
    for path, identifier in polygons:
        native.append("        new(" + json.dumps(path) + ", " + json.dumps(identifier) + "),")
    native.extend(["    });", "}", ""])
    return {SHARED / "src/Aquavelle.Presentation/Design/BrandMarkGeometry.g.cs": "\n".join(native),
            SHARED / "web/brand/aquavelle-mark.svg": raw}


def locale_outputs():
    source = SHARED / "locale-packs/reference/website.en.json"
    if any(path.is_symlink() for path in (source, *source.parents)) or not source.is_file():
        raise ValueError("The public Website reference catalogue must be an ordinary file")
    raw = source.read_bytes()
    if len(raw) > 1048576:
        raise ValueError("The reference catalogue exceeds its source bound")
    def unique_object(pairs):
        result = {}
        for key, value in pairs:
            if key in result:
                raise ValueError("Duplicate reference catalogue key")
            result[key] = value
        return result
    catalog = json.loads(raw, object_pairs_hook=unique_object)
    shape(catalog, {"schemaVersion", "target", "languageTag", "messages", "plurals", "pluralRules"}, set(), "reference catalogue")
    english_rule = [{"category": "one", "anyOf": [[{"modulo": 0, "minimum": 1, "maximum": 1, "negate": False}]]}]
    if type(catalog["schemaVersion"]) is not int or catalog["schemaVersion"] != 1 or catalog["target"] != "website" or catalog["languageTag"] != "en" or catalog["pluralRules"] != english_rule:
        raise ValueError("The reference catalogue requires the original English integer rule")
    for name, resources in (("messages", catalog["messages"]), ("plurals", catalog["plurals"])):
        if not isinstance(resources, dict) or not resources or len(resources) > (2000 if name == "messages" else 200):
            raise ValueError("Reference resources exceed their supported bounds")
        for key, value in resources.items():
            if not re.fullmatch(r"[A-Za-z0-9._-]{1,160}", key):
                raise ValueError("Invalid reference resource key")
            if name == "plurals":
                shape(value, {"forms"}, set(), "plural reference")
                forms = value["forms"]
                if not isinstance(forms, dict) or set(forms) != {"one", "other"}:
                    raise ValueError("English plurals require one and other forms")
                values = forms.values()
            else:
                values = [value]
            if any(not isinstance(text, str) or len(text.encode("utf-8")) > 8192 or not text.strip() for text in values):
                raise ValueError("Invalid reference resource value")
    if catalog["messages"].keys() & catalog["plurals"].keys():
        raise ValueError("Reference message and plural keys must be distinct")
    return {SHARED / "web/localization/website.en.generated.json": json.dumps({"sourceSha256": hashlib.sha256(raw).hexdigest(), **catalog}, indent=2, ensure_ascii=False) + "\n"}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check", action="store_true", help="Report drift without modifying outputs")
    parser.add_argument("--import-brand", action="store_true", help="Explicitly import the preserved outer Logo SVG into the source-export tree")
    parser.add_argument("--website-root", type=Path, help="Explicit existing private Website root to receive canonical web adapters; omitted in public builds")
    parser.add_argument("--framework-root", help="Absolute ordinary Innvt Framework root; otherwise INNVT_FRAMEWORK_ROOT, included dependency, then organization checkout")
    args = parser.parse_args()
    engine_hash = load_framework(args.framework_root)
    master_path = SHARED / "design/brand/aquavelle-mark.svg"
    if any(path.is_symlink() for path in (master_path, *master_path.parents)):
        raise ValueError("The local brand source must be an ordinary self-contained file")
    if args.import_brand:
        if args.check:
            raise ValueError("--check cannot import or write brand sources")
        original = ROOT.parent / "Logo/Aquavelle.svg"
        if not original.is_file():
            raise ValueError("Original brand master is missing; import requires the preserved outer Logo SVG")
        master = original.read_bytes()
    else:
        if not master_path.is_file():
            raise ValueError("Imported brand source is missing; run --import-brand with the preserved original available")
        master = master_path.read_bytes()
    tokens, token_hash = load_source("tokens.json")
    icons, icon_hash = load_source("icons.json")
    canonical_tokens, canonical_token_hash = ENGINE.load_json(FRAMEWORK_ROOT / "design/tokens.json", "Framework tokens")
    canonical_icons, canonical_icon_hash = ENGINE.load_json(FRAMEWORK_ROOT / "design/icons.json", "Framework icons")
    outputs = token_outputs(canonical_tokens, tokens, canonical_token_hash, token_hash, engine_hash) | brand_outputs(master) | icon_outputs(canonical_icons, icons, canonical_icon_hash, icon_hash, engine_hash) | locale_outputs() | localization_outputs()
    release_path = SHARED / "release/readiness.json"
    if release_path.is_file():
        if any(part.is_symlink() for part in (release_path, *release_path.parents)):
            raise ValueError("Release metadata cannot follow a symbolic link")
        release = json.loads(release_path.read_bytes())
        # The manifest covers this adapter: its own operational digest stays only in readiness.
        fields = ("schemaVersion", "codingComplete", "sourceVersion", "sourceRepository", "sourceArchive", "license")
        if release.get("schemaVersion") != 1 or type(release.get("codingComplete")) is not bool or not isinstance(release.get("sourceVersion"), str) or release.get("license") != "MPL-2.0":
            raise ValueError("Release metadata must match the root-managed public source contract")
        for field in ("sourceRepository", "sourceArchive"):
            if release.get(field) is not None:
                if not isinstance(release[field], str):
                    raise ValueError("Public source links must be HTTPS URLs")
                parsed = urlsplit(release[field])
                if parsed.scheme != "https" or not parsed.hostname or parsed.username or parsed.password or parsed.fragment or any(ord(char) < 33 for char in release[field]):
                    raise ValueError("Published source URLs require explicit HTTPS destinations")
        outputs[SHARED / "web/design/release.generated.json"] = json.dumps({field: release.get(field) for field in fields}, indent=2) + "\n"
    scenes_path = SHARED / "design/welcome/scenes.json"
    if scenes_path.is_file():
        scenes, _ = load_source("welcome/scenes.json")
        scene_names = ("water-garden", "wetland", "forest-stream", "urban-garden", "mangrove", "marine")
        entries = scenes.get("scenes")
        if type(scenes.get("schemaVersion")) is not int or scenes["schemaVersion"] != 1 or not isinstance(entries, list) or len(entries) != len(scene_names) or any(not isinstance(entry, dict) for entry in entries) or [entry.get("id") for entry in entries] != list(scene_names):
            raise ValueError("Welcome metadata must describe the exact ordered six-scene set")
        for name in scene_names:
            source = SHARED / "design/welcome" / (name + ".png")
            if source.is_symlink() or not source.is_file():
                raise ValueError("The packaged welcome scene set must be complete and self-contained")
            raw = source.read_bytes()
            entry = next(entry for entry in entries if entry["id"] == name)
            if len(raw) < 24 or raw[:8] != b"\x89PNG\r\n\x1a\n" or entry.get("file") != source.name or entry.get("bytes") != len(raw) or entry.get("sha256") != hashlib.sha256(raw).hexdigest() or struct.unpack(">II", raw[16:24]) != (entry.get("width"), entry.get("height")):
                raise ValueError("Welcome bytes, dimensions and provenance must match their canonical metadata")
            outputs[SHARED / "web/welcome" / source.name] = raw
        outputs[SHARED / "web/welcome/scenes.json"] = json.dumps(scenes, indent=2) + "\n"
    obsolete = [SHARED / "src/Aquavelle.Presentation/Companion/CompanionGeometry.g.cs"]
    if args.website_root is not None:
        website = args.website_root
        if not website.is_absolute() or not website.is_dir() or not (website / "package.json").is_file():
            raise ValueError("--website-root must name an absolute existing Website source directory")
        mirrors = {"styles/design-tokens.css": "src/styles/design-tokens.css",
                   "design/metrics.generated.json": "src/design/metrics.generated.json",
                   "design/icons.generated.json": "src/design/icons.generated.json",
                   "brand/aquavelle-mark.svg": "public/brand/aquavelle-mark.svg",
                   "localization/website.en.generated.json": "src/design/website.en.generated.json",
                   "localization/policy.generated.mjs": "src/design/localization/policy.generated.mjs",
                   "localization/localization-runtime.mjs": "src/design/localization/localization-runtime.mjs",
                   "localization/localization-runtime.d.mts": "src/design/localization/localization-runtime.d.mts",
                   "localization/common.generated.mjs": "src/design/localization/common.generated.mjs"}
        if SHARED / "web/design/release.generated.json" in outputs:
            mirrors["design/release.generated.json"] = "src/design/release.generated.json"
        for source, destination in mirrors.items():
            outputs[website / destination] = outputs[SHARED / "web" / source]
        for source in list(outputs):
            if source.parent == SHARED / "web/welcome":
                outputs[website / "public/welcome" / source.name] = outputs[source]
        obsolete.extend([website / "public/brand/aquavelle-companion.svg", website / "src/design/companion.generated.json"])
    for path in [*outputs, *obsolete]:
        if any(parent.is_symlink() for parent in (path, *path.parents)) or (path.exists() and not path.is_file()):
            raise ValueError(f"Generated output is not an ordinary self-contained file: {path}")
    if args.import_brand:
        master_path.parent.mkdir(parents=True, exist_ok=True)
        master_path.write_bytes(master)
    drift = []
    for path, content in outputs.items():
        raw = content.encode("utf-8") if isinstance(content, str) else content
        if not path.is_file() or path.read_bytes() != raw:
            drift.append(str(path.relative_to(ROOT)) if path.is_relative_to(ROOT) else str(path))
            if not args.check:
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_bytes(raw)
    for path in obsolete:
        if path.exists():
            drift.append(str(path.relative_to(ROOT)) if path.is_relative_to(ROOT) else str(path))
            if not args.check:
                path.unlink()
    print(json.dumps({"mode": "check" if args.check else "generate", "outputs": len(outputs), "changed": drift}))
    return 1 if args.check and drift else 0


if __name__ == "__main__":
    try:
        sys.exit(main())
    except (ValueError, KeyError, OSError, json.JSONDecodeError, ElementTree.ParseError) as error:
        print(f"Design generation failed: {error}", file=sys.stderr)
        sys.exit(2)
