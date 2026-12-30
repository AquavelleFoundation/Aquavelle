// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Services;
using Aquavelle.Presentation.Preferences;
using Innvt.Framework.Core.Lifetime;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Platform.Contracts.Media;
using Aquavelle.UI.Features.Assistant;
using Aquavelle.UI.Features.Community;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Content;
using Aquavelle.UI.Features.Discovery;
using Aquavelle.UI.Features.Profile;
using Aquavelle.UI.Features.Workspace;
using Aquavelle.UI.Features.Projects;
using Aquavelle.UI.Localization;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Shell;

/// <summary>Explicit feature composition. Local storage and cloud authority have independent lifetimes.</summary>
public sealed class PlatformWorkspace : IDisposable
{
    public AppLocaleService Locale { get; }
    public CloudSessionViewModel Session { get; }
    public LocalWorkspaceViewModel Local { get; }
    public CloudProjectsViewModel Projects { get; }
    public WorkspaceRecoveryViewModel Recovery { get; }
    public LanguageViewModel Language { get; }
    public DocumentsViewModel Stream { get; }
    public DocumentsViewModel Bloom { get; }
    public DocumentsViewModel Atlas { get; }
    public CommunityViewModel Grove { get; }
    public DiscoveryViewModel Market { get; }
    public DiscoveryViewModel Haven { get; }
    public PeopleViewModel People { get; }
    public ConnectedAssistantViewModel Ask { get; }
    public ActionReviewViewModel Review { get; }
    public ModerationViewModel Moderation { get; }
    public WeatherViewModel Weather { get; }
    public WorkspaceOwnerConsentViewModel LocalSessionConsent { get; }
    public IMediaPlayback Playback { get; }
    private readonly DraftPersistenceCoordinator _drafts;
    private readonly ConnectedFeatureViewModel[] _features;
    private bool _disposed;
    private bool _stopping;
    private bool _playbackPending;
    private bool _playbackRunning;
    private Task _playbackTask = Task.CompletedTask;
    private Task _playbackObserver = Task.CompletedTask;
    private Task _playbackIntents = Task.CompletedTask;
    private readonly OperationAdmission _playbackCloses = new(1);
    private sealed class PlaybackCloseScope { internal bool Active = true; }
    private readonly AsyncLocal<PlaybackCloseScope?> _insidePlaybackClose = new();
    private Exception? _operationFailure;
    private Action<Exception>? _operationDiagnostic;
    private IEnumerable<ConnectedFeatureViewModel> AllFeatures => _features.Concat([Grove.People, People.Picker, Moderation.Ingestion]);
    private void RecordOperationFailure(Exception error)
    { _operationFailure ??= error; _operationDiagnostic?.Invoke(error); }
    internal void SetOperationDiagnostic(Action<Exception> diagnostic)
    {
        _operationDiagnostic = diagnostic;
        foreach (var feature in AllFeatures) feature.OperationDiagnostic = diagnostic;
        Session.OperationDiagnostic = Local.OperationDiagnostic = Recovery.OperationDiagnostic = Language.OperationDiagnostic = diagnostic;
        _drafts.OperationDiagnostic = diagnostic;
    }
    internal void ThrowOperationFailure()
    {
        var error = _operationFailure ?? Session.OperationFailure ?? Local.OperationFailure ?? Recovery.OperationFailure
            ?? Language.OperationFailure ?? _drafts.OperationFailure ?? Ask.CancelFailure
            ?? AllFeatures.Select(feature => feature.OperationFailure).FirstOrDefault(failure => failure is not null);
        if (error is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }
    internal void SealInteractiveAdmission()
    {
        _stopping = true;
        _playbackCloses.CloseAdmission();
        _drafts.SealAutomaticAdmission();
        Session.SealInteractiveAdmission();
        Market.CloseMarketMemoryInput();
        Projects.SealFormInput();
        Stream.CloseContentInput(); Bloom.CloseContentInput(); Atlas.CloseContentInput();
        Haven.CloseHavenMemoryInput();
        People.SealProfileMemoryInput();
        Grove.CloseCommunityMemoryInput();
        Ask.CloseAssistantInput();
        foreach (var feature in AllFeatures) feature.SealInteractiveAdmission();
        Local.SealInteractiveAdmission(); Recovery.SealInteractiveAdmission(); Language.SealInteractiveAdmission();
    }
    internal Task BeginStop(PresentationCleanup failures)
    {
        SealInteractiveAdmission();
        if (LocalSessionConsent.IsConsentActive || LocalSessionConsent.HasActiveNativeHost)
            LocalSessionConsent.RevokeAccessCommand.Execute(null);
        var tasks = new List<Task> { _playbackCloses.CloseAdmission(), _playbackTask, _playbackObserver, _drafts.CloseAutomatic(), Session.BeginStop(failures), LocalSessionConsent.DrainNativeHostAsync() };
        foreach (var feature in AllFeatures) tasks.Add(feature.BeginStop(failures));
        tasks.Add(Local.BeginStop(failures)); tasks.Add(Recovery.BeginStop(failures)); tasks.Add(Language.BeginStop(failures));
        return Task.WhenAll(tasks);
    }
    internal async Task FinishShutdownAsync()
    {
        // Parent feature/session work and its mandatory journal/purge children are already terminal.
        ThrowOperationFailure();
        await Session.CloseTokenAdmission();
        ThrowOperationFailure();
        // Capture only the resulting ready partition: sign-out never resaves a purged actor's text.
        if (!Session.IsDisposed)
            await Session.PreserveStoppedConnectionDrafts(() => _drafts.PreserveForShutdownAsync(CancellationToken.None));
        await _drafts.CloseExplicit();
        ThrowOperationFailure();
        await CloseOriginalPlaybackAsync(); // Borrowed player; provider owns the eventual DisposeAsync.
    }

    public PlatformWorkspace(AppLocaleService locale, CloudSessionViewModel session, ILocalWorkspaceService local,
        IWorkspaceArchiveService archive, IWorkspaceArchiveFiles archiveFiles, ILocalAttachmentFiles files,
        IMediaPlayback playback, ConnectedDraftStore draftStore, IVisualEnvironment? visualEnvironment = null,
        ILocalProjectWatchTransport? localWatch = null, LocalStorageIdentity? storageIdentity = null,
        IProjectSnapshotLocalImporter? snapshotImporter = null)
    {
        Locale = locale; Session = session; Playback = playback; Review = new(session); Moderation = new(session, playback) { Review = Review }; Weather = new(session);
        Projects = new(session, locale, files, archiveFiles);
        Local = new(local, files, localWatch); Recovery = new(archive, archiveFiles, files, snapshotImporter); Language = new(locale, files);
        Stream = new(session, Review, locale, files, playback, ["news", "research"]);
        Bloom = new(session, Review, locale, files, playback, ["showcase"]) { Projects = Projects };
        Atlas = new(session, Review, locale, files, playback, ["knowledge"]);
        Stream.PlaybackCloseBarrier = Bloom.PlaybackCloseBarrier = Atlas.PlaybackCloseBarrier = Moderation.PlaybackCloseBarrier = () => _playbackTask;
        Stream.PlaybackSelectionChanged = Bloom.PlaybackSelectionChanged = Atlas.PlaybackSelectionChanged = Moderation.PlaybackSelectionChanged = () => { _ = StopPlaybackAsync(); };
        // Native DI supplies the same actual cached environment used by Appearance; null grants no foreground.
        Grove = new(session, Review, locale, visualEnvironment) { ProjectPlayback = playback, ProjectPlaybackCloseBarrier = () => _playbackTask,
            ProjectPlaybackSelectionChanged = () => { _ = StopPlaybackAsync(); } }; Market = new(session, Review, locale, true, files); Haven = new(session, Review, locale, false);
        People = new(session, files);
        LocalSessionConsent = new(session, visualEnvironment: visualEnvironment, storageIdentity: storageIdentity);
        Ask = new(session, Review, locale, files);
        Ask.AttachWorkspaceOwnerConsent(LocalSessionConsent);
        _features = [Stream, Bloom, Atlas, Grove, Market, Haven, People, Ask, Projects, Review, Moderation, Weather];
        session.ConnectionWorkQuiescing += QuiesceConnectionPlayback;
        session.ContextChanged += OnSessionContextChangedForConsent;
        session.RequireConnectionTransitionAdmission += RequireOutsidePlaybackClose;
        session.HasConnectedDrafts = () => _features.Any(feature => feature.HasDraft);
        _drafts = new(session, draftStore, new Dictionary<string, ConnectedFeatureViewModel>
        { ["stream"] = Stream, ["bloom"] = Bloom, ["atlas"] = Atlas, ["grove"] = Grove, ["market"] = Market, ["haven"] = Haven, ["ask"] = Ask, ["projects"] = Projects, ["review"] = Review, ["people"] = People });
    }
    private void RequireOutsidePlaybackClose()
    {
        // A player callback cannot await a transition that must join this same original Close.
        if (_insidePlaybackClose.Value is { Active: true })
            throw new InvalidOperationException(AppText.Get("ui.connection.wait.original.work"));
    }
    private async Task CloseOriginalPlaybackAsync()
    {
        var scope = new PlaybackCloseScope();
        var previous = _insidePlaybackClose.Value; _insidePlaybackClose.Value = scope;
        try
        {
            var original = Playback.CloseAsync();
            await original;
        }
        finally
        {
            // Descendants may retain this exact context: completion retires its active guard too.
            scope.Active = false;
            _insidePlaybackClose.Value = previous;
        }
    }
    private void OnSessionContextChangedForConsent(object? sender, EventArgs args)
    {
        if (_disposed || _stopping)
            return;

        if (!Session.IsSignedIn)
        {
            if (LocalSessionConsent.ConsentMode == Assistant.Core.WorkspaceOwnerMode.LocalDeviceSession)
            {
                LocalSessionConsent.RevokeForContextTransition("Connected session context cleared; active workspace consent revoked.");
            }
            else
            {
                LocalSessionConsent.EnsureConnectedTransitionDrained();
            }
        }
        else if (Session.IsChangingContext)
        {
            LocalSessionConsent.EnsureConnectedTransitionDrained();
        }
    }

    private void QuiesceConnectionPlayback(CloudSessionViewModel.ConnectionModeOperation operation)
    {
        LocalSessionConsent.RevokeForContextTransition("Connected session quiescing; active workspace consent revoked.");
        operation.RetainChild(this, LocalSessionConsent.DrainNativeHostAsync());
        operation.RetainChild(this, _playbackTask);
        operation.RetainChild(this, _playbackObserver);
        operation.RetainChild(this, _playbackIntents);
        try { operation.RetainChild(this, StopPlaybackAsync()); }
        finally
        {
            operation.RetainChild(this, _playbackTask);
            operation.RetainChild(this, _playbackObserver);
            operation.RetainChild(this, _playbackIntents);
        }
    }
    public Task StopPlaybackAsync()
    {
        if (_stopping || _disposed) return Task.CompletedTask;
        var mode = Session.CaptureCurrentPlaybackMode();
        Task Retain(Task actual) { mode?.RetainChild(this, actual); return actual; }
        // Invalidate synchronously, before Close can observe a player that has not opened yet.
        var intents = Task.WhenAll(Stream.StopPlaybackIntent(), Bloom.StopPlaybackIntent(), Atlas.StopPlaybackIntent(), Moderation.StopPlaybackIntent(), Grove.StopProjectPlaybackIntent());
        _playbackIntents = _playbackRunning ? Task.WhenAll(_playbackIntents, intents) : intents;
        Retain(_playbackIntents);
        _playbackPending = true;
        if (_playbackRunning) return Retain(_playbackTask);
        _playbackRunning = true;
        _playbackTask = ConnectedFeatureViewModel.StartOwned(_playbackCloses, ClosePendingAsync, RecordOperationFailure,
            () =>
            {
                _playbackRunning = false;
                var message = Aquavelle.UI.Localization.AppText.Get("ui.the.native.player.could.not.close.cleanly.close.its.window");
                RecordOperationFailure(new InvalidOperationException(message));
                if (!_disposed && !_stopping) Stream.Status = Bloom.Status = message;
            });
        Retain(_playbackTask);
        _playbackObserver = ObservePlaybackAsync(_playbackTask);
        return Retain(_playbackObserver);
    }
    private async Task ClosePendingAsync()
    {
        await Task.Yield(); // Publish the original close task before any player callback can start another intent.
        var failures = new PresentationCleanup();
        var closeFailed = false;
        try
        {
            while (_playbackPending)
            {
                _playbackPending = false;
                var intents = _playbackIntents; _playbackIntents = Task.CompletedTask;
                try { await intents; }
                catch (Exception error) { failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(intents.Exception ?? error).Throw()); }
                failures.Attempt(Grove.SharedProjectPreview.Clear);
                // Joining cancelled Open does not certify native retirement. Close remains explicit.
                if (closeFailed) continue; // Preserve the first failed close; do not automatically replay it.
                try { await CloseOriginalPlaybackAsync(); }
                catch (Exception error)
                {
                    closeFailed = true;
                    failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw());
                    failures.Attempt(() => { if (!_disposed && !_stopping) Stream.Status = Bloom.Status = Aquavelle.UI.Localization.AppText.Get("ui.the.native.player.could.not.close.cleanly.close.its.window"); });
                }
            }
        }
        finally { _playbackRunning = false; }
        failures.ThrowIfFailed();
    }
    private async Task ObservePlaybackAsync(Task actual)
    {
        try { await actual; }
        catch (Exception error) { RecordOperationFailure(error); }
    }
    public void Dispose()
    {
        if (_disposed) return; _disposed = true; _stopping = true; _playbackCloses.CloseAdmission();
        var cleanup = new PresentationCleanup();
        Session.ClosePresentationForDisposal(cleanup);
        cleanup.Attempt(() => Session.ConnectionWorkQuiescing -= QuiesceConnectionPlayback);
        cleanup.Attempt(() => Session.ContextChanged -= OnSessionContextChangedForConsent);
        cleanup.Attempt(() => Session.RequireConnectionTransitionAdmission -= RequireOutsidePlaybackClose);
        cleanup.Attempt(_drafts.Dispose);
        foreach (var feature in _features) cleanup.Attempt(feature.Dispose);
        cleanup.Attempt(Local.Dispose); cleanup.Attempt(Recovery.Dispose); cleanup.Attempt(LocalSessionConsent.Dispose); cleanup.Attempt(Session.Dispose);
        // Playback is borrowed. The root awaits its DI owner's DisposeAsync exactly once.
        cleanup.ThrowIfFailed();
    }
}
