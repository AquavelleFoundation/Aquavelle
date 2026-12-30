// SPDX-License-Identifier: MPL-2.0
using Avalonia.Headless.XUnit;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Net;
using System.Text.Json;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Recovery;
using Aquavelle.UI.Shell;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Features.Connected;

// Real command/PlatformClient boundaries with isolated synthetic actors and fake HTTP only.
// These authored cases are UNRUN; no actual operator effect, native or persistent recovery proof.
public sealed partial class CloudSessionTests
{
    [AvaloniaFact]
    public void ModerationRawCopiesNullWhitespaceIncompleteUtf16AndOwnedMembers()
    {
        var choices = new string?[] { null, " approved " }; var id = Guid.NewGuid();
        var proof = new[] { new ModerationProofRawFact(id, Guid.Empty, "\ud800", null, default, null, true) };
        var raw = ModerationRaw(null, " \ud800 ", choices, proof);
        choices[1] = "changed"; proof[0] = proof[0] with { Accepted = false };
        Assert.Null(raw.Decision); Assert.Equal(" \ud800 ", raw.Reason);
        Assert.Equal(" approved ", raw.Decisions[1]); Assert.True(Assert.Single(raw.Proof).Accepted);
        Assert.Equal("\ud800", raw.Proof[0].Kind); Assert.Null(raw.Proof[0].Description);
        Assert.Throws<NotSupportedException>(() => ((IList<string?>)raw.Decisions)[0] = "replace");
        Assert.Throws<NotSupportedException>(() => ((IList<ModerationProofRawFact>)raw.Proof).Clear());
    }

    [AvaloniaTheory]
    [InlineData("field")] [InlineData("aggregate")] [InlineData("choices")] [InlineData("proof")]
    public void ModerationRawRefusesUnboundedInputWithoutTruncation(string limit)
    {
        var text = new string('x', RawFormSnapshotLimits.MaximumFieldCodeUnits);
        var proof = new ModerationProofRawFact(Guid.NewGuid(), Guid.NewGuid(), "kind", "proof", default, null, true);
        Assert.Throws<ArgumentException>(() => limit switch
        {
            "field" => ModerationRaw(null, text + "x"),
            "aggregate" => ModerationRaw(text, text, ["extra"]),
            "choices" => ModerationRaw(null, null, Enumerable.Repeat<string?>("", ModerationReviewRawForm.MaximumMembers + 1)),
            _ => ModerationRaw(null, null, [], Enumerable.Repeat(proof, ModerationReviewRawForm.MaximumMembers + 1))
        });
        Assert.Equal(RawFormSnapshotLimits.MaximumFieldCodeUnits, text.Length);
    }

    [AvaloniaTheory]
    [InlineData("documents")] [InlineData("guardian-verifications")] [InlineData("listings")]
    public async Task ModerationThreeRoutesFreezeRawAndRequestBeforeBusy(string kind)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var vm = new ModerationViewModel(session, new NoPlayback()); var row = ModerationLoad(vm, kind, session);
        JsonElement body = default; string? path = null; var sends = 0;
        http.Route = (request, ct) => ModerationPost(request) ? Reply(request, ct) : null;
        async Task<HttpResponseMessage> Reply(HttpRequestMessage request, CancellationToken ct)
        { sends++; path = request.RequestUri!.AbsolutePath; body = await ModerationBody(request, ct); return ModerationReply(kind, row.Id); }
        PropertyChangedEventHandler busy = (_, args) =>
        {
            if (args.PropertyName != nameof(vm.IsBusy) || !vm.IsBusy) return;
            var work = Assert.IsType<ModerationViewModel.ReviewWork>(vm.LastReviewWork);
            Assert.NotNull(work.ProducerTask); Assert.NotNull(work.Request);
            Assert.Equal("approved", work.Raw.Decision); Assert.Equal("Original reason", work.Raw.Reason);
            vm.Decision = "rejected"; vm.Reason = "Later reason";
            if (kind == "listings") vm.ListingProof[0].Accepted = false;
        };
        vm.PropertyChanged += busy;
        try { var actual = vm.SubmitReviewCommand.ExecuteAsync(null); await actual; ModerationCompleted(vm.LastReviewWork!, actual, session, kind); }
        finally { vm.PropertyChanged -= busy; }
        Assert.Equal(1, sends); Assert.Equal(ModerationPath(row), path);
        Assert.Equal("approved", body.GetProperty("decision").GetString()); Assert.Equal("Original reason", body.GetProperty("reason").GetString());
        if (kind == "listings")
        { Assert.Equal("policy-original", body.GetProperty("policyId").GetString()); Assert.Equal(vm.LastReviewWork!.Raw.Proof[0].Id, body.GetProperty("acceptedEvidenceIds")[0].GetGuid()); }
        Assert.Same(row, vm.Selected); Assert.Equal("Later reason", vm.Reason); Assert.Equal("rejected", vm.Decision);
    }

    [AvaloniaTheory]
    [InlineData("documents", false)] [InlineData("documents", true)]
    [InlineData("guardian-verifications", false)] [InlineData("guardian-verifications", true)]
    [InlineData("listings", false)] [InlineData("listings", true)]
    public async Task ModerationBusySelectionChangeAndABAUseOnlyClickedReview(string kind, bool backToA)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var vm = new ModerationViewModel(session, new NoPlayback()); var a = ModerationLoad(vm, kind, session); var b = ModerationRowFor(kind); vm.Rows.Add(b);
        string? path = null; var sends = 0;
        http.Route = (request, _) => { if (!ModerationPost(request)) return null; sends++; path = request.RequestUri!.AbsolutePath; return Task.FromResult(ModerationReply(kind, a.Id)); };
        PropertyChangedEventHandler busy = (_, args) =>
        { if (args.PropertyName == nameof(vm.IsBusy) && vm.IsBusy) { vm.Selected = b; if (backToA) vm.Selected = a; vm.Reason = "Later selected input"; } };
        vm.PropertyChanged += busy;
        try { await vm.SubmitReviewCommand.ExecuteAsync(null); }
        finally { vm.PropertyChanged -= busy; }
        Assert.Equal(1, sends); Assert.Equal(ModerationPath(a), path); Assert.Same(a, vm.LastReviewWork!.Row);
        Assert.Same(backToA ? a : b, vm.Selected); Assert.Equal("Later selected input", vm.Reason); Assert.Equal(2, vm.Rows.Count);
        Assert.True(vm.LastReviewWork.ReturnObserved); Assert.Null(vm.LastReviewWork.FirstFailure);
    }

    [AvaloniaTheory]
    [InlineData("documents", false)] [InlineData("documents", true)]
    [InlineData("guardian-verifications", false)] [InlineData("guardian-verifications", true)]
    [InlineData("listings", false)] [InlineData("listings", true)]
    public async Task ModerationPendingSendPreservesLaterReasonOrSelectionABA(string kind, bool selection)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var vm = new ModerationViewModel(session, new NoPlayback()); var a = ModerationLoad(vm, kind, session); var b = ModerationRowFor(kind); vm.Rows.Add(b);
        var entered = ModerationSignal(); var response = ModerationResponseSignal(); var sends = 0;
        http.Route = (request, _) => { if (!ModerationPost(request)) return null; sends++; entered.TrySetResult(); return response.Task; };
        var actual = vm.SubmitReviewCommand.ExecuteAsync(null);
        try
        {
            await ModerationWait(entered.Task); var work = vm.LastReviewWork!;
            await WaitUntilAssignedAsync(() => work.ProducerTask is not null && work.SendTask is not null, actual);
            Assert.Same(actual, work.ProducerTask); Assert.NotNull(work.SendTask); Assert.False(work.SendTask.IsCompleted);
            if (selection) { vm.Selected = b; vm.Selected = a; } vm.Reason = "New raw reason";
            response.TrySetResult(ModerationReply(kind, a.Id)); await actual;
            ModerationCompleted(work, actual, session, kind); Assert.Same(a, vm.Selected); Assert.Equal("New raw reason", vm.Reason);
            Assert.Equal(2, vm.Rows.Count); Assert.Equal(1, sends); Assert.Equal("Original reason", work.Raw.Reason);
        }
        finally { response.TrySetCanceled(TestContext.Current.CancellationToken); await actual; }
    }

    [AvaloniaTheory]
    [InlineData("member-aba")] [InlineData("collection-aba")] [InlineData("policy-aba")] [InlineData("failed-member")]
    public async Task ModerationProofAndPolicyABAAttemptsFenceOriginalResult(string change)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var vm = new ModerationViewModel(session, new NoPlayback()); var row = ModerationLoad(vm, "listings", session);
        var entered = ModerationSignal(); var response = ModerationResponseSignal(); ListingEligibilityReviewInput? sent = null;
        http.Route = (request, ct) => ModerationPost(request) ? Reply(request, ct) : null;
        async Task<HttpResponseMessage> Reply(HttpRequestMessage request, CancellationToken ct)
        { sent = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.ListingEligibilityReviewInput); entered.TrySetResult(); return await response.Task; }
        var actual = vm.SubmitReviewCommand.ExecuteAsync(null);
        try
        {
            await ModerationWait(entered.Task); var work = vm.LastReviewWork!; var input = vm.ReviewInputVersion;
            if (change == "member-aba") { vm.ListingProof[0].Accepted = false; vm.ListingProof[0].Accepted = true; }
            else if (change == "collection-aba") { var item = vm.ListingProof[0]; vm.ListingProof.Remove(item); vm.ListingProof.Add(item); }
            else if (change == "policy-aba") { var policy = vm.ListingEligibility!; vm.ListingEligibility = policy with { PolicyVersion = "new" }; vm.ListingEligibility = policy; }
            else
            {
                var member = vm.ListingProof[0]; var failure = new IOException("Borrowed proof prewrite failed");
                PropertyChangingEventHandler changing = (_, args) => { if (args.PropertyName == nameof(member.Accepted)) throw failure; };
                member.PropertyChanging += changing;
                try { Assert.Same(failure, Assert.Throws<IOException>(() => member.Accepted = false)); }
                finally { member.PropertyChanging -= changing; }
                Assert.True(member.Accepted); // Attempt changed the epoch even though backing state did not change.
            }
            Assert.True(vm.ReviewInputVersion > input); response.TrySetResult(ModerationReply("listings", row.Id)); await actual;
            Assert.True(work.ReturnObserved); Assert.Same(row, vm.Selected); Assert.Same(row, Assert.Single(vm.Rows));
            Assert.Equal("policy-original", sent!.PolicyId); Assert.Equal(new[] { work.Raw.Proof[0].Id }, sent.AcceptedEvidenceIds); Assert.True(vm.ListingProof[0].Accepted);
        }
        finally { response.TrySetCanceled(TestContext.Current.CancellationToken); await actual; }
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task ModerationRemovalCallbackCannotClearLaterSelectionOrABA(bool backToA)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var vm = new ModerationViewModel(session, new NoPlayback()); var a = ModerationLoad(vm, "documents", session); var b = ModerationRowFor("documents"); vm.Rows.Add(b);
        http.Route = (request, _) => ModerationPost(request) ? Task.FromResult(ModerationReply("documents", a.Id)) : null;
        NotifyCollectionChangedEventHandler removed = (_, args) =>
        { if (args.Action == NotifyCollectionChangedAction.Remove) { Assert.Same(a, Assert.Single(args.OldItems!.Cast<object>())); Assert.True(vm.LastReviewWork!.ReturnObserved); vm.Selected = b; if (backToA) vm.Selected = a; vm.Reason = "Removal callback input"; } };
        vm.Rows.CollectionChanged += removed;
        try { await vm.SubmitReviewCommand.ExecuteAsync(null); }
        finally { vm.Rows.CollectionChanged -= removed; }
        Assert.Same(b, Assert.Single(vm.Rows)); Assert.Same(backToA ? a : b, vm.Selected); Assert.Equal("Removal callback input", vm.Reason);
    }

    [AvaloniaTheory]
    [InlineData("reason")] [InlineData("selection-aba")]
    public async Task ModerationAutomaticClearPrewriteCallbackCannotOverwriteNewInput(string change)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var vm = new ModerationViewModel(session, new NoPlayback()); var a = ModerationLoad(vm, "documents", session); var b = ModerationRowFor("documents"); vm.Rows.Add(b); var once = false;
        http.Route = (request, _) => ModerationPost(request) ? Task.FromResult(ModerationReply("documents", a.Id)) : null;
        PropertyChangingEventHandler before = (_, args) =>
        {
            if (once || args.PropertyName != nameof(vm.Selected)) return; once = true;
            Assert.True(vm.LastReviewWork!.ReturnObserved);
            if (change == "selection-aba") { vm.Selected = b; vm.Selected = a; } vm.Reason = "Prewrite callback input";
        };
        vm.PropertyChanging += before;
        try { await vm.SubmitReviewCommand.ExecuteAsync(null); }
        finally { vm.PropertyChanging -= before; }
        Assert.True(once); Assert.Same(a, vm.Selected); Assert.Equal("Prewrite callback input", vm.Reason); Assert.Same(b, Assert.Single(vm.Rows));
    }

    [AvaloniaFact]
    public async Task ModerationOriginalReferenceRemovalLeavesValueEqualReplacement()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var vm = new ModerationViewModel(session, new NoPlayback()); var row = ModerationLoad(vm, "documents", session); var clone = row with { };
        vm.Rows.Insert(0, clone); Assert.Equal(row, clone); Assert.NotSame(row, clone);
        http.Route = (request, _) => ModerationPost(request) ? Task.FromResult(ModerationReply("documents", row.Id)) : null;
        await vm.SubmitReviewCommand.ExecuteAsync(null); Assert.Same(clone, Assert.Single(vm.Rows)); Assert.Null(vm.Selected);
        Assert.True(vm.LastReviewWork!.ReturnObserved); Assert.Null(vm.LastReviewWork.FirstFailure);
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task ModerationBusyActorOrPrivateScopeChangeRefusesOriginalTransport(bool switchProfile)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var vm = new ModerationViewModel(session, new NoPlayback()); ModerationLoad(vm, "documents", session); var sends = 0;
        http.Route = (request, _) => { if (ModerationPost(request)) sends++; return null; };
        PropertyChangedEventHandler busy = (_, args) =>
        { if (args.PropertyName == nameof(vm.IsBusy) && vm.IsBusy) { if (switchProfile) session.ProfileChoice = session.Profiles[1]; else vm.ClearPrivateContext(); } };
        vm.PropertyChanged += busy;
        try { await vm.SubmitReviewCommand.ExecuteAsync(null); }
        finally { vm.PropertyChanged -= busy; }
        var work = vm.LastReviewWork!; Assert.Equal(0, sends); Assert.NotNull(work.FirstFailure); Assert.Null(work.SendTask); Assert.False(work.ReturnObserved);
        Assert.Null(vm.Selected); Assert.Equal("", vm.Reason); Assert.Equal("Original reason", work.Raw.Reason);
    }

    [AvaloniaTheory]
    [InlineData("generic")] [InlineData("argument")] [InlineData("cancellation")] [InlineData("stop")]
    public async Task ModerationKnownReturnPrecedesPublicationFaultOrStop(string failure)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var vm = new ModerationViewModel(session, new NoPlayback()); var row = ModerationLoad(vm, "guardian-verifications", session);
        var first = failure == "argument" ? new ArgumentException("Presentation argument") : failure == "cancellation" ? new OperationCanceledException("Presentation cancelled") : (Exception)new InvalidOperationException("Presentation failed");
        Task? stop = null; var cleanup = new PresentationCleanup();
        http.Route = (request, _) => ModerationPost(request) ? Task.FromResult(ModerationReply("guardian-verifications", row.Id)) : null;
        NotifyCollectionChangedEventHandler removed = (_, args) =>
        {
            if (args.Action != NotifyCollectionChangedAction.Remove) return;
            var work = vm.LastReviewWork!; Assert.True(work.ReturnObserved); Assert.IsType<GuardianVerificationDto>(work.ReturnedDto);
            if (failure == "stop") stop = vm.BeginStop(cleanup); else throw first;
        };
        vm.Rows.CollectionChanged += removed;
        try { await vm.SubmitReviewCommand.ExecuteAsync(null); if (stop is not null) { await stop; cleanup.ThrowIfFailed(); } }
        finally { vm.Rows.CollectionChanged -= removed; }
        var result = vm.LastReviewWork!; Assert.True(result.ReturnObserved); Assert.True(result.SendTask!.IsCompletedSuccessfully);
        if (failure != "stop") { Assert.Same(first, result.FirstFailure); Assert.Equal(AppText.Get("ui.review.recorded.by.the.server.refresh.to.see.the.current"), vm.Status); }
        else { Assert.Null(result.FirstFailure); Assert.True(result.Token.IsCancellationRequested); }
        Assert.Same(row, vm.Selected); // Failure/stop did not silently clear the original live input.
    }

    [AvaloniaTheory]
    [InlineData("changing", false)] [InlineData("changed", false)] [InlineData("changed", true)]
    public async Task ModerationOpeningPublicationRetainsFirstAndOrderedResetThenAllowsExplicitNextReview(string point, bool resetFails)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var vm = new ModerationViewModel(session, new NoPlayback()); var row = ModerationLoad(vm, "documents", session);
        var first = new InvalidOperationException("Original busy publication"); var reset = new IOException("Busy reset publication"); var sends = 0;
        http.Route = (request, _) => { if (!ModerationPost(request)) return null; sends++; return Task.FromResult(ModerationReply("documents", row.Id)); };
        PropertyChangingEventHandler changing = (_, args) => { if (point == "changing" && args.PropertyName == nameof(vm.IsBusy) && !vm.IsBusy) throw first; };
        PropertyChangedEventHandler changed = (_, args) =>
        { if (args.PropertyName != nameof(vm.IsBusy)) return; if (point == "changed" && vm.IsBusy) throw first; if (resetFails && !vm.IsBusy) throw reset; };
        vm.PropertyChanging += changing; vm.PropertyChanged += changed;
        try
        {
            var actual = vm.SubmitReviewCommand.ExecuteAsync(null); var observed = await Assert.ThrowsAnyAsync<Exception>(() => actual);
            var work = vm.LastReviewWork!; Assert.Same(actual, work.ProducerTask); Assert.True(actual.IsFaulted); Assert.Same(first, work.FirstFailure); Assert.Same(vm, work.FirstFailureReceiver); Assert.Null(work.SendTask); Assert.Equal(0, sends);
            if (resetFails) { Assert.IsType<AggregateException>(observed); Assert.Equal(new Exception[] { first, reset }, work.Failures); } else Assert.Same(first, observed);
        }
        finally { vm.PropertyChanging -= changing; vm.PropertyChanged -= changed; }
        var retained = vm.FirstFailedReviewWork; Assert.False(vm.IsBusy);
        await vm.SubmitReviewCommand.ExecuteAsync(null); Assert.Equal(1, sends); Assert.True(vm.LastReviewWork!.ReturnObserved);
        Assert.Same(retained, vm.FirstFailedReviewWork); Assert.NotSame(retained, vm.LastReviewWork);
    }

    [AvaloniaFact]
    public async Task ModerationSendFirstIsRetainedBeforeFailingFeedbackWithoutRedelivery()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var vm = new ModerationViewModel(session, new NoPlayback()); ModerationLoad(vm, "documents", session);
        var first = new IOException("Original transport failure"); var feedback = new InvalidOperationException("Feedback failure"); var sends = 0;
        http.Route = (request, _) => { if (!ModerationPost(request)) return null; sends++; return Task.FromException<HttpResponseMessage>(first); };
        PropertyChangedEventHandler changed = (_, args) =>
        { if (args.PropertyName == nameof(vm.Status)) { Assert.Same(first, vm.LastReviewWork!.FirstFailure); throw feedback; } };
        vm.PropertyChanged += changed;
        try { var actual = vm.SubmitReviewCommand.ExecuteAsync(null); Assert.Same(feedback, await Assert.ThrowsAsync<InvalidOperationException>(() => actual)); Assert.Same(actual, vm.LastReviewWork!.ProducerTask); }
        finally { vm.PropertyChanged -= changed; }
        var work = vm.LastReviewWork!; Assert.Same(first, work.FirstFailure); Assert.Same(work.Client, work.FirstFailureReceiver);
        Assert.Equal(new Exception[] { first, feedback }, work.Failures); Assert.True(work.SendTask!.IsFaulted); Assert.False(work.ReturnObserved); Assert.Equal(1, sends);
    }

    [AvaloniaFact]
    public async Task ModerationCorrectionPresentsExactOriginalPreparationWithoutExecutingIt()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var vm = new ModerationViewModel(session, new NoPlayback()) { Review = review };
        var row = ModerationCorrectionLoad(vm); var prepared = ModerationPrepared(row, session); JsonElement input = default; var calls = 0;
        http.Route = (request, ct) => ModerationPreparation(request) ? Reply(request, ct) : null;
        async Task<HttpResponseMessage> Reply(HttpRequestMessage request, CancellationToken ct)
        { calls++; input = await ModerationBody(request, ct); return ModerationPreparedReply(prepared); }
        var actual = vm.PrepareCorrectionReviewCommand.ExecuteAsync(null); await actual;
        var work = vm.LastReviewWork!; Assert.Same(actual, work.ProducerTask); Assert.True(work.ReturnObserved); Assert.IsType<PreparedActionDto>(work.ReturnedDto);
        Assert.Same(review, work.Review); Assert.True(review.IsOpen); Assert.Equal(prepared.Arguments.GetRawText(), review.Arguments);
        Assert.Equal(row.Correction!.PayloadSha256, input.GetProperty("payloadSha256").GetString()); Assert.Equal("accepted", input.GetProperty("decision").GetString()); Assert.Equal(1, calls); Assert.Null(review.Receipt);
    }

    [AvaloniaTheory]
    [InlineData("reason")] [InlineData("decision-aba")] [InlineData("selection-aba")]
    [InlineData("review")] [InlineData("review-aba")] [InlineData("private-reset")] [InlineData("proof-aba")]
    public async Task ModerationPendingCorrectionInputAndReceiverFencesPreventStalePresentation(string change)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var otherReview = new ActionReviewViewModel(session);
        using var vm = new ModerationViewModel(session, new NoPlayback()) { Review = review }; var row = ModerationCorrectionLoad(vm); var prepared = ModerationPrepared(row, session);
        var entered = ModerationSignal(); var response = ModerationResponseSignal(); var calls = 0;
        http.Route = (request, _) => { if (!ModerationPreparation(request)) return null; calls++; entered.TrySetResult(); return response.Task; };
        var actual = vm.PrepareCorrectionReviewCommand.ExecuteAsync(null);
        try
        {
            await ModerationWait(entered.Task); var work = vm.LastReviewWork!;
            if (change == "reason") vm.Reason = "Later reason";
            else if (change == "decision-aba") { vm.Decision = "rejected"; vm.Decision = "accepted"; }
            else if (change == "selection-aba") { vm.Selected = ModerationRowFor("documents"); vm.Selected = row; vm.Decision = "accepted"; vm.Reason = "Original reason"; }
            else if (change is "review" or "review-aba") { vm.Review = otherReview; if (change == "review-aba") vm.Review = review; }
            else if (change == "private-reset") vm.ClearPrivateContext();
            else { var choice = ModerationProofChoice(); vm.ListingProof.Add(choice); vm.ListingProof.Remove(choice); }
            response.TrySetResult(ModerationPreparedReply(prepared)); await actual;
            Assert.True(work.ReturnObserved); Assert.IsType<PreparedActionDto>(work.ReturnedDto); Assert.Same(review, work.Review);
            Assert.False(review.IsOpen); Assert.False(otherReview.IsOpen); Assert.Equal(1, calls); Assert.Equal("Original reason", work.Raw.Reason); Assert.Null(work.FirstFailure);
            if (change == "reason") Assert.Equal("Later reason", vm.Reason);
        }
        finally { response.TrySetCanceled(); await actual; }
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task ModerationCorrectionWithheldOrMismatchedPreparationCannotOpenReview(bool withheld)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var vm = new ModerationViewModel(session, new NoPlayback()) { Review = review };
        var row = ModerationCorrectionLoad(vm, withheld); var prepared = ModerationPrepared(row, session) with { ResourceRevision = row.Revision + 1 }; var calls = 0;
        http.Route = (request, _) => { if (!ModerationPreparation(request)) return null; calls++; return Task.FromResult(ModerationPreparedReply(prepared)); };
        await vm.PrepareCorrectionReviewCommand.ExecuteAsync(null); Assert.False(review.IsOpen);
        if (withheld) { Assert.Equal(0, calls); Assert.Null(vm.LastReviewWork!.SendTask); Assert.False(vm.LastReviewWork.ReturnObserved); }
        else { Assert.Equal(1, calls); Assert.True(vm.LastReviewWork!.ReturnObserved); Assert.IsType<InvalidDataException>(vm.LastReviewWork.FirstFailure); }
    }

    [AvaloniaFact]
    public async Task ModerationCaptureRefusalRetainsLiveInputAndHasNoProducerOrTransport()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var vm = new ModerationViewModel(session, new NoPlayback()); var row = ModerationLoad(vm, "documents", session);
        var input = new string('x', RawFormSnapshotLimits.MaximumFieldCodeUnits + 1); vm.Reason = input; var sends = 0;
        http.Route = (request, _) => { if (ModerationPost(request)) sends++; return null; };
        await vm.SubmitReviewCommand.ExecuteAsync(null); Assert.Same(input, vm.Reason); Assert.Same(row, vm.Selected);
        Assert.Null(vm.LastReviewWork); Assert.IsType<ArgumentException>(vm.ReviewCaptureFailure); Assert.Same(vm.ReviewCaptureFailure, vm.LatestReviewCaptureFailure); Assert.Equal(0, sends); Assert.False(vm.IsBusy);
    }

    [AvaloniaFact]
    public async Task ModerationCaptureFirstPrecedesBorrowedFailureWithoutInventedTask()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var vm = new ModerationViewModel(session, new NoPlayback()); ModerationLoad(vm, "documents", session);
        var text = new string('x', RawFormSnapshotLimits.MaximumFieldCodeUnits + 1); vm.Reason = text;
        var feedback = new IOException("Capture feedback failed");
        PropertyChangedEventHandler changed = (_, args) =>
        { if (args.PropertyName == nameof(vm.Status)) { Assert.IsType<ArgumentException>(vm.ReviewCaptureFailure); throw feedback; } };
        vm.PropertyChanged += changed;
        try
        {
            var failure = await Assert.ThrowsAsync<AggregateException>(() => vm.SubmitReviewCommand.ExecuteAsync(null));
            Assert.Same(vm.LatestReviewCaptureFailure, failure.InnerExceptions[0]); Assert.Same(feedback, failure.InnerExceptions[1]);
        }
        finally { vm.PropertyChanged -= changed; }
        Assert.Same(text, vm.Reason); Assert.Null(vm.LastReviewWork); Assert.Same(feedback, vm.ReviewCapturePresentationFailure);
    }

    [AvaloniaTheory]
    [InlineData("documents")] [InlineData("guardian-verifications")] [InlineData("listings")] [InlineData("correction-proposals")]
    public async Task ModerationFreshPermissionBeforeTransportCannotBeReplacedByCapturedPolicy(string kind)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var vm = new ModerationViewModel(session, new NoPlayback()) { Review = review };
        if (kind == "correction-proposals") ModerationCorrectionLoad(vm); else ModerationLoad(vm, kind, session);
        var calls = 0; http.Route = (request, _) => { if (ModerationPost(request) || ModerationPreparation(request)) calls++; return null; };
        PropertyChangedEventHandler busy = (_, args) =>
        { if (args.PropertyName == nameof(vm.IsBusy) && vm.IsBusy) { Assert.NotNull(vm.LastReviewWork!.Request); session.Account!.Permissions[0] = "no-review-permission"; } };
        vm.PropertyChanged += busy;
        try { await (kind == "correction-proposals" ? vm.PrepareCorrectionReviewCommand : vm.SubmitReviewCommand).ExecuteAsync(null); }
        finally { vm.PropertyChanged -= busy; }
        Assert.Equal(0, calls); Assert.Null(vm.LastReviewWork!.SendTask); Assert.False(vm.LastReviewWork.ReturnObserved); Assert.False(review.IsOpen);
        Assert.Equal("Original reason", vm.Reason); Assert.NotNull(vm.Selected);
    }

    [AvaloniaFact]
    public async Task ModerationSustainedFailuresRetainOnlyFirstAndLatestOriginalWork()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var vm = new ModerationViewModel(session, new NoPlayback()); ModerationLoad(vm, "documents", session);
        var calls = 0; IOException? newest = null;
        http.Route = (request, _) =>
        { if (!ModerationPost(request)) return null; calls++; newest = new IOException("Original failed request " + calls); return Task.FromException<HttpResponseMessage>(newest); };
        await vm.SubmitReviewCommand.ExecuteAsync(null); var first = vm.FirstFailedReviewWork!; Assert.Same(vm.LastReviewWork, first);
        for (var i = 1; i < 64; i++)
        {
            var actual = vm.SubmitReviewCommand.ExecuteAsync(null); await actual;
            Assert.Same(first, vm.FirstFailedReviewWork); Assert.NotSame(first, vm.LastReviewWork); Assert.Same(actual, vm.LastReviewWork!.ProducerTask);
            Assert.Same(newest, vm.LastReviewWork.FirstFailure); Assert.Single(vm.LastReviewWork.Failures);
        }
        Assert.Equal(64, calls); Assert.False(vm.IsBusy); Assert.NotNull(vm.Selected); Assert.Equal("Original reason", vm.Reason);
    }

    [AvaloniaFact]
    public async Task ModerationOldKnownReturnCannotPopulateExplicitlyResetEditor()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var vm = new ModerationViewModel(session, new NoPlayback()); var a = ModerationLoad(vm, "documents", session);
        var entered = ModerationSignal(); var response = ModerationResponseSignal(); var calls = 0;
        http.Route = (request, _) => { if (!ModerationPost(request)) return null; calls++; entered.TrySetResult(); return response.Task; };
        var actual = vm.SubmitReviewCommand.ExecuteAsync(null);
        try
        {
            await ModerationWait(entered.Task); var work = vm.LastReviewWork!; vm.ClearPrivateContext(); var b = ModerationLoad(vm, "documents", session); vm.Reason = "Reset editor input";
            response.TrySetResult(ModerationReply("documents", a.Id)); await actual;
            Assert.True(work.ReturnObserved); Assert.Null(work.FirstFailure); Assert.Same(b, vm.Selected); Assert.Same(b, Assert.Single(vm.Rows)); Assert.Equal("Reset editor input", vm.Reason); Assert.Equal(1, calls);
            Assert.Same(a, work.Row); Assert.Equal("Original reason", work.Raw.Reason);
        }
        finally { response.TrySetCanceled(TestContext.Current.CancellationToken); await actual; }
    }

    [AvaloniaFact]
    public async Task ModerationStopClosesIntakeAndJoinsTheSamePendingProducerWithoutReplay()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var vm = new ModerationViewModel(session, new NoPlayback()); var row = ModerationLoad(vm, "documents", session);
        var entered = ModerationSignal(); var response = ModerationResponseSignal(); var calls = 0;
        http.Route = (request, _) => { if (!ModerationPost(request)) return null; calls++; entered.TrySetResult(); return response.Task; };
        var actual = vm.SubmitReviewCommand.ExecuteAsync(null);
        try
        {
            await ModerationWait(entered.Task); var work = vm.LastReviewWork!;
            await WaitUntilAssignedAsync(() => work.ProducerTask is not null && work.SendTask is not null, actual);
            var cleanup = new PresentationCleanup(); var join = vm.BeginStop(cleanup);
            Assert.Same(actual, work.ProducerTask); Assert.False(join.IsCompleted); Assert.True(work.Token.IsCancellationRequested);
            await vm.SubmitReviewCommand.ExecuteAsync(null); Assert.Same(work, vm.LastReviewWork); Assert.Equal(1, calls);
            response.TrySetResult(ModerationReply("documents", row.Id)); await actual; await join; cleanup.ThrowIfFailed(); Assert.Equal(1, calls);
            Assert.NotNull(work.SendTask); Assert.True(work.ProducerTask!.IsCompleted); Assert.Same(row, vm.Selected);
        }
        finally { response.TrySetCanceled(TestContext.Current.CancellationToken); await actual; }
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task ModerationGuardianMetadataClearPrewritePreservesBOrABAAndItsNewDetail(bool backToA)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var vm = new ModerationViewModel(session, new NoPlayback()); var a = ModerationLoad(vm, "guardian-verifications", session); var b = ModerationRowFor("guardian-verifications"); vm.Rows.Add(b);
        var current = backToA ? a : b;
        var detail = new GuardianVerificationDetailDto(new(current.Id, "pending", "new evidence", DateTimeOffset.UtcNow, null, null), Guid.NewGuid(), "Later applicant", null, "IN", Guid.NewGuid());
        var calls = 0; JsonElement input = default; var once = false;
        http.Route = (request, ct) => ModerationPost(request) ? Reply(request, ct) : null;
        async Task<HttpResponseMessage> Reply(HttpRequestMessage request, CancellationToken ct)
        { calls++; Assert.Equal(ModerationPath(a), request.RequestUri!.AbsolutePath); input = await ModerationBody(request, ct); return ModerationReply("guardian-verifications", a.Id); }
        PropertyChangingEventHandler metadata = (_, args) =>
        {
            if (once || args.PropertyName != nameof(vm.GuardianDetail)) return; once = true;
            Assert.Null(vm.Selected); Assert.True(vm.LastReviewWork!.ReturnObserved); Assert.IsType<GuardianVerificationDto>(vm.LastReviewWork.ReturnedDto);
            Assert.NotNull(vm.GuardianDetail); vm.Selected = b; if (backToA) vm.Selected = a;
            vm.GuardianDetail = detail; vm.Decision = "rejected"; vm.Reason = "Later guardian reason";
        };
        vm.PropertyChanging += metadata;
        try { var actual = vm.SubmitReviewCommand.ExecuteAsync(null); await actual; ModerationCompleted(vm.LastReviewWork!, actual, session, "guardian-verifications"); }
        finally { vm.PropertyChanging -= metadata; }
        Assert.True(once); Assert.Equal(1, calls); Assert.Same(current, vm.Selected); Assert.Same(detail, vm.GuardianDetail);
        Assert.Equal("rejected", vm.Decision); Assert.Equal("Later guardian reason", vm.Reason); Assert.Same(b, Assert.Single(vm.Rows));
        Assert.Equal("approved", input.GetProperty("decision").GetString()); Assert.Equal("Original reason", input.GetProperty("reason").GetString());
        Assert.Equal(a.Id, vm.LastReviewWork!.Raw.GuardianVerificationId); Assert.Equal(a.Id, Assert.IsType<GuardianVerificationDto>(vm.LastReviewWork.ReturnedDto).Id);
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task ModerationListingMetadataClearPrewritePreservesBOrABAAndNewPolicyProofAndRaw(bool backToA)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var vm = new ModerationViewModel(session, new NoPlayback()); var a = ModerationLoad(vm, "listings", session); var b = ModerationRowFor("listings"); vm.Rows.Add(b);
        var current = backToA ? a : b; var proof = ModerationProofChoice();
        var policy = new ListingEligibilityDto(current.Id, current.Revision, "review-required", "Later policy", "policy-later", "version-later", [], [proof.Evidence], []);
        var calls = 0; ListingEligibilityReviewInput? input = null; var once = false;
        http.Route = (request, ct) => ModerationPost(request) ? Reply(request, ct) : null;
        async Task<HttpResponseMessage> Reply(HttpRequestMessage request, CancellationToken ct)
        { calls++; Assert.Equal(ModerationPath(a), request.RequestUri!.AbsolutePath); input = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.ListingEligibilityReviewInput); return ModerationReply("listings", a.Id); }
        PropertyChangingEventHandler metadata = (_, args) =>
        {
            if (once || args.PropertyName != nameof(vm.ListingEligibility)) return; once = true;
            Assert.Null(vm.Selected); Assert.True(vm.LastReviewWork!.ReturnObserved); Assert.Null(vm.LastReviewWork.ReturnedDto);
            Assert.NotNull(vm.ListingEligibility); vm.Selected = b; if (backToA) vm.Selected = a;
            vm.ListingEligibility = policy; vm.ListingProof.Add(proof); proof.Accepted = true; vm.SelectedListingProof = proof;
            vm.Decision = "rejected"; vm.Reason = "Later listing reason";
        };
        vm.PropertyChanging += metadata;
        try { var actual = vm.SubmitReviewCommand.ExecuteAsync(null); await actual; ModerationCompleted(vm.LastReviewWork!, actual, session, "listings"); }
        finally { vm.PropertyChanging -= metadata; }
        Assert.True(once); Assert.Equal(1, calls); Assert.Same(current, vm.Selected); Assert.Same(policy, vm.ListingEligibility);
        Assert.Same(proof, Assert.Single(vm.ListingProof)); Assert.Same(proof, vm.SelectedListingProof); Assert.True(proof.Accepted);
        Assert.Equal("rejected", vm.Decision); Assert.Equal("Later listing reason", vm.Reason); Assert.Same(b, Assert.Single(vm.Rows));
        Assert.Equal("approved", input!.Decision); Assert.Equal("Original reason", input.Reason); Assert.Equal("policy-original", input.PolicyId);
        Assert.Equal("version-original", input.PolicyVersion); Assert.Equal(new[] { vm.LastReviewWork!.Raw.Proof[0].Id }, input.AcceptedEvidenceIds);
    }

    [AvaloniaFact]
    public async Task R1060_ModerationRawReviewCustody_PreservesFailureBeforeDispose_AndDrainsAcrossWorkspaceStopAndDispose()
    {
        var clock = new Clock();
        var http = new Gateway();
        using var session = await CreateAsync(new Authorization(clock), clock, http);
        var workspace = new PlatformWorkspace(
            new AppLocaleService(Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".language.json")),
            session,
            new LifecycleLocal(),
            new LifecycleArchives(),
            new LifecycleArchiveFiles(),
            new NoFiles(),
            new NoPlayback(),
            new ConnectedDraftStore(new SecureStorage(), Path.Combine(_directory, Guid.NewGuid().ToString("N") + "-drafts")));
        try
        {
            var vm = workspace.Moderation;
            var failRow = ModerationLoad(vm, "documents", session);
            http.Route = (request, _) => ModerationPost(request)
                ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)
                {
                    Content = new StringContent("{\"status\":500,\"title\":\"Server failure\",\"code\":\"server_error\"}", System.Text.Encoding.UTF8, "application/json")
                })
                : null;
            await vm.SubmitReviewCommand.ExecuteAsync(null);
            var firstFailure = vm.FirstFailedReviewWork;
            Assert.NotNull(firstFailure);
            Assert.Same(firstFailure, vm.LastReviewWork);
            Assert.Equal(failRow.Id, firstFailure!.Raw.RowId);

            var cleanRow = ModerationLoad(vm, "documents", session);
            http.Route = (request, _) => ModerationPost(request) ? Task.FromResult(ModerationReply("documents", cleanRow.Id)) : null;
            await vm.SubmitReviewCommand.ExecuteAsync(null);
            Assert.Same(firstFailure, vm.FirstFailedReviewWork);
            Assert.NotSame(firstFailure, vm.LastReviewWork);
            Assert.True(vm.LastReviewWork!.ReturnObserved);

            vm.ClearPrivateContext();
            Assert.Same(firstFailure, vm.FirstFailedReviewWork);
            Assert.Null(vm.Selected);
            Assert.Empty(vm.Rows);

            var cleanup = new PresentationCleanup();
            await workspace.BeginStop(cleanup);
            cleanup.ThrowIfFailed();
            workspace.Dispose();

            Assert.Null(vm.LastReviewWork);
            Assert.Null(vm.FirstFailedReviewWork);
            Assert.Null(vm.ReviewCaptureFailure);
            Assert.Null(vm.LatestReviewCaptureFailure);
            Assert.Null(vm.ReviewCapturePresentationFailure);
            Assert.Null(vm.LastReviewerRequest);
            Assert.Null(vm.Selected);
            Assert.Empty(vm.Rows);
        }
        finally
        {
            workspace.Dispose();
        }
    }

    private static ModerationReviewRawForm ModerationRaw(string? decision, string? reason,
        IEnumerable<string?>? choices = null, IEnumerable<ModerationProofRawFact>? proof = null) =>
        new(null, null, null, decision, reason, choices ?? [], proof ?? [], null, null, null, null, null,
            null, null, null, false, null, null, null, 0, 0, 0);
    private static ModerationRow ModerationRowFor(string kind) => new(Guid.NewGuid(), kind, 7, "Synthetic review", "Original content", "pending", ["approved", "rejected"]);
    private static ModerationRow ModerationLoad(ModerationViewModel vm, string kind, CloudSessionViewModel session)
    {
        var row = ModerationRowFor(kind); vm.Rows.Add(row); vm.Selected = row;
        if (kind == "guardian-verifications")
        {
            session.Account!.Permissions[0] = "family.verify";
            vm.GuardianDetail = new(new(row.Id, "pending", "evidence", DateTimeOffset.UtcNow, null, null), Guid.NewGuid(), "Synthetic applicant", null, "IN", Guid.NewGuid());
        }
        if (kind == "listings")
        {
            var choice = ModerationProofChoice();
            vm.ListingEligibility = new(row.Id, row.Revision, "review-required", "proof", "policy-original", "version-original", [], [choice.Evidence], []);
            vm.ListingProof.Add(choice); choice.Accepted = true;
        }
        vm.Decision = "approved"; vm.Reason = "Original reason"; return row;
    }
    private static ListingProofReviewChoice ModerationProofChoice() => new(new(Guid.NewGuid(), "permit", Guid.NewGuid(), "Private synthetic proof", DateTimeOffset.UtcNow, null));
    private static ModerationRow ModerationCorrectionLoad(ModerationViewModel vm, bool withheld = false)
    {
        var content = new KnowledgeCorrectionInput(3, "Title", "Summary", "Body", "en", [], [], new("topic", null, [], "", "", "", "", "", "", []));
        var proposal = new KnowledgeCorrectionProposalDto(Guid.NewGuid(), Guid.NewGuid(), 3, withheld ? null : content, !withheld,
            new("Synthetic author", true, null), "proposed", 9, new string('a', 64), DateTimeOffset.UtcNow, null, "", null);
        var row = new ModerationRow(proposal.Id, "correction-proposals", proposal.Revision, "Correction", "Body", "proposed", ["accepted", "rejected"], Correction: proposal);
        vm.Rows.Add(row); vm.Selected = row; vm.Decision = "accepted"; vm.Reason = "Original reason"; return row;
    }
    private static PreparedActionDto ModerationPrepared(ModerationRow row, CloudSessionViewModel session) => new()
    {
        Id = Guid.NewGuid(), CapabilityId = "content.knowledge.correction.review", OwnerProfileId = session.CurrentProfile!.Id,
        ResourceId = row.Id, ResourceRevision = row.Revision, PayloadSha256 = new string('b', 64), ApprovalToken = "Synthetic approval",
        ExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(5), Arguments = JsonSerializer.SerializeToElement(new { reason = "Original server review", decision = "accepted" }), Summary = "Exact server preparation"
    };
    private static bool ModerationPost(HttpRequestMessage request) => request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath.EndsWith("/review", StringComparison.Ordinal);
    private static bool ModerationPreparation(HttpRequestMessage request) => request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath.EndsWith("/prepare-review", StringComparison.Ordinal);
    private static string ModerationPath(ModerationRow row) => $"/api/v1/{(row.Kind == "guardian-verifications" ? "identity" : row.Kind == "listings" ? "app-services" : "content")}/moderation/{row.Kind}/{row.Id:D}/review";
    private static async Task<JsonElement> ModerationBody(HttpRequestMessage request, CancellationToken ct)
    { using var document = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct)); return document.RootElement.Clone(); }
    private static HttpResponseMessage ModerationReply(string kind, Guid id) => kind == "guardian-verifications"
        ? new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new GuardianVerificationDto(id, "approved", "evidence", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "Original reason"), PlatformJsonContext.Default.GuardianVerificationDto), System.Text.Encoding.UTF8, "application/json") }
        : new(HttpStatusCode.NoContent);
    private static HttpResponseMessage ModerationPreparedReply(PreparedActionDto value) => new(HttpStatusCode.OK)
    { Content = new StringContent(JsonSerializer.Serialize(value, PlatformJsonContext.Default.PreparedActionDto), System.Text.Encoding.UTF8, "application/json") };
    private static void ModerationCompleted(ModerationViewModel.ReviewWork work, Task actual, CloudSessionViewModel session, string kind)
    {
        Assert.Same(actual, work.ProducerTask); Assert.NotNull(work.SendTask); Assert.True(work.SendTask.IsCompletedSuccessfully); Assert.True(work.ReturnObserved);
        Assert.Same(session.Client, work.Client); Assert.Same(session.Account, work.Account); Assert.Same(session.CurrentProfile, work.Profile); Assert.Null(work.FirstFailure);
        if (kind == "guardian-verifications") Assert.IsType<GuardianVerificationDto>(work.ReturnedDto); else Assert.Null(work.ReturnedDto);
    }
    private static TaskCompletionSource ModerationSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static TaskCompletionSource<HttpResponseMessage> ModerationResponseSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static Task ModerationWait(Task task) => task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
}
