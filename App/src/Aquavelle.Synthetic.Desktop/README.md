<!-- SPDX-License-Identifier: MPL-2.0 -->
# Aquavelle Synthetic Desktop Preview

This separate Desktop head uses fictional records held in memory. Changes disappear when it closes. Its assembly is `Aquavelle.Synthetic.Desktop`; its macOS bundle identity is `com.innvt.aquavelle.synthetic-preview`. The permanent window banner identifies this scope.

It reuses the actual Welcome and Local Workspace layouts, view models, themes, packaged artwork and whole original mark. Initialization follows the actual profile task and immediately leaves Welcome when the memory profile is ready. There is no artificial delay or Continue gate.

The local workspace supports reviewing project and note/task editing, captured-target delete confirmations and memory-only changes. Attachment records are fictional metadata. File picking, attachment import/export, production databases, keys, profile stores, cloud services and native provider operations are unavailable. No production `App`, Infrastructure registration or storage fallback is composed.

Build inputs include the UI project, the two canonical Welcome/Local Workspace AXAML files, `GeneratePreviewViews.py` and its typed command roster. A later admitted build requires Python 3. It deterministically writes preview variants into this project's `obj/SyntheticViews/` configuration/framework/runtime path, changing only their classes and adapting the 27 exact named Button targets (1 Welcome + 26 Local) from canonical source-closed inputs containing 0 `Command` and 0 `CommandParameter` attributes, so all 27 fixed slots use null parameters. Actual fixed slots are retained before either view receives its DataContext; there is no runtime binding-removal claim or maintained duplicate layout.

The finite production source has been reviewed; compilation, tests, packaging and native launch remain unrun. A later build also requires the actual Framework source and prepared App SDK/NuGet owned-feed setup described in [App build prerequisites](../../README.md); the checked-in NuGet placeholder alone is not usable. These commands are examples for a separately approved post-gate operation, not evidence that they have been executed:

```sh
dotnet build App/src/Aquavelle.Synthetic.Desktop/Aquavelle.Synthetic.Desktop.csproj -c Debug
dotnet run --project App/src/Aquavelle.Synthetic.Desktop/Aquavelle.Synthetic.Desktop.csproj -c Debug --no-build
```

After an admitted macOS build, `App/scripts/package-macos.py --profile synthetic --input <synthetic-output-directory>` selects the distinct synthetic name, bundle and channel. Packaging rejects mixed head outputs and a synthetic dependency graph containing the production Desktop head or Infrastructure. An unsigned package is not a native readiness or release certification.
