#!/usr/bin/env python3
# SPDX-License-Identifier: MPL-2.0
# Copyright Aquavelle contributors
"""Starting App launcher code for the installed shared bootstrap and token route.

This file, framework_root and the interpreter are assigned starting code. Only
the common bootstrap authenticates dynamic owned_process/public_source code.
Explicit/environment Framework roots are data, never initial program origins.
"""
import importlib.machinery
import importlib.util
import os
import re
import stat
import sys
from pathlib import Path

DEVELOPMENT_FRAMEWORK = Path(__file__).absolute().parents[2].parent.parent / "Framework"
_INITIAL_FRAMEWORK = None
_INITIAL_LOAD_STARTED = False
_INITIAL_LOAD_COMPLETE = False


def _installed_entry():
    # Executable origin belongs to this starting carrier installation, never to
    # the workspace/source data passed to the common bootstrap.
    installed_workspace = Path(__file__).absolute().parents[2]
    included = installed_workspace / "Dependencies/InnvtFramework"
    installed = included if os.path.lexists(included) else DEVELOPMENT_FRAMEWORK
    entry = installed / "scripts/framework_root.py"
    # Structural starting-program admission, not a control capture/read engine.
    for path in (entry, *entry.parents):
        info = path.lstat()
        if stat.S_ISLNK(info.st_mode) or not (stat.S_ISREG(info.st_mode) if path == entry else stat.S_ISDIR(info.st_mode)):
            raise ValueError("Installed Framework entry requires an ordinary assigned origin")
    return entry


def load_installed_framework():
    """Retain the actual initial object; writable loader metadata is not provenance."""
    global _INITIAL_FRAMEWORK, _INITIAL_LOAD_STARTED, _INITIAL_LOAD_COMPLETE
    if _INITIAL_LOAD_STARTED:
        if not _INITIAL_LOAD_COMPLETE or _INITIAL_FRAMEWORK is None:
            raise ValueError("Earlier initial Framework load is incomplete or failed; no retry")
        if sys.modules.get("framework_root") is not _INITIAL_FRAMEWORK:
            _INITIAL_LOAD_COMPLETE = False
            raise ValueError("Retained initial Framework namespace was deleted or replaced; no reload")
        return _INITIAL_FRAMEWORK
    _INITIAL_LOAD_STARTED = True
    if "framework_root" in sys.modules:
        raise ValueError("Preexisting framework_root namespace has no retained initial-load provenance")
    entry = _installed_entry()
    spec = importlib.util.spec_from_file_location("framework_root", entry)
    if spec is None or not isinstance(spec.loader, importlib.machinery.SourceFileLoader):
        raise ValueError("Installed Framework entry lacks its normal source loader")
    module = importlib.util.module_from_spec(spec)
    _INITIAL_FRAMEWORK = module
    spec._initializing = True
    sys.modules["framework_root"] = module
    # A failed or unregistered load retains this actual object and requested
    # state. Neither writable metadata nor deletion can authorize a second load.
    spec.loader.exec_module(module)
    if sys.modules.get("framework_root") is not module:
        raise ValueError("Initial Framework namespace changed during its genuine load")
    spec._initializing = False
    _INITIAL_LOAD_COMPLETE = True
    return module


def _token(workspace_root, framework_root, source_version, approved_readiness_sha256):
    if not isinstance(approved_readiness_sha256, str) or not re.fullmatch(r"[a-f0-9]{64}", approved_readiness_sha256):
        raise ValueError("A genuinely approved readiness SHA-256 is required")
    if framework_root is not None:
        explicit = Path(framework_root)
        if not explicit.is_absolute() or ".." in explicit.parts:
            raise ValueError("--framework-root requires an absolute ordinary root")
    initial = load_installed_framework()
    bootstrap = getattr(initial, "bootstrap_approved_workspace", None)
    if not callable(bootstrap):
        raise ValueError("Installed shared bootstrap lacks the approved-workspace token API")
    configured = framework_root if framework_root is not None else os.environ.get("INNVT_FRAMEWORK_ROOT")
    # Selection admits source data through the already trusted initial program.
    # It neither chooses executable code nor replaces the common capture owner.
    selected = initial.resolve_framework_root(explicit_root=configured,
        included_roots=(workspace_root / "Dependencies/InnvtFramework",),
        fallback_root=workspace_root.parent.parent / "Framework",
        required_markers=("scripts/framework_root.py",))
    return bootstrap(workspace_root, selected, source_version=source_version,
                     approved_readiness_sha256=approved_readiness_sha256)


def export(workspace_root, framework_root, destination_argument, *, source_version, approved_readiness_sha256):
    token = _token(workspace_root, framework_root, source_version, approved_readiness_sha256)
    return token.export(destination_argument)


def inspect(workspace_root, framework_root, destination_argument, *, source_version, approved_readiness_sha256):
    token = _token(workspace_root, framework_root, source_version, approved_readiness_sha256)
    return token.inspect(destination_argument)
