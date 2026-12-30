#!/usr/bin/env python3
# SPDX-License-Identifier: MPL-2.0
"""Generate the two synthetic view variants from their actual product AXAML source.

Executed only by a separately admitted build. No runtime binding interception/retirement.
The only AXAML differences are x:Class and the exact Welcome target-name adaptation.
All 27 current product targets are already source-closed; raw command publishers are refused.
"""
import argparse
import hashlib
import json
from pathlib import Path
import re

LOCAL = [
    "OpenProject", "NewProject", "Refresh", "RequestDeleteProject", "ConfirmDeleteProject", "CancelDeleteProject",
    "SaveProject", "DiscardProject", "CheckSavedCreate", "ContinueSavedCreate", "CreateNewAfterCheck", "PrepareWatchCopy", "SendWatchCopy", "CancelWatchCopy", "EditEntry", "NewEntry", "RequestDeleteEntry", "ConfirmDeleteEntry", "CancelDelete",
    "SaveEntry", "DiscardEntry", "Attach", "ExportAttachment", "RequestDeleteAttachment", "ConfirmDeleteAttachment", "CancelDeleteAttachment",
]


def sha(value):
    return hashlib.sha256(value.encode("utf-8")).hexdigest()


def write(path, text):
    encoded = text.encode("utf-8")
    if not path.exists() or path.read_bytes() != encoded:
        path.write_bytes(encoded)


def transform(path, original_class, generated_class, mapping, source_names):
    original = path.read_bytes().decode("utf-8")
    if "SPDX-License-Identifier: MPL-2.0" not in original:
        raise ValueError("The original view licence declaration must be retained.")
    if re.search(r"\bCommandParameter\s*=", original):
        raise ValueError("A new command parameter needs an explicit original-source review.")
    if re.search(r"\bCommand\s*=", original) or re.search(r"<[A-Za-z_:][\w:]*\.Command(?:Parameter)?\b", original):
        raise ValueError("Source-closed selected views must have no raw command/parameter property publisher.")
    all_names = re.findall(r'\bx:Name="([^"]+)"', original)
    if len(re.findall(r"\bx:Name\s*=", original)) != len(all_names) or len(all_names) != len(set(all_names)):
        raise ValueError("An original named control is duplicated.")
    buttons = re.findall(r"<(?:[A-Za-z_]\w*:)?Button\b[^>]*>", original)
    actual_names = [re.findall(r'\bx:Name="([^"]+)"', button) for button in buttons]
    if actual_names != [[name] for name in source_names] or len(source_names) != len(mapping):
        raise ValueError("The exact selected named Button roster changed; do not silently guess a target.")
    if any(name.endswith("Action") and name not in source_names for name in all_names):
        raise ValueError("An unknown original action name needs explicit source review.")
    before = f'x:Class="{original_class}"'
    if original.count(before) != 1:
        raise ValueError("Expected exactly one original view class.")
    generated = original.replace(before, f'x:Class="{generated_class}"', 1)
    for source_name, (_prop, name) in zip(source_names, mapping):
        attribute = f'x:Name="{source_name}"'
        if generated.count(attribute) != 1 or source_name != name and f'x:Name="{name}"' in generated:
            raise ValueError("An exact target is missing, duplicated or conflicts with its generated name.")
        if source_name != name:
            generated = generated.replace(attribute, f'x:Name="{name}"', 1)
    if re.search(r"\bCommand(?:Parameter)?\s*=", generated):
        raise ValueError("The generated selected targets must have no raw command/parameter publisher.")
    return generated, {"source": path.name, "sourceSHA256": sha(original), "generatedSHA256": sha(generated),
                       "class": generated_class, "targets": [{"property": prop, "name": name, "parameter": None} for prop, name in mapping]}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--welcome", type=Path, required=True)
    parser.add_argument("--workspace", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    welcome = [("Profile.InitializeCommand", "InitializeProfileAction")]
    local = [(name + "Command", name + "Action") for name in LOCAL]
    generated_welcome, welcome_facts = transform(args.welcome, "Aquavelle.UI.Features.Welcome.WelcomeView",
        "Aquavelle.Synthetic.Desktop.Views.SyntheticWelcomeView", welcome, ["RetryInitialization"])
    generated_local, local_facts = transform(args.workspace, "Aquavelle.UI.Features.Workspace.LocalWorkspaceView",
        "Aquavelle.Synthetic.Desktop.Views.SyntheticLocalWorkspaceView", local, [name + "Action" for name in LOCAL])
    header = "// SPDX-License-Identifier: MPL-2.0\n// Generated from the canonical command roster; do not hand-maintain view copies.\n#nullable enable\n"
    code = header + "using System.Windows.Input;\nusing Aquavelle.UI.Features.Welcome;\nusing Aquavelle.UI.Features.Workspace;\nnamespace Aquavelle.Synthetic.Desktop;\ninternal sealed record PreviewTarget(string Name, Func<object, ICommand?> Original, bool Available);\ninternal static class GeneratedPreviewTargets\n{\n"
    for name, source_type, mapping in [("Welcome", "WelcomeViewModel", welcome), ("Local", "LocalWorkspaceViewModel", local)]:
        code += f"    internal static readonly PreviewTarget[] {name} =\n    [\n"
        for prop, target in mapping:
            available = "false" if prop in ("AttachCommand", "ExportAttachmentCommand", "PrepareWatchCopyCommand", "SendWatchCopyCommand", "CancelWatchCopyCommand") else "true"
            code += f'        new("{target}", source => (({source_type})source).{prop}, {available}),\n'
        code += "    ];\n"
    code += "}\n"
    args.output.mkdir(parents=True, exist_ok=True)
    write(args.output / "SyntheticWelcomeView.axaml", generated_welcome)
    write(args.output / "SyntheticLocalWorkspaceView.axaml", generated_local)
    write(args.output / "PreviewCommandTargets.g.cs", code)
    manifest = {"format": 1, "scope": "source-closed synthetic variants; no runtime binding retirement", "targets": 27,
                "omittedOriginalParameters": 0, "nullParameterTargets": 27,
                "inputPublisherPolicy": "27 exact named Buttons; no raw Command or CommandParameter",
                "views": [welcome_facts, local_facts], "typedMappingSHA256": sha(code)}
    write(args.output / "SyntheticViewInputs.json", json.dumps(manifest, ensure_ascii=False, indent=2) + "\n")


if __name__ == "__main__":
    main()
