# Aquavelle

Open-source client applications and shared libraries for **Aquavelle** (`AquavelleFoundation/Aquavelle`), licensed under the **Mozilla Public License 2.0 (MPL-2.0)** — see [LICENSE](LICENSE), [NOTICE](NOTICE), and [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

## Repository Layout

- `App/` — Cross-platform client applications, UI, domain, application, and infrastructure layers (`Aquavelle.slnx`), plus watch/mobile heads and packaging scripts.
- `Shared/` — Shared client domain/presentation libraries (`Aquavelle.Shared.slnx`), contracts (`Aquavelle.Platform.Contracts`), localization packs, generated design assets, and architecture tests.
- `.github/` & `.githooks/` — Zero-leak CI guardrails (`.github/workflows/zero-leak-ci.yml`), pre-push hook (`.github/hooks/pre-push-zero-leak.sh`), Gitleaks config (`.gitleaks.toml`), and `@jirankurian` ownership (`CODEOWNERS`).

## Open-Source Build Boundary (`InnvtFrameworkMode=OpenSource`)

- Public open-source builds compile cleanly with `InnvtFrameworkMode=OpenSource` (automatic default in CI and standalone checkouts), consuming public Apache-2.0 `Innvt.Framework.Contracts*` NuGet packages with zero private `Framework` source (`Dependencies/InnvtFramework/`) or private `Ava`/`Omega` binaries bundled.
- Strictly private backend services live separately in `AquavelleFoundation/Aquavelle-Server` (never mirrored or merged into this repository).
- See [SECURITY.md](SECURITY.md) for CNSA 2.0 post-quantum security standards and disclosure guidance, and [CONTRIBUTING.md](CONTRIBUTING.md) for contribution guidelines.
