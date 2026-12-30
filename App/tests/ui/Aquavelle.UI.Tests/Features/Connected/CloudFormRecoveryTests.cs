// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Net.Http.Json;
using Aquavelle.Application.DTOs;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Recovery;
using Innvt.Framework.Abstractions.Recovery;
using Innvt.Framework.Core.Recovery;

namespace Aquavelle.UI.Tests.Features.Connected;

/// <summary>Actual managed Cloud commands and store-null memory facts; no server rollback, native or storage-recovery proof.</summary>
public sealed partial class CloudSessionTests
{
    [Fact] public async Task MemoryConnectionFreezesRawBeforeBusyCallbackAndRetainsAppliedOptionsSeparately()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = MemoryConnection(auth, clock, http);
        session.Gateway = " https://gateway.example "; session.Issuer = " https://gateway.example ";
        session.ClientId = " original native ";
        PropertyChangedEventHandler edit = (_, change) =>
        {
            if (change.PropertyName != nameof(CloudSessionViewModel.IsBusy) || !session.IsBusy) return;
            var admitted = Assert.Single(session.ConnectionSubmissions);
            Assert.True(admitted.ConnectionInputReadReturned); Assert.Null(admitted.ConnectionInputReadBorrow);
            Assert.Null(admitted.ConnectionInputReadFailure); Assert.Equal(" original native ", admitted.ConnectionValues!.ClientId);
            session.ClientId = "later live edit";
        };
        session.PropertyChanged += edit;
        try { await session.ConfigureCommand.ExecuteAsync(null); }
        finally { session.PropertyChanged -= edit; }
        var work = Assert.Single(session.ConnectionSubmissions);
        var raw = work.ConnectionValues!;
        Assert.Equal(" original native ", raw.ClientId); Assert.Equal(" https://gateway.example ", raw.Gateway);
        var parsed = Assert.IsType<CloudConnectionOptions>(work.ParsedRequest);
        Assert.Equal("original native", parsed.ClientId); Assert.Equal("https://gateway.example/", parsed.Gateway);
        Assert.Equal("later live edit", session.ClientId); Assert.True(session.HasConnectionDraft);
        Assert.Same(parsed, work.ReturnedValue);
        Assert.True(work.ReturnObserved);
        var action = work.Action;
        Assert.Same(work.ProducerTask, action.ActualFullTask);
        Assert.Throws<InvalidOperationException>(() => session.ConnectionRecovery!.Current);
        Assert.Throws<InvalidOperationException>(() => action.Captured);
        AssertConnectionCapturedRaw(session, work, input =>
        {
            Assert.Equal(raw.Gateway, input.Gateway); Assert.Equal(raw.Issuer, input.Issuer);
            Assert.Equal(raw.ClientId, input.ClientId); Assert.Equal(raw.RedirectUri, input.RedirectUri);
        });
        Assert.Same(auth, work.OriginalService);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("not a gateway")]
    [InlineData("\ud800")]
    public async Task MemoryConnectionInvalidRawIsRetainedBeforeExistingValidation(string? gateway)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = MemoryConnection(auth, clock, http); session.Gateway = gateway!;
        await session.ConfigureCommand.ExecuteAsync(null);
        var work = Assert.Single(session.ConnectionSubmissions);
        Assert.Equal(gateway, work.ConnectionValues!.Gateway);
        Assert.True(work.ConnectionInputReadReturned); Assert.Null(work.ConnectionInputReadBorrow);
        Assert.NotNull(work.FirstFailure);
        Assert.False(work.ReturnObserved);
        Assert.False(File.Exists(Path.Combine(_directory, "memory-gateway.json")));
        Assert.Equal(gateway, session.Gateway); Assert.False(session.IsConfigured);
    }

    [Fact] public async Task MemoryConnectionCopyRefusalKeepsOversizedLiveTextAndDoesNotEnterCallbacksOrProducer()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = MemoryConnection(auth, clock, http); var calls = 0;
        session.PreserveDraftsAsync = _ => { calls++; return Task.CompletedTask; };
        var original = new string('x', RawFormSnapshotLimits.MaximumFieldCodeUnits + 1); session.Gateway = original;
        await session.ConfigureCommand.ExecuteAsync(null);
        Assert.Same(original, session.Gateway); Assert.Equal(0, calls);
        Assert.Empty(session.ConnectionSubmissions);
        Assert.IsType<ArgumentException>(session.ConnectionCaptureFailure);
        Assert.False(session.IsConfigured); Assert.False(File.Exists(Path.Combine(_directory, "memory-gateway.json")));
    }

    [Fact] public async Task MemoryConnectionCounterRefusalDoesNotReplaceLiveInputWithItsPreviousCopy()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = MemoryConnection(auth, clock, http, maximumVersion: 1);
        var first = ConnectionStamp(session);
        session.ClientId = "new input beyond the resource counter";
        await session.ConfigureCommand.ExecuteAsync(null);
        Assert.Equal("new input beyond the resource counter", session.ClientId);
        Assert.Same(first, ConnectionStamp(session));
        Assert.Empty(session.ConnectionSubmissions); Assert.False(session.IsConfigured);
        Assert.NotNull(session.ConnectionCaptureFailure);
    }

    [Fact] public async Task MemoryConnectionOriginalPreservationFailureSurvivesHandledPresentation()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = MemoryConnection(auth, clock, http);
        var original = new InvalidOperationException("Original preservation callback failed");
        session.PreserveDraftsAsync = _ => Task.FromException(original);
        var actual = session.ConfigureCommand.ExecuteAsync(null); await actual;
        var work = Assert.Single(session.ConnectionSubmissions);
        Assert.Same(actual, work.ProducerTask); Assert.Same(original, work.FirstFailure);
        var action = work.Action;
        Assert.Same(original, action.FirstFailure); Assert.Same(actual, action.ActualFullTask);
        Assert.Equal(original.Message, session.Message); Assert.False(work.ReturnObserved);
        Assert.False(session.IsConfigured); Assert.False(File.Exists(Path.Combine(_directory, "memory-gateway.json")));
    }

    [Fact] public async Task MemoryProfileFreezesAllSixFieldsBeforeBusyCallbackAndRetainsTheActualPost()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); FillCreation(session); session.NewProfileCountry = "us";
        var account = session.Account!; var context = session.ContextVersion;
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = PresentationSignal(); var posts = 0;
        http.Route = (request, _) =>
        { if (!MemoryIsProfilePost(request)) return null; posts++; started.TrySetResult(); return response.Task; };
        PropertyChangedEventHandler edit = (_, change) =>
        {
            if (change.PropertyName != nameof(CloudSessionViewModel.IsBusy) || !session.IsBusy) return;
            var admitted = Assert.Single(session.ProfileCreationSubmissions);
            Assert.True(admitted.ProfileInputReadReturned); Assert.Null(admitted.ProfileInputReadBorrow);
            Assert.Null(admitted.ProfileInputReadFailure); Assert.Equal("us", admitted.ProfileValues!.Country);
            session.NewProfileName = "Later name"; session.NewProfileCountry = "gb";
        };
        session.PropertyChanged += edit; var actual = session.CreateProfileCommand.ExecuteAsync(null);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var work = Assert.Single(session.ProfileCreationSubmissions); var raw = work.ProfileValues!;
            Assert.Equal("Private original biography", raw.Bio); Assert.Equal("us", raw.Country); Assert.NotEqual("Later name", raw.Name);
            Assert.Equal(account.AccountId, raw.Context!.AccountId); Assert.Equal(context, raw.Context.ContextVersion);
            Assert.Same(account, work.OriginalAccount);
            var parsed = Assert.IsType<ProfileInput>(work.ParsedRequest); Assert.Equal(raw.Name, parsed.DisplayName); Assert.Equal("US", parsed.CountryCode);
            var post = (Task<ProfileDto>)work.RequestTask!; Assert.False(post.IsCompleted);
            var action = work.Action;
            Assert.Same(actual, work.ProducerTask); Assert.Same(actual, action.ActualFullTask);
            response.TrySetResult(PresentationJson(CreationHonestReply(parsed), PlatformJsonContext.Default.ProfileDto));
            await actual;
            Assert.Same(await post, work.ReturnedValue); Assert.Same(await post, action.ActualReturnedValue);
            Assert.Equal("Later name", session.NewProfileName); Assert.Equal("gb", session.NewProfileCountry); Assert.Equal(1, posts);
        }
        finally { session.PropertyChanged -= edit; response.TrySetCanceled(TestContext.Current.CancellationToken); await actual; }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MemoryProfileActorOrSelectionChangeInBusyCallbackCannotEnterService(bool changeAccount)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); FillCreation(session); var originalAccount = session.Account; var posts = 0;
        http.Route = (request, _) => { if (MemoryIsProfilePost(request)) posts++; return null; };
        PropertyChangedEventHandler change = (_, args) =>
        {
            if (args.PropertyName != nameof(CloudSessionViewModel.IsBusy) || !session.IsBusy) return;
            if (changeAccount) session.Account = session.Account! with { AccountId = Guid.NewGuid() };
            else session.CurrentProfile = session.Profiles[1];
        };
        session.PropertyChanged += change;
        try { await session.CreateProfileCommand.ExecuteAsync(null); }
        finally { session.PropertyChanged -= change; }
        var work = Assert.Single(session.ProfileCreationSubmissions);
        Assert.Same(originalAccount, work.OriginalAccount); Assert.Equal(0, posts);
        Assert.Null(work.RequestTask); Assert.IsType<InvalidOperationException>(work.FirstFailure);
        Assert.False(work.ReturnObserved);
        if (changeAccount) AssertCreationDefaults(session);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MemoryProfileLatePostReturnIsRetainedBeforeDifferentOrSameAccountPublicationRefusal(bool sameId)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); FillCreation(session);
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously); var started = PresentationSignal(); var posts = 0;
        http.Route = (request, _) => { if (!MemoryIsProfilePost(request)) return null; posts++; started.TrySetResult(); return response.Task; };
        var actual = session.CreateProfileCommand.ExecuteAsync(null);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var work = Assert.Single(session.ProfileCreationSubmissions); var old = work.ProfileValues!;
            session.Account = session.Account! with { AccountId = sameId ? session.Account!.AccountId : Guid.NewGuid(), DisplayName = "New authority publication" };
            response.TrySetResult(PresentationJson(new ProfileDto { Id = Guid.NewGuid(), DisplayName = "Late actual return" }, PlatformJsonContext.Default.ProfileDto)); await actual;
            var returned = await (Task<ProfileDto>)work.RequestTask!;
            var action = work.Action;
            Assert.Same(returned, action.ActualReturnedValue); Assert.True(action.OriginalReturnObserved);
            Assert.IsType<InvalidOperationException>(action.FirstFailure); Assert.DoesNotContain(session.Profiles, profile => profile.Id == returned.Id);
            Assert.NotEqual(returned.Id, session.CurrentProfile?.Id); Assert.Equal(1, posts); Assert.NotEmpty(old.Name!);
            if (!sameId) AssertCreationDefaults(session); else Assert.Equal(old.Name, session.NewProfileName);
        }
        finally { response.TrySetCanceled(TestContext.Current.CancellationToken); await actual; }
    }

    [Fact] public async Task MemoryProfileNetworkAndPresentationFailuresRetainOriginalFirstErrorAndTask()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); FillCreation(session);
        var original = new HttpRequestException("Actual POST transport failure"); var presentation = new InvalidOperationException("Message observer failed");
        http.Route = (request, _) => MemoryIsProfilePost(request) ? Task.FromException<HttpResponseMessage>(original) : null;
        PropertyChangedEventHandler observer = (_, args) => { if (args.PropertyName == nameof(CloudSessionViewModel.Message)) throw presentation; };
        session.PropertyChanged += observer;
        try { Assert.Same(presentation, await Assert.ThrowsAsync<InvalidOperationException>(() => session.CreateProfileCommand.ExecuteAsync(null))); }
        finally { session.PropertyChanged -= observer; }
        var work = Assert.Single(session.ProfileCreationSubmissions); var action = work.Action;
        Assert.Same(original, action.FirstFailure); Assert.Same(original, work.FirstFailure);
        Assert.Contains(action.Failures, error => ReferenceEquals(error.Error, presentation));
        Assert.Same(work.ProducerTask, action.ActualFullTask); Assert.False(action.OriginalReturnObserved);
        Assert.True(session.HasProfileCreationDraft);
    }

    [Fact] public async Task MemoryProfileAccountA_B_AResetNeverRestoresHistoricalTextIntoCurrentRawInput()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); FillCreation(session);
        var accountA = session.Account!; var old = session.ProfileCreationRecovery!;
        var original = ProfileCurrentValues(session, old);
        session.Account = accountA with { AccountId = Guid.NewGuid() };
        var b = session.ProfileCreationRecovery!;
        session.Account = accountA;
        var aAgain = session.ProfileCreationRecovery!;
        Assert.NotSame(old, b); Assert.NotSame(old, aAgain); Assert.NotSame(b, aAgain); AssertCreationDefaults(session);
        var currentValues = ProfileCurrentValues(session, aAgain);
        Assert.Equal("", currentValues.Name); Assert.Equal(accountA.AccountId, currentValues.Context!.AccountId);
        Assert.NotEmpty(original.Name!); Assert.Throws<InvalidOperationException>(() => old.AcceptOwnedInput(ProfileRawCopy(original)));
        Assert.False(old.TryGetOwnedInputStamp(out var closedOld)); Assert.Null(closedOld);
        Assert.False(b.TryGetOwnedInputStamp(out var closedIntermediate)); Assert.Null(closedIntermediate);
        Assert.Throws<InvalidOperationException>(() => old.Current); Assert.Throws<InvalidOperationException>(() => b.Current);
        Assert.Equal(0, session.ProfileCreationRetentionScope.ChargedCustodyFrames);
        Assert.Empty(session.ProfileCreationSubmissions);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MemoryProfileFieldOrAggregateCopyRefusalKeepsLiveInputAndPreventsPost(bool aggregate)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); var posts = 0;
        http.Route = (request, _) => { if (MemoryIsProfilePost(request)) posts++; return null; };
        var original = new string('x', RawFormSnapshotLimits.MaximumFieldCodeUnits + (aggregate ? 0 : 1));
        session.NewProfileName = original;
        if (aggregate) { session.NewProfileBio = original; session.NewProfileLocale = "still live beyond the aggregate limit"; }
        await session.CreateProfileCommand.ExecuteAsync(null);
        Assert.Same(original, session.NewProfileName); Assert.Equal(0, posts); Assert.True(session.HasProfileCreationDraft);
        Assert.Empty(session.ProfileCreationSubmissions);
        Assert.IsType<ArgumentException>(session.ProfileCaptureFailure);
    }

    [Fact] public async Task MemoryProfileExplicitDiscardCreatesOnlyFreshClearedCurrentInputWithoutServiceOrRecoveryReplay()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); FillCreation(session); var posts = 0;
        http.Route = (request, _) => { if (MemoryIsProfilePost(request)) posts++; return null; };
        var old = session.ProfileCreationRecovery!; var raw = ProfileCurrentValues(session, old);
        session.DiscardProfileCreationCommand.Execute(null);
        var current = session.ProfileCreationRecovery!;
        Assert.NotSame(old, current); AssertCreationDefaults(session); Assert.Equal("", ProfileCurrentValues(session, current).Bio);
        Assert.Throws<InvalidOperationException>(() => old.AcceptOwnedInput(ProfileRawCopy(raw))); Assert.Equal(0, posts); Assert.Empty(session.ProfileCreationSubmissions);
        Assert.False(old.TryGetOwnedInputStamp(out var closedOld)); Assert.Null(closedOld); Assert.Throws<InvalidOperationException>(() => old.Current);
        Assert.Equal("Original name", raw.Name); // The independent original value copy is retained, never claimed erased.
        Assert.Equal(0, session.ProfileCreationRetentionScope.ChargedCustodyFrames);
    }

    [Fact] public async Task MemoryProfileCancellationRetainsIgnoringOriginalPostUntilItsActualReturn()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); FillCreation(session);
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously); var started = PresentationSignal(); var posts = 0;
        http.Route = (request, _) => { if (!MemoryIsProfilePost(request)) return null; posts++; started.TrySetResult(); return response.Task; };
        var actual = session.CreateProfileCommand.ExecuteAsync(null);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var work = Assert.Single(session.ProfileCreationSubmissions); var action = work.Action;
            session.CancelPendingCommand.Execute(null);
            Assert.Same(actual, action.ActualFullTask); Assert.False(actual.IsCompleted); Assert.True(session.IsBusy);
            response.TrySetResult(PresentationJson(new ProfileDto { Id = Guid.NewGuid(), DisplayName = "Returned after cancel" }, PlatformJsonContext.Default.ProfileDto)); await actual;
            Assert.IsAssignableFrom<OperationCanceledException>(action.FirstFailure); Assert.True(session.HasProfileCreationDraft); Assert.Equal(1, posts);
            Assert.False(action.OriginalReturnObserved); Assert.False(session.IsBusy);
        }
        finally { response.TrySetCanceled(TestContext.Current.CancellationToken); await actual; }
    }

    [Fact] public async Task MemoryProfileSuccessfulCurrentReturnClearsCurrentRawButKeepsOriginalSubmissionAndRealTask()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); FillCreation(session);
        var posts = 0;
        http.Route = (request, _) =>
        {
            if (!MemoryIsProfilePost(request)) return null;
            posts++; return HonestCreationReply(request);
        };
        async Task<HttpResponseMessage> HonestCreationReply(HttpRequestMessage request)
        {
            var input = (await request.Content!.ReadFromJsonAsync(PlatformJsonContext.Default.ProfileInput))!;
            return PresentationJson(CreationHonestReply(input), PlatformJsonContext.Default.ProfileDto);
        }
        var actual = session.CreateProfileCommand.ExecuteAsync(null); await actual;
        var work = Assert.Single(session.ProfileCreationSubmissions); var action = work.Action;
        AssertCreationDefaults(session); Assert.Equal(1, posts); Assert.Same(actual, action.ActualFullTask);
        Assert.NotSame(work.Session, session.ProfileCreationRecovery);
        Assert.Equal("Original name", work.ProfileValues!.Name); Assert.Equal("", ProfileCurrentValues(session, session.ProfileCreationRecovery!).Name);
        var returned = await (Task<ProfileDto>)work.RequestTask!;
        Assert.Same(returned, action.ActualReturnedValue); Assert.Equal(returned.Id, session.CurrentProfile?.Id);
        Assert.Throws<InvalidOperationException>(() => work.Session.AcceptOwnedInput(ProfileRawCopy(work.ProfileValues!)));
        Assert.False(work.Session.TryGetOwnedInputStamp(out var closedOld)); Assert.Null(closedOld); Assert.Throws<InvalidOperationException>(() => work.Session.Current);
        AssertProfileCapturedValues(session, work); Assert.Equal(1, session.ProfileCreationRetentionScope.ChargedCustodyFrames);
        Assert.False(action.IsExplicitlyRetired); Assert.Null(work.RetirementReceipt); Assert.Null(work.BookkeepingFailure);
        Assert.Null(action.FirstFailure);
    }

    [Fact] public async Task MemoryConnectionExplicitDiscardCapturesSavedRawBeforeThrowingChangedObserver()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = MemoryConnection(auth, clock, http); await session.ConfigureCommand.ExecuteAsync(null);
        var original = Assert.Single(session.ConnectionSubmissions); session.ClientId = "unfinished later text";
        var failure = new InvalidOperationException("Discard display callback failed");
        PropertyChangedEventHandler observer = (_, change) =>
        {
            if (change.PropertyName != nameof(CloudSessionViewModel.ClientId)) return;
            ReadConnectionSnapshot(session, snapshot =>
                Assert.Equal(original.ConnectionValues!.ClientId, snapshot.ImmutablePayload.ImmutableRawInput.ClientId));
            Assert.Equal(original.ConnectionValues!.ClientId, session.ClientId); throw failure;
        };
        session.PropertyChanged += observer;
        try { Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => session.DiscardConnectionCommand.Execute(null))); }
        finally { session.PropertyChanged -= observer; }
        Assert.Equal(original.ConnectionValues!.ClientId, session.ClientId); Assert.Single(session.ConnectionSubmissions);
        Assert.True(original.ReturnObserved); Assert.False(session.HasConnectionDraft);
    }

    private static FormRecoverySession<ProfileCreationRawForm>.OwnedInputStamp ProfileStamp(FormRecoverySession<ProfileCreationRawForm> recovery)
    { Assert.True(recovery.TryGetOwnedInputStamp(out var stamp)); return stamp!; }
    private static CloudSessionViewModel.ProfileCreationDraftValues ProfileValueCopy(ProfileCreationRawForm raw)
    {
        var c = raw.Context;
        return new(raw.Kind, raw.Name, raw.Bio, raw.Country, raw.Locale, raw.IsPublic, c is null ? null : new(c.AccountId,
            c.CurrentProfileId, c.ConfiguredGateway, c.ContextVersion, c.SessionGeneration, c.AuthorityPublicationVersion,
            c.ProfileFormAccountId, c.ProfileFormGateway, c.ProfileFormRevision));
    }
    private static ProfileCreationRawForm ProfileRawCopy(CloudSessionViewModel.ProfileCreationDraftValues values)
    {
        var c = values.Context;
        return new(values.Kind, values.Name, values.Bio, values.Country, values.Locale, values.IsPublic,
            c is null ? null : new(c.AccountId, c.CurrentProfileId, c.ConfiguredGateway, c.ContextVersion,
                c.SessionGeneration, c.AuthorityPublicationVersion, c.ProfileFormAccountId, c.ProfileFormGateway, c.ProfileFormRevision));
    }
    private static void ReadProfileCurrent(CloudSessionViewModel session, FormRecoverySession<ProfileCreationRawForm> recovery,
        Action<FormRecoverySnapshot<ProfileCreationRawForm>> assertion)
    {
        var reader = new object(); Assert.True(recovery.TryBorrowCurrentSnapshot(session, reader, out var borrow));
        try { assertion(borrow!.Snapshot); }
        catch (Exception error)
        {
            try { recovery.RecordSnapshotBorrowFailure(borrow!, reader, error); }
            catch (Exception bookkeeping) { throw new AggregateException(error, bookkeeping); }
            throw;
        }
        Assert.True(recovery.TryReturnSnapshotBorrow(borrow!, session, reader));
    }
    private static CloudSessionViewModel.ProfileCreationDraftValues ProfileCurrentValues(CloudSessionViewModel session,
        FormRecoverySession<ProfileCreationRawForm> recovery)
    {
        CloudSessionViewModel.ProfileCreationDraftValues? values = null;
        ReadProfileCurrent(session, recovery, snapshot => values = ProfileValueCopy(snapshot.ImmutablePayload.ImmutableRawInput));
        return values!;
    }
    private static void AssertProfileCapturedValues(CloudSessionViewModel session,
        CloudSessionViewModel.CloudFormSubmission<ProfileCreationRawForm> work)
    {
        var recovery = work.Session; var reader = new object();
        Assert.True(recovery.TryBorrowCapturedSnapshot(work.Action, session, reader, out var borrow));
        try
        {
            Assert.Equal(work.ProfileInputStamp!.InputVersion, borrow!.Snapshot.InputVersion);
            Assert.Equal(work.ProfileValues, ProfileValueCopy(borrow.Snapshot.ImmutablePayload.ImmutableRawInput));
        }
        catch (Exception error)
        {
            try { recovery.RecordSnapshotBorrowFailure(borrow!, reader, error); }
            catch (Exception bookkeeping) { throw new AggregateException(error, bookkeeping); }
            throw;
        }
        Assert.True(recovery.TryReturnSnapshotBorrow(borrow!, session, reader));
    }

    private static FormRecoverySession<ConnectionRawForm>.OwnedInputStamp ConnectionStamp(CloudSessionViewModel session)
    {
        Assert.True(session.ConnectionRecovery!.TryGetOwnedInputStamp(out var stamp)); return stamp!;
    }
    private static void ReadConnectionSnapshot(CloudSessionViewModel session,
        Action<FormRecoverySnapshot<ConnectionRawForm>> assertion)
    {
        var reader = new object(); var recovery = session.ConnectionRecovery!;
        Assert.True(recovery.TryBorrowCurrentSnapshot(session, reader, out var borrow));
        try { assertion(borrow!.Snapshot); }
        catch (Exception error)
        {
            try { recovery.RecordSnapshotBorrowFailure(borrow!, reader, error); }
            catch (Exception bookkeeping) { throw new AggregateException(error, bookkeeping); }
            throw;
        }
        Assert.True(recovery.TryReturnSnapshotBorrow(borrow!, session, reader));
    }
    private static void AssertConnectionCapturedRaw(CloudSessionViewModel session,
        CloudSessionViewModel.CloudFormSubmission<ConnectionRawForm> original, Action<ConnectionRawForm> assertion)
    {
        var reader = new object(); var recovery = original.Session;
        Assert.True(recovery.TryBorrowCapturedSnapshot(original.Action, session, reader, out var borrow));
        try { assertion(borrow!.Snapshot.ImmutablePayload.ImmutableRawInput); }
        catch (Exception error)
        {
            try { recovery.RecordSnapshotBorrowFailure(borrow!, reader, error); }
            catch (Exception bookkeeping) { throw new AggregateException(error, bookkeeping); }
            throw;
        }
        Assert.True(recovery.TryReturnSnapshotBorrow(borrow!, session, reader));
    }
    private static int ConnectionHistoryCount(CloudSessionViewModel session)
    {
        var count = -1; ReadConnectionSnapshot(session, snapshot => count = snapshot.ImmutablePayload.Submissions.Count); return count;
    }

    private CloudSessionViewModel MemoryConnection(Authorization auth, Clock clock, Gateway http, long maximumVersion = long.MaxValue)
    {
        var path = Path.Combine(_directory, "memory-gateway.json");
        Func<Uri, HttpClient> transport = uri => new HttpClient(http) { BaseAddress = uri };
        return WithConnectionFields(new CloudSessionViewModel(auth, path, transport, clock, maximumVersion));
    }
    private static CloudSessionViewModel WithConnectionFields(CloudSessionViewModel session)
    { session.Gateway = "https://gateway.example/"; session.Issuer = "https://gateway.example"; session.ClientId = "native"; return session; }
    private static bool MemoryIsProfilePost(HttpRequestMessage request) => request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath == "/api/v1/identity/profiles";
}
