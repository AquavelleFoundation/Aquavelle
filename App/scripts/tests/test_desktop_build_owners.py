# SPDX-License-Identifier: MPL-2.0
# Copyright Aquavelle contributors
"""Verify R688 Desktop build output owners, Framework/Aquavelle project split, and R214 footprint."""

from pathlib import Path
import re
import subprocess
import unittest
from xml.etree import ElementTree


AQUA_ROOT = Path(__file__).resolve().parents[3]
DESKTOP_CSPROJ = AQUA_ROOT / "App/src/Aquavelle.Platform.Desktop/Aquavelle.Platform.Desktop.csproj"
FW_ROOT = AQUA_ROOT.parents[1] / "Framework"
FIVE_GIB_KIB = 5 * 1024 * 1024


def resolve_project_references(entry: Path) -> tuple[set[Path], set[Path]]:
    """Return transitive (aquavelle_projects, framework_projects) from entry .csproj."""
    visited: set[Path] = set()
    stack = [entry.resolve()]
    aqua_projects: set[Path] = set()
    fw_projects: set[Path] = set()
    while stack:
        current = stack.pop()
        if current in visited:
            continue
        visited.add(current)
        if current.is_relative_to(AQUA_ROOT):
            aqua_projects.add(current)
        elif current.is_relative_to(FW_ROOT):
            fw_projects.add(current)
        tree = ElementTree.parse(current)
        for node in tree.findall(".//ProjectReference"):
            raw = node.attrib.get("Include", "").replace("\\", "/")
            if not raw:
                continue
            raw = raw.replace("$(InnvtFrameworkRoot)", str(FW_ROOT))
            raw = raw.replace("$(MSBuildThisFileDirectory)", str(current.parent) + "/")
            target = Path(raw)
            if not target.is_absolute():
                target = (current.parent / target)
            stack.append(target.resolve())
    return aqua_projects, fw_projects


class DesktopBuildOwnersTests(unittest.TestCase):
    def test_desktop_project_graph_and_declared_owners(self):
        self.assertTrue(DESKTOP_CSPROJ.is_file(), f"Missing {DESKTOP_CSPROJ}")
        self.assertTrue(FW_ROOT.is_dir(), f"Missing {FW_ROOT}")
        aqua_projects, fw_projects = resolve_project_references(DESKTOP_CSPROJ)

        expected_aqua = {
            "App/src/Aquavelle.Platform.Desktop/Aquavelle.Platform.Desktop.csproj",
            "App/src/Aquavelle.UI/Aquavelle.UI.csproj",
            "App/src/Aquavelle.Infrastructure/Aquavelle.Infrastructure.csproj",
            "App/src/Aquavelle.Application/Aquavelle.Application.csproj",
            "App/src/Aquavelle.Domain/Aquavelle.Domain.csproj",
            "Shared/src/Aquavelle.Presentation/Aquavelle.Presentation.csproj",
            "Shared/src/Aquavelle.Assistant.Core/Aquavelle.Assistant.Core.csproj",
            "Shared/src/Aquavelle.Platform.Client/Aquavelle.Platform.Client.csproj",
            "Shared/src/Aquavelle.Platform.Contracts/Aquavelle.Platform.Contracts.csproj",
        }
        actual_aqua = {p.relative_to(AQUA_ROOT).as_posix() for p in aqua_projects}
        self.assertEqual(expected_aqua, actual_aqua)

        for p in aqua_projects | fw_projects:
            self.assertTrue(p.is_file(), f"Missing referenced project {p}")
        self.assertGreaterEqual(len(fw_projects), 7)

        # Declared bin/ and obj/ owners cover all *.csproj directories under Shared/ and App/
        declared_dirs = {
            csproj.parent.resolve()
            for scope in ("Shared", "App")
            for csproj in (AQUA_ROOT / scope).rglob("*.csproj")
        }
        for scope in ("Shared", "App", "Server"):
            base = AQUA_ROOT / scope
            for child in base.rglob("*"):
                if ".git" in child.parts or "node_modules" in child.parts:
                    continue
                if child.is_dir() and child.name in ("bin", "obj", "TestResults"):
                    self.assertIn(
                        child.parent.resolve(),
                        declared_dirs,
                        f"Undeclared build output directory: {child}",
                    )

    def test_aquavelle_directory_stays_under_five_gib_budget(self):
        aquavelle_top = AQUA_ROOT.parent
        out = subprocess.check_output(["du", "-sk", str(aquavelle_top)], text=True)
        kib = int(re.match(r"^\s*(\d+)", out).group(1))
        self.assertLess(kib, FIVE_GIB_KIB, f"Aquavelle directory {kib} KiB exceeds 5 GiB ({FIVE_GIB_KIB} KiB)")


if __name__ == "__main__":
    unittest.main()
