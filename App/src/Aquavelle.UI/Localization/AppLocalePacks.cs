// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using System.Text.Json;
using System.Runtime.ExceptionServices;
using Aquavelle.Platform.Contracts;
using Avalonia.Media;
using Innvt.Framework.Core.Localization;

namespace Aquavelle.UI.Localization;

public sealed partial class AppLocaleService
{
    private LocalePack? _pack;
    private LocalizationCatalog? _packCatalogue;
    private string? _packFontKey;
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FontManager, HashSet<string>> RegisteredFontPacks = new();
    private string _packProblem = "";
    internal LocalePackImportFiles PackImportFiles { get; set; } = new();
    internal Func<LocalePack, byte[], LocalePackFontRegistration> PackFontRegistration { get; set; } = CreateFontRegistration;
    internal LocalePackImportReceipt? LastPackImport { get; private set; }
    internal LocalePackImportReceipt? PendingPackApplication { get; private set; }
    internal Exception? PackCleanupFailure { get; private set; }
    internal LocalePackImportReceipt? HeldPackCleanup { get; private set; }
    private LocalePackFontRegistration? _heldFontRegistration;
    internal LocalePackImportReceipt? UnknownPackCommit { get; private set; }
    internal bool HasUnresolvedPackImport => PendingPackApplication is not null || PackCleanupFailure is not null
        || HeldPackCleanup is not null || _heldFontRegistration is not null || UnknownPackCommit is not null;
    private string PackPath => _path + ".aqpack.json";
    private LocalePack? ActivePack => _pack is { } pack && pack.Manifest.LanguageTag.Equals(_preferences.UiLanguage, StringComparison.OrdinalIgnoreCase) ? pack : null;
    public FontFamily CurrentFontFamily => ActivePack is { Fonts.Length: > 0 } pack && _packFontKey is not null
        ? new FontFamily(string.Join(", ", pack.Fonts.Select(font => _packFontKey + "#" + font.FamilyName).Append(FontFamily.DefaultFontFamilyName)))
        : FontFamily.Default;
    public string PackDisclosure => _pack is { } pack
        ? Aquavelle.UI.Localization.AppText.Format("ui.local.0.pack.1.2.3", pack.Manifest.LanguageTag, pack.Manifest.PackId, pack.Manifest.Quality, pack.Manifest.Publisher)
          + Aquavelle.UI.Localization.AppText.Format("ui.0.fonts.1", Count("count.localeMessages", pack.Messages.Count), string.Join("; ", pack.Fonts.Select(font => font.FamilyName + " [" + string.Join(", ", font.Scripts) + "]")))
          + Aquavelle.UI.Localization.AppText.Get("ui.script.tags.are.publisher.declarations.missing.glyphs.use.platform.fallback.rendering.coverage.has")
        : string.IsNullOrEmpty(_packProblem) ? Aquavelle.UI.Localization.AppText.Get("ui.no.optional.local.pack.inter.and.device.font.fallback.are.used.script.coverage") : _packProblem;
    public string PackLicences => _pack is { } pack
        ? $"{pack.Manifest.LicenseSpdx}\n{pack.Manifest.LicenseText}\n" + string.Join("\n", pack.Fonts.Select(font => $"{font.FamilyName}: {font.LicenseSpdx}\n{font.LicenseText}")) : "";

    public string Count(string key, int count)
    {
        if (!_originalCatalogue.Plurals.ContainsKey(key))
            throw new ArgumentException(Aquavelle.UI.Localization.AppText.Get("ui.this.plural.key.has.no.original.language.fallback"), nameof(key));
        return _composition.ResolvePlural(ApplicationNamespaceId, key, count).Value.Text;
    }

    /// <summary>Explicit user-selected local input only. The caller retains ownership of its stream.</summary>
    public Task ImportPackAsync(Stream source, CancellationToken ct = default) => ImportPackAsync(CreatePackImportReceipt(source), ct);

    internal LocalePackImportReceipt CreatePackImportReceipt(Stream source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var receipt = new LocalePackImportReceipt(this, source, PackImportFiles, PackFontRegistration);
        LastPackImport = receipt;
        return receipt;
    }
    internal Task ImportPackAsync(LocalePackImportReceipt receipt, CancellationToken ct)
    {
        if (!ReferenceEquals(receipt.Service, this) || receipt.ServiceTask is not null)
            throw new InvalidOperationException("This original pack import cannot be entered again.");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var actual = ImportPackCoreAsync(receipt, entered.Task, ct);
        receipt.ServiceTask = actual;
        entered.SetResult();
        return actual;
    }
    private async Task ImportPackCoreAsync(LocalePackImportReceipt receipt, Task entered, CancellationToken ct)
    {
        await entered;
        Exception? failure = null;
        try
        {
            RefuseUnsettledPackImport();
            ct.ThrowIfCancellationRequested();
            var bytes = await ReadPackAsync(receipt.Source, ct);
            var pack = ParsePack(bytes, out var catalogue); // Original validation precedes font parsing and persistence.
            receipt.RawBytes = bytes; receipt.Pack = pack;
            var fontKey = RegisterFonts(pack, bytes, receipt);
            receipt.FontKey = fontKey; receipt.Catalogue = WithRegisteredFonts(catalogue, fontKey);
            receipt.Files.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(PackPath))!);
            var temporary = PackPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            receipt.TemporaryPath = temporary;
            receipt.WriteEntered = true;
            var write = receipt.Files.WriteAsync(temporary, bytes, ct);
            receipt.WriteTask = write; receipt.WriteTaskReturned = true; // No task is invented for a synchronous throw.
            await write;
            ct.ThrowIfCancellationRequested();
            receipt.MoveAttempted = true;
            try { receipt.Files.Move(temporary, PackPath); }
            catch { UnknownPackCommit = receipt; throw; }
            receipt.FileCommitted = true;
            _packCommit = receipt; // Only the actual returned publication retires old startup reads.
            PendingPackApplication = receipt; // Known Move return remains true even if cleanup or Apply fails.
        }
        catch (Exception error)
        {
            receipt.BodyFailure = error; receipt.RetainFirst(error); failure = error;
            if (error is LocalePackFontCleanupFailure or LocalePackFontConstructionFailure) PackCleanupFailure = error;
        }
        finally
        {
            if (receipt.TemporaryPath is { } temporary)
            {
                try
                {
                    receipt.DeleteAttempted = true;
                    // This generated path belongs to this invocation. Missing-file Delete is harmless;
                    // File.Exists(false) would suppress errors and could not establish absence.
                    receipt.Files.Delete(temporary); // One original attempt, never a retry or a physical-custody proof.
                    receipt.DeleteReturned = true;
                }
                catch (Exception error)
                {
                    receipt.DeleteFailure = error; receipt.RetainFirst(error);
                    HeldPackCleanup = receipt; // Keep actual facts before any optional carrier allocation.
                    PackCleanupFailure = new LocalePackImportCleanupFailure(receipt, error);
                }
            }
        }
        if (receipt.DeleteFailure is not null) throw PackCleanupFailure!;
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
        try { ApplyImportedPack(receipt); receipt.ApplicationCompleted = true; PendingPackApplication = null; }
        catch (Exception error) { receipt.ApplyFailure = error; receipt.RetainFirst(error); throw; }
    }
    private void ApplyImportedPack(LocalePackImportReceipt receipt)
    {
        Apply(_preferences, prepare: () =>
        {
            _pack = receipt.Pack; _packCatalogue = receipt.Catalogue; _packFontKey = receipt.FontKey; _packProblem = "";
        });
    }
    internal void ReconcileSavedPack()
    {
        RefuseHeldPackCleanup();
        if (UnknownPackCommit is { } unknown) ExceptionDispatchInfo.Capture(unknown.FirstFailure!).Throw();
        if (PendingPackApplication is not { } receipt) return;
        // Explicit reconciliation applies only the already-committed pack; it never reads, writes or imports it again.
        try { ApplyImportedPack(receipt); receipt.ApplicationReconciled = true; PendingPackApplication = null; }
        catch (Exception error) { receipt.ReconciliationFailure = error; receipt.RetainFirst(error); throw; }
    }
    private void RefuseUnsettledPackImport()
    {
        RefuseHeldPackCleanup();
        if (UnknownPackCommit is { } unknown) ExceptionDispatchInfo.Capture(unknown.FirstFailure!).Throw();
        if (PendingPackApplication is not null) throw new InvalidOperationException(AppText.Get("ui.locale.pack.saved.application.pending"));
    }
    internal string PackImportFailureMessage(LocalePackImportReceipt? receipt = null)
    {
        if (_heldFontRegistration is not null || PackCleanupFailure is LocalePackFontCleanupFailure or LocalePackFontConstructionFailure)
            return AppText.Get("ui.locale.pack.font.cleanup.pending");
        if (PackCleanupFailure is not null || HeldPackCleanup is not null) return AppText.Get(HeldPackCleanup?.FileCommitted == true
            ? "ui.locale.pack.saved.cleanup.pending" : "ui.locale.pack.cleanup.pending");
        if (UnknownPackCommit is not null) return AppText.Get("ui.locale.pack.commit.unknown");
        return AppText.Get("ui.locale.pack.saved.application.pending");
    }
    private void RefuseHeldPackCleanup()
    {
        var held = PackCleanupFailure ?? HeldPackCleanup?.FirstFailure ?? _heldFontRegistration?.FirstFailure;
        if (held is not null) ExceptionDispatchInfo.Capture(held).Throw();
    }
    public void RemovePack()
    {
        RefuseUnsettledPackImport();
        var removal = new object(); // Prepare identity before the original filesystem entry.
        Apply(_preferences, prepare: () =>
        {
            RefuseUnsettledPackImport(); // Main retirement cannot introduce held import debt before the original Delete.
            File.Delete(PackPath);
            _packCommit = removal;
            _pack = null; _packCatalogue = null; _packFontKey = null; _packProblem = "";
        });
        // Registered glyphs may still be held by formatted text. FontManager disposes them at app shutdown.
    }
    private async Task LoadImportedPackAsync(LocaleInitializationOperation operation, CancellationToken ct)
    {
        if (!CanReadInitialPack(operation) || !File.Exists(PackPath)) return;
        try
        {
            await using var stream = operation.OpenRead(PackPath);
            var read = ReadPackAsync(stream, ct); operation.PackReadTask = read;
            var bytes = await read;
            if (!CanReadInitialPack(operation)) return;
            var pack = ParsePack(bytes, out var catalogue);
            if (!CanReadInitialPack(operation)) return;
            var fontKey = RegisterFonts(pack, bytes, initialization: operation);
            if (!CanReadInitialPack(operation)) return;
            var published = PublishOriginalLocaleInput(_ =>
            {
                _pack = pack; _packCatalogue = WithRegisteredFonts(catalogue, fontKey); _packFontKey = fontKey; _packProblem = "";
            }, () => CanReadInitialPack(operation));
            if (!published && CanReadInitialPack(operation))
                throw new InvalidOperationException("The original cached locale catalogue was not published.");
        }
        catch (OperationCanceledException error) when (ct.IsCancellationRequested)
        { operation.PackFailure = error; throw; }
        catch (Exception error)
        {
            operation.PackFailure = error;
            // Own entered font debt survives retirement; only stale catalogue/problem writes refuse.
            if (error is LocalePackFontCleanupFailure or LocalePackFontConstructionFailure) PackCleanupFailure = error;
            if (!OwnsInitialPack(operation)) return;
            PublishOriginalLocaleInput(current =>
            {
                _pack = null; _packCatalogue = null; _packFontKey = null;
                _packProblem = PackCleanupFailure is null
                    ? Aquavelle.UI.Localization.AppText.Get("ui.the.cached.pack.is.incompatible.or.unavailable.it.is.preserved.original.english.and")
                    : PackImportFailureMessage();
                // Disclose the actual held startup problem without applying/reconciling preferences.
                foreach (var property in new[] { nameof(PackDisclosure), nameof(PackLicences), nameof(CurrentFontFamily), nameof(Quality) })
                {
                    if (!current()) return;
                    OnPropertyChanged(property);
                    if (!current()) return;
                }
            }, () => OwnsInitialPack(operation));
        }
    }
    private LocalePack ParsePack(byte[] bytes, out LocalizationCatalog catalogue)
    {
        using var document = JsonDocument.Parse(bytes, new() { MaxDepth = 32 });
        RejectDuplicateProperties(document.RootElement);
        var pack = JsonSerializer.Deserialize(bytes, PlatformJsonContext.Default.LocalePack) ?? throw new InvalidDataException(Aquavelle.UI.Localization.AppText.Get("ui.the.local.pack.is.empty"));
        catalogue = ClassifyResourceDirection(LocalePackRules.ValidateForCatalogue(pack, "app", _originalCatalogue));
        return pack;
    }
    private static LocalizationCatalog ClassifyResourceDirection(LocalizationCatalog catalogue)
    {
        var metadata = catalogue.Metadata;
        if (metadata.Direction != LocaleTextDirection.Unspecified) return catalogue;
        LocaleTextDirection direction;
        if (LanguageTags.GetExplicitScript(metadata.LanguageTag) is not null)
            direction = LanguageTags.GetExplicitScriptDirection(metadata.LanguageTag); // Unknown explicit scripts stay unknown.
        else
        {
            try { direction = System.Globalization.CultureInfo.GetCultureInfo(metadata.LanguageTag).TextInfo.IsRightToLeft
                    ? LocaleTextDirection.RightToLeft : LocaleTextDirection.LeftToRight; }
            catch (System.Globalization.CultureNotFoundException) { direction = LocaleTextDirection.Unspecified; }
        }
        if (direction == metadata.Direction) return catalogue;
        return new(new(metadata.LanguageTag, metadata.ReferenceRevision, metadata.SourceId, metadata.Origin,
            metadata.Quality, direction, metadata.Scripts, metadata.Fonts), catalogue.Messages, catalogue.Plurals);
    }
    private static LocalizationCatalog WithRegisteredFonts(LocalizationCatalog catalogue, string? fontKey)
    {
        if (fontKey is null) return catalogue;
        var metadata = catalogue.Metadata;
        // Registration is observed; script tags remain declarations, never a glyph-coverage claim.
        return new(new(metadata.LanguageTag, metadata.ReferenceRevision, metadata.SourceId, metadata.Origin,
            metadata.Quality, metadata.Direction, metadata.Scripts, metadata.Fonts.Select(font => new LocaleFontResource(
                font.ResourceId, font.FamilyName, font.Scripts, FontResourceAvailability.Available))), catalogue.Messages, catalogue.Plurals);
    }
    private string? RegisterFonts(LocalePack pack, byte[] bytes, LocalePackImportReceipt? receipt = null,
        LocaleInitializationOperation? initialization = null)
    {
        if (pack.Fonts.Length == 0) return null;
        var registration = (receipt?.FontFactory ?? PackFontRegistration)(pack, bytes);
        if (receipt is not null) receipt.FontRegistration = registration;
        if (initialization is not null) initialization.FontRegistration = registration;
        if (initialization is not null && !CanReadInitialPack(initialization))
        {
            // A returned, unadded collection is still ours to close. Added/registered caches
            // retain their original FontManager lifetime instead of being removed as stale UI.
            if (!registration.AlreadyRegistered)
            {
                try { registration.DisposeCollection(); }
                catch (Exception error)
                {
                    registration.FirstFailure ??= error; registration.DisposeFailure = error;
                    _heldFontRegistration = registration; PackCleanupFailure = error;
                    throw;
                }
            }
            return null;
        }
        if (registration.AlreadyRegistered) return registration.Key;
        try { registration.Add(); }
        catch (Exception first)
        {
            registration.FirstFailure = first;
            if (receipt is not null) { receipt.FontAddFailure = first; receipt.RetainFirst(first); }
            Exception? remove = null, dispose = null;
            try { registration.Remove(); }
            catch (Exception error) { remove = error; }
            try { registration.DisposeCollection(); }
            catch (Exception error) { dispose = error; }
            if (remove is not null || dispose is not null)
            {
                registration.RemoveFailure = remove; registration.DisposeFailure = dispose;
                _heldFontRegistration = registration; // Hold exact receiver/errors before allocating the envelope.
                throw new LocalePackFontCleanupFailure(registration, first, remove, dispose);
            }
            throw;
        }
        if (receipt is not null) receipt.FontAddReturned = true;
        registration.MarkRegistered();
        return registration.Key;
    }
    private static LocalePackFontRegistration CreateFontRegistration(LocalePack pack, byte[] bytes)
    {
        var key = "fonts:AquavelleLocal" + Convert.ToHexString(SHA256.HashData(bytes));
        var manager = FontManager.Current;
        var registered = RegisteredFontPacks.GetValue(manager, _ => []);
        if (registered.Contains(key)) return new(manager, null, key, true, null, null, null);
        if (registered.Count >= 4) throw new InvalidDataException(Aquavelle.UI.Localization.AppText.Get("ui.restart.aquavelle.before.loading.another.distinct.font.pack.existing.glyph.caches.must.finish"));
        var collection = new LocalFontCollection(new Uri(key), pack.Fonts);
        return new(manager, (IDisposable)collection, key, false, () => manager.AddFontCollection(collection),
            () => manager.RemoveFontCollection(collection.Key), () => registered.Add(key));
    }
    private static async Task<byte[]> ReadPackAsync(Stream source, CancellationToken ct)
    {
        using var buffer = new MemoryStream(); var chunk = new byte[8192]; int read;
        while ((read = await source.ReadAsync(chunk, ct)) != 0)
        {
            if (buffer.Length + read > LocalePackRules.MaximumJsonBytes) throw new InvalidDataException(Aquavelle.UI.Localization.AppText.Get("ui.the.local.pack.exceeds.48.mib"));
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }
    private static void RejectDuplicateProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            { if (!names.Add(property.Name)) throw new InvalidDataException(Aquavelle.UI.Localization.AppText.Get("ui.a.local.pack.contains.duplicate.json.properties")); RejectDuplicateProperties(property.Value); }
        }
        else if (element.ValueKind == JsonValueKind.Array) foreach (var item in element.EnumerateArray()) RejectDuplicateProperties(item);
    }
}

// These product ports retain the original file and font receivers. Defaults are the same BCL/Avalonia calls.
internal class LocalePackImportFiles
{
    internal virtual void CreateDirectory(string path) => Directory.CreateDirectory(path);
    internal virtual Task WriteAsync(string path, byte[] bytes, CancellationToken ct) => File.WriteAllBytesAsync(path, bytes, ct);
    internal virtual void Move(string source, string destination) => File.Move(source, destination, true);
    internal virtual void Delete(string path) => File.Delete(path);
}

internal sealed class LocalePackFontRegistration(object manager, IDisposable? collection, string key,
    bool alreadyRegistered, Action? add, Action? remove, Action? markRegistered)
{
    internal object OriginalManager { get; } = manager;
    internal IDisposable? Collection { get; } = collection;
    internal string Key { get; } = key;
    internal bool AlreadyRegistered { get; } = alreadyRegistered;
    internal bool AddEntered { get; private set; }
    internal bool AddReturned { get; private set; }
    internal bool RemoveEntered { get; private set; }
    internal bool RemoveReturned { get; private set; }
    internal bool DisposeEntered { get; private set; }
    internal bool DisposeReturned { get; private set; }
    internal Exception? FirstFailure { get; set; }
    internal Exception? RemoveFailure { get; set; }
    internal Exception? DisposeFailure { get; set; }
    internal void Add() { AddEntered = true; add!(); AddReturned = true; }
    internal void Remove() { RemoveEntered = true; remove!(); RemoveReturned = true; }
    internal void DisposeCollection() { DisposeEntered = true; Collection!.Dispose(); DisposeReturned = true; }
    internal void MarkRegistered() => markRegistered!();
}

internal sealed class LocalePackImportReceipt(AppLocaleService service, Stream source, LocalePackImportFiles files,
    Func<LocalePack, byte[], LocalePackFontRegistration> fontFactory)
{
    internal AppLocaleService Service { get; } = service;
    internal Stream Source { get; } = source;
    internal LocalePackImportFiles Files { get; } = files;
    internal Func<LocalePack, byte[], LocalePackFontRegistration> FontFactory { get; } = fontFactory;
    internal Task? CommandTask { get; set; }
    internal Task? ServiceTask { get; set; }
    internal Task? WriteTask { get; set; }
    internal bool WriteEntered { get; set; }
    internal bool WriteTaskReturned { get; set; }
    internal byte[]? RawBytes { get; set; }
    internal LocalePack? Pack { get; set; }
    internal LocalizationCatalog? Catalogue { get; set; }
    internal string? FontKey { get; set; }
    internal LocalePackFontRegistration? FontRegistration { get; set; }
    internal bool FontAddReturned { get; set; }
    internal Exception? FontAddFailure { get; set; }
    internal string? TemporaryPath { get; set; }
    internal bool MoveAttempted { get; set; }
    internal bool FileCommitted { get; set; }
    internal bool DeleteAttempted { get; set; }
    internal bool DeleteReturned { get; set; }
    internal bool ApplicationCompleted { get; set; }
    internal bool ApplicationReconciled { get; set; }
    internal Exception? BodyFailure { get; set; }
    internal Exception? DeleteFailure { get; set; }
    internal Exception? ApplyFailure { get; set; }
    internal Exception? ReconciliationFailure { get; set; }
    internal Exception? FirstFailure { get; private set; }
    internal void RetainFirst(Exception error) => FirstFailure ??= error switch
    {
        LocalePresentationFailure presentation => presentation.OriginalFailure,
        LocalePackFontCleanupFailure font => font.OriginalFailure,
        LocalePackFontConstructionFailure font => font.OriginalFailure,
        _ => error
    };
}

internal sealed class LocalePackImportCleanupFailure : AggregateException
{
    internal LocalePackImportCleanupFailure(LocalePackImportReceipt receipt, Exception cleanup)
        : base("The original pack temporary-file cleanup did not complete.", receipt.BodyFailure is { } first
            ? new[] { first, cleanup } : new[] { cleanup }) => Receipt = receipt;
    internal LocalePackImportReceipt Receipt { get; }
}

internal sealed class LocalePackFontCleanupFailure : AggregateException
{
    internal LocalePackFontCleanupFailure(LocalePackFontRegistration registration, Exception first, Exception? remove, Exception? dispose)
        : base("The failed original font registration has unresolved cleanup.", Ordered(first, remove, dispose))
    { Registration = registration; OriginalFailure = first; RemoveFailure = remove; DisposeFailure = dispose; }
    internal LocalePackFontRegistration Registration { get; }
    internal Exception OriginalFailure { get; }
    internal Exception? RemoveFailure { get; }
    internal Exception? DisposeFailure { get; }
    private static IEnumerable<Exception> Ordered(Exception first, Exception? remove, Exception? dispose)
    { yield return first; if (remove is not null) yield return remove; if (dispose is not null) yield return dispose; }
}
