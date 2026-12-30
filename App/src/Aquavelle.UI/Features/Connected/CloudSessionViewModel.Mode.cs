// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.DTOs;
using Aquavelle.Platform.Client;
using Aquavelle.UI.Recovery;
using CommunityToolkit.Mvvm.Input;
using Innvt.Framework.Avalonia.Presentation;
using System.Text.Json;

namespace Aquavelle.UI.Features.Connected;

public partial class CloudSessionViewModel
{
    private bool _connectionBlocked, _localOnly, _connectionModeLoaded;
    private object? _connectionModeInput;
    private readonly List<ConnectionModeOperation> _connectionModes = [];
    public bool AcceptsConnectedWork => !_connectionBlocked && !_disposed && !_stopping;
    public bool IsLocalOnly => _localOnly;
    public bool HasSavedGateway => _options is not null;
    public bool CanConnect => HasSavedGateway && _connectionBlocked;
    public bool CanDisconnect => Client is not null || !_localOnly;
    public bool CanSignIn => AcceptsConnectedWork && Client is not null && !IsSignedIn;
    public bool CanForgetSavedSignIn => HasSavedGateway && !IsSignedIn;
    public bool ConnectionNeedsAttention => _connectionBlocked && !_localOnly;
    internal ConnectionModeOperation? LastConnectionMode { get; private set; }
    internal IReadOnlyList<ConnectionModeOperation> ConnectionModes => _connectionModes.AsReadOnly();

    internal sealed class ConnectionModeChild(object receiver, Task actual, bool credentialBearing)
    {
        internal object Receiver { get; } = receiver;
        internal Task? Actual = actual;
        internal bool CredentialBearing = credentialBearing;
        internal bool Joined, Returned, ReferenceReleased;
    }
    // Original product action facts. A file commit, joined cancellation, cleared actor and disposed
    // transport are independent outcomes; none is inferred from ContextChanged or handled copy.
    internal sealed class ConnectionModeOperation(CloudSessionViewModel owner, bool localOnly, object identity)
    {
        internal bool RequestedLocalOnly { get; } = localOnly;
        internal object Identity { get; } = identity;
        internal object? Busy;
        internal Func<bool>? SourceCurrent;
        internal long EditorRevision = owner._connectionEditorRevision;
        internal ConnectionEditor Editor = owner.CaptureConnectionEditor();
        internal readonly PlatformClient? OriginalClient = owner.Client;
        internal readonly HttpClient? OriginalTransport = owner._http;
        internal readonly CloudConnectionOptions? OriginalOptions = owner._options;
        internal readonly object? OriginalAccount = owner._account, OriginalProfile = owner._currentProfile;
        internal long Generation = owner._sessionGeneration, Context = owner.ContextVersion, Publication = owner._authorityPublicationVersion;
        internal readonly Func<CancellationToken, Task>? OriginalPreserve = owner.PreserveDraftsAsync;
        internal Task? ProducerTask, InitialPreservationTask, FinalPreservationTask, SettingsWriteTask, AccountLoadTask;
        internal CloudFormSubmission<ConnectionRawForm>? OriginalConnectForm;
        internal CloudConnectionOptions? ReadySavedOptionsAcknowledgement;
        internal ConnectionPreparation? Preparation;
        internal bool BlockCommitted, WorkJoined, SettingsMoveEntered, SettingsMoveReturned, AdmissionRefused;
        private readonly HashSet<object> _unreceivedTasks = new(ReferenceEqualityComparer.Instance);
        internal int UnreceivedTaskCount => _unreceivedTasks.Count;
        internal void RecordUnreceivedTask(object entry, object receiver)
        {
            if (_unreceivedTasks.Add(entry)) RecordFailure(receiver,
                new InvalidOperationException(Aquavelle.UI.Localization.AppText.Get("ui.connection.wait.original.work")));
        }
        internal bool AccountClearEntered, AccountClearReturned, AccountClearCommitted;
        internal bool Detached, DisposeEntered, DisposeReturned, Complete;
        internal string? TemporaryPath;
        internal bool TemporaryCleanupEntered, TemporaryCleanupReturned;
        internal bool RequiresProcessExit => Detached && OriginalTransport is not null && DisposeEntered && !DisposeReturned
            || Preparation is { } preparation && HasUnconfirmedCleanup(preparation);
        private readonly List<ConnectionModeChild> _children = [];
        internal IReadOnlyList<ConnectionModeChild> Children => _children.AsReadOnly();
        private readonly List<(object Receiver, Exception Error)> _failures = [];
        internal IReadOnlyList<(object Receiver, Exception Error)> Failures => _failures.AsReadOnly();
        internal Exception? FirstFailure { get; private set; }
        internal object? FirstFailureReceiver { get; private set; }
        internal Exception? SettingsBindingFailure { get; private set; }
        internal object? SettingsBindingFailureReceiver { get; private set; }
        internal Exception? SettingsWriteFailure { get; private set; }
        internal object? SettingsWriteFailureReceiver { get; private set; }
        internal Exception? SettingsBindingReportingFailure { get; private set; }
        internal Exception? SettingsWriteReportingFailure { get; private set; }
        internal void RetainSettingsBindingFailure(object receiver, Exception error)
        {
            // Direct original E only; no collector/callback may bypass the received writer's join.
            SettingsBindingFailure = error; SettingsBindingFailureReceiver = receiver;
            FirstFailure ??= error; FirstFailureReceiver ??= receiver; Complete = false;
        }
        internal void RetainSettingsWriteFailure(object receiver, Exception error)
        {
            SettingsWriteFailure = error; SettingsWriteFailureReceiver = receiver;
            FirstFailure ??= error; FirstFailureReceiver ??= receiver; Complete = false;
        }
        internal void ReportJoinedSettingsWriteFailures()
        {
            // The same real writer has returned. Optional reports preserve E then F and each received G.
            if (SettingsBindingFailure is { } binding)
            {
                try { RecordFailure(SettingsBindingFailureReceiver!, binding); }
                catch (Exception reporting) { SettingsBindingReportingFailure = reporting; }
            }
            if (SettingsWriteFailure is { } write)
            {
                try { RecordFailure(SettingsWriteFailureReceiver!, write); }
                catch (Exception reporting) { SettingsWriteReportingFailure = reporting; }
            }
        }
        internal void RecordFailure(object receiver, Exception error)
        {
            FirstFailure ??= error; FirstFailureReceiver ??= receiver; // Before any allocating/borrowed report.
            OriginalConnectForm?.RecordFailure(error, receiver); // Raw frame FIRST before fallible mode diagnostics.
            Complete = false;
            if (!_failures.Any(item => ReferenceEquals(item.Error, error))) _failures.Add((receiver, error));
        }
        internal void RetainChild(object receiver, Task actual, bool credentialBearing = false)
        {
            var prior = _children.FirstOrDefault(child => ReferenceEquals(child.Actual, actual));
            if (prior is not null) { prior.CredentialBearing |= credentialBearing; return; }
            _children.Add(new(receiver, actual, credentialBearing));
            WorkJoined = false; // A later original callback can add genuine post-clear work.
        }
        internal void ReleaseCredentialTaskReferences()
        {
            foreach (var child in _children)
                if (child.CredentialBearing && child.Joined)
                { child.Actual = null; child.ReferenceReleased = true; }
        }
        internal void ThrowIfFailed()
        {
            if (FirstFailure is not { } first) return;
            // An incomplete diagnostic list cannot replace or omit the actual original FIRST.
            if (SettingsBindingReportingFailure is not null || SettingsWriteReportingFailure is not null
                || _failures.Count == 0 || !ReferenceEquals(_failures[0].Error, first))
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(first).Throw();
            if (_failures.Count > 1) throw new AggregateException(_failures.Select(item => item.Error));
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(first).Throw();
        }
    }
    private ConnectionModeOperation CaptureModeOperation(bool localOnly, BusyOperation? operation = null,
        bool requireUneditedConnection = true, Action<ConnectionModeOperation>? retain = null,
        CloudFormSubmission<ConnectionRawForm>? originalConnectForm = null)
    {
        var result = new ConnectionModeOperation(this, localOnly, new object()) { Busy = operation, OriginalConnectForm = originalConnectForm };
        if (originalConnectForm is not null) originalConnectForm.ConnectionMode = result; // Before list growth/publication can fail.
        result.SourceCurrent = () => OriginalModeActor(result);
        LastConnectionMode = result; _connectionModes.Add(result);
        retain?.Invoke(result); // App caller retains the exact original action before the publisher can throw/reenter.
        try
        {
            PublishOriginalPresentationInput(() => _connectionModeInput = result.Identity);
            if (requireUneditedConnection && HasConnectionDraft)
                throw new InvalidOperationException(Aquavelle.UI.Localization.AppText.Get("ui.connection.resolve.tuple"));
            return result;
        }
        catch (Exception error)
        {
            result.RecordFailure(this, error);
            try { if (ModePresentationCurrent(result)) PublishModeMessage(result, error.Message); }
            catch (Exception later) { result.RecordFailure(this, later); }
            throw;
        }
    }
    private bool ModeOwnerCurrent(ConnectionModeOperation mode) => !_disposed && !_stopping
        && ReferenceEquals(_connectionModeInput, mode.Identity)
        && (mode.Busy is not BusyOperation busy || OwnsBusy(busy))
        && mode.EditorRevision == _connectionEditorRevision && mode.Editor == CaptureConnectionEditor();
    private bool OriginalModeActor(ConnectionModeOperation mode) => ModeOwnerCurrent(mode)
        && ReferenceEquals(mode.OriginalClient, Client) && ReferenceEquals(mode.OriginalTransport, _http)
        && ReferenceEquals(mode.OriginalOptions, _options) && ReferenceEquals(mode.OriginalAccount, _account)
        && ReferenceEquals(mode.OriginalProfile, _currentProfile) && mode.Generation == _sessionGeneration
        && mode.Context == ContextVersion && mode.Publication == _authorityPublicationVersion;
    private static InvalidOperationException ModeChanged() => new(Aquavelle.UI.Localization.AppText.Get("ui.profile.creation.context.changed"));
    private void RequireMode(ConnectionModeOperation mode, Func<bool> current, CancellationToken ct)
    { ct.ThrowIfCancellationRequested(); if (!ModeOwnerCurrent(mode) || !current()) throw ModeChanged(); }

    internal void ShowLocalOnlyGuidance()
    {
        if (_disposed || _stopping || !_connectionBlocked) return;
        var input = _connectionModeInput;
        var revision = _connectionEditorRevision;
        var text = Aquavelle.UI.Localization.AppText.Get("ui.connection.local.only");
        _connectionFormFeedbackInput = new();
        OnPropertyChanging(nameof(Message));
        if (_disposed || _stopping || !_connectionBlocked || !ReferenceEquals(input, _connectionModeInput)
            || revision != _connectionEditorRevision) return;
#pragma warning disable MVVMTK0034
        _message = text;
#pragma warning restore MVVMTK0034
        OnPropertyChanged(nameof(Message));
    }
    // One actual interactive Disconnect owner, not a form quota or history policy.
    // Setup is active before a publisher can reenter and before its Task is received.
    internal sealed class DisconnectEntry
    {
        internal bool Active = true, FullProducerEntered, FullTaskReceived, SetupFinallyReached, FullFinallyReached;
        internal bool AdmissionRefused, RunRefused;
        internal ConnectionModeOperation? Mode;
        internal Task? CommandTask, FullTask, ProducerTask, BodyTask, DisconnectTask;
        internal Exception? CaptureFailure, SetupFailure, BindingFailure;
    }
    private DisconnectEntry? _activeDisconnect;
    internal DisconnectEntry? LastDisconnectEntry { get; private set; }

    [RelayCommand] private Task DisconnectAsync() => StartMode(localOnly: true);
    [RelayCommand] private Task ConnectAsync() => StartMode(localOnly: false);
    private Task StartMode(bool localOnly)
    {
        if (_disposed || _stopping) return Task.CompletedTask;
        if (!localOnly) return StartBoundedConnect(); // Same stable form pool; mandatory local cleanup keeps its own route.
        // Pure nonentry: do not publish a new Mode/input/message or return the active
        // original Task to a descendant which that same operation must await.
        if (_activeDisconnect is { Active: true } || IsBusy || _busyOperation is not null)
            return Task.CompletedTask;
        var entry = new DisconnectEntry();
        _activeDisconnect = entry; LastDisconnectEntry = entry;
        try
        {
            // Reserve the original admission before Capture's borrowed callbacks.
            // It owns this full Task even if stop arrives before its return is received.
            var command = ConnectedFeatureViewModel.StartOwned(_operations, () =>
            {
                entry.FullProducerEntered = true;
                var full = RunDisconnectEntryAsync(entry);
                entry.FullTask = full; entry.FullTaskReceived = true;
                return full;
            }, error =>
            {
                entry.BindingFailure = error;
                entry.Mode?.RecordFailure(this, error);
                RecordOperationFailure(error);
            }, () => entry.AdmissionRefused = true);
            entry.CommandTask = command; // May differ from FullTask on original binding failure.
            return command;
        }
        catch (Exception error) { entry.SetupFailure = error; throw; }
        finally
        {
            entry.SetupFinallyReached = true;
            ReleaseDisconnectEntry(entry);
        }
    }
    private async Task RunDisconnectEntryAsync(DisconnectEntry entry)
    {
        try
        {
            ConnectionModeOperation mode;
            try { mode = CaptureModeOperation(localOnly: true, requireUneditedConnection: false,
                retain: actual => entry.Mode = actual); }
            catch (Exception error)
            {
                // Capture already kept its raw FIRST and only current feedback.
                // No RunCore/body is reported when that original prefix refused.
                entry.CaptureFailure = error;
                return;
            }
            // A different action or stop may have entered during the actual Capture.
            // Keep that received prefix, but never start a second busy producer.
            if (_disposed || _stopping || IsBusy || _busyOperation is not null)
            { mode.AdmissionRefused = true; entry.RunRefused = true; return; }
            var producer = RunCoreAsync(ct =>
            {
                var body = DisconnectBodyAsync(entry, mode, ct);
                entry.BodyTask = body;
                return body;
            }, error => mode.RecordFailure(this, error), () => ModePresentationCurrent(mode),
                text => PublishModeMessage(mode, text));
            entry.ProducerTask = producer; mode.ProducerTask = producer;
            await producer; // Includes the original busy/CTS cleanup, not only its body.
        }
        finally
        {
            entry.FullFinallyReached = true;
            ReleaseDisconnectEntry(entry); // Settlement releases only this interactive guard, never unknown cleanup.
        }
    }
    private async Task DisconnectBodyAsync(DisconnectEntry entry, ConnectionModeOperation mode, CancellationToken ct)
    {
        mode.Busy = _busyOperation;
        RequireMode(mode, () => OriginalModeActor(mode), ct);
        RequireOutsideConnectionWork();
        RequireConnectionCleanupReleased();
        var actual = DisconnectConnectionAsync(mode, _options, ct, writePreference: true);
        entry.DisconnectTask = actual;
        await actual; // Preserve the actual child's once-only finally/disposal outcome.
    }
    private void ReleaseDisconnectEntry(DisconnectEntry entry)
    {
        if (!entry.SetupFinallyReached) return;
        var returnedFullFinally = entry.FullTaskReceived && entry.FullFinallyReached;
        var beforeTaskNonentry = entry.AdmissionRefused
            || !entry.FullProducerEntered && entry.SetupFailure is not null;
        if (!returnedFullFinally && !beforeTaskNonentry) return; // An entered/unreceived full return stays held.
        entry.Active = false;
        if (ReferenceEquals(_activeDisconnect, entry)) _activeDisconnect = null;
    }
    private bool ModePresentationCurrent(ConnectionModeOperation mode) => ModeOwnerCurrent(mode)
        && (mode.SourceCurrent?.Invoke() ?? false);
    private void PublishModeMessage(ConnectionModeOperation mode, string text)
    {
        if (!ModePresentationCurrent(mode)) return;
        if (Message == text) return;
        _connectionFormFeedbackInput = new();
        OnPropertyChanging(nameof(Message));
        if (!ModePresentationCurrent(mode)) return;
#pragma warning disable MVVMTK0034
        _message = text;
#pragma warning restore MVVMTK0034
        OnPropertyChanged(nameof(Message));
        if (!ModePresentationCurrent(mode)) throw ModeChanged();
    }
    private void PublishModeFlags(ConnectionModeOperation mode, bool blocked, bool localOnly, Func<bool> current)
    {
        RequireMode(mode, current, CancellationToken.None);
        PublishOriginalPresentationInput(() =>
        {
            RequireMode(mode, current, CancellationToken.None);
            _connectionBlocked = blocked; _localOnly = localOnly; _connectionModeLoaded = true;
            mode.BlockCommitted |= blocked;
            var notices = new PresentationCleanup();
            foreach (var name in new[] { nameof(IsLocalOnly), nameof(HasSavedGateway), nameof(CanConnect), nameof(CanDisconnect), nameof(ConnectionNeedsAttention), nameof(AcceptsConnectedWork), nameof(CanSignIn), nameof(CanForgetSavedSignIn) })
                notices.Attempt(() => { RequireMode(mode, current, CancellationToken.None); OnPropertyChanged(name); });
            notices.ThrowIfFailed();
        });
    }
    private async Task PreserveModeDraftsAsync(ConnectionModeOperation mode, Func<bool> current, CancellationToken ct, bool final)
    {
        RequireMode(mode, current, ct);
        if (mode.OriginalPreserve is not { } preserve) return;
        Task actual;
        var previous = _insideModePreservation.Value; _insideModePreservation.Value = true;
        try { actual = preserve(ct); }
        finally { _insideModePreservation.Value = previous; }
        if (final) mode.FinalPreservationTask = actual; else mode.InitialPreservationTask = actual;
        await actual;
        RequireMode(mode, current, ct);
    }
    private readonly AsyncLocal<bool> _insideModePreservation = new();
    private async Task QuiesceModeAsync(ConnectionModeOperation mode, Func<bool> current, CancellationToken ct, bool initialPreserved = false)
    {
        RequireOutsideConnectionWork();
        RequireMode(mode, current, ct);
        var hasDrafts = HasConnectedDrafts?.Invoke() == true;
        RequireMode(mode, current, ct);
        if (hasDrafts && (_account is null || _currentProfile is null))
            throw new InvalidOperationException(Aquavelle.UI.Localization.AppText.Get("ui.connection.unowned.draft"));
        if (!initialPreserved) await PreserveModeDraftsAsync(mode, current, ct, final: false);
        try { PublishModeFlags(mode, blocked: true, localOnly: false, current); }
        catch (Exception error) { mode.RecordFailure(this, error); }
        if (!mode.BlockCommitted) { mode.ThrowIfFailed(); throw ModeChanged(); }
        // A fallible presentation notice cannot skip the original cancellation/child cleanup join.
        if (!ModeOwnerCurrent(mode) || !current()) { mode.ThrowIfFailed(); throw ModeChanged(); }
        await QuiesceConnectionWorkAsync(mode, () => ModeOwnerCurrent(mode) && current());
        mode.ThrowIfFailed();
        RequireMode(mode, current, ct);
        await PreserveModeDraftsAsync(mode, current, ct, final: true);
    }
    private async Task WriteModePreferenceAsync(ConnectionModeOperation mode, CloudConnectionOptions options,
        Func<bool> current, CancellationToken ct)
    {
        RequireMode(mode, current, ct);
        Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);
        var temporary = settingsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        mode.TemporaryPath = temporary;
        try
        {
            var form = mode.OriginalConnectForm;
            if (form is not null)
                try { form.Session.BeginRequiredReturn(form.RequiredReturns!, 1); }
                catch (Exception error) { mode.RecordFailure(form.Session, error); throw; }
            var actual = File.WriteAllBytesAsync(temporary,
                JsonSerializer.SerializeToUtf8Bytes(options, CloudConnectionJsonContext.Default.CloudConnectionOptions), ct);
            mode.SettingsWriteTask = actual; // Actual returned writer before fallible form reporting.
            if (form is not null)
                try { form.Session.RetainRequiredTask(form.RequiredReturns!, 1, actual); }
                catch (Exception error) { mode.RetainSettingsBindingFailure(form.Session, error); }
            try { await actual; } // No fallible report can bypass this original writer join.
            catch (Exception error)
            {
                mode.RetainSettingsWriteFailure(this, error);
                mode.ReportJoinedSettingsWriteFailures();
                throw;
            }
            mode.ReportJoinedSettingsWriteFailures();
            RequireMode(mode, current, ct);
            mode.SettingsMoveEntered = true;
            File.Move(temporary, settingsPath, true); mode.SettingsMoveReturned = true;
        }
        catch (Exception error)
        {
            // The exact writer F already had its single fenced reporting attempt above.
            if (!ReferenceEquals(error, mode.SettingsWriteFailure)) mode.RecordFailure(this, error);
            throw;
        }
        finally
        {
            mode.TemporaryCleanupEntered = true;
            try { if (File.Exists(temporary)) File.Delete(temporary); mode.TemporaryCleanupReturned = true; }
            catch (Exception error) { mode.RecordFailure(this, error); }
        }
        mode.ThrowIfFailed();
    }
    private async Task DisconnectConnectionAsync(ConnectionModeOperation mode, CloudConnectionOptions? savedOptions,
        CancellationToken ct, bool writePreference)
    {
        mode.Busy ??= _busyOperation;
        bool Original() => OriginalModeActor(mode);
        try
        {
            await QuiesceModeAsync(mode, Original, ct);
            var saved = savedOptions is null ? null : savedOptions with { LocalOnly = true };
            if (writePreference && saved is not null) await WriteModePreferenceAsync(mode, saved, Original, ct);
            RequireMode(mode, Original, ct);
            // The token gate is separate from feature work; all originally admitted token Tasks were joined above.
            bool Cleared() => ModeOwnerCurrent(mode) && ReferenceEquals(mode.OriginalClient, Client)
                && ReferenceEquals(mode.OriginalTransport, _http) && ReferenceEquals(mode.OriginalOptions, _options)
                && mode.Generation + 1 == _sessionGeneration && mode.Context + 1 == ContextVersion
                && mode.Publication + 1 == _authorityPublicationVersion && _account is null && _tokens is null
                && _currentProfile is null && _profileChoice is null && _pendingProfile is null && !_isSwitchPending;
            mode.SourceCurrent = () => Original() || Cleared();
            await _refreshGate.WaitAsync(ct);
            try
            {
                RequireMode(mode, Original, ct);
                mode.AccountClearEntered = true;
                try { ClearAccount(); mode.AccountClearReturned = true; }
                catch (Exception error) { mode.RecordFailure(this, error); }
                if (!Cleared()) { mode.ThrowIfFailed(); throw ModeChanged(); }
                mode.AccountClearCommitted = true;
            }
            finally { _refreshGate.Release(); }
            await JoinRetainedConnectionWorkAsync(mode);
            RequireMode(mode, Cleared, ct);
            await _refreshGate.WaitAsync(ct);
            try
            {
                RequireMode(mode, Cleared, ct);
                PublishOriginalPresentationInput(() =>
                {
                    if (!Cleared()) throw ModeChanged();
                    Client = null; _http = null; _tokens = null; _options = saved;
                    _connectionBlocked = _localOnly = _connectionModeLoaded = true;
                    mode.Detached = true; // Actual complete backing detach precedes any notification/disposal callback.
                    mode.SourceCurrent = () => ModeOwnerCurrent(mode) && Client is null && _http is null
                        && ReferenceEquals(saved, _options) && _account is null && _currentProfile is null
                        && mode.Generation + 1 == _sessionGeneration && mode.Context + 1 == ContextVersion
                        && mode.Publication + 1 == _authorityPublicationVersion;
                });
            }
            finally { _refreshGate.Release(); }
            await DisposeDetachedModeTransportAsync(mode);
            bool DetachedCurrent() => ModeOwnerCurrent(mode) && mode.Detached && Client is null && _http is null
                && ReferenceEquals(saved, _options) && _account is null && _currentProfile is null
                && mode.Generation + 1 == _sessionGeneration && mode.Context + 1 == ContextVersion
                && mode.Publication + 1 == _authorityPublicationVersion;
            RequireMode(mode, DetachedCurrent, ct);
            var notices = new PresentationCleanup();
            foreach (var name in new[] { nameof(IsConfigured), nameof(IsLocalOnly), nameof(HasSavedGateway), nameof(CanConnect), nameof(CanDisconnect), nameof(ConnectionNeedsAttention), nameof(AcceptsConnectedWork), nameof(CanSignIn), nameof(CanForgetSavedSignIn) })
                notices.Attempt(() => { RequireMode(mode, DetachedCurrent, ct); OnPropertyChanged(name); });
            try { notices.ThrowIfFailed(); }
            catch (Exception error) { mode.RecordFailure(this, error); }
            mode.ThrowIfFailed();
            RequireMode(mode, DetachedCurrent, ct);
            PublishModeMessage(mode, Aquavelle.UI.Localization.AppText.Get(saved is null
                ? "ui.connection.local.only.no.gateway" : "ui.connection.local.only.saved"));
            await JoinRetainedConnectionWorkAsync(mode);
            RequireMode(mode, DetachedCurrent, ct);
            mode.Complete = true;
        }
        catch (Exception error) { mode.RecordFailure(this, error); throw; }
        finally
        {
            // The original before-publisher may throw after its complete detach backing commit.
            // That returned prefix still owns exactly one old-transport cleanup attempt.
            await DisposeDetachedModeTransportAsync(mode);
            mode.ReleaseCredentialTaskReferences();
            mode.ThrowIfFailed();
        }
    }
    private async Task DisposeDetachedModeTransportAsync(ConnectionModeOperation mode)
    {
        if (!mode.Detached || mode.DisposeEntered || mode.OriginalTransport is not { } transport) return;
        // A publisher can throw after detach or start a close from its committed ContextChanged prefix.
        // Join only those already retained actual children, even if that publisher retired currentness.
        try { await JoinRetainedConnectionWorkAsync(mode); }
        catch (Exception error) { mode.RecordFailure(this, error); }
        if (mode.WorkJoined) DisposeModeTransport(mode, transport);
        else mode.RecordFailure(this, new InvalidOperationException(Aquavelle.UI.Localization.AppText.Get("ui.connection.wait.original.work")));
    }
    private static void DisposeModeTransport(ConnectionModeOperation mode, HttpClient transport)
    {
        mode.DisposeEntered = true;
        try { transport.Dispose(); mode.DisposeReturned = true; }
        catch (Exception error) { mode.RecordFailure(transport, error); }
    }
    private async Task ConnectSavedConnectionAsync(ConnectionModeOperation mode, CancellationToken ct)
    {
        if (mode.OriginalOptions is null || !File.Exists(settingsPath))
            throw new InvalidOperationException(Aquavelle.UI.Localization.AppText.Get("ui.configure.a.gateway.first"));
        try
        {
            await QuiesceModeAsync(mode, () => OriginalModeActor(mode), ct);
            var initialization = InitializeConfiguredConnectionAsync(settingsPath, authorization,
                (BusyOperation)mode.Busy!, ct, deliberateConnect: true, mode);
            if (mode.OriginalConnectForm is { } form) form.DirectInitializationTask = initialization;
            var preparation = await initialization;
            if (preparation is null || !ReferenceEquals(preparation, mode.Preparation)) throw ModeChanged();
            bool Published() => ModeOwnerCurrent(mode) && preparation.Published
                && ReferenceEquals(_options, preparation.Options) && ReferenceEquals(Client, preparation.PreparedClient)
                && ReferenceEquals(_http, preparation.ReturnedTransport);
            RequireMode(mode, Published, ct);
            var publishedGeneration = _sessionGeneration; var publishedContext = ContextVersion;
            var publishedAuthority = _authorityPublicationVersion;
            mode.SourceCurrent = () => Published() && publishedGeneration == _sessionGeneration
                && publishedContext == ContextVersion && publishedAuthority == _authorityPublicationVersion;
            Func<bool>? accountCurrent = null;
            var priorRestore = _restoringDeliberateConnection.Value; _restoringDeliberateConnection.Value = true;
            try
            {
                if (_tokens is not null)
                {
                    var actual = LoadAccountAsync(ct, guard =>
                    {
                        accountCurrent = guard;
                        mode.SourceCurrent = () => Published() && guard();
                    });
                    mode.AccountLoadTask = actual; await actual;
                }
            }
            finally { _restoringDeliberateConnection.Value = priorRestore; }
            bool Ready() => Published() && IsContextReady && !IsChangingContext && (accountCurrent?.Invoke() ?? _tokens is null);
            RequireMode(mode, Ready, ct);
            mode.SourceCurrent = Ready;
            await WriteModePreferenceAsync(mode, preparation.Options, Ready, ct);
            await JoinRetainedConnectionWorkAsync(mode);
            RequireMode(mode, Ready, ct);
            PublishModeFlags(mode, blocked: false, localOnly: false, Ready);
            await JoinRetainedConnectionWorkAsync(mode);
            ResumeConnectionWork(mode, Ready);
            RequireMode(mode, Ready, ct);
            PublishModeMessage(mode, Aquavelle.UI.Localization.AppText.Get("ui.connection.connected.saved"));
            await JoinRetainedConnectionWorkAsync(mode);
            RequireMode(mode, Ready, ct);
            mode.ReadySavedOptionsAcknowledgement = preparation.Options; // Actual ready tuple + returned settings move, before method return.
            mode.Complete = true;
        }
        catch (Exception error)
        {
            // Original initialization retains its raw FIRST before once-only cleanup
            // can add a later compound error. Preserve that raw receiver/occurrence.
            if (mode.OriginalConnectForm is not null && mode.Preparation is { FirstFailure: { } first } preparation)
                mode.RecordFailure(preparation.FirstFailureReceiver ?? preparation, first);
            mode.RecordFailure(this, error); throw;
        }
        finally { mode.ReleaseCredentialTaskReferences(); }
    }
    private static CloudConnectionOptions ReadConnectionSettings(byte[] bytes)
    {
        using var document = JsonDocument.Parse(bytes);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException(Aquavelle.UI.Localization.AppText.Get("ui.the.gateway.configuration.is.invalid"));
        var modeSeen = false;
        foreach (var property in document.RootElement.EnumerateObject())
        {
            if (!property.Name.Equals("localOnly", StringComparison.OrdinalIgnoreCase)) continue;
            if (property.Name != "localOnly" || modeSeen || property.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw new InvalidDataException(Aquavelle.UI.Localization.AppText.Get("ui.the.gateway.configuration.is.invalid"));
            modeSeen = true;
        }
        return JsonSerializer.Deserialize(bytes, CloudConnectionJsonContext.Default.CloudConnectionOptions)
            ?? throw new InvalidDataException(Aquavelle.UI.Localization.AppText.Get("ui.the.gateway.configuration.is.invalid"));
    }
    private static bool HasUnconfirmedCleanup(ConnectionPreparation preparation) =>
        preparation.PreviousDisposeEntered && !preparation.PreviousDisposeReturned
        || preparation.CandidateCleanupEntered && !preparation.CandidateCleanupReturned;
    private void RequireConnectionCleanupReleased()
    {
        if (_connectionModes.Any(previous => previous.RequiresProcessExit)
            || LastConnectionPreparation is { } preparation && HasUnconfirmedCleanup(preparation))
            throw new InvalidOperationException(Aquavelle.UI.Localization.AppText.Get("ui.connection.cleanup.unconfirmed"));
    }
    private readonly AsyncLocal<bool> _restoringDeliberateConnection = new();
}
