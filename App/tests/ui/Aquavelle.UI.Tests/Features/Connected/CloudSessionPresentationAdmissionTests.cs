// SPDX-License-Identifier: MPL-2.0
using Avalonia.Headless.XUnit;
using System.Net;
using System.Text;
using System.Text.Json;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Community;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Localization;

namespace Aquavelle.UI.Tests.Features.Connected;

/// <summary>Actual public host commands and bounded in-memory transport; no Chat view or native execution is implied.</summary>
public sealed partial class CloudSessionTests
{
    [AvaloniaFact] public async Task BorrowedGroveObservesOneClosedLifetimeWithoutLosingItsDraftOrOwningReview()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        var grove = new CommunityViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "grove-language.json")));
        grove.MessageBody = "Keep this unsent local draft"; var reviewBefore = review.CaptureDraft().ToJsonString();
        var observed = new List<bool>();
        grove.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(CommunityViewModel.IsPresentationAlive)) observed.Add(grove.IsPresentationAlive);
        };
        Assert.True(grove.IsPresentationAlive); grove.Dispose(); grove.Dispose();
        Assert.Equal(new[] { false }, observed); Assert.False(grove.IsPresentationAlive);
        Assert.Equal("Keep this unsent local draft", grove.MessageBody); Assert.True(grove.HasDraft);
        Assert.Equal(reviewBefore, review.CaptureDraft().ToJsonString());
        await grove.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(1, http.AccountRequests); Assert.True(session.IsSignedIn);
    }

    [AvaloniaFact] public async Task BorrowedGroveClosesWhileAnIgnoringTransportStillHasALatePage()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        var grove = new CommunityViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "late-grove-language.json")));
        grove.MessageBody = "Unsent while the page is pending";
        var started = PresentationSignal();
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        http.Route = (request, _) =>
        {
            Assert.Equal("/api/v1/community/groups", request.RequestUri!.AbsolutePath);
            started.TrySetResult(); return response.Task;
        };
        var pending = grove.RefreshCommand.ExecuteAsync(null); await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var closed = false;
        grove.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(CommunityViewModel.IsPresentationAlive)) closed = !grove.IsPresentationAlive;
        };
        grove.Dispose(); Assert.True(closed); Assert.False(pending.IsCompleted);
        response.SetResult(PresentationJson(new Page<GroupDto>([], null, null), PlatformJsonContext.Default.GroupPage));
        await pending; Assert.Empty(grove.Groups); Assert.Equal("Unsent while the page is pending", grove.MessageBody);
        Assert.Equal(1, http.AccountRequests);
    }

    [AvaloniaFact] public async Task GroveDisposalRetainsCancellationAndObserverFailuresWhileClosingLatePageAdmission()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        var grove = new CommunityViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "failed-close-language.json")));
        grove.MessageBody = "Retain the local draft after failed physical cleanup";
        var started = PresentationSignal();
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancellationFailure = new InvalidOperationException("Owned context cancellation callback failure");
        var observerFailure = new InvalidOperationException("Owned closure observer failure");
        CancellationTokenRegistration registration = default; var closures = 0;
        http.Route = (_, ct) =>
        {
            registration = ct.Register(() => throw cancellationFailure);
            started.TrySetResult(); return response.Task;
        };
        var pending = grove.RefreshCommand.ExecuteAsync(null); await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        grove.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName != nameof(CommunityViewModel.IsPresentationAlive)) return;
            Assert.False(grove.IsPresentationAlive); closures++; throw observerFailure;
        };
        var error = Assert.Throws<AggregateException>(grove.Dispose);
        Assert.Equal(2, error.InnerExceptions.Count);
        Assert.Same(cancellationFailure, Assert.Single(Assert.IsType<AggregateException>(error.InnerExceptions[0]).Flatten().InnerExceptions));
        Assert.Same(observerFailure, error.InnerExceptions[1]); Assert.False(grove.IsPresentationAlive);
        grove.Dispose(); Assert.Equal(1, closures);
        response.SetResult(PresentationJson(new Page<GroupDto>([], null, null), PlatformJsonContext.Default.GroupPage));
        await pending; registration.Dispose();
        Assert.Empty(grove.Groups); Assert.Equal("Retain the local draft after failed physical cleanup", grove.MessageBody);
        await grove.RefreshCommand.ExecuteAsync(null); Assert.Equal(1, http.AccountRequests); Assert.True(session.IsSignedIn);
    }

    [Fact] public async Task ProfileSwitchClosesBeforePublicationAndReopensOnlyAfterBlockedRestoration()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http);
        var previous = session.CurrentProfile!.Id; var target = session.Profiles[1]; var version = session.ContextVersion;
        var events = new List<string>(); var restoreStarted = PresentationSignal(); var release = PresentationSignal();
        session.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(CloudSessionViewModel.IsChangingContext))
                events.Add(session.IsChangingContext ? "closed:" + session.CurrentProfile!.Id : "open:" + session.CurrentProfile!.Id);
            if (change.PropertyName == nameof(CloudSessionViewModel.CurrentProfile)) Assert.True(session.IsChangingContext);
        };
        session.PreserveDraftsAsync = _ =>
        {
            Assert.Equal(previous, session.CurrentProfile!.Id); Assert.False(session.IsChangingContext);
            events.Add("preserved-old"); return Task.CompletedTask;
        };
        session.ContextChanged += (_, _) =>
        {
            Assert.True(session.IsChangingContext); Assert.Equal(target.Id, session.CurrentProfile!.Id);
            events.Add("context-changed");
        };
        session.RestoreDraftsAsync = _ =>
        {
            Assert.True(session.IsChangingContext); events.Add("restoring"); restoreStarted.TrySetResult(); return release.Task;
        };
        session.HasConnectedDrafts = () => true; session.ProfileChoice = target;
        var switching = session.ConfirmSwitchCommand.ExecuteAsync(null);
        await restoreStarted.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.True(session.IsChangingContext); Assert.True(session.IsBusy); Assert.False(switching.IsCompleted);
        Assert.Equal(new[] { "preserved-old", "closed:" + previous, "context-changed", "restoring" }, events);
        release.SetResult(); await switching;
        Assert.False(session.IsChangingContext); Assert.False(session.IsBusy); Assert.True(session.ContextVersion > version);
        Assert.Equal("open:" + target.Id, events[^1]); Assert.Equal(5, events.Count); Assert.Equal(1, http.AccountRequests);
    }

    [Fact] public async Task AuthorityRefreshHasOneNestedBarrierThroughAccountRowsAndRestoration()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http);
        var profile = session.CurrentProfile!.Id; var transitions = new List<bool>();
        var restored = PresentationSignal(); var release = PresentationSignal(); var publications = 0;
        session.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(CloudSessionViewModel.IsChangingContext)) transitions.Add(session.IsChangingContext);
            if (change.PropertyName is nameof(CloudSessionViewModel.Account) or nameof(CloudSessionViewModel.CurrentProfile))
            { Assert.True(session.IsChangingContext); publications++; }
        };
        session.Profiles.CollectionChanged += (_, _) => { Assert.True(session.IsChangingContext); publications++; };
        session.PreserveDraftsAsync = _ =>
        {
            Assert.True(session.CanReview); Assert.Equal(profile, session.CurrentProfile!.Id); return Task.CompletedTask;
        };
        session.ContextChanged += (_, _) => { Assert.True(session.IsChangingContext); Assert.False(session.CanReview); };
        session.RestoreDraftsAsync = _ => { Assert.True(session.IsChangingContext); restored.TrySetResult(); return release.Task; };
        http.RestrictAuthority(); var refresh = session.RefreshAccountCommand.ExecuteAsync(null);
        await restored.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(new[] { true }, transitions); Assert.True(session.IsChangingContext); Assert.False(refresh.IsCompleted);
        Assert.True(publications >= 4); release.SetResult(); await refresh;
        Assert.Equal(new[] { true, false }, transitions); Assert.False(session.IsChangingContext);
        Assert.False(session.CanReview); Assert.Equal(profile, session.CurrentProfile!.Id); Assert.Equal(2, http.AccountRequests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedOrCancelledRestorationStillCompletesTheContextBarrierWithoutAnotherDispatch(bool cancelled)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); var target = session.Profiles[1];
        var transitions = new List<bool>(); var changed = 0;
        session.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(CloudSessionViewModel.IsChangingContext)) transitions.Add(session.IsChangingContext);
        };
        session.ContextChanged += (_, _) => { Assert.True(session.IsChangingContext); changed++; };
        session.RestoreDraftsAsync = _ => Task.FromException(cancelled
            ? new OperationCanceledException("Owned restoration fixture cancellation")
            : new InvalidOperationException("Owned restoration fixture failure"));
        session.HasConnectedDrafts = () => true; session.ProfileChoice = target;
        await session.ConfirmSwitchCommand.ExecuteAsync(null);
        Assert.Equal(new[] { true, false }, transitions); Assert.False(session.IsChangingContext); Assert.False(session.IsBusy);
        Assert.Equal(1, changed); Assert.Equal(target.Id, session.CurrentProfile!.Id); Assert.Equal(1, http.AccountRequests);
    }

    [Fact] public async Task FailedOldDraftPreservationDoesNotPublishANewActorOrBeginATransition()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); var previous = session.CurrentProfile; var version = session.ContextVersion;
        var transitions = new List<bool>(); var changes = 0;
        session.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(CloudSessionViewModel.IsChangingContext)) transitions.Add(session.IsChangingContext);
        };
        session.ContextChanged += (_, _) => changes++;
        session.PreserveDraftsAsync = _ => Task.FromException(new InvalidOperationException("Owned preservation fixture failure"));
        session.HasConnectedDrafts = () => true; session.ProfileChoice = session.Profiles[1];
        await session.ConfirmSwitchCommand.ExecuteAsync(null);
        Assert.Empty(transitions); Assert.Equal(0, changes); Assert.Same(previous, session.CurrentProfile);
        Assert.Equal(version, session.ContextVersion); Assert.False(session.IsChangingContext); Assert.False(session.IsBusy);
        Assert.Equal(1, http.AccountRequests);
    }

    [Fact] public async Task AccountWithNoProfilesClearsRowsAndPublishesCompletionAfterInvalidation()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); var old = session.Account!; var events = new List<string>();
        var preserved = false; var changed = false;
        session.PreserveDraftsAsync = _ => { Assert.Same(old, session.Account); preserved = true; return Task.CompletedTask; };
        session.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(CloudSessionViewModel.IsChangingContext)) events.Add(session.IsChangingContext ? "closed" : "open");
            if (change.PropertyName is nameof(CloudSessionViewModel.Account) or nameof(CloudSessionViewModel.CurrentProfile)) Assert.True(session.IsChangingContext);
        };
        session.Profiles.CollectionChanged += (_, _) => Assert.True(session.IsChangingContext);
        session.ContextChanged += (_, _) =>
        {
            Assert.True(session.IsChangingContext); Assert.Null(session.CurrentProfile); Assert.Empty(session.Profiles);
            changed = true; events.Add("invalidated");
        };
        http.Route = (request, _) =>
        {
            Assert.Equal("/api/v1/identity/me", request.RequestUri!.AbsolutePath);
            return Task.FromResult(PresentationJson(old with { Profiles = [] }, PlatformJsonContext.Default.AccountDto));
        };
        await session.RefreshAccountCommand.ExecuteAsync(null);
        Assert.True(preserved); Assert.True(changed); Assert.Null(session.CurrentProfile); Assert.Null(session.ProfileChoice);
        Assert.Empty(session.Profiles); Assert.Equal(new[] { "closed", "invalidated", "open" }, events); Assert.False(session.IsChangingContext);
    }

    [Fact] public async Task SignOutInvalidationRemainsClosedAndNeverPublishesAnAccountDuringDraftRemoval()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); var old = session.Account!.AccountId;
        var transitions = new List<bool>(); var invalidated = false; var clearStarted = PresentationSignal(); var release = PresentationSignal();
        session.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(CloudSessionViewModel.IsChangingContext)) transitions.Add(session.IsChangingContext);
            if (change.PropertyName is nameof(CloudSessionViewModel.Account) or nameof(CloudSessionViewModel.CurrentProfile)) Assert.True(session.IsChangingContext);
        };
        session.ContextChanged += (_, _) =>
        {
            Assert.True(session.IsChangingContext); Assert.Null(session.Account); Assert.Null(session.CurrentProfile); invalidated = true;
        };
        session.ClearConnectedDraftsAsync = (_, account, _) =>
        {
            Assert.Equal(old, account); Assert.Null(session.Account); Assert.Null(session.CurrentProfile); Assert.True(invalidated);
            clearStarted.TrySetResult(); return release.Task;
        };
        var logout = session.SignOutCommand.ExecuteAsync(null); await clearStarted.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.False(session.IsSignedIn); Assert.Null(await session.GetAccessTokenAsync(TestContext.Current.CancellationToken)); Assert.False(logout.IsCompleted);
        release.SetResult(); await logout;
        Assert.Equal(new[] { true, false }, transitions); Assert.False(session.IsChangingContext); Assert.Equal(1, http.Revocations);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ProfileTransitionObserverFailureCompletesTheBarrierButKeepsReadinessClosedAndTheSoleFailure(bool failBegin)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); var original = session.CurrentProfile; var target = session.Profiles[1];
        var failure = new InvalidOperationException(failBegin ? "Owned begin observer failure" : "Owned completion observer failure");
        var transitions = new List<bool>(); var restored = 0;
        System.ComponentModel.PropertyChangedEventHandler observeTransition = (_, change) =>
        {
            if (change.PropertyName != nameof(CloudSessionViewModel.IsChangingContext)) return;
            transitions.Add(session.IsChangingContext);
            if (session.IsChangingContext == failBegin) throw failure;
        };
        session.PropertyChanged += observeTransition;
        try
        {
            session.RestoreDraftsAsync = _ => { Assert.True(session.IsChangingContext); restored++; return Task.CompletedTask; };
            session.HasConnectedDrafts = () => true; session.ProfileChoice = target;
            await session.ConfirmSwitchCommand.ExecuteAsync(null);
            Assert.Equal(new[] { true, false }, transitions); Assert.False(session.IsChangingContext); Assert.False(session.IsBusy);
            Assert.Equal(failure.Message, session.Message); Assert.Equal(failBegin ? 0 : 1, restored); Assert.False(session.IsContextReady);
            Assert.Same(failBegin ? original : target, session.CurrentProfile); Assert.Equal(1, http.AccountRequests);
        }
        finally
        {
            session.PropertyChanged -= observeTransition;
        }
    }

    [Fact] public async Task AccountBeginObserverFailureDoesNotPublishNewAuthorityAndAlwaysRestoresItsBarrier()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); var original = session.Account; var profiles = session.Profiles.ToArray();
        var transitions = new List<bool>(); var restored = 0; var invalidated = 0;
        System.ComponentModel.PropertyChangedEventHandler observeTransition = (_, change) =>
        {
            if (change.PropertyName != nameof(CloudSessionViewModel.IsChangingContext)) return;
            transitions.Add(session.IsChangingContext);
            if (session.IsChangingContext) throw new InvalidOperationException("Owned account begin observer failure");
        };
        EventHandler observeInvalidation = (_, _) => invalidated++;
        session.PropertyChanged += observeTransition;
        session.ContextChanged += observeInvalidation;
        try
        {
            session.RestoreDraftsAsync = _ => { restored++; return Task.CompletedTask; };
            http.RestrictAuthority(); await session.RefreshAccountCommand.ExecuteAsync(null);
            Assert.Equal(new[] { true, false }, transitions); Assert.False(session.IsChangingContext);
            Assert.Same(original, session.Account); Assert.Equal(profiles, session.Profiles.ToArray());
            Assert.Equal(0, restored); Assert.Equal(1, invalidated); Assert.True(session.CanReview); Assert.False(session.IsContextReady);
            Assert.Equal("Owned account begin observer failure", session.Message); Assert.Equal(2, http.AccountRequests);
        }
        finally
        {
            session.PropertyChanged -= observeTransition;
            session.ContextChanged -= observeInvalidation;
        }
    }

    [Fact] public async Task NestedContextFailureAttemptsLaterInvalidationAndKeepsTheOuterBarrierUntilCompletion()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); var events = new List<string>(); var restored = 0;
        System.ComponentModel.PropertyChangedEventHandler observeTransition = (_, change) =>
        {
            if (change.PropertyName == nameof(CloudSessionViewModel.IsChangingContext))
            {
                events.Add(session.IsChangingContext ? "begin" : "completion");
                if (!session.IsChangingContext) throw new InvalidOperationException("Owned outer completion failure");
            }
        };
        EventHandler failInvalidation = (_, _) =>
        {
            Assert.True(session.IsChangingContext); events.Add("first-invalidation");
            throw new InvalidOperationException("Owned nested body failure");
        };
        EventHandler observeLaterInvalidation = (_, _) => { Assert.True(session.IsChangingContext); events.Add("later-invalidation"); };
        session.PropertyChanged += observeTransition;
        session.ContextChanged += failInvalidation;
        session.ContextChanged += observeLaterInvalidation;
        try
        {
            session.RestoreDraftsAsync = _ => { restored++; return Task.CompletedTask; };
            http.RestrictAuthority(); await session.RefreshAccountCommand.ExecuteAsync(null);
            Assert.Equal(new[] { "begin", "first-invalidation", "later-invalidation", "completion" }, events);
            Assert.False(session.IsChangingContext); Assert.False(session.CanReview); Assert.Equal(0, restored);
            Assert.Equal(AppText.Get("ui.the.connected.service.is.unavailable.local.work.remains.available.try"), session.Message);
            Assert.Equal(2, http.AccountRequests);
        }
        finally
        {
            session.PropertyChanged -= observeTransition;
            session.ContextChanged -= failInvalidation;
            session.ContextChanged -= observeLaterInvalidation;
        }
    }

    [Fact] public async Task TwoProfileTransitionObserverFailuresCannotReplaceTheOldActorOrReopenReadiness()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); var original = session.CurrentProfile; var version = session.ContextVersion;
        var events = new List<bool>(); var changes = 0;
        System.ComponentModel.PropertyChangedEventHandler failTransition = (_, change) =>
        {
            if (change.PropertyName != nameof(CloudSessionViewModel.IsChangingContext)) return;
            events.Add(session.IsChangingContext); throw new InvalidOperationException(session.IsChangingContext ? "Begin failure" : "End failure");
        };
        EventHandler observeInvalidation = (_, _) => changes++;
        session.PropertyChanged += failTransition;
        session.ContextChanged += observeInvalidation;
        try
        {
            session.HasConnectedDrafts = () => true; session.ProfileChoice = session.Profiles[1];
            await session.ConfirmSwitchCommand.ExecuteAsync(null);
            Assert.Equal(new[] { true, false }, events); Assert.Same(original, session.CurrentProfile); Assert.Equal(version, session.ContextVersion);
            Assert.Equal(1, changes); Assert.False(session.IsChangingContext); Assert.False(session.IsContextReady);
            Assert.Equal(AppText.Get("ui.the.connected.service.is.unavailable.local.work.remains.available.try"), session.Message);
        }
        finally
        {
            session.PropertyChanged -= failTransition;
            session.ContextChanged -= observeInvalidation;
        }
    }

    [Fact] public async Task LogoutObserverFailuresStillCloseEveryAuthorityFieldAttemptLaterSubscribersAndClearTheCapturedPartition()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        var events = new List<string>();
        using var session = await CreatePresentationSessionAsync(new FailingSignOutAuthorization(auth,
            new InvalidOperationException("Owned original sign-out failure"), () => events.Add("authorization")), clock, http);
        var old = session.Account!.AccountId; var clearCount = 0; var version = session.ContextVersion;
        session.HasConnectedDrafts = () => true; session.ProfileChoice = session.Profiles[1];
        Assert.NotNull(session.PendingProfile); Assert.True(session.IsSwitchPending);
        System.ComponentModel.PropertyChangedEventHandler failPublication = (_, change) =>
        {
            if (change.PropertyName is nameof(CloudSessionViewModel.IsChangingContext) or nameof(CloudSessionViewModel.Account))
            {
                Assert.Null(session.Account); Assert.Null(session.CurrentProfile); Assert.Null(session.ProfileChoice);
                Assert.Null(session.PendingProfile); Assert.False(session.IsSwitchPending); Assert.True(session.ContextVersion > version);
                events.Add(change.PropertyName == nameof(CloudSessionViewModel.Account) ? "account" : session.IsChangingContext ? "begin" : "completion");
                throw new InvalidOperationException("Owned logout property callback failure");
            }
        };
        EventHandler failInvalidation = (_, _) => { events.Add("first-invalidation"); throw new InvalidOperationException("Owned logout invalidation failure"); };
        EventHandler observeLaterInvalidation = (_, _) =>
        {
            Assert.True(session.IsChangingContext); Assert.Null(session.Account); Assert.Empty(session.Profiles); events.Add("later-invalidation");
            // Replacing the property must not erase this logout's already captured owned cleanup.
            session.ClearConnectedDraftsAsync = null;
        };
        session.PropertyChanged += failPublication;
        session.ContextChanged += failInvalidation;
        session.ContextChanged += observeLaterInvalidation;
        try
        {
            session.ClearConnectedDraftsAsync = (gateway, account, ct) =>
            {
                Assert.Equal("https://gateway.example/", gateway); Assert.Equal(old, account); Assert.False(ct.CanBeCanceled);
                Assert.Null(session.Account); Assert.Null(session.CurrentProfile); Assert.False(session.IsChangingContext);
                clearCount++; events.Add("cache"); return Task.FromException(new InvalidOperationException("Owned cache removal failure"));
            };
            await session.SignOutCommand.ExecuteAsync(null);
            Assert.Equal(new[] { "authorization", "begin", "account", "first-invalidation", "later-invalidation", "completion", "cache" }, events);
            Assert.Equal(1, clearCount); Assert.True(auth.SignedOut); Assert.Equal(1, http.Revocations);
            Assert.Null(await session.GetAccessTokenAsync(TestContext.Current.CancellationToken)); Assert.Null(session.Account); Assert.Empty(session.Profiles);
            Assert.False(session.IsChangingContext); Assert.False(session.IsBusy);
            Assert.Equal(AppText.Get("ui.the.connected.service.is.unavailable.local.work.remains.available.try"), session.Message);
        }
        finally
        {
            session.PropertyChanged -= failPublication;
            session.ContextChanged -= failInvalidation;
            session.ContextChanged -= observeLaterInvalidation;
        }
    }

    [Fact] public async Task AuthorizationSignOutFailureRemainsVisibleAfterOwnedLocalAndCacheInvalidation()
    {
        var clock = new Clock(); var inner = new Authorization(clock); var http = new Gateway();
        var failure = new InvalidOperationException("Owned authorization sign-out failure");
        using var session = await CreatePresentationSessionAsync(new FailingSignOutAuthorization(inner, failure), clock, http);
        var old = session.Account!.AccountId; var invalidated = 0; var cleared = 0;
        session.ContextChanged += (_, _) => { Assert.Null(session.Account); invalidated++; };
        session.ClearConnectedDraftsAsync = (_, account, _) => { Assert.Equal(old, account); cleared++; return Task.CompletedTask; };
        await session.SignOutCommand.ExecuteAsync(null);
        Assert.Equal(failure.Message, session.Message); Assert.Equal(1, invalidated); Assert.Equal(1, cleared);
        Assert.True(inner.SignedOut); Assert.Null(session.Account); Assert.Null(session.CurrentProfile);
        Assert.Empty(session.Profiles); Assert.Null(await session.GetAccessTokenAsync(TestContext.Current.CancellationToken)); Assert.False(session.IsChangingContext);
    }

    [Fact] public async Task SoleConnectedCacheFailureIsNotReplacedByASuccessfulLogoutMessage()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); var failure = new InvalidOperationException("Owned connected cache deletion failure");
        var clearCount = 0;
        session.ClearConnectedDraftsAsync = (_, _, _) => { clearCount++; return Task.FromException(failure); };
        await session.SignOutCommand.ExecuteAsync(null);
        Assert.Equal(1, clearCount); Assert.Equal(failure.Message, session.Message); Assert.Null(session.Account);
        Assert.Null(await session.GetAccessTokenAsync(TestContext.Current.CancellationToken)); Assert.False(session.IsChangingContext); Assert.True(auth.SignedOut);
    }

    [AvaloniaFact] public async Task CancellationFailureStillClearsAcceptedGroveRowsRejectsPrivateWritesAndRecoversWithoutRecapturingOldText()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var grove = new CommunityViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "context-cancel-language.json")));
        var original = session.CurrentProfile!; var target = session.Profiles[1]; var peer = Guid.NewGuid();
        var row = new ConversationDto(peer, "Synthetic adult peer", "granted", null);
        var received = new MessageDto(Guid.NewGuid(), peer, original.Id, "Private old-profile message", "en", "available", DateTimeOffset.UtcNow);
        http.Route = (request, _) => request.RequestUri!.AbsolutePath switch
        {
            "/api/v1/community/conversations" => Task.FromResult(PresentationJson(new Page<ConversationDto>([row], null, null), PlatformJsonContext.Default.ConversationPage)),
            var path when path == $"/api/v1/community/conversations/{peer:D}/messages" => Task.FromResult(PresentationJson(new Page<MessageDto>([received], null, null), PlatformJsonContext.Default.MessagePage)),
            _ => null
        };
        await grove.LoadConversationsCommand.ExecuteAsync(null); await grove.SelectConversationCommand.ExecuteAsync(grove.Conversations[0]);
        Assert.Equal(received.Id, Assert.Single(grove.Messages).Id); Assert.True(grove.HasCurrentMessageWindow);
        grove.MessageBody = "Old partition must be preserved before changing authority";
        var saved = new List<(Guid Profile, string Text)>(); var restored = 0;
        session.PreserveDraftsAsync = _ => { saved.Add((session.CurrentProfile!.Id, grove.MessageBody)); return Task.CompletedTask; };
        session.RestoreDraftsAsync = _ => { restored++; grove.MessageBody = "Target profile owned draft"; return Task.CompletedTask; };
        var started = PresentationSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationTokenRegistration registration = default; var dispatches = 0;
        http.Route = (request, ct) =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/v1/identity/me") return null;
            dispatches++; Assert.Equal("/api/v1/community/groups", request.RequestUri.AbsolutePath); Assert.Equal(HttpMethod.Get, request.Method);
            registration = ct.Register(() => throw new InvalidOperationException("Owned cancellation failure during context invalidation"));
            started.TrySetResult(); return response.Task;
        };
        var pending = grove.RefreshCommand.ExecuteAsync(null); await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        session.HasConnectedDrafts = () => true; session.ProfileChoice = target; await session.ConfirmSwitchCommand.ExecuteAsync(null);
        Assert.False(session.IsContextReady); Assert.False(session.IsChangingContext); Assert.Equal(target.Id, session.CurrentProfile!.Id);
        Assert.Empty(grove.Conversations); Assert.Empty(grove.Messages); Assert.False(grove.HasCurrentMessageWindow); Assert.Equal("", grove.MessageBody);
        Assert.Equal((original.Id, "Old partition must be preserved before changing authority"), Assert.Single(saved)); Assert.Equal(0, restored);
        await grove.CreateGroupCommand.ExecuteAsync(null); await grove.WatchUpdatesCommand.ExecuteAsync(null); Assert.Equal(1, dispatches);
        var stale = new GroupDto(Guid.NewGuid(), original.Id, "Late old group", "", "en", "private", 1, "owner", []);
        response.SetResult(PresentationJson(new Page<GroupDto>([stale], null, null), PlatformJsonContext.Default.GroupPage));
        await pending; registration.Dispose(); Assert.Empty(grove.Groups);
        http.Route = null; await session.RefreshAccountCommand.ExecuteAsync(null);
        Assert.True(session.IsContextReady); Assert.False(session.IsChangingContext); Assert.Equal(target.Id, session.CurrentProfile!.Id);
        Assert.Single(saved); Assert.Equal(1, restored); Assert.Equal("Target profile owned draft", grove.MessageBody);
    }

    [AvaloniaFact] public async Task PartialAccountPublicationInvalidatesAllOwnedSubscribersAndExplicitRefreshDoesNotSaveStaleTextUnderTheNewAccount()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var grove = new CommunityViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "partial-account-language.json")));
        var old = session.Account!; var replacement = old with { AccountId = Guid.NewGuid(), DisplayName = "Synthetic replacement actor" };
        grove.PostBody = "Private original account text"; var preserved = new List<(Guid Account, string Text)>(); var restores = 0;
        session.PreserveDraftsAsync = _ => { preserved.Add((session.Account!.AccountId, grove.PostBody)); return Task.CompletedTask; };
        session.RestoreDraftsAsync = _ => { Assert.Equal(replacement.AccountId, session.Account!.AccountId); restores++; grove.PostBody = "Owned replacement draft"; return Task.CompletedTask; };
        var throwPublication = true; var invalidations = 0;
        session.PropertyChanged += (_, change) =>
        {
            if (throwPublication && change.PropertyName == nameof(CloudSessionViewModel.IsSignedIn))
                throw new InvalidOperationException("Owned generated account observer failure");
        };
        session.ContextChanged += (_, _) => { Assert.False(session.IsContextReady); Assert.True(session.IsChangingContext); invalidations++; };
        http.Route = (request, _) => request.RequestUri!.AbsolutePath == "/api/v1/identity/me"
            ? Task.FromResult(PresentationJson(replacement, PlatformJsonContext.Default.AccountDto)) : null;
        await session.RefreshAccountCommand.ExecuteAsync(null);
        Assert.Equal(replacement.AccountId, session.Account!.AccountId); Assert.False(session.IsContextReady); Assert.False(session.IsChangingContext);
        Assert.Equal("", grove.PostBody); Assert.Equal(1, invalidations); Assert.Equal(0, restores);
        Assert.Equal((old.AccountId, "Private original account text"), Assert.Single(preserved));
        var current = session.CurrentProfile; session.ProfileChoice = session.Profiles[1]; Assert.Same(current, session.CurrentProfile);
        throwPublication = false; await session.RefreshAccountCommand.ExecuteAsync(null);
        Assert.True(session.IsContextReady); Assert.Equal(2, invalidations); Assert.Equal(1, restores); Assert.Single(preserved);
        Assert.Equal("Owned replacement draft", grove.PostBody);
    }

    [Fact] public async Task ReadinessNotificationFailureCannotLeaveALaterOwnedContextObserverAdmitted()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); var target = session.Profiles[1];
        var reopened = false; var invalidations = 0; var readinessNotices = new List<bool>();
        session.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName != nameof(CloudSessionViewModel.IsContextReady)) return;
            readinessNotices.Add(session.IsContextReady);
            // This first observer accepted the proposed reopen, then its failed close notification
            // prevents later property subscribers from seeing that close. The owned context event must still close it.
            if (!session.IsContextReady && readinessNotices.Count > 1)
                throw new InvalidOperationException("Owned readiness close notification failure");
            reopened = session.IsContextReady;
        };
        session.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(CloudSessionViewModel.IsContextReady) && session.IsContextReady)
                throw new InvalidOperationException("Owned readiness completion notification failure");
        };
        session.ContextChanged += (_, _) => { Assert.False(session.IsContextReady); Assert.True(session.IsChangingContext); reopened = false; invalidations++; };
        session.HasConnectedDrafts = () => true; session.ProfileChoice = target; await session.ConfirmSwitchCommand.ExecuteAsync(null);
        Assert.False(session.IsContextReady); Assert.False(session.IsChangingContext); Assert.False(reopened);
        Assert.Equal(new[] { false, true, false }, readinessNotices); Assert.Equal(2, invalidations);
        Assert.Equal(AppText.Get("ui.the.connected.service.is.unavailable.local.work.remains.available.try"), session.Message);
        Assert.Equal(target.Id, session.CurrentProfile!.Id);
    }

    [Fact] public async Task PrivateClearFailureKeepsAdmissionClosedUntilExplicitFreshRecoveryAndAnonymousKnowledgeRemainsUsable()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var feature = new AdmissionFeature(session) { Text = "Old private state", FailClear = true };
        session.HasConnectedDrafts = () => true; session.ProfileChoice = session.Profiles[1]; await session.ConfirmSwitchCommand.ExecuteAsync(null);
        Assert.False(session.IsContextReady); Assert.Equal(1, feature.Clears); Assert.Equal("Old private state", feature.Text);
        await feature.RequestPrivateAsync(); Assert.Equal(0, feature.Dispatches);
        var preserves = 0; session.PreserveDraftsAsync = _ => { preserves++; return Task.CompletedTask; };
        feature.FailClear = false; await session.RefreshAccountCommand.ExecuteAsync(null);
        Assert.True(session.IsContextReady); Assert.Equal(2, feature.Clears); Assert.Equal("", feature.Text); Assert.Equal(0, preserves);
        await feature.RequestPrivateAsync(); Assert.Equal(1, feature.Dispatches);
        await session.SignOutCommand.ExecuteAsync(null); Assert.Null(session.Account); Assert.True(session.IsContextReady);
        await feature.RequestPublicAsync(); Assert.Equal(2, feature.Dispatches);
    }

    [Fact] public async Task UnchangedAccountRefreshCompletesReadinessWithoutReplacingAcceptedPrivateStateOrRestoringAgain()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var feature = new AdmissionFeature(session) { Text = "Same-context editor" };
        var version = session.ContextVersion; var preserved = 0; var restored = 0;
        session.PreserveDraftsAsync = _ => { Assert.True(session.IsContextReady); preserved++; return Task.CompletedTask; };
        session.RestoreDraftsAsync = _ => { restored++; return Task.CompletedTask; };
        await session.RefreshAccountCommand.ExecuteAsync(null);
        Assert.True(session.IsContextReady); Assert.False(session.IsChangingContext); Assert.Equal(version, session.ContextVersion);
        Assert.Equal(1, preserved); Assert.Equal(0, restored); Assert.Equal(0, feature.Clears); Assert.Equal("Same-context editor", feature.Text);
    }

    [AvaloniaFact] public async Task UnreadyEditorAndCollectionNotificationsCannotRecaptureIntoTheNewPartitionAndFreshRestoreUsesItsOwnDraft()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var feature = new AdmissionFeature(session) { Text = "Original private snapshot", FailClear = true };
        var account = session.Account!.AccountId; var old = session.CurrentProfile!.Id; var target = session.Profiles[1];
        var store = new ConnectedDraftStore(new SecureStorage(), Path.Combine(_directory, "admission-partitions"));
        await store.WriteAsync(session.ConfiguredGateway, account, target.Id, "probe",
            new System.Text.Json.Nodes.JsonObject { ["version"] = 1, ["text"] = "Target partition snapshot" }, TestContext.Current.CancellationToken);
        using var coordinator = new DraftPersistenceCoordinator(session, store,
            new Dictionary<string, ConnectedFeatureViewModel> { ["probe"] = feature, ["review"] = review });
        await coordinator.PreserveAsync(TestContext.Current.CancellationToken);
        session.HasConnectedDrafts = () => true; session.ProfileChoice = target; await session.ConfirmSwitchCommand.ExecuteAsync(null);
        Assert.False(session.IsContextReady); Assert.Equal(target.Id, session.CurrentProfile!.Id);
        var captures = feature.Captures;
        feature.ChangeText("Unconfirmed retained editor"); feature.Items.Add("Unconfirmed retained collection");
        await coordinator.PreserveAsync(TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<InvalidOperationException>(() => review.PersistBeforeEffectAsync!(TestContext.Current.CancellationToken));
        Assert.Equal(captures, feature.Captures);
        Assert.Equal("Original private snapshot", (await store.ReadAsync(session.ConfiguredGateway, account, old, "probe", TestContext.Current.CancellationToken))!["text"]!.GetValue<string>());
        Assert.Equal("Target partition snapshot", (await store.ReadAsync(session.ConfiguredGateway, account, target.Id, "probe", TestContext.Current.CancellationToken))!["text"]!.GetValue<string>());
        feature.FailClear = false; await session.RefreshAccountCommand.ExecuteAsync(null);
        Assert.True(session.IsContextReady); Assert.Equal("Target partition snapshot", feature.Text); Assert.Equal(captures, feature.Captures);
        feature.ChangeText("Confirmed target edit"); await coordinator.PreserveAsync(TestContext.Current.CancellationToken);
        Assert.Equal("Confirmed target edit", (await store.ReadAsync(session.ConfiguredGateway, account, target.Id, "probe", TestContext.Current.CancellationToken))!["text"]!.GetValue<string>());
        Assert.Equal("Original private snapshot", (await store.ReadAsync(session.ConfiguredGateway, account, old, "probe", TestContext.Current.CancellationToken))!["text"]!.GetValue<string>());
    }

    [Fact] public async Task APreviouslyCapturedOldPartitionWriteDrainsBeforeProfilePublicationAndDoesNotRedirectToTheTarget()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var feature = new AdmissionFeature(session) { Text = "Captured old partition" };
        var account = session.Account!.AccountId; var old = session.CurrentProfile!.Id; var target = session.Profiles[1];
        var storage = new PausingDraftStorage(); var store = new ConnectedDraftStore(storage, Path.Combine(_directory, "blocked-admission-drafts"));
        using var coordinator = new DraftPersistenceCoordinator(session, store, new Dictionary<string, ConnectedFeatureViewModel> { ["probe"] = feature });
        var write = coordinator.PreserveAsync(TestContext.Current.CancellationToken); await storage.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        session.HasConnectedDrafts = () => true; session.ProfileChoice = target;
        var switching = session.ConfirmSwitchCommand.ExecuteAsync(null);
        Assert.False(switching.IsCompleted); Assert.True(session.IsContextReady); Assert.False(session.IsChangingContext);
        Assert.Equal(old, session.CurrentProfile!.Id); storage.Release.TrySetResult();
        await Assert.ThrowsAsync<InvalidOperationException>(() => write); await switching;
        Assert.True(session.IsContextReady); Assert.Equal(target.Id, session.CurrentProfile!.Id);
        Assert.Equal("Captured old partition", (await store.ReadAsync(session.ConfiguredGateway, account, old, "probe", TestContext.Current.CancellationToken))!["text"]!.GetValue<string>());
        Assert.Null(await store.ReadAsync(session.ConfiguredGateway, account, target.Id, "probe", TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProfileSwitchKeepsTheOriginalEditorWhenALaterEditSupersedesPreservationAndAutomaticSaveFails(bool automaticAlreadyWriting)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http);
        using var feature = new AdmissionFeature(session) { Text = "Captured old profile draft" };
        var original = session.CurrentProfile!; var target = session.Profiles[1]; var account = session.Account!.AccountId;
        var version = session.ContextVersion; var storage = new PausingDraftStorage();
        var store = new ConnectedDraftStore(storage, Path.Combine(_directory, "superseded-preservation-" + automaticAlreadyWriting));
        using var coordinator = new DraftPersistenceCoordinator(session, store,
            new Dictionary<string, ConnectedFeatureViewModel> { ["probe"] = feature });
        if (automaticAlreadyWriting)
        {
            feature.ChangeText("Captured old profile draft");
            await storage.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        }
        session.HasConnectedDrafts = () => true; session.ProfileChoice = target;
        var switching = session.ConfirmSwitchCommand.ExecuteAsync(null);
        await storage.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.False(switching.IsCompleted); Assert.Same(original, session.CurrentProfile);
        // This is an actual ConnectedDraftStore size refusal, not a substituted preservation callback.
        var latest = new string('x', 2 * 1024 * 1024 + 1); feature.ChangeText(latest);
        storage.Release.TrySetResult(); await switching; await coordinator.CloseAutomatic();
        Assert.Same(original, session.CurrentProfile); Assert.Equal(version, session.ContextVersion);
        Assert.True(session.IsContextReady); Assert.False(session.IsChangingContext); Assert.False(session.IsBusy);
        Assert.Equal(latest, feature.Text); Assert.Equal(0, feature.Clears); Assert.True(session.IsSwitchPending);
        Assert.Equal(AppText.Get("ui.private.draft.storage.needs.attention.keep.this.editor.open.or"), session.Message);
        Assert.Equal("Captured old profile draft", (await store.ReadAsync(session.ConfiguredGateway, account, original.Id,
            "probe", TestContext.Current.CancellationToken))!["text"]!.GetValue<string>());
        Assert.Null(await store.ReadAsync(session.ConfiguredGateway, account, target.Id, "probe", TestContext.Current.CancellationToken));
        Assert.Equal(1, http.AccountRequests);
    }

    [Fact] public async Task ProfileSwitchPublishesOnlyAfterTheCurrentSnapshotCompletesItsBlockedWrite()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http);
        using var feature = new AdmissionFeature(session) { Text = "Current original profile draft" };
        var original = session.CurrentProfile!; var target = session.Profiles[1]; var account = session.Account!.AccountId;
        var version = session.ContextVersion; var storage = new PausingDraftStorage();
        var store = new ConnectedDraftStore(storage, Path.Combine(_directory, "current-preservation"));
        using var coordinator = new DraftPersistenceCoordinator(session, store,
            new Dictionary<string, ConnectedFeatureViewModel> { ["probe"] = feature });
        session.HasConnectedDrafts = () => true; session.ProfileChoice = target;
        var switching = session.ConfirmSwitchCommand.ExecuteAsync(null);
        await storage.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.False(switching.IsCompleted); Assert.Same(original, session.CurrentProfile);
        Assert.Equal(version, session.ContextVersion); Assert.Equal(0, feature.Clears);
        storage.Release.TrySetResult(); await switching; await coordinator.CloseAutomatic();
        Assert.Same(target, session.CurrentProfile); Assert.True(session.ContextVersion > version);
        Assert.True(session.IsContextReady); Assert.False(session.IsChangingContext); Assert.Null(coordinator.OperationFailure);
        Assert.Equal(1, feature.Clears); Assert.Equal("", feature.Text);
        Assert.Equal("Current original profile draft", (await store.ReadAsync(session.ConfiguredGateway, account, original.Id,
            "probe", TestContext.Current.CancellationToken))!["text"]!.GetValue<string>());
        Assert.Null(await store.ReadAsync(session.ConfiguredGateway, account, target.Id, "probe", TestContext.Current.CancellationToken));
        Assert.Equal(1, http.AccountRequests);
    }

    [Fact] public async Task ProfileSwitchRetainsAllEditorsWhenALaterFeatureCannotBePreserved()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http);
        using var first = new AdmissionFeature(session) { Text = "First recoverable editor" };
        using var second = new AdmissionFeature(session) { Text = new string('x', 2 * 1024 * 1024 + 1) };
        var original = session.CurrentProfile!; var target = session.Profiles[1]; var account = session.Account!.AccountId;
        var version = session.ContextVersion; var store = new ConnectedDraftStore(new SecureStorage(), Path.Combine(_directory, "incomplete-preservation"));
        using var coordinator = new DraftPersistenceCoordinator(session, store,
            new Dictionary<string, ConnectedFeatureViewModel> { ["first"] = first, ["second"] = second });
        session.HasConnectedDrafts = () => true; session.ProfileChoice = target;
        await session.ConfirmSwitchCommand.ExecuteAsync(null); await coordinator.CloseAutomatic();
        Assert.Same(original, session.CurrentProfile); Assert.Equal(version, session.ContextVersion); Assert.True(session.IsContextReady);
        Assert.Equal("First recoverable editor", first.Text); Assert.Equal(0, first.Clears); Assert.Equal(0, second.Clears);
        Assert.Equal(2 * 1024 * 1024 + 1, second.Text.Length);
        Assert.Equal(AppText.Get("ui.the.device.draft.exceeds.its.size.limit.save.it.explicitly.to.the.gateway"), session.Message);
        Assert.Equal("First recoverable editor", (await store.ReadAsync(session.ConfiguredGateway, account, original.Id,
            "first", TestContext.Current.CancellationToken))!["text"]!.GetValue<string>());
        foreach (var feature in new[] { "first", "second" })
            Assert.Null(await store.ReadAsync(session.ConfiguredGateway, account, target.Id, feature, TestContext.Current.CancellationToken));
        Assert.Equal(1, http.AccountRequests);
    }

    [Fact] public async Task SignOutDuringAnAwaitedPreservationRefusesItsOldActorAndDrainsBeforePurgingItsKey()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http);
        using var feature = new AdmissionFeature(session) { Text = "Original actor must not be recreated" };
        var gateway = session.ConfiguredGateway; var account = session.Account!.AccountId; var profile = session.CurrentProfile!.Id;
        var storage = new PausingDraftStorage(); var store = new ConnectedDraftStore(storage, Path.Combine(_directory, "purged-preservation"));
        using var coordinator = new DraftPersistenceCoordinator(session, store,
            new Dictionary<string, ConnectedFeatureViewModel> { ["probe"] = feature });
        var preserving = coordinator.PreserveAsync(TestContext.Current.CancellationToken);
        await storage.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var logout = session.SignOutCommand.ExecuteAsync(null);
        Assert.Null(session.Account); Assert.Null(session.CurrentProfile); Assert.False(logout.IsCompleted);
        storage.Release.TrySetResult();
        await Assert.ThrowsAsync<InvalidOperationException>(() => preserving); await logout; await coordinator.CloseAutomatic();
        Assert.True(auth.SignedOut); Assert.Null(session.Account); Assert.Equal("", feature.Text);
        Assert.Null(await session.GetAccessTokenAsync(TestContext.Current.CancellationToken));
        Assert.Null(await store.ReadAsync(gateway, account, profile, "probe", TestContext.Current.CancellationToken));
        Assert.Equal(0, storage.ValueCount); Assert.Equal(1, http.Revocations);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public async Task AutomaticDraftStoreFirstSurvivesDiagnosticAndStatusCallbacksWithoutDuplicateDelivery(
        bool failDiagnostic, bool failStatus, bool afterStatusBackingWrite)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http);
        using var feature = new AdmissionFeature(session) { Text = "Retain this failed automatic draft" };
        var originalProfile = session.CurrentProfile!; var originalMessage = session.Message;
        var first = new IOException("Original automatic secure-store failure");
        var diagnosticError = new InvalidOperationException("Borrowed automatic diagnostic failure");
        var statusError = new IOException("Borrowed automatic status publication failure");
        var storage = new FaultingAutomaticDraftStorage(first, pause: false);
        var path = Path.Combine(_directory, "automatic-first-" + failDiagnostic + failStatus + afterStatusBackingWrite);
        using var coordinator = new DraftPersistenceCoordinator(session, new ConnectedDraftStore(storage, path),
            new Dictionary<string, ConnectedFeatureViewModel> { ["probe"] = feature });
        var diagnostics = 0; var statuses = 0;
        coordinator.OperationDiagnostic = error =>
        {
            diagnostics++; Assert.Same(first, error); Assert.Same(first, coordinator.OperationFailure);
            Assert.Same(coordinator.AutomaticSnapshotTask, coordinator.FailedAutomaticSnapshotTask);
            Assert.Same(coordinator.AutomaticStoreWriteTask, coordinator.FailedAutomaticStoreWriteTask);
            Assert.True(coordinator.FailedAutomaticSnapshotTask!.IsFaulted);
            Assert.True(coordinator.FailedAutomaticStoreWriteTask!.IsFaulted);
            if (failDiagnostic) throw diagnosticError;
        };
        void PublishStatus()
        {
            statuses++; Assert.Same(first, coordinator.OperationFailure);
            if (failStatus) throw statusError;
        }
        System.ComponentModel.PropertyChangingEventHandler changing = (_, change) =>
        { if (change.PropertyName == nameof(CloudSessionViewModel.Message) && !afterStatusBackingWrite) PublishStatus(); };
        System.ComponentModel.PropertyChangedEventHandler changed = (_, change) =>
        { if (change.PropertyName == nameof(CloudSessionViewModel.Message) && afterStatusBackingWrite) PublishStatus(); };
        session.PropertyChanging += changing; session.PropertyChanged += changed;
        try
        {
            feature.ChangeText("Retain this failed automatic draft");
            var originalPump = coordinator.AutomaticCompletionTask;
            await originalPump; await coordinator.CloseAutomatic(); await coordinator.CloseAutomatic();
            Assert.Same(originalPump, coordinator.AutomaticCompletionTask); Assert.True(originalPump.IsCompletedSuccessfully);
            Assert.Same(first, coordinator.OperationFailure); Assert.Equal(1, diagnostics); Assert.Equal(1, statuses);
            var expected = new List<Exception> { first };
            if (failDiagnostic) expected.Add(diagnosticError);
            if (failStatus) expected.Add(statusError);
            Assert.Equal(expected.Count, coordinator.AutomaticFailures.Count);
            for (var i = 0; i < expected.Count; i++) Assert.Same(expected[i], coordinator.AutomaticFailures[i]);
            Assert.Same(first, coordinator.FailedAutomaticSnapshotTask!.Exception!.InnerException);
            Assert.Same(first, coordinator.FailedAutomaticStoreWriteTask!.Exception!.InnerException);
            Assert.Equal(failStatus && !afterStatusBackingWrite ? originalMessage
                : AppText.Get("ui.private.draft.storage.needs.attention.keep.this.editor.open.or"), session.Message);
            Assert.Equal("Retain this failed automatic draft", feature.Text); Assert.Same(originalProfile, session.CurrentProfile);
            Assert.True(session.IsContextReady); Assert.Equal(1, storage.GetCalls); Assert.Equal(0, storage.SetCalls);
            Assert.False(Directory.Exists(path)); Assert.Equal(1, http.AccountRequests);
        }
        finally { session.PropertyChanging -= changing; session.PropertyChanged -= changed; }
    }

    [Fact] public async Task AdmittedAutomaticPumpDrainsOnlyTheLatestCapturedEditThroughTheOriginalTasks()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var feature = new AdmissionFeature(session);
        var profile = session.CurrentProfile!.Id; var account = session.Account!.AccountId; var gateway = session.ConfiguredGateway;
        var storage = new PausingDraftStorage(); var store = new ConnectedDraftStore(storage, Path.Combine(_directory, "automatic-coalesced"));
        using var coordinator = new DraftPersistenceCoordinator(session, store,
            new Dictionary<string, ConnectedFeatureViewModel> { ["probe"] = feature });
        feature.ChangeText("First captured automatic edit");
        await storage.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var originalPump = coordinator.AutomaticCompletionTask; var firstSnapshot = coordinator.AutomaticSnapshotTask;
        var firstWrite = coordinator.AutomaticStoreWriteTask; Assert.NotNull(firstSnapshot); Assert.NotNull(firstWrite);
        Assert.False(firstWrite.IsCompleted); feature.ChangeText("Superseded intermediate edit"); feature.ChangeText("Latest captured automatic edit");
        var closing = coordinator.CloseAutomatic(); Assert.False(closing.IsCompleted);
        storage.Release.TrySetResult(); await closing;
        Assert.Same(originalPump, coordinator.AutomaticCompletionTask); Assert.True(originalPump.IsCompletedSuccessfully);
        Assert.True(firstSnapshot.IsCompletedSuccessfully); Assert.True(firstWrite.IsCompletedSuccessfully);
        Assert.NotSame(firstSnapshot, coordinator.AutomaticSnapshotTask); Assert.NotSame(firstWrite, coordinator.AutomaticStoreWriteTask);
        Assert.True(coordinator.AutomaticSnapshotTask!.IsCompletedSuccessfully); Assert.True(coordinator.AutomaticStoreWriteTask!.IsCompletedSuccessfully);
        Assert.Null(coordinator.OperationFailure); Assert.Empty(coordinator.AutomaticFailures);
        Assert.Equal("Latest captured automatic edit", (await store.ReadAsync(gateway, account, profile, "probe", TestContext.Current.CancellationToken))!["text"]!.GetValue<string>());
        Assert.Equal("Latest captured automatic edit", feature.Text); Assert.Equal(profile, session.CurrentProfile!.Id);
        Assert.Equal(1, storage.ValueCount); Assert.Equal(1, http.AccountRequests);
    }

    [Fact] public async Task FailedAutomaticWriteRetainsItsOriginalTasksWhileANewerSnapshotSucceedsWithoutReplay()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var feature = new AdmissionFeature(session);
        var profile = session.CurrentProfile!.Id; var account = session.Account!.AccountId; var gateway = session.ConfiguredGateway;
        var first = new IOException("First original automatic write failed");
        var storage = new FaultingAutomaticDraftStorage(first, pause: true);
        var store = new ConnectedDraftStore(storage, Path.Combine(_directory, "automatic-newer-after-failure"));
        using var coordinator = new DraftPersistenceCoordinator(session, store,
            new Dictionary<string, ConnectedFeatureViewModel> { ["probe"] = feature });
        var diagnostics = 0; coordinator.OperationDiagnostic = error => { Assert.Same(first, error); diagnostics++; };
        feature.ChangeText("First failed snapshot");
        await storage.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var originalPump = coordinator.AutomaticCompletionTask; var firstSnapshot = coordinator.AutomaticSnapshotTask;
        var firstWrite = coordinator.AutomaticStoreWriteTask; Assert.NotNull(firstSnapshot); Assert.NotNull(firstWrite);
        feature.ChangeText("A different later snapshot"); storage.Release.TrySetResult();
        await originalPump; await coordinator.CloseAutomatic();
        Assert.Same(originalPump, coordinator.AutomaticCompletionTask); Assert.True(originalPump.IsCompletedSuccessfully);
        Assert.Same(firstSnapshot, coordinator.FailedAutomaticSnapshotTask); Assert.Same(firstWrite, coordinator.FailedAutomaticStoreWriteTask);
        Assert.True(firstSnapshot.IsFaulted); Assert.True(firstWrite.IsFaulted);
        Assert.Same(first, firstWrite.Exception!.InnerException); Assert.Same(first, coordinator.OperationFailure);
        Assert.Same(first, Assert.Single(coordinator.AutomaticFailures)); Assert.Equal(1, diagnostics);
        Assert.NotSame(firstWrite, coordinator.AutomaticStoreWriteTask); Assert.True(coordinator.AutomaticStoreWriteTask!.IsCompletedSuccessfully);
        Assert.Equal(3, storage.GetCalls); Assert.Equal(1, storage.SetCalls);
        Assert.Equal("A different later snapshot", (await store.ReadAsync(gateway, account, profile, "probe", TestContext.Current.CancellationToken))!["text"]!.GetValue<string>());
        Assert.Equal("A different later snapshot", feature.Text); Assert.Equal(profile, session.CurrentProfile!.Id);
        Assert.Equal(1, http.AccountRequests);
    }

    [Fact] public async Task LifetimeCancellationOfOriginalAutomaticStoreWorkIsNotReportedAsAStoreFailure()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var feature = new AdmissionFeature(session);
        var profile = session.CurrentProfile!.Id; var originalMessage = session.Message;
        var storage = new PausingDraftStorage(); var path = Path.Combine(_directory, "automatic-lifetime-cancel");
        using var coordinator = new DraftPersistenceCoordinator(session, new ConnectedDraftStore(storage, path),
            new Dictionary<string, ConnectedFeatureViewModel> { ["probe"] = feature });
        var diagnostics = 0; coordinator.OperationDiagnostic = _ => diagnostics++;
        feature.ChangeText("Original held automatic draft");
        await storage.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var originalPump = coordinator.AutomaticCompletionTask; var originalSnapshot = coordinator.AutomaticSnapshotTask;
        var originalWrite = coordinator.AutomaticStoreWriteTask; coordinator.Dispose();
        storage.Release.TrySetResult(); await originalPump; await coordinator.CloseAutomatic();
        Assert.Same(originalPump, coordinator.AutomaticCompletionTask); Assert.True(originalPump.IsCompletedSuccessfully);
        Assert.True(originalSnapshot!.IsCanceled); Assert.True(originalWrite!.IsCanceled);
        Assert.Null(coordinator.OperationFailure); Assert.Empty(coordinator.AutomaticFailures); Assert.Equal(0, diagnostics);
        Assert.Null(coordinator.FailedAutomaticStoreWriteTask); Assert.Equal(originalMessage, session.Message);
        Assert.Equal("Original held automatic draft", feature.Text); Assert.Equal(profile, session.CurrentProfile!.Id);
        Assert.Equal(0, storage.ValueCount); Assert.False(Directory.Exists(path)); Assert.Equal(1, http.AccountRequests);
    }

    [Fact] public async Task StoreCancellationWithoutLifetimeCancellationRetainsTheExactCaughtFirst()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var feature = new AdmissionFeature(session);
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        var first = new OperationCanceledException("Original secure-store cancellation", null, cancelled.Token);
        var storage = new FaultingAutomaticDraftStorage(first, pause: false);
        using var coordinator = new DraftPersistenceCoordinator(session,
            new ConnectedDraftStore(storage, Path.Combine(_directory, "automatic-unexpected-cancel")),
            new Dictionary<string, ConnectedFeatureViewModel> { ["probe"] = feature });
        var diagnostics = 0; coordinator.OperationDiagnostic = error => { Assert.Same(first, error); diagnostics++; };
        feature.ChangeText("Cancellation did not discard this draft");
        await coordinator.AutomaticCompletionTask; await coordinator.CloseAutomatic();
        Assert.Same(first, coordinator.OperationFailure); Assert.Same(first, Assert.Single(coordinator.AutomaticFailures));
        Assert.True(coordinator.FailedAutomaticSnapshotTask!.IsCanceled); Assert.True(coordinator.FailedAutomaticStoreWriteTask!.IsCanceled);
        Assert.Equal(1, diagnostics); Assert.Equal(1, storage.GetCalls); Assert.Equal(0, storage.SetCalls);
        Assert.Equal("Cancellation did not discard this draft", feature.Text); Assert.True(session.IsContextReady);
        Assert.Equal(AppText.Get("ui.private.draft.storage.needs.attention.keep.this.editor.open.or"), session.Message);
    }

    [Fact] public async Task RepeatedHeldStoreFailureRetainsOnlyFirstAndLatestOriginalInvocationReceiptsWithoutPhysicalReplay()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var feature = new AdmissionFeature(session);
        var body = new IOException("Original temporary write failed"); var cleanup = new IOException("Original temporary delete failed");
        var writes = 0; var deletes = 0; var moves = 0; var diagnostics = 0;
        async Task WriteTemporaryAsync(string path, byte[] bytes, CancellationToken ct)
        { writes++; await File.WriteAllBytesAsync(path, bytes, ct); throw body; }
        var store = new ConnectedDraftStore(new SecureStorage(), Path.Combine(_directory, "automatic-held-cleanup"),
            new ConnectedDraftStore.WriteFiles(WriteTemporaryAsync,
                (source, destination, overwrite) => { moves++; File.Move(source, destination, overwrite); },
                _ => { deletes++; throw cleanup; }));
        using var coordinator = new DraftPersistenceCoordinator(session, store,
            new Dictionary<string, ConnectedFeatureViewModel> { ["probe"] = feature });
        ConnectedDraftStore.DraftWriteCleanupException? carrier = null;
        DraftPersistenceCoordinator.AutomaticFailureReceipt? firstReceipt = null;
        Task? priorSnapshot = null; Task? priorWrite = null; byte[]? originalTemporary = null;
        coordinator.OperationDiagnostic = error =>
        {
            diagnostics++; var caught = Assert.IsType<ConnectedDraftStore.DraftWriteCleanupException>(error);
            carrier ??= caught; Assert.Same(carrier, caught); Assert.Same(carrier, coordinator.OperationFailure);
        };
        for (var i = 0; i < 80; i++)
        {
            feature.ChangeText("Current held draft " + i);
            var pump = coordinator.AutomaticCompletionTask; await pump;
            Assert.True(pump.IsCompletedSuccessfully);
            var current = coordinator.CurrentAutomaticFailure!;
            firstReceipt ??= current; Assert.Same(firstReceipt, coordinator.FirstAutomaticFailure);
            Assert.Same(carrier, current.Primary); Assert.Same(carrier, Assert.Single(current.Errors));
            Assert.Same(coordinator.AutomaticSnapshotTask, current.SnapshotTask);
            Assert.Same(coordinator.AutomaticStoreWriteTask, current.StoreWriteTask);
            Assert.True(current.SnapshotTaskReturned); Assert.True(current.StoreWriteTaskReturned);
            Assert.True(current.SnapshotTask!.IsFaulted); Assert.True(current.StoreWriteTask!.IsFaulted);
            Assert.Same(carrier, current.StoreWriteTask.Exception!.InnerException);
            Assert.NotSame(priorSnapshot, current.SnapshotTask); Assert.NotSame(priorWrite, current.StoreWriteTask);
            Assert.Equal(i == 0 ? 1 : 2, coordinator.AutomaticFailureReceipts.Count);
            Assert.Same(firstReceipt, coordinator.AutomaticFailureReceipts[0]);
            Assert.Same(current, coordinator.AutomaticFailureReceipts[^1]);
            Assert.Same(firstReceipt.SnapshotTask, coordinator.FailedAutomaticSnapshotTask);
            Assert.Same(firstReceipt.StoreWriteTask, coordinator.FailedAutomaticStoreWriteTask);
            priorSnapshot = current.SnapshotTask; priorWrite = current.StoreWriteTask;
            if (i == 0) originalTemporary = await File.ReadAllBytesAsync(store.LastWriteReceipt!.TemporaryPath, TestContext.Current.CancellationToken);
        }
        await coordinator.CloseAutomatic(); await coordinator.CloseAutomatic();
        Assert.Equal(80, diagnostics); Assert.Equal(1, writes); Assert.Equal(1, deletes); Assert.Equal(0, moves);
        Assert.Same(body, carrier!.BodyFailure); Assert.Same(cleanup, carrier.CleanupFailure);
        Assert.Same(store.LastWriteReceipt, carrier.Receipt); Assert.False(carrier.Receipt.DeleteReturned);
        Assert.Equal(originalTemporary, await File.ReadAllBytesAsync(carrier.Receipt.TemporaryPath, TestContext.Current.CancellationToken));
        Assert.False(File.Exists(carrier.Receipt.DestinationPath));
        Assert.Equal("Current held draft 79", feature.Text); Assert.True(session.IsContextReady); Assert.Equal(1, http.AccountRequests);
    }

    [Fact] public async Task RepeatedDistinctStoreAndCallbackFailuresKeepBoundedOrderedFirstAndLatestTaskFacts()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var feature = new AdmissionFeature(session);
        var storage = new RepeatedAutomaticDraftFailureStorage(); var path = Path.Combine(_directory, "automatic-distinct-failures");
        using var coordinator = new DraftPersistenceCoordinator(session, new ConnectedDraftStore(storage, path),
            new Dictionary<string, ConnectedFeatureViewModel> { ["probe"] = feature });
        Exception? diagnostic = null; Exception? status = null; var reporting = false;
        Exception? firstDiagnostic = null; Exception? firstStatus = null;
        var diagnostics = 0; var statuses = 0; var order = new List<string>();
        DraftPersistenceCoordinator.AutomaticFailureReceipt? firstReceipt = null;
        Task? priorSnapshot = null; Task? priorWrite = null;
        coordinator.OperationDiagnostic = error =>
        {
            reporting = true; diagnostics++; order.Add("diagnostic"); Assert.Same(storage.Failure, error);
            Assert.Same(firstReceipt?.Primary ?? error, coordinator.OperationFailure);
            throw diagnostic!;
        };
        System.ComponentModel.PropertyChangedEventHandler changed = (_, change) =>
        { if (reporting && change.PropertyName == nameof(CloudSessionViewModel.Message)) { statuses++; order.Add("status"); throw status!; } };
        session.PropertyChanged += changed;
        try
        {
            for (var i = 0; i < 64; i++)
            {
                reporting = false; session.Message = "Before distinct failure " + i;
                storage.Failure = new IOException("Original secure-store failure " + i);
                diagnostic = new InvalidOperationException("Borrowed diagnostic failure " + i);
                status = new IOException("Borrowed status failure " + i);
                if (i == 0) { firstDiagnostic = diagnostic; firstStatus = status; }
                feature.ChangeText("Newest distinct draft " + i);
                var pump = coordinator.AutomaticCompletionTask; await pump; Assert.True(pump.IsCompletedSuccessfully);
                var current = coordinator.CurrentAutomaticFailure!; firstReceipt ??= current;
                Assert.Same(firstReceipt, coordinator.FirstAutomaticFailure); Assert.Same(firstReceipt.Primary, coordinator.OperationFailure);
                Assert.Same(storage.Failure, current.Primary); Assert.Same(diagnostic, current.DiagnosticFailure); Assert.Same(status, current.StatusFailure);
                Assert.Equal(3, coordinator.AutomaticFailures.Count);
                Assert.Same(storage.Failure, coordinator.AutomaticFailures[0]); Assert.Same(diagnostic, coordinator.AutomaticFailures[1]);
                Assert.Same(status, coordinator.AutomaticFailures[2]); Assert.Equal(i == 0 ? 1 : 2, coordinator.AutomaticFailureReceipts.Count);
                Assert.Same(coordinator.AutomaticSnapshotTask, current.SnapshotTask); Assert.Same(coordinator.AutomaticStoreWriteTask, current.StoreWriteTask);
                Assert.NotSame(priorSnapshot, current.SnapshotTask); Assert.NotSame(priorWrite, current.StoreWriteTask);
                Assert.Same(current.Primary, current.SnapshotTask!.Exception!.InnerException);
                Assert.Same(current.Primary, current.StoreWriteTask!.Exception!.InnerException);
                Assert.Same(firstReceipt.SnapshotTask, coordinator.FailedAutomaticSnapshotTask);
                Assert.Same(firstReceipt.StoreWriteTask, coordinator.FailedAutomaticStoreWriteTask);
                Assert.Equal(3, firstReceipt.Errors.Count); Assert.Same(firstDiagnostic, firstReceipt.Errors[1]);
                Assert.Same(firstStatus, firstReceipt.Errors[2]); Assert.Equal("diagnostic", order[2 * i]); Assert.Equal("status", order[2 * i + 1]);
                priorSnapshot = current.SnapshotTask; priorWrite = current.StoreWriteTask;
            }
            await coordinator.CloseAutomatic(); await coordinator.CloseAutomatic();
            Assert.Equal(64, diagnostics); Assert.Equal(64, statuses); Assert.Equal(128, order.Count);
            Assert.Equal(64, storage.GetCalls); Assert.Equal(0, storage.SetCalls); Assert.False(Directory.Exists(path));
            Assert.Equal("Newest distinct draft 63", feature.Text); Assert.True(session.IsContextReady); Assert.Equal(1, http.AccountRequests);
        }
        finally { session.PropertyChanged -= changed; }
    }

    [Fact] public async Task DisposedLifetimeBeforePendingEntryRetainsNoTaskFirstWithoutBorrowingPriorCancelledTasks()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var feature = new AdmissionFeature(session);
        var storage = new PausingDraftStorage(); var path = Path.Combine(_directory, "automatic-no-task-first");
        using var coordinator = new DraftPersistenceCoordinator(session, new ConnectedDraftStore(storage, path),
            new Dictionary<string, ConnectedFeatureViewModel> { ["probe"] = feature });
        var diagnostics = 0;
        coordinator.OperationDiagnostic = error =>
        {
            diagnostics++; Assert.IsType<ObjectDisposedException>(error);
            Assert.Same(error, coordinator.OperationFailure); Assert.Null(coordinator.FailedAutomaticSnapshotTask);
            Assert.Null(coordinator.FailedAutomaticStoreWriteTask);
        };
        feature.ChangeText("Original cancelled write");
        await storage.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var pump = coordinator.AutomaticCompletionTask; var originalSnapshot = coordinator.AutomaticSnapshotTask;
        var originalWrite = coordinator.AutomaticStoreWriteTask;
        feature.ChangeText("Pending input retained without a returned write task"); coordinator.Dispose();
        storage.Release.TrySetResult(); await pump; await coordinator.CloseAutomatic();
        Assert.True(pump.IsCompletedSuccessfully); Assert.True(originalSnapshot!.IsCanceled); Assert.True(originalWrite!.IsCanceled);
        var first = Assert.Single(coordinator.AutomaticFailureReceipts);
        Assert.Same(first, coordinator.FirstAutomaticFailure); Assert.Same(first, coordinator.CurrentAutomaticFailure);
        Assert.IsType<ObjectDisposedException>(first.Primary); Assert.Same(first.Primary, coordinator.OperationFailure);
        Assert.False(first.SnapshotTaskReturned); Assert.False(first.StoreWriteTaskReturned);
        Assert.Null(first.SnapshotTask); Assert.Null(first.StoreWriteTask); Assert.Null(coordinator.FailedAutomaticSnapshotTask);
        Assert.Null(coordinator.FailedAutomaticStoreWriteTask); Assert.Same(originalSnapshot, coordinator.AutomaticSnapshotTask);
        Assert.Equal(1, diagnostics); Assert.Same(first.Primary, Assert.Single(coordinator.AutomaticFailures));
        Assert.Equal(0, storage.ValueCount); Assert.False(Directory.Exists(path));
        Assert.Equal("Pending input retained without a returned write task", feature.Text); Assert.True(session.IsContextReady);
    }

    private sealed class RepeatedAutomaticDraftFailureStorage : ISecureStorageService
    {
        internal Exception? Failure { get; set; }
        internal int GetCalls { get; private set; }
        internal int SetCalls { get; private set; }
        public Task<string?> GetAsync(string key) { GetCalls++; return Task.FromException<string?>(Failure!); }
        public Task SetAsync(string key, string value) { SetCalls++; return Task.CompletedTask; }
        public Task<bool> RemoveAsync(string key) => Task.FromResult(false);
    }

    private sealed class FaultingAutomaticDraftStorage(Exception failure, bool pause) : ISecureStorageService
    {
        private readonly Dictionary<string, string> values = [];
        public int GetCalls { get; private set; }
        public int SetCalls { get; private set; }
        public TaskCompletionSource Started { get; } = PresentationSignal();
        public TaskCompletionSource Release { get; } = PresentationSignal();
        public async Task<string?> GetAsync(string key)
        {
            GetCalls++;
            if (GetCalls == 1)
            {
                Started.TrySetResult(); if (pause) await Release.Task;
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            }
            return values.GetValueOrDefault(key);
        }
        public Task SetAsync(string key, string value) { SetCalls++; values[key] = value; return Task.CompletedTask; }
        public Task<bool> RemoveAsync(string key) => Task.FromResult(values.Remove(key));
    }

    private sealed class AdmissionFeature(CloudSessionViewModel session) : ConnectedFeatureViewModel(session)
    {
        public string Text { get; set; } = "";
        public bool FailClear { get; set; }
        public int Clears { get; private set; }
        public int Dispatches { get; private set; }
        public int Captures { get; private set; }
        public System.Collections.ObjectModel.ObservableCollection<string> Items { get; } = [];
        public override IEnumerable<System.Collections.Specialized.INotifyCollectionChanged> DraftCollections => [Items];
        public void ChangeText(string text) { Text = text; OnPropertyChanged(nameof(Text)); }
        public override System.Text.Json.Nodes.JsonObject CaptureDraft()
        { Captures++; return new() { ["version"] = 1, ["text"] = Text }; }
        public override void RestoreDraft(System.Text.Json.Nodes.JsonObject draft) => ChangeText(draft["text"]!.GetValue<string>());
        public override void ClearPrivateContext()
        { Clears++; if (FailClear) throw new InvalidOperationException("Owned private clear failure"); Text = ""; Items.Clear(); }
        public Task RequestPrivateAsync() => RequestAsync((_, _) => { Dispatches++; return Task.CompletedTask; }, true);
        public Task RequestPublicAsync() => RequestAsync((_, _) => { Dispatches++; return Task.CompletedTask; });
    }

    private sealed class PausingDraftStorage : ISecureStorageService
    {
        private readonly Dictionary<string, string> values = [];
        private bool paused;
        public int ValueCount => values.Count;
        public TaskCompletionSource Started { get; } = PresentationSignal();
        public TaskCompletionSource Release { get; } = PresentationSignal();
        public async Task<string?> GetAsync(string key)
        {
            if (!paused) { paused = true; Started.TrySetResult(); await Release.Task; }
            return values.GetValueOrDefault(key);
        }
        public Task SetAsync(string key, string value) { values[key] = value; return Task.CompletedTask; }
        public Task<bool> RemoveAsync(string key) => Task.FromResult(values.Remove(key));
    }

    private async Task<CloudSessionViewModel> CreatePresentationSessionAsync(ICloudAuthorizationService auth, Clock clock, Gateway handler)
    {
        var session = new CloudSessionViewModel(auth, Path.Combine(_directory, "failure-gateway.json"), uri => new HttpClient(handler) { BaseAddress = uri }, clock)
        { Gateway = "https://gateway.example/", Issuer = "https://gateway.example", ClientId = "native", RedirectUri = "http://127.0.0.1:54123/oauth/callback" };
        await session.ConfigureCommand.ExecuteAsync(null); await session.SignInCommand.ExecuteAsync(null);
        Assert.True(session.IsSignedIn); return session;
    }
    private sealed class FailingSignOutAuthorization(Authorization inner, Exception failure, Action? onFailure = null) : ICloudAuthorizationService
    {
        public Task<CloudSessionTokens?> RestoreAsync(CloudConnectionOptions options, CancellationToken ct = default) => inner.RestoreAsync(options, ct);
        public Task<CloudSessionTokens> SignInAsync(CloudConnectionOptions options, CancellationToken ct = default) => inner.SignInAsync(options, ct);
        public Task<CloudSessionTokens> RefreshAsync(CloudConnectionOptions options, CloudSessionTokens tokens, CancellationToken ct = default) => inner.RefreshAsync(options, tokens, ct);
        public async Task SignOutAsync(CloudConnectionOptions options, CloudSessionTokens? tokens, CancellationToken ct = default)
        { await inner.SignOutAsync(options, tokens, ct); onFailure?.Invoke(); System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw(); }
    }

    private static TaskCompletionSource PresentationSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static HttpResponseMessage PresentationJson<T>(T body, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type) =>
        new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(body, type), Encoding.UTF8, "application/json") };
}
