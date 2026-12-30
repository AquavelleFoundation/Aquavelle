// SPDX-License-Identifier: MPL-2.0
using Avalonia.Headless.XUnit;
using System.ComponentModel;
using System.Net;
using System.Text.Json;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Assistant;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Localization;
using Innvt.Framework.Abstractions.Recovery;

namespace Aquavelle.UI.Tests.Features.Connected;

// Maintained original-command/HTTP/persistence seams; all cases are authored UNRUN.
// Source assertions establish no live model, external-effect or native/storage result.
public sealed partial class CloudSessionTests
{
    [AvaloniaFact]
    public async Task AssistantSixteenUnknownOriginalsRefuseNewCaptureButKeepCurrentTextEditable()
    {
        var clock = new Clock(); var gateway = new Gateway { LoseCreationResponse = true };
        using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        AssistantMemoryProvider(editor); editor.PersistRecoveryAsync = _ => Task.CompletedTask;
        for (var index = 0; index < 16; index++)
        {
            editor.Prompt = "uncertain " + index; await editor.RunAssistantCommand.ExecuteAsync(null);
            var actual = editor.LastRunSubmission!;
            Assert.True(actual.CreationAttempted); Assert.False(actual.SendReturnObserved);
            Assert.IsType<HttpRequestException>(actual.FirstFailure); Assert.True(editor.NeedsRecovery);
            await editor.StartSeparateRequestCommand.ExecuteAsync(null); // A new request, never ACK of the old effect.
        }
        var last = editor.LastAssistantSubmission; var count = editor.FormRecovery.ChargedCustodyFrames;
        editor.Prompt = "current text before capacity"; await editor.RunAssistantCommand.ExecuteAsync(null);
        Assert.Equal(16, count); Assert.Equal(16, gateway.RunRequests); Assert.Equal(16, editor.AssistantCustody.Count);
        Assert.Same(last, editor.LastAssistantSubmission); Assert.Equal(AppText.Get("ui.assistant.custody.full"), editor.Status);
        editor.Prompt = "newer editable text"; Assert.Equal("newer editable text", editor.Prompt);
        Assert.True(AssistantInputStamp(editor).InputVersion > 1);
        Assert.Equal("newer editable text", editor.CaptureDraft()["Prompt"]!.GetValue<string>());
        Assert.Equal(16, editor.AssistantRetentionScope.ChargedCustodyFrames);
        Assert.All(editor.AssistantCustody, work => { Assert.Null(work.RetirementReceipt); Assert.False(work.Frame!.IsExplicitlyRetired); });
    }

    [AvaloniaFact]
    public async Task AssistantCleanRunRetiresExactOriginalOnlyAfterItsFullAndRequiredReturns()
    {
        var clock = new Clock(); var gateway = new Gateway();
        using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        AssistantMemoryProvider(editor); AssistantMemoryCompletion(gateway); editor.PersistRecoveryAsync = _ => Task.CompletedTask;
        editor.Prompt = "first question"; var firstTask = editor.RunAssistantCommand.ExecuteAsync(null); await firstTask;
        var first = editor.LastRunSubmission!;
        Assert.Same(firstTask, first.ActualFullTask); Assert.Same(firstTask, first.OriginalProducerTask);
        Assert.True(first.TerminalObserved); Assert.Equal("completed", first.TerminalReceipt!.Status);
        Assert.Same(first.TerminalReceipt, first.OutcomeAcknowledgement); Assert.Equal(2, first.OriginalPersistenceTasks.Count);
        Assert.False(first.Frame!.IsExplicitlyRetired); // Its own running reporter never certifies the full return.
        editor.Prompt = "second question"; await editor.RunAssistantCommand.ExecuteAsync(null);
        Assert.NotNull(first.RetirementReceipt); Assert.True(first.Frame.IsExplicitlyRetired);
        Assert.Throws<InvalidOperationException>(() => first.Frame.Captured);
        var current = Assert.Single(editor.AssistantCustody); Assert.NotSame(first, current); Assert.Null(current.Previous);
        Assert.Equal(1, editor.FormRecovery.ChargedCustodyFrames);
        Assert.Equal(1, editor.AssistantRetentionScope.AcknowledgedHistoryCount);
        var reader = new object();
        Assert.True(editor.FormRecovery.TryBorrowCurrentSnapshot(editor, reader, out var borrow));
        Assert.Equal("first question", Assert.Single(borrow!.Snapshot.ImmutablePayload.Submissions).ImmutableInput.Prompt);
        Assert.True(editor.FormRecovery.TryReturnSnapshotBorrow(borrow, editor, reader)); // One ACK, no unresolved-history projection.
        Assert.Equal("second question", editor.Prompt); Assert.Equal(2, gateway.RunRequests);
    }

    [AvaloniaTheory]
    [InlineData("unknown")]
    [InlineData("ended")]
    public async Task AssistantUnknownOrMissingTerminalNeverBecomesAcknowledgedBySeparateRequest(string receipt)
    {
        var clock = new Clock(); var gateway = new Gateway();
        using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        AssistantMemoryProvider(editor); editor.PersistRecoveryAsync = _ => Task.CompletedTask;
        if (receipt == "unknown") AssistantMemoryCompletion(gateway, "unknown");
        editor.Prompt = "old possible work"; await editor.RunAssistantCommand.ExecuteAsync(null);
        var original = editor.LastRunSubmission!; Assert.True(original.SendReturnObserved); Assert.Null(original.OutcomeAcknowledgement);
        await editor.StartSeparateRequestCommand.ExecuteAsync(null); AssistantMemoryCompletion(gateway);
        editor.Prompt = "separate question"; await editor.RunAssistantCommand.ExecuteAsync(null);
        Assert.Null(original.RetirementReceipt); Assert.False(original.Frame!.IsExplicitlyRetired);
        Assert.Equal(2, editor.FormRecovery.ChargedCustodyFrames); Assert.Same(original, editor.LastRunSubmission!.Previous);
    }

    [AvaloniaFact]
    public async Task AssistantHeldOriginalPersistenceCannotRetireThroughBusyTransferOrNewerCapture()
    {
        var clock = new Clock(); var gateway = new Gateway();
        using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        AssistantMemoryProvider(editor); AssistantMemoryCompletion(gateway); editor.Prompt = "held original";
        var entered = PresentationSignal(); var release = PresentationSignal();
        editor.PersistRecoveryAsync = _ => { entered.TrySetResult(); return release.Task; };
        var full = editor.RunAssistantCommand.ExecuteAsync(null);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var original = editor.LastRunSubmission!; Assert.Same(release.Task, original.CurrentPersistenceTask);
            editor.IsBusy = false; editor.Prompt = "later question"; await editor.RunAssistantCommand.ExecuteAsync(null);
            Assert.False(full.IsCompleted); Assert.Null(original.RetirementReceipt); Assert.False(original.Frame!.IsExplicitlyRetired);
            Assert.Same(full, original.ActualFullTask); Assert.Same(release.Task, original.OriginalPersistenceTasks[0]);
            Assert.Equal(2, editor.FormRecovery.ChargedCustodyFrames); Assert.Equal("later question", editor.Prompt);
        }
        finally { release.TrySetResult(); await full; }
    }

    [AvaloniaFact]
    public async Task AssistantAcceptedTerminalWithPublicationFailureStaysChargedAlongsideItsExactFirst()
    {
        var clock = new Clock(); var gateway = new Gateway();
        using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        AssistantMemoryProvider(editor); AssistantMemoryCompletion(gateway); editor.PersistRecoveryAsync = _ => Task.CompletedTask;
        editor.Prompt = "original question"; var failure = new IOException("actual terminal observer"); var once = false;
        PropertyChangedEventHandler listener = (_, args) =>
        { if (!once && args.PropertyName == nameof(editor.NeedsRecovery) && !editor.NeedsRecovery) { once = true; throw failure; } };
        editor.PropertyChanged += listener;
        try { await editor.RunAssistantCommand.ExecuteAsync(null); }
        finally { editor.PropertyChanged -= listener; }
        var original = editor.LastRunSubmission!; Assert.True(once); Assert.Same(failure, original.FirstFailure);
        Assert.NotNull(original.TerminalReceipt); Assert.True(original.SendReturnObserved);
        editor.Prompt = "newer question"; await editor.RunAssistantCommand.ExecuteAsync(null);
        Assert.Null(original.RetirementReceipt); Assert.False(original.Frame!.IsExplicitlyRetired);
        Assert.Contains(failure, original.Failures); Assert.Equal(2, editor.FormRecovery.ChargedCustodyFrames);
    }

    [AvaloniaFact]
    public async Task AssistantReadUsesSameLogicalRunFenceAfterKnownGraphRetiresWithoutRebindingItsRequest()
    {
        var clock = new Clock(); var gateway = new Gateway();
        using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        session.Account = session.Account! with { FamilyPolicy = session.Policy with { CanControlEquipment = true } };
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        AssistantMemoryProvider(editor); AssistantMemoryCompletion(gateway); editor.PersistRecoveryAsync = _ => Task.CompletedTask;
        editor.Prompt = "completed question"; await editor.RunAssistantCommand.ExecuteAsync(null); var completed = editor.LastRunSubmission!;
        editor.Conversation = new(Guid.NewGuid(), "chosen conversation", clock.GetUtcNow(), null);
        var history = new AssistantRunHistoryDto(Guid.NewGuid(), "original-provider", "history", "en", "completed", clock.GetUtcNow(), clock.GetUtcNow(), []);
        var entered = PresentationSignal(); var release = PresentationSignal();
        gateway.Route = (request, _) => request.RequestUri!.AbsolutePath.EndsWith("/history", StringComparison.Ordinal) ? History() :
            request.RequestUri.AbsolutePath == "/api/v1/app-services/integrations" ? Task.FromResult(PresentationJson(
                new ConnectorInstance(Guid.NewGuid(), session.CurrentProfile!.Id, "home-assistant", "known connector", "active", []), PlatformJsonContext.Default.ConnectorInstance)) : null;
        async Task<HttpResponseMessage> History()
        { entered.TrySetResult(); await release.Task; return PresentationJson(new Page<AssistantRunHistoryDto>([history], null, 1), PlatformJsonContext.Default.AssistantRunHistoryPage); }
        var originalRead = editor.LoadConversationCommand.ExecuteAsync(null);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); var read = editor.LastReadOperation!;
            Assert.Same(completed.RunIdentity, read.RunSubmissionIdentity); Assert.Same(originalRead, read.ActualFullTask);
            editor.IsBusy = false; editor.IntegrationName = "known connector"; editor.AllowedEntities = "switch.one";
            await editor.CreateIntegrationCommand.ExecuteAsync(null);
            Assert.True(completed.Frame!.IsExplicitlyRetired); Assert.Null(editor.LastRunSubmission);
            Assert.Same(completed.RunIdentity, read.RunSubmissionIdentity); Assert.Same(originalRead, read.ActualFullTask);
            release.TrySetResult(); await originalRead;
            Assert.Equal(history.Id, Assert.Single(editor.History).Id); Assert.Null(read.BodyFailure);
        }
        finally { release.TrySetResult(); await originalRead; }
    }

    [AvaloniaFact]
    public async Task AssistantCleanIntegrationsDoNotAccumulatePreviousGraphsOrMoreThanOneAcknowledgedHistory()
    {
        var clock = new Clock(); var gateway = new Gateway();
        using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        session.Account = session.Account! with { FamilyPolicy = session.Policy with { CanControlEquipment = true } };
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        gateway.Route = (request, _) => request.RequestUri!.AbsolutePath == "/api/v1/app-services/integrations" ? Task.FromResult(PresentationJson(
            new ConnectorInstance(Guid.NewGuid(), session.CurrentProfile!.Id, "home-assistant", "actual", "active", []), PlatformJsonContext.Default.ConnectorInstance)) : null;
        ConnectedAssistantViewModel.AssistantSubmission? previous = null;
        for (var index = 0; index < 24; index++)
        {
            editor.IntegrationName = "explicit " + index; editor.AllowedEntities = "switch.one";
            await editor.CreateIntegrationCommand.ExecuteAsync(null);
            if (previous is not null) { Assert.True(previous.Frame!.IsExplicitlyRetired); Assert.NotNull(previous.RetirementReceipt); }
            previous = Assert.Single(editor.AssistantCustody); Assert.Same(previous, editor.LastAssistantSubmission);
            Assert.Null(previous.Previous); Assert.Equal(1, editor.FormRecovery.ChargedCustodyFrames);
            Assert.InRange(editor.AssistantRetentionScope.AcknowledgedHistoryCount, 0, 1);
            Assert.True(previous.InputReadReturned); Assert.Null(previous.InputReadBorrow);
        }
        var historyReader = new object();
        Assert.True(editor.FormRecovery.TryBorrowCurrentSnapshot(editor, historyReader, out var historyBorrow));
        Assert.Equal("explicit 22", Assert.Single(historyBorrow!.Snapshot.ImmutablePayload.Submissions).ImmutableInput.IntegrationName);
        Assert.True(editor.FormRecovery.TryReturnSnapshotBorrow(historyBorrow, editor, historyReader));
        Assert.Equal(1, editor.AssistantRetentionScope.ChargedCustodyFrames);
    }
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AssistantCapacityNoticeCannotOverwriteNewerStatusOrStatusA_B_A(bool returnToA)
    {
        var clock = new Clock(); var gateway = new Gateway { LoseCreationResponse = true };
        using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        AssistantMemoryProvider(editor); editor.PersistRecoveryAsync = _ => Task.CompletedTask;
        for (var index = 0; index < 16; index++)
        {
            editor.Prompt = "unresolved " + index; await editor.RunAssistantCommand.ExecuteAsync(null);
            await editor.StartSeparateRequestCommand.ExecuteAsync(null);
        }
        editor.Prompt = "current bounded raw"; var raw = editor.Prompt; var last = editor.LastAssistantSubmission;
        const string before = "feedback before refused capture"; const string newer = "newer feedback from original callback";
        editor.Status = before; var changed = false;
        PropertyChangingEventHandler callback = (_, args) =>
        {
            if (changed || args.PropertyName != nameof(editor.Status)) return;
            changed = true; editor.Status = newer; if (returnToA) editor.Status = before;
        };
        editor.PropertyChanging += callback;
        try { await editor.RunAssistantCommand.ExecuteAsync(null); }
        finally { editor.PropertyChanging -= callback; }
        Assert.True(changed); Assert.Equal(returnToA ? before : newer, editor.Status);
        Assert.Equal(raw, editor.Prompt); Assert.Equal(raw, editor.CaptureDraft()["Prompt"]!.GetValue<string>());
        Assert.NotNull(AssistantInputStamp(editor));
        Assert.Same(last, editor.LastAssistantSubmission); Assert.Equal(16, editor.FormRecovery.ChargedCustodyFrames);
        Assert.Equal(16, gateway.RunRequests); Assert.Equal(16, editor.AssistantCustody.Count);
    }


    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AssistantRejectedRawMetadataRetainsFundedReceiverAndOriginalGatedFaultTask(bool missingLanguages)
    {
        var clock = new Clock(); var gateway = new Gateway();
        using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        AssistantMemoryProvider(editor); editor.Prompt = "current question"; editor.PersistRecoveryAsync = _ => Task.CompletedTask;
        editor.Provider = editor.Provider! with { Languages = missingLanguages ? null! :
            Enumerable.Repeat("en", Aquavelle.UI.Recovery.ConnectedAssistantRawForm.MaximumCollectionItems + 1).ToArray() };
        Task? original = null; Exception? synchronous = null;
        try { original = editor.RunAssistantCommand.ExecuteAsync(null); }
        catch (Exception error) { synchronous = error; }
        Assert.Null(synchronous); Assert.NotNull(original);
        var actualFailure = await Assert.ThrowsAnyAsync<Exception>(() => original!);
        var work = Assert.Single(editor.AssistantCustody);
        Assert.Same(original, work.ActualFullTask); Assert.Same(original, work.OriginalProducerTask);
        Assert.Same(actualFailure, work.CaptureFailure); Assert.Same(actualFailure, work.FirstFailure);
        Assert.Same(editor, work.FirstFailureReceiver); Assert.Same(work, editor.LastRunSubmission);
        Assert.NotNull(work.CaptureAdmission); Assert.Null(work.Frame); Assert.Null(work.InputReadBorrow);
        Assert.False(work.InputReadReturned); Assert.Null(work.ParsedRunInput);
        Assert.Null(work.OriginalRequestTask); Assert.Null(work.OriginalSendTask); Assert.Empty(work.OriginalPersistenceTasks);
        Assert.Equal(1, editor.FormRecovery.ChargedCustodyFrames); Assert.Equal(0, editor.AssistantRetentionScope.AcknowledgedHistoryCount);
        Assert.Equal(0, gateway.RunRequests); Assert.Equal("current question", editor.Prompt);
        if (missingLanguages) Assert.IsType<NullReferenceException>(actualFailure);
        else Assert.IsType<ArgumentException>(actualFailure);
        Assert.False(editor.IsBusy); Assert.Null(work.RetirementReceipt);
    }
    // R1060 owned-mode additions; maintained managed seams only, UNCOMPILED / UNRUN.
    [AvaloniaFact]
    public async Task AssistantOwnedReaderReturnsBeforePersistenceAndLegacySnapshotRoutesRefuse()
    {
        var clock = new Clock(); var gateway = new Gateway();
        using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        AssistantMemoryProvider(editor); editor.Prompt = "original raw input"; AssistantMemoryCompletion(gateway);
        var entered = PresentationSignal(); var release = PresentationSignal(); var calls = 0;
        editor.PersistRecoveryAsync = _ =>
        {
            var original = editor.LastRunSubmission!;
            Assert.True(original.InputReadReturned); Assert.Null(original.InputReadBorrow);
            Assert.Equal("original raw input", original.ParsedRunInput!.Prompt);
            Assert.Throws<InvalidOperationException>(() => editor.FormRecovery.Current);
            Assert.Throws<InvalidOperationException>(() => original.Frame!.Captured);
            if (++calls == 1) { entered.TrySetResult(); return release.Task; }
            return Task.CompletedTask;
        };
        var full = editor.RunAssistantCommand.ExecuteAsync(null);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var original = editor.LastRunSubmission!;
            Assert.Same(full, original.ActualFullTask); Assert.False(full.IsCompleted);
            editor.Prompt = "later raw input";
            Assert.Equal("original raw input", original.ParsedRunInput!.Prompt);
            Assert.Equal("later raw input", editor.CaptureDraft()["Prompt"]!.GetValue<string>());
            Assert.Equal(1, editor.AssistantRetentionScope.ChargedCustodyFrames);
        }
        finally { release.TrySetResult(); await full; }
        Assert.Equal(1, gateway.RunRequests); Assert.Equal(2, calls);
    }

    [AvaloniaFact]
    public async Task AssistantOriginalReaderCopyFailureStaysBorrowedWithoutInventingSendOrFinalUse()
    {
        var clock = new Clock(); var gateway = new Gateway();
        using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        session.Account = session.Account! with { FamilyPolicy = session.Policy with { CanControlEquipment = true } };
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        editor.IntegrationName = "kept integration"; editor.AllowedEntities = null!;
        await editor.CreateIntegrationCommand.ExecuteAsync(null);
        var original = Assert.Single(editor.AssistantCustody);
        Assert.IsType<NullReferenceException>(original.InputReadFailure);
        Assert.Same(original.InputReadFailure, original.FirstFailure);
        Assert.NotNull(original.InputReadBorrow); Assert.False(original.InputReadReturned);
        Assert.Same(original.InputReadFailure, original.InputReadBorrow!.FirstFailure);
        Assert.Null(original.ParsedIntegrationInput); Assert.Null(original.OriginalSendTask);
        Assert.Null(original.RetirementReceipt); Assert.False(original.Frame!.IsExplicitlyRetired);
        Assert.Equal(1, editor.AssistantRetentionScope.ChargedCustodyFrames);
        Assert.Equal(0, editor.AssistantRetentionScope.AcknowledgedHistoryCount);
        editor.AllowedEntities = "switch.later";
        AssertAssistantCurrentRaw(editor, raw => Assert.Equal("switch.later", raw.AllowedEntities));
        var borrow = original.InputReadBorrow!; var failure = original.InputReadFailure!;
        Assert.False(editor.FormRecovery.TryReturnSnapshotBorrow(borrow, editor, new object(), failure,
            [new FormRecoveryFailure(original, failure)]));
        Assert.False(editor.FormRecovery.TryReturnSnapshotBorrow(borrow, editor, original, new NullReferenceException(),
            [new FormRecoveryFailure(original, failure)]));
        Assert.False(editor.FormRecovery.TryReturnSnapshotBorrow(borrow, editor, original, failure, []));
        Assert.False(editor.FormRecovery.TryReturnSnapshotBorrow(borrow, editor, original, failure,
            [new FormRecoveryFailure(editor, failure)]));
        Assert.Same(borrow, original.InputReadBorrow); Assert.Null(original.LocalReaderFailureAcknowledgement);
        await editor.RunAssistantCommand.ExecuteAsync(null); // Original outside-full owner performs its explicit known-reader disposition.
        Assert.True(original.Frame.IsExplicitlyRetired); Assert.True(original.InputReadKnownFailedReturned);
        Assert.False(original.InputReadReturned); Assert.Null(original.InputReadBorrow);
        Assert.Same(failure, original.LocalReaderFailureAcknowledgement); Assert.Same(failure, original.FirstFailure);
        Assert.True(original.OriginalBodyTask!.IsFaulted); Assert.NotNull(original.LocalFailureAcknowledgement);
        Assert.Same(original.LocalRequestReturn, original.LocalFailureAcknowledgement);
        Assert.Equal(0, gateway.RunRequests); Assert.Equal("switch.later", editor.AllowedEntities);
    }
    // R1197 real local Run-body returns and original full/optional admission seams; UNCOMPILED / UNRUN.
    [AvaloniaFact]
    public async Task RepeatedLocalRunValidationReturnsUseOneHistoryEntryWithoutSendOrPersistence()
    {
        var clock = new Clock(); var gateway = new Gateway();
        using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        AssistantMemoryProvider(editor); var persistenceCalls = 0;
        editor.PersistRecoveryAsync = _ => { persistenceCalls++; return Task.CompletedTask; };
        var originals = new List<ConnectedAssistantViewModel.AssistantSubmission>();
        for (var index = 0; index < 40; index++)
        {
            editor.Prompt = index % 2 == 0 ? "" : "   ";
            var full = editor.RunAssistantCommand.ExecuteAsync(null); await full;
            var actual = editor.LastRunSubmission!; originals.Add(actual);
            Assert.Same(full, actual.ActualFullTask); Assert.True(actual.InputReadReturned); Assert.Null(actual.InputReadBorrow);
            Assert.NotNull(actual.LocalValidationBodyReturn); Assert.Same(actual.RunIdentity, actual.LocalValidationBodyReturn!.RunIdentity);
            var request = Assert.IsAssignableFrom<Task<ConnectedAssistantViewModel.IAssistantLocalRequestOutcome?>>(actual.OriginalRequestTask);
            var body = Assert.IsAssignableFrom<Task<ConnectedAssistantViewModel.AssistantLocalValidationVerdict?>>(actual.OriginalBodyTask);
            Assert.Same(actual.LocalValidationBodyReturn, await request); Assert.Same(actual.LocalValidationBodyReturn, await body);
            Assert.Null(actual.OriginalSendTask); Assert.Empty(actual.OriginalPersistenceTasks); Assert.Equal(0, actual.PersistenceCallsEntered);
            if (index > 0)
            {
                var previous = originals[index - 1]; Assert.True(previous.Frame!.IsExplicitlyRetired);
                Assert.NotNull(previous.RetirementReceipt); Assert.Same(previous.LocalValidationBodyReturn, previous.LocalValidationAcknowledgement);
                Assert.NotNull(previous.LocalOptionalClosure); Assert.All(previous.LocalNonEntryWitnesses, witness => Assert.NotNull(witness));
            }
            Assert.Equal(1, editor.FormRecovery.ChargedCustodyFrames);
            Assert.Equal(index == 0 ? 0 : 1, editor.AssistantRetentionScope.AcknowledgedHistoryCount);
            Assert.Null(editor.FormBookkeepingFailure);
        }
        Assert.Equal(0, gateway.RunRequests); Assert.Equal(0, persistenceCalls);
        var reader = new object(); Assert.True(editor.FormRecovery.TryBorrowCurrentSnapshot(editor, reader, out var borrow));
        Assert.Equal("", Assert.Single(borrow!.Snapshot.ImmutablePayload.Submissions).ImmutableInput.Prompt);
        Assert.True(editor.FormRecovery.TryReturnSnapshotBorrow(borrow, editor, reader));
        Assert.Equal("   ", editor.Prompt); Assert.False(originals[^1].Frame!.IsExplicitlyRetired);
    }

    [AvaloniaFact]
    public async Task LocalValidationNoticeEditsKeepNewDraftWhileOnlyTheSubmittedLocalVerdictRetires()
    {
        var clock = new Clock(); var gateway = new Gateway();
        using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        AssistantMemoryProvider(editor); editor.Prompt = ""; var changed = false;
        PropertyChangingEventHandler listener = (_, change) =>
        {
            if (changed || change.PropertyName != nameof(editor.Status)) return;
            changed = true; editor.Prompt = "newer editable draft";
        };
        editor.PropertyChanging += listener;
        try { await editor.RunAssistantCommand.ExecuteAsync(null); }
        finally { editor.PropertyChanging -= listener; }
        var original = editor.LastRunSubmission!; Assert.True(changed); Assert.NotNull(original.LocalValidationBodyReturn);
        AssertAssistantCapturedRaw(editor, original, raw => Assert.Equal("", raw.Prompt));
        Assert.Equal("newer editable draft", editor.CaptureDraft()["Prompt"]!.GetValue<string>());
        editor.Provider = null; // Another real local validation; no send needed merely to retire the first.
        await editor.RunAssistantCommand.ExecuteAsync(null);
        Assert.True(original.Frame!.IsExplicitlyRetired); Assert.Same(original.LocalValidationBodyReturn, original.LocalValidationAcknowledgement);
        Assert.Equal("newer editable draft", editor.Prompt); Assert.Equal(0, gateway.RunRequests);
        Assert.Equal(1, editor.FormRecovery.ChargedCustodyFrames);
    }

    [AvaloniaFact]
    public async Task LocalAndSentRunReturnsKeepSeparateActualOutcomesWithoutConflictingActionReports()
    {
        var clock = new Clock(); var gateway = new Gateway();
        using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        AssistantMemoryProvider(editor); AssistantMemoryCompletion(gateway); var persistenceCalls = 0;
        editor.PersistRecoveryAsync = _ => { persistenceCalls++; return Task.CompletedTask; };
        editor.Prompt = "first real request"; await editor.RunAssistantCommand.ExecuteAsync(null); var sent = editor.LastRunSubmission!;
        var originalDto = sent.ActualReturnedDto; Assert.IsType<AssistantRunDto>(originalDto);
        Assert.Null(sent.LocalValidationBodyReturn); Assert.NotNull(sent.OutcomeAcknowledgement);
        editor.Prompt = ""; await editor.RunAssistantCommand.ExecuteAsync(null); var local = editor.LastRunSubmission!;
        Assert.True(sent.Frame!.IsExplicitlyRetired); Assert.Same(originalDto, sent.ActualReturnedDto);
        Assert.Null(sent.LocalValidationAcknowledgement); Assert.NotNull(local.LocalValidationBodyReturn);
        Assert.Null(local.ActualReturnedDto); Assert.False(local.SendReturnObserved);
        editor.Prompt = "second real request"; await editor.RunAssistantCommand.ExecuteAsync(null); var next = editor.LastRunSubmission!;
        Assert.True(local.Frame!.IsExplicitlyRetired); Assert.Same(local.LocalValidationBodyReturn, local.LocalValidationAcknowledgement);
        Assert.Null(local.OutcomeAcknowledgement); Assert.Null(next.LocalValidationBodyReturn);
        Assert.IsType<AssistantRunDto>(next.ActualReturnedDto); Assert.NotNull(next.OutcomeAcknowledgement);
        Assert.Equal(2, gateway.RunRequests); Assert.Equal(4, persistenceCalls); Assert.Null(editor.FormBookkeepingFailure);
        Assert.Equal(1, editor.FormRecovery.ChargedCustodyFrames);
    }

    [AvaloniaFact]
    public async Task RecoveryRequiredLocalVerdictDoesNotAcknowledgeOrRetireTheOlderUnknownRun()
    {
        var clock = new Clock(); var gateway = new Gateway();
        using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        AssistantMemoryProvider(editor); AssistantMemoryCompletion(gateway, "unknown"); editor.PersistRecoveryAsync = _ => Task.CompletedTask;
        editor.Prompt = "original unknown request"; await editor.RunAssistantCommand.ExecuteAsync(null); var unknown = editor.LastRunSubmission!;
        var oldRun = editor.CaptureDraft()["run"]!.GetValue<string>(); Assert.True(editor.NeedsRecovery); Assert.Null(unknown.OutcomeAcknowledgement);
        editor.Prompt = "newer editable draft"; await editor.RunAssistantCommand.ExecuteAsync(null); var local = editor.LastRunSubmission!;
        Assert.Equal("ui.assistant.recovery.required", local.LocalValidationBodyReturn!.RefusalKey);
        await editor.RunAssistantCommand.ExecuteAsync(null);
        Assert.True(local.Frame!.IsExplicitlyRetired); Assert.Same(local.LocalValidationBodyReturn, local.LocalValidationAcknowledgement);
        Assert.False(unknown.Frame!.IsExplicitlyRetired); Assert.Null(unknown.RetirementReceipt); Assert.Null(unknown.OutcomeAcknowledgement);
        Assert.Null(unknown.LocalValidationAcknowledgement); Assert.True(editor.NeedsRecovery); Assert.Equal(oldRun, editor.CaptureDraft()["run"]!.GetValue<string>());
        Assert.Equal("newer editable draft", editor.Prompt); Assert.Equal(1, gateway.RunRequests);
        Assert.Equal(2, editor.FormRecovery.ChargedCustodyFrames);
    }

    [AvaloniaFact]
    public async Task LocalValidationObserverFailureCannotBecomeARealReturnedVerdictOrAcknowledgement()
    {
        var clock = new Clock(); var gateway = new Gateway();
        using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        AssistantMemoryProvider(editor); editor.Prompt = "";
        var original = new IOException("Original validation-status listener failed"); var fired = false;
        PropertyChangedEventHandler listener = (_, change) =>
        { if (!fired && change.PropertyName == nameof(editor.Status)) { fired = true; throw original; } };
        editor.PropertyChanged += listener;
        try { await editor.RunAssistantCommand.ExecuteAsync(null); }
        finally { editor.PropertyChanged -= listener; }
        var held = editor.LastRunSubmission!; Assert.True(fired); Assert.True(held.InputReadReturned);
        Assert.Same(original, held.FirstFailure); Assert.True(held.OriginalBodyTask!.IsFaulted);
        Assert.Null(held.LocalValidationBodyReturn); Assert.Null(held.LocalValidationAcknowledgement);
        await editor.RunAssistantCommand.ExecuteAsync(null);
        Assert.False(held.Frame!.IsExplicitlyRetired); Assert.Null(held.RetirementReceipt);
        Assert.Equal(2, editor.FormRecovery.ChargedCustodyFrames); Assert.Equal(0, gateway.RunRequests);
    }

    [AvaloniaTheory]
    [InlineData(2)] [InlineData(3)] [InlineData(4)]
    public async Task EnteredOptionalOriginalSlotWithoutItsReturnedTaskCannotBeWitnessedAsNonEntry(int slot)
    {
        var clock = new Clock(); var gateway = new Gateway();
        using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        AssistantMemoryProvider(editor); editor.Prompt = ""; var entered = false;
        PropertyChangingEventHandler listener = (_, change) =>
        {
            if (entered || change.PropertyName != nameof(editor.Status)) return; entered = true;
            // Deliberate actual declared-call entry with an unreceived return. No Task or outcome is fabricated.
            editor.FormRecovery.BeginRequiredReturn(editor.LastRunSubmission!.RequiredReturns!, slot);
        };
        editor.PropertyChanging += listener;
        try { await editor.RunAssistantCommand.ExecuteAsync(null); }
        finally { editor.PropertyChanging -= listener; }
        var held = editor.LastRunSubmission!; Assert.True(entered); Assert.NotNull(held.LocalValidationBodyReturn);
        await editor.RunAssistantCommand.ExecuteAsync(null);
        Assert.False(held.Frame!.IsExplicitlyRetired); Assert.Null(held.RetirementReceipt);
        Assert.Null(held.LocalOptionalClosure); Assert.All(held.LocalNonEntryWitnesses, witness => Assert.Null(witness));
        Assert.Null(held.LocalValidationAcknowledgement); Assert.Equal(2, editor.FormRecovery.ChargedCustodyFrames);
        Assert.Null(held.OriginalSendTask); Assert.Empty(held.OriginalPersistenceTasks); Assert.Equal(0, gateway.RunRequests);
    }

    // R1216 actual original local outcomes; all definitions/scenarios UNCOMPILED / UNRUN.
    [AvaloniaTheory]
    [InlineData("client", false)] [InlineData("client", true)]
    [InlineData("authentication", false)] [InlineData("authentication", true)]
    [InlineData("context", false)] [InlineData("context", true)]
    public async Task RepeatedCurrentRequestPreflightsReturnTheirOwnActualOutcomeAndOneHistory(string kind, bool integration)
    {
        var clock = new Clock(); var gateway = new Gateway();
        using var session = new CloudSessionViewModel(new Authorization(clock), Path.Combine(_directory, "preflight-" + kind + integration + ".json"),
            uri => new HttpClient(gateway) { BaseAddress = uri }, clock)
        { Gateway = "https://gateway.example/", Issuer = "https://gateway.example", ClientId = "native", RedirectUri = "http://127.0.0.1:54123/oauth/callback" };
        if (kind != "client") await session.ConfigureCommand.ExecuteAsync(null);
        if (kind == "context")
        {
            EventHandler observer = (_, _) => throw new InvalidOperationException("Actual context publication refused");
            session.ContextChanged += observer;
            try { await session.SignOutCommand.ExecuteAsync(null); } catch (InvalidOperationException) { }
            finally { session.ContextChanged -= observer; }
            Assert.False(session.IsContextReady); Assert.False(session.IsChangingContext);
        }
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        ConnectedAssistantViewModel.AssistantSubmission? previous = null;
        for (var index = 0; index < 24; index++)
        {
            editor.Prompt = "editable " + index; editor.IntegrationName = "integration " + index;
            var full = integration ? editor.CreateIntegrationCommand.ExecuteAsync(null) : editor.RunAssistantCommand.ExecuteAsync(null);
            await full; var actual = editor.LastAssistantSubmission!;
            var verdict = Assert.IsType<ConnectedAssistantViewModel.AssistantLocalRefusalVerdict>(actual.LocalRequestReturn);
            Assert.Same(full, actual.ActualFullTask); Assert.Same(actual.RunIdentity, verdict.RunIdentity);
            Assert.Equal(integration, verdict.IsIntegration);
            Assert.Equal(kind == "client" ? ConnectedAssistantViewModel.AssistantLocalRefusalStage.Client : kind == "context"
                ? ConnectedAssistantViewModel.AssistantLocalRefusalStage.Context : ConnectedAssistantViewModel.AssistantLocalRefusalStage.Authentication, verdict.Stage);
            var request = Assert.IsAssignableFrom<Task<ConnectedAssistantViewModel.IAssistantLocalRequestOutcome?>>(actual.OriginalRequestTask);
            Assert.Same(verdict, await request); Assert.Null(actual.OriginalBodyTask); Assert.False(actual.InputReaderEntered);
            Assert.Null(actual.InputReadBorrow); Assert.Null(actual.OriginalSendTask); Assert.Empty(actual.OriginalPersistenceTasks);
            if (previous is not null)
            {
                Assert.True(previous.Frame!.IsExplicitlyRetired); Assert.Same(previous.LocalRequestReturn, previous.LocalRefusalAcknowledgement);
                Assert.NotNull(previous.LocalOptionalClosure); Assert.NotNull(previous.LocalNonEntryWitnesses[0]);
            }
            Assert.Equal(1, editor.FormRecovery.ChargedCustodyFrames); Assert.Null(editor.FormBookkeepingFailure); previous = actual;
        }
        Assert.Equal("editable 23", editor.Prompt); Assert.Equal(0, gateway.RunRequests);
        Assert.Equal(1, editor.AssistantRetentionScope.AcknowledgedHistoryCount);
        AssertAssistantCurrentRaw(editor, raw => Assert.Equal("editable 23", raw.Prompt));
    }

    [AvaloniaFact]
    public async Task CurrentBusyAdmissionRefusalCannotReleaseAnotherOriginalReadBusyOwner()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        gateway.Route = (request, _) => request.RequestUri!.AbsolutePath.EndsWith("/providers", StringComparison.Ordinal) ? response.Task : null;
        Task? read = null; var switched = false;
        PropertyChangingEventHandler listener = (_, args) =>
        {
            if (switched || args.PropertyName != nameof(editor.IsBusy)) return;
            switched = true; read = editor.RefreshAsync(); // Its real Busy owner replaces the original before the original entry returns.
        };
        editor.PropertyChanging += listener;
        try { await editor.RunAssistantCommand.ExecuteAsync(null); }
        finally { editor.PropertyChanging -= listener; }
        var refused = editor.LastRunSubmission!;
        Assert.Equal(ConnectedAssistantViewModel.AssistantLocalRefusalStage.BusyAdmission,
            Assert.IsType<ConnectedAssistantViewModel.AssistantLocalRefusalVerdict>(refused.LocalRequestReturn).Stage);
        Assert.Null(refused.OriginalBodyTask); Assert.True(editor.IsBusy); Assert.False(read!.IsCompleted);
        Assert.Null(refused.LocalRefusalAcknowledgement); Assert.False(refused.Frame!.IsExplicitlyRetired);
        response.SetResult(PresentationJson(Array.Empty<ProviderCapabilities>(), PlatformJsonContext.Default.ProviderCapabilitiesArray));
        await read; Assert.False(editor.IsBusy);
        await editor.RunAssistantCommand.ExecuteAsync(null);
        Assert.True(refused.Frame.IsExplicitlyRetired); Assert.Same(refused.LocalRequestReturn, refused.LocalRefusalAcknowledgement);
        Assert.Equal(0, gateway.RunRequests);
    }

    [AvaloniaFact]
    public async Task QueuedCurrentBusyNoBodyReturnKeepsTheOtherOriginalRunAndPersistenceTask()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        AssistantMemoryProvider(editor); AssistantMemoryCompletion(gateway); editor.Prompt = "actual request";
        var entered = PresentationSignal(); var release = PresentationSignal(); var calls = 0; Task? sibling = null;
        editor.PersistRecoveryAsync = async _ => { if (++calls == 1) { entered.TrySetResult(); await release.Task; } };
        PropertyChangingEventHandler listener = (_, args) =>
        { if (sibling is null && args.PropertyName == nameof(editor.IsBusy)) sibling = editor.CreateIntegrationCommand.ExecuteAsync(null); };
        editor.PropertyChanging += listener;
        var run = editor.RunAssistantCommand.ExecuteAsync(null);
        try { await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); await sibling!; }
        finally { editor.PropertyChanging -= listener; release.TrySetResult(); }
        var busy = editor.LastAssistantSubmission!; var originalRun = editor.LastRunSubmission!;
        Assert.NotSame(busy, originalRun); Assert.Same(sibling, busy.ActualFullTask);
        Assert.Equal(ConnectedAssistantViewModel.AssistantLocalRefusalStage.BusyBeforePublication,
            Assert.IsType<ConnectedAssistantViewModel.AssistantLocalRefusalVerdict>(busy.LocalRequestReturn).Stage);
        Assert.Null(busy.Publication); Assert.Null(busy.OriginalBodyTask); Assert.Null(busy.InputReadBorrow);
        Assert.Null(busy.LocalRefusalAcknowledgement); await run;
        await editor.CreateIntegrationCommand.ExecuteAsync(null);
        Assert.True(busy.Frame!.IsExplicitlyRetired); Assert.True(originalRun.Frame!.IsExplicitlyRetired);
        Assert.Equal(1, gateway.RunRequests); Assert.Equal(2, calls); Assert.False(editor.IsBusy);
    }

    [AvaloniaFact]
    public async Task EquipmentPolicyDenialReturnsItsRealTypedBodyBeforeAnyReaderOrSend()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        editor.AllowedEntities = null!; ConnectedAssistantViewModel.AssistantSubmission? previous = null;
        for (var index = 0; index < 40; index++)
        {
            editor.IntegrationName = "denied " + index; await editor.CreateIntegrationCommand.ExecuteAsync(null);
            var actual = editor.LastAssistantSubmission!;
            var body = Assert.IsAssignableFrom<Task<ConnectedAssistantViewModel.AssistantLocalRefusalVerdict?>>(actual.OriginalBodyTask);
            var request = Assert.IsAssignableFrom<Task<ConnectedAssistantViewModel.IAssistantLocalRequestOutcome?>>(actual.OriginalRequestTask);
            Assert.Same(await body, await request); Assert.Same(actual.LocalRefusalBodyReturn, actual.LocalRequestReturn);
            Assert.False(actual.InputReaderEntered); Assert.Null(actual.InputReadBorrow); Assert.Null(actual.InputReadFailure);
            Assert.Null(actual.OriginalSendTask); Assert.Empty(actual.OriginalPersistenceTasks);
            if (previous is not null) { Assert.True(previous.Frame!.IsExplicitlyRetired); Assert.Same(previous.LocalRequestReturn, previous.LocalRefusalAcknowledgement); }
            Assert.Equal(1, editor.FormRecovery.ChargedCustodyFrames); previous = actual;
        }
        Assert.Null(editor.AllowedEntities); Assert.Equal("denied 39", editor.IntegrationName); Assert.Equal(0, gateway.RunRequests);
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task ExactIntegrationLocalFaultsKeepTheirOriginalBodyErrorAndAdoptOnlyTheirOwnKnownFailure(bool nullSplit)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        session.Account = session.Account! with { FamilyPolicy = session.Policy with { CanControlEquipment = true } };
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        editor.IntegrationKind = nullSplit ? "mqtt" : "unsupported"; editor.AllowedEntities = nullSplit ? null! : "switch.one";
        var reported = new List<Exception>(); editor.OperationDiagnostic = reported.Add;
        ConnectedAssistantViewModel.AssistantSubmission? previous = null;
        for (var index = 0; index < 24; index++)
        {
            editor.IntegrationName = "kept " + index; var full = editor.CreateIntegrationCommand.ExecuteAsync(null); await full;
            var actual = editor.LastAssistantSubmission!; var receipt = Assert.IsType<ConnectedAssistantViewModel.AssistantLocalFailureReceipt>(actual.LocalRequestReturn);
            Assert.Same(full, actual.ActualFullTask); Assert.True(full.IsCompletedSuccessfully); Assert.True(actual.OriginalBodyTask!.IsFaulted);
            var observed = await Assert.ThrowsAnyAsync<Exception>(() => actual.OriginalBodyTask!);
            Assert.Same(receipt.Failure, observed); Assert.Same(observed, actual.FirstFailure); Assert.Same(editor, actual.FirstFailureReceiver);
            Assert.Same(observed, reported[index]); Assert.False(actual.Frame!.OriginalReturnObserved);
            Assert.Same(observed, Assert.Single(actual.Frame.Failures).Error); Assert.Null(actual.LocalFailureAcknowledgement);
            Assert.Equal(!nullSplit, actual.InputReadReturned); Assert.Equal(nullSplit, actual.InputReadBorrow is not null);
            if (previous is not null)
            {
                Assert.True(previous.Frame!.IsExplicitlyRetired); Assert.Same(previous.LocalRequestReturn, previous.LocalFailureAcknowledgement);
                Assert.NotNull(previous.LocalNonEntryWitnesses[0]); Assert.Equal(nullSplit, previous.InputReadKnownFailedReturned);
                Assert.Equal(!nullSplit, previous.InputReadReturned); Assert.Null(previous.InputReadBorrow);
            }
            Assert.Null(actual.OriginalSendTask); Assert.Empty(actual.OriginalPersistenceTasks); Assert.Equal(1, editor.FormRecovery.ChargedCustodyFrames);
            previous = actual;
        }
        Assert.Equal(24, reported.Count); Assert.Equal(0, gateway.RunRequests); Assert.Equal("kept 23", editor.IntegrationName);
    }

    [AvaloniaTheory]
    [InlineData("status")] [InlineData("cleanup")] [InlineData("diagnostic")]
    public async Task ExactLocalFailureCannotAcknowledgeAnOriginalObserverOrDiagnosticFailure(string stage)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        session.Account = session.Account! with { FamilyPolicy = session.Policy with { CanControlEquipment = true } };
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        editor.IntegrationKind = "unsupported"; var failure = new IOException("original " + stage); var fired = false;
        PropertyChangedEventHandler listener = (_, args) =>
        {
            if (fired || !(stage == "status" && args.PropertyName == nameof(editor.Status)
                || stage == "cleanup" && args.PropertyName == nameof(editor.IsBusy) && !editor.IsBusy)) return;
            fired = true; throw failure;
        };
        if (stage == "diagnostic") editor.OperationDiagnostic = _ => { fired = true; throw failure; };
        else editor.PropertyChanged += listener;
        try { await editor.CreateIntegrationCommand.ExecuteAsync(null); } catch (Exception) { }
        finally { editor.PropertyChanged -= listener; editor.OperationDiagnostic = null; }
        var held = editor.LastAssistantSubmission!; Assert.True(fired); Assert.IsType<ArgumentException>(held.FirstFailure);
        Assert.Same(held.LocalFailure, held.FirstFailure); Assert.True(held.OriginalBodyTask!.IsFaulted);
        if (stage == "diagnostic") Assert.Same(failure, editor.FormDiagnosticFailure);
        else Assert.Contains(held.Failures, error => ReferenceEquals(error, failure));
        await editor.RunAssistantCommand.ExecuteAsync(null);
        Assert.False(held.Frame!.IsExplicitlyRetired); Assert.Null(held.LocalFailureAcknowledgement); Assert.Null(held.RetirementReceipt);
        Assert.Null(held.OriginalSendTask); Assert.Equal(0, gateway.RunRequests);
    }

    [AvaloniaFact]
    public async Task LocalIntegrationFailureAndRunValidationDoNotAcknowledgeTheOlderUnknownRun()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        session.Account = session.Account! with { FamilyPolicy = session.Policy with { CanControlEquipment = true } };
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        AssistantMemoryProvider(editor); AssistantMemoryCompletion(gateway, "unknown"); editor.PersistRecoveryAsync = _ => Task.CompletedTask;
        editor.Prompt = "unknown request"; await editor.RunAssistantCommand.ExecuteAsync(null); var unknown = editor.LastRunSubmission!;
        var originalDto = unknown.ActualReturnedDto; var pendingRun = editor.CaptureDraft()["run"]!.GetValue<string>();
        editor.IntegrationKind = "unsupported"; await editor.CreateIntegrationCommand.ExecuteAsync(null); var local = editor.LastAssistantSubmission!;
        editor.Prompt = "newer editable question"; await editor.RunAssistantCommand.ExecuteAsync(null);
        Assert.True(local.Frame!.IsExplicitlyRetired); Assert.Same(local.LocalRequestReturn, local.LocalFailureAcknowledgement);
        Assert.False(unknown.Frame!.IsExplicitlyRetired); Assert.Same(originalDto, unknown.ActualReturnedDto); Assert.Null(unknown.OutcomeAcknowledgement);
        Assert.Null(unknown.LocalFailureAcknowledgement); Assert.True(editor.NeedsRecovery); Assert.Equal(pendingRun, editor.CaptureDraft()["run"]!.GetValue<string>());
        Assert.Equal("newer editable question", editor.Prompt); Assert.Equal(1, gateway.RunRequests);
    }

    [AvaloniaTheory]
    [InlineData("policy")] [InlineData("unsupported")] [InlineData("null-split")]
    public async Task EnteredIntegrationSlotWithoutItsActualTaskCannotSupplyNonEntryOrKnownReaderReturn(string kind)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        if (kind != "policy") session.Account = session.Account! with { FamilyPolicy = session.Policy with { CanControlEquipment = true } };
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        editor.IntegrationKind = kind == "unsupported" ? "unsupported" : "home-assistant";
        editor.AllowedEntities = kind == "null-split" ? null! : "switch.one"; var entered = false;
        PropertyChangingEventHandler listener = (_, args) =>
        {
            if (entered || args.PropertyName != nameof(editor.Status)) return; entered = true;
            editor.FormRecovery.BeginRequiredReturn(editor.LastAssistantSubmission!.RequiredReturns!, 2);
        };
        editor.PropertyChanging += listener;
        try { await editor.CreateIntegrationCommand.ExecuteAsync(null); } finally { editor.PropertyChanging -= listener; }
        var held = editor.LastAssistantSubmission!; Assert.True(entered); await editor.RunAssistantCommand.ExecuteAsync(null);
        Assert.False(held.Frame!.IsExplicitlyRetired); Assert.Null(held.LocalOptionalClosure); Assert.Null(held.LocalNonEntryWitnesses[0]);
        Assert.Null(held.LocalRefusalAcknowledgement); Assert.Null(held.LocalFailureAcknowledgement); Assert.Null(held.LocalReaderFailureAcknowledgement);
        if (kind == "null-split") Assert.NotNull(held.InputReadBorrow);
        Assert.Null(held.OriginalSendTask); Assert.Equal(0, gateway.RunRequests);
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task LocalRefusalNoticeActorABACannotAcknowledgeTheOlderOriginal(bool policy)
    {
        var clock = new Clock(); var gateway = new Gateway();
        using var session = policy ? await CreateAsync(new Authorization(clock), clock, gateway)
            : new CloudSessionViewModel(new Authorization(clock), Path.Combine(_directory, "local-refusal-actor.json"), uri => new HttpClient(gateway) { BaseAddress = uri }, clock);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review); var changed = false;
        PropertyChangingEventHandler listener = (_, args) =>
        {
            if (changed || args.PropertyName != nameof(editor.Status)) return; changed = true;
            var original = session.Account; session.Account = new AccountDto { AccountId = Guid.NewGuid(), DisplayName = "other" }; session.Account = original;
        };
        editor.PropertyChanging += listener;
        try { await editor.CreateIntegrationCommand.ExecuteAsync(null); } finally { editor.PropertyChanging -= listener; }
        var held = editor.LastAssistantSubmission!; Assert.True(changed);
        await editor.CreateIntegrationCommand.ExecuteAsync(null);
        Assert.False(held.Frame!.IsExplicitlyRetired); Assert.Null(held.LocalRefusalAcknowledgement); Assert.Null(held.LocalFailureAcknowledgement);
        Assert.Null(held.OriginalSendTask); Assert.Equal(0, gateway.RunRequests);
    }
}
