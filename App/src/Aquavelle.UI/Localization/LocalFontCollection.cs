// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics.CodeAnalysis;
using Aquavelle.Platform.Contracts;
using Avalonia.Media;
using Avalonia.Media.Fonts;

namespace Aquavelle.UI.Localization;

/// <summary>One cache entry per parsed face; FontManager owns registered faces until application shutdown.</summary>
internal sealed class LocalFontCollection : FontCollectionBase
{
    private readonly Dictionary<string, GlyphTypeface> _declaredFaces = new(StringComparer.OrdinalIgnoreCase);
    public override Uri Key { get; }

    public LocalFontCollection(Uri key, LocaleFontAsset[] fonts)
    {
        Key = key;
        try
        {
            foreach (var font in fonts)
            {
                using var stream = new MemoryStream(font.Data, false);
                // Avalonia 12 owns parsing and cache registration through this public API.
                // Validate every declared face before publishing the collection to FontManager.
                if (!TryAddGlyphTypeface(stream, out var face))
                    throw new InvalidDataException(Aquavelle.UI.Localization.AppText.Get("ui.a.font.could.not.be.parsed.by.this.platform.the.previous.pack.has"));
                if (!face.FamilyName.Equals(font.FamilyName, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(Aquavelle.UI.Localization.AppText.Get("ui.a.font.s.actual.family.differs.from.its.manifest.the.previous.pack.has"));
                _declaredFaces.Add(font.FamilyName, face);
            }
        }
        catch (Exception first) { DisposeFailedConstruction((IDisposable)this, first); throw; }
    }

    internal static void DisposeFailedConstruction(IDisposable originalCollection, Exception first)
    {
        try { originalCollection.Dispose(); }
        catch (Exception cleanup) { throw new LocalePackFontConstructionFailure(originalCollection, first, cleanup); }
    }

    public override bool TryGetGlyphTypeface(string familyName, FontStyle style, FontWeight weight, FontStretch stretch,
        [NotNullWhen(true)] out GlyphTypeface? glyphTypeface)
    {
        // A pack contains individual declared faces; no unsupported synthetic style or duplicate alias ownership.
        return _declaredFaces.TryGetValue(familyName, out glyphTypeface);
    }

    public override bool TryCreateSyntheticGlyphTypeface(GlyphTypeface glyphTypeface, FontStyle style, FontWeight weight,
        FontStretch stretch, [NotNullWhen(true)] out GlyphTypeface? syntheticGlyphTypeface)
    {
        syntheticGlyphTypeface = null;
        return false;
    }
}

// The constructor has not returned a collection. Preserve its actual failed owner if disposal is unknown.
internal sealed class LocalePackFontConstructionFailure(IDisposable collection, Exception first, Exception cleanup)
    : AggregateException("The original font construction failed and disposal did not complete.", first, cleanup)
{
    internal IDisposable FailedOriginalCollection { get; } = collection;
    internal Exception OriginalFailure { get; } = first;
    internal Exception DisposeFailure { get; } = cleanup;
}
