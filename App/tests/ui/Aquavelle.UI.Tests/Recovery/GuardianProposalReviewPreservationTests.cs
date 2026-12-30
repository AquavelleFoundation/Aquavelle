// SPDX-License-Identifier: MPL-2.0
using System.Collections.Specialized;
using System.ComponentModel;
using System.Net;
using System.Text.Json;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Profile;
using Aquavelle.UI.Localization;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Features.Connected;

// Original commands and real PlatformClient/HTTP boundaries. These source cases
// establish no executed child effect, durable checkpoint or native retirement.
public sealed partial class CloudSessionTests
{
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task GuardianReviewNormalDecisionRetainsExactOriginalTasksAndAllowsNextExplicitProposal(bool approved)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var people = new PeopleViewModel(session, new NoFiles(), clock);
        var a = GuardianProposal(clock, "A"); var b = GuardianProposal(clock, "B"); GuardianLoad(people, a, b);
        var paths = new List<string>(); var requests = new List<GuardianActionReviewInput>(); var actors = new List<string>();
        http.Route = (request, ct) => GuardianPost(request) ? Reply(request, ct) : null;
        async Task<HttpResponseMessage> Reply(HttpRequestMessage request, CancellationToken ct)
        {
            paths.Add(request.RequestUri!.AbsolutePath); actors.Add(Assert.Single(request.Headers.GetValues("X-Aquavelle-Profile")));
            requests.Add(await GuardianBody(request, ct)); return GuardianNoContent();
        }
        var actual = GuardianReview(people, approved); await actual;
        var first = Assert.Single(people.GuardianReviews);
        GuardianCompleted(first, actual, a, approved, session);
        Assert.Same(first.Client, session.Client); Assert.Same(first.Account, session.Account); Assert.Same(first.Profile, session.CurrentProfile);
        Assert.Equal(a.ApprovalToken, first.Proposal.ApprovalToken); Assert.Null(first.FirstFailure);
        Assert.Single(people.GuardianActions); Assert.Same(b, people.GuardianActions[0]); Assert.Null(people.GuardianAction);
        Assert.Equal(GuardianStatus(approved), people.Status);
        people.GuardianAction = b; var secondTask = GuardianReview(people, !approved); await secondTask;
        var second = people.GuardianReviews[1]; GuardianCompleted(second, secondTask, b, !approved, session);
        Assert.NotSame(first, second); Assert.NotSame(first.ProducerTask, second.ProducerTask);
        Assert.Equal(new[] { GuardianPath(a), GuardianPath(b) }, paths);
        Assert.Equal(new[] { new GuardianActionReviewInput(approved, a.PayloadSha256), new(!approved, b.PayloadSha256) }, requests);
        Assert.All(actors, actor => Assert.Equal(session.CurrentProfile!.Id.ToString("D"), actor));
        Assert.Empty(people.GuardianActions); Assert.Null(people.GuardianAction); Assert.False(people.IsBusy);
    }

    [Theory]
    [InlineData(false, false)] [InlineData(false, true)] [InlineData(true, false)] [InlineData(true, true)]
    public async Task GuardianReviewBusySelectionChangeAndA_B_AStillTransmitTheClickedProposal(bool approved, bool returnToA)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var people = new PeopleViewModel(session, new NoFiles(), clock);
        var a = GuardianProposal(clock, "A"); var b = GuardianProposal(clock, "B"); GuardianLoad(people, a, b);
        string? path = null; GuardianActionReviewInput? requestBody = null; var sends = 0;
        http.Route = (request, ct) => GuardianPost(request) ? Reply(request, ct) : null;
        async Task<HttpResponseMessage> Reply(HttpRequestMessage request, CancellationToken ct)
        { sends++; path = request.RequestUri!.AbsolutePath; requestBody = await GuardianBody(request, ct); return GuardianNoContent(); }
        PropertyChangedEventHandler change = (_, args) =>
        { if (args.PropertyName == nameof(people.IsBusy) && people.IsBusy) { people.GuardianAction = b; if (returnToA) people.GuardianAction = a; } };
        people.PropertyChanged += change; Task actual;
        try { actual = GuardianReview(people, approved); await actual; }
        finally { people.PropertyChanged -= change; }
        var work = Assert.Single(people.GuardianReviews); GuardianCompleted(work, actual, a, approved, session);
        Assert.Equal(1, sends); Assert.Equal(GuardianPath(a), path); Assert.Equal(new GuardianActionReviewInput(approved, a.PayloadSha256), requestBody);
        Assert.Same(returnToA ? a : b, people.GuardianAction); Assert.Single(people.GuardianActions); Assert.Same(b, people.GuardianActions[0]);
        Assert.Null(work.FirstFailure); Assert.False(people.IsBusy);
    }

    [Theory]
    [InlineData(false, false)] [InlineData(false, true)] [InlineData(true, false)] [InlineData(true, true)]
    public async Task GuardianReviewHeldOriginalHttpReturnPreservesLaterSelectionWithoutResend(bool approved, bool returnToA)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var people = new PeopleViewModel(session, new NoFiles(), clock);
        var a = GuardianProposal(clock, "A"); var b = GuardianProposal(clock, "B"); GuardianLoad(people, a, b);
        var entered = GuardianSignal(); var response = GuardianResponseSignal(); var sends = 0;
        string? path = null; GuardianActionReviewInput? body = null;
        http.Route = (request, ct) => GuardianPost(request) ? Reply(request, ct) : null;
        async Task<HttpResponseMessage> Reply(HttpRequestMessage request, CancellationToken ct)
        { sends++; path = request.RequestUri!.AbsolutePath; body = await GuardianBody(request, ct); await Task.Yield(); entered.TrySetResult(); return await response.Task; }
        var actual = GuardianReview(people, approved);
        try
        {
            await GuardianWait(entered.Task); var work = Assert.Single(people.GuardianReviews);
            Assert.Same(actual, work.ProducerTask); Assert.NotNull(work.SendTask); Assert.False(work.SendTask.IsCompleted); Assert.False(work.ReturnObserved);
            people.GuardianAction = b; if (returnToA) people.GuardianAction = a;
            response.TrySetResult(GuardianNoContent()); await actual;
            GuardianCompleted(work, actual, a, approved, session); Assert.Same(returnToA ? a : b, people.GuardianAction);
            Assert.Equal(1, sends); Assert.Equal(GuardianPath(a), path); Assert.Equal(new GuardianActionReviewInput(approved, a.PayloadSha256), body);
            Assert.Null(work.FirstFailure); Assert.Same(b, Assert.Single(people.GuardianActions));
        }
        finally { response.TrySetCanceled(TestContext.Current.CancellationToken); await actual; }
    }

    [Theory]
    [InlineData(false, false)] [InlineData(false, true)] [InlineData(true, false)] [InlineData(true, true)]
    public async Task GuardianReviewOriginalRemovalCallbackCannotClearItsNewSelection(bool approved, bool returnToA)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var people = new PeopleViewModel(session, new NoFiles(), clock);
        var a = GuardianProposal(clock, "A"); var b = GuardianProposal(clock, "B"); GuardianLoad(people, a, b);
        var sends = 0; var removed = new List<object>();
        http.Route = (request, _) => { if (!GuardianPost(request)) return null; sends++; Assert.Equal(GuardianPath(a), request.RequestUri!.AbsolutePath); return Task.FromResult(GuardianNoContent()); };
        NotifyCollectionChangedEventHandler change = (_, args) =>
        {
            if (args.Action != NotifyCollectionChangedAction.Remove) return;
            removed.Add(Assert.Single(args.OldItems!.Cast<object>())); people.GuardianAction = b; if (returnToA) people.GuardianAction = a;
        };
        people.GuardianActions.CollectionChanged += change; Task actual;
        try { actual = GuardianReview(people, approved); await actual; }
        finally { people.GuardianActions.CollectionChanged -= change; }
        GuardianCompleted(Assert.Single(people.GuardianReviews), actual, a, approved, session);
        Assert.Same(a, Assert.Single(removed)); Assert.Same(returnToA ? a : b, people.GuardianAction); Assert.Same(b, Assert.Single(people.GuardianActions)); Assert.Equal(1, sends);
    }

    [Theory]
    [InlineData(false, false)] [InlineData(false, true)] [InlineData(true, false)] [InlineData(true, true)]
    public async Task GuardianReviewAutomaticClearPrewriteReentryDoesNotOverwriteBOrA_B_A(bool approved, bool returnToA)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var people = new PeopleViewModel(session, new NoFiles(), clock);
        var a = GuardianProposal(clock, "A"); var b = GuardianProposal(clock, "B"); GuardianLoad(people, a, b); var once = false;
        http.Route = (request, _) => GuardianPost(request) ? Task.FromResult(GuardianNoContent()) : null;
        PropertyChangingEventHandler change = (_, args) =>
        {
            if (once || args.PropertyName != nameof(people.GuardianAction)) return;
            once = true; Assert.True(Assert.Single(people.GuardianReviews).ReturnObserved);
            people.GuardianAction = b; if (returnToA) people.GuardianAction = a;
        };
        people.PropertyChanging += change; Task actual;
        try { actual = GuardianReview(people, approved); await actual; }
        finally { people.PropertyChanging -= change; }
        GuardianCompleted(Assert.Single(people.GuardianReviews), actual, a, approved, session);
        Assert.True(once); Assert.Same(returnToA ? a : b, people.GuardianAction); Assert.Same(b, Assert.Single(people.GuardianActions));
        Assert.Equal((returnToA ? a : b).Arguments.GetRawText(), people.GuardianArguments);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task GuardianReviewRemovesOnlyTheOriginalReferenceNotAValueEqualProposal(bool approved)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var people = new PeopleViewModel(session, new NoFiles(), clock);
        var a = GuardianProposal(clock, "A"); var clone = a with { }; Assert.Equal(a, clone); Assert.NotSame(a, clone);
        people.GuardianActions.Add(clone); people.GuardianActions.Add(a); people.GuardianAction = a;
        http.Route = (request, _) => GuardianPost(request) ? Task.FromResult(GuardianNoContent()) : null;
        var actual = GuardianReview(people, approved); await actual;
        GuardianCompleted(Assert.Single(people.GuardianReviews), actual, a, approved, session);
        Assert.Same(clone, Assert.Single(people.GuardianActions)); Assert.Null(people.GuardianAction);
    }

    [Theory]
    [InlineData(false, false)] [InlineData(false, true)] [InlineData(true, false)] [InlineData(true, true)]
    public async Task GuardianReviewFreshActorOrActorA_B_AAtBusyRefusesOriginalTransmission(bool approved, bool returnToA)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var people = new PeopleViewModel(session, new NoFiles(), clock);
        var a = GuardianProposal(clock, "A"); var b = GuardianProposal(clock, "B"); GuardianLoad(people, a, b); var original = session.CurrentProfile; var sends = 0;
        http.Route = (request, _) => { if (GuardianPost(request)) sends++; return null; };
        PropertyChangedEventHandler change = (_, args) =>
        { if (args.PropertyName == nameof(people.IsBusy) && people.IsBusy) { session.CurrentProfile = session.Profiles[1]; if (returnToA) session.CurrentProfile = original; } };
        people.PropertyChanged += change;
        try { await GuardianReview(people, approved); }
        finally { people.PropertyChanged -= change; }
        var work = Assert.Single(people.GuardianReviews); Assert.Same(a, work.Proposal); Assert.Same(original, work.Profile);
        Assert.IsType<InvalidOperationException>(work.FirstFailure); Assert.Same(people, work.FirstFailureReceiver);
        Assert.Null(work.SendTask); Assert.Null(work.Request); Assert.False(work.ReturnObserved); Assert.Equal(0, sends);
        Assert.Same(a, people.GuardianAction); Assert.Equal(2, people.GuardianActions.Count); Assert.False(people.IsBusy);
    }

    [Theory]
    [InlineData(false, false)] [InlineData(false, true)] [InlineData(true, false)] [InlineData(true, true)]
    public async Task GuardianReviewExpiredAtClickOrFreshBusyBoundaryNeverTransmits(bool approved, bool expireAtBusy)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var people = new PeopleViewModel(session, new NoFiles(), clock);
        var a = GuardianProposal(clock, "A"); GuardianLoad(people, a, GuardianProposal(clock, "B")); var sends = 0;
        http.Route = (request, _) => { if (GuardianPost(request)) sends++; return null; };
        PropertyChangedEventHandler expire = (_, args) => { if (args.PropertyName == nameof(people.IsBusy) && people.IsBusy) clock.Advance(); };
        if (expireAtBusy) people.PropertyChanged += expire; else clock.Advance();
        try { await GuardianReview(people, approved); }
        finally { people.PropertyChanged -= expire; }
        Assert.Equal(0, sends); Assert.Same(a, people.GuardianAction); Assert.False(people.IsBusy);
        Assert.Equal(AppText.Get("ui.load.a.current.unexpired.child.proposal"), people.Status);
        if (!expireAtBusy) Assert.Empty(people.GuardianReviews);
        else { var work = Assert.Single(people.GuardianReviews); Assert.IsType<ArgumentException>(work.FirstFailure); Assert.Same(people, work.FirstFailureReceiver); Assert.Null(work.SendTask); Assert.False(work.ReturnObserved); }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task GuardianReviewBusyChangingOrChangedFailureRetainsActualProducerFirstAndReleasesBusy(bool changed)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var people = new PeopleViewModel(session, new NoFiles(), clock);
        var a = GuardianProposal(clock, "A"); GuardianLoad(people, a, GuardianProposal(clock, "B")); var first = new IOException("Original review busy observer");
        PropertyChangingEventHandler before = (_, args) => { if (args.PropertyName == nameof(people.IsBusy) && !people.IsBusy) throw first; };
        PropertyChangedEventHandler after = (_, args) => { if (args.PropertyName == nameof(people.IsBusy) && people.IsBusy) throw first; };
        if (changed) people.PropertyChanged += after; else people.PropertyChanging += before;
        Task actual = Task.CompletedTask;
        try { actual = GuardianReview(people, true); Assert.Same(first, await Assert.ThrowsAsync<IOException>(() => actual)); }
        finally { people.PropertyChanging -= before; people.PropertyChanged -= after; }
        var work = Assert.Single(people.GuardianReviews); Assert.Same(actual, work.ProducerTask); Assert.Same(first, work.FirstFailure); Assert.Same(people, work.FirstFailureReceiver);
        Assert.Same(first, Assert.Single(work.Failures)); Assert.Null(work.SendTask); Assert.False(work.ReturnObserved); Assert.Same(a, people.GuardianAction); Assert.False(people.IsBusy);
        http.Route = (request, _) => GuardianPost(request) ? Task.FromResult(GuardianNoContent()) : null;
        var next = GuardianReview(people, true); await next; GuardianCompleted(people.GuardianReviews[1], next, a, true, session);
    }

    [Fact] public async Task GuardianReviewOpeningAndCleanupObserversPreserveBodyFirstAndBothOriginalErrors()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var people = new PeopleViewModel(session, new NoFiles(), clock);
        var a = GuardianProposal(clock, "A"); GuardianLoad(people, a, GuardianProposal(clock, "B"));
        var first = new IOException("Original opening failure"); var cleanup = new IOException("Original busy reset failure");
        PropertyChangedEventHandler fail = (_, args) => { if (args.PropertyName == nameof(people.IsBusy)) throw people.IsBusy ? first : cleanup; };
        people.PropertyChanged += fail; Task actual = Task.CompletedTask; AggregateException both;
        try { actual = GuardianReview(people, false); both = await Assert.ThrowsAsync<AggregateException>(() => actual); }
        finally { people.PropertyChanged -= fail; }
        var work = Assert.Single(people.GuardianReviews); Assert.Same(actual, work.ProducerTask); Assert.Same(first, work.FirstFailure);
        Assert.Same(people, work.FirstFailureReceiver); Assert.Equal(2, work.Failures.Count); Assert.Same(first, work.Failures[0]); Assert.Same(cleanup, work.Failures[1]);
        Assert.Same(first, both.InnerExceptions[0]); Assert.Same(cleanup, both.InnerExceptions[1]); Assert.False(people.IsBusy); Assert.Null(work.SendTask);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task GuardianReviewUnconfirmedActualSendKeepsClickedProposalClientFirstAndDoesNotResend(bool approved)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var people = new PeopleViewModel(session, new NoFiles(), clock);
        var a = GuardianProposal(clock, "A"); GuardianLoad(people, a, GuardianProposal(clock, "B"));
        var first = new HttpRequestException("Synthetic loss after possible acceptance"); var sends = 0;
        http.Route = (request, _) => { if (!GuardianPost(request)) return null; sends++; return Task.FromException<HttpResponseMessage>(first); };
        var actual = GuardianReview(people, approved); await actual;
        var work = Assert.Single(people.GuardianReviews); Assert.Same(actual, work.ProducerTask); Assert.True(work.SendTask!.IsFaulted);
        Assert.Same(first, work.FirstFailure); Assert.Same(work.Client, work.FirstFailureReceiver); Assert.Same(first, Assert.Single(work.Failures));
        Assert.False(work.ReturnObserved); Assert.Same(a, work.Proposal); Assert.Same(a, people.GuardianAction); Assert.Equal(2, people.GuardianActions.Count);
        Assert.Equal(1, sends); Assert.False(people.IsBusy); Assert.Equal(AppText.Get("ui.the.service.could.not.finish.this.operation.keep.your.draft"), people.Status);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task GuardianReviewKnownReturnAndThrowingRemovalKeepsFirstAndTruthfulDecision(bool approved)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var people = new PeopleViewModel(session, new NoFiles(), clock);
        var a = GuardianProposal(clock, "A"); var b = GuardianProposal(clock, "B"); GuardianLoad(people, a, b); var first = new ArgumentException("Original removal observer"); var sends = 0;
        http.Route = (request, _) => { if (!GuardianPost(request)) return null; sends++; return Task.FromResult(GuardianNoContent()); };
        NotifyCollectionChangedEventHandler fail = (_, args) => { if (args.Action == NotifyCollectionChangedAction.Remove) { people.GuardianAction = b; throw first; } };
        people.GuardianActions.CollectionChanged += fail; Task actual;
        try { actual = GuardianReview(people, approved); await actual; }
        finally { people.GuardianActions.CollectionChanged -= fail; }
        var work = Assert.Single(people.GuardianReviews); GuardianCompleted(work, actual, a, approved, session);
        Assert.Same(first, work.FirstFailure); Assert.Same(people, work.FirstFailureReceiver); Assert.Equal(GuardianStatus(approved), people.Status);
        Assert.Same(b, people.GuardianAction); Assert.Same(b, Assert.Single(people.GuardianActions)); Assert.Equal(1, sends); Assert.False(people.IsBusy);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task GuardianReviewActorChangesAtKnownRemovalCannotClearLaterContextOrLoseObservedReturn(bool approved)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var people = new PeopleViewModel(session, new NoFiles(), clock);
        var a = GuardianProposal(clock, "A"); var b = GuardianProposal(clock, "B"); GuardianLoad(people, a, b); var actor = session.CurrentProfile; var sends = 0;
        http.Route = (request, _) => { if (!GuardianPost(request)) return null; sends++; return Task.FromResult(GuardianNoContent()); };
        NotifyCollectionChangedEventHandler change = (_, args) =>
        { if (args.Action == NotifyCollectionChangedAction.Remove) { session.CurrentProfile = session.Profiles[1]; people.GuardianAction = b; } };
        people.GuardianActions.CollectionChanged += change; Task actual;
        try { actual = GuardianReview(people, approved); await actual; }
        finally { people.GuardianActions.CollectionChanged -= change; }
        var work = Assert.Single(people.GuardianReviews); Assert.Same(actual, work.ProducerTask); Assert.True(work.ReturnObserved); Assert.True(work.SendTask!.IsCompletedSuccessfully);
        Assert.Same(actor, work.Profile); Assert.NotSame(actor, session.CurrentProfile); Assert.Same(b, people.GuardianAction); Assert.Same(b, Assert.Single(people.GuardianActions)); Assert.Equal(1, sends);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task GuardianReviewOriginalIntakeSealStillJoinsHeldSendAndNeverReplays(bool approved)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var people = new PeopleViewModel(session, new NoFiles(), clock);
        var a = GuardianProposal(clock, "A"); var b = GuardianProposal(clock, "B"); GuardianLoad(people, a, b);
        var entered = GuardianSignal(); var response = GuardianResponseSignal(); var sends = 0;
        http.Route = (request, _) => { if (!GuardianPost(request)) return null; sends++; entered.TrySetResult(); return response.Task; };
        var actual = GuardianReview(people, approved);
        try
        {
            await GuardianWait(entered.Task); var work = Assert.Single(people.GuardianReviews);
            people.SealInteractiveAdmission(); var failures = new PresentationCleanup(); var join = people.BeginStop(failures);
            Assert.False(join.IsCompleted); Assert.Same(actual, work.ProducerTask);
            await GuardianReview(people, !approved); Assert.Single(people.GuardianReviews); Assert.Equal(1, sends);
            response.TrySetResult(GuardianNoContent()); await actual; await join; failures.ThrowIfFailed();
            Assert.Same(actual, work.ProducerTask); Assert.Equal(1, sends); Assert.True(work.ProducerTask!.IsCompleted); Assert.Same(a, people.GuardianAction);
            Assert.Equal(2, people.GuardianActions.Count); // Logical stop/cancellation never masquerades as child-effect success or removes proposals.
            Assert.True(work.ReturnObserved || work.FirstFailure is OperationCanceledException);
        }
        finally { response.TrySetCanceled(TestContext.Current.CancellationToken); await actual; }
    }

    private static PreparedActionDto GuardianProposal(Clock clock, string name) => new()
    {
        Id = Guid.NewGuid(), CapabilityId = "community.message", OwnerProfileId = Guid.NewGuid(), Summary = name,
        PayloadSha256 = new string(name == "A" ? 'a' : 'b', 64), Arguments = JsonSerializer.SerializeToElement(new { text = name }),
        ResourceId = Guid.NewGuid(), ResourceRevision = 7, ExpiresAtUtc = clock.GetUtcNow().AddMinutes(2), ApprovalToken = "Synthetic original " + name
    };
    private static void GuardianLoad(PeopleViewModel people, PreparedActionDto a, PreparedActionDto b)
    { people.GuardianActions.Add(a); people.GuardianActions.Add(b); people.GuardianAction = a; }
    private static string GuardianPath(PreparedActionDto proposal) => $"/api/v1/identity/family/actions/{proposal.Id:D}/review";
    private static bool GuardianPost(HttpRequestMessage request) => request.Method == HttpMethod.Post
        && request.RequestUri!.AbsolutePath.StartsWith("/api/v1/identity/family/actions/", StringComparison.Ordinal)
        && request.RequestUri.AbsolutePath.EndsWith("/review", StringComparison.Ordinal);
    private static async Task<GuardianActionReviewInput> GuardianBody(HttpRequestMessage request, CancellationToken ct) =>
        JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.GuardianActionReviewInput)!;
    private static HttpResponseMessage GuardianNoContent() => new(HttpStatusCode.NoContent);
    private static Task GuardianReview(PeopleViewModel people, bool approved) => approved
        ? people.ApproveChildActionCommand.ExecuteAsync(null) : people.DeclineChildActionCommand.ExecuteAsync(null);
    private static string GuardianStatus(bool approved) => AppText.Get(approved
        ? "ui.guardian.permission.recorded.for.this.exact.payload.the.child.must.still.explicitly.approve"
        : "ui.proposal.declined.no.effect.was.executed");
    private static void GuardianCompleted(PeopleViewModel.GuardianReviewWork work, Task actual, PreparedActionDto proposal, bool approved,
        Aquavelle.UI.Features.Connected.CloudSessionViewModel session)
    {
        Assert.Same(actual, work.ProducerTask); Assert.Same(proposal, work.Proposal); Assert.Equal(approved, work.Approved);
        Assert.True(work.ReturnObserved); Assert.True(work.SendTask!.IsCompletedSuccessfully); Assert.Equal(new GuardianActionReviewInput(approved, proposal.PayloadSha256), work.Request);
        Assert.Equal(session.ConfiguredGateway, work.Gateway);
    }
    private static TaskCompletionSource GuardianSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static TaskCompletionSource<HttpResponseMessage> GuardianResponseSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static Task GuardianWait(Task actual) => actual.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
}
