// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Text.Json;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.UI.Localization;
using LocalePreferences = Aquavelle.UI.Localization.LocalePreferences;
using Avalonia;
using Avalonia.Headless.XUnit;
using Innvt.Framework.Avalonia.Presentation;
using Innvt.Framework.Abstractions.Recovery;
using Innvt.Framework.Core.Recovery;
using Aquavelle.UI.Recovery;

namespace Aquavelle.UI.Tests.Localization;

/// <summary>Synthetic preference files and managed observers only; native cleanup faults remain unobserved.</summary>
public sealed partial class LanguagePreferenceCommitTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "aquavelle-language-commit-" + Guid.NewGuid().ToString("N"));
    private readonly Action _restoreResources;
    private string PreferencePath => Path.Combine(_directory, "language.json");
    public LanguagePreferenceCommitTests()
    {
        var resources = Avalonia.Application.Current?.Resources;
        if (resources is null) { _restoreResources = () => { }; return; }
        var original = resources.ToArray();
        _restoreResources = () =>
        {
            resources.Clear(); foreach (var item in original) resources[item.Key] = item.Value;
        };
    }
    private AppLocaleService Service() => new(PreferencePath);
    private static LanguageViewModel Editor(AppLocaleService service) => new(service, new NoAttachmentFiles());
    private static FormRecoverySession<LanguageRawForm>.OwnedInputStamp LanguageStamp(LanguageViewModel editor)
    {
        Assert.True(editor.FormRecovery.TryGetOwnedInputStamp(out var stamp)); return stamp!;
    }
    private static void AssertLanguageCurrent(LanguageViewModel editor, Action<FormRecoverySnapshot<LanguageRawForm>> assertion)
    {
        var reader = new object(); var recovery = editor.FormRecovery;
        Assert.True(recovery.TryBorrowCurrentSnapshot(editor, reader, out var borrow));
        try { assertion(borrow!.Snapshot); }
        catch (Exception error)
        {
            try { recovery.RecordSnapshotBorrowFailure(borrow!, reader, error); }
            catch (Exception bookkeeping) { throw new AggregateException(error, bookkeeping); }
            throw;
        }
        Assert.True(recovery.TryReturnSnapshotBorrow(borrow!, editor, reader));
    }
    private async Task<LocalePreferences> SavedAsync() => JsonSerializer.Deserialize(
        await File.ReadAllBytesAsync(PreferencePath, TestContext.Current.CancellationToken),
        LocaleJsonContext.Default.LocalePreferences)!;

    [AvaloniaFact]
    public async Task SuccessfulSaveRetainsOriginalTasksBeforeApplyAndLeavesCurrentEditorClean()
    {
        var service = Service(); var editor = Editor(service); editor.UiLanguage = "fr"; editor.CountryCode = "fr";
        var applyCalls = 0;
        service.Changed += (_, _) =>
        {
            var receipt = Assert.IsType<LocalePreferenceSaveReceipt>(editor.LastPreferenceSave);
            Assert.NotNull(receipt.CommandTask); Assert.NotNull(receipt.ServiceTask); Assert.NotNull(receipt.WriteTask);
            Assert.True(receipt.WriteTask.IsCompletedSuccessfully); Assert.True(receipt.FileCommitted);
            Assert.False(receipt.ApplicationCompleted); applyCalls++;
        };
        using var cancellation = TestContext.Current.CancellationToken.Register(editor.SaveCommand.Cancel);
        var command = editor.SaveCommand.ExecuteAsync(null);
        Assert.True(editor.IsSaving); // Pending original work is a synchronous departure guard.
        await command;
        var saved = Assert.IsType<LocalePreferenceSaveReceipt>(editor.LastPreferenceSave);
        Assert.Same(command, saved.CommandTask); Assert.Same(service, saved.Service);
        Assert.Equal(saved.Request, await SavedAsync()); Assert.Equal(saved.Request, service.Preferences);
        Assert.Equal("FR", saved.Request.CountryCode); Assert.Equal("fr", editor.CountryCode);
        Assert.Equal(1, applyCalls); Assert.True(saved.ApplicationCompleted); Assert.Null(saved.FirstFailure);
        Assert.False(editor.IsSaving); Assert.False(editor.IsDirty); Assert.Null(service.PendingApplication);
    }

    [AvaloniaFact]
    public async Task CommittedApplyIOExceptionIsSavedButPendingInsteadOfPreviousChoicesKept()
    {
        var service = Service(); var editor = Editor(service); editor.UiLanguage = "fr";
        var original = new IOException("original managed Apply callback");
        service.Changed += (_, _) => throw original;
        using var cancellation = TestContext.Current.CancellationToken.Register(editor.SaveCommand.Cancel);
        var command = editor.SaveCommand.ExecuteAsync(null); await command;
        var receipt = Assert.IsType<LocalePreferenceSaveReceipt>(editor.LastPreferenceSave);
        Assert.Same(command, receipt.CommandTask); Assert.True(receipt.ServiceTask!.IsFaulted);
        Assert.Same(original, receipt.FirstFailure); Assert.Same(original, receipt.BodyFailure);
        Assert.Same(original, receipt.ApplyFailure); Assert.Same(original, editor.OperationFailure);
        Assert.Equal(receipt.Request, await SavedAsync()); Assert.Equal(receipt.Request, service.Preferences);
        Assert.Same(receipt, service.PendingApplication); Assert.True(receipt.FileCommitted);
        Assert.False(receipt.ApplicationCompleted); Assert.True(editor.IsDirty); Assert.False(editor.IsSaving);
        Assert.Contains("were saved", editor.Message); Assert.DoesNotContain("previous choices", editor.Message);
        var firstWrite = receipt.WriteTask;
        await editor.SaveCommand.ExecuteAsync(null); // Explicit refusal, not an automatic replay.
        Assert.Same(receipt, editor.LastPreferenceSave); Assert.Same(firstWrite, receipt.WriteTask);
    }

    [AvaloniaTheory]
    [InlineData(nameof(AppLocaleService.Preferences))]
    [InlineData(nameof(AppLocaleService.FormattingCulture))]
    [InlineData("Item[]")]
    public async Task ApplyPropertyObserverFailureRetainsKnownCommitAndExactOriginalFailure(string property)
    {
        var service = Service(); var original = new IOException("Apply publication: " + property);
        service.PropertyChanged += (_, args) => { if (args.PropertyName == property) throw original; };
        var request = new LocalePreferences(UiLanguage: "fr");
        var actual = service.SaveAsync(request, TestContext.Current.CancellationToken);
        Assert.Same(original, await Assert.ThrowsAsync<IOException>(() => actual));
        var receipt = Assert.IsType<LocalePreferenceSaveReceipt>(service.LastSave);
        Assert.Same(actual, receipt.ServiceTask); Assert.Same(original, receipt.ApplyFailure);
        Assert.Same(original, receipt.FirstFailure); Assert.True(receipt.FileCommitted);
        Assert.Equal(request, await SavedAsync()); Assert.True(service.HasUnresolvedSave);
    }

    [AvaloniaFact]
    public async Task ExplicitDiscardReappliesKnownSavedTupleWithoutReplayingFileWrite()
    {
        var service = Service(); var editor = Editor(service); editor.UiLanguage = "fr";
        var original = new IOException("first Apply");
        EventHandler callback = (_, _) => throw original; service.Changed += callback;
        using var cancellation = TestContext.Current.CancellationToken.Register(editor.SaveCommand.Cancel);
        await editor.SaveCommand.ExecuteAsync(null);
        var receipt = Assert.IsType<LocalePreferenceSaveReceipt>(editor.LastPreferenceSave);
        var before = await File.ReadAllBytesAsync(PreferencePath, TestContext.Current.CancellationToken);
        var writeTime = File.GetLastWriteTimeUtc(PreferencePath); var originalTask = receipt.ServiceTask;
        var originalWrite = receipt.WriteTask; service.Changed -= callback;
        editor.UiLanguage = "de"; editor.DiscardCommand.Execute(null);
        Assert.Equal("fr", editor.UiLanguage); Assert.False(editor.IsDirty); Assert.True(receipt.ApplicationReconciled);
        Assert.False(receipt.ApplicationCompleted); Assert.Null(service.PendingApplication);
        Assert.Same(original, receipt.FirstFailure); Assert.Same(original, receipt.ApplyFailure);
        Assert.Same(originalTask, receipt.ServiceTask); Assert.Same(originalWrite, receipt.WriteTask);
        Assert.Equal(before, await File.ReadAllBytesAsync(PreferencePath, TestContext.Current.CancellationToken));
        Assert.Equal(writeTime, File.GetLastWriteTimeUtc(PreferencePath));
    }

    [AvaloniaFact]
    public async Task FailedExplicitReconciliationRetainsOriginalFailureAndKeepsDeparturePending()
    {
        var service = Service(); var editor = Editor(service); editor.UiLanguage = "fr";
        var original = new IOException("first Apply"); var second = new IOException("explicit reconciliation");
        var calls = 0; service.Changed += (_, _) => throw (++calls == 1 ? original : second);
        using var cancellation = TestContext.Current.CancellationToken.Register(editor.SaveCommand.Cancel);
        await editor.SaveCommand.ExecuteAsync(null);
        var receipt = Assert.IsType<LocalePreferenceSaveReceipt>(editor.LastPreferenceSave);
        var before = await File.ReadAllBytesAsync(PreferencePath, TestContext.Current.CancellationToken);
        Assert.Same(second, Assert.Throws<IOException>(() => editor.DiscardCommand.Execute(null)));
        Assert.Same(original, receipt.FirstFailure); Assert.Same(original, receipt.ApplyFailure);
        Assert.Same(second, Assert.Single(receipt.ReconciliationFailures));
        Assert.Same(receipt, service.PendingApplication); Assert.True(editor.IsDirty);
        Assert.False(receipt.ApplicationReconciled);
        Assert.Equal(before, await File.ReadAllBytesAsync(PreferencePath, TestContext.Current.CancellationToken));
    }

    [AvaloniaFact]
    public async Task SuccessfulSaveKeepsLaterObserverEditAndNextExplicitSaveHasDistinctOriginalTasks()
    {
        var service = Service(); var editor = Editor(service); editor.UiLanguage = "fr";
        EventHandler callback = (_, _) => editor.UiLanguage = "de"; service.Changed += callback;
        using var cancellation = TestContext.Current.CancellationToken.Register(editor.SaveCommand.Cancel);
        await editor.SaveCommand.ExecuteAsync(null);
        var first = Assert.IsType<LocalePreferenceSaveReceipt>(editor.LastPreferenceSave);
        Assert.Equal("fr", (await SavedAsync()).UiLanguage); Assert.Equal("de", editor.UiLanguage); Assert.True(editor.IsDirty);
        service.Changed -= callback; await editor.SaveCommand.ExecuteAsync(null);
        var second = Assert.IsType<LocalePreferenceSaveReceipt>(editor.LastPreferenceSave);
        Assert.Same(first, second.Previous); Assert.NotSame(first.CommandTask, second.CommandTask);
        Assert.NotSame(first.ServiceTask, second.ServiceTask); Assert.NotSame(first.WriteTask, second.WriteTask);
        Assert.Equal("de", (await SavedAsync()).UiLanguage); Assert.False(editor.IsDirty);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PreServiceSavingObserverFailureRetainsOriginalCommandWithUnenteredService(bool changing)
    {
        var service = Service(); var editor = Editor(service); editor.UiLanguage = "fr";
        var original = new IOException("original pre-service publication");
        void Fail(string? property)
        {
            if (property != nameof(LanguageViewModel.IsSaving) || !editor.IsSaving) return;
            var receipt = Assert.IsType<LocalePreferenceSaveReceipt>(editor.LastPreferenceSave);
            Assert.NotNull(receipt.CommandTask); Assert.Null(receipt.ServiceTask); Assert.Null(receipt.WriteTask);
            throw original;
        }
        if (changing) editor.PropertyChanging += (_, args) => Fail(args.PropertyName);
        else editor.PropertyChanged += (_, args) => Fail(args.PropertyName);
        using var cancellation = TestContext.Current.CancellationToken.Register(editor.SaveCommand.Cancel);
        var actual = editor.SaveCommand.ExecuteAsync(null);
        Assert.Same(original, await Assert.ThrowsAsync<IOException>(() => actual));
        var saved = Assert.IsType<LocalePreferenceSaveReceipt>(editor.LastPreferenceSave);
        Assert.Same(actual, saved.CommandTask); Assert.Same(original, saved.FirstFailure);
        Assert.Same(original, editor.OperationFailure); Assert.Null(saved.ServiceTask); Assert.Null(saved.WriteTask);
        Assert.False(saved.FileCommitted); Assert.False(Directory.Exists(_directory));
        Assert.Equal("fr", editor.UiLanguage); Assert.True(editor.IsDirty); Assert.False(editor.IsSaving);
        Assert.Contains("did not start", editor.Message);
    }

    [AvaloniaFact]
    public async Task SealDuringPreServicePublicationRetainsAndJoinsOriginalCommandWithoutStartingService()
    {
        var service = Service(); var editor = Editor(service); editor.UiLanguage = "fr";
        editor.PropertyChanged += (_, args) =>
        { if (args.PropertyName == nameof(LanguageViewModel.IsSaving) && editor.IsSaving) editor.SealInteractiveAdmission(); };
        using var cancellation = TestContext.Current.CancellationToken.Register(editor.SaveCommand.Cancel);
        var actual = editor.SaveCommand.ExecuteAsync(null); await actual;
        var receipt = Assert.IsType<LocalePreferenceSaveReceipt>(editor.LastPreferenceSave);
        Assert.Same(actual, receipt.CommandTask); Assert.Null(receipt.ServiceTask); Assert.Null(receipt.WriteTask);
        var failures = new PresentationCleanup(); await editor.BeginStop(failures); failures.ThrowIfFailed();
        Assert.False(Directory.Exists(_directory)); Assert.False(receipt.FileCommitted);
    }

    [AvaloniaTheory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task UnsupportedExistingVersionRefusesBeforeWriteAndRetainsOriginalFile(int version)
    {
        Directory.CreateDirectory(_directory);
        var original = JsonSerializer.SerializeToUtf8Bytes(new LocalePreferences(Version: version), LocaleJsonContext.Default.LocalePreferences);
        await File.WriteAllBytesAsync(PreferencePath, original, TestContext.Current.CancellationToken);
        var service = Service(); var editor = Editor(service); editor.UiLanguage = "fr";
        using var cancellation = TestContext.Current.CancellationToken.Register(editor.SaveCommand.Cancel);
        await editor.SaveCommand.ExecuteAsync(null);
        var receipt = Assert.IsType<LocalePreferenceSaveReceipt>(editor.LastPreferenceSave);
        Assert.IsType<InvalidDataException>(receipt.FirstFailure); Assert.Null(receipt.WriteTask);
        Assert.False(receipt.FileCommitted); Assert.Null(service.PendingApplication);
        Assert.Equal(original, await File.ReadAllBytesAsync(PreferencePath, TestContext.Current.CancellationToken));
        Assert.Equal("en", service.Preferences.UiLanguage); Assert.Equal("fr", editor.UiLanguage); Assert.True(editor.IsDirty);
    }

    [AvaloniaFact]
    public async Task PreCancelledOriginalServiceRetainsCancellationWithoutCreatingDirectory()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.Cancel(); var service = Service(); var request = new LocalePreferences(UiLanguage: "fr");
        var actual = service.SaveAsync(request, cancellation.Token);
        var original = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => actual);
        var receipt = Assert.IsType<LocalePreferenceSaveReceipt>(service.LastSave);
        Assert.Same(actual, receipt.ServiceTask); Assert.Same(original, receipt.FirstFailure);
        Assert.Equal(cancellation.Token, original.CancellationToken); Assert.Null(receipt.WriteTask);
        Assert.False(Directory.Exists(_directory)); Assert.False(receipt.FileCommitted); Assert.False(service.HasUnresolvedSave);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void SyntheticCleanupEnvelopeRetainsOriginalBodyThenCleanupWithoutClaimingNativeObservation(bool hasBody)
    {
        var service = Service(); var receipt = service.CreateSaveReceipt(new());
        var original = hasBody ? new IOException("synthetic original body") : null;
        var cleanup = new UnauthorizedAccessException("synthetic original delete");
        if (original is not null) { receipt.BodyFailure = original; receipt.RetainFirst(original); }
        receipt.CleanupFailure = cleanup; receipt.RetainFirst(cleanup);
        var held = new LocalePreferenceSaveFailure(receipt, cleanup);
        Assert.Same(receipt, held.Receipt); Assert.Same(cleanup, held.CleanupFailure);
        Assert.Same(original ?? (Exception)cleanup, held.InnerException); Assert.Same(original ?? (Exception)cleanup, receipt.FirstFailure);
        Assert.Equal(hasBody ? 2 : 1, held.ErrorsInOrder.Count);
        Assert.Same(original ?? (Exception)cleanup, held.ErrorsInOrder[0]); Assert.Same(cleanup, held.ErrorsInOrder[^1]);
        Assert.Null(receipt.ServiceTask); Assert.Null(receipt.WriteTask); Assert.False(receipt.FileCommitted);
        Assert.False(Directory.Exists(_directory)); // A model-only case, not a native delete-fault injection.
    }

    [AvaloniaFact]
    public async Task ReconciliationObserverNewInputSurvivesWithoutFileReplay()
    {
        var service = Service(); var editor = Editor(service); editor.UiLanguage = "fr";
        EventHandler failure = (_, _) => throw new IOException("original Apply"); service.Changed += failure;
        using var cancellation = TestContext.Current.CancellationToken.Register(editor.SaveCommand.Cancel);
        await editor.SaveCommand.ExecuteAsync(null); service.Changed -= failure;
        var before = await File.ReadAllBytesAsync(PreferencePath, TestContext.Current.CancellationToken);
        editor.UiLanguage = "de";
        service.Changed += (_, _) => { editor.UiLanguage = "ta"; editor.UiLanguage = "de"; }; // A/B/A still is a newer edit.
        editor.DiscardCommand.Execute(null);
        Assert.Null(service.PendingApplication); Assert.Equal("de", editor.UiLanguage); Assert.True(editor.IsDirty);
        Assert.Contains("newer input", editor.Message);
        Assert.Equal(before, await File.ReadAllBytesAsync(PreferencePath, TestContext.Current.CancellationToken));
    }

    [AvaloniaFact]
    public void DiscardCommitsAllSavedFieldsBeforeObserversAndRetainsNewerInput()
    {
        var service = Service(); var editor = Editor(service); editor.UiLanguage = "fr"; editor.Currency = "EUR";
        editor.PropertyChanging += (_, args) =>
        {
            if (args.PropertyName != nameof(LanguageViewModel.UiLanguage)) return;
            Assert.Equal("en", editor.UiLanguage); Assert.Equal("INR", editor.Currency);
            editor.Currency = "USD";
        };
        editor.DiscardCommand.Execute(null);
        Assert.Equal("en", editor.UiLanguage); Assert.Equal("USD", editor.Currency); Assert.True(editor.IsDirty);
        Assert.Contains("newer input", editor.Message); Assert.False(File.Exists(PreferencePath));
    }

    [AvaloniaFact]
    public async Task CancellationFromApplyObserverAfterCommitDoesNotReclassifySuccessfulSave()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var service = Service(); service.Changed += (_, _) => cancellation.Cancel();
        var actual = service.SaveAsync(new LocalePreferences(UiLanguage: "fr"), cancellation.Token); await actual;
        var receipt = Assert.IsType<LocalePreferenceSaveReceipt>(service.LastSave);
        Assert.Same(actual, receipt.ServiceTask); Assert.True(receipt.FileCommitted); Assert.True(receipt.ApplicationCompleted);
        Assert.Null(receipt.FirstFailure); Assert.Null(service.PendingApplication);
        Assert.Equal("fr", (await SavedAsync()).UiLanguage);
    }

    [AvaloniaFact]
    public async Task OriginalPreServiceErrorAndLaterPublicationErrorRemainOrderedInActualCommand()
    {
        var service = Service(); var editor = Editor(service); editor.UiLanguage = "fr";
        var original = new IOException("first busy publication"); var later = new InvalidOperationException("later message publication");
        editor.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(LanguageViewModel.IsSaving) && editor.IsSaving) throw original;
            if (args.PropertyName == nameof(LanguageViewModel.Message)) throw later;
        };
        using var cancellation = TestContext.Current.CancellationToken.Register(editor.SaveCommand.Cancel);
        var actual = editor.SaveCommand.ExecuteAsync(null);
        var aggregate = await Assert.ThrowsAsync<AggregateException>(() => actual);
        Assert.Collection(aggregate.InnerExceptions, first => Assert.Same(original, first), second => Assert.Same(later, second));
        var receipt = Assert.IsType<LocalePreferenceSaveReceipt>(editor.LastPreferenceSave);
        Assert.Same(actual, receipt.CommandTask); Assert.Same(original, receipt.FirstFailure);
        Assert.Same(later, Assert.Single(receipt.PresentationFailures)); Assert.Null(receipt.ServiceTask);
        Assert.False(editor.IsSaving); Assert.True(editor.IsDirty); Assert.False(File.Exists(PreferencePath));
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InitialPreferencesKeepTheirActualTaskForAbsentAndSavedCurrentInput(bool saved)
    {
        var expected = new LocalePreferences(UiLanguage: "fr", ContentLanguage: "ta", FormattingCulture: "en-GB",
            CountryCode: "GB", Currency: "GBP", TimeZone: "UTC", UnitSystem: "imperial");
        if (saved) { Directory.CreateDirectory(_directory); await File.WriteAllBytesAsync(PreferencePath,
            JsonSerializer.SerializeToUtf8Bytes(expected, LocaleJsonContext.Default.LocalePreferences), TestContext.Current.CancellationToken); }
        var service = Service(); var actual = service.InitializeAsync(TestContext.Current.CancellationToken);
        var operation = Assert.IsType<LocaleInitializationOperation>(service.LastInitialization);
        Assert.Same(actual, operation.ServiceTask); await actual;
        Assert.Equal(saved ? expected : new LocalePreferences(), service.Preferences);
        Assert.Equal(saved, operation.PreferenceReadTask is not null);
        Assert.True(operation.ApplicationCompleted); Assert.True(operation.PreferenceBackingCommitted);
        Assert.Null(operation.FirstFailure); Assert.Null(service.LastSave);
    }

    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task OriginalInitialReadCannotUndoKnownSaveButFailedPrecommitStillAllowsA(bool invalidSave, bool readFails)
    {
        var ct = TestContext.Current.CancellationToken; Directory.CreateDirectory(_directory);
        var a = new LocalePreferences(UiLanguage: "fr");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(a, LocaleJsonContext.Default.LocalePreferences);
        await File.WriteAllBytesAsync(PreferencePath, bytes, ct);
        var readError = readFails ? new IOException("original initial preference read") : null;
        var stream = new InitialPreferenceRead(bytes, readError);
        var service = new AppLocaleService(PreferencePath, _ => stream); var editor = Editor(service);
        var initial = service.InitializeAsync(ct); var operation = service.LastInitialization!;
        Task? command = null; Exception? first = null; Exception? observed = null;
        try
        {
            await stream.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
            editor.UiLanguage = "de"; editor.Currency = "EUR";
            if (invalidSave) editor.UnitSystem = "invalid";
            command = editor.SaveCommand.ExecuteAsync(null); await command;
            var receipt = Assert.IsType<LocalePreferenceSaveReceipt>(editor.LastPreferenceSave);
            Assert.Same(command, receipt.CommandTask); Assert.NotNull(receipt.ServiceTask);
            Assert.Equal(!invalidSave, receipt.FileCommitted);
            var message = editor.Message; editor.ContentLanguage = "ar"; var raw = LanguageStamp(editor);
            stream.Release();
            if (readFails) observed = await Assert.ThrowsAsync<IOException>(() => initial);
            else await initial;
            Assert.Same(initial, operation.ServiceTask); Assert.NotNull(operation.PreferenceReadTask);
            Assert.Same(readError, operation.FirstFailure); Assert.Same(readError, observed);
            Assert.Equal(invalidSave ? (readFails ? "en" : "fr") : "de", service.Preferences.UiLanguage);
            Assert.Equal(invalidSave && !readFails, operation.ApplicationCompleted);
            Assert.Same(raw, LanguageStamp(editor)); Assert.Equal("ar", editor.ContentLanguage); Assert.Equal(message, editor.Message);
            AssertLanguageCurrent(editor, snapshot => Assert.Equal("ar", snapshot.ImmutablePayload.ImmutableRawInput.ContentLanguage));
            Assert.Equal(invalidSave ? a : receipt.Request, await SavedAsync());
            if (!invalidSave) { Assert.True(receipt.ApplicationCompleted); Assert.Null(receipt.FirstFailure); Assert.Null(service.PendingApplication); }
            else { Assert.IsType<ArgumentException>(receipt.FirstFailure); Assert.Null(receipt.WriteTask); }
        }
        catch (Exception error) { first = error; }
        finally
        {
            stream.Release(); var failures = new PresentationCleanup(first);
            await JoinInitialTask(initial, failures, observed, first); await JoinInitialTask(command, failures, first: first);
            failures.ThrowIfFailed();
        }
        Assert.Equal(1, stream.CloseCalls); // Actual managed once-close return, not native-close evidence.
    }

    [AvaloniaFact]
    public async Task ReentrantKnownPackRemovalStopsTheRemainingInitialApplyNotifications()
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllBytesAsync(PreferencePath, JsonSerializer.SerializeToUtf8Bytes(new LocalePreferences(UiLanguage: "fr"),
            LocaleJsonContext.Default.LocalePreferences), TestContext.Current.CancellationToken);
        var service = Service(); var removed = false; var flow = 0; var changed = 0;
        service.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(AppLocaleService.Preferences) && !removed) { removed = true; service.RemovePack(); }
            if (args.PropertyName == nameof(AppLocaleService.FlowDirection)) flow++;
        };
        service.Changed += (_, _) => changed++;
        var actual = service.InitializeAsync(TestContext.Current.CancellationToken); await actual;
        var operation = service.LastInitialization!;
        Assert.True(removed); Assert.Equal(1, flow); Assert.Equal(1, changed);
        Assert.True(operation.PreferenceBackingCommitted); Assert.False(operation.ApplicationCompleted);
        Assert.Equal("fr", service.Preferences.UiLanguage); Assert.Null(operation.FirstFailure); Assert.Null(service.LastSave);
    }

    [AvaloniaFact]
    public async Task LanguageCapturedReaderReturnsBeforeOriginalSavingObserverAndKeepsNormalizationAfterBarrier()
    {
        var service = Service(); var editor = Editor(service); editor.CountryCode = "fr"; editor.Currency = "eur";
        var stable = editor.FormRecovery; var notices = 0;
        PropertyChangingEventHandler observer = (_, args) =>
        {
            if (args.PropertyName != nameof(editor.IsSaving) || !editor.IsSaving) return;
            notices++; var original = editor.LastFormSave!;
            Assert.Same(stable, original.OriginalRecovery); Assert.True(original.InputReadReturned);
            Assert.Null(original.InputReadBorrow); Assert.Null(original.InputReadFailure);
            Assert.Equal("fr", original.SubmittedValues!.CountryCode); Assert.Equal("eur", original.SubmittedValues.Currency);
            Assert.Equal("FR", original.Receipt!.Request.CountryCode); Assert.Equal("EUR", original.Receipt.Request.Currency);
            Assert.Null(original.OriginalServiceTask); Assert.Null(original.Receipt.ServiceTask);
            Assert.Throws<InvalidOperationException>(() => stable.Current);
            Assert.Throws<InvalidOperationException>(() => original.Frame!.Captured);
        };
        editor.PropertyChanging += observer;
        try { await editor.SaveCommand.ExecuteAsync(null); }
        finally { editor.PropertyChanging -= observer; }
        Assert.Equal(1, notices); Assert.True(editor.LastFormSave!.ServiceReturnObserved);
        Assert.Same(editor.LastFormSave.Receipt, editor.LastFormSave.SavedPreferenceAcknowledgement);
        Assert.Null(editor.LastFormSave.FirstFailure); Assert.Equal("fr", editor.CountryCode);
    }

    [AvaloniaFact]
    public async Task LanguageInitialEditorUsesInertWholeStampAndRawABACannotReviveStartupAuthority()
    {
        var service = Service(); var editor = Editor(service); using var initial = editor.CaptureInitialLocaleEditor();
        var form = Assert.IsType<FormRecoverySession<LanguageRawForm>.OwnedInputStamp>(initial.Form);
        Assert.Same(LanguageStamp(editor), form); Assert.True(initial.IsBorrowed);
        editor.UiLanguage = "fr"; editor.UiLanguage = "en";
        var later = LanguageStamp(editor); Assert.NotSame(form, later); Assert.True(later.InputVersion > form.InputVersion);
        var actual = service.InitializeAsync(TestContext.Current.CancellationToken); await actual;
        var operation = service.LastInitialization!; Assert.True(operation.ApplicationCompleted);
        Assert.False(editor.CanCompleteInitialLocale(initial, operation)); Assert.False(editor.TryReloadInitialLocale(initial, operation));
        Assert.Same(later, LanguageStamp(editor)); Assert.Equal("en", editor.UiLanguage);
        initial.Dispose(); Assert.False(initial.IsBorrowed);
    }

    private sealed class InitialPreferenceRead(byte[] bytes, Exception? failure = null) : MemoryStream(bytes)
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int CloseCalls { get; private set; }
        internal void Release() => _release.TrySetResult();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            Entered.TrySetResult(); await _release.Task.WaitAsync(ct);
            if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            return await base.ReadAsync(buffer, ct);
        }
        public override ValueTask DisposeAsync() { CloseCalls++; return base.DisposeAsync(); }
    }
    private static async Task JoinInitialTask(Task? task, PresentationCleanup failures, Exception? observed = null, Exception? first = null)
    {
        if (task is null) return;
        try { await task; }
        catch (Exception error) { if (!ReferenceEquals(error, observed) && !ReferenceEquals(error, first)) failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
    }

    private sealed class NoAttachmentFiles : ILocalAttachmentFiles
    {
        public Task<ChosenAttachment?> ChooseAttachmentAsync(CancellationToken ct = default) => Task.FromResult<ChosenAttachment?>(null);
        public Task<LocalAttachmentExportResult> SaveAttachmentAsync(string fileName, Stream completedContent, CancellationToken ct = default) =>
            throw new NotSupportedException("No picker or attachment effect belongs to language saving.");
    }
    public void Dispose()
    {
        _restoreResources(); if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }
}
