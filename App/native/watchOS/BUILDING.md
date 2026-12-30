<!-- SPDX-License-Identifier: MPL-2.0 -->
<!-- Copyright Aquavelle contributors. -->
# Native Watch source build and paired packaging

The SwiftUI project is a real dependent watchOS application. The iOS companion is
`com.innvt.aquavelle`; the native Watch bundle is
`com.innvt.aquavelle.watchkitapp`. The deployment minimum is watchOS10. The native
source does not declare or require a managed watchOS target framework.

## Explicit native build

The iOS project imports `WatchBuild.targets`, which exposes the explicit
`AquavelleBuildNativeWatch` target. Ordinary iOS builds do not call this target.
The prepared `App/scripts/sdk-phases/watch-simulator-native-source-build.json`
phase selects the existing .NET iOS Simulator tuple, restores its real workload
and project, then invokes that named target. The existing shared owned SDK
operation supplies its consumer artifact base and retains the original process
and descendants through settlement. It does not install or launch a Simulator.

The target uses the actual detected Developer directory and the existing shared
Apple toolchain validation. `build-watch.py` reads versions from the one
`App/Directory.Build.props`; it reads the existing Framework policy as source
data and checks the actual Xcode bundle version. It uses an argument vector and
`execve` to replace its process with that exact Xcode's `xcodebuild`. There is no
new generic process runner, shell data interpolation, global `xcode-select`, SDK
fallback, automatic provisioning download, toolchain install or detached child.
The shared operation remains the original process-group owner. Direct command
use is suitable only inside that same original owned SDK/build interval.

The native output is exactly the existing original scoped
`InnvtBuildArtifactsRoot/native-watch/configuration/platform` directory.
The common root already includes `InnvtBuildScope`; the target never reconstructs
it from the unscoped base. This product requires that root below `App/artifacts`,
with existing ordinary ancestors, preserving every authored App/Shared/private
source tree. Both build and inspection receive the same original root explicitly;
recorded request metadata cannot choose a different root. Existing native output
is refused and preserved. A request file records actual
source/version inputs and says `REQUESTED_NOT_A_BUILD_RESULT`. After actual
Xcode exit, the same target invokes pure product inspection. It compares those
source inputs again, bundle identity, version, Watch platform, executable magic,
licence/notice, design/source metadata and native privacy declaration. Its
receipt explicitly does not certify code signatures, runtime behavior, paired
embedding, installation or release readiness. A failed or incomplete operation
keeps its output for the build owner; neither the driver nor inspection deletes
source or retries the build.

Simulator builds disable device signing. Device builds additionally require the
operator's existing team, signing identity and Watch-specific provisioning
profile through `AquavelleWatchSigningTeam`, `AquavelleWatchSigningIdentity` and
`AquavelleWatchProvisioningProfile`. These are build data; no credentials,
private keys or profiles are committed. The companion and Watch need matching
valid team/application identities, their own valid provisioning and a real
signature inspection. This source preparation supplies no distribution claim.

## One brand and complete public inputs

The native project references
`Shared/design/brand/app-icons/watchos/Assets.xcassets` directly. The canonical
`Shared/scripts/generate-app-icons.mjs` produces that catalogue using the same
unchanged SVG, square policy and exact PNG buffer as iOS. The Watch output is a
generated export, not a second editable master. Both approved PNG inputs must
match before a native build. The original Logo/Requirements masters remain
untouched. Generator/check execution is separate from source authoring.

Public corresponding source must include `App/native`, the referenced Shared
catalogue and generator/master policy, App licences/notices, shared design tokens,
source metadata, the iOS transport/registration and public application/UI
contracts. `App/REUSE.toml` covers native sources and native build inputs; Shared
asset sidecars retain the supplied artwork and trademark boundary. No Server,
Website, credentials or internal evidence is required by this source build.

## Explicit paired Simulator build

`App/scripts/sdk-phases/watch-simulator-paired-build.json` opts into a real
single-RID iOS Simulator build with `AquavelleEmbedWatchSimulator=true`. It
does not install or launch either app. Ordinary iOS builds do not opt in.

The selected reference is Microsoft's actual iOS27.0.10722 release at
`d813e2baef17cd3a2bb5adc1e37610258d01cda3`, as recorded in that NuGet package's
repository metadata. Before the build, the helper requires the actual selected
SDK root/version and exact reviewed Shared, iOS Common and Shared SDK target
bytes. A different target body is refused for source review. These source hashes
do not qualify the installed SDK binaries or prove that a package has been built.

That exact source creates the main bundle before `Codesign`, then collects nested
signing data before calling its actual signing task. The opt-in product hook
runs before `_CollectCodesigningData`; it joins `_CreateAppBundle` and the one
original native build, then copies only that settled unsigned Watch Simulator
product into the original scoped iOS bundle's `Watch/AquavelleWatch.app`.
It accepts only ordinary bounded files, checks the original source/product and
companion identity/version/platform, and refuses an existing Watch output. It
never merges, overwrites, deletes or resumes an incomplete paired copy.

The public `CodesignBundle` item supplies the nested Watch's ad-hoc key and an
explicit empty `Simulator.entitlements`. The Watch never inherits the phone's
keychain/access entitlements. The exact selected task discovers Watch-native
libraries from that separately registered bundle; its outer scan skips the
Watch subtree. The original SDK owns nested-before-outer signing. Extra signing
arguments and resource rules are refused. After `Codesign`, the helper checks
the original copy and every non-code asset again, then `execve` runs the real
`/usr/bin/codesign --verify --deep --strict` command on the companion. `--deep`
is used only for verification. Its actual exit belongs to the same original
owned build process; no successful-signature receipt is emitted in advance.

This is authored source for a paired Simulator build. Its actual SDK-source
guard, Python/MSBuild interoperation, both compilations, nested signing,
signature verification, installation and runtime observations remain unverified
until the final coding gate. The selected SDK pack may use packaged target
transformations; any source mismatch requires a reviewed exact packaged-source
binding rather than weakening the guard or assuming reference-source identity.

## Device embedding, archive and release qualification remain pending

A native Watch product alone is not an installed paired client. The iOS package
must contain `Watch/AquavelleWatch.app`, and its nested executable, privacy/assets,
provisioning, Swift runtime requirements and signature must be correct before
signing and archiving the outer app.

Microsoft documents `CodesignDependsOn` for pre-sign work and `CodesignBundle`
for manually copied nested bundles. `XcodeProject` is documented for framework
outputs, not for embedding this application. `AdditionalAppExtensions` describes
`.appex` products and must not be substituted for the Watch `.app`.

The paired Simulator source path deliberately refuses devices, IPA, archive,
remote and multi-RID builds. The native-only target can still build a device
product using the operator's existing Watch-specific provisioning and identity;
it does not embed that device product into an iOS package. Device integration
must preserve actual Watch-specific entitlements/provisioning, match the iOS
team/identity, and qualify real signatures, Swift support, native symbol/archive
inputs and the current exact SDK archive path. Registering the Watch as an
unrelated `.appex` or inventing a managed Watch target is not a replacement.

The exact release source still uses resolved Watch references for additional
archive/symbol/legacy WatchKit support. This new native product is not a managed
Watch project reference. The Simulator bridge therefore makes no device,
archive, TestFlight, App Store or paired installation claim. The original
native-only target continues to produce only its own native product.

Final qualification includes both platform products, companion-absent startup,
paired switching, original callback/cleanup lifetime, real handoff, privacy and
clock limits, actual-device input/accessibility/AlwaysOn/battery, public builds
without private projects and version-matched source delivery. Keep source,
compilation, package, installation and observed runtime statuses separate.

References: [Apple command-line build guidance](https://developer.apple.com/library/archive/technotes/tn2339/_index.html),
[Apple build settings](https://developer.apple.com/documentation/xcode/build-settings-reference),
[Microsoft build properties](https://learn.microsoft.com/en-us/dotnet/ios/building-apps/build-properties#codesigndependson),
[Microsoft nested bundle signing](https://learn.microsoft.com/en-us/dotnet/ios/building-apps/build-items#codesignbundle).
Exact source: [Microsoft iOS27.0.10722 release](https://github.com/dotnet/macios/releases/tag/dotnet-10.0.1xx-xcode27.0-10722),
[Shared copy/signing targets](https://github.com/dotnet/macios/blob/d813e2baef17cd3a2bb5adc1e37610258d01cda3/msbuild/Xamarin.Shared/Xamarin.Shared.targets),
[SDK build order](https://github.com/dotnet/macios/blob/d813e2baef17cd3a2bb5adc1e37610258d01cda3/dotnet/targets/Xamarin.Shared.Sdk.targets),
[nested signing discovery](https://github.com/dotnet/macios/blob/d813e2baef17cd3a2bb5adc1e37610258d01cda3/msbuild/Xamarin.MacDev.Tasks/Tasks/ComputeCodesignItems.cs).
