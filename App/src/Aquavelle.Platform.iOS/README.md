# iOS platform head

The real platform head is enabled with `AquavelleBuildMobile=true`; the ordinary
solution build compiles a portable marker instead. A marker build does not verify
the iOS application.

## Reflection and linking policy

Every real iOS configuration sets `TrimMode=copy`. The current local database
uses EF Core reflection, and Avalonia also requires runtime metadata. Preserve
that metadata until a separately verified replacement can support trimming.
Copying assemblies increases bundle size and the amount of code processed by
the native toolchain.

The five authored App assemblies and both new shared assemblies (`Aquavelle.Presentation` and `Aquavelle.Assistant.Core`) are also `TrimmerRootAssembly` items with
`RootMode=All`. The [official library trimming guidance](https://learn.microsoft.com/en-us/dotnet/core/deploying/trimming/prepare-libraries-for-trimming)
describes this supported item for preserving an assembly's code. Include any
future authored App/shared assembly in this list.

Shared compiled XAML is preserved by its Framework owners. The existing
`eng/Consumer.props` import loads `eng/AvaloniaResources.targets`; its
`InnvtPreserveAvaloniaResourceRoots` target runs after `PrepareForILLink` and
preserves `Innvt.Framework.Avalonia` and `Innvt.Framework.Design` with
`RootMode=All` when those assemblies are present in the linker input. It keeps
other root items and their metadata. Keep this policy in the shared target;
do not duplicate these Framework roots in this platform head.
The captured 9 October 2026 iOS Release artifact inspection found raw UTF-8
`AdaptiveShell` Build/Populate name bytes and parsed shared resources in the
linked bundle. This is not complete MethodDef correspondence or execution of a
factory, loader, native startup or visual behavior for a later source revision.

Global copy alone did not preserve every assembly. The installed SDK still
rooted the entry assembly through `Main` alone. That removed the concrete
delegate's constructor and platform service registration from linked metadata,
causing Objective-C startup to reach Avalonia's generic base delegate. Explicit
rooting preserves those native entry points and the shared assemblies' reflection
metadata. The original delegate constructor and SDK registrar defaults are
retained; alternate registrar modes and exported
constructor workarounds did not correct the metadata loss.

The four EF assemblies (`Microsoft.EntityFrameworkCore`,
`Microsoft.EntityFrameworkCore.Abstractions`,
`Microsoft.EntityFrameworkCore.Relational`, and
`Microsoft.EntityFrameworkCore.Sqlite`) are also rooted with `RootMode=All`.
Native verification found that the EF assemblies' trim annotations still removed
thousands of methods despite global copy; the app then failed during EF startup.
Preserve EF's reflection-based model and service metadata until a separately
validated database implementation can support trimming.

The [.NET iOS build-property documentation](https://github.com/dotnet/macios/blob/main/docs/building-apps/build-properties.md#trimmode)
defines `copy` as preserving assemblies. The iOS toolchain still runs ILLink for
platform processing; `PublishTrimmed=false` is unsupported. Leave
`PublishTrimmed` unset, and do not replace this policy with deprecated
`MtouchLink` settings.

The installed SDK's `Xamarin.Shared.Sdk.Trimming.props` sets
`SuppressTrimAnalysisWarnings=true` according to the global `TrimMode=copy`
property. Its `EnableTrimAnalyzer` default remains enabled. The project leaves
both properties unset and retains warnings-as-errors. That SDK default does not
establish each dependency's actual preservation behavior; compare linked
metadata and verify native startup as well.

This project uses the Mono runtime and `UseInterpreter=true` in both Debug and
Release. The real ARM64 simulator build could not AOT-compile
`Microsoft.Data.Sqlite.dll` and its generated generic instances without this
policy. The [Mono interpreter guidance](https://learn.microsoft.com/en-us/dotnet/maui/macios/interpreter)
explains its supported handling of runtime code paths under iOS AOT restrictions.
Interpreted execution can be slower and native crash frames less informative;
measure real-device performance before distribution. The property is confined to
this iOS platform head.

The [EF Core platform guidance](https://learn.microsoft.com/en-us/ef/core/miscellaneous/platforms)
describes limitations on iOS, and its
[NativeAOT guidance](https://learn.microsoft.com/en-us/ef/core/performance/nativeaot-and-precompiled-queries)
still treats that support as experimental. NativeAOT publishing requires its own
architecture and validation; this copy/interpreter policy does not establish NativeAOT
compatibility. Simulator results also do not establish signed physical-device
Release behavior or App Store readiness.

## Presentation additions

The redesign roots both shared assemblies explicitly, preserving compiled-binding, preference serialization and companion/control metadata. Preferences use a source-generated JSON context in the shared presentation assembly. The native iOS visual adapter observes Reduce Motion, Reduce Transparency, increased contrast and application active-state notifications; these override optional effects without changing the profile/key lifecycle. The included [App README](../../README.md), [source-distribution guidance](../../SOURCE.md) and [readiness manifest](../../../Shared/release/readiness.json) describe public build inputs and coding readiness. In this coordinated organization workspace, the private `docs/AQUAVELLE_REDESIGN_CHECKLIST.md` and R217 additionally own the current verification frontier; those private records are not public build prerequisites. Older readiness logs are dated evidence. Compilation and resource inspection alone do not verify native behavior.

## Keychain signing

Simulator builds use `Entitlements.simulator.plist` to grant the app's private
Keychain access group. The SDK expands `$(AppIdentifierPrefix)$(CFBundleIdentifier)`;
without a simulator provisioning profile, this is `com.innvt.aquavelle`.
The supported [`CodesignConfigureDependsOn` hook](https://learn.microsoft.com/en-us/dotnet/ios/building-apps/build-properties#codesignconfiguredependson)
selects that file after SDK simulator detection, and
`CodesignRequireProvisioningProfile=false` applies only to simulator builds.
Keep the SDK's code-signing and entitlement embedding behavior enabled.
The [Microsoft secure-storage setup guidance](https://learn.microsoft.com/en-us/dotnet/maui/platform-integration/storage/secure-storage#iosmac-catalyst)
also requires the Keychain entitlement when developing on the iOS simulator.

Physical-device builds do not use this simulator entitlement file or its signing
override. Their default private access group comes from the SDK's signed
`application-identifier`, which combines the real provisioning profile's App ID
prefix and bundle identifier. Configure a matching Apple development or
distribution certificate and provisioning profile before device deployment;
verify their expanded entitlements on the signed bundle. The
[Apple Keychain access-group documentation](https://developer.apple.com/documentation/security/sharing-access-to-keychain-items-among-a-collection-of-apps)
explains that private app group. No shared App Group container or cross-app key
sharing is required by the current local workspace.

The storage adapter retains device-only, nonsynchronizing Keychain items.
Missing entitlement errors describe an installation permission problem; locked
Keychain errors advise unlocking. Neither case falls back to an unprotected key
file or replaces an existing database key.

## Native simulator verification

Run the canonical prepared SDK phase from the `App` directory. The included
[App README](../../README.md) and [source-distribution guidance](../../SOURCE.md)
describe the selected SDK, Framework closure and public build route. Check the
included `Shared/release/readiness.json` codingComplete value before entering the
public workflow; false readiness keeps this source revision held.

In this organization workspace, the private
`docs/platform/DEVELOPMENT_HANDOVER.md` records admitted local installations;
that document is not an input required by a portable public archive. On
9 October 2026, `App/global.json` pins SDK 10.0.401 and workload set 10.0.401.1;
the installed iOS 27.0.10722 pack recommends Xcode 27.0, matching the selected
Xcode's actual bundle version. This workspace's selected installation is actual
Xcode 27.0, build 27A266a, at the legacy-named
`/Applications/Xcode-26.1.app/Contents/Developer` path. The directory name is not
the product version. This metadata pairing does not establish a build or
simulator result on this or another machine. Select a compatible installed
SDK/Xcode pair, resolve `DEVELOPER_DIR` from `xcode-select -p`, and check it again
after an upgrade.

For this active coordinated shared-machine procedure only, also require the
private current R217 gate, the coordinator's one-use SDK slot and accepted phase
custody that records the real child wait and raw streams. Ordinary contributors
use the included public inputs and workflow on their own machines without
private Root receipts. The following portable-export example follows the
canonical iOS route in `Shared/release/public-client-ci.yml`. Set the absolute
SDK executable first. For the organization workspace, substitute its actually
admitted Framework location for the included `Dependencies/InnvtFramework` path.

```sh
AQUAVELLE_WORKSPACE_ROOT="$(cd .. && pwd)"
INNVT_FRAMEWORK_ROOT="$AQUAVELLE_WORKSPACE_ROOT/Dependencies/InnvtFramework"
# Set AQUAVELLE_DOTNET_EXECUTABLE to the absolute selected SDK executable.
DEVELOPER_DIR="$(/usr/bin/xcode-select -p)" \
python3 "$INNVT_FRAMEWORK_ROOT/scripts/bootstrap-owned-sdk.py" \
  --consumer-root "$AQUAVELLE_WORKSPACE_ROOT/App" \
  --consumer-name Aquavelle \
  --dotnet "$AQUAVELLE_DOTNET_EXECUTABLE" \
  --host-config "$AQUAVELLE_WORKSPACE_ROOT/App/nuget.config" \
  --owned-source-key innvt-owned-sdk -- phase \
  "$AQUAVELLE_WORKSPACE_ROOT/App/scripts/sdk-phases/ios-simulator.json" \
  "-p:InnvtFrameworkRoot=$INNVT_FRAMEWORK_ROOT" \
  "-p:InnvtBuildArtifactsBase=$AQUAVELLE_WORKSPACE_ROOT/App/artifacts/innvt-sdk-phase"
```

This checked-in example selects Release and performs workload restore, restore
and build in one owned phase. It requires no excluded private Debug binding.
The public phase plans and host guards remain in the included App and Shared
source. During the active shared-machine procedure, do not bypass the admitted
phase with direct `dotnet build` or `dotnet clean`; its generated output and
shared package ownership must remain bound to the actual phase journal.

Native verification is separate from compilation. Select an actually compatible
owned simulator/device and the completed package at
`bin/<configuration>/net10.0-ios/iossimulator-arm64/Aquavelle.Platform.iOS.app`,
with identifier `com.innvt.aquavelle`. Preserve existing profiles, device data and
keys; do not erase or uninstall an existing device to obtain a verification
result. Physical-device signing and performance need their separate evidence.

For this coordinated organization workspace only, future simulator verification
selects the iOS 27.0 runtime only. A native query, install, launch or screenshot
still requires a separate exact-device lease. This source policy proves no
installed runtime, available device or authority to change either. The project's
`SupportedOSPlatformVersion` remains 16.0; the shared simulator selection does
not raise that deployment minimum or require other contributors to copy this
workspace's runtime configuration. Its nominated real CLI is
`/Library/Developer/PrivateFrameworks/CoreSimulator.framework/Versions/A/Resources/bin/simctl`
with the selected developer directory. On this machine, the selected Xcode shell
wrapper reached through `xcrun simctl` or its developer `usr/bin/simctl` can run
first-launch setup, so that wrapper is outside the admitted no-first-launch
route. The nomination is not a portable path requirement or a device/service
grant. Recheck the actual tool and lease at native admission; this workspace's
Simulator.app foreground, menus, input and capture remain outside the owned
launch/screenshot turn. Other contributors must use tools and devices actually
configured for their own host rather than infer availability from these paths.

The older readiness run observed that an incremental build generated the correct
simulator `.xcent` while retaining a native executable without its entitlement
section. A scoped clean corrected that dated output. For this coordinated
shared-machine workflow, request a separately admitted finite generated-output
transition when stale link output is actually found, then rebuild through the
canonical phase; the old clean result grants no direct clean, deletion or SDK
replay here. On any host, check the current executable's embedded entitlements
and native Keychain behavior rather than only the generated plist.

App startup, local profile save, process restart, and persisted data must be
checked while the optional Server is stopped. The platform registers Keychain
storage and excludes the local database directory from backups before database
initialization. Observe actionable startup errors instead of assuming that a
successful native package is sufficient.

The older readiness-run logs, evaluated properties, owned device identity,
runtime metadata and observations in
`docs/readiness/verification/mobile/IOS_RESULTS.md` remain dated evidence.
Those private records and this workspace's sole redesign checklist/current
handover describe its dated verification frontier; they are not required public
build inputs. Use the included App README, SOURCE and readiness manifest for the
public source boundary. Human workflows, physical-device signing and performance,
and App Store distribution remain separately configured and verified work.
