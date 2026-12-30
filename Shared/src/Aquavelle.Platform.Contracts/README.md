# Public platform contracts

Contracts use camelCase JSON, GUID identifiers, UTC ISO-8601 timestamps and `yyyy-MM-dd` dates. Successful endpoints return their DTO directly; failures use `PlatformProblem` with a stable code/trace ID. `Page<T>` cursors are opaque. Versioned routes start at `api/v1/`.

Account identity, selected acting profile and resource authorization are separate. A GUID or client header does not prove membership. Prepared consequences bind exact server-owned payloads, profile, recipient/audience, resource revision and expiry. A guardian's hash-bound action review does not create trade/equipment authority for a child.

Typed content-kind details replace an arbitrary document attribute bag. Schema-registered tool arguments use JSON elements because different registered tools have different input shapes; they remain validated against Server policy. Explicit generated JSON metadata supports trimmed/native clients without reflection fallback.

Language identifiers use BCP 47 syntax independent of installed OS cultures. `LocaleRules` validates syntax, not IANA registration or rendering/translation coverage. `UnicodeLimits` measures committed graphemes and UTF-8 bytes separately. Translation quality and source revision remain explicit. A selected language never implies that UI, speech, AI or moderation supports it equally.

The media interface expresses playback availability and lifecycle separately from native player ownership. Media URLs/renditions require authorized Server access; the contract never grants public access to private attachments. All public authored contracts use MPL 2.0.

Provider, acknowledged run and history contracts carry their own model ID, immutable revision and serving-configuration hash. Empty legacy fields mean unrecorded provenance. Configured availability requires operator verification; these fields do not demonstrate a successful inference or authorize fallback to another provider.

Local language packs carry exact original catalogue hashes, bounded integer plural rules and licensed font bytes. Import does not establish reviewed translation or script coverage, select a language, or authorize a network download. Runtime adapters validate duplicate properties and actual font parsing before activation.

Marketplace categories and Haven experience/curation identifiers have canonical public lists; presentation uses translated descriptors. Listing products are public seller descriptions. Eligibility evidence, required policy evidence and review reasons use a distinct private owner/reviewer response. Current policy/evidence and trading-party authorization govern publication, with missing policy remaining review-required. Haven's no-zoo/no-captive-entertainment field is a revision-bound host declaration requiring curation; it is not an external certification.


`ProjectSnapshotInspector` is a pure AOT-compatible C# inspection owner for the existing plaintext `org.innvt.aquavelle/connected-project-snapshot` schema 1 producer. It validates complete bounded raw UTF-8, duplicate/unmapped/required shape, actual nullable omissions, per-kind IDs, supported domain values and exact metadata-only coverage before returning a minimal immutable set of **file claims** and counts. Current-producer NFC/language normalization and double round-trip literal restrictions are compatibility checks; they are not a general canonical-JSON format, signature, authenticated integrity or provenance mechanism. Media metadata and content revisions remain distinct; processing status is an untrusted bounded string, including quarantined or failed states. The metadata-only file cannot demonstrate the original richer `ProjectDto` 1 MiB serialization budget or present media availability. No source/current-clock, rights, conflict mapping, destination, archive decryption, attachment fetch, network, storage or import operation follows.

The native local-file adapter owns bounded read/EOF, temporary byte clearing, original Tasks and once-only cleanup. `Inspect` never mutates caller-owned input or claims managed-string zeroization. There is no published browser C# bridge or schema1 language adapter in this change; browser inspection remains pending rather than uploading plaintext merely for validation. The existing saved-snapshot DTO/serialization and all Server/SDK/BFF/local `AQVBACK1` contracts stay unchanged.
