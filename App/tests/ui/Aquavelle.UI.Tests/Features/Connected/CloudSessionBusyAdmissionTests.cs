// SPDX-License-Identifier: MPL-2.0
using Avalonia.Headless.XUnit;
using System.ComponentModel;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Localization;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Features.Connected;

/// <summary>Actual public session actions; synthetic authorization/HTTP only. All cases remain unrun.</summary>
public sealed partial class CloudSessionTests
{
    [AvaloniaTheory]
    [InlineData(false, false)] [InlineData(false, true)]
    [InlineData(true, false)] [InlineData(true, true)]
    public async Task BusyOpeningFailureIsRawAndASeparateCurrentActionStillWorks(bool initialize, bool changed)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var seed = await CreateAsync(auth, clock, http);
        var startupAuth = new BusyStartupAuthorization();
        using var startup = new CloudSessionViewModel(startupAuth, Path.Combine(_directory, "gateway.json"), uri => new HttpClient(new Gateway()) { BaseAddress = uri }, clock);
        var session = initialize ? startup : seed;
        var first = new InvalidOperationException("original Busy opening observer"); var fired = false;
        PropertyChangingEventHandler changing = (_, args) => { if (!changed && args.PropertyName == nameof(session.IsBusy) && !fired) { fired = true; throw first; } };
        PropertyChangedEventHandler notification = (_, args) => { if (changed && args.PropertyName == nameof(session.IsBusy) && session.IsBusy && !fired) { fired = true; throw first; } };
        session.PropertyChanging += changing; session.PropertyChanged += notification;
        Task? actual = null; Exception? observed = null; Exception? failure = null; var message = session.Message;
        try
        {
            actual = initialize ? session.InitializeAsync() : session.RefreshAccountCommand.ExecuteAsync(null);
            observed = await Record.ExceptionAsync(() => actual!);
            Assert.Same(first, observed); Assert.True(fired); Assert.False(session.IsBusy);
            Assert.Equal(message, session.Message); Assert.Equal(1, http.AccountRequests); Assert.Equal(0, startupAuth.RestoreCalls);
            session.PropertyChanging -= changing; session.PropertyChanged -= notification;
            await (initialize ? session.InitializeAsync() : session.RefreshAccountCommand.ExecuteAsync(null));
            Assert.False(session.IsBusy); Assert.Equal(initialize ? 1 : 0, startupAuth.RestoreCalls);
            Assert.Equal(initialize ? 1 : 2, http.AccountRequests);
        }
        catch (Exception error) { failure = error; }
        finally { await FinishBusyCase(failure, () => { }, () => { session.PropertyChanging -= changing; session.PropertyChanged -= notification; }, (actual, observed)); }
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task FormOpeningFailureRetainsOriginalProducerAndNeverEntersItsService(bool changed)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway(); using var session = await CreateAsync(auth, clock, http);
        var before = await File.ReadAllBytesAsync(Path.Combine(_directory, "gateway.json"));
        var first = new InvalidOperationException("form Busy opening"); var fired = false;
        PropertyChangingEventHandler changing = (_, args) => { if (!changed && args.PropertyName == nameof(session.IsBusy) && !fired) { fired = true; throw first; } };
        PropertyChangedEventHandler notification = (_, args) => { if (changed && args.PropertyName == nameof(session.IsBusy) && session.IsBusy && !fired) { fired = true; throw first; } };
        session.PropertyChanging += changing; session.PropertyChanged += notification;
        Task? actual = null; Exception? observed = null; Exception? failure = null;
        try
        {
            actual = session.ConfigureCommand.ExecuteAsync(null); observed = await Record.ExceptionAsync(() => actual!);
            var work = Assert.Single(session.ConnectionSubmissions.Skip(1));
            Assert.Same(actual, work.ProducerTask); Assert.Same(first, work.FirstFailure); Assert.Same(first, observed);
            Assert.Null(work.RequestTask); Assert.False(work.ReturnObserved); Assert.False(auth.SignedOut); Assert.False(session.IsBusy);
            Assert.Equal(before, await File.ReadAllBytesAsync(Path.Combine(_directory, "gateway.json")));
        }
        catch (Exception error) { failure = error; }
        finally { await FinishBusyCase(failure, () => { }, () => { session.PropertyChanging -= changing; session.PropertyChanged -= notification; }, (actual, observed)); }
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task FailedFalseBusyNotificationStillReleasesBackingAfterTheOriginalResponse(bool changed)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway(); using var session = await CreateAsync(auth, clock, http);
        var account = session.Account!; var started = PresentationSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        http.Route = (_, _) => { started.TrySetResult(); return response.Task; };
        var first = new InvalidOperationException("Busy release observer");
        PropertyChangingEventHandler changing = (_, args) => { if (!changed && args.PropertyName == nameof(session.IsBusy) && session.IsBusy) throw first; };
        PropertyChangedEventHandler notification = (_, args) => { if (changed && args.PropertyName == nameof(session.IsBusy) && !session.IsBusy) throw first; };
        session.PropertyChanging += changing; session.PropertyChanged += notification;
        Task? actual = null; Exception? observed = null; Exception? failure = null;
        void Release() => ReleaseBusyResponse(response, account, started.Task.IsCompleted);
        try
        {
            actual = session.RefreshAccountCommand.ExecuteAsync(null);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.True(session.IsBusy); Assert.False(actual.IsCompleted);
            Release(); observed = await Record.ExceptionAsync(() => actual!);
            Assert.Same(first, observed); Assert.False(session.IsBusy);
        }
        catch (Exception error) { failure = error; }
        finally { await FinishBusyCase(failure, Release, () => { session.PropertyChanging -= changing; session.PropertyChanged -= notification; http.Route = null; }, (actual, observed)); }
    }

    [AvaloniaFact]
    public async Task OpeningFirstAndBothReleaseFailuresRemainInTheirActualOrder()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway(); using var session = await CreateAsync(auth, clock, http);
        var first = new InvalidOperationException("opening Changed"); var second = new InvalidOperationException("release Changing"); var third = new InvalidOperationException("release Changed");
        PropertyChangingEventHandler changing = (_, args) => { if (args.PropertyName == nameof(session.IsBusy) && session.IsBusy) throw second; };
        PropertyChangedEventHandler notification = (_, args) => { if (args.PropertyName == nameof(session.IsBusy)) throw session.IsBusy ? first : third; };
        session.PropertyChanging += changing; session.PropertyChanged += notification;
        Task? actual = null; Exception? observed = null; Exception? failure = null;
        try
        {
            actual = session.ConfigureCommand.ExecuteAsync(null); observed = await Record.ExceptionAsync(() => actual!);
            var errors = Assert.IsType<AggregateException>(observed).InnerExceptions;
            Assert.Equal(3, errors.Count); Assert.Same(first, errors[0]); Assert.Same(second, errors[1]); Assert.Same(third, errors[2]);
            var work = Assert.Single(session.ConnectionSubmissions.Skip(1));
            Assert.Same(first, work.FirstFailure); Assert.Same(actual, work.ProducerTask);
            Assert.False(session.IsBusy); Assert.False(auth.SignedOut); Assert.Equal(1, http.AccountRequests);
        }
        catch (Exception error) { failure = error; }
        finally { await FinishBusyCase(failure, () => { }, () => { session.PropertyChanging -= changing; session.PropertyChanged -= notification; }, (actual, observed)); }
    }

    [AvaloniaTheory]
    [InlineData("opening")] [InlineData("pending")] [InlineData("release")]
    public async Task ReplacedBusyOwnerKeepsItsCancellationAndOriginalPendingTask(string phase)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway(); using var session = await CreateAsync(auth, clock, http);
        var replaceInOpening = phase == "opening"; var replaceDuringRelease = phase == "release";
        var account = session.Account!; var started = PresentationSignal(); var newStarted = PresentationSignal();
        var oldResponse = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var newResponse = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0; var oldEntered = false; var newEntered = false; CancellationToken newToken = default;
        http.Route = (_, ct) =>
        {
            calls++;
            if (!replaceInOpening && calls == 1) { oldEntered = true; started.TrySetResult(); return oldResponse.Task; }
            newEntered = true; newToken = ct; started.TrySetResult(); newStarted.TrySetResult(); return newResponse.Task;
        };
        Task? original = null; Task? replacement = null; Exception? failure = null; var replaced = false;
        PropertyChangedEventHandler notification = (_, args) =>
        {
            if (!replaceInOpening || replaced || args.PropertyName != nameof(session.IsBusy) || !session.IsBusy) return;
            replaced = true; session.IsBusy = false; replacement = session.SignInCommand.ExecuteAsync(null);
        };
        PropertyChangingEventHandler changing = (_, args) =>
        {
            if (!replaceDuringRelease || replaced || args.PropertyName != nameof(session.IsBusy) || !session.IsBusy) return;
            replaced = true; session.IsBusy = false; replacement = session.SignInCommand.ExecuteAsync(null);
        };
        session.PropertyChanged += notification; session.PropertyChanging += changing;
        void Release()
        {
            var releases = new PresentationCleanup();
            releases.Attempt(() => ReleaseBusyResponse(oldResponse, account, oldEntered));
            releases.Attempt(() => ReleaseBusyResponse(newResponse, account, newEntered));
            releases.ThrowIfFailed();
        }
        try
        {
            original = session.RefreshAccountCommand.ExecuteAsync(null);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            if (!replaceInOpening && !replaceDuringRelease) { session.IsBusy = false; replacement = session.SignInCommand.ExecuteAsync(null); }
            if (!replaceDuringRelease) { Assert.NotNull(replacement); Assert.False(replacement.IsCompleted); Assert.True(session.IsBusy); }
            ReleaseBusyResponse(oldResponse, account, oldEntered); await original;
            Assert.NotNull(replacement);
            await newStarted.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.True(session.IsBusy); Assert.False(replacement.IsCompleted); Assert.True(newToken.CanBeCanceled);
            session.CancelPendingCommand.Execute(null);
            Assert.True(newToken.IsCancellationRequested); Assert.False(replacement.IsCompleted);
            ReleaseBusyResponse(newResponse, account, newEntered); await replacement;
            Assert.False(session.IsBusy); Assert.Equal(replaceInOpening ? 1 : 2, calls);
        }
        catch (Exception error) { failure = error; }
        finally { await FinishBusyCase(failure, Release, () => { session.PropertyChanged -= notification; session.PropertyChanging -= changing; http.Route = null; }, (original, null), (replacement, null)); }
    }

    [AvaloniaFact]
    public async Task ChangingReservationRefusesUnownedReentryWithoutLosingTheCurrentPositive()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway(); using var session = await CreateAsync(auth, clock, http);
        Task? nested = null; var offered = false;
        PropertyChangingEventHandler changing = (_, args) =>
        {
            if (offered || args.PropertyName != nameof(session.IsBusy)) return;
            offered = true; nested = session.SignInCommand.ExecuteAsync(null);
        };
        session.PropertyChanging += changing;
        Task? actual = null; Exception? failure = null;
        try
        {
            actual = session.RefreshAccountCommand.ExecuteAsync(null); await actual;
            Assert.NotNull(nested); Assert.True(nested.IsCompletedSuccessfully); Assert.False(session.IsBusy); Assert.Equal(2, http.AccountRequests);
        }
        catch (Exception error) { failure = error; }
        finally { await FinishBusyCase(failure, () => { }, () => session.PropertyChanging -= changing, (actual, null), (nested, null)); }
    }

    [AvaloniaTheory]
    [InlineData(false, false)] [InlineData(false, true)]
    [InlineData(true, false)] [InlineData(true, true)]
    public async Task StopOrDisposeDuringOpeningNeverEntersTheOriginalService(bool dispose, bool changed)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway(); using var session = await CreateAsync(auth, clock, http);
        var fired = false; Task? stop = null; var stopFailures = new PresentationCleanup();
        void Retire()
        {
            if (fired) return; fired = true;
            if (dispose) session.Dispose(); else stop = session.BeginStop(stopFailures);
        }
        PropertyChangingEventHandler changing = (_, args) => { if (!changed && args.PropertyName == nameof(session.IsBusy)) Retire(); };
        PropertyChangedEventHandler notification = (_, args) => { if (changed && args.PropertyName == nameof(session.IsBusy) && session.IsBusy) Retire(); };
        session.PropertyChanging += changing; session.PropertyChanged += notification;
        Task? actual = null; Exception? failure = null;
        try
        {
            actual = session.RefreshAccountCommand.ExecuteAsync(null); await actual;
            Assert.True(fired); Assert.False(session.IsBusy); Assert.Equal(1, http.AccountRequests); stopFailures.ThrowIfFailed();
            await session.SignInCommand.ExecuteAsync(null); Assert.Equal(1, http.AccountRequests);
        }
        catch (Exception error) { failure = error; }
        finally { await FinishBusyCase(failure, () => { }, () => { session.PropertyChanging -= changing; session.PropertyChanged -= notification; }, (actual, null), (stop, null)); }
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task UnequalPublicBusyAbaRetiresOnlyTheOriginalOpening(bool changed)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway(); using var session = await CreateAsync(auth, clock, http);
        var fired = false;
        void Replace()
        {
            if (fired) return; fired = true;
            session.IsBusy = !session.IsBusy; session.IsBusy = !session.IsBusy;
        }
        PropertyChangingEventHandler changing = (_, args) => { if (!changed && args.PropertyName == nameof(session.IsBusy)) Replace(); };
        PropertyChangedEventHandler notification = (_, args) => { if (changed && args.PropertyName == nameof(session.IsBusy)) Replace(); };
        session.PropertyChanging += changing; session.PropertyChanged += notification;
        Task? actual = null; Exception? failure = null;
        try
        {
            actual = session.RefreshAccountCommand.ExecuteAsync(null); await actual;
            Assert.True(fired); Assert.Equal(changed, session.IsBusy); Assert.Equal(1, http.AccountRequests);
            session.PropertyChanging -= changing; session.PropertyChanged -= notification;
            session.IsBusy = false; await session.RefreshAccountCommand.ExecuteAsync(null);
            Assert.False(session.IsBusy); Assert.Equal(2, http.AccountRequests);
        }
        catch (Exception error) { failure = error; }
        finally { await FinishBusyCase(failure, () => { }, () => { session.PropertyChanging -= changing; session.PropertyChanged -= notification; }, (actual, null)); }
    }

    [AvaloniaFact]
    public async Task ExistingHandledTransportFailureStillSettlesWithoutRethrowingItAsOpeningFailure()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway(); using var session = await CreateAsync(auth, clock, http);
        http.Route = (_, _) => throw new HttpRequestException("synthetic transport failure");
        try
        {
            await session.RefreshAccountCommand.ExecuteAsync(null);
            Assert.False(session.IsBusy); Assert.Equal(AppText.Get("ui.the.connected.service.is.unavailable.local.work.remains.available.try"), session.Message);
        }
        finally { http.Route = null; }
    }

    private static void ReleaseBusyResponse(TaskCompletionSource<HttpResponseMessage> completion, AccountDto account, bool entered)
    {
        if (!entered || completion.Task.IsCompleted) return;
        var actual = PresentationJson(account, PlatformJsonContext.Default.AccountDto);
        if (!completion.TrySetResult(actual)) actual.Dispose();
    }
    private static async Task FinishBusyCase(Exception? first, Action release, Action detach, params (Task? Actual, Exception? Observed)[] operations)
    {
        var cleanup = new PresentationCleanup(first);
        cleanup.Attempt(release); // Every held response is released before any original Task join.
        foreach (var operation in operations)
        {
            if (operation.Actual is not { } actual) continue;
            try { await actual; }
            catch (Exception error)
            {
                if (!ReferenceEquals(error, operation.Observed) && !ReferenceEquals(error, first))
                    cleanup.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw());
            }
        }
        cleanup.Attempt(detach); cleanup.ThrowIfFailed();
    }
    private sealed class BusyStartupAuthorization : ICloudAuthorizationService
    {
        public int RestoreCalls { get; private set; }
        public Task<CloudSessionTokens?> RestoreAsync(CloudConnectionOptions options, CancellationToken ct = default)
        { RestoreCalls++; return Task.FromResult<CloudSessionTokens?>(null); }
        public Task<CloudSessionTokens> SignInAsync(CloudConnectionOptions options, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<CloudSessionTokens> RefreshAsync(CloudConnectionOptions options, CloudSessionTokens tokens, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SignOutAsync(CloudConnectionOptions options, CloudSessionTokens? tokens, CancellationToken ct = default) => Task.CompletedTask;
    }
}
