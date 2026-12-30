# Public source ownership

Aquavelle's owner selected standard MPL 2.0 on 4 October 2026 for the App and required public Shared source. `App/LICENSE` and `Shared/LICENSE` contain the unmodified Mozilla text. Adjacent `NOTICE` files identify the covered authored trees and preserve third-party ownership. SPDX headers identify source files; asset sidecars preserve formats and original artwork bytes where a header is unsuitable.

| Material | Ownership and distribution |
| --- | --- |
| Aquavelle-authored App files | MPL 2.0 |
| Required Shared contracts, SDK and Aquavelle assistant/presentation facades | MPL 2.0 |
| Required portable Innvt Framework source | Original per-file/project terms retained; currently MIT, Apache-2.0 and covered MPL-2.0 source coexist |
| Shared generators, product inputs and generated design representations | Aquavelle generator/outline portions retain MPL 2.0; filled icon portions retain Apache-2.0. Mixed browser icon files identify both through adjacent sidecars and original notices; preserve input/source correspondence. |
| Supplied unchanged logo and original welcome illustrations | Public asset licence identified in sidecars/notices; trademark rights remain separate |
| Covered Shared browser assets/source | Original per-file terms and mixed icon sidecars apply. Provide covered corresponding source when distributed through Website; the public Shared data/sidecar and canonical inputs supply this without including private Website implementation. |
| Third-party packages, fonts, native libraries and tools | Original terms and notices; never relabel as Aquavelle ownership |
| Aquavelle-authored required-service baseline files expressly selected by Server/REUSE.toml | Standard MPL 2.0 under the later self-hostable direction; Server/NOTICE and Server/SOURCE.md define the deliberate boundary. Separate supported source delivery and complete notices remain pending. |
| Optional unselected Server and Website implementation | Private separate files; excluded from the App source export |
| Internal Tools, evidence, operational data and credentials | Excluded from public export |
| Privately deployed model weights/runtime | Separate model/runtime licences; not included in App packages |

MPL uses file-level copyleft. Distributed modifications to covered files remain available under MPL; separate private implementation files can remain private in a larger work. Commercial forks are permitted. Hosting alone does not create an additional network-source obligation, while sending covered browser material is distribution of that material. Existing notices and access to corresponding source must be retained. See [Mozilla's official FAQ](https://www.mozilla.org/en-US/MPL/2.0/FAQ/) and the licence text for the exact terms.

The standard licence contains no Aquavelle branding clauses and has not been amended. [Brand guidance](BRANDING.md) is a separate document. DCO sign-off records a contribution's provenance and permission; it does not transfer copyright or eliminate third-party obligations.

The public export includes an exact reviewed Framework dependency closure under `Dependencies/InnvtFramework`, preserving its root/project licences, notices, required build props/helpers, design engine/inputs and covered generated/browser corresponding source. A portable copy is a version-pinned dependency snapshot, not an independently edited duplicate or a blanket relicense. No private consumer implementation is included. Root records Framework-relative path/hash entries in `Shared/release/framework-source.json`, binds them into the complete public manifest, and leaves export closed until all source ownership and notices are reconciled.

The App public export uses an explicit reviewed path/hash manifest and excludes Server and Website implementations. The separately licensed required-service subset is not silently added to that App manifest; its own supported source selection/delivery, dependency notices and baseline operating verification remain pending. Optional unselected private files are not relicensed by this source decision. Future files or changed bytes require a new review and manifest before export. Source-availability information must match the distributed artifact's actual version, rather than point only at a changing development branch.
