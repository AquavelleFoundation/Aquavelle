// SPDX-License-Identifier: MPL-2.0
using System.Collections.Specialized;
using System.ComponentModel;
using System.Net;
using System.Text.Json;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Content;
using Aquavelle.UI.Localization;
using Avalonia.Headless.XUnit;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Features.Connected;

// Synthetic public-command/transport cases. UNRUN_NOT_PARSED_NOT_COMPILED.
// Image/browser success is not simulated by a replacement production preview engine.
public sealed partial class CloudSessionTests
{
    private sealed class ReviewerMutationCase(ConnectedFeatureViewModel feature) : IDisposable
    {
        internal ConnectedFeatureViewModel Feature { get; } = feature;
        internal required Func<Task> Submit { get; init; }
        internal required string Path { get; init; }
        internal required Func<HttpResponseMessage> Reply { get; init; }
        internal required Func<bool> Returned { get; init; }
        internal required Func<Task?> Original { get; init; }
        internal required Func<Task?> Post { get; init; }
        internal required Func<Task?> Open { get; init; }
        internal required Action TargetAba { get; init; }
        internal required Action VerifyCurrent { get; init; }
        internal required Func<int> OpenCalls { get; init; }
        internal required Func<object?> CapturedWork { get; init; }
        internal required Func<bool> LatestDetached { get; init; }
        internal required Action DetachCapture { get; init; }
        public void Dispose()
        {
            var cleanup = new PresentationCleanup(); cleanup.Attempt(DetachCapture);
            cleanup.Attempt(Feature.Dispose); cleanup.ThrowIfFailed();
        }
    }
    private ReviewerMutationCase ReviewerCase(string name, CloudSessionViewModel session)
    {
        if (name is "accept" or "reject")
        {
            var vm = new IngestionReviewViewModel(session); var row = PostProposal(Guid.NewGuid(), "original-proposal");
            var draft = new ContentDocumentDto { Id = Guid.NewGuid(), Kind = "knowledge", OwnerProfileId = session.CurrentProfile!.Id,
                Revision = 7, Title = "Returned private draft", Body = "Original private body", Language = "en", Visibility = "private" };
            vm.Proposals.Add(row); vm.Selected = row; vm.Reason = "Original bounded reason"; var opens = 0;
            vm.CanOpenDraft = _ => true; vm.OpenDraft = _ => { opens++; return Task.FromResult(true); };
            IngestionReviewViewModel.ProposalMutation? captured = null;
            PropertyChangingEventHandler capture = (_, args) =>
            { if (args.PropertyName == nameof(vm.IsBusy)) captured ??= vm.LastProposalMutation; };
            vm.PropertyChanging += capture; // first listener, before the test's retirement callback
            IngestionReviewViewModel.ProposalMutation? IngestionWork() => captured ?? vm.LastProposalMutation;
            return new(vm)
            {
                Submit = () => name == "accept" ? vm.AcceptCommand.ExecuteAsync(null) : vm.RejectCommand.ExecuteAsync(null),
                Path = $"/api/v1/content/ingestion/proposals/{row.Id:D}/{name}",
                Reply = () => name == "accept" ? PresentationJson(draft, PlatformJsonContext.Default.ContentDocumentDto) : new(HttpStatusCode.NoContent),
                Returned = () => IngestionWork()?.ResponseReturned == true,
                Original = () => IngestionWork()?.OriginalRequestTask, Post = () => IngestionWork()?.ActualPostTask,
                Open = () => IngestionWork()?.ActualOpenTask, OpenCalls = () => opens,
                CapturedWork = () => IngestionWork(), LatestDetached = () => vm.LastProposalMutation is null,
                DetachCapture = () => vm.PropertyChanging -= capture,
                TargetAba = () => { vm.Selected = row with { Revision = row.Revision + 1 }; vm.Selected = row; },
                VerifyCurrent = () =>
                {
                    Assert.Empty(vm.Proposals); Assert.Null(vm.Selected);
                    if (name == "accept") { Assert.Equal(draft, vm.AdoptedDraft); Assert.Equal(1, opens); }
                    else { Assert.Equal("", vm.Reason); Assert.Equal(0, opens); }
                }
            };
        }
        var player = new IntentPlayback(); var moderation = new ModerationViewModel(session, player);
        var kind = name switch { "caption" => "captions", "guardian" => "guardian-verifications", "proof" => "listings", "discovery" => "discovery", _ => throw new ArgumentException(name) };
        var mediaId = Guid.NewGuid();
        var target = new ModerationRow(Guid.NewGuid(), kind, 11, "Original restricted row", "", "pending", [],
            MediaId: name == "caption" ? mediaId : null, SourceRevision: name == "caption" ? 3 : null);
        moderation.Rows.Add(target); moderation.Selected = target;
        if (name == "guardian") moderation.GuardianDetail = new(new(target.Id, "submitted", "fixture", PostReturnTime, null, null), Guid.NewGuid(), "Synthetic owner", null, "IN", mediaId);
        ListingProofReviewChoice? proof = null;
        if (name == "proof")
        {
            var evidence = new ListingEvidenceDto(Guid.NewGuid(), "fixture", Guid.NewGuid(), "Restricted evidence", PostReturnTime, null);
            moderation.ListingEligibility = new(target.Id, target.Revision, "needs-review", "Synthetic policy", "fixture", "1", [], [evidence], []);
            proof = new(evidence); moderation.ListingProof.Add(proof); moderation.SelectedListingProof = proof;
        }
        var media = name == "caption" ? R1153CaptionGrant(target) : new MediaDto { Id = mediaId, Revision = 3, Url = name is "proof" or "guardian" ? "http://refused.example/evidence" : "https://review.example/clip.mp4", ContentType = "video/mp4", Status = "ready" };
        var path = name switch
        {
            "caption" => $"/api/v1/content/moderation/captions/{target.Id:D}/playback",
            "guardian" => $"/api/v1/identity/moderation/guardian-verifications/{target.Id:D}/evidence",
            "proof" => $"/api/v1/app-services/moderation/listings/{target.Id:D}/evidence/{proof!.Evidence.MediaId:D}/playback",
            _ => $"/api/v1/content/moderation/documents/{target.Id:D}/discovery"
        };
        ModerationViewModel.ReviewerRequestOperation? capturedReview = null;
        PropertyChangingEventHandler captureReview = (_, args) =>
        { if (args.PropertyName == nameof(moderation.IsBusy)) capturedReview ??= moderation.LastReviewerRequest; };
        moderation.PropertyChanging += captureReview;
        ModerationViewModel.ReviewerRequestOperation? ReviewerWork() => capturedReview ?? moderation.LastReviewerRequest;
        return new(moderation)
        {
            Submit = () => name switch
            {
                "caption" => moderation.PreviewCaptionCommand.ExecuteAsync(null), "guardian" => moderation.OpenGuardianEvidenceCommand.ExecuteAsync(null),
                "proof" => moderation.OpenListingProofCommand.ExecuteAsync(null), _ => moderation.SelectDiscoveryCommand.ExecuteAsync(null)
            },
            Path = path, Reply = () => name == "discovery" ? new(HttpStatusCode.NoContent) : PresentationJson(media, PlatformJsonContext.Default.MediaDto),
            Returned = () => ReviewerWork()?.ResponseReturned == true,
            Original = () => ReviewerWork()?.OriginalRequestTask, Post = () => ReviewerWork()?.ActualPostTask,
            Open = () => ReviewerWork()?.ActualOpenTask, OpenCalls = () => player.Requests.Count,
            CapturedWork = () => ReviewerWork(), LatestDetached = () => moderation.LastReviewerRequest is null,
            DetachCapture = () => moderation.PropertyChanging -= captureReview,
            TargetAba = () => { moderation.Selected = target with { Revision = 12 }; moderation.Selected = target; },
            VerifyCurrent = () =>
            {
                if (name == "caption") { Assert.Equal(media.Id, Assert.Single(player.Requests).MediaId); Assert.Same(player.OriginalOpen, moderation.LastReviewerRequest!.ActualOpenTask); }
                else Assert.Same(target, moderation.Selected); // Discovery remains the original status-only publication.
            }
        };
    }
    private static readonly string[] ReviewerFamilies = ["accept", "reject", "caption", "guardian", "proof", "discovery"];
    public static IEnumerable<object[]> ReviewerPendingCases() => ReviewerFamilies.SelectMany(name => new[] { "target-aba", "actor-aba", "clear", "dispose" }.Select(boundary => new object[] { name, boundary }));
    public static IEnumerable<object[]> ReviewerBusyCases() => ReviewerFamilies.SelectMany(name => new[] { false, true }.Select(changed => new object[] { name, changed }));
    private async Task<CloudSessionViewModel> ReviewerSession(Gateway gateway, Clock clock)
    {
        var session = await CreateAsync(new Authorization(clock), clock, gateway);
        session.Account = session.Account! with { Permissions = ["platform.moderate", "family.verify"] }; return session;
    }
    [AvaloniaTheory]
    [InlineData("accept")] [InlineData("reject")] [InlineData("caption")] [InlineData("discovery")]
    public async Task ReviewerCurrentCommandUsesOriginalWireOperandsAndRetainsRealTaskAndReturn(string name)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock); using var f = ReviewerCase(name, session);
        var calls = 0; string? body = null;
        gateway.Route = async (request, ct) =>
        {
            Assert.Equal(f.Path, request.RequestUri!.AbsolutePath); Assert.Equal(HttpMethod.Post, request.Method); calls++;
            if (request.Content is not null) body = await request.Content.ReadAsStringAsync(ct); return f.Reply();
        };
        var original = f.Submit(); await original;
        Assert.Equal(1, calls); Assert.Same(original, f.Original()); Assert.True(f.Post()!.IsCompletedSuccessfully); Assert.True(f.Returned());
        Assert.False(f.Feature.IsBusy); f.VerifyCurrent();
        if (name is "accept" or "reject" or "discovery")
        {
            using var json = JsonDocument.Parse(body!);
            Assert.Equal(name == "discovery" ? 11 : 1, json.RootElement.GetProperty("expectedRevision").GetInt64());
            if (name == "reject") Assert.Equal("Original bounded reason", json.RootElement.GetProperty("reason").GetString());
        }
    }
    [AvaloniaTheory] [MemberData(nameof(ReviewerPendingCases))]
    public async Task ReviewerReturnedOldGrantOrMutationCannotPublishAfterOriginalTargetOrActorRetires(string name, string boundary)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock); using var f = ReviewerCase(name, session);
        var started = PresentationSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reply = f.Reply(); var calls = 0; Task? original = null; Exception? first = null;
        gateway.Route = (request, _) => { Assert.Equal(f.Path, request.RequestUri!.AbsolutePath); calls++; started.TrySetResult(); return response.Task; };
        try
        {
            original = f.Submit(); await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            if (boundary == "target-aba") f.TargetAba();
            else if (boundary == "actor-aba") { var profile = session.CurrentProfile; session.CurrentProfile = session.Profiles[1]; session.CurrentProfile = profile; }
            else if (boundary == "clear") f.Feature.ClearPrivateContext(); else f.Feature.Dispose();
            f.Feature.Status = "Later view status"; response.TrySetResult(reply); await original;
            Assert.Equal(1, calls); Assert.True(f.Post()!.IsCompleted); Assert.Equal(f.Post()!.IsCompletedSuccessfully, f.Returned());
            if (boundary is "clear" or "dispose" or "actor-aba") Assert.True(f.LatestDetached());
            Assert.NotNull(f.CapturedWork()); Assert.Same(original, f.Original());
            Assert.Equal("Later view status", f.Feature.Status); Assert.Equal(0, f.OpenCalls()); Assert.Null(f.Open());
            if (f.Feature is IngestionReviewViewModel ingestion) Assert.Null(ingestion.AdoptedDraft);
        }
        catch (Exception error) { first = error; throw; }
        finally { response.TrySetResult(reply); await SettlePostReturn(first, () => { }, original); }
    }
    [AvaloniaTheory] [MemberData(nameof(ReviewerBusyCases))]
    public async Task ReviewerBusyCallbackCannotRetargetTheOriginalClickedCommand(string name, bool changed)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock); using var f = ReviewerCase(name, session);
        var calls = 0; gateway.Route = (_, _) => { calls++; return Task.FromResult(f.Reply()); }; var fired = false;
        void Retire(string? property)
        {
            if (fired || property != nameof(f.Feature.IsBusy) || changed && !f.Feature.IsBusy) return;
            fired = true; f.TargetAba(); f.Feature.Status = "New target";
        }
        PropertyChangingEventHandler changing = (_, args) => { if (!changed) Retire(args.PropertyName); };
        PropertyChangedEventHandler onChanged = (_, args) => { if (changed) Retire(args.PropertyName); };
        f.Feature.PropertyChanging += changing; f.Feature.PropertyChanged += onChanged; Task? original = null; Exception? first = null;
        try { original = f.Submit(); await original; Assert.True(fired); Assert.Equal(0, calls); Assert.Equal("New target", f.Feature.Status); Assert.False(f.Feature.IsBusy); }
        catch (Exception error) { first = error; throw; }
        finally { await SettlePostReturn(first, () => { f.Feature.PropertyChanging -= changing; f.Feature.PropertyChanged -= onChanged; }, original); }
    }
    [AvaloniaTheory] [InlineData("guardian")] [InlineData("proof")]
    public async Task ReviewerCurrentRestrictedGrantStillValidatesHttpsBeforeAnyOpen(string name)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock); using var f = ReviewerCase(name, session);
        var calls = 0; gateway.Route = (request, _) => { Assert.Equal(f.Path, request.RequestUri!.AbsolutePath); calls++; return Task.FromResult(f.Reply()); };
        await f.Submit(); Assert.Equal(1, calls); Assert.True(f.Returned()); Assert.Null(f.Open()); Assert.Equal(0, f.OpenCalls()); Assert.False(f.Feature.IsBusy);
    }
    [AvaloniaTheory] [InlineData("accept")] [InlineData("reject")] [InlineData("discovery")]
    public async Task ReviewerKnownReturnAndRawPresentationFirstSurviveAThrowingObserver(string name)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock); using var f = ReviewerCase(name, session);
        gateway.Route = (_, _) => Task.FromResult(f.Reply()); var signal = new InvalidOperationException("Synthetic original reviewer observer"); var armed = true;
        PropertyChangingEventHandler changing = (_, args) =>
        {
            if (armed && args.PropertyName == (name == "accept" ? nameof(IngestionReviewViewModel.AdoptedDraft) : nameof(f.Feature.Status))) { armed = false; throw signal; }
        };
        f.Feature.PropertyChanging += changing; Task? original = null; Exception? observed = null; Exception? first = null;
        try
        {
            original = f.Submit(); observed = await Assert.ThrowsAsync<InvalidOperationException>(async () => await original); Assert.Same(signal, observed);
            Assert.True(f.Returned()); Assert.True(f.Post()!.IsCompletedSuccessfully); Assert.False(f.Feature.IsBusy);
            Assert.Equal(AppText.Get("ui.operation.response.received.presentation.failed"), f.Feature.Status);
        }
        catch (Exception error) { first = error; throw; }
        finally { await SettlePostReturn(first, () => f.Feature.PropertyChanging -= changing, original, observed); }
    }
    [AvaloniaTheory] [InlineData("reason")] [InlineData("receiver")]
    public async Task IngestionOriginalPendingOperandAbaCannotClearLaterTextOrOpenThroughAReplacementReceiver(string operand)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock); using var f = ReviewerCase(operand == "reason" ? "reject" : "accept", session);
        var vm = (IngestionReviewViewModel)f.Feature; var started = PresentationSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reply = f.Reply(); gateway.Route = (_, _) => { started.TrySetResult(); return response.Task; }; Task? original = null; Exception? first = null;
        try
        {
            original = f.Submit(); await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            if (operand == "reason") { var value = vm.Reason; vm.Reason = "Later reason"; vm.Reason = value; }
            else { var value = vm.OpenDraft; vm.OpenDraft = _ => Task.FromResult(false); vm.OpenDraft = value; }
            vm.Status = "Later operand"; response.TrySetResult(reply); await original;
            Assert.Equal("Later operand", vm.Status); Assert.Equal(0, f.OpenCalls()); Assert.NotNull(vm.Selected); Assert.Single(vm.Proposals);
        }
        catch (Exception error) { first = error; throw; }
        finally { response.TrySetResult(reply); await SettlePostReturn(first, () => { }, original); }
    }
    [AvaloniaTheory] [InlineData("accept")] [InlineData("reject")]
    public async Task IngestionOwnedNullBeforeRemoveAdmitsTheActualBindingNull(string name)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock); using var f = ReviewerCase(name, session); var vm = (IngestionReviewViewModel)f.Feature;
        gateway.Route = (_, _) => Task.FromResult(f.Reply());
        NotifyCollectionChangedEventHandler binding = (_, args) => { if (args.Action == NotifyCollectionChangedAction.Remove) vm.Selected = null; };
        vm.Proposals.CollectionChanged += binding; Task? original = null; Exception? first = null;
        try { original = f.Submit(); await original; f.VerifyCurrent(); }
        catch (Exception error) { first = error; throw; }
        finally { await SettlePostReturn(first, () => vm.Proposals.CollectionChanged -= binding, original); }
    }
    [AvaloniaFact]
    public async Task IngestionRemoveCallbackCannotClearOrOpenOverALaterSelectionAndStatus()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock); using var f = ReviewerCase("accept", session); var vm = (IngestionReviewViewModel)f.Feature;
        var later = PostProposal(Guid.NewGuid(), "Later selection"); gateway.Route = (_, _) => Task.FromResult(f.Reply());
        NotifyCollectionChangedEventHandler replace = (_, args) => { if (args.Action == NotifyCollectionChangedAction.Remove) { vm.Selected = later; vm.Status = "Later selection status"; } };
        vm.Proposals.CollectionChanged += replace; Task? original = null; Exception? first = null;
        try { original = f.Submit(); await original; Assert.Same(later, vm.Selected); Assert.Equal("Later selection status", vm.Status); Assert.Equal(0, f.OpenCalls()); Assert.True(f.Returned()); }
        catch (Exception error) { first = error; throw; }
        finally { await SettlePostReturn(first, () => vm.Proposals.CollectionChanged -= replace, original); }
    }
    [AvaloniaFact]
    public async Task IngestionBorrowedCanOpenPredicateCannotAuthorizeAfterItChangesTheOriginalActor()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock); using var f = ReviewerCase("accept", session); var vm = (IngestionReviewViewModel)f.Feature;
        var calls = 0; gateway.Route = (_, _) => { calls++; return Task.FromResult(f.Reply()); };
        vm.CanOpenDraft = _ => { var old = session.CurrentProfile; session.CurrentProfile = session.Profiles[1]; session.CurrentProfile = old; return true; };
        await f.Submit(); Assert.Equal(0, calls); Assert.Null(vm.AdoptedDraft); Assert.False(vm.IsBusy);
    }
    [AvaloniaFact]
    public async Task CaptionOriginalCloseAndOpenTasksSettleBeforeItsPublicCommandReturns()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock);
        var player = new IntentPlayback(); using var vm = new ModerationViewModel(session, player);
        var row = new ModerationRow(Guid.NewGuid(), "captions", 1, "Caption", "", "pending", [], MediaId: Guid.NewGuid(), SourceRevision: 3); vm.Selected = row;
        var media = R1153CaptionGrant(row);
        gateway.Route = (_, _) => Task.FromResult(PresentationJson(media, PlatformJsonContext.Default.MediaDto));
        var closeEntered = PresentationSignal(); var close = PresentationSignal(); var openEntered = PresentationSignal(); var open = PresentationSignal();
        vm.PlaybackCloseBarrier = () => { closeEntered.TrySetResult(); return close.Task; };
        player.Open = (_, _) => { openEntered.TrySetResult(); return open.Task; };
        Task? original = null; Exception? first = null;
        try
        {
            original = vm.PreviewCaptionCommand.ExecuteAsync(null); await closeEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.False(original.IsCompleted); Assert.Same(close.Task, vm.LastReviewerRequest!.ActualCloseTask);
            close.TrySetResult(); await openEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.False(original.IsCompleted); Assert.Same(open.Task, vm.LastReviewerRequest!.ActualOpenTask);
            open.TrySetResult(); await original; Assert.Single(player.Requests); Assert.False(vm.IsBusy);
        }
        catch (Exception error) { first = error; throw; }
        finally { close.TrySetResult(); open.TrySetResult(); await SettlePostReturn(first, () => { }, original); }
    }
    [AvaloniaFact]
    public async Task IngestionKnownAcceptSurvivesTheOriginalHostTaskFailureWithoutAnotherPost()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock); using var f = ReviewerCase("accept", session);
        var vm = (IngestionReviewViewModel)f.Feature; var failure = new InvalidOperationException("Synthetic original receiver failure");
        var opening = Task.FromException<bool>(failure); vm.OpenDraft = _ => opening; var calls = 0;
        gateway.Route = (_, _) => { calls++; return Task.FromResult(f.Reply()); }; Task? original = null; Exception? observed = null; Exception? first = null;
        try
        {
            original = f.Submit(); observed = await Assert.ThrowsAsync<InvalidOperationException>(async () => await original);
            Assert.Same(failure, observed); Assert.Same(opening, vm.LastProposalMutation!.ActualOpenTask); Assert.True(f.Returned());
            Assert.NotNull(vm.AdoptedDraft); Assert.Equal(1, calls); Assert.False(vm.IsBusy);
            Assert.Equal(AppText.Get("ui.operation.response.received.presentation.failed"), vm.Status);
        }
        catch (Exception error) { first = error; throw; }
        finally { await SettlePostReturn(first, () => { }, original, observed); }
    }
    [AvaloniaFact]
    public async Task OpenAdoptedKeepsTheActualOriginalHostTaskAndDraftRatherThanAReplacementReceiver()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock); using var vm = new IngestionReviewViewModel(session);
        var draft = new ContentDocumentDto { Id = Guid.NewGuid(), OwnerProfileId = session.CurrentProfile!.Id, Kind = "knowledge", Title = "Original adopted draft" };
        var completed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously); ContentDocumentDto? observed = null; var replacements = 0;
        vm.AdoptedDraft = draft; vm.OpenDraft = item => { observed = item; return completed.Task; };
        Task? original = null; Exception? first = null;
        try
        {
            original = vm.OpenAdoptedCommand.ExecuteAsync(null); Assert.False(original.IsCompleted); Assert.Same(draft, observed);
            vm.AdoptedDraft = draft with { Id = Guid.NewGuid() }; vm.OpenDraft = _ => { replacements++; return Task.FromResult(true); };
            completed.TrySetResult(true); await original; Assert.Equal(0, replacements); Assert.Same(draft, observed);
        }
        catch (Exception error) { first = error; throw; }
        finally { completed.TrySetResult(true); await SettlePostReturn(first, () => { }, original); }
    }
    [AvaloniaFact]
    public async Task CaptionKnownGrantKeepsOriginalCloseFailureAndDoesNotOpenOrResend()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock);
        var player = new IntentPlayback(); using var vm = new ModerationViewModel(session, player);
        vm.Selected = new(Guid.NewGuid(), "captions", 1, "Caption", "", "pending", [], MediaId: Guid.NewGuid(), SourceRevision: 3);
        var media = R1153CaptionGrant(vm.Selected);
        var failure = new InvalidOperationException("Synthetic original close failure"); var closing = Task.FromException(failure); vm.PlaybackCloseBarrier = () => closing;
        var calls = 0; gateway.Route = (_, _) => { calls++; return Task.FromResult(PresentationJson(media, PlatformJsonContext.Default.MediaDto)); };
        Task? original = null; Exception? observed = null; Exception? first = null;
        try
        {
            original = vm.PreviewCaptionCommand.ExecuteAsync(null); observed = await Assert.ThrowsAsync<InvalidOperationException>(async () => await original);
            Assert.Same(failure, observed); Assert.Equal(1, calls); Assert.True(vm.LastReviewerRequest!.ResponseReturned);
            Assert.Same(closing, vm.LastReviewerRequest.ActualCloseTask); Assert.Empty(player.Requests); Assert.False(vm.IsBusy);
            Assert.Equal(AppText.Get("ui.operation.response.received.presentation.failed"), vm.Status);
        }
        catch (Exception error) { first = error; throw; }
        finally { await SettlePostReturn(first, () => { }, original, observed); }
    }
    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task OriginalIngestionCommandJoinsAHostTaskEvenWhenItsEntrySynchronouslyRetiresTheView(bool openAdopted)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock); using var f = ReviewerCase("accept", session);
        var vm = (IngestionReviewViewModel)f.Feature; var entered = PresentationSignal(); var returned = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (openAdopted) vm.AdoptedDraft = new() { Id = Guid.NewGuid(), OwnerProfileId = session.CurrentProfile!.Id, Kind = "knowledge" };
        vm.OpenDraft = _ => { vm.ClearPrivateContext(); vm.Status = "Retired host"; entered.TrySetResult(); return returned.Task; };
        gateway.Route = (_, _) => Task.FromResult(f.Reply()); Task? original = null; Exception? first = null;
        try
        {
            original = openAdopted ? vm.OpenAdoptedCommand.ExecuteAsync(null) : f.Submit();
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); Assert.False(original.IsCompleted);
            returned.TrySetResult(true); await original; Assert.Equal("Retired host", vm.Status); Assert.Null(vm.AdoptedDraft);
            if (!openAdopted) { Assert.True(f.Returned()); Assert.Same(returned.Task, f.Open()); Assert.True(f.LatestDetached()); }
        }
        catch (Exception error) { first = error; throw; }
        finally { returned.TrySetResult(true); await SettlePostReturn(first, () => { }, original); }
    }
    [AvaloniaFact]
    public async Task ActualWorkspaceCloseCanJoinTheCancelledCaptionIntentWithoutAWaitCycle()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock);
        var player = new IntentPlayback(); var (workspace, main) = CreatePlaybackShell(session, player);
        using (main)
        {
            await workspace.StopPlaybackAsync();
            var row = new ModerationRow(Guid.NewGuid(), "captions", 1, "Caption", "", "pending", [], MediaId: Guid.NewGuid(), SourceRevision: 3); workspace.Moderation.Selected = row;
            var media = R1153CaptionGrant(row);
            gateway.Route = (_, _) => Task.FromResult(PresentationJson(media, PlatformJsonContext.Default.MediaDto));
            var closingEntered = PresentationSignal(); var closing = PresentationSignal();
            player.Close = () => { closingEntered.TrySetResult(); return closing.Task; };
            var barrierEntered = PresentationSignal(); var actualBarrier = workspace.Moderation.PlaybackCloseBarrier;
            workspace.Moderation.PlaybackCloseBarrier = () => { var actual = actualBarrier(); barrierEntered.TrySetResult(); return actual; };
            Task? firstClose = null; Task? caption = null; Task? laterClose = null; Exception? first = null;
            try
            {
                firstClose = workspace.StopPlaybackAsync(); await closingEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
                caption = workspace.Moderation.PreviewCaptionCommand.ExecuteAsync(null);
                await barrierEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
                workspace.Moderation.Selected = row with { Id = Guid.NewGuid() }; laterClose = workspace.StopPlaybackAsync();
                await caption.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
                Assert.False(laterClose.IsCompleted); Assert.Empty(player.Requests);
                closing.TrySetResult(); await firstClose; await laterClose;
                Assert.True(workspace.Moderation.LastReviewerRequest!.ActualCloseTask!.IsCompleted);
            }
            catch (Exception error) { first = error; throw; }
            finally
            {
                closing.TrySetResult(); // release the actual player Close before any original intent/close join
                var failures = new PresentationCleanup(first);
                foreach (var original in new[] { caption, firstClose, laterClose })
                    if (original is not null)
                        try { await original; }
                        catch (Exception error) { failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
                workspace.Moderation.PlaybackCloseBarrier = actualBarrier; failures.ThrowIfFailed();
            }
        }
    }

    private DocumentsViewModel ReviewerRootEditor(CloudSessionViewModel session, ActionReviewViewModel review) =>
        new(session, review, new AppLocaleService(Path.Combine(_directory, "reviewer-root-" + Guid.NewGuid().ToString("N") + ".json")),
            new NoFiles(), new NoPlayback(), ["news", "knowledge", "showcase"]);
    private static ContentDocumentDto ReviewerRootDocument(Guid owner, string kind = "knowledge")
    {
        var media = new MediaDto { Id = Guid.NewGuid(), Revision = 4, FileName = "synthetic", ContentType = "image/png" };
        return ContentMemoryKnowledgeBasis() with
        {
            OwnerProfileId = owner, Kind = kind, Status = "draft", Visibility = "private", PublishedAtUtc = null,
            Title = "Received private title", Summary = "Received summary", Body = "Received private body",
            Sources = [new() { Url = "https://example.org/reference", Title = "Received reference", License = "CC0" }],
            Media = [media], Knowledge = kind == "knowledge" ? new("species", "Mentha", [], "India", "", "", "", "", "",
                [new("namespace", "dataset", "1", "taxon", null)]) : null,
            Showcase = kind == "showcase" ? new("image", "idea", null, null, [new(1, "Step", "Received instructions", media.Id)]) : null
        };
    }
    public static IEnumerable<object[]> ReviewerReceiverCallbacks() =>
        new[] { nameof(DocumentsViewModel.Selected), nameof(DocumentsViewModel.Title), nameof(DocumentsViewModel.Body),
            nameof(DocumentsViewModel.Kind), nameof(DocumentsViewModel.IsEditing), nameof(DocumentsViewModel.SourceTitle),
            nameof(DocumentsViewModel.DraftCollections), nameof(DocumentsViewModel.UploadedMedia),
            nameof(DocumentsViewModel.TutorialSteps), nameof(DocumentsViewModel.TaxonMappings),
            nameof(DocumentsViewModel.SelectedSource), nameof(DocumentsViewModel.SelectedMedia) }
        .SelectMany(name => new[] { false, true }.SelectMany(changed =>
            new[] { "clear", "actor-aba", "later-title", "dispose" }.Select(boundary => new object[] { name, changed, boundary })));

    [AvaloniaTheory]
    [InlineData("knowledge")] [InlineData("showcase")]
    public async Task RealDocumentReceiverCommitsItsTypedHeaderAndRawCollectionsWithoutAServiceRequest(string kind)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock);
        using var review = new ActionReviewViewModel(session); using var document = ReviewerRootEditor(session, review);
        var row = ReviewerRootDocument(session.CurrentProfile!.Id, kind); var old = document.DraftCollections.ToArray();
        var calls = 0; gateway.Route = (_, _) => { calls++; throw new InvalidOperationException("Receiver must be synchronous"); };
        var notices = new List<string>(); document.PropertyChanged += (_, args) => { if (args.PropertyName is { } name) notices.Add(name); };
        Assert.True(document.TryEditDraft(row)); Assert.Same(row, document.Selected); Assert.True(document.IsEditing);
        Assert.Equal(row.Title, document.Title); Assert.Equal(row.Body, document.Body); Assert.Equal(row.Revision.ToString(), document.CaptureDraft()["revision"]!.GetValue<string>());
        Assert.Equal(row.Media, document.UploadedMedia); Assert.Equal(row.Showcase?.Steps ?? [], document.TutorialSteps);
        Assert.Equal(row.Knowledge?.TaxonMappings ?? [], document.TaxonMappings);
        var current = document.DraftCollections.ToArray(); Assert.Equal(3, current.Length);
        for (var index = 0; index < current.Length; index++) Assert.NotSame(old[index], current[index]);
        Assert.True(notices.IndexOf(nameof(DocumentsViewModel.DraftCollections)) < notices.IndexOf(nameof(DocumentsViewModel.Title)));
        Assert.False(document.HasDraft); Assert.Equal(0, calls);
    }
    [AvaloniaTheory]
    [MemberData(nameof(ReviewerReceiverCallbacks))]
    public async Task RealDocumentReceiverCannotResumeAcrossItsBorrowedScalarOrCollectionNotification(string name, bool changed, string boundary)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock);
        using var review = new ActionReviewViewModel(session); using var document = ReviewerRootEditor(session, review);
        var row = ReviewerRootDocument(session.CurrentProfile!.Id); var fired = false;
        void Retire(string? actual)
        {
            if (fired || actual != name) return; fired = true;
            if (boundary == "dispose") document.Dispose();
            else
            {
                if (boundary == "clear") document.ClearPrivateContext();
                if (boundary == "actor-aba") { var actor = session.CurrentProfile!; session.CurrentProfile = actor with { Id = Guid.NewGuid() }; session.CurrentProfile = actor; }
                document.Title = "Newer exact raw title";
            }
        }
        PropertyChangingEventHandler changing = (_, args) => { if (!changed) Retire(args.PropertyName); };
        PropertyChangedEventHandler after = (_, args) => { if (changed) Retire(args.PropertyName); };
        document.PropertyChanging += changing; document.PropertyChanged += after;
        try
        {
            Assert.False(document.TryEditDraft(row)); Assert.True(fired);
            if (boundary == "dispose") { Assert.False(document.IsEditing); Assert.Equal("", document.Title); }
            else Assert.Equal("Newer exact raw title", document.Title);
            if (boundary is "clear" or "actor-aba" or "dispose")
            { Assert.Null(document.Selected); Assert.Empty(document.UploadedMedia); Assert.Empty(document.TutorialSteps); Assert.Empty(document.TaxonMappings); }
        }
        finally { document.PropertyChanging -= changing; document.PropertyChanged -= after; }
    }
    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task ReceiverPreservesOriginalObserverFailureAndTheActuallyRetiredRoot(bool changed)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock);
        using var review = new ActionReviewViewModel(session); using var document = ReviewerRootEditor(session, review);
        var row = ReviewerRootDocument(session.CurrentProfile!.Id); var failure = new InvalidOperationException("Original receiver observer"); var fired = false;
        void Fail(string? name)
        {
            if (fired || name != nameof(DocumentsViewModel.Title)) return; fired = true;
            document.ClearPrivateContext(); throw failure;
        }
        PropertyChangingEventHandler before = (_, args) => { if (!changed) Fail(args.PropertyName); };
        PropertyChangedEventHandler after = (_, args) => { if (changed) Fail(args.PropertyName); };
        document.PropertyChanging += before; document.PropertyChanged += after;
        try { Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => document.TryEditDraft(row))); Assert.True(fired); Assert.Equal("", document.Title); Assert.Null(document.Selected); }
        finally { document.PropertyChanging -= before; document.PropertyChanged -= after; }
    }
    [AvaloniaFact]
    public async Task ReceiverRefusesWrongOwnerAndDirtyEditorButKeepsNormalSelectedEditorAndCorrectionPaths()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock);
        using var review = new ActionReviewViewModel(session); using var document = ReviewerRootEditor(session, review);
        var row = ReviewerRootDocument(session.CurrentProfile!.Id);
        Assert.False(document.TryEditDraft(row with { OwnerProfileId = Guid.NewGuid() })); Assert.False(document.IsEditing);
        document.Selected = row; document.EditSelectedCommand.Execute(null); Assert.True(document.IsEditing); Assert.Equal(row.Title, document.Title);
        document.Title = "Unsent current edit"; Assert.True(document.HasDraft); Assert.False(document.TryEditDraft(row with { Id = Guid.NewGuid() }));
        Assert.Equal("Unsent current edit", document.Title); document.ClearPrivateContext();
        session.CurrentProfile = session.CurrentProfile! with { CanProposeKnowledgeCorrection = true };
        document.Selected = row with { Status = "published", Visibility = "public", PublishedAtUtc = PostReturnTime };
        document.ProposeCorrectionCommand.Execute(null); Assert.True(document.IsEditing); Assert.True(document.IsCorrection);
        Assert.Equal("", document.SourceTitle); Assert.Equal("", document.SourceUrl); Assert.True(document.HasDraft);
    }
    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task MainActualSynchronousAdoptedDraftCallbackNavigatesOnlyForItsCurrentReceiver(bool retire)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock);
        var (workspace, main) = CreatePlaybackShell(session, new IntentPlayback()); var document = workspace.Atlas;
        var oldModule = main.SelectedModule; var fired = false; Exception? first = null;
        PropertyChangingEventHandler changing = (_, args) =>
        {
            if (!retire || fired || args.PropertyName != nameof(DocumentsViewModel.Title)) return; fired = true;
            document.ClearPrivateContext(); document.Title = "Newer host editor";
        };
        document.PropertyChanging += changing;
        try
        {
            var actual = workspace.Moderation.Ingestion.OpenDraft!(ReviewerRootDocument(session.CurrentProfile!.Id));
            Assert.True(actual.IsCompleted); Assert.Equal(!retire, await actual);
            if (retire) { Assert.Same(oldModule, main.SelectedModule); Assert.Equal("Newer host editor", document.Title); }
            else { Assert.Equal("atlas", main.SelectedModule!.Id); Assert.Equal("Received private title", document.Title); }
        }
        catch (Exception error) { first = error; throw; }
        finally
        {
            document.PropertyChanging -= changing; var cleanup = new PresentationCleanup(first);
            try { await main.PrepareShutdownAsync(); } catch (Exception error) { cleanup.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
            cleanup.Attempt(main.Dispose); cleanup.ThrowIfFailed();
        }
    }
    [AvaloniaFact]
    public async Task PreviousCancellationCallbackMayOpenANewerEditorAndLateParentClearMustNotRetireIt()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock);
        using var review = new ActionReviewViewModel(session); using var document = ReviewerRootEditor(session, review);
        var entered = PresentationSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationTokenRegistration cancellation = default; Task? original = null; Exception? first = null; var opened = false;
        gateway.Route = (request, ct) =>
        {
            Assert.StartsWith("/api/v1/content/documents", request.RequestUri!.AbsolutePath);
            cancellation = ct.Register(() =>
            {
                opened = document.TryEditDraft(ReviewerRootDocument(session.CurrentProfile!.Id));
                document.Status = "Newer receiver status";
            });
            entered.TrySetResult(); return response.Task;
        };
        try
        {
            original = document.RefreshCommand.ExecuteAsync(null); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            session.ProfileChoice = session.Profiles[1]; Assert.True(opened);
            Assert.Equal("Received private title", document.Title); Assert.Equal("Newer receiver status", document.Status);
            response.TrySetResult(PresentationJson(new Page<ContentDocumentDto>([], null, null), PlatformJsonContext.Default.DocumentPage));
            await original; Assert.Equal("Received private title", document.Title); Assert.Equal("Newer receiver status", document.Status);
            document.ClearPrivateContext(); Assert.Equal("", document.Title); Assert.False(document.IsEditing); Assert.Null(document.Selected);
        }
        catch (Exception error) { first = error; throw; }
        finally
        {
            response.TrySetResult(PresentationJson(new Page<ContentDocumentDto>([], null, null), PlatformJsonContext.Default.DocumentPage));
            await SettlePostReturn(first, cancellation.Dispose, original);
        }
    }
    private sealed class ReviewerDraftRows : INotifyCollectionChanged
    {
        private NotifyCollectionChangedEventHandler? handlers;
        internal int Adds, Removes; internal Exception? RemoveFailure;
        public event NotifyCollectionChangedEventHandler? CollectionChanged
        {
            add { Adds++; handlers += value; }
            remove { Removes++; if (RemoveFailure is { } error) throw error; handlers -= value; }
        }
        internal void Raise() => handlers?.Invoke(this, new(NotifyCollectionChangedAction.Reset));
        internal void ReleaseFixtureListeners() => handlers = null;
    }
    private sealed class ReviewerDraftProbe(CloudSessionViewModel session) : ConnectedFeatureViewModel(session)
    {
        internal ReviewerDraftRows Rows = new(); internal int Captures;
        public override IEnumerable<INotifyCollectionChanged> DraftCollections => [Rows];
        public override System.Text.Json.Nodes.JsonObject CaptureDraft() { Captures++; return new() { ["version"] = 1, ["value"] = "synthetic" }; }
        internal void Notice() => OnPropertyChanged(nameof(DraftCollections));
        internal void Scalar() => OnPropertyChanged("SyntheticScalar");
    }
    private static async Task SettleReviewerCoordinator(Exception? first, DraftPersistenceCoordinator coordinator, params Action[] cleanupActions)
    {
        var cleanup = new PresentationCleanup(first);
        try { await coordinator.CloseAutomatic(); } catch (Exception error) { cleanup.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
        try { await coordinator.CloseExplicit(); } catch (Exception error) { cleanup.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
        cleanup.Attempt(coordinator.Dispose); foreach (var action in cleanupActions) cleanup.Attempt(action); cleanup.ThrowIfFailed();
    }
    [Fact] // This actual coordinator remains usable without constructing an Avalonia/Review root.
    public async Task ManagedDraftCoordinatorRejectsRetiredSenderBeforeNoticeAndDoesNotRebindForOrdinaryScalarEdits()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock);
        using var feature = new ReviewerDraftProbe(session); var originalRows = feature.Rows; var swapped = false;
        NotifyCollectionChangedEventHandler firstListener = (_, _) => { if (!swapped) { swapped = true; feature.Rows = new(); } };
        originalRows.CollectionChanged += firstListener;
        var coordinator = new DraftPersistenceCoordinator(session, new ConnectedDraftStore(new SecureStorage(), Path.Combine(_directory, "reviewer-coordinator-" + Guid.NewGuid().ToString("N"))),
            new Dictionary<string, ConnectedFeatureViewModel> { ["probe"] = feature }); Exception? first = null;
        try
        {
            originalRows.Raise(); Assert.True(swapped); Assert.Equal(0, feature.Captures);
            feature.Notice(); Assert.True(feature.Captures > 0); var current = feature.Rows; var adds = current.Adds; var removes = current.Removes;
            feature.Scalar(); feature.Scalar(); Assert.Equal(adds, current.Adds); Assert.Equal(removes, current.Removes);
            var beforeOld = feature.Captures; originalRows.Raise(); Assert.Equal(beforeOld, feature.Captures);
            current.Raise(); Assert.True(feature.Captures > beforeOld);
        }
        catch (Exception error) { first = error; throw; }
        finally { await SettleReviewerCoordinator(first, coordinator, () => originalRows.CollectionChanged -= firstListener); }
    }
    [Fact]
    public async Task CoordinatorRetiresBindingBeforeThrowingOriginalDetachAndKeepsThatOriginalFailure()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock);
        using var feature = new ReviewerDraftProbe(session); var rows = feature.Rows;
        var coordinator = new DraftPersistenceCoordinator(session, new ConnectedDraftStore(new SecureStorage(), Path.Combine(_directory, "reviewer-detach-" + Guid.NewGuid().ToString("N"))),
            new Dictionary<string, ConnectedFeatureViewModel> { ["probe"] = feature });
        var failure = new InvalidOperationException("Original event removal"); rows.RemoveFailure = failure;
        try
        {
            Assert.Same(failure, Assert.Throws<InvalidOperationException>(coordinator.Dispose)); var captures = feature.Captures;
            rows.Raise(); Assert.Equal(captures, feature.Captures); Assert.Equal(1, rows.Removes);
        }
        finally
        {
            rows.RemoveFailure = null; rows.ReleaseFixtureListeners(); // test-owned source; no production detach-success claim
            coordinator.Dispose(); // already disposed: no automatic replay of the held original removal
        }
    }
    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task RealDocumentRawCollectionHandoverRebindsPersistenceAndOldInflightListenerCannotCaptureIt(bool noticeThrows)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock);
        using var review = new ActionReviewViewModel(session); using var document = ReviewerRootEditor(session, review); using var probe = new ReviewerDraftProbe(session);
        var old = document.UploadedMedia; var cleared = false; var secondSawCurrent = false; var afterClear = 0; Exception? first = null;
        NotifyCollectionChangedEventHandler firstListener = (_, _) =>
        {
            if (cleared) return; cleared = true; document.ClearPrivateContext(); afterClear = probe.Captures;
        };
        old.CollectionChanged += firstListener;
        var coordinator = new DraftPersistenceCoordinator(session, new ConnectedDraftStore(new SecureStorage(), Path.Combine(_directory, "reviewer-raw-roster-" + Guid.NewGuid().ToString("N"))),
            new Dictionary<string, ConnectedFeatureViewModel> { ["document"] = document, ["probe"] = probe });
        NotifyCollectionChangedEventHandler secondListener = (_, _) => { secondSawCurrent = !ReferenceEquals(old, document.UploadedMedia); };
        old.CollectionChanged += secondListener;
        var notificationFailure = new InvalidOperationException("Original roster observer"); var thrown = false;
        PropertyChangedEventHandler fail = (_, args) =>
        {
            if (noticeThrows && !thrown && args.PropertyName == nameof(DocumentsViewModel.DraftCollections)) { thrown = true; throw notificationFailure; }
        };
        document.PropertyChanged += fail;
        try
        {
            if (noticeThrows)
            {
                Assert.Same(notificationFailure, Assert.Throws<InvalidOperationException>(() => old.Add(new() { Id = Guid.NewGuid() })));
                Assert.True(thrown); document.PropertyChanged -= fail;
                document.Title = "New explicit edit retries its pending roster notice";
            }
            else
            {
                old.Add(new() { Id = Guid.NewGuid() }); Assert.True(secondSawCurrent); Assert.Equal(afterClear, probe.Captures);
            }
            Assert.NotSame(old, document.UploadedMedia); var beforeOld = probe.Captures; old.Add(new() { Id = Guid.NewGuid() }); Assert.Equal(beforeOld, probe.Captures);
            document.UploadedMedia.Add(new() { Id = Guid.NewGuid() }); Assert.True(probe.Captures > beforeOld);
        }
        catch (Exception error) { first = error; throw; }
        finally
        {
            await SettleReviewerCoordinator(first, coordinator, () => document.PropertyChanged -= fail,
                () => old.CollectionChanged -= firstListener, () => old.CollectionChanged -= secondListener);
        }
    }

    [AvaloniaTheory]
    [InlineData("media", false, false)] [InlineData("media", false, true)]
    [InlineData("media", true, false)] [InlineData("media", true, true)]
    [InlineData("steps", false, false)] [InlineData("steps", false, true)]
    [InlineData("steps", true, false)] [InlineData("steps", true, true)]
    [InlineData("mappings", false, false)] [InlineData("mappings", false, true)]
    [InlineData("mappings", true, false)] [InlineData("mappings", true, true)]
    public async Task ReceiverDoesNotAdoptALaterRawCollectionMutationOrItsAbaAsAnOwnedScalarNotice(string collection, bool changed, bool aba)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock);
        using var review = new ActionReviewViewModel(session); using var document = ReviewerRootEditor(session, review);
        var row = ReviewerRootDocument(session.CurrentProfile!.Id); var fired = false; string? laterSnapshot = null;
        void Edit(string? name)
        {
            if (fired || name != nameof(DocumentsViewModel.Title)) return; fired = true;
            if (collection == "media")
            {
                var rows = document.UploadedMedia; var later = new MediaDto { Id = Guid.NewGuid(), Revision = 8 };
                rows.Add(later); if (aba) rows.Remove(later);
            }
            else if (collection == "steps")
            {
                var rows = document.TutorialSteps; var later = new TutorialStepDto(8, "Later exact step", "Raw", null);
                rows.Add(later); if (aba) rows.Remove(later);
            }
            else
            {
                var rows = document.TaxonMappings; var later = new TaxonMappingDto("later", "dataset", "2", "taxon", null);
                rows.Add(later); if (aba) rows.Remove(later);
            }
            laterSnapshot = document.CaptureDraft().ToJsonString();
        }
        PropertyChangingEventHandler before = (_, args) => { if (!changed) Edit(args.PropertyName); };
        PropertyChangedEventHandler after = (_, args) => { if (changed) Edit(args.PropertyName); };
        document.PropertyChanging += before; document.PropertyChanged += after;
        try
        {
            Assert.False(document.TryEditDraft(row)); Assert.True(fired); Assert.NotNull(laterSnapshot);
            Assert.Equal(laterSnapshot, document.CaptureDraft().ToJsonString());
            Assert.Equal(changed ? row.Title : "", document.Title);
        }
        finally { document.PropertyChanging -= before; document.PropertyChanged -= after; }
    }

    [AvaloniaFact]
    public async Task ARealRawRevisionOverflowCannotBeSwallowedToReauthorizeTheOldReceiver()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock);
        using var review = new ActionReviewViewModel(session); using var document = ReviewerRootEditor(session, review);
        var field = typeof(DocumentsViewModel).GetField("_inputRevision", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        field.SetValue(document, long.MaxValue); OverflowException? original = null; var fired = false;
        PropertyChangingEventHandler changing = (_, args) =>
        {
            if (fired || args.PropertyName != nameof(DocumentsViewModel.Title)) return; fired = true;
            try { document.UploadedMedia.Add(new() { Id = Guid.NewGuid() }); }
            catch (OverflowException error) { original = error; } // the borrowed listener deliberately catches its own edit failure
        };
        document.PropertyChanging += changing;
        try
        {
            Assert.False(document.TryEditDraft(ReviewerRootDocument(session.CurrentProfile!.Id))); Assert.True(fired); Assert.NotNull(original);
            Assert.Same(original, document.FormBookkeepingFailure); Assert.Equal("", document.Title); Assert.False(document.IsEditing);
            Assert.False(document.TryEditDraft(ReviewerRootDocument(session.CurrentProfile!.Id))); Assert.Single(document.UploadedMedia);
        }
        finally { document.PropertyChanging -= changing; }
    }

    [AvaloniaTheory]
    [InlineData("showcase")] [InlineData("knowledge")]
    public async Task ReceiverOwnsRawDetailNullBeforeTheActualCollectionBindingReset(string kind)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock);
        using var review = new ActionReviewViewModel(session); using var document = ReviewerRootEditor(session, review);
        var row = ReviewerRootDocument(session.CurrentProfile!.Id, kind); Assert.True(document.TryEditDraft(row));
        if (kind == "showcase") document.SelectedStep = Assert.Single(document.TutorialSteps);
        else document.SelectedMapping = Assert.Single(document.TaxonMappings);
        Assert.False(document.HasDraft); var bindingReset = false;
        PropertyChangedEventHandler binding = (_, args) =>
        {
            if (kind == "showcase" && args.PropertyName == nameof(DocumentsViewModel.TutorialSteps))
            { bindingReset = true; document.SelectedStep = null; }
            if (kind == "knowledge" && args.PropertyName == nameof(DocumentsViewModel.TaxonMappings))
            { bindingReset = true; document.SelectedMapping = null; }
        };
        document.PropertyChanged += binding;
        try
        {
            Assert.True(document.TryEditDraft(row with { Id = Guid.NewGuid(), Title = "Next received title" })); Assert.True(bindingReset);
            Assert.Null(document.SelectedStep); Assert.Null(document.SelectedMapping); Assert.Equal("Next received title", document.Title); Assert.False(document.HasDraft);
        }
        finally { document.PropertyChanged -= binding; }
    }

    [AvaloniaTheory]
    [InlineData("knowledge")] [InlineData("showcase")]
    public async Task SelectedPublishesItsActualChangedAfterOwnedMediaSourceAndCursorFacts(string kind)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock);
        using var review = new ActionReviewViewModel(session); using var document = ReviewerRootEditor(session, review);
        var row = ReviewerRootDocument(session.CurrentProfile!.Id, kind) with { ContributionsNextCursor = "credits-next", TranslationsNextCursor = "translations-next" };
        var credits = document.SelectedContributions; var metadata = document.TranslationMetadata;
        var revisions = document.Revisions; var translations = document.TranslationResults; var notices = 0;
        PropertyChangedEventHandler changed = (_, args) =>
        {
            if (args.PropertyName != nameof(DocumentsViewModel.Selected)) return;
            notices++; Assert.Same(row, document.Selected); Assert.Same(row.Media[0], document.SelectedMedia);
            Assert.Same(row.Sources[0], document.SelectedSource); Assert.True(document.HasMoreContributions);
            Assert.True(document.HasMoreTranslationMetadata); Assert.Null(document.SelectedTutorialStep); Assert.Null(document.SelectedTranslation);
        };
        document.PropertyChanged += changed;
        try
        {
            document.Selected = row; Assert.Equal(1, notices);
            Assert.Same(credits, document.SelectedContributions); Assert.Same(metadata, document.TranslationMetadata);
            Assert.Same(revisions, document.Revisions); Assert.Same(translations, document.TranslationResults);
            document.Selected = row; Assert.Equal(1, notices); // original equality suppression
        }
        finally { document.PropertyChanged -= changed; }
    }
    [AvaloniaTheory]
    [InlineData("later-selection")] [InlineData("actor-clear")]
    public async Task SelectedOwnedFactsDoNotAdoptAReentrantLaterRootAsTheirChangedReceipt(string boundary)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock);
        using var review = new ActionReviewViewModel(session); using var document = ReviewerRootEditor(session, review);
        var original = ReviewerRootDocument(session.CurrentProfile!.Id); var later = original with { Id = Guid.NewGuid(), Title = "Later selection" };
        var entered = false; var oldNotices = 0;
        PropertyChangedEventHandler replaced = (_, args) =>
        {
            if (entered || args.PropertyName != nameof(DocumentsViewModel.SelectedMedia)) return; entered = true;
            if (boundary == "later-selection") document.Selected = later;
            else session.ProfileChoice = session.Profiles[1];
        };
        PropertyChangedEventHandler observed = (_, args) =>
        { if (args.PropertyName == nameof(DocumentsViewModel.Selected) && ReferenceEquals(document.Selected, original)) oldNotices++; };
        document.PropertyChanged += replaced; document.PropertyChanged += observed;
        try
        {
            document.Selected = original; Assert.True(entered); Assert.Equal(0, oldNotices);
            if (boundary == "later-selection") { Assert.Same(later, document.Selected); Assert.Same(later.Media[0], document.SelectedMedia); }
            else { Assert.Null(document.Selected); Assert.Null(document.SelectedMedia); Assert.Null(document.SelectedSource); }
        }
        finally { document.PropertyChanged -= replaced; document.PropertyChanged -= observed; }
    }
    [AvaloniaFact]
    public async Task ActualOwnedGetSelectionKeepsItsFourWatchedRosterReceiversAndContinuesPaging()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock);
        using var review = new ActionReviewViewModel(session); using var document = ReviewerRootEditor(session, review);
        document.Kind = "knowledge";
        var old = ReviewerRootDocument(session.CurrentProfile!.Id); document.Selected = old;
        var current = old with { Id = Guid.NewGuid(), Title = "Current GET row" }; var calls = 0;
        var credits = document.SelectedContributions; var metadata = document.TranslationMetadata;
        var revisions = document.Revisions; var translations = document.TranslationResults;
        gateway.Route = (request, _) =>
        {
            Assert.Equal("/api/v1/content/documents", request.RequestUri!.AbsolutePath); calls++;
            return Task.FromResult(PresentationJson(new Page<ContentDocumentDto>([current], "next-page", null), PlatformJsonContext.Default.DocumentPage));
        };
        await document.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(1, calls); Assert.Equal(current, Assert.Single(document.Documents)); Assert.Null(document.Selected);
        Assert.True(document.HasMore); Assert.False(document.IsBusy);
        Assert.Same(credits, document.SelectedContributions); Assert.Same(metadata, document.TranslationMetadata);
        Assert.Same(revisions, document.Revisions); Assert.Same(translations, document.TranslationResults);
    }
    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task InitialRawAliasesNeverBecomeTheSafeFallbackEvenWhenRealGenerationPreparationFails(bool exhaustGeneration)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock);
        using var review = new ActionReviewViewModel(session); using var document = ReviewerRootEditor(session, review);
        var oldMedia = document.UploadedMedia; var oldSteps = document.TutorialSteps; var oldMappings = document.TaxonMappings;
        var oldCredits = document.SelectedContributions; var oldMetadata = document.TranslationMetadata;
        var oldRevisions = document.Revisions; var oldTranslations = document.TranslationResults;
        document.Title = "Private old title"; oldMedia.Add(new() { Id = Guid.NewGuid(), FileName = "Old secret" });
        if (exhaustGeneration)
        {
            // Deterministic managed boundary setup, not a new production seam or an OOM claim.
            var generation = typeof(DocumentsViewModel).GetProperty("_editorGeneration", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            generation.SetValue(document, long.MaxValue);
            var original = Assert.Throws<OverflowException>(document.ClearPrivateContext);
            Assert.Same(original, document.FormBookkeepingFailure); Assert.Equal("", document.Title); Assert.Null(document.Selected);
            Assert.False(document.TryEditDraft(ReviewerRootDocument(session.CurrentProfile!.Id)));
            Assert.Same(original, Assert.Throws<OverflowException>(() => document.Title = "Cannot reopen failed root"));
        }
        else document.ClearPrivateContext();
        Assert.NotSame(oldMedia, document.UploadedMedia); Assert.NotSame(oldSteps, document.TutorialSteps); Assert.NotSame(oldMappings, document.TaxonMappings);
        Assert.NotSame(oldCredits, document.SelectedContributions); Assert.NotSame(oldMetadata, document.TranslationMetadata);
        Assert.NotSame(oldRevisions, document.Revisions); Assert.NotSame(oldTranslations, document.TranslationResults);
        oldMedia.Add(new() { Id = Guid.NewGuid(), FileName = "Retired alias" });
        oldSteps.Add(new(1, "Retired", "Still an old alias", null)); oldMappings.Add(new("old", "old", "1", "taxon", null));
        Assert.Empty(document.UploadedMedia); Assert.Empty(document.TutorialSteps); Assert.Empty(document.TaxonMappings);
        Assert.Equal("", document.Title); Assert.False(document.IsEditing);
    }
    public static IEnumerable<object[]> ReviewerCacheRetirementCases() => ReviewerFamilies.SelectMany(name => new[] { "busy", "pending", "settled" }.Select(boundary => new object[] { name, boundary }));
    [AvaloniaTheory] [MemberData(nameof(ReviewerCacheRetirementCases))]
    public async Task NewLatestReviewerCacheDetachesWithoutErasingOriginalInvocationFacts(string name, string boundary)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock); using var f = ReviewerCase(name, session);
        var started = PresentationSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reply = f.Reply(); var calls = 0; var retired = false; Task? original = null; object? actualWork = null; Exception? first = null;
        gateway.Route = (_, _) => { calls++; started.TrySetResult(); return response.Task; };
        PropertyChangingEventHandler retire = (_, args) =>
        {
            if (boundary != "busy" || retired || args.PropertyName != nameof(f.Feature.IsBusy)) return;
            actualWork = f.CapturedWork(); Assert.NotNull(actualWork); retired = true; f.Feature.ClearPrivateContext();
        };
        f.Feature.PropertyChanging += retire;
        try
        {
            original = f.Submit();
            if (boundary == "busy") { await original.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); Assert.True(retired); Assert.Equal(0, calls); }
            else
            {
                await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
                actualWork = f.CapturedWork(); Assert.NotNull(actualWork); Assert.Same(original, f.Original());
                if (boundary == "settled") { response.TrySetResult(reply); await original; Assert.True(f.Returned()); }
                f.Feature.ClearPrivateContext(); response.TrySetResult(reply); await original;
            }
            Assert.True(f.LatestDetached()); Assert.Same(actualWork, f.CapturedWork()); Assert.Same(original, f.Original());
            Assert.True(original.IsCompleted); if (boundary != "busy") Assert.True(f.Post()!.IsCompleted);
        }
        catch (Exception error) { first = error; throw; }
        finally { response.TrySetResult(reply); await SettlePostReturn(first, () => f.Feature.PropertyChanging -= retire, original); }
    }
    [AvaloniaTheory]
    [InlineData("accept")] [InlineData("discovery")]
    public async Task LateInheritedClearDoesNotDetachTheActualNewerCancellationCallbackWork(string name)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock); using var f = ReviewerCase(name, session);
        var started = PresentationSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reply = f.Reply(); CancellationTokenRegistration registration = default; object? replacementWork = null;
        Task? original = null; Task? replacement = null; Exception? first = null; var calls = 0;
        gateway.Route = (_, ct) =>
        {
            Assert.Equal(1, ++calls); // replacement while original Busy is held must not enter another request
            registration = ct.Register(() =>
            {
                if (f.Feature is IngestionReviewViewModel ingestion)
                {
                    ingestion.Selected = PostProposal(Guid.NewGuid(), "New callback proposal"); ingestion.Reason = "New callback reason";
                    replacement = ingestion.RejectCommand.ExecuteAsync(null); replacementWork = ingestion.LastProposalMutation;
                }
                else
                {
                    var moderation = (ModerationViewModel)f.Feature;
                    moderation.Selected = new(Guid.NewGuid(), "discovery", 1, "New callback row", "", "pending", []);
                    replacement = moderation.SelectDiscoveryCommand.ExecuteAsync(null); replacementWork = moderation.LastReviewerRequest;
                }
            });
            started.TrySetResult(); return response.Task;
        };
        try
        {
            original = f.Submit(); await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var originalWork = f.CapturedWork(); session.ProfileChoice = session.Profiles[1];
            Assert.NotNull(replacementWork); Assert.NotSame(originalWork, replacementWork);
            if (f.Feature is IngestionReviewViewModel ingestion) Assert.Same(replacementWork, ingestion.LastProposalMutation);
            else Assert.Same(replacementWork, ((ModerationViewModel)f.Feature).LastReviewerRequest);
            response.TrySetResult(reply); await original; if (replacement is not null) await replacement; Assert.Equal(1, calls);
        }
        catch (Exception error) { first = error; throw; }
        finally
        {
            response.TrySetResult(reply); // release before either original full-Task join
            var cleanup = new PresentationCleanup(first);
            foreach (var actual in new[] { original, replacement })
            {
                if (actual is null) continue;
                try { await actual; }
                catch (Exception error)
                {
                    if (!ReferenceEquals(error, first))
                        cleanup.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw());
                }
            }
            cleanup.Attempt(registration.Dispose); // original registration detaches after both joins
            cleanup.ThrowIfFailed();
        }
    }

    // R1153: actual queue/commands and their original authenticated transport/player owners.
    // All new and changed cases remain UNRUN_NOT_PARSED_NOT_COMPILED.
    private static MediaDto R1153CaptionGrant(ModerationRow row) => new()
    {
        Id = row.MediaId!.Value, Revision = row.SourceRevision!.Value, FileName = "Selected review.mp4",
        Url = "https://review.example/clip.mp4", ContentType = "video/mp4", Status = "ready",
        Captions = [new("en", "unreviewed", "https://review.example/selected.vtt", null)
        { Id = row.Id, Status = "pending-review", SourceRevision = row.SourceRevision.Value }]
    };
    [AvaloniaFact]
    public async Task R1153ActualCaptionQueueRetainsItsSourceRevisionAndOpensOnlyThatSelectedPendingCaption()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock);
        var player = new IntentPlayback(); using var vm = new ModerationViewModel(session, player);
        var caption = new CaptionReviewDto(Guid.NewGuid(), Guid.NewGuid(), session.CurrentProfile!.Id, "en", "Original review transcript", "unreviewed", "pending-review", 5, 9);
        var gets = 0; var posts = 0; MediaDto? reply = null;
        gateway.Route = (request, _) =>
        {
            if (request.Method == HttpMethod.Get)
            {
                Assert.Equal("/api/v1/content/moderation/captions", request.RequestUri!.AbsolutePath); gets++;
                return Task.FromResult(PresentationJson(new Page<CaptionReviewDto>([caption], null, 1), PlatformJsonContext.Default.CaptionReviewPage));
            }
            Assert.Equal(HttpMethod.Post, request.Method); Assert.Equal($"/api/v1/content/moderation/captions/{caption.Id:D}/playback", request.RequestUri!.AbsolutePath); posts++;
            return Task.FromResult(PresentationJson(reply!, PlatformJsonContext.Default.MediaDto));
        };
        vm.Queue = vm.Queues.Single(queue => queue.Id == "captions"); await vm.RefreshCommand.ExecuteAsync(null);
        var row = Assert.Single(vm.Rows); Assert.Equal(caption.MediaId, row.MediaId); Assert.Equal(caption.SourceRevision, row.SourceRevision); Assert.Equal(caption.Revision, row.Revision);
        vm.Selected = row; vm.Reason = "Original exact reason"; vm.Decision = "approved"; reply = R1153CaptionGrant(row);
        var original = vm.PreviewCaptionCommand.ExecuteAsync(null); await original;
        var work = vm.LastReviewerRequest!; Assert.Same(original, work.OriginalRequestTask); Assert.Same(await Assert.IsAssignableFrom<Task<MediaDto>>(work.ActualPostTask), work.ActualReturnedMedia);
        var opened = Assert.Single(player.Requests); Assert.Equal(caption.MediaId, opened.MediaId); Assert.Equal(caption.Id, Assert.Single(opened.Captions).Id);
        Assert.Equal(1, gets); Assert.Equal(1, posts); Assert.Same(row, vm.Selected); Assert.Equal("Original exact reason", vm.Reason); Assert.Equal("approved", vm.Decision); Assert.False(vm.IsBusy);
    }
    [AvaloniaTheory]
    [InlineData("id")] [InlineData("revision")] [InlineData("status")] [InlineData("type")]
    [InlineData("caption-id")] [InlineData("caption-status")] [InlineData("caption-source")] [InlineData("caption-absent")]
    public async Task R1153CaptionGrantMustMatchOriginalMediaAndPendingCaptionBeforeAnyBorrowedCloseOrOpen(string damage)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock);
        var player = new IntentPlayback(); using var vm = new ModerationViewModel(session, player);
        var row = new ModerationRow(Guid.NewGuid(), "captions", 7, "Selected caption", "", "pending-review", [], MediaId: Guid.NewGuid(), SourceRevision: 3);
        vm.Rows.Add(row); vm.Selected = row; vm.Reason = "Keep original raw reason"; vm.Decision = "rejected";
        var media = R1153CaptionGrant(row); var caption = media.Captions[0];
        media = damage switch
        {
            "id" => media with { Id = Guid.NewGuid() }, "revision" => media with { Revision = 4 },
            "status" => media with { Status = "processing" }, "type" => media with { ContentType = "image/png" },
            "caption-id" => media with { Captions = [caption with { Id = Guid.NewGuid() }] },
            "caption-status" => media with { Captions = [caption with { Status = "approved" }] },
            "caption-source" => media with { Captions = [caption with { SourceRevision = 2 }] },
            _ => media with { Captions = [] }
        };
        var posts = 0; var closes = 0; vm.PlaybackCloseBarrier = () => { closes++; return Task.CompletedTask; };
        gateway.Route = (request, _) => { Assert.Equal($"/api/v1/content/moderation/captions/{row.Id:D}/playback", request.RequestUri!.AbsolutePath); posts++; return Task.FromResult(PresentationJson(media, PlatformJsonContext.Default.MediaDto)); };
        var original = vm.PreviewCaptionCommand.ExecuteAsync(null); await original;
        var work = vm.LastReviewerRequest!; Assert.True(work.ResponseReturned); Assert.Same(original, work.OriginalRequestTask);
        Assert.Same(await Assert.IsAssignableFrom<Task<MediaDto>>(work.ActualPostTask), work.ActualReturnedMedia);
        Assert.Equal(1, posts); Assert.Equal(0, closes); Assert.Empty(player.Requests); Assert.Null(work.ActualCloseTask); Assert.Null(work.ActualOpenTask);
        Assert.Equal(AppText.Get("ui.media.playback.selection.mismatch"), vm.Status); Assert.Same(row, vm.Selected);
        Assert.Equal("Keep original raw reason", vm.Reason); Assert.Equal("rejected", vm.Decision); Assert.False(vm.IsBusy);
    }
    [AvaloniaTheory] [InlineData("id")] [InlineData("status")] [InlineData("revision")] [InlineData("detail-selection")]
    public async Task R1153GuardianProofUsesTheSelectedVerificationAndItsIndependentEvidenceId(string damage)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock);
        var player = new IntentPlayback(); using var vm = new ModerationViewModel(session, player);
        var row = new ModerationRow(Guid.NewGuid(), "guardian-verifications", 0, "Selected guardian", "", "submitted", []); var evidenceId = Guid.NewGuid();
        vm.Rows.Add(row); vm.Selected = row;
        vm.GuardianDetail = new(new(damage == "detail-selection" ? Guid.NewGuid() : row.Id, "submitted", "fixture", PostReturnTime, null, null), Guid.NewGuid(), "Synthetic selected guardian", null, "IN", evidenceId);
        vm.Reason = "Private original reason"; vm.Decision = "approved";
        var media = new MediaDto { Id = damage == "id" ? Guid.NewGuid() : evidenceId, Revision = damage == "revision" ? 0 : 3,
            Status = damage == "status" ? "processing" : "ready", ContentType = "application/pdf", Url = "http://refused.example/private-proof" };
        var posts = 0; gateway.Route = (request, _) => { Assert.Equal($"/api/v1/identity/moderation/guardian-verifications/{row.Id:D}/evidence", request.RequestUri!.AbsolutePath); posts++; return Task.FromResult(PresentationJson(media, PlatformJsonContext.Default.MediaDto)); };
        var original = vm.OpenGuardianEvidenceCommand.ExecuteAsync(null); await original; var work = vm.LastReviewerRequest!;
        Assert.Same(original, work.OriginalRequestTask); Assert.Equal(damage == "detail-selection" ? 0 : 1, posts);
        Assert.Equal(damage != "detail-selection", work.ResponseReturned); Assert.Null(work.ActualOpenTask); Assert.Null(vm.Preview.Image); Assert.Empty(player.Requests);
        if (work.ResponseReturned) Assert.Same(await Assert.IsAssignableFrom<Task<MediaDto>>(work.ActualPostTask), work.ActualReturnedMedia);
        Assert.Equal(AppText.Get("ui.media.playback.selection.mismatch"), vm.Status); Assert.Same(row, vm.Selected);
        Assert.Equal("Private original reason", vm.Reason); Assert.Equal("approved", vm.Decision); Assert.False(vm.IsBusy);
    }
    [AvaloniaFact]
    public async Task R1153GuardianKnownIdDoesNotInventAnExpectedRevisionOrBypassTheExistingHttpsPolicy()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock);
        var player = new IntentPlayback(); using var vm = new ModerationViewModel(session, player);
        var row = new ModerationRow(Guid.NewGuid(), "guardian-verifications", 0, "Selected guardian", "", "submitted", []); var evidenceId = Guid.NewGuid();
        vm.Selected = row; vm.GuardianDetail = new(new(row.Id, "submitted", "fixture", PostReturnTime, null, null), Guid.NewGuid(), "Synthetic owner", null, "IN", evidenceId);
        var media = new MediaDto { Id = evidenceId, Revision = 99, Status = "ready", ContentType = "application/pdf", Url = "http://refused.example/private-proof" };
        var posts = 0; gateway.Route = (_, _) => { posts++; return Task.FromResult(PresentationJson(media, PlatformJsonContext.Default.MediaDto)); };
        await vm.OpenGuardianEvidenceCommand.ExecuteAsync(null);
        Assert.Equal(1, posts); Assert.True(vm.LastReviewerRequest!.ResponseReturned); Assert.Null(vm.LastReviewerRequest.ActualOpenTask);
        Assert.Equal(AppText.Get("ui.the.restricted.evidence.has.no.ready.https.grant"), vm.Status); Assert.Null(vm.Preview.Image); Assert.Empty(player.Requests);
    }
    [AvaloniaTheory] [InlineData("media")] [InlineData("revision")]
    public async Task R1153MissingCaptionOriginalSelectionCannotEnterTransportOrPlayerWork(string missing)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock);
        var player = new IntentPlayback(); using var vm = new ModerationViewModel(session, player);
        vm.Selected = new(Guid.NewGuid(), "captions", 7, "Incomplete selected caption", "", "pending-review", [],
            MediaId: missing == "media" ? null : Guid.NewGuid(), SourceRevision: missing == "revision" ? null : 3);
        vm.Reason = "Keep private reason"; var posts = 0; var closes = 0;
        gateway.Route = (_, _) => { posts++; throw new InvalidOperationException("No incomplete selection may enter transport"); };
        vm.PlaybackCloseBarrier = () => { closes++; return Task.CompletedTask; };
        await vm.PreviewCaptionCommand.ExecuteAsync(null);
        Assert.Equal(0, posts); Assert.Equal(0, closes); Assert.Empty(player.Requests); Assert.False(vm.LastReviewerRequest!.ResponseReturned);
        Assert.Equal(AppText.Get("ui.media.playback.selection.mismatch"), vm.Status); Assert.Equal("Keep private reason", vm.Reason); Assert.False(vm.IsBusy);
    }

    [AvaloniaTheory] [InlineData("renditions-null")] [InlineData("rendition-null")] [InlineData("captions-null")] [InlineData("caption-null")]
    public async Task R1153ActualWireNullCollectionsOrEntriesCannotReachTheOriginalCloseOrPlayer(string damage)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock);
        var player = new IntentPlayback(); using var vm = new ModerationViewModel(session, player);
        var row = new ModerationRow(Guid.NewGuid(), "captions", 7, "Selected caption", "", "pending-review", [], MediaId: Guid.NewGuid(), SourceRevision: 3);
        vm.Rows.Add(row); vm.Selected = row; vm.Reason = "Retain raw private review"; vm.Decision = "approved";
        // WhenWritingNull would omit DTO nulls; inject the actual explicit wire null instead.
        var wire = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(R1153CaptionGrant(row), PlatformJsonContext.Default.MediaDto))!.AsObject();
        var field = damage.StartsWith("rendition", StringComparison.Ordinal) ? "renditions" : "captions";
        wire[field] = damage.EndsWith("s-null", StringComparison.Ordinal) ? null : new System.Text.Json.Nodes.JsonArray { null };
        var posts = 0; var closes = 0; vm.PlaybackCloseBarrier = () => { closes++; return Task.CompletedTask; };
        gateway.Route = (request, _) =>
        {
            Assert.Equal($"/api/v1/content/moderation/captions/{row.Id:D}/playback", request.RequestUri!.AbsolutePath); posts++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(wire.ToJsonString(), System.Text.Encoding.UTF8, "application/json") });
        };
        var original = vm.PreviewCaptionCommand.ExecuteAsync(null); await original; var work = vm.LastReviewerRequest!;
        var returned = await Assert.IsAssignableFrom<Task<MediaDto>>(work.ActualPostTask); Assert.Same(returned, work.ActualReturnedMedia); Assert.Same(original, work.OriginalRequestTask);
        if (field == "renditions") { if (damage == "renditions-null") Assert.Null(returned.Renditions); else Assert.Null(Assert.Single(returned.Renditions)); }
        else { if (damage == "captions-null") Assert.Null(returned.Captions); else Assert.Null(Assert.Single(returned.Captions)); }
        Assert.True(work.ResponseReturned); Assert.Equal(1, posts); Assert.Equal(0, closes); Assert.Empty(player.Requests); Assert.Null(work.ActualCloseTask); Assert.Null(work.ActualOpenTask);
        Assert.Equal(AppText.Get("ui.media.playback.selection.mismatch"), vm.Status); Assert.Same(row, vm.Selected);
        Assert.Equal("Retain raw private review", vm.Reason); Assert.Equal("approved", vm.Decision); Assert.False(vm.IsBusy);
    }
    [AvaloniaTheory] [InlineData("null")] [InlineData("empty")] [InlineData("blank")]
    public async Task R1153GuardianActualWireTypeMustExistWithoutInventingAnExpectedEvidenceType(string damage)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock);
        var player = new IntentPlayback(); using var vm = new ModerationViewModel(session, player);
        var row = new ModerationRow(Guid.NewGuid(), "guardian-verifications", 0, "Selected guardian", "", "submitted", []); var evidenceId = Guid.NewGuid();
        vm.Selected = row; vm.GuardianDetail = new(new(row.Id, "submitted", "fixture", PostReturnTime, null, null), Guid.NewGuid(), "Synthetic owner", null, "IN", evidenceId);
        vm.Reason = "Retain private decision";
        var value = new MediaDto { Id = evidenceId, Revision = 99, Status = "ready", ContentType = "application/pdf", Url = "https://review.example/private-proof" };
        var wire = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(value, PlatformJsonContext.Default.MediaDto))!.AsObject();
        wire["contentType"] = damage == "null" ? null : damage == "empty" ? "" : "  ";
        var posts = 0; gateway.Route = (request, _) =>
        {
            Assert.Equal($"/api/v1/identity/moderation/guardian-verifications/{row.Id:D}/evidence", request.RequestUri!.AbsolutePath); posts++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(wire.ToJsonString(), System.Text.Encoding.UTF8, "application/json") });
        };
        var original = vm.OpenGuardianEvidenceCommand.ExecuteAsync(null); await original; var work = vm.LastReviewerRequest!;
        var returned = await Assert.IsAssignableFrom<Task<MediaDto>>(work.ActualPostTask); Assert.Same(returned, work.ActualReturnedMedia);
        Assert.True(string.IsNullOrWhiteSpace(returned.ContentType)); Assert.True(work.ResponseReturned); Assert.Same(original, work.OriginalRequestTask);
        Assert.Equal(1, posts); Assert.Null(work.ActualOpenTask); Assert.Null(vm.Preview.Image); Assert.Empty(player.Requests);
        Assert.Equal(AppText.Get("ui.media.playback.selection.mismatch"), vm.Status); Assert.Equal("Retain private decision", vm.Reason); Assert.False(vm.IsBusy);
    }
}
