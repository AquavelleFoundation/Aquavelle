// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Connected;

namespace Aquavelle.UI.Tests.Features.Connected;

// Maintained consumer cases. UNRUN: no SDK, test runner, network, provider or native operation was selected.
public sealed partial class CloudSessionTests
{
    [Theory]
    [InlineData("throw")]
    [InlineData("wrong-address")]
    [InlineData("same-object")]
    [InlineData("null")]
    public async Task PreparationRefusalLeavesOriginalConfiguredConnectionAccountAndSettingsUntouched(string mode)
    {
        var old = new PreparationTransport(); var next = new PreparationTransport(); var clock = new Clock();
        var auth = new PreparationAuthorization(clock); var calls = 0; var originalError = new InvalidOperationException("factory original");
        using var session = await PreparedSessionAsync(auth, clock, uri =>
        {
            if (++calls == 1) { old.BaseAddress = uri; return old; }
            if (mode == "throw") throw originalError;
            if (mode == "same-object") return old;
            if (mode == "null") return null!;
            next.BaseAddress = new Uri("https://wrong.example/"); return next;
        });
        var oldClient = session.Client; var oldAccount = session.Account; var settings = File.ReadAllBytes(PreparationPath);
        PrepareNewGateway(session); var actual = session.ConfigureCommand.ExecuteAsync(null); await actual;
        var work = session.ConnectionSubmissions.Last(); var receipt = work.ConnectionPreparation!;
        Assert.Same(old, receipt.OriginalTransport); Assert.Same(oldClient, receipt.OriginalClient);
        Assert.True(receipt.FactoryEntered); Assert.Equal(mode != "throw", receipt.FactoryReturned);
        Assert.False(receipt.Prepared); Assert.False(receipt.SignOutEntered); Assert.False(receipt.Published);
        Assert.Same(oldClient, session.Client); Assert.Same(oldAccount, session.Account); Assert.Equal("https://gateway.example/", session.ConfiguredGateway);
        Assert.Equal(0, old.Disposals); Assert.Equal(mode == "wrong-address" ? 1 : 0, next.Disposals);
        Assert.Equal(0, auth.SignOutCalls); Assert.Equal(settings, File.ReadAllBytes(PreparationPath)); Assert.False(work.ReturnObserved);
        Assert.Same(actual, work.ProducerTask); Assert.Same(actual, work.Action.ActualFullTask);
        if (mode == "throw") Assert.Same(originalError, receipt.FirstFailure);
        Assert.Same(receipt.FirstFailure, work.FirstFailure);
        Assert.Same(mode == "wrong-address" ? (object)next : receipt.OriginalFactory, receipt.FirstFailureReceiver);
        Assert.Same(receipt.FirstFailureReceiver, work.FirstFailureReceiver);
        _ = await oldClient!.GetAsync<AccountDto>("api/v1/identity/me", TestContext.Current.CancellationToken);
    }

    [Fact] public async Task UnpublishedCandidateCleanupRetainsValidationFirstAndLaterDisposalWithoutTouchingOldTransport()
    {
        var old = new PreparationTransport(); var cleanupError = new InvalidOperationException("candidate disposal");
        var next = new PreparationTransport { DisposeFailure = cleanupError }; var clock = new Clock(); var calls = 0;
        var auth = new PreparationAuthorization(clock);
        using var session = await PreparedSessionAsync(auth, clock, uri =>
        { if (++calls == 1) { old.BaseAddress = uri; return old; } next.BaseAddress = new Uri("https://wrong.example/"); return next; });
        PrepareNewGateway(session); await session.ConfigureCommand.ExecuteAsync(null);
        var work = session.ConnectionSubmissions.Last(); var receipt = work.ConnectionPreparation!;
        Assert.IsType<InvalidOperationException>(receipt.FirstFailure); Assert.NotSame(cleanupError, receipt.FirstFailure);
        Assert.Same(receipt.FirstFailure, work.FirstFailure); Assert.Same(cleanupError, Assert.Single(receipt.LaterFailures));
        Assert.Collection(receipt.Failures,
            row => { Assert.Equal("candidate-validation", row.Phase); Assert.Same(next, row.Receiver); },
            row => { Assert.Equal("unpublished-candidate-disposal", row.Phase); Assert.Same(next, row.Receiver); Assert.Same(cleanupError, row.Error); });
        Assert.True(receipt.CandidateCleanupEntered); Assert.False(receipt.CandidateCleanupReturned);
        Assert.Equal(1, next.Disposals); Assert.Equal(0, old.Disposals); Assert.Equal(0, auth.SignOutCalls);
    }

    [Fact] public async Task SameExceptionFromTwoActualSeamsRetainsBothReceiversWithoutPropagationReplay()
    {
        var old = new PreparationTransport(); var next = new PreparationTransport(); var clock = new Clock(); var calls = 0;
        var auth = new PreparationAuthorization(clock); CloudSessionViewModel? current = null;
        using var session = await PreparedSessionAsync(auth, clock, uri =>
        { if (++calls == 1) { old.BaseAddress = uri; return old; } next.BaseAddress = new Uri("https://wrong.example/"); return next; });
        current = session; next.OnDispose = () => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(current.LastConnectionPreparation!.FirstFailure!).Throw();
        PrepareNewGateway(session); await session.ConfigureCommand.ExecuteAsync(null);
        var receipt = session.ConnectionSubmissions.Last().ConnectionPreparation!;
        Assert.Equal(2, receipt.Failures.Count); Assert.Same(receipt.FirstFailure, receipt.Failures[1].Error);
        Assert.Equal("candidate-validation", receipt.Failures[0].Phase); Assert.Equal("unpublished-candidate-disposal", receipt.Failures[1].Phase);
        Assert.Same(next, receipt.Failures[0].Receiver); Assert.Same(next, receipt.Failures[1].Receiver);
        Assert.Equal(1, next.Disposals); Assert.Equal(0, old.Disposals); Assert.False(receipt.Published);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InitializationUsesSamePreparationBeforePublicationAndCleansOnlyItsOwnWrongAddressClient(bool wrongAddress)
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(PreparationPath, """{"version":1,"gateway":"https://gateway.example/","issuer":"https://gateway.example/","clientId":"native","redirectUri":"http://127.0.0.1:54123/oauth/callback"}""", TestContext.Current.CancellationToken);
        var http = new PreparationTransport(); var clock = new Clock(); var auth = new PreparationAuthorization(clock);
        using var session = new CloudSessionViewModel(auth, PreparationPath, uri =>
        { http.BaseAddress = wrongAddress ? new Uri("https://wrong.example/") : uri; return http; }, clock);
        await session.InitializeAsync(TestContext.Current.CancellationToken);
        var receipt = session.LastConnectionPreparation!;
        Assert.True(receipt.FactoryEntered); Assert.True(receipt.FactoryReturned); Assert.Equal(!wrongAddress, receipt.Prepared);
        Assert.Equal(!wrongAddress, receipt.Published); Assert.Equal(wrongAddress ? 1 : 0, http.Disposals);
        Assert.Equal(!wrongAddress, session.IsConfigured); Assert.Equal(wrongAddress ? 0 : 1, auth.Restores);
        Assert.False(receipt.SignOutEntered); Assert.Null(receipt.SettingsWriteTask); Assert.False(receipt.SettingsMoveReturned);
    }

    [Theory]
    [InlineData("throw")]
    [InlineData("same-object")]
    public async Task InitializationPreparationFailureDoesNotRetireAnAlreadyActiveConnection(string mode)
    {
        var old = new PreparationTransport(); var clock = new Clock(); var auth = new PreparationAuthorization(clock); var calls = 0;
        var failure = new InvalidOperationException("initialization factory");
        using var session = await PreparedSessionAsync(auth, clock, uri =>
        { if (++calls == 1) { old.BaseAddress = uri; return old; } if (mode == "throw") throw failure; return old; });
        var client = session.Client; var account = session.Account; var persisted = File.ReadAllBytes(PreparationPath);
        await session.InitializeAsync(TestContext.Current.CancellationToken);
        var receipt = session.LastConnectionPreparation!;
        Assert.True(receipt.FactoryEntered); Assert.False(receipt.Published); Assert.False(receipt.SignOutEntered);
        Assert.Same(old, receipt.OriginalTransport); Assert.Same(client, session.Client); Assert.Same(account, session.Account);
        Assert.Equal(0, old.Disposals); Assert.Equal(0, auth.Restores); Assert.Equal(persisted, File.ReadAllBytes(PreparationPath));
        if (mode == "throw") Assert.Same(failure, receipt.FirstFailure);
        else Assert.Same(old, receipt.ReturnedTransport);
        _ = await client!.GetAsync<AccountDto>("api/v1/identity/me", TestContext.Current.CancellationToken);
    }

    [Fact] public async Task InitializationCancelPendingInsideFactoryFencesPublicationAndPreviousTransportDisposal()
    {
        var old = new PreparationTransport(); var next = new PreparationTransport(); var clock = new Clock(); var calls = 0;
        var auth = new PreparationAuthorization(clock); CloudSessionViewModel? current = null;
        using var session = await PreparedSessionAsync(auth, clock, uri =>
        {
            var value = ++calls == 1 ? old : next; value.BaseAddress = uri;
            if (calls > 1) current!.CancelPendingCommand.Execute(null);
            return value;
        });
        current = session; var client = session.Client; var account = session.Account;
        await session.InitializeAsync(TestContext.Current.CancellationToken);
        var receipt = session.LastConnectionPreparation!;
        Assert.IsAssignableFrom<OperationCanceledException>(receipt.FirstFailure);
        Assert.True(receipt.FactoryReturned); Assert.False(receipt.Published); Assert.False(receipt.PreviousDisposeEntered);
        Assert.Same(client, session.Client); Assert.Same(account, session.Account); Assert.Equal(0, auth.Restores);
        Assert.Equal(0, old.Disposals); Assert.Equal(1, next.Disposals); Assert.True(receipt.CandidateCleanupReturned);
    }

    [Fact] public async Task FactoryContextChangeRefusesBeforeRevocationAndKeepsTheCallbackOwnedAccount()
    {
        var old = new PreparationTransport(); var next = new PreparationTransport(); var clock = new Clock(); var calls = 0;
        var auth = new PreparationAuthorization(clock); CloudSessionViewModel? current = null; var replacement = new AccountDto { AccountId = Guid.NewGuid() };
        using var session = await PreparedSessionAsync(auth, clock, uri =>
        { if (++calls == 1) { old.BaseAddress = uri; return old; } next.BaseAddress = uri; current!.Account = replacement; return next; });
        current = session; var client = session.Client; PrepareNewGateway(session); await session.ConfigureCommand.ExecuteAsync(null);
        var receipt = session.ConnectionSubmissions.Last().ConnectionPreparation!;
        Assert.Same(replacement, session.Account); Assert.Same(client, session.Client); Assert.False(receipt.Prepared);
        Assert.False(receipt.SignOutEntered); Assert.False(receipt.Published); Assert.Equal(0, old.Disposals); Assert.Equal(1, next.Disposals);
    }

    [Fact] public async Task PendingOriginalSignOutTaskRemainsRetainedAndCancelDoesNotDisposeEitherConnectionUntilItsReturn()
    {
        var old = new PreparationTransport(); var next = new PreparationTransport(); var clock = new Clock(); var calls = 0;
        var auth = new PreparationAuthorization(clock); var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var session = await PreparedSessionAsync(auth, clock, uri => { var value = ++calls == 1 ? old : next; value.BaseAddress = uri; return value; });
        auth.SignOutBody = () => { entered.TrySetResult(); return release.Task; }; PrepareNewGateway(session);
        var actual = session.ConfigureCommand.ExecuteAsync(null);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var work = session.ConnectionSubmissions.Last(); var receipt = work.ConnectionPreparation!;
            Assert.True(receipt.Prepared); Assert.True(receipt.SignOutEntered); Assert.False(receipt.SignOutReturned);
            Assert.Same(release.Task, receipt.SignOutTask); Assert.Same(release.Task, work.RequestTask);
            session.CancelPendingCommand.Execute(null);
            Assert.True(session.IsBusy); Assert.False(actual.IsCompleted); Assert.Equal(0, old.Disposals); Assert.Equal(0, next.Disposals);
            release.TrySetResult(); await actual;
            Assert.True(receipt.SignOutReturned); Assert.False(receipt.AccountClearEntered); Assert.False(receipt.Published);
            Assert.Equal(0, old.Disposals); Assert.Equal(1, next.Disposals); Assert.False(work.ReturnObserved);
        }
        finally { release.TrySetResult(); await actual; }
    }

    [Fact] public async Task FailedSignOutKeepsOriginalTaskAndPartialCredentialFactWithoutPublishingOrClaimingRollback()
    {
        var old = new PreparationTransport(); var next = new PreparationTransport(); var clock = new Clock(); var calls = 0;
        var auth = new PreparationAuthorization(clock); var failure = new InvalidOperationException("removed locally then failed remotely");
        var original = Task.FromException(failure);
        using var session = await PreparedSessionAsync(auth, clock, uri => { var value = ++calls == 1 ? old : next; value.BaseAddress = uri; return value; });
        auth.SignOutBody = () => original; var client = session.Client; PrepareNewGateway(session); await session.ConfigureCommand.ExecuteAsync(null);
        var work = session.ConnectionSubmissions.Last(); var receipt = work.ConnectionPreparation!;
        Assert.True(auth.LocalRemovalEntered); Assert.Same(original, receipt.SignOutTask); Assert.Same(original, work.RequestTask);
        Assert.True(receipt.SignOutEntered); Assert.False(receipt.SignOutReturned); Assert.False(receipt.Published);
        Assert.Same(failure, receipt.FirstFailure); Assert.Same(failure, work.FirstFailure); Assert.Same(auth, work.FirstFailureReceiver);
        Assert.Same(client, session.Client); Assert.Equal(0, old.Disposals); Assert.Equal(1, next.Disposals); Assert.False(work.ReturnObserved);
    }

    [Fact] public async Task ClearAccountContextChangePreservesCallbackStateAndDisposesOnlyTheUnpublishedCandidate()
    {
        var old = new PreparationTransport(); var next = new PreparationTransport(); var clock = new Clock(); var calls = 0;
        var auth = new PreparationAuthorization(clock); using var session = await PreparedSessionAsync(auth, clock, uri =>
        { var value = ++calls == 1 ? old : next; value.BaseAddress = uri; return value; });
        var replacement = new AccountDto { AccountId = Guid.NewGuid() }; var client = session.Client;
        EventHandler callback = (_, _) => session.Account = replacement; session.ContextChanged += callback;
        try { PrepareNewGateway(session); await session.ConfigureCommand.ExecuteAsync(null); }
        finally { session.ContextChanged -= callback; }
        var receipt = session.ConnectionSubmissions.Last().ConnectionPreparation!;
        Assert.True(receipt.SignOutReturned); Assert.True(receipt.AccountClearReturned); Assert.False(receipt.Published);
        Assert.Same(replacement, session.Account); Assert.Same(client, session.Client); Assert.Equal(0, old.Disposals); Assert.Equal(1, next.Disposals);
    }

    [Fact] public async Task PreviousDisposalFailureKeepsTheAlreadyPublishedNewTupleAndDoesNotClaimSettingsCommit()
    {
        var old = new PreparationTransport(); var next = new PreparationTransport(); var clock = new Clock(); var calls = 0;
        var auth = new PreparationAuthorization(clock); using var session = await PreparedSessionAsync(auth, clock, uri =>
        { var value = ++calls == 1 ? old : next; value.BaseAddress = uri; return value; });
        var first = new InvalidOperationException("previous disposal failed"); old.DisposeFailure = first;
        old.OnDispose = () => { Assert.Equal("https://other.example/", session.ConfiguredGateway); Assert.Same(session.LastConnectionPreparation!.PreparedClient, session.Client); };
        PrepareNewGateway(session); await session.ConfigureCommand.ExecuteAsync(null);
        var work = session.ConnectionSubmissions.Last(); var receipt = work.ConnectionPreparation!;
        Assert.True(receipt.Published); Assert.True(receipt.PreviousDisposeEntered); Assert.False(receipt.PreviousDisposeReturned);
        Assert.Same(first, receipt.FirstFailure); Assert.Same(first, work.FirstFailure); Assert.Same(old, receipt.FirstFailureReceiver);
        Assert.Same(old, work.FirstFailureReceiver); Assert.Null(receipt.SettingsWriteTask);
        Assert.False(receipt.CandidateCleanupEntered); Assert.Equal(1, old.Disposals); Assert.Equal(0, next.Disposals); Assert.False(work.ReturnObserved);
    }

    [Fact] public async Task SettingsMoveFailureRetainsActiveAndPersistedOutcomesSeparately()
    {
        var http = new PreparationTransport(); var clock = new Clock(); var auth = new PreparationAuthorization(clock);
        Directory.CreateDirectory(PreparationPath);
        using var session = new CloudSessionViewModel(auth, PreparationPath, uri => { http.BaseAddress = uri; return http; }, clock)
        { Gateway = "https://gateway.example/", Issuer = "https://gateway.example", ClientId = "native", RedirectUri = "http://127.0.0.1:54123/oauth/callback" };
        await session.ConfigureCommand.ExecuteAsync(null);
        var work = Assert.Single(session.ConnectionSubmissions); var receipt = work.ConnectionPreparation!;
        Assert.True(receipt.Published); Assert.NotNull(receipt.SettingsWriteTask); Assert.True(receipt.SettingsWriteTask.IsCompletedSuccessfully);
        Assert.True(receipt.SettingsMoveEntered); Assert.False(receipt.SettingsMoveReturned); Assert.False(work.ReturnObserved);
        Assert.True(session.IsConfigured); Assert.True(session.HasConnectionDraft); Assert.Equal(0, http.Disposals); Assert.True(Directory.Exists(PreparationPath));
    }

    [Fact] public async Task SuccessfulReplacementPreparesBeforeSignOutAndPublishesBeforeOldDisposalThenCommitsSettings()
    {
        var old = new PreparationTransport(); var next = new PreparationTransport(); var clock = new Clock(); var calls = 0;
        var auth = new PreparationAuthorization(clock); var order = new List<string>(); CloudSessionViewModel? current = null;
        using var session = await PreparedSessionAsync(auth, clock, uri =>
        { var value = ++calls == 1 ? old : next; value.BaseAddress = uri; if (calls > 1) { Assert.True(current!.IsSignedIn); Assert.Equal(0, old.Disposals); order.Add("prepare"); } return value; });
        current = session; auth.SignOutBody = () => { Assert.True(session.LastConnectionPreparation!.Prepared); Assert.Equal(0, old.Disposals); order.Add("signout"); return Task.CompletedTask; };
        EventHandler cleared = (_, _) => { Assert.Null(session.Account); Assert.Equal(0, old.Disposals); order.Add("clear"); }; session.ContextChanged += cleared;
        old.OnDispose = () => { Assert.Same(session.LastConnectionPreparation!.PreparedClient, session.Client); Assert.Null(session.Account); order.Add("dispose"); };
        try { PrepareNewGateway(session); await session.ConfigureCommand.ExecuteAsync(null); }
        finally { session.ContextChanged -= cleared; }
        var work = session.ConnectionSubmissions.Last(); var receipt = work.ConnectionPreparation!;
        Assert.Equal(new[] { "prepare", "signout", "clear", "dispose" }, order); Assert.True(receipt.PreviousDisposeReturned);
        Assert.True(receipt.SettingsMoveReturned); Assert.True(work.ReturnObserved); Assert.Same(receipt.Options, work.ReturnedValue);
        Assert.False(receipt.CandidateCleanupEntered); Assert.Equal(0, next.Disposals); Assert.Null(receipt.FirstFailure);
    }

    [Theory]
    [InlineData("throw")]
    [InlineData("cancel")]
    [InlineData("null")]
    [InlineData("success")]
    public async Task InitializationRestorationKeepsCredentialsWithTheirActualGatewayAfterTheOriginalTaskSettles(string outcome)
    {
        var clock = new Clock(); var auth = new RestorationAuthorization(clock);
        var a = new AuthorityGateway("A"); var b = new AuthorityGateway("B");
        var old = new RestorationTransport(a); var next = new RestorationTransport(b);
        using var session = await AuthoritySessionAsync(auth, clock, old, next);
        var oldClient = session.Client; var oldAccount = session.Account; var oldProfile = session.CurrentProfile;
        var failure = new InvalidOperationException("original restore failed");
        auth.RestoreBody = (_, ct) =>
        {
            if (outcome == "throw") return Task.FromException<CloudSessionTokens?>(failure);
            if (outcome == "cancel") { session.CancelPendingCommand.Execute(null); return Task.FromCanceled<CloudSessionTokens?>(ct); }
            return Task.FromResult<CloudSessionTokens?>(outcome == "null" ? null : auth.BTokens);
        };
        await WriteAuthorityBSettingsAsync(); var settings = File.ReadAllBytes(AuthorityPath);
        var original = session.InitializeAsync(TestContext.Current.CancellationToken); await original;
        var receipt = session.LastConnectionPreparation!;
        Assert.True(receipt.RestoreEntered); Assert.True(receipt.RestoreTaskReceived); Assert.True(receipt.RestoreTaskJoined);
        Assert.True(receipt.RestoreTaskReferenceReleased); Assert.Null(receipt.RestoreTask);
        Assert.Equal(settings, File.ReadAllBytes(AuthorityPath)); Assert.False(receipt.SignOutEntered); Assert.Null(receipt.SettingsWriteTask);
        if (outcome is "throw" or "cancel")
        {
            Assert.False(receipt.RestoreReturned); Assert.Null(receipt.RestoreResultWasNull); Assert.False(receipt.Published);
            Assert.Same(oldClient, session.Client); Assert.Same(oldAccount, session.Account); Assert.Same(oldProfile, session.CurrentProfile);
            Assert.Equal("https://gateway-a.example/", session.ConfiguredGateway); Assert.Equal(0, old.Disposals); Assert.Equal(1, next.Disposals);
            Assert.Same(auth, receipt.FirstFailureReceiver);
            if (outcome == "throw") Assert.Same(failure, receipt.FirstFailure);
            else Assert.IsAssignableFrom<OperationCanceledException>(receipt.FirstFailure);
            await ProbeAuthorityAsync(session); AssertAuthority(a.Last, "https://gateway-a.example", "Bearer token-A", a.ProfileId); Assert.Empty(b.Observations);
        }
        else
        {
            Assert.True(receipt.RestoreReturned); Assert.Equal(outcome == "null", receipt.RestoreResultWasNull);
            Assert.True(receipt.Published); Assert.Null(receipt.FirstFailure); Assert.Equal(1, old.Disposals); Assert.Equal(0, next.Disposals);
            Assert.Equal("https://gateway-b.example/", session.ConfiguredGateway);
            Assert.Equal(outcome == "success" ? b.Account.AccountId : (Guid?)null, session.Account?.AccountId);
            Assert.Equal(outcome == "success" ? b.ProfileId : (Guid?)null, session.CurrentProfile?.Id);
            await ProbeAuthorityAsync(session);
            AssertAuthority(b.Last, "https://gateway-b.example", outcome == "success" ? "Bearer token-B" : null, outcome == "success" ? b.ProfileId : null);
            Assert.All(b.Observations, row => { Assert.NotEqual("Bearer token-A", row.Authorization); Assert.NotEqual(a.ProfileId.ToString("D"), row.Profile); });
        }
    }

    [Fact] public async Task PendingInitializationRetainsTheExactRestoreTaskAndOldAuthorityUntilItsActualReturn()
    {
        var clock = new Clock(); var auth = new RestorationAuthorization(clock);
        var a = new AuthorityGateway("A"); var b = new AuthorityGateway("B");
        var old = new RestorationTransport(a); var next = new RestorationTransport(b);
        using var session = await AuthoritySessionAsync(auth, clock, old, next);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var restore = new TaskCompletionSource<CloudSessionTokens?>(TaskCreationOptions.RunContinuationsAsynchronously);
        auth.RestoreBody = (_, _) => { entered.TrySetResult(); return restore.Task; };
        await WriteAuthorityBSettingsAsync(); var oldClient = session.Client; var original = session.InitializeAsync(TestContext.Current.CancellationToken);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var receipt = session.LastConnectionPreparation!;
            Assert.Same(restore.Task, receipt.RestoreTask); Assert.True(receipt.RestoreTaskReceived); Assert.False(receipt.RestoreTaskJoined);
            Assert.False(receipt.RestoreTaskReferenceReleased); Assert.False(receipt.Published); Assert.False(original.IsCompleted);
            Assert.Same(oldClient, session.Client); Assert.Equal(a.Account.AccountId, session.Account!.AccountId); Assert.Equal(a.ProfileId, session.CurrentProfile!.Id);
            Assert.Equal(0, old.Disposals); Assert.Equal(0, next.Disposals); Assert.Empty(b.Observations);
            restore.TrySetResult(auth.BTokens); await original;
            Assert.True(receipt.RestoreTaskJoined); Assert.True(receipt.RestoreReturned); Assert.True(receipt.RestoreTaskReferenceReleased); Assert.Null(receipt.RestoreTask);
            await ProbeAuthorityAsync(session); AssertAuthority(b.Last, "https://gateway-b.example", "Bearer token-B", b.ProfileId);
        }
        finally { restore.TrySetResult(auth.BTokens); await original; }
    }

    [Fact] public async Task InitializationPreservesThroughTheOriginalOldDraftTaskOutsideTheTokenGateThenRechecksBeforeRetirement()
    {
        var clock = new Clock(); var auth = new RestorationAuthorization(clock);
        var a = new AuthorityGateway("A"); var b = new AuthorityGateway("B");
        var old = new RestorationTransport(a); var next = new RestorationTransport(b);
        using var session = await AuthoritySessionAsync(auth, clock, old, next);
        var oldClient = session.Client; var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); Task? borrowedTask = null; var calls = 0;
        async Task PreserveOld(CancellationToken ct)
        {
            Assert.Same(oldClient, session.Client); Assert.Equal("token-A", await session.GetAccessTokenAsync(ct));
            Assert.Equal(a.ProfileId, session.CurrentProfile!.Id); Assert.Equal(0, old.Disposals); entered.TrySetResult(); await release.Task;
        }
        Func<CancellationToken, Task> preserve = ct =>
        { if (++calls != 1) return Task.CompletedTask; borrowedTask = PreserveOld(ct); return borrowedTask; };
        session.PreserveDraftsAsync = preserve; auth.RestoreBody = (_, _) => Task.FromResult<CloudSessionTokens?>(auth.BTokens);
        await WriteAuthorityBSettingsAsync(); var original = session.InitializeAsync(TestContext.Current.CancellationToken);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var receipt = session.LastConnectionPreparation!;
            Assert.Same(preserve, receipt.OriginalInitializationPreserve); Assert.Same(borrowedTask, receipt.InitializationPreservationTask);
            Assert.True(receipt.RestoreReturned); Assert.True(receipt.InitializationPreservationEntered); Assert.False(receipt.InitializationPreservationReturned);
            Assert.False(receipt.Published); Assert.False(original.IsCompleted); Assert.Equal(0, old.Disposals);
            release.TrySetResult(); await original;
            Assert.True(receipt.InitializationPreservationReturned); Assert.True(receipt.Published); Assert.True(receipt.RestoreTaskReferenceReleased);
            await ProbeAuthorityAsync(session); AssertAuthority(b.Last, "https://gateway-b.example", "Bearer token-B", b.ProfileId);
        }
        finally { release.TrySetResult(); await original; }
    }

    [Theory]
    [InlineData("clear")]
    [InlineData("old-dispose")]
    [InlineData("configured-notice")]
    [InlineData("draft-notice")]
    public async Task InitializationPublicationFailureKeepsActualAuthorityOutcomeWithoutRestoringOldCredentials(string stage)
    {
        var clock = new Clock(); var auth = new RestorationAuthorization(clock);
        var a = new AuthorityGateway("A"); var b = new AuthorityGateway("B");
        var old = new RestorationTransport(a); var next = new RestorationTransport(b);
        using var session = await AuthoritySessionAsync(auth, clock, old, next);
        var oldClient = session.Client; var failure = new InvalidOperationException("original " + stage);
        auth.RestoreBody = (_, _) => Task.FromResult<CloudSessionTokens?>(auth.BTokens);
        if (stage == "old-dispose") old.DisposeFailure = failure;
        System.ComponentModel.PropertyChangedEventHandler callback = (_, e) =>
        {
            if (stage == "clear" && e.PropertyName == nameof(session.Account) && session.Account is null
                || stage == "configured-notice" && e.PropertyName == nameof(session.IsConfigured) && session.ConfiguredGateway == "https://gateway-b.example/"
                || stage == "draft-notice" && e.PropertyName == nameof(session.HasConnectionDraft) && session.ConfiguredGateway == "https://gateway-b.example/") throw failure;
        };
        session.PropertyChanged += callback;
        try
        {
            await WriteAuthorityBSettingsAsync(); await session.InitializeAsync(TestContext.Current.CancellationToken);
            var receipt = session.LastConnectionPreparation!;
            Assert.Same(failure, receipt.FirstFailure); Assert.True(receipt.RestoreReturned); Assert.True(receipt.RestoreTaskJoined);
            Assert.True(receipt.RestoreTaskReferenceReleased); Assert.Null(receipt.RestoreTask);
            Assert.Null(session.Account); Assert.Null(session.CurrentProfile); Assert.False(session.IsSignedIn);
            Assert.True(receipt.AccountClearEntered);
            if (stage == "clear")
            {
                Assert.False(receipt.AccountClearReturned); Assert.False(receipt.Published); Assert.Same(oldClient, session.Client);
                Assert.Equal(0, old.Disposals); Assert.Equal(1, next.Disposals); Assert.Same(session, receipt.FirstFailureReceiver);
                await ProbeAuthorityAsync(session); AssertAuthority(a.Last, "https://gateway-a.example", null, null); Assert.Empty(b.Observations);
            }
            else
            {
                Assert.True(receipt.AccountClearReturned); Assert.True(receipt.Published); Assert.Same(receipt.PreparedClient, session.Client);
                Assert.False(receipt.CandidateCleanupEntered); Assert.Equal(1, old.Disposals); Assert.Equal(0, next.Disposals);
                Assert.Equal(stage != "old-dispose", receipt.PreviousDisposeReturned);
                Assert.Same(stage == "old-dispose" ? (object)old : session, receipt.FirstFailureReceiver);
                await ProbeAuthorityAsync(session); AssertAuthority(b.Last, "https://gateway-b.example", "Bearer token-B", null);
                Assert.All(b.Observations, row => { Assert.NotEqual("Bearer token-A", row.Authorization); Assert.NotEqual(a.ProfileId.ToString("D"), row.Profile); });
                if (stage == "old-dispose")
                {
                    // The original disposal threw before closing A's transport: its retained client must still refuse B's credentials.
                    var sentToA = a.Observations.Length;
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => oldClient!.SendAsync(HttpMethod.Get, "api/v1/retired-client-probe", cancellationToken: TestContext.Current.CancellationToken));
                    Assert.Equal(sentToA, a.Observations.Length);
                }
            }
        }
        finally { session.PropertyChanged -= callback; old.DisposeFailure = null; if (stage == "old-dispose") old.Dispose(); }
    }

    [Fact] public async Task DisposingDuringUnpublishedRestoreJoinsTheOriginalTaskBeforeReleasingItsCredentialReference()
    {
        var clock = new Clock(); var auth = new RestorationAuthorization(clock);
        var a = new AuthorityGateway("A"); var b = new AuthorityGateway("B");
        var old = new RestorationTransport(a); var next = new RestorationTransport(b);
        var session = await AuthoritySessionAsync(auth, clock, old, next);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var restore = new TaskCompletionSource<CloudSessionTokens?>(TaskCreationOptions.RunContinuationsAsynchronously);
        auth.RestoreBody = (_, _) => { entered.TrySetResult(); return restore.Task; }; // Original task deliberately ignores cancellation.
        await WriteAuthorityBSettingsAsync(); var original = session.InitializeAsync(TestContext.Current.CancellationToken);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var receipt = session.LastConnectionPreparation!; session.Dispose();
            Assert.Same(restore.Task, receipt.RestoreTask); Assert.False(receipt.RestoreTaskJoined); Assert.False(receipt.RestoreTaskReferenceReleased);
            Assert.False(original.IsCompleted); Assert.False(receipt.Published);
            restore.TrySetResult(auth.BTokens); await original;
            Assert.True(receipt.RestoreTaskJoined); Assert.True(receipt.RestoreReturned); Assert.True(receipt.RestoreTaskReferenceReleased); Assert.Null(receipt.RestoreTask);
            Assert.False(receipt.Published); Assert.True(receipt.CandidateCleanupReturned); Assert.Equal(1, next.Disposals); Assert.Empty(b.Observations);
        }
        finally { restore.TrySetResult(auth.BTokens); await original; session.Dispose(); }
    }

    [Theory]
    [InlineData("preserve-refresh")]
    [InlineData("clear-context")]
    public async Task InitializationRefusesInterveningAuthorityChangesWithoutOverwritingTheirActualOutcome(string change)
    {
        var clock = new Clock(); var auth = new RestorationAuthorization(clock);
        var a = new AuthorityGateway("A"); var b = new AuthorityGateway("B");
        var old = new RestorationTransport(a); var next = new RestorationTransport(b);
        using var session = await AuthoritySessionAsync(auth, clock, old, next);
        var oldClient = session.Client; var oldAccount = session.Account;
        var replacement = oldAccount! with { DisplayName = "Actual callback-owned account" };
        auth.RestoreBody = (_, _) => Task.FromResult<CloudSessionTokens?>(auth.BTokens);
        auth.RefreshBody = (_, _, _) => Task.FromResult(new CloudSessionTokens("renewed-A", "renewed-refresh-A", clock.GetUtcNow().AddHours(1)));
        session.PreserveDraftsAsync = async ct =>
        {
            if (change != "preserve-refresh") return;
            clock.Advance(); Assert.Equal("renewed-A", await session.GetAccessTokenAsync(ct));
        };
        EventHandler changed = (_, _) => { if (change == "clear-context") session.Account = replacement; };
        session.ContextChanged += changed;
        try
        {
            await WriteAuthorityBSettingsAsync(); await session.InitializeAsync(TestContext.Current.CancellationToken);
            var receipt = session.LastConnectionPreparation!;
            Assert.True(receipt.RestoreReturned); Assert.True(receipt.RestoreTaskReferenceReleased); Assert.False(receipt.Published);
            Assert.IsType<InvalidOperationException>(receipt.FirstFailure); Assert.Same(oldClient, session.Client);
            Assert.Equal(0, old.Disposals); Assert.Equal(1, next.Disposals); Assert.Empty(b.Observations);
            Assert.Equal(change == "clear-context", receipt.AccountClearEntered);
            Assert.Same(change == "clear-context" ? replacement : oldAccount, session.Account);
            await ProbeAuthorityAsync(session);
            AssertAuthority(a.Last, "https://gateway-a.example", change == "preserve-refresh" ? "Bearer renewed-A" : null,
                change == "preserve-refresh" ? a.ProfileId : null);
        }
        finally { session.ContextChanged -= changed; }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InitializationRetriesTheOriginalFailedClearOwnerAfterNullRestoreWithoutBypassingItsFailure(bool keepFailingObserver)
    {
        var clock = new Clock(); var auth = new RestorationAuthorization(clock);
        var a = new AuthorityGateway("A"); var b = new AuthorityGateway("B");
        var old = new RestorationTransport(a); var next = new RestorationTransport(b);
        using var session = await AuthoritySessionAsync(auth, clock, old, next);
        var failure = new InvalidOperationException("original context observer");
        EventHandler observer = (_, _) => throw failure; session.ContextChanged += observer;
        try
        {
            await session.SignOutCommand.ExecuteAsync(null); // Actual original ClearAccount commits null authority before this observer fails.
            Assert.Null(session.Account); Assert.Null(session.CurrentProfile); Assert.False(session.IsSignedIn); Assert.False(session.IsContextReady);
            if (!keepFailingObserver) session.ContextChanged -= observer;
            auth.RestoreBody = (_, _) => Task.FromResult<CloudSessionTokens?>(null);
            await WriteAuthorityBSettingsAsync(); await session.InitializeAsync(TestContext.Current.CancellationToken);
            var receipt = session.LastConnectionPreparation!;
            Assert.True(receipt.RestoreReturned); Assert.True(receipt.RestoreResultWasNull); Assert.True(receipt.RestoreTaskReferenceReleased);
            Assert.True(receipt.AccountClearEntered); Assert.Equal(!keepFailingObserver, receipt.AccountClearReturned);
            Assert.Equal(!keepFailingObserver, receipt.Published); Assert.Equal(!keepFailingObserver, session.IsContextReady);
            Assert.Null(session.Account); Assert.Null(session.CurrentProfile);
            if (keepFailingObserver)
            {
                Assert.Same(failure, receipt.FirstFailure); Assert.Equal(0, old.Disposals); Assert.Equal(1, next.Disposals); Assert.Empty(b.Observations);
                await ProbeAuthorityAsync(session); AssertAuthority(a.Last, "https://gateway-a.example", null, null);
            }
            else
            {
                Assert.Null(receipt.FirstFailure); Assert.False(session.IsChangingContext); Assert.Equal(1, old.Disposals); Assert.Equal(0, next.Disposals);
                await ProbeAuthorityAsync(session); AssertAuthority(b.Last, "https://gateway-b.example", null, null);
            }
        }
        finally { session.ContextChanged -= observer; }
    }

    private string AuthorityPath => Path.Combine(_directory, "restoration-affinity.json");
    private Task WriteAuthorityBSettingsAsync() => File.WriteAllTextAsync(AuthorityPath,
        """{"version":1,"gateway":"https://gateway-b.example/","issuer":"https://gateway-b.example/","clientId":"native","redirectUri":"http://127.0.0.1:54123/oauth/callback"}""");
    private async Task<CloudSessionViewModel> AuthoritySessionAsync(RestorationAuthorization auth, Clock clock,
        RestorationTransport old, RestorationTransport next)
    {
        var calls = 0;
        var session = new CloudSessionViewModel(auth, AuthorityPath, uri =>
        { var actual = ++calls == 1 ? old : next; actual.BaseAddress = uri; return actual; }, clock)
        { Gateway = "https://gateway-a.example/", Issuer = "https://gateway-a.example/", ClientId = "native", RedirectUri = "http://127.0.0.1:54123/oauth/callback" };
        await session.ConfigureCommand.ExecuteAsync(null); await session.SignInCommand.ExecuteAsync(null);
        Assert.True(session.IsSignedIn); Assert.NotNull(session.CurrentProfile); return session;
    }
    private static Task ProbeAuthorityAsync(CloudSessionViewModel session) =>
        session.Client!.SendAsync(HttpMethod.Get, "api/v1/authority-fixture-probe", cancellationToken: TestContext.Current.CancellationToken);
    private static void AssertAuthority(AuthorityObservation row, string origin, string? authorization, Guid? profile)
    { Assert.Equal(origin, row.Origin); Assert.Equal(authorization, row.Authorization); Assert.Equal(profile?.ToString("D"), row.Profile); }
    private sealed record AuthorityObservation(string Origin, string? Authorization, string? Profile);
    private sealed class AuthorityGateway(string label) : HttpMessageHandler
    {
        internal Guid ProfileId { get; } = Guid.NewGuid();
        internal AccountDto Account { get; private set; } = null!;
        private readonly List<AuthorityObservation> _observations = [];
        internal AuthorityObservation[] Observations { get { lock (_observations) return _observations.ToArray(); } }
        internal AuthorityObservation Last => Observations.Last();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Account ??= new AccountDto { AccountId = Guid.NewGuid(), DisplayName = label,
                FamilyPolicy = new() { IsMinor = false, CanPublish = true }, Profiles = [new() { Id = ProfileId, DisplayName = label }] };
            var row = new AuthorityObservation(request.RequestUri!.GetLeftPart(UriPartial.Authority), request.Headers.Authorization?.ToString(),
                request.Headers.TryGetValues("X-Aquavelle-Profile", out var values) ? values.Single() : null);
            lock (_observations) _observations.Add(row);
            return Task.FromResult(request.RequestUri.AbsolutePath == "/api/v1/identity/me"
                ? new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(Account, PlatformJsonContext.Default.AccountDto), System.Text.Encoding.UTF8, "application/json") }
                : new HttpResponseMessage(System.Net.HttpStatusCode.NoContent));
        }
    }
    private sealed class RestorationTransport(AuthorityGateway handler) : HttpClient(handler)
    {
        internal int Disposals { get; private set; }
        internal Exception? DisposeFailure { get; set; }
        protected override void Dispose(bool disposing)
        {
            if (disposing) { Disposals++; if (DisposeFailure is { } error) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw(); }
            base.Dispose(disposing);
        }
    }
    private sealed class RestorationAuthorization(Clock clock) : ICloudAuthorizationService
    {
        internal CloudSessionTokens BTokens { get; } = new("token-B", "refresh-B", clock.GetUtcNow().AddHours(1));
        internal Func<CloudConnectionOptions, CancellationToken, Task<CloudSessionTokens?>>? RestoreBody { get; set; }
        internal Func<CloudConnectionOptions, CloudSessionTokens, CancellationToken, Task<CloudSessionTokens>>? RefreshBody { get; set; }
        public Task<CloudSessionTokens?> RestoreAsync(CloudConnectionOptions options, CancellationToken ct = default) =>
            RestoreBody?.Invoke(options, ct) ?? Task.FromResult<CloudSessionTokens?>(null);
        public Task<CloudSessionTokens> SignInAsync(CloudConnectionOptions options, CancellationToken ct = default) =>
            Task.FromResult(new CloudSessionTokens("token-A", "refresh-A", clock.GetUtcNow().AddMinutes(1)));
        public Task<CloudSessionTokens> RefreshAsync(CloudConnectionOptions options, CloudSessionTokens tokens, CancellationToken ct = default) =>
            RefreshBody?.Invoke(options, tokens, ct) ?? throw new NotSupportedException();
        public Task SignOutAsync(CloudConnectionOptions options, CloudSessionTokens? tokens, CancellationToken ct = default) => Task.CompletedTask;
    }

    private string PreparationPath => Path.Combine(_directory, "owned-connection.json");
    private async Task<CloudSessionViewModel> PreparedSessionAsync(PreparationAuthorization auth, Clock clock, Func<Uri, HttpClient> factory)
    {
        var session = new CloudSessionViewModel(auth, PreparationPath, factory, clock)
        { Gateway = "https://gateway.example/", Issuer = "https://gateway.example", ClientId = "native", RedirectUri = "http://127.0.0.1:54123/oauth/callback" };
        await session.ConfigureCommand.ExecuteAsync(null); await session.SignInCommand.ExecuteAsync(null); Assert.True(session.IsSignedIn); return session;
    }
    private static void PrepareNewGateway(CloudSessionViewModel session)
    { session.Gateway = "https://other.example/"; session.Issuer = "https://other.example"; }
    private sealed class PreparationTransport : HttpClient
    {
        internal int Disposals { get; private set; }
        internal Exception? DisposeFailure { get; set; }
        internal Action? OnDispose { get; set; }
        internal PreparationTransport() : base(new Gateway()) { }
        protected override void Dispose(bool disposing)
        {
            if (disposing) { Disposals++; OnDispose?.Invoke(); if (DisposeFailure is { } error) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw(); }
            base.Dispose(disposing);
        }
    }
    private sealed class PreparationAuthorization(Clock clock) : ICloudAuthorizationService
    {
        internal int Restores { get; private set; }
        internal int SignOutCalls { get; private set; }
        internal bool LocalRemovalEntered { get; private set; }
        internal Func<Task>? SignOutBody { get; set; }
        public Task<CloudSessionTokens?> RestoreAsync(CloudConnectionOptions options, CancellationToken ct = default)
        { Restores++; return Task.FromResult<CloudSessionTokens?>(null); }
        public Task<CloudSessionTokens> SignInAsync(CloudConnectionOptions options, CancellationToken ct = default) =>
            Task.FromResult(new CloudSessionTokens("initial", "refresh", clock.GetUtcNow().AddHours(1)));
        public Task<CloudSessionTokens> RefreshAsync(CloudConnectionOptions options, CloudSessionTokens tokens, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SignOutAsync(CloudConnectionOptions options, CloudSessionTokens? tokens, CancellationToken ct = default)
        { SignOutCalls++; LocalRemovalEntered = true; return SignOutBody?.Invoke() ?? Task.CompletedTask; }
    }
}
