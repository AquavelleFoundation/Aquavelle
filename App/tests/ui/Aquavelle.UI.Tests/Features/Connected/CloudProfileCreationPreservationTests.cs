// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Net;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Localization;

namespace Aquavelle.UI.Tests.Features.Connected;

/// <summary>Original admitted profile POST and managed editor ownership; no server rollback or native proof.</summary>
public sealed partial class CloudSessionTests
{
    [Fact] public async Task DifferentAccountCommitsAllCreationFieldsBeforeThrowingPresentationObservers()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); FillCreation(session);
        var other = session.Account! with { AccountId = Guid.NewGuid() };
        var failure = new InvalidOperationException("Creation reset listener failed");
        PropertyChangedEventHandler observer = (_, change) =>
        {
            if (change.PropertyName != nameof(CloudSessionViewModel.NewProfileName)) return;
            AssertCreationDefaults(session); Assert.Same(other, session.Account); throw failure;
        };
        session.PropertyChanged += observer;
        try { Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => session.Account = other)); }
        finally { session.PropertyChanged -= observer; }
        AssertCreationDefaults(session); Assert.Same(other, session.Account);
        session.NewProfileName = "Only the new account's explicit edit";
        Assert.True(session.HasProfileCreationDraft);
    }

    [Fact] public async Task SignOutClearsCreationFieldsBeforeFaultingListenersAndStillPurgesOriginalPartition()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); FillCreation(session);
        var account = session.Account!.AccountId; var gateway = session.ConfiguredGateway; var purges = 0;
        session.ClearConnectedDraftsAsync = (origin, id, _) =>
        { Assert.Equal(gateway, origin); Assert.Equal(account, id); AssertCreationDefaults(session); purges++; return Task.CompletedTask; };
        var failure = new InvalidOperationException("Reset observer failed during sign-out");
        PropertyChangedEventHandler observer = (_, change) =>
        {
            if (change.PropertyName != nameof(CloudSessionViewModel.NewProfileBio)) return;
            AssertCreationDefaults(session); Assert.Null(session.Account); throw failure;
        };
        session.PropertyChanged += observer;
        try { await session.SignOutCommand.ExecuteAsync(null); }
        finally { session.PropertyChanged -= observer; }
        Assert.True(auth.SignedOut); Assert.Equal(1, purges); AssertCreationDefaults(session);
        Assert.Null(session.Account); Assert.Null(session.CurrentProfile); Assert.False(session.IsContextReady);
        Assert.Equal(failure.Message, session.Message);
    }

    [Theory]
    [InlineData("kind")]
    [InlineData("name")]
    [InlineData("bio")]
    [InlineData("country")]
    [InlineData("locale")]
    [InlineData("public")]
    public async Task LaterCreationFieldEditSurvivesOriginalSuccessfulPost(string field)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); FillCreation(session);
        var started = PresentationSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var created = CreationHonestReply(session); var posts = 0;
        http.Route = (request, _) =>
        {
            if (request.Method != HttpMethod.Post || request.RequestUri!.AbsolutePath != "/api/v1/identity/profiles") return null;
            posts++; started.TrySetResult(); return response.Task;
        };
        var pending = session.CreateProfileCommand.ExecuteAsync(null);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var actual = session.ProfileCreationRequest!; Assert.False(actual.IsCompleted);
            switch (field)
            {
                case "kind": session.NewProfileKind = "organization"; break;
                case "name": session.NewProfileName = "Later name"; break;
                case "bio": session.NewProfileBio = "Later private biography"; break;
                case "country": session.NewProfileCountry = "GB"; break;
                case "locale": session.NewProfileLocale = "ta"; break;
                case "public": session.NewProfilePublic = false; break;
            }
            var later = CreationFields(session);
            response.TrySetResult(PresentationJson(created, PlatformJsonContext.Default.ProfileDto)); await pending;
            Assert.Same(actual, session.ProfileCreationRequest); Assert.True(actual.IsCompletedSuccessfully);
            Assert.Equal(later, CreationFields(session)); Assert.True(session.HasProfileCreationDraft);
            Assert.Equal(created.Id, session.CurrentProfile!.Id); Assert.Equal(1, posts);
        }
        finally { response.TrySetCanceled(TestContext.Current.CancellationToken); await pending; }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LateOriginalPostCannotPublishAcrossAccountOrClosedContext(bool replaceAccount)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); FillCreation(session);
        var oldFields = CreationFields(session); var started = PresentationSignal(); var posts = 0;
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var created = new ProfileDto { Id = Guid.NewGuid(), DisplayName = "Late original result" };
        http.Route = (request, _) =>
        {
            if (request.Method != HttpMethod.Post || request.RequestUri!.AbsolutePath != "/api/v1/identity/profiles") return null;
            posts++; started.TrySetResult(); return response.Task;
        };
        var pending = session.CreateProfileCommand.ExecuteAsync(null);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var actual = session.ProfileCreationRequest!;
            // A borrowed actor change is possible even while the ordinary editor is disabled.
            if (replaceAccount) session.Account = session.Account! with { AccountId = Guid.NewGuid() };
            else session.Dispose(); // Actual original context/lifetime closure; no invented generation mutation.
            response.TrySetResult(PresentationJson(created, PlatformJsonContext.Default.ProfileDto)); await pending;
            Assert.Same(actual, session.ProfileCreationRequest); Assert.True(actual.IsCompleted);
            Assert.Equal(replaceAccount, actual.IsCompletedSuccessfully);
            Assert.DoesNotContain(session.Profiles, profile => profile.Id == created.Id);
            Assert.NotEqual(created.Id, session.CurrentProfile!.Id); Assert.Equal(1, posts);
            if (replaceAccount)
            { Assert.Equal(AppText.Get("ui.profile.creation.context.changed"), session.Message); AssertCreationDefaults(session); }
            else { Assert.False(session.IsContextReady); Assert.Equal(oldFields, CreationFields(session)); }
        }
        finally { response.TrySetCanceled(TestContext.Current.CancellationToken); await pending; }
    }

    [Fact] public async Task NetworkFailureAndSameAccountRefreshKeepCreationEditorAndOriginalFailureWithoutReplay()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); FillCreation(session); var fields = CreationFields(session);
        var failure = new HttpRequestException("Original POST response was lost"); var posts = 0;
        http.Route = (request, _) =>
        {
            if (request.Method != HttpMethod.Post || request.RequestUri!.AbsolutePath != "/api/v1/identity/profiles") return null;
            posts++; return Task.FromException<HttpResponseMessage>(failure);
        };
        await session.CreateProfileCommand.ExecuteAsync(null);
        var actual = session.ProfileCreationRequest!; Assert.True(actual.IsFaulted);
        Assert.Same(failure, session.ProfileCreationFailure); Assert.Same(failure, await Assert.ThrowsAsync<HttpRequestException>(() => actual));
        Assert.Equal(fields, CreationFields(session)); await session.RefreshAccountCommand.ExecuteAsync(null);
        Assert.Equal(fields, CreationFields(session)); Assert.Same(actual, session.ProfileCreationRequest); Assert.Equal(1, posts);
    }

    [Fact] public async Task CurrentCreationResetsOnlyItsCompletedFormAndExplicitDiscardNeverPosts()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); FillCreation(session);
        var posts = 0; var created = CreationHonestReply(session);
        http.Route = (request, _) =>
        {
            if (request.Method != HttpMethod.Post || request.RequestUri!.AbsolutePath != "/api/v1/identity/profiles") return null;
            posts++; return Task.FromResult(PresentationJson(created, PlatformJsonContext.Default.ProfileDto));
        };
        await session.CreateProfileCommand.ExecuteAsync(null);
        AssertCreationDefaults(session); Assert.Equal(created.Id, session.CurrentProfile!.Id); Assert.Equal(1, posts);
        Assert.True(session.ProfileCreationRequest!.IsCompletedSuccessfully);
        FillCreation(session); session.DiscardProfileCreationCommand.Execute(null);
        AssertCreationDefaults(session); Assert.Equal(1, posts); Assert.Equal(created.Id, session.CurrentProfile.Id);
    }

    [Fact] public async Task ExplicitCancellationRetainsTheOriginalBusyPostUntilItsIgnoringReceiverReturns()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); FillCreation(session); var fields = CreationFields(session);
        var started = PresentationSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var posts = 0; CancellationToken received = default;
        http.Route = (request, ct) =>
        {
            if (request.Method != HttpMethod.Post || request.RequestUri!.AbsolutePath != "/api/v1/identity/profiles") return null;
            received = ct; posts++; started.TrySetResult(); return response.Task;
        };
        var pending = session.CreateProfileCommand.ExecuteAsync(null);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var actual = session.ProfileCreationRequest!; session.CancelPendingCommand.Execute(null);
            Assert.True(received.IsCancellationRequested); Assert.True(session.IsBusy);
            Assert.False(actual.IsCompleted); Assert.False(pending.IsCompleted); Assert.Equal(fields, CreationFields(session));
            response.TrySetResult(PresentationJson(new ProfileDto { Id = Guid.NewGuid() }, PlatformJsonContext.Default.ProfileDto)); await pending;
            Assert.Same(actual, session.ProfileCreationRequest); Assert.False(session.IsBusy); Assert.True(actual.IsCanceled);
            Assert.IsAssignableFrom<OperationCanceledException>(session.ProfileCreationFailure);
            Assert.Equal(fields, CreationFields(session)); Assert.Equal(1, posts);
        }
        finally { response.TrySetCanceled(TestContext.Current.CancellationToken); await pending; }
    }

    [Fact] public async Task NewAccountLoadResetsCreationFormBeforeItsFirstTransitionObserver()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); FillCreation(session);
        var other = session.Account! with { AccountId = Guid.NewGuid(), DisplayName = "Other actor" };
        var failure = new InvalidOperationException("Borrowed account publication failed"); var observed = 0;
        http.Route = (request, _) => request.RequestUri!.AbsolutePath == "/api/v1/identity/me"
            ? Task.FromResult(PresentationJson(other, PlatformJsonContext.Default.AccountDto)) : null;
        PropertyChangedEventHandler observer = (_, change) =>
        {
            if (change.PropertyName != nameof(CloudSessionViewModel.IsChangingContext) || !session.IsChangingContext) return;
            AssertCreationDefaults(session); observed++; throw failure;
        };
        session.PropertyChanged += observer;
        try { await session.RefreshAccountCommand.ExecuteAsync(null); }
        finally { session.PropertyChanged -= observer; }
        Assert.Equal(1, observed); AssertCreationDefaults(session); Assert.False(session.IsContextReady);
        Assert.Equal(failure.Message, session.Message); Assert.Null(session.ProfileCreationRequest);
    }

    [Fact] public async Task ActorChangeDuringAwaitedDraftPreservationRefusesOriginalPostPublication()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); FillCreation(session);
        var entered = PresentationSignal(); var release = PresentationSignal(); var posts = 0;
        var created = CreationHonestReply(session);
        http.Route = (request, _) =>
        {
            if (request.Method != HttpMethod.Post || request.RequestUri!.AbsolutePath != "/api/v1/identity/profiles") return null;
            posts++; return Task.FromResult(PresentationJson(created, PlatformJsonContext.Default.ProfileDto));
        };
        session.PreserveDraftsAsync = _ => { entered.TrySetResult(); return release.Task; };
        var pending = session.CreateProfileCommand.ExecuteAsync(null);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var actual = session.ProfileCreationRequest!; Assert.True(actual.IsCompletedSuccessfully);
            session.Account = session.Account! with { AccountId = Guid.NewGuid() };
            release.TrySetResult(); await pending;
            Assert.Same(actual, session.ProfileCreationRequest); Assert.DoesNotContain(session.Profiles, profile => profile.Id == created.Id);
            AssertCreationDefaults(session); Assert.Equal(1, posts);
            Assert.Equal(AppText.Get("ui.profile.creation.context.changed"), session.Message);
        }
        finally { release.TrySetResult(); await pending; }
    }

    [Theory]
    [InlineData(nameof(CloudSessionViewModel.CurrentProfile))]
    [InlineData(nameof(CloudSessionViewModel.ProfileChoice))]
    public async Task ReentrantPreWriteSelectionCallbackCannotCommitOriginalPostProfileOverNewerActor(string property)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); FillCreation(session);
        var created = CreationHonestReply(session);
        var newerProfile = new ProfileDto { Id = Guid.NewGuid(), DisplayName = "Newer callback-owned profile" };
        var newerAccount = session.Account! with { AccountId = Guid.NewGuid(), Profiles = [newerProfile] };
        var posts = 0; var armed = true;
        http.Route = (request, _) =>
        {
            if (request.Method != HttpMethod.Post || request.RequestUri!.AbsolutePath != "/api/v1/identity/profiles") return null;
            posts++; return Task.FromResult(PresentationJson(created, PlatformJsonContext.Default.ProfileDto));
        };
        PropertyChangingEventHandler observer = (_, change) =>
        {
            if (!armed || change.PropertyName != property) return;
            armed = false;
            session.Account = newerAccount; session.Profiles.Clear(); session.Profiles.Add(newerProfile);
            session.CurrentProfile = newerProfile; session.ProfileChoice = newerProfile;
        };
        session.PropertyChanging += observer;
        try { await session.CreateProfileCommand.ExecuteAsync(null); }
        finally { session.PropertyChanging -= observer; }
        Assert.False(armed); Assert.Same(newerAccount, session.Account);
        Assert.Same(newerProfile, session.CurrentProfile); Assert.Same(newerProfile, session.ProfileChoice);
        Assert.Equal(new[] { newerProfile }, session.Profiles); AssertCreationDefaults(session);
        Assert.True(session.ProfileCreationRequest!.IsCompletedSuccessfully); Assert.Equal(1, posts);
        Assert.Equal(AppText.Get("ui.profile.creation.context.changed"), session.Message); Assert.False(session.IsContextReady);
    }

    [Fact] public async Task ReentrantAccountPreWriteCallbackCannotOverwriteNewerActorOrItsNewForm()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); FillCreation(session);
        var loaded = session.Account! with { AccountId = Guid.NewGuid(), DisplayName = "Original account response" };
        var newerProfile = new ProfileDto { Id = Guid.NewGuid(), DisplayName = "Newer profile" };
        var newer = session.Account! with { AccountId = Guid.NewGuid(), DisplayName = "Newer callback-owned actor", Profiles = [newerProfile] };
        var armed = true;
        http.Route = (request, _) => request.RequestUri!.AbsolutePath == "/api/v1/identity/me"
            ? Task.FromResult(PresentationJson(loaded, PlatformJsonContext.Default.AccountDto)) : null;
        PropertyChangingEventHandler observer = (_, change) =>
        {
            if (!armed || change.PropertyName != nameof(CloudSessionViewModel.Account)) return;
            armed = false; AssertCreationDefaults(session);
            session.Account = newer; session.Profiles.Clear(); session.Profiles.Add(newerProfile);
            session.CurrentProfile = newerProfile; session.ProfileChoice = newerProfile;
            session.NewProfileName = "The newer actor's untouched form";
        };
        session.PropertyChanging += observer;
        try { await session.RefreshAccountCommand.ExecuteAsync(null); }
        finally { session.PropertyChanging -= observer; }
        Assert.False(armed); Assert.Same(newer, session.Account); Assert.Same(newerProfile, session.CurrentProfile);
        Assert.Same(newerProfile, session.ProfileChoice); Assert.Equal(new[] { newerProfile }, session.Profiles);
        Assert.Equal("The newer actor's untouched form", session.NewProfileName); Assert.True(session.HasProfileCreationDraft);
        Assert.False(session.IsContextReady); Assert.Equal(AppText.Get("ui.profile.creation.context.changed"), session.Message);
        Assert.Null(session.ProfileCreationRequest);
    }

    [Theory]
    [InlineData(nameof(CloudSessionViewModel.NewProfileKind))]
    [InlineData(nameof(CloudSessionViewModel.NewProfileName))]
    [InlineData(nameof(CloudSessionViewModel.NewProfileBio))]
    [InlineData(nameof(CloudSessionViewModel.NewProfileCountry))]
    [InlineData(nameof(CloudSessionViewModel.NewProfileLocale))]
    [InlineData(nameof(CloudSessionViewModel.NewProfilePublic))]
    public async Task ReentrantCreationFieldPreWriteCannotBindOriginalActorTextOrBooleanToNewerAccount(string property)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); FillCreation(session);
        var newer = session.Account! with { AccountId = Guid.NewGuid() }; var armed = true;
        PropertyChangingEventHandler observer = (_, change) =>
        {
            if (!armed || change.PropertyName != property) return;
            armed = false; session.Account = newer; session.NewProfileName = "Only the newer actor's own form";
        };
        session.PropertyChanging += observer;
        try
        {
            Assert.Throws<InvalidOperationException>(() =>
            {
                switch (property)
                {
                    case nameof(CloudSessionViewModel.NewProfileKind): session.NewProfileKind = "organization"; break;
                    case nameof(CloudSessionViewModel.NewProfileName): session.NewProfileName = "Old actor's proposed name"; break;
                    case nameof(CloudSessionViewModel.NewProfileBio): session.NewProfileBio = "Old actor's proposed private bio"; break;
                    case nameof(CloudSessionViewModel.NewProfileCountry): session.NewProfileCountry = "GB"; break;
                    case nameof(CloudSessionViewModel.NewProfileLocale): session.NewProfileLocale = "ta"; break;
                    case nameof(CloudSessionViewModel.NewProfilePublic): session.NewProfilePublic = false; break;
                }
            });
        }
        finally { session.PropertyChanging -= observer; }
        Assert.False(armed); Assert.Same(newer, session.Account);
        Assert.Equal(("personal", "Only the newer actor's own form", "", "IN", "en", false), CreationFields(session));
        Assert.Null(session.ProfileCreationRequest); Assert.True(session.HasProfileCreationDraft);
    }

    private static void FillCreation(CloudSessionViewModel session)
    {
        session.NewProfileKind = "farm"; session.NewProfileName = "Original name"; session.NewProfileBio = "Private original biography";
        session.NewProfileCountry = "US"; session.NewProfileLocale = "hi"; session.NewProfilePublic = true;
    }
    private static (string Kind, string Name, string Bio, string Country, string Locale, bool Public) CreationFields(CloudSessionViewModel session)
        => (session.NewProfileKind, session.NewProfileName, session.NewProfileBio, session.NewProfileCountry, session.NewProfileLocale, session.NewProfilePublic);
    private static void AssertCreationDefaults(CloudSessionViewModel session)
    {
        Assert.Equal(("personal", "", "", "IN", "en", false), CreationFields(session)); Assert.False(session.HasProfileCreationDraft);
    }
}
