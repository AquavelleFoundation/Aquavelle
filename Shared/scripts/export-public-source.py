#!/usr/bin/env python3
# SPDX-License-Identifier: MPL-2.0
# Copyright Aquavelle contributors
"""Pure compatibility helpers and the installed shared public-source token CLI."""
import argparse
import importlib.util
import json
import os
import re
import stat
import sys
from pathlib import Path, PurePosixPath

FRAMEWORK_PREFIX = "Dependencies/InnvtFramework/"
_ADAPTER = None
_ADAPTER_LOAD_STARTED = False
_ADAPTER_LOAD_COMPLETE = False

def require_export_platform():
    if os.name != "posix" or any(type(getattr(os, flag, None)) is not int or getattr(os, flag) <= 0 for flag in ("O_NOFOLLOW", "O_NONBLOCK")):
        raise ValueError("Public source export requires POSIX no-follow and nonblocking file guards; create the portable snapshot on macOS or Linux")


def ordinary(path, directory=False):
    path = Path(path)
    for entry in (path, *path.parents):
        info = entry.lstat()
        if stat.S_ISLNK(info.st_mode) or (entry != path and not stat.S_ISDIR(info.st_mode)):
            raise ValueError("Public inputs require ordinary self-contained ancestors")
    info = path.lstat()
    if not (stat.S_ISDIR(info.st_mode) if directory else stat.S_ISREG(info.st_mode)):
        raise ValueError("Public input has an unsupported type")
    return info


def bounded_bytes(path, maximum=67108864):
    require_export_platform()
    before = ordinary(path)
    with os.fdopen(os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK), "rb") as source:
        opened = os.fstat(source.fileno())
        if not stat.S_ISREG(opened.st_mode) or (before.st_dev, before.st_ino) != (opened.st_dev, opened.st_ino):
            raise ValueError("Public input identity changed")
        data = source.read(maximum + 1)
    if len(data) > maximum:
        raise ValueError("Public input exceeds its source bound")
    return data


def unique_json(data):
    def unique(pairs):
        result = {}
        for key, value in pairs:
            if key in result:
                raise ValueError("Duplicate public manifest key")
            result[key] = value
        return result
    def nonfinite(_):
        raise ValueError("Nonfinite public manifest number")
    return json.loads(data, object_pairs_hook=unique, parse_constant=nonfinite)


def safe_relative(name):
    return isinstance(name, str) and bool(name) and name != "." and not any(ord(char) < 32 for char in name) and ":" not in name and not name.startswith("/") and "\\" not in name and ".." not in PurePosixPath(name).parts and PurePosixPath(name).as_posix() == name


def manifest_entries(value):
    if not isinstance(value, list) or not 0 < len(value) <= 20000:
        raise ValueError("Public source entries require a bounded nonempty list")
    result = {}
    for row in value:
        if not isinstance(row, dict) or set(row) != {"path", "sha256"} or not safe_relative(row["path"]) or not isinstance(row["sha256"], str) or not re.fullmatch(r"[a-f0-9]{64}", row["sha256"]):
            raise ValueError("Public source entries require exact safe relative path and SHA-256 fields")
        if row["path"] in result:
            raise ValueError("Public source allowlist contains duplicate paths")
        result[row["path"]] = row["sha256"]
    return result


def _load_adapter():
    # One actual adjacent starting launcher object owns this caller lifetime.
    # This is neither a shared-helper registry nor a source/capture owner.
    global _ADAPTER, _ADAPTER_LOAD_STARTED, _ADAPTER_LOAD_COMPLETE
    if _ADAPTER_LOAD_STARTED:
        if not _ADAPTER_LOAD_COMPLETE or _ADAPTER is None:
            raise ValueError("Earlier App launcher load is incomplete or failed; no retry")
        return _ADAPTER
    _ADAPTER_LOAD_STARTED = True
    path = Path(__file__).with_name("innvt-public-source.py")
    spec = importlib.util.spec_from_file_location("aquavelle_installed_framework_launcher", path)
    if spec is None or spec.loader is None:
        raise ValueError("The installed App launcher is unavailable")
    module = importlib.util.module_from_spec(spec)
    _ADAPTER = module
    spec.loader.exec_module(module)
    _ADAPTER_LOAD_COMPLETE = True
    return module


def main(argv=None):
    require_export_platform()
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--destination", required=True)
    parser.add_argument("--version", required=True)
    parser.add_argument("--framework-root")
    parser.add_argument("--approved-readiness-sha256", required=True)
    args = parser.parse_args(argv)
    if not re.fullmatch(r"[a-f0-9]{64}", args.approved_readiness_sha256):
        raise ValueError("A genuinely approved readiness SHA-256 is required")
    workspace_root = Path(__file__).resolve().parents[2]
    result = _load_adapter().export(workspace_root, args.framework_root, args.destination,
        source_version=args.version, approved_readiness_sha256=args.approved_readiness_sha256)
    print(json.dumps(result, sort_keys=True))
    return result


if __name__ == "__main__":
    try:
        main()
    except Exception as error:
        # Partial/unknown delivery and close outcomes belong to the common owner.
        # No retry, removal, alternative helper or export is attempted here.
        print(f"Public source export failed: {error}", file=sys.stderr)
        sys.exit(2)
