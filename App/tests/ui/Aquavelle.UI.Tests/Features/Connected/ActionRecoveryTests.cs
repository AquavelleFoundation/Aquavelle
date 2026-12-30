// SPDX-License-Identifier: MPL-2.0
using System.Net;
using Avalonia.Headless.XUnit;
using System.ComponentModel;
using Innvt.Framework.Avalonia.Presentation;
using Aquavelle.UI.Localization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Community;

namespace Aquavelle.UI.Tests.Features.Connected;

public sealed partial class ActionRecoveryTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "Aquavelle-action-tests-" + Guid.NewGuid().ToString("N"));
    private static async Task WaitUntilAssignedAsync(Func<bool> ready, Task? owner = null)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(10));
        var spins = 0;
        while (!ready())
        {
            if (owner is { IsCompleted: true } && !ready())
                throw new InvalidOperationException("Owner completed before expected task field was assigned.", owner.Exception);
            cts.Token.ThrowIfCancellationRequested();
            if (++spins <= 16) await Task.Yield();
            else await Task.Delay(1, cts.Token);
        }
    }
    [AvaloniaFact] public async Task ApprovalWaitsForDurableJournalAndUsesItsExactIdempotencyIdentity()
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var committed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); JsonObject? journal = null;
        review.PersistBeforeEffectAsync = async ct => { journal = review.CaptureDraft(); started.TrySetResult(); await committed.Task.WaitAsync(ct); };
        review.Present("content", Preparation(session)); var approve = review.ApproveCommand.ExecuteAsync(null); await started.Task;
        Assert.Equal(0, gateway.Executions); Assert.True(journal!["attempted"]!.GetValue<bool>());
        committed.TrySetResult(); await approve;
        Assert.Equal(Guid.Parse(journal["idempotency"]!.GetValue<string>()), gateway.Idempotency);
        Assert.Equal(1, gateway.Executions); Assert.Equal("succeeded", review.Receipt!.Status);
    }
    [AvaloniaFact] public async Task FailedJournalNeverSendsApproval()
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        review.PersistBeforeEffectAsync = _ => Task.FromException(new IOException("Unavailable test storage"));
        review.Present("content", Preparation(session)); await review.ApproveCommand.ExecuteAsync(null);
        Assert.Equal(0, gateway.Executions); Assert.True(review.CanApprove); Assert.False(review.CaptureDraft()["attempted"]!.GetValue<bool>());
    }
    [AvaloniaFact] public async Task RestartAfterLostResponseOnlyChecksReceiptAndNeverResendsEffect()
    {
        var gateway = new Gateway { LoseResponse = true }; using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        JsonObject? journal = null; review.PersistBeforeEffectAsync = _ => { journal = review.CaptureDraft(); return Task.CompletedTask; };
        review.Present("content", Preparation(session)); await review.ApproveCommand.ExecuteAsync(null);
        Assert.Equal("unknown", review.Receipt!.Status); Assert.Equal(1, gateway.Executions);
        using var restored = new ActionReviewViewModel(session); restored.RestoreDraft(journal!);
        Assert.False(restored.CanApprove); await restored.ApproveCommand.ExecuteAsync(null); Assert.Equal(1, gateway.Executions);
        await restored.CheckReceiptCommand.ExecuteAsync(null); Assert.Equal("succeeded", restored.Receipt!.Status);
        Assert.Equal(1, gateway.Executions); Assert.Equal(1, gateway.ReceiptReads);
    }
    [AvaloniaFact] public async Task RecoveryHistoryReadsOneAggregateAndKeepsOneRowPerActualAction()
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        await review.LoadHistoryCommand.ExecuteAsync(null);
        Assert.Equal(new[] { "/api/v1/app-services/actions" }, gateway.HistoryPaths); Assert.Single(review.History);
        Assert.Equal("app-services", review.History[0].Area); Assert.False(review.HasMoreHistory); Assert.Equal(0, gateway.Executions);
    }
    // R860 original asynchronous cases retain their Tasks and facts. The full successor
    // uses the actual shared backing port; all cases remain UNRUN_NOT_PARSED_NOT_COMPILED.
    [AvaloniaTheory]
    [InlineData("busy-changing")] [InlineData("busy-changed")]
    [InlineData("sending-changing")] [InlineData("sending-changed")]
    public async Task ApprovalClickCannotBecomeALaterReviewFromBusyOrSendingCallbacks(string boundary)
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        var a = Preparation(session); var b = MessagePreparation(session); var journals = 0; var fired = false;
        review.PersistBeforeEffectAsync = _ => { journals++; return Task.CompletedTask; }; review.Present("content", a);
        var originalKey = Guid.Parse(review.CaptureDraft()["idempotency"]!.GetValue<string>());
        ActionReviewViewModel.ApprovalOperation? originalWork = null;
        void Replace()
        {
            if (fired) return; fired = true; originalWork = review.LastApprovalOperation;
            if (boundary.StartsWith("sending", StringComparison.Ordinal)) review.ClearPrivateContext();
            review.Present("community", b); // Replacement during attempted state requires the explicit original clear above.
        }
        PropertyChangingEventHandler changing = (_, args) =>
        {
            if (boundary == "busy-changing" && args.PropertyName == nameof(review.IsBusy)
                || boundary == "sending-changing" && args.PropertyName == nameof(review.Status)) Replace();
        };
        PropertyChangedEventHandler changed = (_, args) =>
        {
            if (boundary == "busy-changed" && args.PropertyName == nameof(review.IsBusy) && review.IsBusy
                || boundary == "sending-changed" && args.PropertyName == nameof(review.Status)
                    && review.Status == AppText.Get("ui.sending.approval.if.the.response.is.lost.check.the.receipt")) Replace();
        };
        review.PropertyChanging += changing; review.PropertyChanged += changed;
        try
        {
            var original = review.ApproveCommand.ExecuteAsync(null); await original; var work = originalWork!;
            Assert.True(fired); Assert.Same(a, work.Preparation); Assert.Equal(originalKey, work.Key); Assert.Equal("content", work.Area);
            Assert.Equal(0, gateway.Executions); Assert.Equal(boundary.StartsWith("sending", StringComparison.Ordinal) ? 1 : 0, journals);
            Assert.Equal(b.Id, review.CurrentMessageReview!.ActionId); Assert.Equal(b.Summary, review.Summary); Assert.False(review.IsBusy);
            Assert.False(work.TransportEntered); Assert.Null(work.SendTask);
        }
        finally { review.PropertyChanging -= changing; review.PropertyChanged -= changed; }
    }

    [AvaloniaFact]
    public async Task ApprovalCapturesItsFrameBeforeTheBorrowedMessagePredicate()
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        var a = MessagePreparation(session); var b = Preparation(session); var armed = false; var fired = false; var journals = 0;
        ActionReviewViewModel.ApprovalOperation? originalWork = null;
        review.PersistBeforeEffectAsync = _ => { journals++; return Task.CompletedTask; };
        review.Present("community", a, _ =>
        {
            if (armed && !fired) { fired = true; originalWork = review.LastApprovalOperation; review.ClearPrivateContext(); review.Present("content", b); }
            return true;
        });
        armed = true; var original = review.ApproveCommand.ExecuteAsync(null); await original;
        Assert.True(fired); Assert.Same(a, originalWork!.Preparation); Assert.Null(review.LastApprovalOperation); Assert.Equal(b.Summary, review.Summary);
        Assert.Equal(0, journals); Assert.Equal(0, gateway.Executions); Assert.False(review.IsBusy);
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task ApprovalActorAbaDuringBusyDoesNotJournalOrSendForTheRestoredReference(bool account)
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        var journals = 0; var fired = false; review.PersistBeforeEffectAsync = _ => { journals++; return Task.CompletedTask; }; review.Present("content", Preparation(session));
        PropertyChangedEventHandler busy = (_, args) =>
        {
            if (fired || args.PropertyName != nameof(review.IsBusy) || !review.IsBusy) return; fired = true;
            if (account) { var a = session.Account!; session.Account = a with { DisplayName = "Temporary actor" }; session.Account = a; }
            else { var a = session.CurrentProfile!; session.CurrentProfile = a with { Id = Guid.NewGuid() }; session.CurrentProfile = a; }
        };
        review.PropertyChanged += busy;
        try { var original = review.ApproveCommand.ExecuteAsync(null); await original; }
        finally { review.PropertyChanged -= busy; }
        Assert.True(fired); Assert.Equal(0, journals); Assert.Equal(0, gateway.Executions); Assert.False(review.IsBusy);
    }

    [AvaloniaFact]
    public async Task ApprovalPendingJournalKeepsTheOriginalWaiterAndReceiverWhenADuplicateIsRefused()
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        var entered = ApprovalSignal(); var release = ApprovalSignal(); var firstJournal = 0; var laterJournal = 0;
        review.PersistBeforeEffectAsync = _ => { firstJournal++; entered.TrySetResult(); return release.Task; };
        review.Present("content", Preparation(session)); var key = Guid.Parse(review.CaptureDraft()["idempotency"]!.GetValue<string>());
        var original = review.ApproveCommand.ExecuteAsync(null); Task? duplicate = null; Exception? first = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var work = review.LastApprovalOperation!; Assert.Same(original, work.ActualFullTask); Assert.Same(release.Task, work.JournalTask); Assert.False(original.IsCompleted);
            review.PersistBeforeEffectAsync = _ => { laterJournal++; return Task.CompletedTask; };
            duplicate = review.ApproveCommand.ExecuteAsync(null);
            Assert.Same(work, review.LastApprovalOperation); Assert.Same(original, review.LastApprovalOperation!.ActualFullTask);
            Assert.Equal(1, firstJournal); Assert.Equal(0, laterJournal); Assert.Equal(0, gateway.Executions);
        }
        catch (Exception error) { first = error; }
        finally { release.TrySetResult(); await SettleApproval(first, () => { }, null, original, duplicate); }
        Assert.Equal(1, gateway.Executions); Assert.Equal(key, gateway.Idempotency); Assert.Equal(0, laterJournal);
        Assert.True(review.LastApprovalOperation!.ResponseReturned); Assert.True(review.LastApprovalOperation!.ReceiptValidated);
        Assert.Same(review.LastApprovalOperation!.ReturnedReceipt, review.Receipt);
    }

    [AvaloniaFact]
    public async Task ApprovalRetiredDuringItsJournalDoesNotMutateOrJournalTheReplacement()
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        var entered = ApprovalSignal(); var release = ApprovalSignal(); var journals = 0;
        review.PersistBeforeEffectAsync = _ => { journals++; entered.TrySetResult(); return release.Task; }; review.Present("content", Preparation(session));
        var original = review.ApproveCommand.ExecuteAsync(null); Exception? first = null; JsonObject? replacement = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            review.ClearPrivateContext(); review.Present("community", MessagePreparation(session)); replacement = review.CaptureDraft();
            Assert.False(original.IsCompleted);
        }
        catch (Exception error) { first = error; }
        finally { release.TrySetResult(); await SettleApproval(first, () => { }, null, original); }
        Assert.True(JsonNode.DeepEquals(replacement, review.CaptureDraft())); Assert.Equal(1, journals); Assert.Equal(0, gateway.Executions);
    }

    [AvaloniaFact]
    public async Task ApprovalRechecksTheOriginalGuardAndUsesTheOriginalJournalForItsRetirement()
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        var entered = ApprovalSignal(); var release = ApprovalSignal(); var journals = 0; var replacements = 0; var admitted = true;
        review.PersistBeforeEffectAsync = _ => { journals++; if (journals != 1) return Task.CompletedTask; entered.TrySetResult(); return release.Task; };
        review.Present("community", MessagePreparation(session), _ => admitted);
        var original = review.ApproveCommand.ExecuteAsync(null); Exception? first = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            admitted = false; review.PersistBeforeEffectAsync = _ => { replacements++; return Task.CompletedTask; };
        }
        catch (Exception error) { first = error; }
        finally { release.TrySetResult(); await SettleApproval(first, () => { }, null, original); }
        Assert.Equal(2, journals); Assert.Equal(0, replacements); Assert.Equal(0, gateway.Executions);
        Assert.NotNull(review.LastApprovalOperation!.JournalRetirementTask); Assert.False(review.CanApprove); Assert.False(review.CaptureDraft()["attempted"]!.GetValue<bool>());
    }

    [AvaloniaTheory]
    [InlineData("receipt-changing")] [InlineData("receipt-changed")]
    [InlineData("status-changing")] [InlineData("status-changed")]
    public async Task ApprovalNormallyReturnedReceiptIsNeverChangedToUnknownByItsDisplayFailure(string boundary)
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        var failure = new IOException("Actual returned-receipt observer failed"); var fired = false;
        review.PersistBeforeEffectAsync = _ => Task.CompletedTask; review.Present("content", Preparation(session));
        PropertyChangingEventHandler changing = (_, args) =>
        {
            if (fired) return;
            if (boundary == "receipt-changing" && args.PropertyName == nameof(review.Receipt)
                || boundary == "status-changing" && args.PropertyName == nameof(review.Status) && review.Receipt?.Status == "succeeded") { fired = true; throw failure; }
        };
        PropertyChangedEventHandler changed = (_, args) =>
        {
            if (fired) return;
            if (boundary == "receipt-changed" && args.PropertyName == nameof(review.Receipt)
                || boundary == "status-changed" && args.PropertyName == nameof(review.Status) && review.Status == "Effect already committed") { fired = true; throw failure; }
        };
        review.PropertyChanging += changing; review.PropertyChanged += changed; Task? original = null; Exception? observed = null; Exception? first = null;
        try
        {
            original = review.ApproveCommand.ExecuteAsync(null); observed = await Assert.ThrowsAsync<IOException>(() => original!); Assert.Same(failure, observed);
            var work = review.LastApprovalOperation!; Assert.True(fired); Assert.True(work.ResponseReturned); Assert.True(work.ReceiptValidated);
            Assert.True(work.SendTask!.IsCompletedSuccessfully); Assert.Equal("succeeded", work.ReturnedReceipt!.Status); Assert.NotEqual("unknown", review.Receipt?.Status);
            Assert.Same(failure, work.PresentationFailure); Assert.Same(failure, work.FirstFailure); Assert.Equal(1, gateway.Executions); Assert.False(review.IsBusy);
            Assert.Equal(AppText.Get("ui.operation.response.received.presentation.failed"), review.Status);
            await review.ApproveCommand.ExecuteAsync(null); Assert.Equal(1, gateway.Executions);
        }
        catch (Exception error) { first = error; }
        finally { await SettleApproval(first, () => { review.PropertyChanging -= changing; review.PropertyChanged -= changed; }, observed, original); }
    }

    [AvaloniaFact]
    public async Task ApprovalCompletedCallbacksRetainDirectFirstFailureAndAttemptLaterCurrentHandlers()
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        review.PersistBeforeEffectAsync = _ => Task.CompletedTask; review.Present("content", Preparation(session));
        var first = new IOException("First completion observer"); var second = new InvalidOperationException("Second completion observer"); var calls = new List<int>();
        review.Completed += (_, _) => { calls.Add(1); throw first; }; review.Completed += (_, _) => { calls.Add(2); throw second; }; review.Completed += (_, _) => calls.Add(3);
        var original = review.ApproveCommand.ExecuteAsync(null); var observed = await Assert.ThrowsAsync<AggregateException>(() => original);
        Assert.Collection(observed.InnerExceptions, error => Assert.Same(first, error), error => Assert.Same(second, error));
        Assert.Equal(new[] { 1, 2, 3 }, calls); Assert.Equal("succeeded", review.Receipt!.Status); Assert.Equal("succeeded", review.LastApprovalOperation!.ReturnedReceipt!.Status);
        Assert.Equal(1, gateway.Executions); Assert.False(review.IsBusy);
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task ApprovalKeepsItsKnownReceiptWhenReceiptChangingClearsOrDisposesTheView(bool dispose)
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        review.PersistBeforeEffectAsync = _ => Task.CompletedTask; review.Present("content", Preparation(session));
        var fired = false; string? summary = null; string? status = null; ActionReceiptDto? receipt = null;
        ActionReviewViewModel.ApprovalOperation? originalWork = null;
        PropertyChangingEventHandler changing = (_, args) =>
        {
            if (fired || args.PropertyName != nameof(review.Receipt)) return; fired = true; originalWork = review.LastApprovalOperation;
            if (dispose) review.Dispose(); else review.ClearPrivateContext();
            summary = review.Summary; status = review.Status; receipt = review.Receipt;
        };
        review.PropertyChanging += changing;
        try { var original = review.ApproveCommand.ExecuteAsync(null); await original; }
        finally { review.PropertyChanging -= changing; }
        Assert.True(fired); Assert.Same(receipt, review.Receipt); Assert.Equal(summary, review.Summary); Assert.Equal(status, review.Status);
        Assert.Null(review.LastApprovalOperation); Assert.True(originalWork!.ResponseReturned); Assert.True(originalWork.ReceiptValidated); Assert.Equal("succeeded", originalWork.ReturnedReceipt!.Status);
        Assert.Equal(1, gateway.Executions);
    }

    [AvaloniaFact]
    public async Task ApprovalRetainsAnInvalidNormallyReturnedReceiptWithoutFabricatingTransportLoss()
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        gateway.ExecuteResponse = (_, _) => Task.FromResult(ApprovalJson(new ActionReceiptDto { ActionId = Guid.NewGuid(), Status = "succeeded" }));
        review.PersistBeforeEffectAsync = _ => Task.CompletedTask; review.Present("content", Preparation(session));
        var original = review.ApproveCommand.ExecuteAsync(null); await original;
        var work = review.LastApprovalOperation!; Assert.True(work.ResponseReturned); Assert.False(work.ReceiptValidated); Assert.NotNull(work.ReturnedReceipt);
        Assert.IsType<InvalidDataException>(work.FirstFailure); Assert.Null(work.TransportFailure); Assert.Null(review.Receipt); Assert.False(review.CanApprove); Assert.Equal(1, gateway.Executions);
    }

    [AvaloniaFact]
    public async Task ApprovalJournalThenDisplayFailurePreservesTheExactOriginalFailureBeforeCleanup()
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        var first = new IOException("Original journal failed"); var later = new InvalidOperationException("Journal refusal status observer failed"); var fired = false;
        review.PersistBeforeEffectAsync = _ => Task.FromException(first); review.Present("content", Preparation(session));
        PropertyChangedEventHandler changed = (_, args) =>
        {
            if (!fired && args.PropertyName == nameof(review.Status) && review.Status == AppText.Get("ui.action.recovery.could.not.be.saved.nothing.was.sent.keep")) { fired = true; throw later; }
        };
        review.PropertyChanged += changed;
        try
        {
            var original = review.ApproveCommand.ExecuteAsync(null); var observed = await Assert.ThrowsAsync<AggregateException>(() => original);
            Assert.Collection(observed.InnerExceptions, error => Assert.Same(first, error), error => Assert.Same(later, error));
            Assert.Same(first, review.LastApprovalOperation!.FirstFailure); Assert.Same(first, review.LastApprovalOperation!.JournalFailure);
            Assert.Equal(0, gateway.Executions); Assert.True(review.CanApprove); Assert.False(review.IsBusy);
        }
        finally { review.PropertyChanged -= changed; }
    }

    [AvaloniaFact]
    public async Task ApprovalCompletionFailureIsNotLostWhenALaterHandlerRetiresTheReview()
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        review.PersistBeforeEffectAsync = _ => Task.CompletedTask; review.Present("content", Preparation(session));
        var failure = new IOException("Completion before clear failed"); var calls = new List<int>();
        ActionReviewViewModel.ApprovalOperation? originalWork = null;
        review.Completed += (_, _) => { calls.Add(1); throw failure; }; review.Completed += (_, _) => { calls.Add(2); originalWork = review.LastApprovalOperation; review.ClearPrivateContext(); }; review.Completed += (_, _) => calls.Add(3);
        var original = review.ApproveCommand.ExecuteAsync(null); Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => original));
        Assert.Equal(new[] { 1, 2 }, calls); Assert.False(review.IsOpen); Assert.Null(review.Receipt); Assert.Null(review.LastApprovalOperation); Assert.Equal("succeeded", originalWork!.ReturnedReceipt!.Status);
        Assert.Equal(1, gateway.Executions);
    }

    [AvaloniaFact]
    public async Task ApprovalCancellationDoesNotAbandonTheOriginalUnreturnedJournalTask()
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        var entered = ApprovalSignal(); var release = ApprovalSignal(); review.PersistBeforeEffectAsync = _ => { entered.TrySetResult(); return release.Task; };
        review.Present("content", Preparation(session)); var original = review.ApproveCommand.ExecuteAsync(null); var work = review.LastApprovalOperation!; Exception? first = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); session.Dispose();
            Assert.False(original.IsCompleted); Assert.Same(release.Task, work.JournalTask); Assert.Null(review.LastApprovalOperation);
        }
        catch (Exception error) { first = error; }
        finally { release.TrySetResult(); await SettleApproval(first, () => { }, null, original); }
        Assert.Equal(0, gateway.Executions); Assert.False(work.TransportEntered);
        Assert.True(work.JournalTask!.IsCompletedSuccessfully);
    }

    [AvaloniaFact]
    public async Task ApprovalRetainsTheOriginalPendingSendAndItsReturnedReceiptAfterReviewReplacement()
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        var entered = ApprovalSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var a = Preparation(session); var b = MessagePreparation(session); JsonObject? replacement = null;
        gateway.ExecuteResponse = (_, _) => { entered.TrySetResult(); return response.Task; };
        review.PersistBeforeEffectAsync = _ => Task.CompletedTask; review.Present("content", a);
        var original = review.ApproveCommand.ExecuteAsync(null); var work = review.LastApprovalOperation!; Exception? first = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            await WaitUntilAssignedAsync(() => work.SendTask is not null, original);
            Assert.False(original.IsCompleted); Assert.False(work.SendTask!.IsCompleted);
            review.ClearPrivateContext(); review.Present("community", b); replacement = review.CaptureDraft();
        }
        catch (Exception error) { first = error; }
        finally
        {
            response.TrySetResult(ApprovalJson(new ActionReceiptDto { ActionId = a.Id, Status = "succeeded", Message = "Original committed result" }));
            await SettleApproval(first, () => { }, null, original);
        }
        Assert.Null(review.LastApprovalOperation); Assert.True(work.SendTask!.IsCompletedSuccessfully); Assert.True(work.ResponseReturned); Assert.True(work.ReceiptValidated);
        Assert.Equal(a.Id, work.ReturnedReceipt!.ActionId); Assert.Equal("succeeded", work.ReturnedReceipt!.Status); Assert.True(JsonNode.DeepEquals(replacement, review.CaptureDraft()));
        Assert.Equal(1, gateway.Executions); Assert.Null(review.Receipt);
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task ApprovalSendingStatusHostEditRetiresTheOriginalJournalWithoutSending(bool changing)
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway);
        session.Account = session.Account! with { AgeBand = "adult", FamilyPolicy = new() { IsMinor = false, CanMessage = true } };
        using var review = new ActionReviewViewModel(session);
        using var grove = new CommunityViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "approval-host-locale.json")));
        var recipient = Guid.NewGuid(); grove.Conversation = new(recipient, "Synthetic consenting adult peer", "granted", null); grove.MessageBody = "Original exact host draft";
        gateway.PrepareMessageResponse = input => Preparation(session) with
        {
            CapabilityId = "community.message.send", ResourceId = input.RecipientProfileId,
            Arguments = JsonSerializer.SerializeToElement(input, PlatformJsonContext.Default.MessageInput)
        };
        await grove.PrepareMessageCommand.ExecuteAsync(null); Assert.True(grove.CanApproveMessage);
        var preparation = review.CurrentMessageReview; var retirementEntered = ApprovalSignal(); var release = ApprovalSignal(); var journals = 0; var fired = false;
        review.PersistBeforeEffectAsync = _ => { journals++; if (journals != 2) return Task.CompletedTask; retirementEntered.TrySetResult(); return release.Task; };
        void Edit() { if (fired) return; fired = true; grove.MessageBody = "Later explicit host draft"; }
        PropertyChangingEventHandler before = (_, args) => { if (changing && args.PropertyName == nameof(review.Status)) Edit(); };
        PropertyChangedEventHandler after = (_, args) => { if (!changing && args.PropertyName == nameof(review.Status) && review.Status == AppText.Get("ui.sending.approval.if.the.response.is.lost.check.the.receipt")) Edit(); };
        review.PropertyChanging += before; review.PropertyChanged += after;
        var original = grove.ApproveMessageCommand.ExecuteAsync(null); Exception? first = null;
        try
        {
            await retirementEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.True(fired); Assert.False(original.IsCompleted); Assert.Equal(0, gateway.Executions); Assert.Equal(2, journals);
            Assert.Same(release.Task, review.LastApprovalOperation!.JournalRetirementTask);
            Assert.Equal(preparation!.ActionId, review.CurrentMessageReview!.ActionId); Assert.False(review.LastApprovalOperation!.TransportEntered);
        }
        catch (Exception error) { first = error; }
        finally
        {
            release.TrySetResult();
            await SettleApproval(first, () => { review.PropertyChanging -= before; review.PropertyChanged -= after; }, null, original);
        }
        Assert.Equal("Later explicit host draft", grove.MessageBody); Assert.False(grove.CanApproveMessage); Assert.False(review.CanApprove);
        Assert.Equal(0, gateway.Executions); Assert.False(review.CaptureDraft()["attempted"]!.GetValue<bool>());
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task PresentAndRestoreNotifyAroundOneActualCoherentBackingCommit(bool restore)
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        var old = Preparation(session); var next = Preparation(session) with { Summary = "New exact synthetic review", PayloadSha256 = new string('b', 64) };
        review.Present("content", old); var oldDraft = review.CaptureDraft(); var key = Guid.NewGuid();
        var returned = new ActionReceiptDto { ActionId = next.Id, Status = "succeeded", Message = "Previously returned receipt" };
        var journal = oldDraft.DeepClone().AsObject(); journal["preparation"] = JsonSerializer.SerializeToNode(next, DraftJsonContext.Default.PreparedActionDto);
        journal["idempotency"] = key.ToString(); journal["attempted"] = true; journal["receipt"] = JsonSerializer.SerializeToNode(returned, DraftJsonContext.Default.ActionReceiptDto);
        var before = 0; var after = 0;
        PropertyChangingEventHandler changing = (_, args) =>
        {
            if (args.PropertyName != nameof(review.Summary)) return; before++;
            Assert.Equal(old.Summary, review.Summary); Assert.Equal(old.PayloadSha256, review.PayloadIdentity);
            Assert.True(JsonNode.DeepEquals(oldDraft, review.CaptureDraft())); Assert.Null(review.Receipt);
        };
        PropertyChangedEventHandler changed = (_, args) =>
        {
            if (args.PropertyName != nameof(review.Summary)) return; after++;
            Assert.Equal(next.Summary, review.Summary); Assert.Equal(next.PayloadSha256, review.PayloadIdentity);
            Assert.Equal(next.Arguments.GetRawText(), review.Arguments); Assert.True(review.IsOpen);
            Assert.Equal(next.Id, review.CaptureDraft()["preparation"]!["id"]!.GetValue<Guid>());
            Assert.Equal(restore, review.CaptureDraft()["attempted"]!.GetValue<bool>());
            Assert.Equal(!restore, review.CanApprove);
            if (restore) { Assert.Equal(key.ToString(), review.CaptureDraft()["idempotency"]!.GetValue<string>()); Assert.Equal("succeeded", review.Receipt!.Status); }
            else Assert.Null(review.Receipt);
        };
        review.PropertyChanging += changing; review.PropertyChanged += changed;
        try { if (restore) review.RestoreDraft(journal); else review.Present("content", next); }
        finally { review.PropertyChanging -= changing; review.PropertyChanged -= changed; }
        Assert.Equal(1, before); Assert.Equal(1, after); Assert.Equal(0, gateway.Executions);
    }

    [AvaloniaTheory]
    [InlineData(false, false, "clear")] [InlineData(false, true, "clear")]
    [InlineData(true, false, "clear")] [InlineData(true, true, "clear")]
    [InlineData(false, false, "replace")] [InlineData(false, true, "replace")]
    [InlineData(true, false, "replace")] [InlineData(true, true, "replace")]
    [InlineData(false, false, "dispose")] [InlineData(false, true, "dispose")]
    [InlineData(true, false, "dispose")] [InlineData(true, true, "dispose")]
    public async Task PresentAndRestoreCannotResumeOverAClearDisposalOrActualNewReview(bool restore, bool after, string mutation)
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        var a = Preparation(session); var b = MessagePreparation(session); review.Present("content", a);
        var journal = review.CaptureDraft(); var restoredKey = Guid.NewGuid(); journal["idempotency"] = restoredKey.ToString();
        journal["attempted"] = true; journal["receipt"] = JsonSerializer.SerializeToNode(new ActionReceiptDto { ActionId = a.Id, Status = "succeeded" }, DraftJsonContext.Default.ActionReceiptDto);
        var fired = false; JsonObject? replacement = null; var laterListenerSafe = false;
        void Mutate()
        {
            if (fired) return; fired = true;
            if (mutation == "dispose") review.Dispose();
            else { review.ClearPrivateContext(); if (mutation == "replace") review.Present("community", b); }
            replacement = review.CaptureDraft();
        }
        PropertyChangingEventHandler changing = (_, args) => { if (!after && args.PropertyName == nameof(review.Summary)) Mutate(); };
        PropertyChangedEventHandler changed = (_, args) => { if (after && args.PropertyName == nameof(review.Summary)) Mutate(); };
        PropertyChangingEventHandler second = (_, args) =>
        {
            if (!after && args.PropertyName == nameof(review.Summary) && replacement is not null)
            { laterListenerSafe = true; Assert.Equal(mutation == "replace" ? b.Summary : "", review.Summary); }
        };
        review.PropertyChanging += changing; review.PropertyChanging += second; review.PropertyChanged += changed;
        try { if (restore) review.RestoreDraft(journal); else review.Present("content", a with { Summary = "Discarded outer presentation" }); }
        finally { review.PropertyChanging -= changing; review.PropertyChanging -= second; review.PropertyChanged -= changed; }
        Assert.True(fired); Assert.Equal(!after, laterListenerSafe); Assert.True(JsonNode.DeepEquals(replacement, review.CaptureDraft()));
        Assert.Null(review.LastApprovalOperation); Assert.Equal(0, gateway.Executions);
        if (mutation == "replace") { Assert.Equal(b.Id, review.CurrentMessageReview!.ActionId); Assert.NotEqual(restoredKey.ToString(), review.CaptureDraft()["idempotency"]!.GetValue<string>()); }
        else AssertSafeReview(review);
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task ActualPublicRootSetterCannotOverwriteItsReentrantReplacement(bool after)
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        review.Present("content", Preparation(session)); var fired = false;
        void Replace() { if (fired) return; fired = true; review.Summary = "Actual later setter value"; }
        PropertyChangingEventHandler changing = (_, args) => { if (!after && args.PropertyName == nameof(review.Summary)) Replace(); };
        PropertyChangedEventHandler changed = (_, args) => { if (after && args.PropertyName == nameof(review.Summary)) Replace(); };
        review.PropertyChanging += changing; review.PropertyChanged += changed;
        try { review.Summary = "Older requested setter value"; }
        finally { review.PropertyChanging -= changing; review.PropertyChanged -= changed; }
        Assert.True(fired); Assert.Equal("Actual later setter value", review.Summary); Assert.Equal(0, gateway.Executions);
    }

    [AvaloniaFact]
    public async Task GeneratedCommandNotificationCannotResumeAnOlderPresentOverItsNewReview()
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        var replacement = MessagePreparation(session); var fired = false; JsonObject? kept = null;
        EventHandler changed = (_, _) =>
        { if (fired) return; fired = true; review.ClearPrivateContext(); review.Present("community", replacement); kept = review.CaptureDraft(); };
        review.ApproveCommand.CanExecuteChanged += changed;
        try { review.Present("content", Preparation(session)); }
        finally { review.ApproveCommand.CanExecuteChanged -= changed; }
        Assert.True(fired); Assert.True(JsonNode.DeepEquals(kept, review.CaptureDraft())); Assert.Equal(replacement.Id, review.CurrentMessageReview!.ActionId);
        Assert.Equal(0, gateway.Executions);
    }

    [AvaloniaTheory] [InlineData("account")] [InlineData("profile")] [InlineData("stop")] [InlineData("dispose")]
    public async Task GenuineEarlyRetirementIsSafeBeforeLaterActorAndCancellationCallbacks(string retirement)
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        var entered = ApprovalSignal(); var release = ApprovalSignal(); CancellationTokenRegistration registration = default;
        var cancellationSeen = false; var actorSeen = false;
        review.PersistBeforeEffectAsync = ct =>
        {
            registration = ct.Register(() => { cancellationSeen = true; AssertSafeReview(review); Assert.Null(review.LastApprovalOperation); });
            entered.TrySetResult(); return release.Task;
        };
        review.Present("content", Preparation(session)); var original = review.ApproveCommand.ExecuteAsync(null); var work = review.LastApprovalOperation!;
        PropertyChangingEventHandler later = (_, args) =>
        {
            if (args.PropertyName == (retirement == "account" ? nameof(session.Account) : nameof(session.CurrentProfile)))
            { actorSeen = true; AssertSafeReview(review); Assert.Null(review.LastApprovalOperation); }
        };
        session.PropertyChanging += later; Task? stop = null; Exception? first = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            if (retirement == "account") session.Account = session.Account! with { DisplayName = "Later actual account publication" };
            else if (retirement == "profile") session.CurrentProfile = session.CurrentProfile! with { DisplayName = "Later actual profile publication" };
            else if (retirement == "stop") { var failures = new PresentationCleanup(); stop = review.BeginStop(failures); failures.ThrowIfFailed(); }
            else review.Dispose();
            AssertSafeReview(review); Assert.Null(review.LastApprovalOperation); Assert.False(original.IsCompleted);
            Assert.Same(release.Task, work.JournalTask);
            Assert.Equal(retirement is "account" or "profile", actorSeen); Assert.Equal(retirement is "stop" or "dispose", cancellationSeen);
        }
        catch (Exception error) { first = error; }
        finally
        {
            release.TrySetResult();
            await SettleApproval(first, () => { session.PropertyChanging -= later; registration.Dispose(); }, null, original, stop);
        }
        Assert.Equal(0, gateway.Executions); Assert.False(work.TransportEntered); Assert.True(work.JournalTask!.IsCompletedSuccessfully);
    }

    [AvaloniaFact]
    public async Task ActualRootChangingFailureKeepsFirstAndAllowsAnExplicitFreshPresentationOnly()
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        var a = Preparation(session); var b = Preparation(session) with { Summary = "Later original explicit presentation" }; review.Present("content", a);
        var first = new IOException("Actual synchronous root Changing failure");
        PropertyChangingEventHandler changing = (_, args) => { if (args.PropertyName == nameof(review.Summary)) throw first; };
        review.PropertyChanging += changing;
        try { Assert.Same(first, Assert.Throws<IOException>(() => review.Present("content", b))); }
        finally { review.PropertyChanging -= changing; }
        Assert.Equal(a.Summary, review.Summary); Assert.False(review.CanApproveCurrentAction); Assert.Equal(0, gateway.Executions);
        review.Present("content", b); Assert.Equal(b.Summary, review.Summary); Assert.True(review.CanApproveCurrentAction);
    }

    [AvaloniaFact]
    public async Task LateBaseContextClearPreservesTheActualReviewOpenedByOriginalCancellation()
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway);
        var next = session.CurrentProfile! with { Id = Guid.NewGuid(), DisplayName = "Synthetic second actual account profile" };
        session.Account = session.Account! with { Profiles = [.. session.Account.Profiles, next] }; session.Profiles.Add(next);
        using var review = new ActionReviewViewModel(session);
        await review.LoadHistoryCommand.ExecuteAsync(null); var retiredHistory = review.History; Assert.Single(retiredHistory);
        var entered = ApprovalSignal(); var release = ApprovalSignal(); CancellationTokenRegistration registration = default;
        JsonObject? kept = null; string? keptStatus = null; var cancellationSeen = false; var historyRebound = 0;
        PropertyChangedEventHandler history = (_, args) =>
        {
            if (args.PropertyName == nameof(review.History) && session.CurrentProfile?.Id == next.Id)
            { historyRebound++; Assert.NotSame(retiredHistory, review.History); Assert.Empty(review.History); }
        };
        review.PropertyChanged += history;
        review.PersistBeforeEffectAsync = ct =>
        {
            registration = ct.Register(() =>
            {
                cancellationSeen = true; AssertSafeReview(review);
                review.Present("content", Preparation(session) with { Summary = "Actual newer callback-owned review" });
                kept = review.CaptureDraft(); keptStatus = review.Status;
            });
            entered.TrySetResult(); return release.Task;
        };
        review.Present("content", Preparation(session)); var original = review.ApproveCommand.ExecuteAsync(null); var work = review.LastApprovalOperation!;
        Task? switchTask = null; Exception? first = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            session.HasConnectedDrafts = () => true; session.ProfileChoice = next; Assert.True(session.IsSwitchPending);
            switchTask = session.ConfirmSwitchCommand.ExecuteAsync(null); await switchTask;
            Assert.True(cancellationSeen); Assert.Same(next, session.CurrentProfile); Assert.True(session.IsContextReady); Assert.Equal(1, historyRebound);
            Assert.True(JsonNode.DeepEquals(kept, review.CaptureDraft())); Assert.Equal(keptStatus, review.Status);
            Assert.Equal("Actual newer callback-owned review", review.Summary); Assert.Null(review.LastApprovalOperation); Assert.False(original.IsCompleted);
            review.ClearPrivateContext(); AssertSafeReview(review); // A later explicit clear still retires the current root.
        }
        catch (Exception error) { first = error; }
        finally
        {
            release.TrySetResult();
            await SettleApproval(first, () => { session.HasConnectedDrafts = null; review.PropertyChanged -= history; registration.Dispose(); }, null, original, switchTask);
        }
        Assert.Equal(0, gateway.Executions); Assert.False(work.TransportEntered);
    }

    [AvaloniaFact]
    public async Task BorrowedAdmissionCannotAuthorizeAfterClosingTheActualRootCohort()
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        var failure = new IOException("Actual unrelated root projection observer"); var armed = false; var journals = 0; var observed = false;
        review.PersistBeforeEffectAsync = _ => { journals++; return Task.CompletedTask; };
        PropertyChangingEventHandler changing = (_, args) => { if (args.PropertyName == nameof(review.Summary)) { observed = true; throw failure; } };
        review.Present("community", MessagePreparation(session), _ =>
        {
            if (armed) { try { review.Summary = "Actual unrelated root projection"; } catch (IOException error) { Assert.Same(failure, error); } }
            return true;
        });
        review.PropertyChanging += changing; armed = true;
        try { await review.ApproveCommand.ExecuteAsync(null); Assert.True(observed); Assert.False(review.CanApproveCurrentAction); }
        finally { review.PropertyChanging -= changing; }
        Assert.Equal(0, journals); Assert.Equal(0, gateway.Executions);
    }

    [AvaloniaFact]
    public async Task PendingHistoryCannotMutateAClosedCohortAndOnlyAFreshExplicitReadCanResume()
    {
        var gateway = new Gateway(); using var session = await SessionAsync(gateway); using var review = new ActionReviewViewModel(session);
        await review.LoadHistoryCommand.ExecuteAsync(null); var receiver = review.History; var retained = Assert.Single(receiver);
        var entered = ApprovalSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<HttpResponseMessage>? actualResponse = null; var staleAction = Guid.NewGuid(); var callbacks = 0;
        gateway.HistoryResponse = _ => { actualResponse = response.Task; entered.TrySetResult(); return response.Task; };
        PropertyChangedEventHandler rows = (_, args) => { if (args.PropertyName == nameof(review.History)) callbacks++; };
        review.PropertyChanged += rows;
        var failure = new IOException("Actual public Summary Changing observer closes the shared cohort");
        PropertyChangingEventHandler changing = (_, args) => { if (args.PropertyName == nameof(review.Summary)) throw failure; };
        review.PropertyChanging += changing;
        var original = review.LoadHistoryCommand.ExecuteAsync(null); Exception? first = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.Same(response.Task, actualResponse); Assert.False(original.IsCompleted); Assert.Equal(2, gateway.HistoryPaths.Count);
            Assert.Same(failure, Assert.Throws<IOException>(() => review.Summary = "Rejected actual public setter"));
            response.TrySetResult(ApprovalHistoryJson(staleAction)); await original;
            Assert.Same(receiver, review.History); Assert.Same(retained, Assert.Single(receiver)); Assert.Equal(0, callbacks);
            Assert.DoesNotContain(receiver, row => row.Receipt.ActionId == staleAction); Assert.Equal(2, gateway.HistoryPaths.Count);
        }
        catch (Exception error) { first = error; }
        finally
        {
            response.TrySetResult(ApprovalHistoryJson(staleAction));
            await SettleApproval(first, () => { review.PropertyChanging -= changing; review.PropertyChanged -= rows; }, null, original);
        }
        gateway.HistoryResponse = null;
        var fresh = review.LoadHistoryCommand.ExecuteAsync(null); await fresh;
        Assert.NotSame(receiver, review.History); Assert.Same(retained, Assert.Single(receiver));
        Assert.NotSame(retained, Assert.Single(review.History));
        Assert.DoesNotContain(review.History, row => row.Receipt.ActionId == staleAction); Assert.Equal(3, gateway.HistoryPaths.Count);
        Assert.Equal(0, gateway.Executions); Assert.False(review.IsBusy);
    }

    private static HttpResponseMessage ApprovalHistoryJson(Guid action) => new(HttpStatusCode.OK)
    { Content = new StringContent(JsonSerializer.Serialize(new Page<ActionReceiptDto>([new() { ActionId = action, Status = "succeeded" }], null, 1), PlatformJsonContext.Default.ActionReceiptPage), System.Text.Encoding.UTF8, "application/json") };

    private static void AssertSafeReview(ActionReviewViewModel review)
    {
        Assert.False(review.IsOpen); Assert.False(review.CanApprove); Assert.False(review.CanApproveCurrentAction);
        Assert.Equal("", review.Summary); Assert.Equal("", review.Arguments); Assert.Equal("", review.Context); Assert.Equal("", review.PayloadIdentity);
        Assert.Null(review.Receipt); Assert.Null(review.CurrentMessageReview); Assert.Null(review.SelectedHistory); Assert.Empty(review.History);
        Assert.Null(review.CaptureDraft()["preparation"]); Assert.False(review.CaptureDraft()["attempted"]!.GetValue<bool>());
    }

    private static TaskCompletionSource ApprovalSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static HttpResponseMessage ApprovalJson(ActionReceiptDto receipt) => new(HttpStatusCode.OK)
    { Content = new StringContent(JsonSerializer.Serialize(receipt, PlatformJsonContext.Default.ActionReceiptDto), System.Text.Encoding.UTF8, "application/json") };
    private static PreparedActionDto MessagePreparation(CloudSessionViewModel session)
    {
        var recipient = Guid.NewGuid();
        return Preparation(session) with { Id = Guid.NewGuid(), CapabilityId = "community.message.send", ResourceId = recipient, Summary = "Synthetic private adult message", Arguments = JsonSerializer.SerializeToElement(new { recipientProfileId = recipient, body = "Synthetic exact message", language = "en" }) };
    }
    // All exact deferred responses/journals are released before joining original Tasks.
    private static async Task SettleApproval(Exception? first, Action detach, Exception? observed, params Task?[] tasks)
    {
        var failures = new PresentationCleanup(first);
        foreach (var original in tasks)
        {
            if (original is null) continue;
            try { await original; }
            catch (Exception error) when (ReferenceEquals(error, observed)) { }
            catch (Exception error) { failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
        }
        failures.Attempt(detach); failures.ThrowIfFailed();
    }

    private async Task<CloudSessionViewModel> SessionAsync(Gateway handler)
    {
        var session = new CloudSessionViewModel(new Authorization(), Path.Combine(_directory, "gateway.json"), uri => new HttpClient(handler) { BaseAddress = uri })
        { Gateway = "https://gateway.example/", Issuer = "https://gateway.example", ClientId = "native", RedirectUri = "http://127.0.0.1:54123/oauth/callback" };
        await session.ConfigureCommand.ExecuteAsync(null); await session.SignInCommand.ExecuteAsync(null); Assert.True(session.IsSignedIn); return session;
    }
    private static PreparedActionDto Preparation(CloudSessionViewModel session) => new()
    { Id = Guid.NewGuid(), OwnerProfileId = session.CurrentProfile!.Id, CapabilityId = "content.document.publish", Summary = "Publish this draft",
        PayloadSha256 = new string('a', 64), ApprovalToken = "test-only-token", Arguments = JsonSerializer.SerializeToElement(new JsonObject { ["audience"] = "public" }), ExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(10) };
    public void Dispose() { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }
    private sealed class Authorization : ICloudAuthorizationService
    {
        public Task<CloudSessionTokens?> RestoreAsync(CloudConnectionOptions options, CancellationToken ct = default) => Task.FromResult<CloudSessionTokens?>(null);
        public Task<CloudSessionTokens> SignInAsync(CloudConnectionOptions options, CancellationToken ct = default) => Task.FromResult(new CloudSessionTokens("test", null, DateTimeOffset.UtcNow.AddHours(1)));
        public Task<CloudSessionTokens> RefreshAsync(CloudConnectionOptions options, CloudSessionTokens tokens, CancellationToken ct = default) => Task.FromResult(tokens);
        public Task SignOutAsync(CloudConnectionOptions options, CloudSessionTokens? tokens, CancellationToken ct = default) => Task.CompletedTask;
    }
    private sealed class Gateway : HttpMessageHandler
    {
        private readonly AccountDto _account = new() { AccountId = Guid.NewGuid(), Profiles = [new() { Id = Guid.NewGuid(), DisplayName = "Personal" }] };
        public int Executions { get; private set; } public int ReceiptReads { get; private set; } public Guid Idempotency { get; private set; }
        public Func<MessageInput, PreparedActionDto>? PrepareMessageResponse { get; set; }
        public Func<Guid, CancellationToken, Task<HttpResponseMessage>>? ExecuteResponse { get; set; }
        public Func<CancellationToken, Task<HttpResponseMessage>>? HistoryResponse { get; set; }
        public bool LoseResponse { get; init; }
        public List<string> HistoryPaths { get; } = [];
        public List<string> HistoryQueries { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/me", StringComparison.Ordinal)) return Json(JsonSerializer.Serialize(_account, PlatformJsonContext.Default.AccountDto));
            if (request.RequestUri.AbsolutePath.EndsWith("/actions", StringComparison.Ordinal))
            {
                HistoryPaths.Add(request.RequestUri.AbsolutePath); HistoryQueries.Add(request.RequestUri.Query);
                if (HistoryResponse is { } response) return await response(ct);
                return Json(JsonSerializer.Serialize(new Page<ActionReceiptDto>([new() { ActionId = Guid.NewGuid(), Status = "succeeded" }], null, 1), PlatformJsonContext.Default.ActionReceiptPage));
            }
            if (request.RequestUri.AbsolutePath.EndsWith("/messages/prepare", StringComparison.Ordinal) && PrepareMessageResponse is { } prepare)
            {
                var input = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.MessageInput)!;
                return Json(JsonSerializer.Serialize(prepare(input), PlatformJsonContext.Default.PreparedActionDto));
            }
            if (request.RequestUri.AbsolutePath.EndsWith("/execute", StringComparison.Ordinal))
            {
                var approval = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.ApprovalRequest)!;
                Idempotency = approval.IdempotencyKey; Executions++;
                if (ExecuteResponse is { } response) return await response(Guid.Parse(request.RequestUri.AbsolutePath.Split('/')[5]), ct);
                if (LoseResponse) throw new HttpRequestException("Simulated response loss after committed effect");
            }
            else ReceiptReads++;
            var action = Guid.Parse(request.RequestUri.AbsolutePath.Split('/')[5]);
            return Json(JsonSerializer.Serialize(new ActionReceiptDto { ActionId = action, Status = "succeeded", Message = "Effect already committed" }, PlatformJsonContext.Default.ActionReceiptDto));
        }
        private static HttpResponseMessage Json(string value) => new(HttpStatusCode.OK) { Content = new StringContent(value, System.Text.Encoding.UTF8, "application/json") };
    }
}
