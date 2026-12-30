#!/usr/bin/env python3
# SPDX-License-Identifier: MPL-2.0
# Copyright Aquavelle contributors.
"""Prepare and exec one genuine native watchOS build, or inspect its existing product.

No managed watch TFM, SDK selection mutation or installation. Paired Simulator
staging is explicit and uses only the original settled native product and owned
iOS build output; device/IPA/archive support remains a separate qualification.
Run the build through the workspace's original owned SDK operation. execve
replaces this driver with Xcode's process; it creates no detached local runner
or competing generic child-process/coordination framework.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import plistlib
import re
import stat
import sys
import xml.etree.ElementTree as ET

HERE = Path(__file__).absolute().parent
WORKSPACE = HERE.parents[2]
APP = WORKSPACE / "App"
MAX_SOURCE_BYTES = 32 * 1024 * 1024
IOS27_REFERENCE_COMMIT = "d813e2baef17cd3a2bb5adc1e37610258d01cda3"
# Official Microsoft.iOS.Sdk.net10.0_27.0/27.0.10722 nuspec selects this
# commit. Exact source checks fail closed; they are not SDK binary qualification.
IOS27_TARGET_HASHES = {
    "tools/msbuild/Xamarin.Shared.targets": "1d8b5c996e9defc27e33bed259548119ab4407ffb411638cb849ad1654342bd9",
    "tools/msbuild/Xamarin.iOS.Common.targets": "a6db43774e16ad6243125476cdfb870942e342252069d94fe7bf1142b5199e0e",
    "targets/Xamarin.Shared.Sdk.targets": "614078dc3ab46530b3f0d71606e18a1f427ecc445b7054ac86fc238b3951cc05",
}


def require(condition, message):
    if not condition:
        raise ValueError(message)


def regular_bytes(path, maximum=1048576):
    info = path.lstat()
    require(stat.S_ISREG(info.st_mode) and not path.is_symlink() and info.st_size <= maximum,
            f"Expected bounded regular source: {path.name}")
    with path.open("rb") as stream:
        body = stream.read(maximum + 1)
    require(len(body) == info.st_size and len(body) <= maximum, "Source changed or exceeded its bound")
    return body


def read_xml_values(path, names):
    document = ET.fromstring(regular_bytes(path))
    result = {}
    for name in names:
        values = [node.text for node in document.iter(name)]
        require(len(values) == 1 and isinstance(values[0], str), f"One literal {name} is required")
        result[name] = values[0]
    return result


def source_versions():
    values = read_xml_values(APP / "Directory.Build.props", ("AppDisplayVersion", "AppVersionCode"))
    require(re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+", values["AppDisplayVersion"]), "A literal App display version is required")
    require(re.fullmatch(r"[0-9]+", values["AppVersionCode"]), "A literal App build version is required")
    return values


def source_rows():
    # Explicit public inputs, no Server/Website/deployment credentials or evidence.
    selected = [APP / "Directory.Build.props", APP / "LICENSE", APP / "NOTICE",
                WORKSPACE / "Shared/design/tokens.json", WORKSPACE / "Shared/release/readiness.json",
                HERE / "AquavelleWatch.xcodeproj/project.pbxproj",
                HERE / "AquavelleWatch.xcodeproj/xcshareddata/xcschemes/AquavelleWatch.xcscheme",
                HERE / "build-watch.py", HERE / "WatchBuild.targets",
                APP / "src/Aquavelle.Platform.iOS/Aquavelle.Platform.iOS.csproj",
                APP / "scripts/sdk-phases/watch-simulator-native-source-build.json",
                APP / "scripts/sdk-phases/watch-simulator-paired-build.json",
                WORKSPACE / "Shared/scripts/generate-app-icons.mjs",
                WORKSPACE / "Shared/design/brand/app-icons.json",
                WORKSPACE / "Shared/design/brand/aquavelle-mark.svg",
                WORKSPACE / "Shared/design/brand/aquavelle-mark.svg.license"]
    selected += sorted((HERE / "AquavelleWatch").rglob("*"))
    selected += sorted((WORKSPACE / "Shared/design/brand/app-icons/watchos").rglob("*"))
    rows = []; total = 0
    for path in selected:
        if path.is_dir():
            require(not path.is_symlink(), "Native source directories must be ordinary")
            continue
        body = regular_bytes(path)
        total += len(body)
        require(len(rows) < 128 and total <= MAX_SOURCE_BYTES, "Native source input bound exceeded")
        rows.append({"path": path.relative_to(WORKSPACE).as_posix(), "bytes": len(body),
                     "sha256": hashlib.sha256(body).hexdigest()})
    # Both generated outputs use the same unchanged SVG/square policy. A default
    # Xcode icon or an independently edited watch mark is not an accepted input.
    ios_icon = regular_bytes(WORKSPACE / "Shared/design/brand/app-icons/ios/Assets.xcassets/AppIcon.appiconset/AppIcon-1024.png")
    watch_icon = regular_bytes(WORKSPACE / "Shared/design/brand/app-icons/watchos/Assets.xcassets/AppIcon.appiconset/AppIcon-1024.png")
    require(ios_icon == watch_icon, "Regenerate both platform icons from the canonical unchanged master")
    return rows


def fresh_json(path, document):
    data = (json.dumps(document, ensure_ascii=False, indent=2) + "\n").encode("utf-8")
    fd = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600)
    with os.fdopen(fd, "wb") as stream:
        stream.write(data)


def require_artifact_root(artifact_root):
    require(artifact_root.is_absolute() and ".." not in artifact_root.parts, "The original scoped artifact root must be absolute")
    allowed = APP / "artifacts"
    require(artifact_root.is_relative_to(allowed) and artifact_root != allowed,
            "Native builds require the original scoped artifact root below App/artifacts, preserving all authored source trees")
    require(artifact_root.is_dir() and artifact_root.resolve(strict=True) == artifact_root,
            "The original scoped artifact root must already exist without symlink redirection")


def owned_output(artifact_root, configuration, platform):
    require_artifact_root(artifact_root)
    output = artifact_root / "native-watch" / configuration / platform
    require(output.resolve() == output, "Native output parents must not redirect outside the exact scoped root")
    return output


def current_product(output, artifact_root):
    # Refuse source-tree destinations before reading a supplied request or writing
    # inspection output. The recorded request is data, not artifact-root authority.
    require_artifact_root(artifact_root)
    require(output.is_absolute() and ".." not in output.parts and output.is_relative_to(artifact_root), "Product inspection requires the original output/root")
    request = json.loads(regular_bytes(output / "native-build.request.json"))
    require(request.get("schema") == "aquavelle.native-watch-build-request/1", "Unknown native build request")
    require(request.get("status") == "REQUESTED_NOT_A_BUILD_RESULT", "A build request cannot claim a result")
    require(request.get("sourceRows") == source_rows() and request.get("versions") == source_versions(),
            "Native source/version inputs changed; this product is not a current source build")
    platform, configuration = request.get("platform"), request.get("configuration")
    require(platform in ("watchos", "watchsimulator") and configuration in ("Debug", "Release"), "Unknown requested platform/configuration")
    require(output == owned_output(artifact_root, configuration, platform) and request.get("artifactRoot") == str(artifact_root),
            "Product inspection must use the same exact original scoped artifact root and output")
    bundle = output / "products" / f"{configuration}-{platform}" / "AquavelleWatch.app"
    require(bundle.is_dir() and not bundle.is_symlink(), "The actual native app product is absent")
    info = plistlib.loads(regular_bytes(bundle / "Info.plist"))
    require(info.get("CFBundleIdentifier") == "com.innvt.aquavelle.watchkitapp"
            and info.get("WKCompanionAppBundleIdentifier") == "com.innvt.aquavelle"
            and info.get("WKApplication") is True
            and info.get("WKRunsIndependentlyOfCompanionApp") is False, "Native companion identity/direction changed")
    require(info.get("CFBundleShortVersionString") == request["versions"]["AppDisplayVersion"]
            and info.get("CFBundleVersion") == request["versions"]["AppVersionCode"], "Native and App versions differ")
    require(re.fullmatch(platform + r"[0-9]+(?:\.[0-9]+){0,2}", str(info.get("DTSDKName", ""))),
            "Native product platform differs from this request")
    require(info.get("CFBundleExecutable") == "AquavelleWatch", "Unexpected native entry point")
    executable = bundle / "AquavelleWatch"; executable_info = executable.lstat()
    require(stat.S_ISREG(executable_info.st_mode) and not executable.is_symlink() and 4 <= executable_info.st_size <= 256 * 1024 * 1024,
            "Native executable has no bounded regular product")
    with executable.open("rb") as stream:
        require(stream.read(4) in (b"\xcf\xfa\xed\xfe", b"\xfe\xed\xfa\xcf", b"\xca\xfe\xba\xbe", b"\xca\xfe\xba\xbf"), "Native executable is not a Mach-O product")
    for name, source in (("LICENSE", APP / "LICENSE"), ("NOTICE", APP / "NOTICE"),
                         ("tokens.json", WORKSPACE / "Shared/design/tokens.json"),
                         ("readiness.json", WORKSPACE / "Shared/release/readiness.json")):
        require(regular_bytes(bundle / name) == regular_bytes(source), f"Native {name} source is missing or changed")
    privacy = plistlib.loads(regular_bytes(bundle / "PrivacyInfo.xcprivacy"))
    original_privacy = plistlib.loads(regular_bytes(HERE / "AquavelleWatch/PrivacyInfo.xcprivacy"))
    require(privacy == original_privacy, "Native privacy declaration is missing or changed")
    require(len(regular_bytes(bundle / "Assets.car", maximum=32 * 1024 * 1024)) > 0, "Native compiled assets are missing")
    receipt = {"schema": "aquavelle.native-watch-product-inspection/1", "bundle": str(bundle),
               "status": "SOURCE_AND_PRODUCT_METADATA_MATCH_NOT_SIGNATURE_RUNTIME_OR_PAIRED_PACKAGE_VERIFIED",
               "platform": platform, "configuration": configuration, "versions": request["versions"],
               "sourceRows": request["sourceRows"], "codeSignatureVerified": False,
               "embeddedInIos": False, "installed": False, "runtimeVerified": False}
    return bundle, receipt


def inspect_product(output, artifact_root):
    bundle, receipt = current_product(output, artifact_root)
    fresh_json(output / "native-product.inspection.json", receipt)
    print(bundle)


def validate_paired_sdk(sdk_root):
    require(sys.platform == "darwin", "Paired Watch staging requires the original Mac build host")
    require(sdk_root.is_absolute() and ".." not in sdk_root.parts and sdk_root.resolve(strict=True) == sdk_root,
            "The actual selected SDK source root must be an ordinary absolute directory")
    require(sdk_root.name == "27.0.10722" and sdk_root.parent.name == "Microsoft.iOS.Sdk.net10.0_27.0",
            "Paired Simulator source supports only the reviewed iOS27.0.10722 source cohort")
    for relative, expected in IOS27_TARGET_HASHES.items():
        require(hashlib.sha256(regular_bytes(sdk_root / relative)).hexdigest() == expected,
                f"Selected SDK target differs from the reviewed exact release source: {relative}; stop for source review")


def pair_environment():
    root = Path(os.environ["AQUAVELLE_WATCH_ARTIFACT_ROOT"])
    require_artifact_root(root)
    sdk_root = Path(os.environ["AQUAVELLE_WATCH_IOS_SDK_ROOT"])
    validate_paired_sdk(sdk_root)
    require(os.environ["AQUAVELLE_WATCH_PLATFORM"] == "watchsimulator"
            and os.environ["AQUAVELLE_WATCH_IOS_RUNTIME"] in ("iossimulator-arm64", "iossimulator-x64"),
            "Only the explicit paired Simulator tuple is implemented")
    configuration = os.environ["AQUAVELLE_WATCH_CONFIGURATION"]
    require(configuration in ("Debug", "Release"), "Unknown paired configuration")
    output = Path(os.environ["AQUAVELLE_WATCH_OUTPUT"])
    require(output == owned_output(root, configuration, "watchsimulator"), "Use the same original native output")
    bundle = Path(os.environ["AQUAVELLE_WATCH_IOS_BUNDLE"])
    require(bundle.is_absolute() and ".." not in bundle.parts and bundle.suffix == ".app"
            and bundle.is_relative_to(root / "bin/Aquavelle.Platform.iOS")
            and bundle.resolve(strict=True) == bundle, "Paired destination must be the original scoped iOS app output")
    info = plistlib.loads(regular_bytes(bundle / "Info.plist"))
    versions = source_versions()
    require(info.get("CFBundleIdentifier") == "com.innvt.aquavelle"
            and info.get("CFBundleShortVersionString") == versions["AppDisplayVersion"]
            and info.get("CFBundleVersion") == versions["AppVersionCode"]
            and str(info.get("DTPlatformName", "")).lower() == "iphonesimulator",
            "Actual companion identity/version/platform does not match this Simulator build")
    return root, output, bundle


def stable_file_stamp(info):
    # Reading may change atime; it does not itself replace/change file contents.
    return (info.st_dev, info.st_ino, info.st_mode, info.st_size, info.st_mtime_ns, info.st_ctime_ns)


def product_tree(bundle):
    rows = []; total = 0
    for directory, directories, files in os.walk(bundle, followlinks=False):
        directory = Path(directory)
        require(not directory.is_symlink(), "Native product directories must not redirect")
        for name in sorted(directories):
            require(not (directory / name).is_symlink(), "Native product directory links are not admitted")
        for name in sorted(files):
            path = directory / name
            info = path.lstat()
            require(stat.S_ISREG(info.st_mode) and not path.is_symlink() and info.st_size <= 256 * 1024 * 1024,
                    "Expected a bounded ordinary native product file")
            total += info.st_size
            require(len(rows) < 4096 and total <= 512 * 1024 * 1024, "Native product tree exceeds paired copy bounds")
            digest = hashlib.sha256(); magic = b""
            descriptor = os.open(path, os.O_RDONLY | os.O_NOFOLLOW)
            with os.fdopen(descriptor, "rb") as stream:
                require(stable_file_stamp(os.fstat(stream.fileno())) == stable_file_stamp(info), "Native file admission changed")
                while chunk := stream.read(1024 * 1024):
                    if not magic: magic = chunk[:4]
                    digest.update(chunk)
                require(stable_file_stamp(os.fstat(stream.fileno())) == stable_file_stamp(info), "Native file changed during reading")
            require(stable_file_stamp(path.lstat()) == stable_file_stamp(info), "Native product changed during the original copy admission")
            rows.append({"path": path.relative_to(bundle).as_posix(), "bytes": info.st_size,
                         "sha256": digest.hexdigest(), "mode": stat.S_IMODE(info.st_mode),
                         "machO": magic in (b"\xcf\xfa\xed\xfe", b"\xfe\xed\xfa\xcf", b"\xca\xfe\xba\xbe", b"\xca\xfe\xba\xbf")})
    return sorted(rows, key=lambda row: row["path"])


def prepare_paired_simulator():
    root, output, companion = pair_environment()
    native, description = current_product(output, root)
    require(description["platform"] == "watchsimulator", "A device product cannot enter a paired Simulator build")
    inspection = json.loads(regular_bytes(output / "native-product.inspection.json"))
    require(inspection == description, "Use the original successful native metadata inspection")
    rows = product_tree(native)
    require(not any(row["path"].startswith("_CodeSignature/") or row["path"] == "embedded.mobileprovision" for row in rows),
            "The paired Simulator input must be the original unsigned Simulator product")
    watch = companion / "Watch"
    # Refuse and preserve previous/foreign products; never merge, overwrite,
    # remove an old signature or turn an existing directory into our authority.
    require(not os.path.lexists(watch), "Existing Watch output is preserved; use a fresh original build scope")
    watch.mkdir(mode=0o755)
    destination = watch / "AquavelleWatch.app"
    destination.mkdir(mode=0o755)
    for row in rows:
        relative = Path(row["path"])
        require(not relative.is_absolute() and ".." not in relative.parts, "Unexpected native relative path")
        source, target = native / relative, destination / relative
        target.parent.mkdir(parents=True, exist_ok=True)
        original = source.lstat()
        require(stat.S_ISREG(original.st_mode) and not source.is_symlink(), "Native copy input changed")
        descriptor = os.open(target, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o755 if row["mode"] & 0o111 else 0o644)
        digest = hashlib.sha256(); copied = 0
        with os.fdopen(descriptor, "wb") as target_stream:
            source_descriptor = os.open(source, os.O_RDONLY | os.O_NOFOLLOW)
            with os.fdopen(source_descriptor, "rb") as source_stream:
                require(stable_file_stamp(os.fstat(source_stream.fileno())) == stable_file_stamp(original), "Native copy source admission changed")
                while chunk := source_stream.read(1024 * 1024):
                    copied += len(chunk)
                    require(copied <= row["bytes"], "Native copy grew during transfer")
                    digest.update(chunk); target_stream.write(chunk)
                require(stable_file_stamp(os.fstat(source_stream.fileno())) == stable_file_stamp(original), "Native copy source changed during reading")
        require(stable_file_stamp(source.lstat()) == stable_file_stamp(original) and copied == row["bytes"] and digest.hexdigest() == row["sha256"],
                "Native product changed during copy; keep the incomplete output and fail the build")
    require(product_tree(native) == rows, "Native source changed before paired signing admission")
    fresh_json(output / "paired-simulator.copy.json", {
        "schema": "aquavelle.paired-watch-simulator-copy/1", "status": "COPIED_PENDING_ACTUAL_SIGNING_AND_VERIFICATION",
        "companion": str(companion), "watch": str(destination), "artifactRoot": str(root),
        "sdkReferenceCommit": IOS27_REFERENCE_COMMIT, "nativeSourceRows": description["sourceRows"],
        "originalProductRows": rows, "installed": False, "runtimeVerified": False,
    })


def verify_paired_simulator():
    root, output, companion = pair_environment()
    native, description = current_product(output, root)
    record = json.loads(regular_bytes(output / "paired-simulator.copy.json", maximum=8 * 1024 * 1024))
    watch = companion / "Watch/AquavelleWatch.app"
    require(record.get("schema") == "aquavelle.paired-watch-simulator-copy/1"
            and record.get("status") == "COPIED_PENDING_ACTUAL_SIGNING_AND_VERIFICATION"
            and record.get("companion") == str(companion) and record.get("watch") == str(watch)
            and record.get("artifactRoot") == str(root) and record.get("sdkReferenceCommit") == IOS27_REFERENCE_COMMIT
            and record.get("nativeSourceRows") == description["sourceRows"], "Paired copy does not belong to this original build")
    original = product_tree(native)
    require(original == record.get("originalProductRows"), "Original native source changed after copy")
    current = product_tree(watch)
    unsigned_rows = [row for row in current if "_CodeSignature" not in Path(row["path"]).parts]
    require([row["path"] for row in unsigned_rows] == [row["path"] for row in original], "Paired Watch contents changed outside signing")
    for before, after in zip(original, unsigned_rows):
        # Signing changes Mach-O signature data and adds _CodeSignature. It must
        # not change any other copied asset, metadata, privacy or source notice.
        require(before["machO"] == after["machO"] and (before["machO"] or before["sha256"] == after["sha256"]),
                "Paired Watch non-code input changed after the original copy")
    require((watch / "_CodeSignature/CodeResources").is_file(), "The nested Watch signature is absent")
    # This is verification only, never --deep signing. execve keeps the original
    # owned process/descendant custody. A failed command fails the same build;
    # no receipt is written claiming success before its actual exit.
    os.execve("/usr/bin/codesign", ["/usr/bin/codesign", "--verify", "--deep", "--strict", "--verbose=2", str(companion)], dict(os.environ))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--inspect-product", type=Path, help="Inspect an existing driver output; never invokes SDK tools")
    parser.add_argument("--from-msbuild-environment", action="store_true", help="Read task-specific data from the original MSBuild target")
    parser.add_argument("--inspect-msbuild-environment", action="store_true", help="Inspect that target's output without SDK execution")
    parser.add_argument("--validate-paired-sdk-environment", action="store_true", help="Check the exact selected iOS27 source cohort; never invokes tools")
    parser.add_argument("--prepare-paired-simulator-environment", action="store_true", help="Copy one settled native Simulator product into the original iOS app before signing")
    parser.add_argument("--verify-paired-simulator-environment", action="store_true", help="Admit the exact paired product, then exec real signature verification")
    parser.add_argument("--developer-directory", type=Path, help="Same actual Developer directory selected by the owned .NET Apple build")
    parser.add_argument("--framework-root", type=Path, help="Canonical/included Framework source data; never an executable origin")
    parser.add_argument("--configuration", choices=("Debug", "Release"))
    parser.add_argument("--platform", choices=("watchos", "watchsimulator"))
    parser.add_argument("--output", type=Path, help="New absolute disposable output directory, outside source roots")
    parser.add_argument("--artifact-root", type=Path, help="Existing original InnvtBuildArtifactsRoot under App/artifacts, including its operation scope")
    parser.add_argument("--team", help="Device signing team, from the build owner")
    parser.add_argument("--signing-identity", help="Device signing identity already in the operator keychain")
    parser.add_argument("--provisioning-profile", help="Existing watch-specific profile specifier; no automatic download")
    args = parser.parse_args()
    paired_operations = (args.validate_paired_sdk_environment, args.prepare_paired_simulator_environment, args.verify_paired_simulator_environment)
    if any(paired_operations):
        require(sum(paired_operations) == 1 and not args.from_msbuild_environment and not args.inspect_msbuild_environment
                and all(value is None for value in (args.inspect_product, args.artifact_root, args.developer_directory,
                args.framework_root, args.configuration, args.platform, args.output, args.team, args.signing_identity, args.provisioning_profile)),
                "Choose one paired operation with its original MSBuild environment")
        if args.validate_paired_sdk_environment:
            validate_paired_sdk(Path(os.environ["AQUAVELLE_WATCH_IOS_SDK_ROOT"]))
        elif args.prepare_paired_simulator_environment:
            prepare_paired_simulator()
        else:
            verify_paired_simulator()
        return
    if args.inspect_msbuild_environment:
        require(not args.from_msbuild_environment and all(value is None for value in (args.inspect_product, args.artifact_root, args.developer_directory,
                args.framework_root, args.configuration, args.platform, args.output, args.team, args.signing_identity, args.provisioning_profile)),
                "Choose one operation")
        inspect_product(Path(os.environ["AQUAVELLE_WATCH_OUTPUT"]).absolute(), Path(os.environ["AQUAVELLE_WATCH_ARTIFACT_ROOT"])); return
    if args.from_msbuild_environment:
        require(all(value is None for value in (args.developer_directory, args.framework_root, args.configuration,
                args.platform, args.output, args.artifact_root, args.team, args.signing_identity, args.provisioning_profile, args.inspect_product)),
                "MSBuild data and direct CLI data must be separate")
        args.developer_directory = Path(os.environ["AQUAVELLE_WATCH_DEVELOPER"])
        args.framework_root = Path(os.environ["AQUAVELLE_WATCH_FRAMEWORK"])
        args.configuration = os.environ["AQUAVELLE_WATCH_CONFIGURATION"]
        args.platform = os.environ["AQUAVELLE_WATCH_PLATFORM"]
        args.output = Path(os.environ["AQUAVELLE_WATCH_OUTPUT"])
        args.artifact_root = Path(os.environ["AQUAVELLE_WATCH_ARTIFACT_ROOT"])
        args.team = os.environ.get("AQUAVELLE_WATCH_TEAM") or None
        args.signing_identity = os.environ.get("AQUAVELLE_WATCH_SIGNING_IDENTITY") or None
        args.provisioning_profile = os.environ.get("AQUAVELLE_WATCH_PROFILE") or None
    if args.inspect_product is not None:
        require(all(value is None for value in (args.developer_directory, args.framework_root, args.configuration,
                args.platform, args.output, args.team, args.signing_identity, args.provisioning_profile)), "Inspection and build inputs must be separate")
        require(args.artifact_root is not None, "Product inspection requires the original scoped artifact root")
        inspect_product(args.inspect_product.absolute(), args.artifact_root); return
    require(sys.platform == "darwin", "Native watch builds require the selected Mac build host")
    require(all(value is not None for value in (args.developer_directory, args.framework_root, args.configuration, args.platform, args.output, args.artifact_root)),
            "Developer directory, Framework source, configuration, platform, original scoped artifact root and new output are required")
    developer, framework, output = args.developer_directory, args.framework_root, args.output
    require(args.configuration in ("Debug", "Release") and args.platform in ("watchos", "watchsimulator"), "Unknown native configuration/platform")
    require(all(path.is_absolute() and ".." not in path.parts for path in (developer, framework, output)), "Build paths must be explicit absolute paths")
    developer, framework = developer.resolve(strict=True), framework.resolve(strict=True)
    require(developer.name == "Developer" and developer.parent.name == "Contents", "Select the genuine Xcode Developer directory")
    policy = read_xml_values(framework / "eng/AppleToolchain.targets", ("_InnvtAppleRequiredXcodeMajor", "_InnvtAppleRequiredIosSdkVersion"))
    require(re.fullmatch(r"[0-9]+", policy["_InnvtAppleRequiredXcodeMajor"]), "Shared Apple toolchain major is not literal")
    xcode_info = plistlib.loads(regular_bytes(developer.parent / "Info.plist"))
    actual_version = xcode_info.get("CFBundleShortVersionString")
    require(type(actual_version) is str and actual_version.split(".")[0] == policy["_InnvtAppleRequiredXcodeMajor"],
            "The actual Xcode bundle version conflicts with the existing shared policy")
    executable = developer / "usr/bin/xcodebuild"
    require(executable.is_file() and os.access(executable, os.X_OK), "Selected Xcode has no executable xcodebuild")
    require(not os.path.lexists(output), "Native build output already exists; preserve it and select a new path")
    require(output == owned_output(args.artifact_root, args.configuration, args.platform),
            "Native output must equal original scoped root/native-watch/configuration/platform")
    # The caller supplies the actual selected cohort. No global xcode-select,
    # package install, automatic profile download or alternate SDK fallback.
    versions = source_versions(); rows = source_rows()
    argv = [str(executable), "-project", str(HERE / "AquavelleWatch.xcodeproj"), "-scheme", "AquavelleWatch",
            "-configuration", args.configuration, "-sdk", args.platform, "-derivedDataPath", str(output / "derived"),
            f"SYMROOT={output / 'products'}", f"OBJROOT={output / 'intermediates'}",
            f"AQUAVELLE_DISPLAY_VERSION={versions['AppDisplayVersion']}", f"AQUAVELLE_BUILD_VERSION={versions['AppVersionCode']}"]
    if args.platform == "watchsimulator":
        require(not any((args.team, args.signing_identity, args.provisioning_profile)), "Simulator build takes no device signing inputs")
        argv.append("CODE_SIGNING_ALLOWED=NO")
    else:
        require(type(args.team) is str and re.fullmatch(r"[A-Z0-9]{10}", args.team), "Existing device signing team is required")
        require(all(type(value) is str and 0 < len(value) <= 512 and all(ord(c) >= 32 and ord(c) != 127 for c in value)
                    for value in (args.signing_identity, args.provisioning_profile)), "Explicit existing device identity and watch profile are required")
        argv += ["CODE_SIGN_STYLE=Manual", f"DEVELOPMENT_TEAM={args.team}", f"CODE_SIGN_IDENTITY={args.signing_identity}",
                 f"PROVISIONING_PROFILE_SPECIFIER={args.provisioning_profile}"]
    argv.append("build")
    output.mkdir(parents=True, exist_ok=False)
    fresh_json(output / "native-build.request.json", {"schema": "aquavelle.native-watch-build-request/1",
               "status": "REQUESTED_NOT_A_BUILD_RESULT", "versions": versions, "platform": args.platform,
               "configuration": args.configuration, "sourceRows": rows, "actualXcodeBundleVersion": actual_version,
               "sharedApplePolicy": policy, "artifactRoot": str(args.artifact_root), "iosEmbeddingVerified": False})
    environment = dict(os.environ); environment["DEVELOPER_DIR"] = str(developer)
    # Argument vector only. No shell quoting, eval, subprocess daemon, SDK query,
    # fallback or timeout-as-settlement. The original owned SDK parent awaits this
    # same process (and retains its actual descendant/process-group custody).
    os.execve(executable, argv, environment)


if __name__ == "__main__":
    main()
