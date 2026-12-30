<!-- SPDX-License-Identifier: MPL-2.0 -->
# Optional local language and font packs

Aquavelle accepts an explicitly selected `.aqpack.json` file. Packs are optional: the reviewed English reference and system font fallback remain available without a connection or imported pack. A selected BCP 47 identifier describes language preference; it does not certify translation, speech, moderation or glyph coverage. Those capabilities report their own quality.

The public schema and validator are [LocalePacks.cs](../src/Aquavelle.Platform.Contracts/LocalePacks.cs). `PlatformJsonContext` provides reflection-free camelCase JSON metadata. Native and browser adapters validate the same data before persistence, font parsing or activation. No executable code, remote URL, CSS, archive extraction or network font fetch belongs in a pack.

| Property | Meaning |
| --- | --- |
| `manifest.schemaVersion` | `1`; unknown versions require an updated application |
| `manifest.packId` | Stable lowercase ASCII letters/digits/hyphen, 3–64 characters |
| `manifest.target` | `app` or `website`; their reference catalogues are distinct |
| `manifest.languageTag` | Well-formed BCP 47 identifier, including script/region/private-use semantics |
| `manifest.referenceCatalogSha256` | SHA-256 of the exact original reference catalogue bytes; mismatches are stale |
| `manifest.publisher` | Contributor attribution, never an expertise or approval badge |
| `manifest.quality` | `machine-preview` or `community-review-pending`; both remain unreviewed |
| `manifest.licenseSpdx` / `licenseText` | Translation reuse terms and retained full licence text |
| `manifest.pluralRules` | Bounded data describing integer count categories |
| `messages` | Original reference key to translated plain resource value |
| `plurals` | Original plural key to `{ "forms": { "one": "…", "other": "…" } }` |
| `fonts` | Optional individual OpenType/TrueType faces, hashes, declared scripts and licence texts |

The whole UTF-8 file is bounded to48 MiB. It may contain at most2000 simple messages,200 plural messages and3 fonts; each font is at most24 MiB and total font bytes at most32 MiB. Message values retain independent grapheme and byte limits and cannot be blank, so imported controls retain visible and accessible names. Adapters reject duplicate JSON properties and unknown resource keys. Partial catalogues fall back to the reference message and its reference grammar together. Importing a pack does not change the selected language automatically or upload the file to Server.

Translation licence identifiers are MPL-2.0, CC-BY-4.0, CC-BY-SA-4.0, CC0-1.0, Apache-2.0 or MIT. Font identifiers are OFL-1.1, Apache-2.0, MIT, BSD-2-Clause, BSD-3-Clause or CC0-1.0. These allowlists describe supported import terms, not proof that a contributor owns the bytes. Contributors must supply accurate attribution and the complete applicable licence. A SHA-256 match establishes integrity, not authorship or translation quality.

## Integer plural messages

Count helpers accept nonnegative integers up to2147483647; decimal quantities use separately formatted measurements. A rule contains a category (`zero`, `one`, `two`, `few` or `many`) and `anyOf`, an OR of AND clauses. Each condition compares count, or count modulo a positive integer, to an inclusive `minimum`/`maximum` range; `negate` reverses that membership. Modulo0 means use count unchanged. Rules are bounded to5 categories,12 clauses per category and8 conditions per clause, with modulo at most1000000. The first matching category wins; otherwise it is `other`. Every plural resource requires `other`.

```json
"pluralRules": [
  { "category": "one", "anyOf": [[
    { "modulo": 0, "minimum": 1, "maximum": 1, "negate": false }
  ]] }
],
"plurals": {
  "Project.Count": { "forms": {
    "one": "{count} project", "other": "{count} projects"
  } }
}
```

This excerpt illustrates English integer grammar; it is not a complete pack. Other languages may supply different bounded rules. Templates substitute the literal `{count}` with the independently selected regional number format, without evaluating expressions. Original English fallback always uses English grammar, even when content language differs. Resource revision, review and grammar are reviewed together. This boundary is narrower than full [Unicode CLDR plural operands](https://unicode.org/reports/tr35/tr35-numbers.html#Language_Plural_Rules): fractional counts and ordinals are outside the integer helper.

## Font registration and honest coverage

A font entry has `familyName`, four-letter `scripts`, `sha256`, `licenseSpdx`, `licenseText` and base64 `data`. The name is a bounded ASCII family identifier. The data must start with the individual TrueType or OpenType signature, match the stated hash and satisfy the size policy; collections and web-font wrappers are unsupported. Actual platform font parsing must succeed before resources activate. An invalid face retains the previous language/fonts and reports the error. Declared scripts are contributor claims, not a test that every codepoint, shaping sequence or emoji is supported.

Native adapters register local bytes through [Avalonia's font collection boundary](https://github.com/AvaloniaUI/Avalonia/tree/12.1.3/src/Avalonia.Base/Media/Fonts), with an owned `fonts:` collection and platform glyph parser. Website uses local byte buffers through `FontFace`, without constructing remote font URLs. System fallback remains available for characters absent from the imported faces. Native/RTL/IME/large-text and actual shaping observation remain required final checks; source support must not be reported as universal tested rendering.

Packs have no ability to grant `reviewed` or `community-reviewed` labels. Those require Aquavelle's separate review process and a matching reference revision. Changed original resources invalidate a pack's match. The initial reference is English; unavailable translations remain explicit original-language fallback.
