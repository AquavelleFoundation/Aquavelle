// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Localization;
using Avalonia.Headless.XUnit;

namespace Aquavelle.UI.Tests.Features.Connected;

// SOURCE ONLY: UNRUN_NOT_PARSED_NOT_COMPILED. These are the actual callee and
// public approval/recovery commands, not the later ten production caller migrations.
public sealed partial class CloudSessionTests
{
    private static PreparedActionDto HandoffPreparation(CloudSessionViewModel session, string summary = "Original exact preparation") => new()
    {
        Id = Guid.NewGuid(), OwnerProfileId = session.CurrentProfile!.Id,
        CapabilityId = "content.document.publish", ResourceId = Guid.NewGuid(), ResourceRevision = 7,
        Summary = summary, Arguments = JsonSerializer.SerializeToElement(new { text = "Synthetic exact content" }),
        PayloadSha256 = new('a', 64), ApprovalToken = "synthetic-original-token", ExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(10)
    };
    private static PreparedActionDto HandoffMessage(CloudSessionViewModel session)
    {
        var recipient = Guid.NewGuid();
        return HandoffPreparation(session) with
        {
            CapabilityId = "community.message.send", ResourceId = recipient,
            Arguments = JsonSerializer.SerializeToElement(new { recipientProfileId = recipient, body = "Synthetic exact private message", language = "en" })
        };
    }
    private sealed class HandoffNotification : IDisposable
    {
        private readonly ActionReviewViewModel _review;
        private readonly string _boundary;
        private readonly Action _callback;
        internal bool Fired { get; private set; }
        internal HandoffNotification(ActionReviewViewModel review, string boundary, Action callback)
        { _review = review; _boundary = boundary; _callback = callback; review.PropertyChanging += Changing; review.PropertyChanged += Changed; }
        private void Changing(object? sender, PropertyChangingEventArgs args)
        { if (_boundary.EndsWith("changing", StringComparison.Ordinal)) At(args.PropertyName); }
        private void Changed(object? sender, PropertyChangedEventArgs args)
        { if (_boundary.EndsWith("changed", StringComparison.Ordinal)) At(args.PropertyName); }
        private void At(string? name)
        {
            var target = _boundary.StartsWith("summary", StringComparison.Ordinal) ? nameof(_review.Summary) : nameof(_review.Status);
            if (Fired || name != target) return;
            Fired = true; _callback(); // Before reentry/throw: exactly this original event.
        }
        public void Dispose() { _review.PropertyChanging -= Changing; _review.PropertyChanged -= Changed; }
    }
    private static void HandoffClosed(ActionReviewViewModel review)
    {
        Assert.False(review.IsOpen); Assert.False(review.CanApproveCurrentAction);
        Assert.Equal("", review.Summary); Assert.Null(review.CaptureDraft()["preparation"]);
    }
    private static void HandoffFactIdentity(JsonObject expected, JsonObject actual)
    {
        foreach (var name in new[] { "preparation", "receipt", "area", "account", "idempotency", "attempted", "isOpen", "messageGuardRequired", "presentationGuardRequired" })
            Assert.True(JsonNode.DeepEquals(expected[name], actual[name]), name);
    }

    [AvaloniaFact]
    public async Task StandalonePublicVoidSignatureKeepsItsExplicitNonHostJournalAndNormalApproval()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); var preparation = HandoffPreparation(session);
        Action<string, PreparedActionDto, Func<PreparedMessageReview, bool>?> originalVoid = review.Present;
        originalVoid("content", preparation, null); var journal = review.CaptureDraft();
        Assert.False(journal["presentationGuardRequired"]!.GetValue<bool>()); Assert.True(review.CanApproveCurrentAction);
        using var restored = new ActionReviewViewModel(session); restored.RestoreDraft(journal); var journals = 0; var sends = 0;
        restored.PersistBeforeEffectAsync = _ => { journals++; return Task.CompletedTask; };
        gateway.Route = (request, _) =>
        {
            sends++; Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal($"/api/v1/content/actions/{preparation.Id:D}/execute", request.RequestUri!.AbsolutePath);
            return Task.FromResult(PresentationJson(new ActionReceiptDto { ActionId = preparation.Id, Status = "succeeded", Message = "Known original result" }, PlatformJsonContext.Default.ActionReceiptDto));
        };
        HandoffFactIdentity(journal, restored.CaptureDraft()); Assert.True(restored.CanApproveCurrentAction);
        var original = restored.ApproveCommand.ExecuteAsync(null); await original;
        Assert.Equal(1, journals); Assert.Equal(1, sends); Assert.True(original.IsCompletedSuccessfully);
        Assert.Same(original, restored.LastApprovalOperation!.ActualFullTask); Assert.Equal("succeeded", restored.Receipt!.Status);
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task StandaloneAndExplicitNonHostRestoreKeepOriginalBackingOnRawChangingFailure(bool restore)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); var original = HandoffPreparation(session); review.Present("content", original);
        var replacement = HandoffPreparation(session, "Rejected replacement"); using var source = new ActionReviewViewModel(session);
        source.Present("content", replacement); var draft = source.CaptureDraft(); var first = new IOException("Actual original raw Changing failure");
        using (var hook = new HandoffNotification(review, "summary-changing", () => throw first))
        {
            var observed = Assert.Throws<IOException>(() => { if (restore) review.RestoreDraft(draft); else review.Present("content", replacement); });
            Assert.Same(first, observed); Assert.True(hook.Fired);
        }
        Assert.Equal(original.Summary, review.Summary); Assert.False(review.CanApproveCurrentAction);
        review.Present("content", replacement); Assert.Equal(replacement.Summary, review.Summary); Assert.True(review.CanApproveCurrentAction);
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task RequiredHostPreflightRefusalOrRawFailureDoesNotBeginOrRetireTheOriginalReview(bool fail)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); review.Present("content", HandoffPreparation(session)); var before = review.CaptureDraft();
        var first = new IOException("Actual source predicate failure"); ActionReviewViewModel.PresentationHandoff? receipt = null;
        if (fail) Assert.Same(first, Assert.Throws<IOException>(() => review.PresentOwned("content", HandoffPreparation(session), presentationCurrent: () => throw first)));
        else receipt = review.PresentOwned("content", HandoffPreparation(session), presentationCurrent: () => false);
        Assert.Null(receipt); HandoffFactIdentity(before, review.CaptureDraft()); Assert.True(review.CanApproveCurrentAction);
    }

    [AvaloniaTheory] [InlineData("false")] [InlineData("true")] [InlineData("throw")]
    public async Task HostPreflightOpeningNewerReviewCannotBeginOrRetireThatNewerFrame(string outcome)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); review.Present("content", HandoffPreparation(session));
        var newer = HandoffPreparation(session, "Newer actual source review"); var first = new IOException("Nested preflight source failure"); JsonObject? kept = null;
        ActionReviewViewModel.PresentationHandoff? receipt = null;
        bool Host() { review.Present("content", newer); kept = review.CaptureDraft(); if (outcome == "throw") throw first; return outcome == "true"; }
        if (outcome == "throw") Assert.Same(first, Assert.Throws<IOException>(() => review.PresentOwned("content", HandoffPreparation(session), presentationCurrent: Host)));
        else receipt = review.PresentOwned("content", HandoffPreparation(session), presentationCurrent: Host);
        Assert.Null(receipt); HandoffFactIdentity(kept!, review.CaptureDraft()); Assert.Equal(newer.Summary, review.Summary); Assert.True(review.CanApproveCurrentAction);
    }

    [AvaloniaTheory]
    [InlineData("summary-changing")] [InlineData("summary-changed")] [InlineData("status-changing")] [InlineData("status-changed")]
    public async Task ActualRequiredSourceRetirementAtEachPublicationBoundaryLeavesNoApproachableOldOrNewReview(string boundary)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); review.Present("content", HandoffPreparation(session)); review.Status = "Earlier original status";
        var current = true; using var hook = new HandoffNotification(review, boundary, () => current = false);
        var receipt = review.PresentOwned("content", HandoffPreparation(session, "Attempt A"), presentationCurrent: () => current);
        Assert.True(hook.Fired); Assert.Null(receipt); HandoffClosed(review);
    }

    [AvaloniaTheory]
    [InlineData("summary-changing")] [InlineData("summary-changed")] [InlineData("status-changing")] [InlineData("status-changed")]
    public async Task CallbackOpeningNewerFrameCannotMintOrRetireAnOldHandoff(string boundary)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); review.Present("content", HandoffPreparation(session)); review.Status = "Earlier original status";
        var newer = HandoffPreparation(session, "Newer exact candidate B"); JsonObject? kept = null;
        using var hook = new HandoffNotification(review, boundary, () => { review.Present("content", newer); kept = review.CaptureDraft(); });
        var receipt = review.PresentOwned("content", HandoffPreparation(session, "Retired candidate A"), presentationCurrent: () => true);
        Assert.True(hook.Fired); Assert.Null(receipt); HandoffFactIdentity(kept!, review.CaptureDraft());
        Assert.Equal(newer.Summary, review.Summary); Assert.True(review.CanApproveCurrentAction);
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task RawNotifierFailureMayCloseNewerCohortButNeverClearsItsBacking(bool changed)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); review.Present("content", HandoffPreparation(session));
        var newer = HandoffPreparation(session, "Retained B under failed shared cohort"); var first = new IOException("Raw notifier after actual B"); JsonObject? kept = null;
        using (var hook = new HandoffNotification(review, changed ? "summary-changed" : "summary-changing", () => { review.Present("content", newer); kept = review.CaptureDraft(); throw first; }))
            Assert.Same(first, Assert.Throws<IOException>(() => review.PresentOwned("content", HandoffPreparation(session), presentationCurrent: () => true)));
        HandoffFactIdentity(kept!, review.CaptureDraft()); Assert.Equal(newer.Summary, review.Summary);
        Assert.False(review.CanApproveCurrentAction); // The actual shared raw-failure contract closes the cohort.
        review.Present("content", newer); Assert.True(review.CanApproveCurrentAction);
    }

    [AvaloniaFact]
    public async Task HostThrowIsContainedInsideThePortAndPreservesNestedNewerCohort()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); review.Present("content", HandoffPreparation(session));
        var armed = false; var newer = HandoffPreparation(session, "Nested B from actual host predicate"); var first = new IOException("Host raw FIRST"); JsonObject? kept = null;
        using var hook = new HandoffNotification(review, "summary-changing", () => armed = true);
        bool Host()
        { if (armed) { review.Present("content", newer); kept = review.CaptureDraft(); throw first; } return true; }
        Assert.Same(first, Assert.Throws<IOException>(() => review.PresentOwned("content", HandoffPreparation(session), presentationCurrent: Host)));
        Assert.True(hook.Fired); HandoffFactIdentity(kept!, review.CaptureDraft()); Assert.True(review.CanApproveCurrentAction);
    }

    [AvaloniaFact]
    public async Task HostFailureRemainsExactFirstBeforeLaterCleanupAggregateWithoutFlattening()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); review.Present("content", HandoffPreparation(session));
        var first = new AggregateException(new IOException("Original nested host error"));
        var cleanup = new AggregateException(new IOException("Later exact cleanup error")); var armed = false;
        using var hook = new HandoffNotification(review, "summary-changing", () => armed = true);
        PropertyChangedEventHandler clearing = (_, args) => { if (armed && args.PropertyName == nameof(review.IsOpen) && !review.IsOpen) throw cleanup; };
        review.PropertyChanged += clearing;
        try
        {
            var observed = Assert.Throws<AggregateException>(() => review.PresentOwned("content", HandoffPreparation(session), presentationCurrent: () => { if (armed) throw first; return true; }));
            Assert.Equal(2, observed.InnerExceptions.Count); Assert.Same(first, observed.InnerExceptions[0]); Assert.Same(cleanup, observed.InnerExceptions[1]);
            HandoffClosed(review);
        }
        finally { review.PropertyChanged -= clearing; }
    }

    [AvaloniaFact]
    public async Task HandoffIsPureExactCandidateCurrentnessAndDoesNotInvokeHostOrMessageAuthority()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); var hostCalls = 0; var messageCalls = 0; var current = true;
        var preparation = HandoffMessage(session);
        var receipt = review.PresentOwned("community", preparation, _ => { messageCalls++; return true; }, () => { hostCalls++; return current; });
        Assert.NotNull(receipt); var calls = hostCalls; var messages = messageCalls;
        current = false; Assert.True(receipt.IsCurrent); Assert.Equal(calls, hostCalls); Assert.Equal(messages, messageCalls);
        Assert.False(review.CanApproveCurrentAction); Assert.True(messageCalls > messages); // Domain-first admission still ends with the false source; receipt ownership itself was pure.
        review.Present("content", HandoffPreparation(session)); Assert.False(receipt.IsCurrent);
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task ActualActorAbaDuringOwnedPublicationCannotReturnAHandoff(bool account)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session);
        using var hook = new HandoffNotification(review, "summary-changing", () =>
        {
            if (account) { var original = session.Account!; session.Account = original with { DisplayName = "Temporary account" }; session.Account = original; }
            else { var original = session.CurrentProfile!; session.CurrentProfile = original with { Id = Guid.NewGuid() }; session.CurrentProfile = original; }
        });
        var receipt = review.PresentOwned("content", HandoffPreparation(session), presentationCurrent: () => true);
        Assert.True(hook.Fired); Assert.Null(receipt); HandoffClosed(review);
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task ActualApprovalCapturesRequiredHostBeforeBusyAndRetainsGuardFailureWithoutJournalOrSend(bool fail)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); var armed = false; var journals = 0; var sends = 0; var first = new IOException("Original approval source predicate");
        review.PersistBeforeEffectAsync = _ => { journals++; return Task.CompletedTask; }; gateway.Route = (_, _) => { sends++; throw new InvalidOperationException("Unexpected effect"); };
        var receipt = review.PresentOwned("content", HandoffPreparation(session), presentationCurrent: () => { if (armed && fail) throw first; return !armed; });
        Assert.NotNull(receipt); armed = true; var original = review.ApproveCommand.ExecuteAsync(null); await original;
        var work = review.LastApprovalOperation!; Assert.True(work.PresentationGuardRequired); Assert.NotNull(work.PresentationCurrent);
        Assert.Equal(0, journals); Assert.Equal(0, sends); Assert.False(work.TransportEntered); Assert.Null(work.ActualFullTask);
        if (fail) { Assert.Same(first, work.GuardFailure); Assert.Same(first, work.FirstFailure); } else Assert.Null(work.GuardFailure);
        Assert.False(review.IsBusy);
    }

    [AvaloniaFact]
    public async Task DomainMessageCallbackCannotLeaveCanExecuteTrueAfterItRetiresTheOriginalHost()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); var armed = false; var current = true; var calls = 0;
        Assert.NotNull(review.PresentOwned("community", HandoffMessage(session), _ => { calls++; if (armed) current = false; return true; }, () => current));
        armed = true; Assert.False(review.CanApproveCurrentAction); Assert.True(calls > 0); Assert.False(current);
    }

    [AvaloniaTheory] [InlineData("entry")] [InlineData("pre-journal")] [InlineData("after-journal")] [InlineData("sending")]
    public async Task DomainMessageCallbackRetiringHostCannotAuthorizeTheOriginalJournalOrEffect(string boundary)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); var preparation = HandoffMessage(session);
        var armed = false; var current = true; var journals = 0; var sends = 0; var domainCalls = 0; var sendingObserved = false;
        var entered = PresentationSignal(); var release = PresentationSignal();
        review.PersistBeforeEffectAsync = _ => { journals++; if (boundary == "after-journal" && journals == 1) { entered.TrySetResult(); return release.Task; } return Task.CompletedTask; };
        gateway.Route = (_, _) => { sends++; throw new InvalidOperationException("A stale domain callback cannot authorize transport"); };
        Assert.NotNull(review.PresentOwned("community", preparation, identity =>
        { Assert.Equal(preparation.Id, identity.ActionId); domainCalls++; if (armed && (boundary != "pre-journal" || domainCalls == 2)) current = false; return true; }, () => current));
        using var hook = new HandoffNotification(review, "status-changed", () =>
        { if (review.Status == AppText.Get("ui.sending.approval.if.the.response.is.lost.check.the.receipt")) { sendingObserved = true; if (boundary == "sending") armed = true; } });
        if (boundary is "entry" or "pre-journal") armed = true;
        Task? original = null; Exception? first = null;
        try
        {
            original = review.ApproveCommand.ExecuteAsync(null);
            if (boundary == "after-journal")
            { await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); armed = true; release.TrySetResult(); }
            await original; var work = review.LastApprovalOperation!;
            Assert.True(domainCalls > 0); Assert.False(current); Assert.Equal(0, sends); Assert.False(work.TransportEntered); Assert.Null(work.SendTask);
            Assert.Equal(boundary is "entry" or "pre-journal" ? 0 : 2, journals); Assert.False(review.IsBusy);
            if (boundary != "entry") Assert.Same(original, work.ActualFullTask);
            if (boundary is "after-journal" or "sending") { Assert.NotNull(work.JournalRetirementTask); Assert.False(review.CaptureDraft()["attempted"]!.GetValue<bool>()); }
            if (boundary == "after-journal") Assert.False(sendingObserved);
            if (boundary == "sending") Assert.True(hook.Fired);
        }
        catch (Exception error) { first = error; }
        finally { release.TrySetResult(); await SettleMutation(first, original, () => { }); }
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task ActualRequiredHostLossWaitsTheOriginalSecondJournalAndNeverSends(bool sending)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); var current = true; var journals = 0; var replacements = 0; var sends = 0;
        var entered = PresentationSignal(); var release = PresentationSignal(); var retirementEntered = PresentationSignal(); var retirementRelease = PresentationSignal();
        review.PersistBeforeEffectAsync = _ => { journals++; if (journals == 1) { entered.TrySetResult(); return release.Task; } retirementEntered.TrySetResult(); return retirementRelease.Task; };
        gateway.Route = (_, _) => { sends++; throw new InvalidOperationException("Unexpected retired effect"); };
        Assert.NotNull(review.PresentOwned("content", HandoffPreparation(session), presentationCurrent: () => current));
        using var hook = new HandoffNotification(review, "status-changed", () => { if (sending) current = false; });
        Task? original = null; Exception? first = null;
        try
        {
            original = review.ApproveCommand.ExecuteAsync(null); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var work = review.LastApprovalOperation!; Assert.Same(original, work.ActualFullTask); Assert.Same(release.Task, work.JournalTask);
            review.PersistBeforeEffectAsync = _ => { replacements++; return Task.CompletedTask; };
            if (!sending) current = false;
            release.TrySetResult(); await retirementEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.False(original.IsCompleted); Assert.Same(retirementRelease.Task, work.JournalRetirementTask);
            Assert.Equal(2, journals); Assert.Equal(0, replacements); Assert.Equal(0, sends); Assert.False(work.TransportEntered);
            retirementRelease.TrySetResult(); await original;
            Assert.False(review.CaptureDraft()["attempted"]!.GetValue<bool>()); Assert.False(review.CanApproveCurrentAction); Assert.False(review.IsBusy);
            if (sending) Assert.True(hook.Fired);
        }
        catch (Exception error) { first = error; }
        finally { release.TrySetResult(); retirementRelease.TrySetResult(); await SettleMutation(first, original, () => { }); }
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task KnownNormallyReturnedReceiptKeepsOriginalTaskAndFactsAfterEphemeralHostRetires(bool message)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); var preparation = message ? HandoffMessage(session) : HandoffPreparation(session); var current = true; var sends = 0; var domainCalls = 0;
        var entered = PresentationSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var result = new ActionReceiptDto { ActionId = preparation.Id, Status = "succeeded", Message = "Known exact original effect" };
        using var reply = PresentationJson(result, PlatformJsonContext.Default.ActionReceiptDto);
        review.PersistBeforeEffectAsync = _ => Task.CompletedTask;
        gateway.Route = (request, _) => { sends++; Assert.Equal(HttpMethod.Post, request.Method); entered.TrySetResult(); return response.Task; };
        Assert.NotNull(review.PresentOwned(message ? "community" : "content", preparation,
            message ? _ => { domainCalls++; return current; } : null, () => current));
        Task? original = null; Exception? first = null;
        try
        {
            original = review.ApproveCommand.ExecuteAsync(null); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var work = review.LastApprovalOperation!;
            await WaitUntilAssignedAsync(() => work.ActualFullTask is not null && work.SendTask is not null, original);
            Assert.Same(original, work.ActualFullTask); Assert.NotNull(work.SendTask); Assert.False(original.IsCompleted);
            var originalDomainCalls = domainCalls; current = false; response.TrySetResult(reply); await original;
            Assert.Equal(1, sends); Assert.True(work.ResponseReturned); Assert.True(work.ReceiptValidated); Assert.Same(work.ReturnedReceipt, review.Receipt);
            Assert.Equal(result, review.Receipt); Assert.Equal(result.Message, review.Status); Assert.False(review.IsBusy);
            Assert.Null(work.TransportFailure); Assert.Null(work.FirstFailure); Assert.True(review.CaptureDraft()["attempted"]!.GetValue<bool>());
            Assert.Equal(originalDomainCalls, domainCalls); // No host/domain re-admission of a known normal return.
            var duplicate = review.ApproveCommand.ExecuteAsync(null); await duplicate; Assert.Equal(1, sends);
        }
        catch (Exception error) { first = error; }
        finally { response.TrySetResult(reply); await SettleMutation(first, original, () => { }); }
    }

    [AvaloniaFact]
    public async Task HostFailureAndUnsentJournalRetirementFailureRetainOriginalTaskAndConservativeDurableFacts()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); var armed = false; var journals = 0; var sends = 0;
        var hostFailure = new IOException("Original source predicate after journal"); var retirementFailure = new IOException("Original retirement journal failure");
        var entered = PresentationSignal(); var release = PresentationSignal(); JsonObject? attempted = null;
        review.PersistBeforeEffectAsync = _ =>
        { journals++; if (journals != 1) return Task.FromException(retirementFailure); attempted = review.CaptureDraft(); entered.TrySetResult(); return release.Task; };
        gateway.Route = (_, _) => { sends++; throw new InvalidOperationException("Unsent operation cannot enter transport"); };
        Assert.NotNull(review.PresentOwned("content", HandoffPreparation(session), presentationCurrent: () => { if (armed) throw hostFailure; return true; }));
        Task? original = null; Exception? first = null;
        try
        {
            original = review.ApproveCommand.ExecuteAsync(null); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var work = review.LastApprovalOperation!; armed = true; release.TrySetResult(); await original;
            Assert.Same(original, work.ActualFullTask); Assert.Same(release.Task, work.JournalTask); Assert.NotNull(work.JournalRetirementTask);
            Assert.True(work.JournalRetirementTask.IsFaulted); Assert.Same(hostFailure, work.GuardFailure); Assert.Same(hostFailure, work.FirstFailure); Assert.Same(retirementFailure, work.JournalFailure);
            Assert.Equal(2, journals); Assert.Equal(0, sends); Assert.False(work.TransportEntered); Assert.True(attempted!["attempted"]!.GetValue<bool>());
            Assert.False(review.CanApproveCurrentAction); Assert.False(review.IsBusy); // Failed persistence cannot prove durable rollback.
        }
        catch (Exception error) { first = error; }
        finally { release.TrySetResult(); await SettleMutation(first, original, () => { }); }
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task RequiredOrLegacyRestoreIsInspectableButCannotReconstructAnEphemeralHost(bool legacy)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); var preparation = HandoffPreparation(session);
        Assert.NotNull(review.PresentOwned("content", preparation, presentationCurrent: () => true)); var draft = review.CaptureDraft();
        if (legacy) draft.Remove("presentationGuardRequired");
        using var restored = new ActionReviewViewModel(session); restored.RestoreDraft(draft); var actual = restored.CaptureDraft();
        Assert.True(restored.IsOpen); Assert.Equal(preparation.Summary, restored.Summary); Assert.False(restored.CanApproveCurrentAction);
        Assert.True(actual["presentationGuardRequired"]!.GetValue<bool>()); Assert.Null(restored.LastApprovalOperation);
        foreach (var name in new[] { "preparation", "receipt", "area", "account", "idempotency", "attempted", "messageGuardRequired" }) Assert.True(JsonNode.DeepEquals(draft[name], actual[name]));
        Assert.Equal(AppText.Get("ui.action.review.source.required"), restored.Status); var requests = 0;
        gateway.Route = (_, _) => { requests++; throw new InvalidOperationException("No restored host can authorize an effect"); };
        var original = restored.ApproveCommand.ExecuteAsync(null); await original; Assert.Equal(0, requests); Assert.False(restored.IsBusy);
    }

    [AvaloniaTheory] [InlineData("unknown")] [InlineData("pending")] [InlineData("succeeded")]
    public async Task RestoredRequiredAttemptKeepsExactTokenJournalAndReceiptChecksWithoutAHost(string status)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var source = new ActionReviewViewModel(session); var preparation = HandoffPreparation(session);
        Assert.NotNull(source.PresentOwned("content", preparation, presentationCurrent: () => true)); var draft = source.CaptureDraft();
        draft["attempted"] = true; draft["receipt"] = JsonSerializer.SerializeToNode(new ActionReceiptDto { ActionId = preparation.Id, Status = status, Message = "Exact retained journal receipt" }, DraftJsonContext.Default.ActionReceiptDto);
        using var restored = new ActionReviewViewModel(session); restored.RestoreDraft(draft); HandoffFactIdentity(draft, restored.CaptureDraft());
        var reads = 0; var sends = 0; var result = new ActionReceiptDto { ActionId = preparation.Id, Status = "succeeded", Message = "Known reconciled receipt" };
        gateway.Route = (request, _) =>
        {
            if (request.Method == HttpMethod.Post) { sends++; throw new InvalidOperationException("Attempted review must never resend"); }
            reads++; Assert.Equal($"/api/v1/content/actions/{preparation.Id:D}/receipt", request.RequestUri!.AbsolutePath);
            return Task.FromResult(PresentationJson(result, PlatformJsonContext.Default.ActionReceiptDto));
        };
        if (status is "unknown" or "pending")
        {
            restored.CloseCommand.Execute(null); Assert.True(restored.IsOpen);
            Assert.Throws<InvalidDataException>(() => restored.Present("content", HandoffPreparation(session)));
        }
        Assert.False(restored.CanApproveCurrentAction); var noResend = restored.ApproveCommand.ExecuteAsync(null); await noResend;
        var original = restored.CheckReceiptCommand.ExecuteAsync(null); await original;
        Assert.Equal(1, reads); Assert.Equal(0, sends); Assert.Equal(result, restored.Receipt); Assert.Equal(result.Message, restored.Status);
        Assert.Equal(draft["idempotency"]!.GetValue<string>(), restored.CaptureDraft()["idempotency"]!.GetValue<string>());
        Assert.True(JsonNode.DeepEquals(draft["preparation"], restored.CaptureDraft()["preparation"])); Assert.False(restored.CanApproveCurrentAction);
    }

    [AvaloniaFact]
    public async Task RequiredAttemptWithoutReceiptRestoresAnInspectableUnknownAndCannotResendOrReplace()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var source = new ActionReviewViewModel(session); var preparation = HandoffPreparation(session);
        Assert.NotNull(source.PresentOwned("content", preparation, presentationCurrent: () => true)); var draft = source.CaptureDraft();
        draft["attempted"] = true; draft["receipt"] = null;
        using var restored = new ActionReviewViewModel(session); restored.RestoreDraft(draft); var actual = restored.CaptureDraft();
        Assert.True(restored.IsOpen); Assert.Equal("unknown", restored.Receipt!.Status); Assert.Equal(preparation.Id, restored.Receipt.ActionId);
        Assert.True(JsonNode.DeepEquals(draft["preparation"], actual["preparation"])); Assert.Equal(draft["idempotency"]!.GetValue<string>(), actual["idempotency"]!.GetValue<string>());
        Assert.True(actual["presentationGuardRequired"]!.GetValue<bool>()); Assert.True(actual["attempted"]!.GetValue<bool>());
        var calls = 0; gateway.Route = (_, _) => { calls++; throw new InvalidOperationException("Unknown attempt cannot send"); };
        var original = restored.ApproveCommand.ExecuteAsync(null); await original; restored.CloseCommand.Execute(null);
        Assert.Equal(0, calls); Assert.True(restored.IsOpen); Assert.False(restored.CanApproveCurrentAction);
        Assert.Throws<InvalidDataException>(() => restored.Present("content", HandoffPreparation(session)));
    }
}

// This additional partial declaration preserves the separately accepted callee
// fixture prefix byte-for-byte and adds actual product public-command coverage.
public sealed partial class CloudSessionTests
{
    private static readonly string[] HandoffCallerNames =
    ["community-group", "community-post", "community-message", "market-publication", "haven-publication", "market-enquiry", "haven-enquiry", "market-reply", "haven-reply", "assistant-proposal", "assistant-equipment"];
    public static IEnumerable<object[]> HandoffCallerCases() => HandoffCallerNames.Select(name => new object[] { name });
    public static IEnumerable<object[]> HandoffCallerObserverCases() => HandoffCallerNames.SelectMany(name => new[] { new object[] { name, false }, new object[] { name, true } });
    private sealed class HandoffCallerCase(ConnectedFeatureViewModel feature) : IDisposable
    {
        internal ConnectedFeatureViewModel Feature { get; } = feature;
        internal required PreparedActionDto Preparation { get; init; }
        internal required Func<Task> Submit { get; init; }
        internal required Action Retire { get; init; }
        internal string? Path { get; init; }
        internal bool IsMessage { get; init; }
        public void Dispose() => Feature.Dispose();
    }
    private static void HandoffSetupFailure(ConnectedFeatureViewModel feature, Exception first)
    {
        var failures = new Innvt.Framework.Avalonia.Presentation.PresentationCleanup(first);
        failures.Attempt(feature.Dispose); failures.ThrowIfFailed();
    }
    private async Task<HandoffCallerCase> HandoffCallerAsync(string name, CloudSessionViewModel session, ActionReviewViewModel review, Gateway gateway)
    {
        var preparation = HandoffPreparation(session);
        if (name.StartsWith("community-", StringComparison.Ordinal))
        {
            var grove = GroveEditor(session, review);
            try
            {
                if (name == "community-message")
                {
                    var recipient = Guid.NewGuid(); grove.Conversation = new(recipient, "Synthetic consenting peer", "granted", null); grove.MessageBody = "original";
                    preparation = GroveMessageAction(session, recipient);
                    return new(grove) { Preparation = preparation, Submit = () => grove.PrepareMessageCommand.ExecuteAsync(null), Path = "/api/v1/community/messages/prepare", IsMessage = true,
                        Retire = () => MutationAba(grove.MessageBody, "Later explicit draft", value => grove.MessageBody = value) };
                }
                GroveDestination(grove, session); var group = grove.Group!;
                if (name == "community-group")
                    return new(grove) { Preparation = preparation with { CapabilityId = "community.group.publish", ResourceId = group.Id, ResourceRevision = group.Revision },
                        Submit = () => grove.PrepareGroupCommand.ExecuteAsync(null), Path = $"/api/v1/community/groups/{group.Id:D}/prepare-publication", Retire = () => grove.DiscardPostCommand.Execute(null) };
                grove.PostBody = "original"; var saved = GrovePost(grove, session, "original");
                gateway.Route = (_, _) => Task.FromResult(PresentationJson(saved, PlatformJsonContext.Default.PostDto));
                var originalSave = grove.SavePostDraftCommand.ExecuteAsync(null); await originalSave;
                return new(grove) { Preparation = preparation with { CapabilityId = "community.post.publish", ResourceId = saved.Id, ResourceRevision = saved.Revision },
                    Submit = () => grove.PreparePostCommand.ExecuteAsync(null), Path = $"/api/v1/community/posts/{saved.Id:D}/prepare-publication", Retire = () => grove.DiscardPostCommand.Execute(null) };
            }
            catch (Exception first) { HandoffSetupFailure(grove, first); throw; }
        }
        if (name.StartsWith("assistant-", StringComparison.Ordinal))
        {
            var editor = AssistantMemoryEditor(session, review);
            try
            {
                if (name == "assistant-proposal")
                {
                    editor.Prompt = "Original source prompt"; editor.Proposal = preparation;
                    return new(editor) { Preparation = preparation,
                        Submit = () => { editor.ReviewProposalCommand.Execute(null); return Task.CompletedTask; }, // Actual synchronous public command; no invented producer Task.
                        Retire = () => editor.ClearDraftCommand.Execute(null) };
                }
                var selected = ConnectorSelectionFixture(editor);
                return new(editor) { Preparation = preparation with { CapabilityId = "integration.command", ResourceId = selected.A.Id, ResourceRevision = selected.A.Revision },
                    Submit = () => editor.PrepareEquipmentCommandCommand.ExecuteAsync(null), Path = ConnectorSelectionPath("prepare-command", selected.A.Id),
                    Retire = () => { editor.Connector = selected.B; editor.Connector = selected.A; } };
            }
            catch (Exception first) { HandoffSetupFailure(editor, first); throw; }
        }
        var market = name.StartsWith("market-", StringComparison.Ordinal); var discovery = market ? MarketEditor(session, review) : HavenEditor(session, review);
        try
        {
            var id = Guid.NewGuid(); var other = Guid.NewGuid(); var actor = session.CurrentProfile!.Id;
            discovery.Listing = market ? MarketReturned(session) with { Id = id, Revision = 7 } : null;
            discovery.Place = market ? null : HavenReturned(session) with { Id = id, Revision = 7 };
            preparation = preparation with { CapabilityId = market ? "market.fixture.publish" : "haven.fixture.publish", ResourceId = id, ResourceRevision = 7 };
            if (name.EndsWith("publication", StringComparison.Ordinal))
            {
                discovery.EditSelectedCommand.Execute(null); Assert.False(discovery.HasDraft);
                return new(discovery) { Preparation = preparation, Submit = () => discovery.PreparePublicationCommand.ExecuteAsync(null),
                    Path = $"/api/v1/app-services/{(market ? "listings" : "places")}/{id:D}/prepare-publication", Retire = () => discovery.DiscardDraftCommand.Execute(null) };
            }
            if (name.EndsWith("enquiry", StringComparison.Ordinal))
            {
                discovery.EnquiryBody = "Original exact enquiry";
                return new(discovery) { Preparation = preparation, Submit = () => discovery.PrepareEnquiryCommand.ExecuteAsync(null),
                    Path = $"/api/v1/app-services/{(market ? "listings" : "places")}/{id:D}/prepare-enquiry", Retire = () => MutationAba(discovery.EnquiryBody, "Later enquiry", value => discovery.EnquiryBody = value) };
            }
            discovery.Enquiry = market ? new(id, other, actor, other, "Original incoming", "sent", ConnectedReadTime) : null;
            discovery.PlaceEnquiry = market ? null : new(id, other, actor, other, "Original incoming", "sent", ConnectedReadTime);
            discovery.ReplyBody = "Original exact reply";
            return new(discovery) { Preparation = preparation, Submit = () => discovery.PrepareReplyCommand.ExecuteAsync(null),
                Path = $"/api/v1/app-services/{(market ? "enquiries" : "place-enquiries")}/{id:D}/prepare-reply", Retire = () => MutationAba(discovery.ReplyBody, "Later reply", value => discovery.ReplyBody = value) };
        }
        catch (Exception first) { HandoffSetupFailure(discovery, first); throw; }
    }
    private static void HandoffCallerPolicy(CloudSessionViewModel session) => session.Account = session.Account! with
    { AgeBand = "adult", FamilyPolicy = session.Policy with { IsMinor = false, CanMessage = true, CanControlEquipment = true } };
    private static void HandoffCallerRoute(Gateway gateway, HandoffCallerCase caller, Action entered) => gateway.Route = (request, _) =>
    {
        entered(); Assert.Equal(HttpMethod.Post, request.Method); Assert.Equal(caller.Path, request.RequestUri!.AbsolutePath);
        return Task.FromResult(PresentationJson(caller.Preparation, PlatformJsonContext.Default.PreparedActionDto));
    };

    [AvaloniaTheory] [MemberData(nameof(HandoffCallerCases))]
    public async Task ActualEightOwnedCallerSitesKeepCurrentPositiveAndExactNormalPreparation(string name)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway); HandoffCallerPolicy(session);
        using var review = new ActionReviewViewModel(session); using var caller = await HandoffCallerAsync(name, session, review, gateway);
        var calls = 0; HandoffCallerRoute(gateway, caller, () => calls++);
        var original = caller.Submit(); await original;
        Assert.Equal(caller.Path is null ? 0 : 1, calls); Assert.True(review.IsOpen); Assert.True(review.CanApproveCurrentAction); Assert.False(caller.Feature.IsBusy);
        Assert.Equal(caller.Preparation.Id, Guid.Parse(review.CaptureDraft()["preparation"]!["id"]!.GetValue<string>())); Assert.True(review.CaptureDraft()["presentationGuardRequired"]!.GetValue<bool>());
        if (caller.IsMessage) Assert.True(((Aquavelle.UI.Features.Community.CommunityViewModel)caller.Feature).CanApproveMessage);
    }

    [AvaloniaTheory] [MemberData(nameof(HandoffCallerObserverCases))]
    public async Task ActualCallerInputAbaOrDiscardInsideReviewChangingOrChangedCannotLeaveAnApprovableHandoff(string name, bool changed)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway); HandoffCallerPolicy(session);
        using var review = new ActionReviewViewModel(session); using var caller = await HandoffCallerAsync(name, session, review, gateway);
        var calls = 0; HandoffCallerRoute(gateway, caller, () => calls++);
        using var hook = new HandoffNotification(review, changed ? "summary-changed" : "summary-changing", caller.Retire);
        Task? original = null; Exception? first = null;
        try { original = caller.Submit(); await original; Assert.True(hook.Fired); Assert.Equal(caller.Path is null ? 0 : 1, calls); HandoffClosed(review); Assert.False(caller.Feature.IsBusy); }
        catch (Exception error) { first = error; }
        finally { await SettleMutation(first, original, () => { }); }
    }

    [AvaloniaTheory] [MemberData(nameof(HandoffCallerCases))]
    public async Task ActualCallerRetirementAfterHandoffBlocksApprovalWithoutChangingTheOriginalTaskOrSending(string name)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway); HandoffCallerPolicy(session);
        using var review = new ActionReviewViewModel(session); using var caller = await HandoffCallerAsync(name, session, review, gateway);
        var calls = 0; var journals = 0; HandoffCallerRoute(gateway, caller, () => calls++); review.PersistBeforeEffectAsync = _ => { journals++; return Task.CompletedTask; };
        var original = caller.Submit(); await original; Assert.True(review.CanApproveCurrentAction); caller.Retire();
        Assert.False(review.CanApproveCurrentAction); var approval = review.ApproveCommand.ExecuteAsync(null); await approval;
        Assert.Equal(caller.Path is null ? 0 : 1, calls); Assert.Equal(0, journals); Assert.False(review.IsBusy); Assert.True(original.IsCompletedSuccessfully);
    }

    [AvaloniaTheory] [MemberData(nameof(HandoffCallerCases))]
    public async Task ActualCallerCannotReplaceAReentrantNewerReviewEvenWhenItsOwnInputsRemainCurrent(string name)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway); HandoffCallerPolicy(session);
        using var review = new ActionReviewViewModel(session); using var caller = await HandoffCallerAsync(name, session, review, gateway);
        var newer = HandoffPreparation(session, "Newer actual B"); var calls = 0; HandoffCallerRoute(gateway, caller, () => calls++);
        using (var hook = new HandoffNotification(review, "summary-changed", () => review.Present("content", newer)))
        { var original = caller.Submit(); await original; Assert.True(hook.Fired); }
        Assert.Equal(newer.Summary, review.Summary); Assert.True(review.CanApproveCurrentAction); Assert.Equal(caller.Path is null ? 0 : 1, calls);
        if (caller.IsMessage)
        {
            // A public standalone re-presentation observes any wrongly cached A host
            // binding without reflection, installing a private result or sending an effect.
            review.Present("community", caller.Preparation);
            Assert.False(((Aquavelle.UI.Features.Community.CommunityViewModel)caller.Feature).CanApproveMessage);
        }
    }

    [AvaloniaTheory] [InlineData("summary-changing")] [InlineData("summary-changed")] [InlineData("status-changing")] [InlineData("status-changed")]
    public async Task ActualMessageCannotInstallABindingAfterAnyRefusedOrReplacedCalleeHandoff(string boundary)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway); HandoffCallerPolicy(session);
        using var review = new ActionReviewViewModel(session); using var caller = await HandoffCallerAsync("community-message", session, review, gateway); var grove = (Aquavelle.UI.Features.Community.CommunityViewModel)caller.Feature;
        var newer = HandoffPreparation(session, "Actual later B"); var calls = 0; HandoffCallerRoute(gateway, caller, () => calls++); review.Status = "Earlier callee status";
        using (var hook = new HandoffNotification(review, boundary, () => review.Present("content", newer)))
        { var original = caller.Submit(); await original; Assert.True(hook.Fired); }
        var work = Assert.Single(grove.CommunitySubmissions); Assert.True(work.ReturnObserved); Assert.Equal(1, calls); Assert.Equal(newer.Summary, review.Summary);
        review.Present("community", caller.Preparation); Assert.False(grove.CanApproveMessage); Assert.Null(work.FirstFailure);
    }

    [AvaloniaTheory] [InlineData(0)] [InlineData(1)] [InlineData(2)]
    public async Task ActualMessagePostBindingNotificationsStopAtExactNewerReviewAndRetainTheOriginalProducer(int notification)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway); HandoffCallerPolicy(session);
        using var review = new ActionReviewViewModel(session); using var caller = await HandoffCallerAsync("community-message", session, review, gateway); var grove = (Aquavelle.UI.Features.Community.CommunityViewModel)caller.Feature;
        var newer = HandoffPreparation(session, "B opened by the actual binding notification"); HandoffCallerRoute(gateway, caller, () => { });
        var armed = false; var fired = false; var commandCount = 0; var reviewCount = 0; (int Command, int Review)? afterB = null, beforeCleanup = null;
        void OpenB() { if (!armed || fired) return; fired = true; review.Present("content", newer); afterB = (commandCount, reviewCount); }
        PropertyChangedEventHandler community = (_, args) => { if (notification == 0 && args.PropertyName == nameof(grove.CanApproveMessage)) OpenB(); };
        EventHandler command = (_, _) => { commandCount++; if (notification == 1) OpenB(); };
        PropertyChangedEventHandler callee = (_, args) =>
        {
            if (args.PropertyName == nameof(review.CanApproveCurrentAction)) { reviewCount++; if (notification == 2) OpenB(); }
            if (args.PropertyName == nameof(review.Status) && review.CurrentMessageReview?.ActionId == caller.Preparation.Id) armed = true;
        };
        PropertyChangingEventHandler busy = (_, args) => { if (fired && args.PropertyName == nameof(grove.IsBusy) && grove.IsBusy) beforeCleanup = (commandCount, reviewCount); };
        grove.PropertyChanged += community; grove.ApproveMessageCommand.CanExecuteChanged += command; review.PropertyChanged += callee; grove.PropertyChanging += busy;
        Task? original = null; Exception? first = null;
        try
        {
            original = caller.Submit(); await original; var work = Assert.Single(grove.CommunitySubmissions);
            Assert.True(fired); Assert.NotNull(afterB); Assert.Equal(afterB, beforeCleanup); Assert.Equal(newer.Summary, review.Summary);
            Assert.Same(original, work.ProducerTask); Assert.Same(original, work.Action.ActualFullTask); Assert.True(work.ReturnObserved); Assert.Null(work.FirstFailure); Assert.False(grove.IsBusy);
        }
        catch (Exception error) { first = error; }
        finally { await SettleMutation(first, original, () => { grove.PropertyChanged -= community; grove.ApproveMessageCommand.CanExecuteChanged -= command; review.PropertyChanged -= callee; grove.PropertyChanging -= busy; }); }
    }

    [AvaloniaFact]
    public async Task ActualMessageBindingObserverFailureRetainsKnownPreparationAndOriginalRawFirstWithoutAnEffect()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway); HandoffCallerPolicy(session);
        using var review = new ActionReviewViewModel(session); using var caller = await HandoffCallerAsync("community-message", session, review, gateway); var grove = (Aquavelle.UI.Features.Community.CommunityViewModel)caller.Feature;
        var armed = false; var fired = false; var firstFailure = new IOException("Actual message binding observer FIRST"); var calls = 0; HandoffCallerRoute(gateway, caller, () => calls++);
        PropertyChangedEventHandler callee = (_, args) => { if (args.PropertyName == nameof(review.Status) && review.CurrentMessageReview?.ActionId == caller.Preparation.Id) armed = true; };
        PropertyChangedEventHandler community = (_, args) => { if (armed && !fired && args.PropertyName == nameof(grove.CanApproveMessage)) { fired = true; throw firstFailure; } };
        review.PropertyChanged += callee; grove.PropertyChanged += community; Task? original = null; Exception? first = null;
        try
        {
            original = caller.Submit(); await original; var work = Assert.Single(grove.CommunitySubmissions);
            Assert.True(fired); Assert.True(work.ReturnObserved); Assert.Same(firstFailure, work.FirstFailure); Assert.Same(firstFailure, work.Action.FirstFailure);
            Assert.Same(original, work.ProducerTask); Assert.Same(original, work.Action.ActualFullTask); Assert.Equal(1, calls); Assert.True(review.IsOpen); Assert.Equal(caller.Preparation.Id, review.CurrentMessageReview!.ActionId);
            Assert.False(grove.IsBusy); Assert.False(review.CaptureDraft()["attempted"]!.GetValue<bool>());
        }
        catch (Exception error) { first = error; }
        finally { await SettleMutation(first, original, () => { review.PropertyChanged -= callee; grove.PropertyChanged -= community; }); }
    }

    [AvaloniaTheory]
    [InlineData("market-enquiry", false)] [InlineData("market-enquiry", true)]
    [InlineData("community-message", false)] [InlineData("community-message", true)]
    [InlineData("assistant-equipment", false)] [InlineData("assistant-equipment", true)]
    public async Task ActualCallerRetirementBeforeSendJoinsUnsentJournalWhileKnownNormalSendReturnsRemainKnown(string name, bool knownReturn)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway); HandoffCallerPolicy(session);
        using var review = new ActionReviewViewModel(session); using var caller = await HandoffCallerAsync(name, session, review, gateway); HandoffCallerRoute(gateway, caller, () => { });
        var prepare = caller.Submit(); await prepare; Assert.True(review.CanApproveCurrentAction);
        var entered = PresentationSignal(); var release = PresentationSignal(); var retirementEntered = PresentationSignal(); var retirementRelease = PresentationSignal();
        var journals = 0; var sends = 0; var result = new ActionReceiptDto { ActionId = caller.Preparation.Id, Status = "succeeded", Message = "Known normally returned original receipt" };
        using var reply = PresentationJson(result, PlatformJsonContext.Default.ActionReceiptDto);
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        review.PersistBeforeEffectAsync = _ => { journals++; if (knownReturn) return Task.CompletedTask; if (journals == 1) { entered.TrySetResult(); return release.Task; } retirementEntered.TrySetResult(); return retirementRelease.Task; };
        gateway.Route = (request, _) => { sends++; Assert.Equal(HttpMethod.Post, request.Method); Assert.EndsWith("/execute", request.RequestUri!.AbsolutePath); entered.TrySetResult(); return response.Task; };
        Task? original = null; Exception? first = null;
        try
        {
            original = review.ApproveCommand.ExecuteAsync(null); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var work = review.LastApprovalOperation!;
            await WaitUntilAssignedAsync(() => work.ActualFullTask is not null, original);
            Assert.Same(original, work.ActualFullTask); caller.Retire();
            if (knownReturn)
            {
                response.TrySetResult(reply); await original;
                Assert.Equal(1, sends); Assert.True(work.ResponseReturned); Assert.True(work.ReceiptValidated); Assert.Same(work.ReturnedReceipt, review.Receipt); Assert.Equal(result, review.Receipt); Assert.Null(work.TransportFailure);
            }
            else
            {
                release.TrySetResult(); await retirementEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
                Assert.False(original.IsCompleted); Assert.Same(retirementRelease.Task, work.JournalRetirementTask); Assert.Equal(0, sends);
                retirementRelease.TrySetResult(); await original; Assert.Equal(2, journals); Assert.False(review.CanApproveCurrentAction); Assert.False(review.CaptureDraft()["attempted"]!.GetValue<bool>());
            }
            Assert.False(review.IsBusy); Assert.True(prepare.IsCompletedSuccessfully);
        }
        catch (Exception error) { first = error; }
        finally { release.TrySetResult(); retirementRelease.TrySetResult(); response.TrySetResult(reply); await SettleMutation(first, original, () => { }); }
    }
}
