# Market listing capture custody

This is a source-only C candidate for the actual Market `DiscoveryViewModel` and
`ListingEligibilityEditor` owners. Pending R1082, H1, D01 and pruning remain
Pending. No build, test, SDK, helper, native, browser or Figma execution supports
this candidate. The maintained cases below are authored **UNRUN**.

One public `FormRecoveryRetentionScope(16)` belongs to this Market editor object.
Its fresh `FormRecoverySession<MarketListingRawForm>` epochs all use the public
explicit policy `(16, 1)` and that same scope. The two actual capture sites are
Save draft and Load eligibility. A mixed family of sixteen admitted captures
fills the scope; the next save or eligibility query is refused before receiver,
producer, Busy or request entry. Raw editing, clear, discard, restore and actor
changes do not refund admitted custody. The existing list refresh remains an
ordinary read. Another actual editor instance has its own scope. Haven retains
its separate family in the shared owner.

Before `TryAdmitSubmission`, a passive prefix roots the exact pre-call session,
snapshot and immutable raw input. It directly retains each returned ticket,
actual typed work and original action before later bookkeeping. Construction,
common capture and original list insertion share one try region: raw FIRST is
retained before optional failure collection/reporting. No-ticket admission
failure keeps one actual prefix and refuses later submissions across epochs;
it does not invent a ticket, retry admission or rethrow the retained exception.
Successful, faulted and cancelled full Tasks, observed returns and resets never
acknowledge or retire work. Original Task/DTO/FIRST owners remain intact.

Later unknown-admission feedback uses `ui.form.custody.held`, never an old
actor's retained private exception message:

> An earlier attempt is still unresolved. Your draft stays in this form. Further submissions are unavailable.

An actual false capacity result instead uses `ui.form.custody.full`:

> Earlier work is still retained. Your draft stays in this form. Clearing the form or switching profiles won’t make room for another submission.

Both existing EN entries are shared dependencies; this candidate changes no
locale file. Feedback rechecks the current publication, Status/Busy read, actor,
editor, raw snapshot and input revision, including failed copies and ABA changes.
Both entry fences precede required raw copying; the eligibility fence also
precedes missing-resource eligibility guards and accepts nullable recovery.
`HasDraft` excludes only the exact passive held FIRST identity. The held fence's
`??=` preserves a genuine current copy error B, so clear/reopen and raw editing
stay available while real current failures and raw drafts remain dirty.

The original save and eligibility cores, parsing, full draft tail, authenticated
gateway calls, revision and saved-proof provenance, bounded proof validation,
product and evidence values, selected-file cleanup and original Task release
semantics are preserved. Saving continues to force India/INR through the existing
listing input. Rights, adult/trade/India delivery checks, enquiry/reply,
publication review and actual commit/acknowledgement policy are unchanged.
Local custody supplies no market permission, eligibility result, publication,
delivery receipt, moderation result or proof of remote cleanup.

`MarketListingFamilyCustodyTests.cs` extends the existing `CloudSessionTests`
fixture, real gateway and generated commands. Its seven maintained methods have
twenty UNRUN rows: two mixed-family seventeenth refusals; six successful/faulted/
cancelled actual full-Task cases; two real null-proof constructor-prefix cases;
two pending original Task/late DTO cases; six Status/raw ABA/failed-copy/actor
ABA/editor/Busy ABA feedback cases; one bounded raw-copy refusal; and one
read-only/independent-editor case. The real constructor seam uses the existing
raw proof copy's accepted null row followed by the original `Fingerprint`
dereference inside receiver construction. Eligibility first loads an actual
synthetic returned empty proof array to establish its original proof revision.
No production fault hook, new runner or artificial OOM mechanism is introduced.

No-return admission throws and allocation failures cannot be deterministically
produced through this fixture without an invented hook. Prefix/list-add FIRST,
the later held UI clear/reopen sequence, current-copy-error B protection and
checked generation/input exhaustion therefore retain explicit source-reviewed
UNRUN coverage gaps. The cases' synthetic replies demonstrate neither a real
server commit nor real policy, identity, account, file or network state.
