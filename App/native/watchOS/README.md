<!-- SPDX-License-Identifier: MPL-2.0 -->
<!-- Copyright Aquavelle contributors. -->
# Aquavelle watchOS companion

This native SwiftUI client shows a deliberately reviewed, read-only copy of one
saved local project and up to50 saved tasks. It does not sign into a Server,
edit tasks, publish, send messages, control equipment or infer guardian/adult
permission. The original phone workspace remains the data and action owner.

## Data and transport

On iPhone, open a saved local project and choose **Review watch copy**. The
existing owned command activates Watch Connectivity only on this explicit
entry, captures an opaque adapter-owned original paired recipient/session token,
joins the original project/entry reads and refuses a changed loaded
scope. The exact review shows the project title, every copied task title/status,
paired-Watch destination and absolute expiry. Notes, descriptions, task bodies,
attachments and raw editor text are excluded. **Send this copy** consumes that
one review; another send requires a new explicit review.

Both apps must be activated and reachable for the live exchange. The phone sends
a content-free offer containing only a fresh transfer ID. The active watch makes
a content-free Data request containing that transfer and a fresh one-use nonce.
Private bounded Data returns only through that exact incoming request's native
reply handler, binding nonce, transfer, project and exact reviewed values. There
is no fresh default-counterpart send carrying private project content. The watch
settles the original offer reply only after acceptance, refusal or request error.
No application-context, queued user-info, file or complication payload is used.
Acceptance means only accepted in watch memory. A failure after private reply
entry may have an unknown outcome and never triggers automatic resend.

Preparation, sending, request admission, final receipt and phone continuation
check the original adapter-issued recipient, native session and activation
generation. Native inactive/deactivated/watch-state/reachability-loss callbacks
retire local routing admission at callback entry before UI dispatch. There is no
automatic reactivation, and explicit activation refuses while an original send,
activation callback or admitted incoming reply remains unsettled. A changed
paired target requires a fresh explicit review. These are local guards and an
origin-bound reply route, not an OS pairing-atomicity or instantaneous remote
revocation claim. Apple routes the reply to the original counterpart request;
no recipient selector is fabricated for default-session send APIs.

Native invocation errors, actual callback settlement and cleanup remain separate.
A synchronous invocation throw records its error and retains the original native
callback owner; cancellation/expiry does not fabricate settlement. An already
admitted incoming reply is drained even if the original offer fails. All acquired
native inputs are released after those original owners settle, with original
failure first and later cleanup failures retained. An unresolved native callback
can therefore keep the owned command pending; it is not silently retried.

The activation callback, original Data request and phone continuation each own
their real UI-dispatch operation through the same private product-local source
boundary. It retains the actual `InvokeAsync` operation and `GetTask()` outcome,
including already-aborted or subsequently aborted dispatch. Each native caller
keeps its own one claimant and completion condition. A Data request releases its
original incoming count/sender drain only after both UI-operation settlement and
the exact original reply/input work. The sender rechecks original offer/reply
failures after that drain: private reply entry followed by a recorded delivery
failure remains unknown even if an earlier offer receipt arrived first.
Activation completes its original result
only after the native activation callback has actually arrived, its one UI
claimant has handled ready/refusal, and that actual dispatch has settled.

An actual aborted dispatcher operation can produce refusal; it does not stand
in for an unreceived native callback. A dispatcher invocation that was entered
but never returned its operation remains owned and unresolved, as does a
returned operation whose actual Task could not be observed. No cancellation,
timeout, retry or replacement task fabricates settlement. Retirement notices
remain separate: native generation admission is retired synchronously before
their best-effort UI notification; they do not promise a reply or ready result.

The reviewed phone UTC expiry is nominally two minutes from review creation.
The receiver also caps its monotonic display lease to120 seconds after receipt.
The devices do not share a synchronized clock: the parser allows up to60 seconds
of future copy-time skew, so this is not a proof of a strict two-minute wall-time
bound from phone review across devices. Transport delay and clock changes can
shorten or shift the accepted presentation; no old copy is automatically renewed.
The watch shows the copy time and expiry, requires explicit reveal, and discards
private presentation on inactive/AlwaysOn, reported reachability loss or session
retirement. Reconnect/reactivation needs a new phone-authorized exchange.
`isReachable == false` means live messaging unavailable; it does not establish
physical disconnect or remote lock. Phone scope changes cannot synchronously
recall already delivered bytes: accepted content may remain visible until the
watch observes retirement or the short lease expires. Neither transport nor
managed cleanup claims erasure of OS/runtime copies.

There is no application-owned disk cache, restored copy, queued refresh or
standalone login. With the companion absent the client shows reconnection
instructions and non-sensitive controls. Retained offline sync is a separate
privacy/retention feature, not supplied by this first companion.

## Deliberate continuation on an active iPhone

**Continue on active iPhone** sends one explicit content-free Watch Connectivity
request containing only the protocol kind and the original opaque transfer ID.
The person must first open Aquavelle on the iPhone. Reachability does not prove
that its UI is active; the phone checks its own actual application state. The
request cannot unlock or foreground it and never changes a task. The OS may wake
the iPhone app in the background; that does not satisfy this active-UI check.

The phone admits at most one original incoming continuation owner, separately
from the earlier copy sender. It checks the exact original paired recipient,
native session/generation, nominal and monotonic expiry, local profile input
stamp, saved project/task versions and workspace lifetime. It consumes the
original continuation grant before invoking the existing Main workspace route.
Changed, unknown, expired, cold-process or inactive-phone requests are refused.
No copied title, profile identifier, body, credential or connected permission is
sent back. This local navigation intent is separate from the retired on-watch
visibility grant, without allowing old private content to reappear.

The response reports `opened` only after that exact original Main continuation
returns success. A transport acknowledgement is not navigation evidence.
Guards before navigation entry can return refusal. Once the original navigation
callback is entered, a false result or exception remains `unknown`: navigation
may precede a failed postcheck. A malformed reply or delivery error after native
entry also remains `unknown`. The watch offers one attempt for each
revealed copy, never an automatic retry. The iPhone reply owner remains counted
through both the actual original UI dispatch operation and native reply/input
cleanup. The adapter owns the genuine `InvokeAsync` operation and observes
`GetTask()`: a dispatcher can silently abort instead of throwing, including
before returning its operation. Actual dispatcher abortion sends refusal through
the same one claimant; it is never treated as a native timeout or retried.
A dispatcher admission error is retained even if the original UI claimant
already settled. An entered dispatcher invocation that throws without returning
its operation remains owned and unsettled: enqueueing may precede that error.
Failure to observe a returned operation also does not fabricate completion.
Only proven non-entry can exclude an original dispatch operation. Malformed,
duplicate and late requests use an
independent content-free refusal stack. The watch retains its original request
owner until an actual native reply/error callback; expiry is not settlement.

The selected Avalonia.iOS12.1.4 base already provides real scene initialization,
OAuth/custom-URL forwarding and browser activity handling. Its activity method
is nonvirtual, and its internal sealed scene delegate routes custom activities
through a private interface which this product cannot extend. This companion
therefore does not advertise an unbound custom `NSUserActivity`, hide a base
method, copy a private window host or claim system Handoff/background launch.
That broader native continuation feature remains pending a supported public
lifecycle extension. The AppDelegate keeps the original base scene/OAuth path.

The receiver admits copy replay using its one-use offer, nonce and active epoch;
wall-clock copy time is not a global ordering authority. UTC expiry and monotonic
elapsed time bound visibility and phone continuation. Expiry observation runs
only while an actual copy has a finite lease; there is no empty idle poll.

## Native inputs and branding

`AquavelleWatch.xcodeproj` and its shared scheme declare a single native watchOS
application, device family4, a watchOS10 deployment minimum for the selected
SwiftUI APIs, and the existing companion `com.innvt.aquavelle`. The watch bundle
is `com.innvt.aquavelle.watchkitapp`. It is dependent, with no watch-only or
independent-install claim. Swift5 is the source-language mode, not a replacement
for the workspace's selected Apple toolchain.

The build must receive `AQUAVELLE_DISPLAY_VERSION` and `AQUAVELLE_BUILD_VERSION`
from `App/Directory.Build.props`; the project supplies no conflicting version
fallback. Signing/team, simulator-versus-device, selected Developer directory,
outputs and resource allowance belong to the workspace build owner.

The native Xcode project references the canonical Shared watchOS catalogue
directly. The one Shared icon generator writes its approved1024 PNG using the
exact same original SVG/square policy and PNG buffer as iOS. Asset sidecars
preserve the grant and trademark boundary; the SVG is unchanged and there is
no second editable Watch icon master. The native accent
reads the exact bundled `Shared/design/tokens.json` public brand overlay. Other
visuals use native SwiftUI semantics, with no separate neutral palette or generic
UI toolkit. Full inherited style/material fidelity remains a shared design duty.

English is the reference string catalogue. Other UI languages fall back to it
until reviewed catalogues exist. Saved Unicode titles are kept whole; layout is
scrollable with native text sizing and system accessibility semantics. Actual
Crown/touch/voice, large text, RTL/script rendering, AlwaysOn, battery and device
behavior require native qualification.

This Xcode project does not by itself embed/sign its output into the .NET iOS
bundle. Paired distribution needs the selected iOS build's supported watch-app
reference/packaging integration, complete corresponding source and actual
package verification. A plain iOS DLL or an unbuilt project is not an installed
watch client.

Lifecycle reference: the selected [Avalonia12.1.4 AppDelegate](https://github.com/AvaloniaUI/Avalonia/blob/2d79ba55fae1b1e71c69f93a668080c9029e6a31/src/iOS/Avalonia.iOS/AvaloniaAppDelegate.cs)
and [scene delegate](https://github.com/AvaloniaUI/Avalonia/blob/2d79ba55fae1b1e71c69f93a668080c9029e6a31/src/iOS/Avalonia.iOS/AvaloniaSceneDelegate.cs),
with the exact [.NET Watch Connectivity callback contract](https://github.com/dotnet/macios/blob/d813e2baef17cd3a2bb5adc1e37610258d01cda3/src/watchconnectivity.cs).
