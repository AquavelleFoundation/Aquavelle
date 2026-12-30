// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Recovery;
using Aquavelle.UI.Shell;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless.XUnit;
using Innvt.Framework.Abstractions.Recovery;
using Innvt.Framework.Core.Recovery;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Features.Connected;

// Reuse the existing synthetic session/root composition. These are managed memory/source cases,
// not persistent checkpoints, original native-frame retirement or personal-data recovery proof.
public sealed partial class CloudSessionTests
{
    private LanguageViewModel LanguageMemoryEditor(out AppLocaleService service, out string path)
    {
        path = Path.Combine(_directory, "language-raw-" + Guid.NewGuid().ToString("N"), "language.json");
        service = new AppLocaleService(path);
        return new LanguageViewModel(service, new NoFiles());
    }

    [AvaloniaTheory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    [InlineData(4)] [InlineData(5)] [InlineData(6)]
    public void EveryLanguageEditorFieldRetainsInvalidRawInputWithoutStartingAProducer(int field)
    {
        var editor = LanguageMemoryEditor(out _, out var path);
        var initial = LanguageInputStamp(editor);
        var raw = "  unfinished\uD800 \t ";
        SetLanguageRawField(editor, field, raw);
        var current = LanguageInputStamp(editor);
        Assert.NotSame(initial, current); Assert.True(current.InputVersion > initial.InputVersion);
        AssertLanguageSnapshot(editor, snapshot => Assert.Same(raw, LanguageRawFields(snapshot.ImmutablePayload.ImmutableRawInput)[field]));
        Assert.Null(editor.LastFormSave); Assert.Null(editor.LastPreferenceSave);
        Assert.True(editor.IsDirty); Assert.False(editor.FormRecovery.HasCurrentCheckpoint);
        Assert.False(Directory.Exists(Path.GetDirectoryName(path)));
        Assert.True(editor.FormRecovery.TryReserveKeep("language-source-case", out var reservation));
        Assert.Throws<InvalidOperationException>(() => editor.FormRecovery.Inspect(reservation!));
        Assert.Throws<InvalidOperationException>(() => editor.FormRecovery.Current); // Owned history has no untracked projection route.
        Assert.Same(current, LanguageInputStamp(editor)); Assert.True(editor.IsDirty);
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task LanguageOriginalSaveKeepsRawBeforeUppercaseAndLaterInputVersions(bool returnToOriginal)
    {
        var editor = LanguageMemoryEditor(out var service, out _);
        editor.UiLanguage = "fr"; editor.CountryCode = "fr"; editor.Currency = "eur";
        FormRecoverySession<LanguageRawForm>.OwnedInputStamp? later = null;
        service.Changed += (_, _) =>
        {
            var work = Assert.IsType<LanguageViewModel.LanguageSaveOperation>(editor.LastFormSave);
            var receipt = Assert.IsType<LocalePreferenceSaveReceipt>(work.Receipt);
            Assert.Same(work.ActualCommandTask, work.Frame!.ActualFullTask);
            Assert.Same(work.ActualCommandTask, receipt.CommandTask);
            Assert.Same(receipt.ServiceTask, work.OriginalServiceTask);
            Assert.NotNull(receipt.WriteTask); Assert.True(receipt.WriteTask.IsCompletedSuccessfully);
            Assert.True(receipt.FileCommitted); Assert.False(receipt.ApplicationCompleted);
            Assert.False(work.ServiceReturnObserved); Assert.False(work.ActualCommandTask!.IsCompleted);
            editor.UiLanguage = "de";
            if (returnToOriginal) editor.UiLanguage = "fr";
            later = LanguageInputStamp(editor);
        };
        using var cancellation = TestContext.Current.CancellationToken.Register(editor.SaveCommand.Cancel);
        var full = editor.SaveCommand.ExecuteAsync(null); await full;
        var operation = editor.LastFormSave!; var saved = operation.Receipt!;
        Assert.Same(editor, operation.OriginalOwner); Assert.Same(service, operation.OriginalService);
        Assert.Same(full, operation.ActualCommandTask); Assert.Same(full, operation.Frame!.ActualFullTask);
        Assert.Same(saved.ServiceTask, operation.OriginalServiceTask); Assert.NotSame(full, saved.ServiceTask);
        Assert.Equal("fr", operation.SubmittedValues!.CountryCode); Assert.Equal("eur", operation.SubmittedValues.Currency);
        Assert.Equal("FR", saved.Request.CountryCode); Assert.Equal("EUR", saved.Request.Currency);
        Assert.True(operation.InputReadReturned); Assert.Null(operation.InputReadBorrow); Assert.Null(operation.InputReadFailure);
        AssertLanguageCaptured(editor, operation, snapshot =>
        {
            Assert.Equal("fr", snapshot.ImmutablePayload.ImmutableRawInput.CountryCode);
            Assert.Equal("eur", snapshot.ImmutablePayload.ImmutableRawInput.Currency);
            Assert.True(LanguageInputStamp(editor).InputVersion > snapshot.InputVersion);
        });
        Assert.Equal(later!.InputVersion, LanguageInputStamp(editor).InputVersion);
        Assert.True(operation.ServiceReturnObserved); Assert.True(operation.Frame.OriginalReturnObserved);
        Assert.Same(saved, operation.ActualReturnedReceipt); Assert.Same(saved, operation.Frame.ActualReturnedValue);
        Assert.Null(operation.FirstFailure); Assert.False(editor.FormRecovery.HasCurrentCheckpoint);
        Assert.Equal(!returnToOriginal, editor.IsDirty); Assert.Equal(returnToOriginal ? "fr" : "de", editor.UiLanguage);
        var originalWrite = saved.WriteTask;
        editor.DiscardCommand.Execute(null);
        Assert.Equal("fr", editor.UiLanguage); Assert.Equal("FR", editor.CountryCode); Assert.False(editor.IsDirty);
        Assert.Same(originalWrite, saved.WriteTask); Assert.Same(operation, editor.LastFormSave);
        AssertLanguageSnapshot(editor, snapshot => Assert.Equal("FR", snapshot.ImmutablePayload.ImmutableRawInput.CountryCode));
    }

    [AvaloniaTheory]
    [InlineData(3)] [InlineData(4)]
    public async Task NullLanguageInputIsCapturedBeforeNormalizationFailureWithoutAServiceOrWrite(int field)
    {
        var editor = LanguageMemoryEditor(out var service, out var path);
        SetLanguageRawField(editor, field, null);
        var actual = editor.SaveCommand.ExecuteAsync(null);
        var error = await Assert.ThrowsAsync<NullReferenceException>(() => actual);
        var work = editor.LastFormSave!;
        Assert.Null(LanguageValueFields(work.SubmittedValues!)[field]);
        Assert.True(work.InputReadReturned); Assert.Null(work.InputReadBorrow);
        Assert.Same(work, work.Frame!.OriginalReceiver); Assert.Same(actual, work.ActualCommandTask);
        Assert.Same(actual, work.Frame.ActualFullTask); Assert.True(actual.IsFaulted);
        Assert.Same(error, work.FirstFailure); Assert.Same(editor, work.FirstFailureReceiver);
        Assert.Same(error, work.Frame.FirstFailure); Assert.Same(editor, work.Frame.FirstFailureReceiver);
        Assert.Null(work.Receipt); Assert.Null(work.OriginalServiceTask); Assert.Null(service.LastSave);
        Assert.False(work.ServiceReturnObserved); Assert.False(work.Frame.OriginalReturnObserved);
        Assert.True(editor.IsDirty); Assert.False(editor.IsSaving);
        Assert.False(Directory.Exists(Path.GetDirectoryName(path)));
    }

    [AvaloniaFact]
    public async Task LanguageValidationRefusalRecordsOriginalServiceFailureDespiteHandledCommandCompletion()
    {
        var editor = LanguageMemoryEditor(out _, out var path); editor.UnitSystem = "not-a-unit-system";
        using var cancellation = TestContext.Current.CancellationToken.Register(editor.SaveCommand.Cancel);
        var full = editor.SaveCommand.ExecuteAsync(null); await full;
        var work = editor.LastFormSave!; var receipt = work.Receipt!;
        Assert.Same(full, work.ActualCommandTask); Assert.True(full.IsCompletedSuccessfully);
        Assert.True(receipt.ServiceTask!.IsFaulted); Assert.Same(receipt.ServiceTask, work.OriginalServiceTask);
        Assert.IsType<ArgumentException>(receipt.FirstFailure);
        Assert.Same(receipt.FirstFailure, work.FirstFailure); Assert.Same(work.OriginalServiceTask, work.FirstFailureReceiver);
        Assert.Same(work.FirstFailure, work.Frame!.FirstFailure);
        Assert.False(work.ServiceReturnObserved); Assert.False(work.Frame.OriginalReturnObserved);
        Assert.Equal("not-a-unit-system", work.SubmittedValues!.UnitSystem);
        Assert.Null(receipt.WriteTask); Assert.False(receipt.FileCommitted); Assert.True(editor.IsDirty);
        Assert.False(Directory.Exists(Path.GetDirectoryName(path)));
    }

    [AvaloniaFact]
    public async Task LanguageCommittedApplyFailureAndExplicitReconciliationKeepOriginalFactsWithoutReplay()
    {
        var editor = LanguageMemoryEditor(out var service, out _); editor.UiLanguage = "fr";
        var failure = new IOException("Original language Apply callback");
        EventHandler callback = (_, _) => throw failure; service.Changed += callback;
        using var cancellation = TestContext.Current.CancellationToken.Register(editor.SaveCommand.Cancel);
        var actual = editor.SaveCommand.ExecuteAsync(null); await actual;
        var work = editor.LastFormSave!; var saved = work.Receipt!;
        Assert.True(saved.FileCommitted); Assert.False(saved.ApplicationCompleted); Assert.True(editor.IsDirty);
        Assert.Same(failure, saved.FirstFailure); Assert.Same(failure, work.FirstFailure);
        Assert.Same(failure, work.Frame!.FirstFailure); Assert.Same(saved.ServiceTask, work.FirstFailureReceiver);
        Assert.False(work.ServiceReturnObserved); Assert.False(work.Frame.OriginalReturnObserved);
        var firstWrite = saved.WriteTask; await editor.SaveCommand.ExecuteAsync(null);
        Assert.Same(work, editor.LastFormSave); Assert.Same(firstWrite, saved.WriteTask);
        service.Changed -= callback; editor.DiscardCommand.Execute(null);
        Assert.True(saved.ApplicationReconciled); Assert.False(editor.IsDirty);
        Assert.Same(work, editor.LastFormSave); Assert.Same(failure, work.Frame.FirstFailure);
        Assert.False(work.Frame.OriginalReturnObserved); Assert.Same(firstWrite, saved.WriteTask);
        AssertLanguageSnapshot(editor, snapshot => Assert.Equal(service.Preferences.UiLanguage, snapshot.ImmutablePayload.ImmutableRawInput.UiLanguage));
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task LanguagePreServiceObserverFailureKeepsExactOriginalProducerAndFirst(bool changed)
    {
        var editor = LanguageMemoryEditor(out _, out var path); editor.UiLanguage = "fr";
        var failure = new InvalidOperationException("Original opening language observer");
        PropertyChangingEventHandler changing = (_, args) =>
        { if (args.PropertyName == nameof(LanguageViewModel.IsSaving) && editor.IsSaving) throw failure; };
        PropertyChangedEventHandler changedHandler = (_, args) =>
        { if (args.PropertyName == nameof(LanguageViewModel.IsSaving) && editor.IsSaving) throw failure; };
        if (changed) editor.PropertyChanged += changedHandler; else editor.PropertyChanging += changing;
        var actual = editor.SaveCommand.ExecuteAsync(null);
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => actual));
        var work = editor.LastFormSave!;
        Assert.Same(actual, work.ActualCommandTask); Assert.Same(actual, work.Receipt!.CommandTask);
        Assert.Same(actual, work.Frame!.ActualFullTask); Assert.Null(work.OriginalServiceTask);
        Assert.Same(failure, work.Receipt.FirstFailure); Assert.Same(failure, work.FirstFailure);
        Assert.Same(editor, work.FirstFailureReceiver); Assert.Same(failure, work.Frame.FirstFailure);
        Assert.False(work.Frame.OriginalReturnObserved); Assert.True(editor.IsDirty); Assert.False(editor.IsSaving);
        Assert.False(Directory.Exists(Path.GetDirectoryName(path)));
    }

    [AvaloniaFact]
    public async Task LanguageRawBoundRefusalRetainsOriginalEditorAndCompletedFaultWithoutAnEmptySubmission()
    {
        var editor = LanguageMemoryEditor(out _, out var path); var before = LanguageInputStamp(editor);
        var raw = new string('x', RawFormSnapshotLimits.MaximumFieldCodeUnits + 1); editor.UiLanguage = raw;
        Assert.Same(raw, editor.UiLanguage); Assert.Same(before, LanguageInputStamp(editor));
        Assert.NotNull(editor.FirstFormCaptureFailure); Assert.True(editor.IsDirty);
        var actual = editor.SaveCommand.ExecuteAsync(null);
        var failure = await Assert.ThrowsAsync<ArgumentException>(() => actual);
        var work = editor.LastFormSave!;
        Assert.Same(actual, work.ActualCommandTask); Assert.Same(failure, work.CaptureFailure);
        Assert.Same(failure, work.FirstFailure); Assert.Null(work.SubmittedValues); Assert.Null(work.Frame);
        Assert.Null(work.Receipt); Assert.Null(work.OriginalServiceTask); Assert.Same(raw, editor.UiLanguage);
        Assert.Same(before, LanguageInputStamp(editor)); Assert.False(Directory.Exists(Path.GetDirectoryName(path)));
        editor.UiLanguage = "fr"; Assert.Null(editor.FormCaptureFailure); Assert.NotNull(editor.FirstFormCaptureFailure);
        AssertLanguageSnapshot(editor, snapshot => Assert.Equal("fr", snapshot.ImmutablePayload.ImmutableRawInput.UiLanguage));
        Assert.Same(work, editor.LastFormSave); // A corrective edit does not silently retry the action.
    }

    [AvaloniaFact]
    public async Task SyntheticCommonReturnConflictCannotReplaceRealReceiptTaskOrLoseItsCompletedReturn()
    {
        var editor = LanguageMemoryEditor(out var service, out _); editor.UiLanguage = "fr";
        var unrelatedDescription = new object(); var diagnostic = new IOException("Borrowed bookkeeping diagnostic");
        editor.OperationDiagnostic = _ => throw diagnostic;
        // An intentionally inconsistent memory report, not a producer, native fact or actual service return.
        service.Changed += (_, _) => editor.FormRecovery.ObserveActionReturn(editor.LastFormSave!.Frame!, unrelatedDescription);
        using var cancellation = TestContext.Current.CancellationToken.Register(editor.SaveCommand.Cancel);
        var full = editor.SaveCommand.ExecuteAsync(null); await full;
        var work = editor.LastFormSave!; var receipt = work.Receipt!;
        Assert.Same(full, work.ActualCommandTask); Assert.Same(full, work.Frame!.ActualFullTask);
        Assert.True(full.IsCompletedSuccessfully); Assert.True(work.OriginalServiceTask!.IsCompletedSuccessfully);
        Assert.True(receipt.ApplicationCompleted); Assert.True(work.ServiceReturnObserved);
        Assert.Same(receipt, work.ActualReturnedReceipt); Assert.Null(receipt.FirstFailure);
        Assert.NotNull(work.BookkeepingFailure); Assert.Same(work.BookkeepingFailure, editor.FormBookkeepingFailure);
        Assert.Same(diagnostic, editor.FormDiagnosticFailure); Assert.Same(work.BookkeepingFailure, editor.OperationFailure);
        Assert.Same(unrelatedDescription, work.Frame.ActualReturnedValue);
        Assert.Same(receipt, work.Frame.FirstConflictingReturnedValue); Assert.True(editor.IsDirty);
        Assert.False(editor.FormRecovery.HasCurrentCheckpoint);
        await editor.SaveCommand.ExecuteAsync(null); Assert.Same(work, editor.LastFormSave);
        Assert.Same(full, receipt.CommandTask); // No second task, producer or disk replay is invented.
    }

    [AvaloniaFact]
    public async Task LanguageAcceptedOwnerSealJoinsOriginalPendingCommandAndDoesNotCapturePostSealEdits()
    {
        var editor = LanguageMemoryEditor(out _, out var path); editor.UiLanguage = "fr";
        Task? settlement = null; FormRecoverySession<LanguageRawForm>.OwnedInputStamp? sealedInput = null;
        editor.PropertyChanging += (_, args) =>
        {
            if (args.PropertyName != nameof(LanguageViewModel.IsSaving) || !editor.IsSaving) return;
            var work = editor.LastFormSave!;
            Assert.NotNull(work.ActualCommandTask); Assert.NotNull(work.Receipt!.CommandTask);
            sealedInput = LanguageInputStamp(editor);
            var cleanup = new PresentationCleanup(); settlement = editor.BeginStop(cleanup); cleanup.ThrowIfFailed();
            Assert.False(settlement.IsCompleted); Assert.False(work.ActualCommandTask!.IsCompleted);
            editor.UiLanguage = "after seal";
            Assert.Same(sealedInput, LanguageInputStamp(editor));
        };
        var full = editor.SaveCommand.ExecuteAsync(null); await full;
        await settlement!.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var operation = editor.LastFormSave!;
        Assert.Same(full, operation.ActualCommandTask); Assert.Same(full, operation.Frame!.ActualFullTask);
        Assert.True(full.IsCompleted); Assert.Null(operation.OriginalServiceTask); Assert.Null(operation.Receipt!.WriteTask);
        Assert.False(operation.ServiceReturnObserved); Assert.False(operation.Frame.OriginalReturnObserved);
        Assert.Same(sealedInput, LanguageInputStamp(editor));
        AssertLanguageSnapshot(editor, snapshot => Assert.Equal("fr", snapshot.ImmutablePayload.ImmutableRawInput.UiLanguage));
        Assert.Throws<InvalidOperationException>(() => editor.FormRecovery.AcceptOwnedInput(
            new LanguageRawForm("fr", "en", "en-IN", "IN", "INR", "UTC", "metric")));
        await editor.SaveCommand.ExecuteAsync(null); Assert.Same(operation, editor.LastFormSave);
        Assert.False(Directory.Exists(Path.GetDirectoryName(path)));
    }

    [AvaloniaFact]
    public async Task LanguageRealRootRetainsDirtyParticipantUntilExplicitResolutionAndOriginalAcceptedSeal()
    {
        var clock = new Clock(); var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        using var main = await DepartureMainAsync(session, new DeparturePreferences());
        using var desktop = new ClassicDesktopStyleApplicationLifetime { MainWindow = new Window() };
        var app = DepartureRoot(main, desktop); var editor = main.Workspace!.Language;
        Assert.Same(editor.FormRecovery, main.LanguageForm);
        editor.UiLanguage = "unfinished invalid language"; InvokeDeparture(app, desktop);
        Assert.Null(DepartureField(app, "_shutdown")); Assert.True(desktop.MainWindow!.IsEnabled);
        Assert.True(main.Navigate("language")); Assert.True(editor.IsDirty);
        editor.UiLanguage = "fr"; var full = editor.SaveCommand.ExecuteAsync(null); await full;
        var work = editor.LastFormSave!; Assert.True(work.Receipt!.ApplicationCompleted);
        editor.UiLanguage = "newer unsaved input"; InvokeDeparture(app, desktop);
        Assert.Null(DepartureField(app, "_shutdown")); Assert.Same(work, editor.LastFormSave);
        editor.DiscardCommand.Execute(null); Assert.False(editor.IsDirty);
        await AcceptLocalDepartureAtRealRootAsync(app, main, desktop);
        Assert.Same(editor.FormRecovery, main.LanguageForm); Assert.Same(full, work.ActualCommandTask);
        Assert.Throws<InvalidOperationException>(() => main.LanguageForm!.AcceptOwnedInput(
            new LanguageRawForm("fr", "en", "en-IN", "IN", "INR", "UTC", "metric")));
        Assert.False(editor.FormRecovery.HasCurrentCheckpoint);
        // The existing helper deliberately faults the original provider disposal, so no native exit is entered.
    }

    // Test-only synchronous assertions retain no raw/snapshot aliases after positive return.
    private static FormRecoverySession<LanguageRawForm>.OwnedInputStamp LanguageInputStamp(LanguageViewModel editor)
    {
        Assert.True(editor.FormRecovery.TryGetOwnedInputStamp(out var stamp)); return stamp!;
    }
    private static void AssertLanguageSnapshot(LanguageViewModel editor, Action<FormRecoverySnapshot<LanguageRawForm>> assertion)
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
    private static void AssertLanguageCaptured(LanguageViewModel editor, LanguageViewModel.LanguageSaveOperation operation,
        Action<FormRecoverySnapshot<LanguageRawForm>> assertion)
    {
        var reader = new object(); var recovery = editor.FormRecovery;
        Assert.True(recovery.TryBorrowCapturedSnapshot(operation.Frame!, editor, reader, out var borrow));
        try { assertion(borrow!.Snapshot); }
        catch (Exception error)
        {
            try { recovery.RecordSnapshotBorrowFailure(borrow!, reader, error); }
            catch (Exception bookkeeping) { throw new AggregateException(error, bookkeeping); }
            throw;
        }
        Assert.True(recovery.TryReturnSnapshotBorrow(borrow!, editor, reader));
    }
    private static string?[] LanguageValueFields(LanguageViewModel.LanguageSaveValues raw) =>
        [raw.UiLanguage, raw.ContentLanguage, raw.FormattingCulture, raw.CountryCode, raw.Currency, raw.TimeZone, raw.UnitSystem];
    private static string?[] LanguageRawFields(LanguageRawForm raw) =>
        [raw.UiLanguage, raw.ContentLanguage, raw.FormattingCulture, raw.CountryCode, raw.Currency, raw.TimeZone, raw.UnitSystem];
    private static void SetLanguageRawField(LanguageViewModel editor, int field, string? value)
    {
        switch (field)
        {
            case 0: editor.UiLanguage = value!; break;
            case 1: editor.ContentLanguage = value!; break;
            case 2: editor.FormattingCulture = value!; break;
            case 3: editor.CountryCode = value!; break;
            case 4: editor.Currency = value!; break;
            case 5: editor.TimeZone = value!; break;
            case 6: editor.UnitSystem = value!; break;
            default: throw new ArgumentOutOfRangeException(nameof(field));
        }
    }
}
