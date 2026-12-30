// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using Aquavelle.Platform.Contracts;
using System.Text.Json;
using System.Runtime.ExceptionServices;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Innvt.Framework.Core.Localization;

namespace Aquavelle.UI.Localization;

/// <summary>UI language, content language and regional formatting are independent selections.</summary>
public sealed partial class AppLocaleService : ObservableObject
{
    private readonly string _path;
    private readonly Func<string, Stream> _openInitializationRead;
    private LocalePreferenceSaveReceipt? _preferenceCommit;
    private readonly object _preferenceReadCustody = new();
    private LocalePreferenceReadOperation? _heldPreferenceReadClose;
    private readonly HashSet<LocalePreferenceReadOperation> _preferenceReads = new(ReferenceEqualityComparer.Instance);
    internal LocalePreferenceReadOperation? HeldPreferenceReadClose
    { get { lock (_preferenceReadCustody) return _heldPreferenceReadClose; } }
    internal bool RetainsPreferenceRead(LocalePreferenceReadOperation operation)
    { lock (_preferenceReadCustody) return _preferenceReads.Contains(operation); }
    private object _packCommit = new();
    internal LocaleInitializationOperation? LastInitialization { get; private set; }
    private readonly Dictionary<string, string> _english;
    private readonly LocalizationCatalog _originalCatalogue;
    public const string ApplicationNamespaceId = "aquavelle.app";
    private LocalizationComposition _composition = null!;
    private LocaleTextDirection _resourceDirection;
    public string OriginalCatalogSha256 { get; }
    private LocalePreferences _preferences = new();
    public LocalePreferences Preferences => _preferences;
    internal LocalePreferenceSaveReceipt? LastSave { get; private set; }
    internal LocalePreferenceSaveReceipt? PendingApplication { get; private set; }
    internal LocalePreferenceSaveFailure? CleanupFailure { get; private set; }
    internal bool HasUnresolvedSave => PendingApplication is not null || CleanupFailure is not null;
    public CultureInfo FormattingCulture => _composition.Formatting.Culture;
    public string FormattingQuality => FormattingCulture.Equals(CultureInfo.InvariantCulture) ? Aquavelle.UI.Localization.AppText.Get("ui.invariant.number.formatting.fallback.this.regional.format.is.unavailable.on.the.device") : FormattingCulture.DisplayName;
    public LocaleTextDirection ResourceDirection => _resourceDirection;
    public bool IsResourceDirectionKnown => _resourceDirection != LocaleTextDirection.Unspecified;
    // Unspecified metadata remains unknown; only the visual adapter uses the original English LTR fallback.
    public FlowDirection FlowDirection => _resourceDirection == LocaleTextDirection.RightToLeft
        ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
    public string Quality => ActivePack is { } pack
        ? Aquavelle.UI.Localization.AppText.Format("ui.0.1.2.missing.messages.use.original.english.font.scripts.are.publisher.declarations", pack.Manifest.Quality, pack.Manifest.Publisher, Count("count.localeMessages", pack.Messages.Count))
        : _preferences.UiLanguage.Split('-')[0].Equals("en", StringComparison.OrdinalIgnoreCase)
        ? Aquavelle.UI.Localization.AppText.Get("ui.original.english.interface.translated.feature.coverage.is.reported.separately") : Aquavelle.UI.Localization.AppText.Get("ui.original.english.fallback.this.interface.language.has.not.been.reviewed");
    public string this[string key] => _english.ContainsKey(key) ? _composition.Resolve(ApplicationNamespaceId, key).Value.Text : key;
    public ScopedLocalizedText ResolveCommon(string key) => _composition.Resolve(CommonLocalization.NamespaceId, key);
    public event EventHandler? Changed;
    private Action<Action>? _originalPresentationPublisher;
    private object _presentationInput = new();
    // The existing Main supplies only its shell retirement publisher; storage and startup stay here.
    internal Action<Action>? OriginalPresentationPublisher
    {
        get => _originalPresentationPublisher;
        set
        {
            if (ReferenceEquals(value, _originalPresentationPublisher)) return;
            _presentationInput = new(); // Publisher A -> B -> A cannot revive an older input.
            _originalPresentationPublisher = value;
        }
    }

    private bool PublishOriginalLocaleInput(Action<Func<bool>> original, Func<bool>? sourceCurrent = null)
    {
        if (sourceCurrent?.Invoke() == false) return false;
        var input = new object(); _presentationInput = input;
        var publisher = OriginalPresentationPublisher;
        var entered = false; var completed = false; Exception? originalFailure = null;
        bool Current() => ReferenceEquals(input, _presentationInput)
            && ReferenceEquals(publisher, OriginalPresentationPublisher) && sourceCurrent?.Invoke() != false;
        void EnterOriginal()
        {
            if (entered) return;
            entered = true;
            if (!Current()) return;
            try { original(Current); completed = Current(); }
            catch (Exception error) { originalFailure = error; throw; }
        }
        bool ContainsOriginal(Exception error) => ReferenceEquals(error, originalFailure)
            || error is AggregateException aggregate && aggregate.InnerExceptions.Any(ContainsOriginal);
        try { if (publisher is null) EnterOriginal(); else publisher(EnterOriginal); }
        catch (Exception error) when (originalFailure is not null && !ContainsOriginal(error))
        {
            // Main's actual aggregate keeps its original order. Only a distinct later throw
            // which lost the swallowed original needs this local ordered failure envelope.
            throw new LocalePresentationFailure(originalFailure, error);
        }
        // A borrowed publisher cannot swallow an actual original failure and report completion.
        if (originalFailure is not null) ExceptionDispatchInfo.Capture(originalFailure).Throw();
        return completed && Current(); // Publisher return is borrowed too; after-original ABA stays retired.
    }

    public AppLocaleService(string path) : this(path, File.OpenRead) { }

    internal AppLocaleService(string path, Func<string, Stream> openInitializationRead)
    {
        _openInitializationRead = openInitializationRead ?? throw new ArgumentNullException(nameof(openInitializationRead));
        _path = path;
        using var stream = typeof(AppLocaleService).Assembly.GetManifestResourceStream("Aquavelle.UI.Localization.en.json")
            ?? throw new InvalidOperationException(Aquavelle.UI.Localization.AppText.Get("ui.the.packaged.original.language.interface.is.unavailable"));
        using var original = new MemoryStream(); stream.CopyTo(original); var bytes = original.ToArray();
        OriginalCatalogSha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();
        _english = JsonSerializer.Deserialize(bytes, LocaleJsonContext.Default.DictionaryStringString)
            ?? throw new InvalidDataException(Aquavelle.UI.Localization.AppText.Get("ui.the.original.language.interface.is.empty"));
        var rules = LocalePackRules.ToIntegerRules(LocalePackRules.EnglishIntegerRules);
        var plurals = _english.Where(pair => pair.Key.EndsWith(".one", StringComparison.Ordinal)
                && _english.ContainsKey(pair.Key[..^4] + ".other"))
            .Select(pair => KeyValuePair.Create(pair.Key[..^4], new LocalizedPlural(
                new Dictionary<string, string>(StringComparer.Ordinal) { ["one"] = pair.Value, ["other"] = _english[pair.Key[..^4] + ".other"] }, rules)));
        _originalCatalogue = new(new("en", OriginalCatalogSha256, "aquavelle.en", LocalizationOrigin.Original,
            LocalizationQuality.Reviewed, LocaleTextDirection.LeftToRight), _english, plurals);
        Apply(_preferences);
    }

    public Task InitializeAsync(CancellationToken ct = default)
    {
        LocalePreferenceReadOperation? held;
        TaskCompletionSource? entered = null; Task? actual = null;
        lock (_preferenceReadCustody)
        {
            held = _heldPreferenceReadClose;
            if (held is null)
            {
                var operation = new LocaleInitializationOperation(this, _preferenceCommit, _packCommit, _openInitializationRead);
                entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                actual = InitializeCoreAsync(operation, entered.Task, ct);
                operation.ServiceTask = actual;
                LastInitialization = operation; // No replacement operation is constructed after an unresolved close.
            }
        }
        if (held is not null) ThrowPreferenceReadFailure(held);
        entered!.SetResult(); // Existing real producer barrier opens outside the pure custody lock.
        return actual!;
    }

    private bool OwnsInitialPreferences(LocaleInitializationOperation operation) =>
        ReferenceEquals(LastInitialization, operation) && ReferenceEquals(_preferenceCommit, operation.PreferenceCommit);
    private bool OwnsInitialPack(LocaleInitializationOperation operation) =>
        OwnsInitialPreferences(operation) && ReferenceEquals(_packCommit, operation.PackCommit);
    private bool CanReadInitialPack(LocaleInitializationOperation operation) =>
        OwnsInitialPack(operation) && !HasUnresolvedSave && !HasUnresolvedPackImport;
    internal bool OwnsInitialization(LocaleInitializationOperation operation) =>
        ReferenceEquals(operation.Service, this) && OwnsInitialPreferences(operation)
        && ReferenceEquals(_packCommit, operation.PublicationPackCommit);
    private bool CanApplyInitialization(LocaleInitializationOperation operation) =>
        OwnsInitialization(operation) && !HasUnresolvedSave && !HasUnresolvedPackImport;

    private async Task InitializeCoreAsync(LocaleInitializationOperation operation, Task entered, CancellationToken ct)
    {
        await entered;
        try
        {
            var pack = LoadImportedPackAsync(operation, ct); operation.PackTask = pack;
            await pack;
            if (!OwnsInitialPreferences(operation) || HasUnresolvedSave || HasUnresolvedPackImport) return;
            // The preference authority remains the original entry. Only the current pack operand
            // is bound here, after the original cached-pack work has actually settled.
            operation.PublicationPackCommit = _packCommit;
            if (!File.Exists(_path))
            {
                operation.ValueRead = _preferences;
                Apply(_preferences, operation);
                return;
            }
            var readOwner = CreatePreferenceRead(operation.OpenRead);
            operation.PreferenceRead = readOwner; // Retain before the original open/body/close can enter.
            var read = ReadPreferencesAsync(readOwner, ct); operation.PreferenceReadTask = read;
            byte[]? bytes = null; Exception? readFailure = null;
            try { bytes = await read; }
            catch (Exception error) { readFailure = error; throw; }
            finally { ReleaseObservedPreferenceReadIndex(readOwner, read, bytes, readFailure); }
            var value = JsonSerializer.Deserialize(bytes!, LocaleJsonContext.Default.LocalePreferences)
                ?? throw new InvalidDataException(Aquavelle.UI.Localization.AppText.Get("ui.language.preferences.are.invalid"));
            Validate(value); operation.ValueRead = value;
            if (CanApplyInitialization(operation)) Apply(value, operation);
        }
        catch (Exception error)
        { operation.FirstFailure ??= operation.PreferenceRead?.FirstFailure
            ?? (error is LocalePresentationFailure presentation ? presentation.OriginalFailure
                : error is LocalePreferenceReadFailure heldRead ? heldRead.Read.FirstFailure : error); throw; }
    }

    public Task SaveAsync(LocalePreferences value, CancellationToken ct = default) =>
        SaveAsync(CreateSaveReceipt(value), ct);

    internal LocalePreferenceSaveReceipt CreateSaveReceipt(LocalePreferences value)
    {
        LocalePreferenceReadOperation? held; LocalePreferenceSaveReceipt? receipt = null;
        lock (_preferenceReadCustody)
        {
            held = _heldPreferenceReadClose;
            if (held is null) { receipt = new LocalePreferenceSaveReceipt(this, value, LastSave); LastSave = receipt; }
        }
        if (held is not null) ThrowPreferenceReadFailure(held);
        return receipt!;
    }

    internal Task SaveAsync(LocalePreferenceSaveReceipt receipt, CancellationToken ct)
    {
        LocalePreferenceReadOperation? held; TaskCompletionSource? entered = null; Task? actual = null;
        var invalid = false;
        lock (_preferenceReadCustody)
        {
            held = _heldPreferenceReadClose;
            if (held is null)
            {
                invalid = !ReferenceEquals(receipt.Service, this) || receipt.ServiceTask is not null;
                if (!invalid)
                {
                    // The exact service Task still precedes write/Apply; its existing entry barrier stays closed under this lock.
                    entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    actual = SaveCoreAsync(receipt, entered.Task, ct); receipt.ServiceTask = actual;
                }
            }
        }
        if (held is not null) ThrowPreferenceReadFailure(held);
        if (invalid) throw new InvalidOperationException("This original language save cannot be entered again.");
        entered!.SetResult();
        return actual!;
    }

    private async Task SaveCoreAsync(LocalePreferenceSaveReceipt receipt, Task entered, CancellationToken ct)
    {
        await entered;
        Exception? failure = null;
        string? temporary = null;
        try
        {
            ThrowIfHeldPreferenceRead(); // Also fences a save with no current file; it cannot skip the held-read guard.
            if (CleanupFailure is { } held) ExceptionDispatchInfo.Capture(held).Throw();
            if (PendingApplication is not null)
                throw new InvalidOperationException(AppText.Get("ui.language.saved.application.pending"));
            ct.ThrowIfCancellationRequested();
            var value = receipt.Request;
            Validate(value);
            // A newer preference file must never be replaced by this version.
            if (File.Exists(_path))
            {
                var readOwner = CreatePreferenceRead(File.OpenRead);
                receipt.PreferenceRead = readOwner;
                var read = ReadPreferencesAsync(readOwner, ct); receipt.PreferenceReadTask = read;
                byte[]? old = null; Exception? readFailure = null;
                try { old = await read; }
                catch (Exception error) { readFailure = error; throw; }
                finally { ReleaseObservedPreferenceReadIndex(readOwner, read, old, readFailure); }
                var existing = JsonSerializer.Deserialize(old!, LocaleJsonContext.Default.LocalePreferences)
                    ?? throw new InvalidDataException(Aquavelle.UI.Localization.AppText.Get("ui.existing.language.preferences.cannot.safely.be.replaced"));
                Validate(existing);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            receipt.TemporaryPath = temporary;
            var originalLanguageWrite = receipt.OriginalLanguageWrite;
            originalLanguageWrite?.BeginOriginalWrite(receipt);
            var write = File.WriteAllBytesAsync(temporary,
                JsonSerializer.SerializeToUtf8Bytes(value, LocaleJsonContext.Default.LocalePreferences), ct);
            receipt.WriteTask = write;
            originalLanguageWrite?.RetainOriginalWrite(receipt, write);
            await write;
            ct.ThrowIfCancellationRequested();
            File.Move(temporary, _path, true);
            receipt.FileCommitted = true;
            _preferenceCommit = receipt; // Known Move return, before every borrowed Apply callback.
            PendingApplication = receipt; // Actual commit precedes every borrowed Apply callback.
            try { Apply(value); }
            catch (Exception error) { receipt.ApplyFailure = error; throw; }
            receipt.ApplicationCompleted = true;
            PendingApplication = null;
        }
        catch (Exception error) { receipt.BodyFailure = error; receipt.RetainFirst(error); failure = error; }
        finally
        {
            if (temporary is not null)
            {
                try
                {
                    if (File.Exists(temporary))
                    {
                        receipt.DeleteAttempted = true;
                        File.Delete(temporary); // Exactly one original attempt; no retry on failure.
                    }
                }
                catch (Exception error)
                {
                    receipt.CleanupFailure = error; receipt.RetainFirst(error);
                    CleanupFailure = new LocalePreferenceSaveFailure(receipt, error);
                }
            }
        }
        if (receipt.CleanupFailure is not null) throw CleanupFailure!;
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    internal bool CanReleaseLanguageReceipt(LocalePreferenceSaveReceipt target,
        IReadOnlyList<LocalePreferenceSaveReceipt> actualLanguageReceipts)
    {
        if (!ReferenceEquals(target.Service, this) || ReferenceEquals(LastSave, target)
            || ReferenceEquals(_preferenceCommit, target) || ReferenceEquals(PendingApplication, target)
            || ReferenceEquals(CleanupFailure?.Receipt, target) || ReferenceEquals(LastInitialization?.PreferenceCommit, target)
            || HeldPreferenceReadClose is not null) return false;
        // A legacy/unregistered predecessor is held, not silently pruned. Only actual
        // original Language-owned receipt chains can participate in this finite cut.
        bool KnownChain(LocalePreferenceSaveReceipt? root)
        {
            var remaining = actualLanguageReceipts.Count;
            while (root is not null)
            {
                if (remaining-- == 0 || !actualLanguageReceipts.Any(item => ReferenceEquals(item, root))) return false;
                root = root.Previous;
            }
            return true;
        }
        if (!KnownChain(LastSave) || !KnownChain(_preferenceCommit) || !KnownChain(PendingApplication)
            || !KnownChain(CleanupFailure?.Receipt) || !KnownChain(LastInitialization?.PreferenceCommit)) return false;
        foreach (var original in actualLanguageReceipts) if (!KnownChain(original)) return false;
        return true;
    }

    internal void ReconcileSavedPreferences()
    {
        if (CleanupFailure is { } held) ExceptionDispatchInfo.Capture(held).Throw();
        if (PendingApplication is not { } receipt) return;
        // Explicit Discard reapplies only the tuple known to have committed, never writes it again.
        try { Apply(receipt.Request); }
        catch (Exception error) { receipt.RetainReconciliationFailure(error); throw; }
        receipt.ApplicationReconciled = true;
        PendingApplication = null;
    }

    private void Apply(LocalePreferences value, LocaleInitializationOperation? initialization = null, Action? prepare = null)
    {
        var completed = PublishOriginalLocaleInput(current => ApplyCore(value, initialization, prepare, current),
            () => initialization is null || CanApplyInitialization(initialization));
        if (!completed && initialization is null)
            throw new InvalidOperationException("The original locale presentation input was superseded before it completed.");
        if (completed && initialization is not null) initialization.ApplicationCompleted = true;
    }

    private void ApplyCore(LocalePreferences value, LocaleInitializationOperation? initialization,
        Action? prepare, Func<bool> current)
    {
        bool Publish(Action action)
        {
            if (!current()) return false;
            action();
            return current();
        }
        if (!current()) return;
        prepare?.Invoke(); // Same original pack/removal backing publication, after Main retirement.
        if (!current()) return;
        _preferences = value;
        if (initialization is not null) initialization.PreferenceBackingCommitted = true;
        // UI language identity and regional formatting remain independent saved choices.
        var regional = LocaleFormattingContext.Resolve(value.FormattingCulture);
        var formatting = LocaleFormattingContext.FromCulture(value.UiLanguage, regional.Culture);
        LocalizationCatalog[] applicationResources = ActivePack is not null && _packCatalogue is { } catalogue ? [catalogue] : [];
        var composition = new LocalizationComposition(ApplicationNamespaceId, _originalCatalogue, value.UiLanguage, formatting,
            applicationResources: applicationResources);
        // A matching font-only catalogue cannot supply interface text. Direction belongs to the actual resource.
        var interfaceResource = applicationResources.FirstOrDefault(resource => resource.Messages.Count != 0 || resource.Plurals.Count != 0)
            ?? composition.GetOriginal(ApplicationNamespaceId);
        var resourceDirection = interfaceResource.Metadata.Direction;
        _composition = composition;
        _resourceDirection = resourceDirection; // Same admitted Apply, before every resource/notice callback.
        static void SetIfChanged(Avalonia.Controls.IResourceDictionary target, object key, object? value)
        {
            if (target.TryGetValue(key, out var existing) && Equals(existing, value)) return;
            target[key] = value;
        }
        var resources = Avalonia.Application.Current?.Resources;
        if (resources is not null)
        {
            if (!resources.ContainsKey("DisplayIsolate")
                && !Publish(() => resources["DisplayIsolate"] = new DisplayIsolateConverter())) return;
            if (!Publish(() => SetIfChanged(resources, "AquavelleFormattingCulture", FormattingCulture))) return;
            foreach (var text in _english)
                if (!Publish(() => SetIfChanged(resources, "OriginalText." + text.Key, text.Value))) return;
            foreach (var text in _english)
                if (!Publish(() => SetIfChanged(resources, "Text." + text.Key, this[text.Key]))) return;
            if (!Publish(() => SetIfChanged(resources, "AquaUiFontFamily", CurrentFontFamily))) return;
            if (!Publish(() => SetIfChanged(resources, "AquavelleLocale", this))) return;
        }
        if (!Publish(() => OnPropertyChanged(nameof(Preferences)))) return;
        if (!Publish(() => OnPropertyChanged(nameof(ResourceDirection)))) return;
        if (!Publish(() => OnPropertyChanged(nameof(IsResourceDirectionKnown)))) return;
        if (!Publish(() => OnPropertyChanged(nameof(FlowDirection)))) return;
        if (!Publish(() => OnPropertyChanged(nameof(FormattingCulture)))) return;
        if (!Publish(() => OnPropertyChanged(nameof(FormattingQuality)))) return;
        if (!Publish(() => OnPropertyChanged(nameof(PackDisclosure)))) return;
        if (!Publish(() => OnPropertyChanged(nameof(PackLicences)))) return;
        if (!Publish(() => OnPropertyChanged(nameof(CurrentFontFamily)))) return;
        if (!Publish(() => OnPropertyChanged(nameof(Quality)))) return;
        if (!Publish(() => OnPropertyChanged("Item[]"))) return;
        var callbacks = Changed?.GetInvocationList();
        if (callbacks is not null)
            foreach (EventHandler callback in callbacks)
                if (!Publish(() => callback(this, EventArgs.Empty))) return;
    }
    private static void ThrowPreferenceReadFailure(LocalePreferenceReadOperation held)
    {
        if (held.FailureDispatch is { } original) original.Throw();
        throw held.ReturnedFailure!; // Exact allocation-failure fallback; no new refusal carrier/chain is retained.
    }
    private void ThrowIfHeldPreferenceRead()
    {
        LocalePreferenceReadOperation? held;
        lock (_preferenceReadCustody) held = _heldPreferenceReadClose;
        if (held is not null) ThrowPreferenceReadFailure(held);
    }
    private LocalePreferenceReadOperation CreatePreferenceRead(Func<string, Stream> openRead)
    {
        LocalePreferenceReadOperation? held; LocalePreferenceReadOperation? operation = null;
        lock (_preferenceReadCustody)
        {
            held = _heldPreferenceReadClose;
            if (held is null)
            {
                operation = new LocalePreferenceReadOperation(this, _path, openRead);
                _preferenceReads.Add(operation); // Actual reference retained before its opener, including concurrent originals.
            }
        }
        if (held is not null) ThrowPreferenceReadFailure(held);
        return operation!;
    }
    private void ReleaseObservedPreferenceReadIndex(LocalePreferenceReadOperation operation, Task<byte[]> actual,
        byte[]? returned, Exception? observedFailure)
    {
        // This original parent's finally follows its actual whole read await/fault observation.
        // Only the redundant service index is removed; its parent retains every original fact.
        if (!ReferenceEquals(operation.Service, this) || !ReferenceEquals(operation.FullTask, actual)
            || !actual.IsCompleted || operation.BodyTask?.IsCompleted != true) return;
        if (actual.IsCompletedSuccessfully)
        {
            if (observedFailure is not null || operation.ReturnedFailure is not null || returned is null
                || !ReferenceEquals(operation.BytesRead, returned)) return;
        }
        else if (observedFailure is null || !ReferenceEquals(operation.ReturnedFailure, observedFailure) || returned is not null) return;
        if (operation.CloseFailure is not null) return;
        var receivedNoStream = operation.Stream is null && !operation.CloseAttempted
            && operation.CloseReturn is null && operation.CloseTask is null && operation.BodyFailure is not null;
        // Opener entered/returned facts remain on the original parent. No received stream is
        // not physical no-open or a resource/unknown-effect resolution permission.
        var returnedClose = operation.OpenEntered && operation.OpenReturned && operation.Stream is not null
            && operation.CloseAttempted && operation.CloseReturned && operation.CloseReturn is not null
            && operation.CloseTask?.IsCompletedSuccessfully == true;
        if (!receivedNoStream && !returnedClose) return;
        lock (_preferenceReadCustody)
        {
            if (!ReferenceEquals(_heldPreferenceReadClose, operation) && operation.CloseFailure is null)
                _preferenceReads.Remove(operation);
        }
    }
    private Task<byte[]> ReadPreferencesAsync(LocalePreferenceReadOperation operation, CancellationToken ct)
    {
        var actual = ReadPreferencesCoreAsync(operation, ct);
        operation.FullTask = actual;
        return actual; // Exact original body-plus-close Task, never a replacement observer.
    }
    private async Task<byte[]> ReadPreferencesCoreAsync(LocalePreferenceReadOperation operation, CancellationToken ct)
    {
        byte[]? value = null;
        try
        {
            var body = ReadPreferencesBodyAsync(operation, ct); operation.BodyTask = body;
            value = await body; operation.BytesRead = value;
        }
        catch (Exception error) { operation.BodyFailure = error; }
        finally
        {
            if (operation.Stream is { } stream)
            {
                operation.CloseAttempted = true;
                try
                {
                    var returned = stream.DisposeAsync(); operation.CloseReturn = returned;
                    var close = returned.AsTask(); operation.CloseTask = close; // One conversion of this actual returned operation.
                    await close; operation.CloseReturned = true;
                }
                catch (Exception error)
                {
                    operation.CloseFailure = error;
                    // This actual already-entered member remains retained with its own failure.
                    // The first stable failure below fences every NEW read/save/initialization entry.
                }
            }
        }
        Exception? failure = null;
        try
        {
            failure = operation.BodyFailure is { } bodyFailure && operation.CloseFailure is { } closeFailure
                ? new LocalePreferenceReadFailure(operation, bodyFailure, closeFailure) : operation.FirstFailure;
            if (failure is not null) operation.FailureDispatch = ExceptionDispatchInfo.Capture(failure);
        }
        catch (Exception carrierFailure) { operation.CarrierFailure = carrierFailure; failure = carrierFailure; }
        operation.ReturnedFailure = failure;
        if (operation.CloseFailure is not null)
        {
            // No new members can enter after this publication. Other already-entered reads stay
            // in the same typed set and finish/report their own outcomes; no retry/refusal chain.
            lock (_preferenceReadCustody) _heldPreferenceReadClose ??= operation;
        }
        if (failure is not null) ThrowPreferenceReadFailure(operation);
        return value!; // No bytes escape to parsing/Apply before the original once-close has returned.
    }
    private async Task<byte[]> ReadPreferencesBodyAsync(LocalePreferenceReadOperation operation, CancellationToken ct)
    {
        ThrowIfHeldPreferenceRead(); // Immediately before this original opener; no new effect after a held-close refusal.
        operation.OpenEntered = true;
        var stream = operation.OpenRead(operation.Path); operation.OpenReturned = true; operation.Stream = stream;
        if (stream.Length > 8192) throw new InvalidDataException(Aquavelle.UI.Localization.AppText.Get("ui.language.preferences.are.too.large.the.existing.file.has.been.kept"));
        using var bounded = new MemoryStream(); var buffer = new byte[1024];
        while (true)
        {
            var read = await stream.ReadAsync(buffer, ct); if (read == 0) break;
            if (bounded.Length + read > 8192) throw new InvalidDataException(Aquavelle.UI.Localization.AppText.Get("ui.language.preferences.are.too.large.the.existing.file.has.been.kept"));
            bounded.Write(buffer, 0, read);
        }
        return bounded.ToArray();
    }

    private static void Validate(LocalePreferences value)
    {
        if (value.Version != 1) throw new InvalidDataException(Aquavelle.UI.Localization.AppText.Get("ui.update.aquavelle.to.read.these.language.preferences"));
        _ = LocaleRules.NormalizeLanguageTag(value.UiLanguage); _ = LocaleRules.NormalizeLanguageTag(value.ContentLanguage);
        _ = LocaleRules.NormalizeLanguageTag(value.FormattingCulture); _ = TimeZoneInfo.FindSystemTimeZoneById(value.TimeZone);
        if (value.UnitSystem is not ("metric" or "imperial")) throw new ArgumentException(Aquavelle.UI.Localization.AppText.Get("ui.choose.metric.or.imperial.units"));
        if (value.CountryCode.Length != 2 || !value.CountryCode.All(char.IsAsciiLetter)
            || value.Currency.Length != 3 || !value.Currency.All(char.IsAsciiLetter))
            throw new ArgumentException(Aquavelle.UI.Localization.AppText.Get("ui.enter.a.two.letter.country.code.and.three.letter.currency.code"));
    }
}

// One real startup producer. These are managed Task/return facts, not physical-close evidence.
internal sealed class LocaleInitializationOperation(AppLocaleService service, LocalePreferenceSaveReceipt? preferenceCommit,
    object packCommit, Func<string, Stream> openRead)
{
    internal AppLocaleService Service { get; } = service;
    internal LocalePreferenceSaveReceipt? PreferenceCommit { get; } = preferenceCommit;
    internal object PackCommit { get; } = packCommit;
    internal object PublicationPackCommit { get; set; } = packCommit;
    internal Func<string, Stream> OpenRead { get; } = openRead;
    internal Task? ServiceTask { get; set; }
    internal Task? PackTask { get; set; }
    internal Task<byte[]>? PackReadTask { get; set; }
    internal Task<byte[]>? PreferenceReadTask { get; set; }
    internal LocalePreferenceReadOperation? PreferenceRead { get; set; }
    internal LocalePreferences? ValueRead { get; set; }
    internal LocalePackFontRegistration? FontRegistration { get; set; }
    internal Exception? PackFailure { get; set; }
    internal Exception? FirstFailure { get; set; }
    internal Exception? CompletionFailure { get; set; }
    internal bool PreferenceBackingCommitted { get; set; }
    internal bool ApplicationCompleted { get; set; }
}

// Actual original A followed by a distinct publisher B, with both exact objects retained.
internal sealed class LocalePresentationFailure(Exception original, Exception publisher)
    : AggregateException("Original locale application and its publisher failed.", original, publisher)
{
    internal Exception OriginalFailure { get; } = original;
    internal Exception PublisherFailure { get; } = publisher;
}

/// <summary>One original explicit save; Task facts and failures do not establish native durability.</summary>
public sealed class LocalePreferenceSaveReceipt
{
    internal LocalePreferenceSaveReceipt(AppLocaleService service, LocalePreferences request,
        LocalePreferenceSaveReceipt? previous)
    { Service = service; Request = request; Previous = previous; }
    public AppLocaleService Service { get; }
    public LocalePreferences Request { get; }
    public LocalePreferenceSaveReceipt? Previous { get; internal set; }
    internal LanguageViewModel.LanguageSaveOperation? OriginalLanguageWrite { get; set; }
    public Task? CommandTask { get; internal set; }
    public Task? ServiceTask { get; internal set; }
    public Task? WriteTask { get; internal set; }
    internal Task<byte[]>? PreferenceReadTask { get; set; }
    internal LocalePreferenceReadOperation? PreferenceRead { get; set; }
    public string? TemporaryPath { get; internal set; }
    public bool DeleteAttempted { get; internal set; }
    public bool FileCommitted { get; internal set; }
    public bool ApplicationCompleted { get; internal set; }
    public bool ApplicationReconciled { get; internal set; }
    public Exception? FirstFailure { get; private set; }
    public Exception? BodyFailure { get; internal set; }
    public Exception? ApplyFailure { get; internal set; }
    public Exception? CleanupFailure { get; internal set; }
    private readonly List<Exception> _presentationFailures = [];
    private readonly List<Exception> _reconciliationFailures = [];
    public IReadOnlyList<Exception> PresentationFailures => _presentationFailures.AsReadOnly();
    public IReadOnlyList<Exception> ReconciliationFailures => _reconciliationFailures.AsReadOnly();
    internal void RetainFirst(Exception error)
    { FirstFailure ??= PreferenceRead?.FirstFailure
        ?? (error is LocalePresentationFailure presentation ? presentation.OriginalFailure
            : error is LocalePreferenceReadFailure read ? read.Read.FirstFailure : error); }
    internal void RetainPresentationFailure(Exception error)
    { RetainFirst(error); _presentationFailures.Add(error); }
    internal void RetainReconciliationFailure(Exception error) => _reconciliationFailures.Add(error);
}

/// <summary>The original temporary-file cleanup failed; no retry or successful retirement is inferred.</summary>
public sealed class LocalePreferenceSaveFailure : Exception
{
    internal LocalePreferenceSaveFailure(LocalePreferenceSaveReceipt receipt, Exception cleanupFailure)
        : base("The original language preference cleanup did not complete.", receipt.FirstFailure ?? cleanupFailure)
    {
        Receipt = receipt; CleanupFailure = cleanupFailure;
        ErrorsInOrder = Array.AsReadOnly(receipt.BodyFailure is { } first
            ? new[] { first, cleanupFailure } : new[] { cleanupFailure });
    }
    public LocalePreferenceSaveReceipt Receipt { get; }
    public Exception CleanupFailure { get; }
    public IReadOnlyList<Exception> ErrorsInOrder { get; }
}

// Actual original read evidence only: no checkpoint, replay, known-close or recovery authority.
internal sealed class LocalePreferenceReadOperation(AppLocaleService service, string path, Func<string, Stream> openRead)
{
    internal AppLocaleService Service { get; } = service;
    internal string Path { get; } = path;
    internal Func<string, Stream> OpenRead { get; } = openRead;
    internal bool OpenEntered { get; set; }
    internal bool OpenReturned { get; set; }
    internal Stream? Stream { get; set; }
    internal Task<byte[]>? FullTask { get; set; }
    internal Task<byte[]>? BodyTask { get; set; }
    internal byte[]? BytesRead { get; set; }
    internal bool CloseAttempted { get; set; }
    internal ValueTask? CloseReturn { get; set; }
    internal Task? CloseTask { get; set; }
    internal bool CloseReturned { get; set; }
    internal Exception? BodyFailure { get; set; }
    internal Exception? CloseFailure { get; set; }
    internal Exception? FirstFailure => BodyFailure ?? CloseFailure;
    internal Exception? CarrierFailure { get; set; }
    internal Exception? ReturnedFailure { get; set; }
    internal ExceptionDispatchInfo? FailureDispatch { get; set; }
}
// Both occurrences remain ordered even when the actual body and close threw the same object.
internal sealed class LocalePreferenceReadFailure(LocalePreferenceReadOperation read, Exception body, Exception close)
    : AggregateException("The original language preference read and close failed.", body, close)
{
    internal LocalePreferenceReadOperation Read { get; } = read;
}
