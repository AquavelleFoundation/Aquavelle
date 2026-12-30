<!-- SPDX-License-Identifier: MPL-2.0 -->
<!-- Copyright Aquavelle contributors. -->
# Native Wear companion source foundation

This explicit .NET Android head is a dependent Wear OS3+ (API30+) companion,
with no Avalonia rendering shell, server login, background sync, private disk
store, task mutation, Tile, complication, voice or notification claim. Its first
source slice is not a connected or runtime-qualified client: the screen says
that phone transport is not yet implemented. No Data Layer listener, service,
package dependency or phone DI registration exists in this slice. Do not present
it as a usable paired workflow or completed R1107.

`AquavelleBuildWear=true` selects the native Android target; the default neutral
marker is net10.0 and requests no Wear workload. The prepared phase
`App/scripts/sdk-phases/wear-arm64-source-build.json` uses the existing original
owned SDK/build operation, same App version/global SDK, arm64 tuple and Android
build kind. It does not install, launch, sign for distribution or publish. No
script, alternate SDK owner or nested process runner is added. Source, restore,
build, package, installation and observed behavior remain separate statuses.

The native foreground viewport has a strict product AQWATCH1 reader, hidden
incoming copies, explicit reveal/forget, no durable data, no screenshot/recents
snapshot, nominal UTC expiry and an independent at-most120second elapsed-clock
receipt cap. Pausing, losing focus, recreation, locking or expiry clears display
authority; resuming never restores a copy. A15second, one-use challenge binds
transfer, nonce, actual incoming phone node and foreground epoch. The future
adapter must supply the actual native sender; arbitrary strings, a parser result
and pairing alone are not approval or account authority. Native memory clearing
is not a cryptographic zeroization guarantee. A remote phone cannot retract an
already accepted copy instantaneously.

The wire reader validates exact canonical GUIDs, strict UTF8,200grapheme/800byte
titles, unique task IDs, flags, bounds, dates, transfer/nonce and EOF. It preserves
saved text without normalization, slicing or global wall-clock replay ordering.
The independently encoded literal fixture and malformed-input cases are source
definitions only, UNRUN. Cross-language/native interoperability is unverified.

The Android phone and Watch must use `com.innvt.aquavelle` and the same signing
certificate for Google Data Layer. Different package names do not communicate.
A real adapter must explicitly review the actual Watch node and its route with
the exact saved copy, preserve the existing opaque adapter-issued recipient and
original phone scope/callback owners, and never silently switch recipients or
providers. Google Data Layer can use Bluetooth OR encrypted relay through Google
servers. The API does not offer a Bluetooth-only promise here; this possible
Google intermediary must be visible before Send. Success from `sendMessage`
means queued, not delivered; an actual accepted in-memory reply is required.
Only paired Android-phone/Wear devices are in scope, not an iPhone bridge.

No Google package is acquired by this slice. A later adapter must source-qualify
actual C# bindings for current Google MessageClient RPC/node semantics, platform
availability, cancellation and original callback/listener cleanup. Current
published Microsoft binding is Xamarin.GooglePlayServices.Wearable120.0.1.2,
Java20.0.1. MIT bindings and Android SDK terms remain distinct; actual dependency
and redistributed licence graphs require the final gate. No version or API
signature is fabricated into this first source.

Shared generated Android icons are linked unchanged. The same public Framework
application-notice inventory is imported once by this independent native head;
App and retained third-party legal texts are embedded and browseable. Public
source selection already includes App/native and App/scripts; Root must renew
the authoritative source manifest/readiness before adopting additions. Existing
English UI reference, native system fonts and resource fallback are not reviewed
worldwide translations or script-font coverage. Full token theme projection,
large text/round/rectangular layout, rotary/touch/voice, AlwaysOn/power, real
pairing/reconnect/absent-phone/expired-auth, explicit phone continuation and
Tiles/complications/notifications remain pending R1107/R1112.

References: [Wear Data Layer](https://developer.android.com/training/wearables/data/overview),
[Google MessageClient](https://developers.google.com/android/reference/com/google/android/gms/wearable/MessageClient),
[Microsoft Wearable binding](https://www.nuget.org/packages/Xamarin.GooglePlayServices.Wearable),
[.NET Android](https://learn.microsoft.com/en-us/dotnet/android/getting-started/installation/net-android).
