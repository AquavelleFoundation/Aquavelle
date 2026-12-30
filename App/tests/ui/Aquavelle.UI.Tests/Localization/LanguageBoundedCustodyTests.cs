// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Runtime.ExceptionServices;
using Aquavelle.UI.Localization;
using Avalonia.Headless.XUnit;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Localization;

// Actual original editor/service and synthetic local preference files only. Definitions UNRUN.
public sealed partial class LanguagePreferenceCommitTests
{
    [AvaloniaFact]
    public async Task RepeatedLanguageSavesJoinOriginalServiceWriteAndReadBeforeBypassingOnlyCleanPredecessors()
    {
        var service = Service(); var editor = Editor(service);
        var operations = new List<LanguageViewModel.LanguageSaveOperation>(); var commands = new List<Task>();
        Exception? first = null;
        using var cancellation = TestContext.Current.CancellationToken.Register(editor.SaveCommand.Cancel);
        try
        {
            for (var index = 0; index < 48; index++)
            {
                editor.UiLanguage = index % 2 == 0 ? "fr" : "de"; editor.CountryCode = "fr"; editor.Currency = "eur";
                var actual = editor.SaveCommand.ExecuteAsync(null); commands.Add(actual);
                var original = editor.LastFormSave!; operations.Add(original); await actual;
                var receipt = original.Receipt!;
                Assert.Same(actual, original.ActualCommandTask); Assert.Same(actual, receipt.CommandTask);
                Assert.Same(original.OriginalServiceTask, receipt.ServiceTask); Assert.True(receipt.ServiceTask!.IsCompletedSuccessfully);
                Assert.True(receipt.WriteTask!.IsCompletedSuccessfully); receipt.WriteTask.GetAwaiter().GetResult();
                Assert.Same(receipt, original.ActualReturnedReceipt); Assert.Same(receipt, original.SavedPreferenceAcknowledgement);
                Assert.True(original.ServiceReturnObserved); Assert.True(receipt.FileCommitted); Assert.True(receipt.ApplicationCompleted);
                Assert.Equal("fr", original.SubmittedValues!.CountryCode); Assert.Equal("eur", original.SubmittedValues.Currency);
                Assert.Equal("FR", receipt.Request.CountryCode); Assert.Equal("EUR", receipt.Request.Currency);
                Assert.Equal(receipt.Request, await SavedAsync()); Assert.Equal(receipt.Request, service.Preferences);
                Assert.Null(original.FirstFailure); Assert.Null(receipt.FirstFailure);
                if (index == 0) Assert.Null(receipt.PreferenceRead);
                else
                {
                    var read = Assert.IsType<LocalePreferenceReadOperation>(receipt.PreferenceRead);
                    Assert.Same(receipt.PreferenceReadTask, read.FullTask); Assert.True(read.FullTask!.IsCompletedSuccessfully);
                    Assert.True(read.BodyTask!.IsCompletedSuccessfully); Assert.True(read.CloseTask!.IsCompletedSuccessfully);
                    Assert.Same(read.BytesRead, read.FullTask.GetAwaiter().GetResult());
                    Assert.Same(read.BytesRead, read.BodyTask.GetAwaiter().GetResult()); read.CloseTask.GetAwaiter().GetResult();
                }
                Assert.Equal(Math.Min(index + 1, 2), editor.FormRecovery.ChargedCustodyFrames);
                Assert.True(original.InputReadReturned); Assert.Null(original.InputReadBorrow); Assert.Null(original.InputReadFailure);
                Assert.InRange(editor.LanguageRetentionScope.AcknowledgedHistoryCount, 0, 1);
                Assert.False(original.Frame!.IsExplicitlyRetired);
                if (index > 0)
                {
                    Assert.Same(operations[index - 1], original.Previous);
                    Assert.Same(operations[index - 1].Receipt, receipt.Previous);
                    Assert.False(operations[index - 1].Frame!.IsExplicitlyRetired); // Still the actual previous/current domain root at entry.
                }
                if (index > 1)
                {
                    var retired = operations[index - 2];
                    Assert.True(retired.Frame!.IsExplicitlyRetired); Assert.NotNull(retired.RetirementReceipt);
                    Assert.Null(original.Previous!.Previous); Assert.Null(receipt.Previous!.Previous);
                    // Test-held old aliases remain ordinary facts; retirement promises no universal alias erasure.
                    Assert.NotNull(retired.OriginalServiceTask); Assert.NotNull(retired.Receipt!.WriteTask);
                    Assert.Equal(1, editor.LanguageRetentionScope.AcknowledgedHistoryCount);
                    AssertLanguageCurrent(editor, snapshot => Assert.Equal(retired.SubmittedValues!.UiLanguage,
                        Assert.Single(snapshot.ImmutablePayload.Submissions).ImmutableInput.UiLanguage));
                }
            }
            Assert.False(editor.IsDirty); Assert.False(editor.IsSaving);
        }
        catch (Exception error) { first = error; }
        finally { await FinishLanguageCustody(editor, operations, commands, [], first); }
    }

    [AvaloniaFact]
    public async Task KnownReconciledCurrentBaselineDoesNotAcknowledgeTheOriginalApplyFaultOrLoseItsPredecessor()
    {
        var service = Service(); var editor = Editor(service);
        var operations = new List<LanguageViewModel.LanguageSaveOperation>(); var commands = new List<Task>();
        var failure = new IOException("Original Apply failed after actual Move"); Exception? first = null;
        EventHandler listener = (_, _) => throw failure; service.Changed += listener;
        using var cancellation = TestContext.Current.CancellationToken.Register(editor.SaveCommand.Cancel);
        try
        {
            editor.UiLanguage = "fr"; var actual = editor.SaveCommand.ExecuteAsync(null); commands.Add(actual);
            var unknown = editor.LastFormSave!; operations.Add(unknown); await actual;
            Assert.Same(failure, unknown.FirstFailure); Assert.Same(failure, unknown.Receipt!.ApplyFailure);
            Assert.True(unknown.Receipt.FileCommitted); Assert.False(unknown.ServiceReturnObserved);
            service.Changed -= listener; editor.DiscardCommand.Execute(null);
            Assert.True(unknown.Receipt.ApplicationReconciled); Assert.False(service.HasUnresolvedSave);
            Assert.Same(failure, unknown.Receipt.FirstFailure); Assert.False(unknown.Frame!.IsExplicitlyRetired);
            for (var index = 0; index < 32; index++)
            {
                editor.UiLanguage = index % 2 == 0 ? "de" : "fr";
                var next = editor.SaveCommand.ExecuteAsync(null); commands.Add(next);
                var clean = editor.LastFormSave!; operations.Add(clean); await next;
                Assert.True(clean.ServiceReturnObserved); Assert.Same(clean.Receipt, clean.SavedPreferenceAcknowledgement);
                Assert.False(unknown.Frame.IsExplicitlyRetired); Assert.Null(unknown.RetirementReceipt);
                if (index > 1)
                {
                    Assert.Same(unknown, clean.Previous!.Previous);
                    Assert.Same(unknown.Receipt, clean.Receipt!.Previous!.Previous);
                    Assert.Equal(3, editor.FormRecovery.ChargedCustodyFrames);
                }
            }
            Assert.Same(failure, unknown.FirstFailure); Assert.Null(unknown.SavedPreferenceAcknowledgement);
        }
        catch (Exception error) { first = error; }
        finally { service.Changed -= listener; await FinishLanguageCustody(editor, operations, commands, [failure], first); }
    }

    [AvaloniaFact]
    public async Task EarlierMainEditorBorrowMustActuallyReturnBeforeItsSavedTaskAndReceiptChainsCanRetire()
    {
        var service = Service(); var editor = Editor(service);
        var operations = new List<LanguageViewModel.LanguageSaveOperation>(); var commands = new List<Task>();
        using var initial = editor.CaptureInitialLocaleEditor(); Exception? first = null;
        using var cancellation = TestContext.Current.CancellationToken.Register(editor.SaveCommand.Cancel);
        try
        {
            for (var index = 0; index < 4; index++)
            {
                editor.UiLanguage = index % 2 == 0 ? "fr" : "de";
                var actual = editor.SaveCommand.ExecuteAsync(null); commands.Add(actual); operations.Add(editor.LastFormSave!); await actual;
            }
            Assert.True(initial.IsBorrowed); Assert.Equal(4, editor.FormRecovery.ChargedCustodyFrames);
            Assert.All(operations, original => Assert.False(original.Frame!.IsExplicitlyRetired));
            initial.Dispose(); Assert.False(initial.IsBorrowed); // Pure return of this exact existing owner borrow, no resource cleanup.
            var later = editor.SaveCommand.ExecuteAsync(null); commands.Add(later); operations.Add(editor.LastFormSave!); await later;
            Assert.All(operations.Take(3), original => Assert.True(original.Frame!.IsExplicitlyRetired));
            Assert.False(operations[3].Frame!.IsExplicitlyRetired); Assert.False(operations[4].Frame!.IsExplicitlyRetired);
            Assert.Equal(2, editor.FormRecovery.ChargedCustodyFrames);
        }
        catch (Exception error) { first = error; }
        finally { initial.Dispose(); await FinishLanguageCustody(editor, operations, commands, [], first); }
    }

    [AvaloniaFact]
    public async Task ActualDiscardBorrowSurvivesFeedbackRetirementAndNestedOriginalSaveUntilTheStackReturns()
    {
        var service = Service(); var editor = Editor(service);
        var operations = new List<LanguageViewModel.LanguageSaveOperation>(); var commands = new List<Task>();
        Task? nested = null; Exception? first = null; var fired = false;
        PropertyChangingEventHandler? listener = null;
        using var cancellation = TestContext.Current.CancellationToken.Register(editor.SaveCommand.Cancel);
        try
        {
            for (var index = 0; index < 2; index++)
            { editor.UiLanguage = index == 0 ? "fr" : "de"; var actual = editor.SaveCommand.ExecuteAsync(null); commands.Add(actual); operations.Add(editor.LastFormSave!); await actual; }
            var original = operations[0]; editor.UiLanguage = "it";
            listener = (_, e) =>
            {
                if (fired || e.PropertyName != nameof(editor.UiLanguage)) return; fired = true;
                editor.Message = "New feedback retires current publication";
                nested = editor.SaveCommand.ExecuteAsync(null); commands.Add(nested); operations.Add(editor.LastFormSave!);
                Assert.False(original.Frame!.IsExplicitlyRetired); Assert.Null(original.RetirementReceipt);
            };
            editor.PropertyChanging += listener; editor.DiscardCommand.Execute(null);
            Assert.True(fired); Assert.NotNull(nested); await nested!;
            Assert.False(original.Frame!.IsExplicitlyRetired); Assert.Null(original.RetirementReceipt);
            editor.PropertyChanging -= listener; listener = null;
            var later = editor.SaveCommand.ExecuteAsync(null); commands.Add(later); operations.Add(editor.LastFormSave!); await later;
            Assert.True(original.Frame.IsExplicitlyRetired); Assert.Equal(2, editor.FormRecovery.ChargedCustodyFrames);
        }
        catch (Exception error) { first = error; }
        finally { if (listener is not null) editor.PropertyChanging -= listener; await FinishLanguageCustody(editor, operations, commands, [], first); }
    }

    [AvaloniaFact]
    public async Task ReleasedSavingCallbackCannotCertifyTheStillRunningOriginalCommandPostlude()
    {
        var service = Service(); var editor = Editor(service);
        var operations = new List<LanguageViewModel.LanguageSaveOperation>(); var commands = new List<Task>();
        Task? nested = null; Exception? first = null; var fired = false;
        LanguageViewModel.LanguageSaveOperation? original = null;
        PropertyChangedEventHandler listener = (_, e) =>
        {
            if (fired || e.PropertyName != nameof(editor.IsSaving) || editor.IsSaving
                || editor.LastFormSave is not { ServiceReturnObserved: true } captured) return;
            fired = true; original = captured; operations.Add(captured);
            Assert.False(original.ActualCommandTask!.IsCompleted);
            nested = editor.SaveCommand.ExecuteAsync(null); commands.Add(nested); operations.Add(editor.LastFormSave!);
            Assert.False(original.Frame!.IsExplicitlyRetired);
        };
        using var cancellation = TestContext.Current.CancellationToken.Register(editor.SaveCommand.Cancel);
        try
        {
            // Two already-clean turns make the next target eligible, but the actual pending command remains a live original.
            for (var index = 0; index < 2; index++)
            { var actual = editor.SaveCommand.ExecuteAsync(null); commands.Add(actual); operations.Add(editor.LastFormSave!); await actual; }
            editor.PropertyChanged += listener;
            var actualThird = editor.SaveCommand.ExecuteAsync(null); commands.Add(actualThird); operations.Add(editor.LastFormSave!); await actualThird;
            Assert.True(fired); Assert.NotNull(nested); await nested!; Assert.NotNull(original);
            Assert.False(original.Frame!.IsExplicitlyRetired);
            editor.PropertyChanged -= listener;
            for (var index = 0; index < 2; index++)
            { var later = editor.SaveCommand.ExecuteAsync(null); commands.Add(later); operations.Add(editor.LastFormSave!); await later; }
            Assert.True(original.Frame.IsExplicitlyRetired); Assert.Equal(2, editor.FormRecovery.ChargedCustodyFrames);
        }
        catch (Exception error) { first = error; }
        finally { editor.PropertyChanged -= listener; await FinishLanguageCustody(editor, operations, commands, [], first); }
    }

    [AvaloniaTheory]
    [InlineData("none")] [InlineData("raw")] [InlineData("raw-aba")]
    [InlineData("feedback")] [InlineData("feedback-aba")] [InlineData("discard")]
    public async Task SixteenFaultedLanguageSubmissionsRefuseWithoutNewReceiverAndKeepActualQuotaCallbackInput(string change)
    {
        var service = Service(); var editor = Editor(service); editor.UnitSystem = "invalid";
        var operations = new List<LanguageViewModel.LanguageSaveOperation>(); var commands = new List<Task>();
        var expected = new List<Exception>(); Exception? first = null; var fired = false;
        PropertyChangingEventHandler? listener = null;
        using var cancellation = TestContext.Current.CancellationToken.Register(editor.SaveCommand.Cancel);
        try
        {
            for (var index = 0; index < 16; index++)
            {
                var actual = editor.SaveCommand.ExecuteAsync(null); commands.Add(actual);
                var original = editor.LastFormSave!; operations.Add(original); await actual;
                var error = Assert.IsType<ArgumentException>(original.FirstFailure); expected.Add(error);
                Assert.True(original.OriginalServiceTask!.IsFaulted); Assert.Null(original.Receipt!.WriteTask);
                Assert.False(original.Frame!.IsExplicitlyRetired); Assert.Equal(index + 1, editor.FormRecovery.ChargedCustodyFrames);
            }
            var last = editor.LastFormSave; var receipt = editor.LastPreferenceSave;
            editor.UnitSystem = "metric"; editor.UiLanguage = "fr"; editor.Message = "Current feedback";
            listener = (_, e) =>
            {
                if (fired || e.PropertyName != nameof(editor.Message)) return; fired = true;
                if (change == "raw") editor.UiLanguage = "de";
                else if (change == "raw-aba") { editor.UiLanguage = "de"; editor.UiLanguage = "fr"; }
                else if (change == "feedback") editor.Message = "Newer feedback";
                else if (change == "feedback-aba") { editor.Message = "Temporary feedback"; editor.Message = "Current feedback"; }
                else if (change == "discard") editor.DiscardCommand.Execute(null);
            };
            editor.PropertyChanging += listener;
            var refused = editor.SaveCommand.ExecuteAsync(null); commands.Add(refused); await refused;
            Assert.True(fired); Assert.Same(last, editor.LastFormSave); Assert.Same(receipt, editor.LastPreferenceSave);
            Assert.Same(receipt, service.LastSave); Assert.Equal(16, editor.FormRecovery.ChargedCustodyFrames);
            Assert.False(Directory.Exists(_directory)); // All original service refusals preceded the write; no personal file is involved.
            if (change == "none") Assert.Equal(AppText.Get("ui.local.profile.save.custody.full"), editor.Message);
            else if (change == "feedback") Assert.Equal("Newer feedback", editor.Message);
            else if (change == "discard") { Assert.Equal("en", editor.UiLanguage); Assert.False(editor.IsDirty); }
            else Assert.Equal("Current feedback", editor.Message);
            if (change == "raw") Assert.Equal("de", editor.UiLanguage);
            if (change == "raw-aba") Assert.Equal("fr", editor.UiLanguage);
            editor.PropertyChanging -= listener; listener = null;
            for (var index = 0; index < 32; index++)
            { var again = editor.SaveCommand.ExecuteAsync(null); commands.Add(again); await again; }
            Assert.Same(last, editor.LastFormSave); Assert.Same(receipt, service.LastSave);
            Assert.All(operations, original => Assert.False(original.Frame!.IsExplicitlyRetired));
        }
        catch (Exception error) { first = error; }
        finally { if (listener is not null) editor.PropertyChanging -= listener; await FinishLanguageCustody(editor, operations, commands, expected, first); }
    }

    [AvaloniaFact]
    public async Task ActualLatestInitializationReceiptRootRemainsHeldUntilANewerOriginalInitializationReplacesIt()
    {
        var service = Service(); var editor = Editor(service);
        var operations = new List<LanguageViewModel.LanguageSaveOperation>(); var commands = new List<Task>();
        Exception? first = null;
        using var cancellation = TestContext.Current.CancellationToken.Register(editor.SaveCommand.Cancel);
        try
        {
            editor.UiLanguage = "fr";
            var firstSave = editor.SaveCommand.ExecuteAsync(null); commands.Add(firstSave); operations.Add(editor.LastFormSave!); await firstSave;
            var original = operations[0];
            var actualInitial = service.InitializeAsync(TestContext.Current.CancellationToken); commands.Add(actualInitial); await actualInitial;
            var firstInitial = service.LastInitialization!;
            Assert.Same(original.Receipt, firstInitial.PreferenceCommit); Assert.Same(actualInitial, firstInitial.ServiceTask);
            for (var index = 0; index < 4; index++)
            {
                editor.UiLanguage = index % 2 == 0 ? "de" : "fr";
                var actual = editor.SaveCommand.ExecuteAsync(null); commands.Add(actual); operations.Add(editor.LastFormSave!); await actual;
                Assert.False(original.Frame!.IsExplicitlyRetired); Assert.Null(original.RetirementReceipt);
                Assert.Same(original.Receipt, firstInitial.PreferenceCommit);
            }
            Assert.Equal(3, editor.FormRecovery.ChargedCustodyFrames); // Actual initialization root plus latest two save owners.
            var newerInitial = service.InitializeAsync(TestContext.Current.CancellationToken); commands.Add(newerInitial); await newerInitial;
            Assert.NotSame(firstInitial, service.LastInitialization);
            Assert.Same(operations[^1].Receipt, service.LastInitialization!.PreferenceCommit);
            var next = editor.SaveCommand.ExecuteAsync(null); commands.Add(next); operations.Add(editor.LastFormSave!); await next;
            Assert.True(original.Frame!.IsExplicitlyRetired); Assert.NotNull(original.RetirementReceipt);
            Assert.Equal(2, editor.FormRecovery.ChargedCustodyFrames);
        }
        catch (Exception error) { first = error; }
        finally { await FinishLanguageCustody(editor, operations, commands, [], first); }
    }

    [AvaloniaFact]
    public async Task UnboundLegacyPreferenceReceiptNeverBecomesAnInventedLanguageAcknowledgementOrDroppedPredecessor()
    {
        var service = Service();
        var legacyTask = service.SaveAsync(new LocalePreferences(UiLanguage: "fr"), TestContext.Current.CancellationToken);
        await legacyTask; var legacy = service.LastSave!;
        Assert.Null(legacy.OriginalLanguageWrite); Assert.Null(legacy.CommandTask);
        var editor = Editor(service);
        var operations = new List<LanguageViewModel.LanguageSaveOperation>(); var commands = new List<Task> { legacyTask };
        Exception? first = null;
        using var cancellation = TestContext.Current.CancellationToken.Register(editor.SaveCommand.Cancel);
        try
        {
            for (var index = 0; index < 16; index++)
            {
                editor.UiLanguage = index % 2 == 0 ? "de" : "fr";
                var actual = editor.SaveCommand.ExecuteAsync(null); commands.Add(actual); operations.Add(editor.LastFormSave!); await actual;
                Assert.False(operations[0].Frame!.IsExplicitlyRetired);
            }
            Assert.Same(legacy, operations[0].Receipt!.Previous);
            var last = editor.LastFormSave; var lastReceipt = service.LastSave;
            var refused = editor.SaveCommand.ExecuteAsync(null); commands.Add(refused); await refused;
            Assert.Equal(16, editor.FormRecovery.ChargedCustodyFrames);
            Assert.Same(last, editor.LastFormSave); Assert.Same(lastReceipt, service.LastSave);
            Assert.Same(legacy, operations[0].Receipt!.Previous);
            Assert.All(operations, original => Assert.Null(original.RetirementReceipt));
            Assert.Equal(AppText.Get("ui.local.profile.save.custody.full"), editor.Message);
            Assert.Same(legacyTask, legacy.ServiceTask); Assert.True(legacy.ApplicationCompleted);
        }
        catch (Exception error) { first = error; }
        finally { await FinishLanguageCustody(editor, operations, commands, [], first); }
    }

    private static async Task FinishLanguageCustody(LanguageViewModel editor,
        IEnumerable<LanguageViewModel.LanguageSaveOperation> operations, IEnumerable<Task> commands,
        IReadOnlyCollection<Exception> expected, Exception? first)
    {
        var failures = new PresentationCleanup(first); var joined = new HashSet<Task>(ReferenceEqualityComparer.Instance);
        async Task Join(Task? actual)
        {
            if (actual is null || !joined.Add(actual)) return;
            try { await actual; }
            catch (Exception error)
            {
                if (!ReferenceEquals(error, first) && !expected.Any(known => ReferenceEquals(known, error)))
                    failures.Attempt(() => ExceptionDispatchInfo.Capture(error).Throw());
            }
        }
        foreach (var command in commands) await Join(command);
        foreach (var original in operations)
        {
            await Join(original.ActualCommandTask); await Join(original.OriginalServiceTask);
            await Join(original.Receipt?.WriteTask); await Join(original.Receipt?.PreferenceReadTask);
            await Join(original.Receipt?.PreferenceRead?.BodyTask); await Join(original.Receipt?.PreferenceRead?.CloseTask);
        }
        await Join(editor.BeginStop(failures)); failures.ThrowIfFailed();
    }
}
