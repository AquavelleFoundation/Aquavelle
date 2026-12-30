// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Reflection;
using Aquavelle.Platform.Contracts;
using Aquavelle.Platform.Contracts.Media;
using Aquavelle.Presentation.Preferences;
using Aquavelle.UI.Features.Content;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Profile;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Platform;
using Aquavelle.UI.Shell;
using Avalonia.Headless.XUnit;

namespace Aquavelle.UI.Tests.Features.Connected;

/// <summary>Real feature/session/shell dispatch with synthetic grant and player tasks; no native retirement claim.</summary>
public sealed partial class CloudSessionTests
{
    [AvaloniaTheory]
    [InlineData("module")]
    [InlineData("assistant")]
    [InlineData("context")]
    public async Task DelayedPlaybackGrantCannotReopenAfterTheOriginalShellOrContextLeaves(string departure)
    {
        var clock = new Clock(); var gateway = new Gateway();
        using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        var playback = new IntentPlayback();
        var (workspace, main) = CreatePlaybackShell(session, playback);
        using (main)
        {
            Assert.True(main.Navigate("bloom")); await workspace.StopPlaybackAsync();
            var media = SelectPlaybackMedia(workspace.Bloom);
            if (departure != "context") { workspace.Atlas.NewDocumentCommand.Execute(null); workspace.Atlas.Body = "Unrelated private editor"; }
            var started = PresentationSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            gateway.Route = (request, _) =>
            {
                if (!request.RequestUri!.AbsolutePath.EndsWith("/playback", StringComparison.Ordinal)) return null;
                Assert.Equal(HttpMethod.Post, request.Method); started.TrySetResult(); return response.Task;
            };
            var pending = workspace.Bloom.PlayCommand.ExecuteAsync(null);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var oldContext = session.ContextVersion;
            if (departure == "module") Assert.True(main.Navigate("atlas"));
            else if (departure == "assistant") { main.OpenAssistantCommand.Execute(null); Assert.True(main.IsAssistantOpen); }
            else
            {
                session.PreserveDraftsAsync = _ => Task.CompletedTask; session.RestoreDraftsAsync = _ => Task.CompletedTask;
                session.ProfileChoice = session.Profiles[1]; Assert.True(session.ContextVersion > oldContext);
            }
            var stopping = workspace.StopPlaybackAsync();
            Assert.False(stopping.IsCompleted); // A cancelled token has not returned the original transport task.
            response.SetResult(Response(media, PlatformJsonContext.Default.MediaDto));
            await pending; await stopping;
            Assert.Empty(playback.Requests);
            if (departure != "context") { Assert.True(workspace.Atlas.HasDraft); Assert.Equal("Unrelated private editor", workspace.Atlas.Body); }
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CurrentDocumentAndReviewerSiblingUseOnlyTheirAuthorizedCaptionSelection(bool reviewer)
    {
        var clock = new Clock(); var gateway = new Gateway();
        using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        var playback = new IntentPlayback(); var (workspace, main) = CreatePlaybackShell(session, playback);
        using (main)
        {
            await workspace.StopPlaybackAsync();
            var captionId = Guid.NewGuid();
            var approved = new CaptionDto("en", "human", "https://media.example/approved.vtt", null) { Id = Guid.NewGuid(), Status = "approved", SourceRevision = 3 };
            var pendingCaption = approved with { Id = captionId, Url = "https://media.example/pending.vtt", Status = "pending-review" };
            var media = SelectPlaybackMedia(workspace.Bloom) with { Revision = 3, Status = "ready", Captions = [approved, pendingCaption] };
            workspace.Bloom.Selected = workspace.Bloom.Selected! with { Media = [media] };
            var row = new ModerationRow(captionId, "captions", 1, "Original review", "", "pending-review", [], MediaId: media.Id, SourceRevision: media.Revision);
            workspace.Moderation.Selected = row;
            gateway.Route = (request, _) =>
            {
                if (!request.RequestUri!.AbsolutePath.EndsWith("/playback", StringComparison.Ordinal)) return null;
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal(reviewer ? $"/api/v1/content/moderation/captions/{row.Id:D}/playback" : $"/api/v1/content/media/{media.Id:D}/playback", request.RequestUri.AbsolutePath);
                return Task.FromResult(Response(media, PlatformJsonContext.Default.MediaDto));
            };
            await (reviewer ? workspace.Moderation.PreviewCaptionCommand.ExecuteAsync(null) : workspace.Bloom.PlayCommand.ExecuteAsync(null));
            var opened = Assert.Single(playback.Requests);
            Assert.Equal(media.Id, opened.MediaId); Assert.Equal(new Uri(media.Url!), opened.Source);
            Assert.Equal(reviewer ? new[] { approved, pendingCaption } : new[] { approved }, opened.Captions);
        }
    }

    [AvaloniaFact]
    public async Task ActualComposedModerationSelectionInvalidatesTheOriginalDelayedGrantBeforeClose()
    {
        var clock = new Clock(); var gateway = new Gateway();
        using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        var playback = new IntentPlayback(); var (workspace, main) = CreatePlaybackShell(session, playback);
        using (main)
        {
            await workspace.StopPlaybackAsync(); var closes = playback.CloseCalls;
            var row = new ModerationRow(Guid.NewGuid(), "captions", 1, "Old review", "", "pending-review", [], MediaId: Guid.NewGuid(), SourceRevision: 3);
            var replacement = row with { Id = Guid.NewGuid(), Title = "New review" };
            workspace.Moderation.Selected = row;
            var media = R1153CaptionGrant(row);
            var started = PresentationSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            gateway.Route = (request, _) => request.RequestUri!.AbsolutePath.EndsWith("/playback", StringComparison.Ordinal) ? Grant() : null;
            Task<HttpResponseMessage> Grant() { started.TrySetResult(); return response.Task; }
            var pending = workspace.Moderation.PreviewCaptionCommand.ExecuteAsync(null);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            workspace.Moderation.Selected = replacement;
            Assert.Equal(closes, playback.CloseCalls); // The composed Close waits for the actual old grant.
            response.SetResult(Response(media, PlatformJsonContext.Default.MediaDto));
            await pending; await workspace.StopPlaybackAsync();
            Assert.Empty(playback.Requests); Assert.Same(replacement, workspace.Moderation.Selected);
            Assert.True(playback.CloseCalls > closes);
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NavigationAndSelectionJoinTheOriginalOpenCleanupBeforeExplicitClose(bool changeSelection)
    {
        var clock = new Clock(); var gateway = new Gateway();
        using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        var playback = new IntentPlayback(); var (workspace, main) = CreatePlaybackShell(session, playback);
        using (main)
        {
            Assert.True(main.Navigate("bloom")); await workspace.StopPlaybackAsync(); var closes = playback.CloseCalls;
            var media = SelectPlaybackMedia(workspace.Bloom);
            gateway.Route = (request, _) => request.RequestUri!.AbsolutePath.EndsWith("/playback", StringComparison.Ordinal) ? Task.FromResult(Response(media, PlatformJsonContext.Default.MediaDto)) : null;
            var entered = PresentationSignal(); var cancelled = PresentationSignal(); var cleanup = PresentationSignal();
            playback.Open = async (_, ct) =>
            {
                using var registration = ct.Register(() => cancelled.TrySetResult()); entered.TrySetResult();
                await cleanup.Task; playback.Events.Add("open-cleanup-returned"); ct.ThrowIfCancellationRequested();
            };
            var pending = workspace.Bloom.PlayCommand.ExecuteAsync(null);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var originalOpen = playback.OriginalOpen;
            if (changeSelection) workspace.Bloom.Selected = workspace.Bloom.Selected! with { Id = Guid.NewGuid() };
            else Assert.True(main.Navigate("atlas"));
            var stopping = workspace.StopPlaybackAsync();
            await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.Same(originalOpen, playback.OriginalOpen); Assert.False(originalOpen.IsCompleted);
            Assert.False(stopping.IsCompleted); Assert.Equal(closes, playback.CloseCalls);
            cleanup.SetResult(); await pending; await stopping;
            Assert.True(originalOpen.IsCanceled); Assert.True(playback.CloseCalls > closes);
            Assert.True(playback.Events.IndexOf("open-cleanup-returned") < playback.Events.LastIndexOf("close"));
        }
    }

    [AvaloniaFact]
    public async Task ANewCurrentIntentWaitsForOldCloseAndIsNotClosedAfterItOpens()
    {
        var clock = new Clock(); var gateway = new Gateway();
        using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        var playback = new IntentPlayback(); var (workspace, main) = CreatePlaybackShell(session, playback);
        using (main)
        {
            Assert.True(main.Navigate("bloom")); await workspace.StopPlaybackAsync();
            var media = SelectPlaybackMedia(workspace.Bloom);
            gateway.Route = (request, _) => request.RequestUri!.AbsolutePath.EndsWith("/playback", StringComparison.Ordinal) ? Task.FromResult(Response(media, PlatformJsonContext.Default.MediaDto)) : null;
            await workspace.Bloom.PlayCommand.ExecuteAsync(null); Assert.Single(playback.Requests);
            var closeEntered = PresentationSignal(); var releaseClose = PresentationSignal();
            playback.Close = async () => { closeEntered.TrySetResult(); await releaseClose.Task; playback.Events.Add("old-close-returned"); };
            Assert.True(main.Navigate("atlas"));
            await closeEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.True(main.Navigate("bloom")); // Coalesced second stop remains part of the original close owner.
            var grantEntered = PresentationSignal();
            gateway.Route = (request, _) =>
            {
                if (!request.RequestUri!.AbsolutePath.EndsWith("/playback", StringComparison.Ordinal)) return null;
                grantEntered.TrySetResult(); return Task.FromResult(Response(media, PlatformJsonContext.Default.MediaDto));
            };
            var current = workspace.Bloom.PlayCommand.ExecuteAsync(null);
            await grantEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.False(current.IsCompleted); Assert.Single(playback.Requests);
            releaseClose.SetResult(); await current;
            var closesAfterOldCleanup = playback.CloseCalls;
            Assert.Equal(2, playback.Requests.Count);
            Assert.Equal("open", playback.Events[^1]);
            await Task.Yield(); Assert.Equal(closesAfterOldCleanup, playback.CloseCalls);
        }
    }

    [AvaloniaFact]
    public async Task RepeatedNavigationCancelsAnIntentWaitingOnTheSameCloseWithoutStrandingThatOwner()
    {
        var clock = new Clock(); var gateway = new Gateway();
        using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        var playback = new IntentPlayback(); var (workspace, main) = CreatePlaybackShell(session, playback);
        using (main)
        {
            Assert.True(main.Navigate("bloom")); await workspace.StopPlaybackAsync();
            var media = SelectPlaybackMedia(workspace.Bloom);
            var entered = PresentationSignal(); var release = PresentationSignal();
            playback.Close = async () => { entered.TrySetResult(); await release.Task; };
            Assert.True(main.Navigate("atlas")); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.True(main.Navigate("bloom"));
            var grant = PresentationSignal();
            gateway.Route = (request, _) =>
            {
                if (!request.RequestUri!.AbsolutePath.EndsWith("/playback", StringComparison.Ordinal)) return null;
                grant.TrySetResult(); return Task.FromResult(Response(media, PlatformJsonContext.Default.MediaDto));
            };
            var pending = workspace.Bloom.PlayCommand.ExecuteAsync(null);
            await grant.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.True(main.Navigate("atlas")); var stopping = workspace.StopPlaybackAsync();
            await pending.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.False(stopping.IsCompleted); Assert.Empty(playback.Requests);
            release.SetResult(); await stopping;
        }
    }

    [AvaloniaFact]
    public async Task SynchronousNativeOpenFailureRetainsItsOriginalIdentityBeforeExplicitCloseWithoutReplay()
    {
        var clock = new Clock(); var gateway = new Gateway();
        using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        var playback = new IntentPlayback(); var (workspace, main) = CreatePlaybackShell(session, playback);
        using (main)
        {
            await workspace.StopPlaybackAsync(); var closes = playback.CloseCalls;
            var media = SelectPlaybackMedia(workspace.Bloom);
            gateway.Route = (request, _) => request.RequestUri!.AbsolutePath.EndsWith("/playback", StringComparison.Ordinal)
                ? Task.FromResult(Response(media, PlatformJsonContext.Default.MediaDto)) : null;
            var original = new InvalidOperationException("Original synchronous native dispatch failed");
            playback.Open = (_, _) => { playback.Events.Add("synchronous-open-failed"); throw original; };
            var pending = workspace.Bloom.PlayCommand.ExecuteAsync(null);
            var observed = await Assert.ThrowsAsync<InvalidOperationException>(() => pending);
            Assert.Same(original, observed); Assert.Equal(closes, playback.CloseCalls);
            Assert.Single(playback.Requests);
            playback.Close = () =>
            {
                Assert.True(pending.IsFaulted);
                playback.Events.Add("close-after-original-failure");
                return Task.CompletedTask;
            };
            await workspace.StopPlaybackAsync();
            var retained = Assert.IsType<AggregateException>(PlaybackFailure(workspace));
            Assert.Same(original, Assert.Single(retained.Flatten().InnerExceptions));
            Assert.True(playback.Events.IndexOf("synchronous-open-failed") < playback.Events.LastIndexOf("close-after-original-failure"));
            Assert.Equal(closes + 1, playback.CloseCalls);
            Assert.Same(original, await Assert.ThrowsAsync<InvalidOperationException>(() => workspace.Bloom.PlayCommand.ExecuteAsync(null)));
            Assert.Single(playback.Requests); Assert.Equal(closes + 1, playback.CloseCalls);
        }
    }

    [AvaloniaFact]
    public async Task FirstNativeCleanupFailureIsRetainedAndTheFailedCloseCannotAdmitANewPlayer()
    {
        var clock = new Clock(); var gateway = new Gateway();
        using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        var playback = new IntentPlayback(); var (workspace, main) = CreatePlaybackShell(session, playback);
        using (main)
        {
            await workspace.StopPlaybackAsync();
            var media = SelectPlaybackMedia(workspace.Bloom);
            gateway.Route = (request, _) => request.RequestUri!.AbsolutePath.EndsWith("/playback", StringComparison.Ordinal) ? Task.FromResult(Response(media, PlatformJsonContext.Default.MediaDto)) : null;
            var failure = new InvalidOperationException("Original player close failed");
            playback.Close = () => Task.FromException(failure);
            await workspace.StopPlaybackAsync();
            Assert.Same(failure, PlaybackFailure(workspace));
            var closes = playback.CloseCalls;
            await workspace.Bloom.PlayCommand.ExecuteAsync(null);
            Assert.Empty(playback.Requests); Assert.Equal(closes, playback.CloseCalls); // No automatic close retry.
        }
    }

    [AvaloniaFact]
    public async Task AThrowingOriginalCancellationCallbackDoesNotSkipTheOtherComposedIntent()
    {
        var clock = new Clock(); var gateway = new Gateway();
        using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        var playback = new IntentPlayback(); var (workspace, main) = CreatePlaybackShell(session, playback);
        using (main)
        {
            await workspace.StopPlaybackAsync(); var closes = playback.CloseCalls;
            var firstMedia = SelectPlaybackMedia(workspace.Bloom); var secondMedia = SelectPlaybackMedia(workspace.Atlas);
            gateway.Route = (request, _) =>
            {
                if (!request.RequestUri!.AbsolutePath.EndsWith("/playback", StringComparison.Ordinal)) return null;
                return Task.FromResult(Response(request.RequestUri.AbsolutePath.Contains(firstMedia.Id.ToString("D"), StringComparison.Ordinal) ? firstMedia : secondMedia, PlatformJsonContext.Default.MediaDto));
            };
            var firstEntered = PresentationSignal(); var secondEntered = PresentationSignal();
            var secondCancelled = PresentationSignal(); var cleanup = PresentationSignal();
            var failure = new InvalidOperationException("Original cancellation callback failed");
            playback.Open = async (request, ct) =>
            {
                using var registration = ct.Register(() =>
                {
                    if (request.MediaId == firstMedia.Id) throw failure;
                    secondCancelled.TrySetResult();
                });
                (request.MediaId == firstMedia.Id ? firstEntered : secondEntered).TrySetResult();
                await cleanup.Task; ct.ThrowIfCancellationRequested();
            };
            var first = workspace.Bloom.PlayCommand.ExecuteAsync(null); var second = workspace.Atlas.PlayCommand.ExecuteAsync(null);
            await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            await secondEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var stopping = workspace.StopPlaybackAsync();
            await secondCancelled.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.False(stopping.IsCompleted); Assert.Equal(closes, playback.CloseCalls);
            cleanup.SetResult();
            await Assert.ThrowsAnyAsync<AggregateException>(() => first); await second; await stopping;
            var retained = Assert.IsType<AggregateException>(PlaybackFailure(workspace));
            Assert.Contains(failure, retained.Flatten().InnerExceptions); Assert.True(playback.CloseCalls > closes);
        }
    }

    [AvaloniaFact]
    public async Task SynchronousBusyObserverNavigationSeesThePublishedOriginalIntentBeforeGrantDispatch()
    {
        var clock = new Clock(); var gateway = new Gateway();
        using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        var playback = new IntentPlayback(); var (workspace, main) = CreatePlaybackShell(session, playback);
        using (main)
        {
            Assert.True(main.Navigate("bloom")); await workspace.StopPlaybackAsync();
            SelectPlaybackMedia(workspace.Bloom); var grants = 0;
            gateway.Route = (request, _) =>
            {
                if (request.RequestUri!.AbsolutePath.EndsWith("/playback", StringComparison.Ordinal)) grants++;
                return null;
            };
            workspace.Bloom.PropertyChanged += (_, change) =>
            {
                if (change.PropertyName == nameof(workspace.Bloom.IsBusy) && workspace.Bloom.IsBusy)
                    Assert.True(main.Navigate("atlas"));
            };
            await workspace.Bloom.PlayCommand.ExecuteAsync(null); await workspace.StopPlaybackAsync();
            Assert.Equal(0, grants); Assert.Empty(playback.Requests);
        }
    }

    [AvaloniaFact]
    public async Task QueuedExternalDispatchHonorsOriginalCancellationBeforeAnyOsLaunch()
    {
        var cancellation = new CancellationTokenSource();
        var queued = new ManualResetEventSlim();
        var player = new ExternalMediaPlayback();
        Task? actual = null; Task? originalOpen = null; Exception? first = null;
        try
        {
            var originalWorker = Task.Run(async () =>
            {
                var open = player.OpenAsync(new(Guid.NewGuid(), new Uri("https://media.example/video.mp4"), "video/mp4", TimeSpan.Zero, []), cancellation.Token);
                originalOpen = open; // Retain before Set, even if the worker cannot reach its await.
                queued.Set(); await open;
            }, TestContext.Current.CancellationToken);
            actual = originalWorker; // Retain before the first assertion/borrowed cancellation.
            // This headless UI thread holds the dispatch queue until the original worker has enqueued Open.
            Assert.True(queued.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => originalWorker);
            // A browser launch already entered is explicitly outside this pre-dispatch assertion.
        }
        catch (Exception error) { first = error; }
        finally
        {
            var cleanup = first is null
                ? new global::Innvt.Framework.Avalonia.Presentation.PresentationCleanup()
                : new global::Innvt.Framework.Avalonia.Presentation.PresentationCleanup(first);
            // Close dispatch admission BEFORE pumping or joining, including a failed/timed-out Wait.
            cleanup.Attempt(cancellation.Cancel);
            cleanup.Attempt(() => global::Avalonia.Threading.Dispatcher.UIThread.RunJobs());
            Exception? workerFailure = null;
            if (actual is { } worker)
                try { await worker; }
                catch (OperationCanceledException) when (worker.IsCanceled && cancellation.IsCancellationRequested) { }
                catch (Exception error)
                {
                    workerFailure = error;
                    cleanup.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw());
                }
            // Read AFTER the worker settled: it may have entered only after the Wait failed.
            if (originalOpen is { } opening && !ReferenceEquals(opening, actual))
                try { await opening; }
                catch (OperationCanceledException) when (opening.IsCanceled && cancellation.IsCancellationRequested) { }
                catch (Exception error)
                {
                    if (!ReferenceEquals(error, workerFailure))
                        cleanup.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw());
                }
            cleanup.Attempt(() => global::Avalonia.Threading.Dispatcher.UIThread.RunJobs());
            cleanup.Attempt(queued.Dispose); cleanup.Attempt(cancellation.Dispose);
            cleanup.ThrowIfFailed();
        }
    }

    private (PlatformWorkspace Workspace, MainViewModel Main) CreatePlaybackShell(CloudSessionViewModel session, IntentPlayback playback)
    {
        var suffix = Guid.NewGuid().ToString("N");
        var workspace = new PlatformWorkspace(new AppLocaleService(Path.Combine(_directory, suffix + "-locale.json")), session,
            new LifecycleLocal(), new LifecycleArchives(), new LifecycleArchiveFiles(), new NoFiles(), playback,
            new ConnectedDraftStore(new SecureStorage(), Path.Combine(_directory, suffix + "-drafts")));
        var profile = new ShellLifetimeProfile(new ShellLifetimeProfileServices(), new ShellLifetimeAccessibility());
        return (workspace, new MainViewModel(profile, new AppearanceViewModel(new ShellLifetimePreferences(), new ShellLifetimeEnvironment()), workspace));
    }
    private static MediaDto SelectPlaybackMedia(DocumentsViewModel documents)
    {
        var media = new MediaDto { Id = Guid.NewGuid(), ContentType = "video/mp4", Url = "https://media.example/video.mp4" };
        documents.Selected = new ContentDocumentDto { Id = Guid.NewGuid(), Kind = documents.Kinds[0], Media = [media] };
        return media;
    }
    private static Exception PlaybackFailure(PlatformWorkspace workspace)
    {
        var original = typeof(PlatformWorkspace).GetMethod("ThrowOperationFailure", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var wrapper = Assert.Throws<TargetInvocationException>(() => original.Invoke(workspace, null));
        return Assert.IsAssignableFrom<Exception>(wrapper.InnerException);
    }
    private sealed class IntentPlayback : IMediaPlayback
    {
        public MediaPlaybackAvailability Availability => new(true, null) { SupportsHls = false, SupportsSidecarCaptions = true };
        public List<MediaPlaybackRequest> Requests { get; } = [];
        public List<string> Events { get; } = [];
        public int CloseCalls { get; private set; }
        public Task OriginalOpen { get; private set; } = Task.CompletedTask;
        public Func<MediaPlaybackRequest, CancellationToken, Task>? Open { get; set; }
        public Func<Task>? Close { get; set; }
        public Task OpenAsync(MediaPlaybackRequest request, CancellationToken ct = default)
        { Requests.Add(request); Events.Add("open"); return OriginalOpen = Open?.Invoke(request, ct) ?? Task.CompletedTask; }
        public Task PauseAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task CloseAsync(CancellationToken ct = default) { CloseCalls++; Events.Add("close"); return Close?.Invoke() ?? Task.CompletedTask; }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
