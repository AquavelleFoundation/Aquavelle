#!/usr/bin/env python3
"""Package an existing Desktop build as an unsigned macOS application."""

import argparse
import json
import os
from pathlib import Path
import plistlib
import shutil
import tempfile


PROFILES = {
    "production": ("Aquavelle.Platform.Desktop", "Aquavelle", "com.innvt.aquavelle"),
    "synthetic": ("Aquavelle.Synthetic.Desktop", "Aquavelle Synthetic Preview", "com.innvt.aquavelle.synthetic-preview"),
}
APP_ROOT = Path(__file__).resolve().parents[1]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--input", type=Path, required=True,
                        help="Existing macOS Desktop build or publish directory")
    parser.add_argument("--profile", choices=tuple(PROFILES), default="production",
                        help="Explicit head/package identity; synthetic never selects production storage")
    parser.add_argument("--output", type=Path,
                        help="New bundle path (defaults to the selected profile name)")
    parser.add_argument("--dotnet-root", type=Path,
                        help="Runtime directory for a framework-dependent development build")
    parser.add_argument("--release-channel", choices=("development", "pilot", "synthetic"),
                        help="Descriptive package channel only; does not select storage or certify release readiness")
    parser.add_argument("--require-notices", action="store_true",
                        help="Verify staged Licences/ files and non-empty Licences/third-party/ exist before bundling")
    args = parser.parse_args()
    app_name, display_name, bundle_identifier = PROFILES[args.profile]
    channel = args.release_channel or ("synthetic" if args.profile == "synthetic" else "development")
    if (args.profile == "synthetic") != (channel == "synthetic"):
        parser.error("The synthetic head requires its own synthetic channel; production channels cannot be relabelled.")
    source = args.input.absolute()
    output = (args.output or APP_ROOT / f"bin/macos/{display_name}.app").absolute()
    if source.is_symlink() or not source.is_dir():
        parser.error("Input must be an ordinary Desktop output directory.")
    source = source.resolve()
    if output.suffix != ".app" or output.exists() or output.is_symlink():
        parser.error("Output must be a new .app path; existing bundles are preserved.")
    if output.resolve().is_relative_to(source):
        parser.error("Output must be outside the input directory.")
    for path in source.rglob("*"):
        if path.is_symlink() or not (path.is_dir() or path.is_file()):
            parser.error("Input contains a symlink or unsupported file type.")
        if path.is_dir() and path.suffix == ".app":
            parser.error("Input must not contain another application bundle.")
    # Cross-builds can place another app output directly beneath this output.
    excluded_outputs = {
        child.name for child in source.iterdir()
        if child.is_dir() and child.name != "runtimes"
        and any((child / f"{head}.deps.json").is_file()
                and (child / f"{head}.runtimeconfig.json").is_file()
                for head, _display, _identifier in PROFILES.values())
    }
    for name in [app_name, f"{app_name}.deps.json", f"{app_name}.runtimeconfig.json", "aquavelle.icns"]:
        if not (source / name).is_file():
            parser.error(f"Desktop output is missing {name}.")
    if not os.access(source / app_name, os.X_OK):
        parser.error("Desktop apphost is not executable.")
    with (source / app_name).open("rb") as stream:
        if stream.read(4) not in {b"\xcf\xfa\xed\xfe", b"\xfe\xed\xfa\xcf", b"\xca\xfe\xba\xbe", b"\xca\xfe\xba\xbf"}:
            parser.error("Desktop apphost must be a macOS Mach-O executable.")
    with (source / f"{app_name}.deps.json").open(encoding="utf-8") as stream:
        dependencies = json.load(stream)
    versions = [key.split("/", 1)[1] for key in dependencies["libraries"]
                if key.startswith(f"{app_name}/")]
    if len(versions) != 1:
        parser.error("Desktop dependency metadata must identify one application version.")
    if args.profile == "synthetic":
        if any(key.startswith("Aquavelle.Infrastructure/") or key.startswith("Aquavelle.Platform.Desktop/")
               for key in dependencies["libraries"]):
            parser.error("Synthetic output must not contain the production Desktop/Infrastructure dependency graph.")
    for other, _display, _identifier in PROFILES.values():
        if other != app_name and any((source / name).exists() for name in
                (other, f"{other}.deps.json", f"{other}.runtimeconfig.json")):
            parser.error("Desktop input must not mix different head entry outputs.")
    source_version = versions[0]
    version = source_version.split("-", 1)[0].split("+", 1)[0]
    if len(version.split(".")) != 3 or not all(part.isdigit() for part in version.split(".")):
        parser.error("Application version must have three numeric components for macOS.")
    info = {
        "CFBundleIdentifier": bundle_identifier,
        "CFBundleName": display_name,
        "CFBundleDisplayName": display_name,
        "CFBundleExecutable": app_name,
        "CFBundlePackageType": "APPL",
        "CFBundleShortVersionString": version,
        "CFBundleVersion": version,
        "AquavelleSourceVersion": source_version,
        "AquavelleReleaseChannel": channel,
        "CFBundleIconFile": "aquavelle.icns",
        "NSHighResolutionCapable": True,
    }
    if args.profile == "synthetic":
        info["AquavellePackageProfile"] = "synthetic"
        info["AquavelleSyntheticPreview"] = True
        info["AquavelleDataPersistence"] = "memory-only-lost-on-close"
    if args.dotnet_root is not None:
        runtime = args.dotnet_root.resolve()
        if not (runtime / "dotnet").is_file() or not os.access(runtime / "dotnet", os.X_OK):
            parser.error("The supplied .NET runtime directory has no executable dotnet.")
        info["LSEnvironment"] = {"DOTNET_ROOT": str(runtime), "DOTNET_ROOT_ARM64": str(runtime)}
    if args.require_notices:
        verify_staged_notices(source, parser)
    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix=".aquavelle-package-", dir=output.parent) as temporary:
        bundle = Path(temporary) / output.name
        contents = bundle / "Contents"
        shutil.copytree(source, contents / "MacOS", ignore=lambda directory, _names:
                        excluded_outputs if Path(directory) == source else set())
        resources = contents / "Resources"
        resources.mkdir()
        shutil.move(contents / "MacOS/aquavelle.icns", resources / "aquavelle.icns")
        with (contents / "Info.plist").open("xb") as stream:
            plistlib.dump(info, stream)
        if output.exists() or output.is_symlink():
            parser.error("Output appeared during packaging; it was preserved.")
        bundle.rename(output)
    if excluded_outputs:
        print("Excluded nested Desktop build outputs: " + ", ".join(sorted(excluded_outputs)))
    print(output)


def verify_staged_notices(source: Path, parser: argparse.ArgumentParser) -> None:
    """Fail closed unless required Licences/ files and third-party texts are staged."""
    required_files = (
        "Licences/LICENSE",
        "Licences/NOTICE",
        "Licences/THIRD_PARTY_NOTICES.md",
        "Licences/framework/NOTICE",
    )
    for rel_path in required_files:
        candidate = source / rel_path
        if not candidate.is_file():
            parser.error(f"Desktop output is missing required notice file {rel_path}.")
    third_party_dir = source / "Licences/third-party"
    if not third_party_dir.is_dir() or not any(item.is_file() for item in third_party_dir.rglob("*")):
        parser.error("Desktop output is missing non-empty Licences/third-party/ directory.")


if __name__ == "__main__":
    main()
