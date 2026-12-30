# Gateway client SDK

Create an owned `HttpClient` with `PlatformTransport.Create`, configure a deployment gateway and supply callbacks for the current token/profile. The SDK holds no credentials in source, grants no permissions and owns no caller stream or transport lifetime. Public calls work without a token when the endpoint permits them.

Only configured-origin versioned API routes are accepted. Redirects and ambient cookies must stay disabled. JSON responses/errors and streamed SSE lines are bounded while reading, cancellation flows through requests, and failures expose structured `PlatformProblem` values instead of echoing arbitrary upstream bodies. Serialization uses explicit public wire metadata.

JSON/error/upload operations retain one finite deadline through token resolution, headers and body consumption. It defaults to the supplied transport timeout (five minutes if that timeout is infinite), and a consuming host can set `requestTimeout` explicitly. `ResponseHeadersRead` never releases that body deadline. Event-stream establishment has the same deadline; after valid successful stream headers, the caller owns the live reader's cancellation lifetime.

`ReadAssistantEventsAsync` and `ReadPlatformUpdatesAsync` share bounded SSE transport and explicit event metadata. Notification updates contain typed authorized records and status, rather than arbitrary payload or secret bags. Hosts cancel live readers on context change, navigation/lifecycle teardown and sign-out. A dropped partial event never establishes a completed assistant run.

Notification sequence numbers are connection-local signals, not durable delivery cursors. Refresh the canonical paginated notification list on a change signal and after reconnecting; use its persisted read state rather than treating a streaming sequence as proof of delivery.

Capture token/profile context consistently when an account switches; cancel or discard obsolete UI requests. Preserve drafts on network errors. Generate one idempotency key for an exact reviewed action and recover its receipt after uncertain outcomes; do not silently create a new key or resend external effects. Token refresh, OS storage, UI revision/conflict states and native browser login belong to the consuming host.

The SDK snapshots the acting profile before resolving credentials and checks it again after the asynchronous callback. Hosts must also cancel requests when their account or context generation changes; a profile identifier alone cannot detect an account change or a switch away and back.

`UploadMediaAsync` preserves caller stream ownership and accepts only `attachment` or restricted `guardian-verification` purpose. `UploadCaptionAsync` binds a WebVTT upload to the media identifier, its positive source revision and a normalized BCP 47 language. Uploaded captions remain unreviewed until the responsible Server workflow accepts that exact revision.

Tests/builds for this iteration remain deferred until the entire coding gate closes. A source implementation is not live-provider, native-device or external-equipment acceptance. Authored SDK source uses MPL 2.0.

## Deliberate selected-server declarations

`PlatformClient.ReadServerCapabilitiesAsync(gateway, ct)` is a separate public metadata read. It creates and disposes a fresh `PlatformTransport.Create` transport with redirects and cookies disabled and empty default headers. It cannot reuse a signed client's bearer, token/profile callbacks or default headers. Its fixed `api/v1/capabilities` request sends `Cache-Control: no-cache, no-store` and accepts one bounded successful JSON response (16 KiB), a ten-second whole-request/body deadline and caller cancellation. Non-success replies retain the existing SDK’s bounded 64 KiB problem interpretation. Unsupported schema, missing/duplicate/unknown areas, redirects, malformed data and older servers remain failed/unknown checks; there is no cloud fallback or endpoint adoption.

The schema describes eight routing declarations (`configured`, `disabled`, `unknown`) and explicitly excludes federation. It is not live service availability, account permission, identity membership, AI-provider eligibility or a complete operation catalogue. The native host owns deliberate entry, the selected published gateway and actor/source currentness through the original full Task. Discovery is not required for ordinary local use, connection or sign-in. No credentials or user content are included in this public read. New source cases, including the actual fresh-handler loopback scenarios, remain UNRUN until the whole coding gate.
