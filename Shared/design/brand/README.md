# Imported original mark

`aquavelle-mark.svg` is an exact, read-only source-export copy of the preserved outer `Aquavelle/Logo/Aquavelle.svg`. It makes Shared generation and CI self-contained. The original master remains the brand authority; do not independently redesign this imported copy.

After an intentional owner-authorized original-master update, import it explicitly:

```sh
python3 Shared/scripts/generate-design.py --import-brand
```

Normal generation and `--check` use the local copy and do not require paths outside Repositories. They do not modify originals. Website `public/brand/aquavelle-mark.svg` receives these exact bytes. Native `Design/BrandMarkGeometry.g.cs` adapts its original viewBox, polygon order/coordinates, nine user-space gradients and every stop; unsupported SVG drawing features fail explicitly rather than being flattened or dropped.

The companion is this whole original mark. Keep its colours, proportions and geometry intact; finite whole-mark translation, rotation and uniform scale provide motion. The superseded independently drawn fish and its part transforms are removed. Native rendering must apply the original user-space gradient vectors, then account for viewBox origin `57,272` once for the whole drawing.
