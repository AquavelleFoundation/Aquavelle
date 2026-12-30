// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.DTOs;
using Aquavelle.Platform.Client;
using Aquavelle.Application.Interfaces;
using System.Text.Json;

namespace Aquavelle.UI.Features.Connected;

public partial class CloudSessionViewModel
{
    // One original factory result and its actual publication/cleanup facts, not a second session owner.
    internal sealed record ConnectionFailure(string Phase, object Receiver, Exception Error);
    internal sealed class ConnectionPreparation(CloudConnectionOptions options, HttpClient? oldTransport,
        PlatformClient? oldClient, Func<Uri, HttpClient> factory, Action<Exception, object>? recordFailure)
    {
        internal CloudConnectionOptions Options { get; } = options;
        internal HttpClient? OriginalTransport { get; } = oldTransport;
        internal PlatformClient? OriginalClient { get; } = oldClient;
        internal Func<Uri, HttpClient> OriginalFactory { get; } = factory;
        internal HttpClient? ReturnedTransport { get; set; }
        internal PlatformClient? PreparedClient { get; set; }
        internal bool FactoryEntered { get; set; }
        internal bool FactoryReturned { get; set; }
        internal bool Prepared { get; set; }
        internal bool SignOutEntered { get; set; }
        internal Task? SignOutTask { get; set; }
        internal bool SignOutReturned { get; set; }
        internal bool AccountClearEntered { get; set; }
        internal bool AccountClearReturned { get; set; }
        internal bool Published { get; set; }
        internal bool PreviousDisposeEntered { get; set; }
        internal bool PreviousDisposeReturned { get; set; }
        internal bool RestoreEntered { get; set; }
        internal Task<CloudSessionTokens?>? RestoreTask { get; set; }
        internal bool RestoreTaskReceived { get; set; }
        internal bool RestoreTaskJoined { get; set; }
        internal bool RestoreReturned { get; set; }
        internal bool? RestoreResultWasNull { get; set; }
        internal bool RestoreTaskReferenceReleased { get; set; }
        internal Func<CancellationToken, Task>? OriginalInitializationPreserve { get; set; }
        internal bool InitializationPreservationEntered { get; set; }
        internal Task? InitializationPreservationTask { get; set; }
        internal bool InitializationPreservationReturned { get; set; }
        internal Task? SettingsWriteTask { get; set; }
        internal bool SettingsMoveEntered { get; set; }
        internal bool SettingsMoveReturned { get; set; }
        internal bool CandidateCleanupEntered { get; set; }
        internal bool CandidateCleanupReturned { get; set; }
        private readonly List<ConnectionFailure> _failures = [];
        internal IReadOnlyList<ConnectionFailure> Failures => _failures.AsReadOnly();
        internal Exception? FirstFailure => _failures.FirstOrDefault()?.Error;
        internal object? FirstFailureReceiver => _failures.FirstOrDefault()?.Receiver;
        internal IReadOnlyList<Exception> LaterFailures => _failures.Skip(1).Select(x => x.Error).ToArray();
        internal void RecordFailure(string phase, Exception error, object receiver, bool propagation = false)
        {
            if (_failures.Any(x => ReferenceEquals(x.Error, error)
                && (propagation || x.Phase == phase && ReferenceEquals(x.Receiver, receiver)))) return;
            _failures.Add(new(phase, receiver, error)); // Original FIRST/receiver precedes fallible bookkeeping.
            try { recordFailure?.Invoke(error, receiver); }
            catch (Exception bookkeeping)
            {
                if (!_failures.Any(x => ReferenceEquals(x.Error, bookkeeping)))
                    _failures.Add(new("failure-recorder", recordFailure!, bookkeeping));
            }
        }
        internal void ThrowIfFailed()
        {
            if (FirstFailure is not { } first) return;
            if (_failures.Count != 1) throw new AggregateException(_failures.Select(x => x.Error));
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(first).Throw();
        }
    }
    internal ConnectionPreparation? LastConnectionPreparation { get; private set; }
    private ConnectionPreparation CaptureConnectionPreparation(CloudConnectionOptions options, Func<Uri, HttpClient> originalFactory,
        Action<Exception, object>? recordFailure)
    {
        var preparation = new ConnectionPreparation(options, _http, Client, originalFactory, recordFailure);
        LastConnectionPreparation = preparation;
        return preparation;
    }
    private void PrepareConnection(ConnectionPreparation preparation, Func<bool> current, CancellationToken ct)
    {
        RequireConnectionCurrent(current, ct);
        var gateway = new Uri(preparation.Options.Gateway);
        try
        {
            preparation.FactoryEntered = true;
            preparation.ReturnedTransport = preparation.OriginalFactory(gateway); // Retain before getters or validation.
            preparation.FactoryReturned = true;
            if (preparation.ReturnedTransport is null || ReferenceEquals(preparation.ReturnedTransport, preparation.OriginalTransport))
                throw new InvalidOperationException("The transport factory must return a new owned connection.");
        }
        catch (Exception error) { preparation.RecordFailure("transport-factory", error, preparation.OriginalFactory); throw; }
        RequireConnectionCurrent(current, ct);
        var candidate = preparation.ReturnedTransport!; // The factory guard above retained a distinct non-null object.
        try
        {
            if (candidate.BaseAddress != gateway)
                throw new InvalidOperationException(Aquavelle.UI.Localization.AppText.Get("ui.the.transport.must.use.the.configured.gateway"));
            preparation.PreparedClient = CreateConnectionClient(preparation.Options, candidate);
        }
        catch (Exception error) { preparation.RecordFailure("candidate-validation", error, candidate); throw; }
        RequireConnectionCurrent(current, ct);
        preparation.Prepared = true;
    }
    private PlatformClient CreateConnectionClient(CloudConnectionOptions originalOptions, HttpClient originalTransport)
    {
        PlatformClient? originalClient = null;
        bool OwnsConnection() => !_disposed && !_stopping && ReferenceEquals(originalOptions, _options)
            && ReferenceEquals(originalTransport, _http) && ReferenceEquals(originalClient, Client);
        void RequirePublishedConnection(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (!OwnsConnection()) throw new OperationCanceledException(Aquavelle.UI.Localization.AppText.Get("ui.the.cloud.session.or.acting.profile.changed"), ct);
        }
        async Task<string?> OriginalToken(CancellationToken ct)
        {
            RequirePublishedConnection(ct);
            var token = await GetAccessTokenAsync(ct);
            RequirePublishedConnection(ct);
            return token;
        }
        Guid? OriginalProfile()
        {
            RequirePublishedConnection(CancellationToken.None);
            return CurrentProfile?.Id;
        }
        originalClient = new PlatformClient(originalTransport, OriginalToken, OriginalProfile);
        return originalClient;
    }
    private static void RequireConnectionCurrent(Func<bool> current, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!current()) throw new InvalidOperationException(Aquavelle.UI.Localization.AppText.Get("ui.profile.creation.context.changed"));
    }
    private void PublishPreparedConnection(ConnectionPreparation preparation, Func<bool> current, CancellationToken ct, CloudSessionTokens? restoredTokens = null, ConnectionModeOperation? mode = null)
    {
        RequireConnectionCurrent(current, ct);
        if (!preparation.Prepared || preparation.PreparedClient is null || preparation.ReturnedTransport is null)
            throw new InvalidOperationException("The new connection has not been prepared.");
        var generation = _sessionGeneration; var context = ContextVersion; var publication = _authorityPublicationVersion;
        var account = _account; var profile = _currentProfile;
        // Publish the complete new backing tuple before disposal or notification can call borrowed code.
        _options = preparation.Options; _http = preparation.ReturnedTransport; Client = preparation.PreparedClient; _tokens = restoredTokens;
        preparation.Published = true;
        bool StillPublished() => (mode is null || ModeOwnerCurrent(mode)) && !_disposed && !_stopping && ReferenceEquals(_options, preparation.Options)
            && ReferenceEquals(_http, preparation.ReturnedTransport) && ReferenceEquals(Client, preparation.PreparedClient)
            && generation == _sessionGeneration && context == ContextVersion && publication == _authorityPublicationVersion
            && ReferenceEquals(account, _account) && ReferenceEquals(profile, _currentProfile) && ReferenceEquals(restoredTokens, _tokens);
        if (mode is not null) mode.SourceCurrent = () => ModeOwnerCurrent(mode) && StillPublished();
        if (preparation.OriginalTransport is { } previous)
        {
            preparation.PreviousDisposeEntered = true;
            try { previous.Dispose(); preparation.PreviousDisposeReturned = true; }
            catch (Exception error) { preparation.RecordFailure("previous-transport-disposal", error, previous); throw; }
        }
        RequireConnectionCurrent(StillPublished, ct);
        foreach (var name in new[] { nameof(IsConfigured), nameof(HasSavedGateway), nameof(CanConnect),
            nameof(CanDisconnect), nameof(CanSignIn), nameof(CanForgetSavedSignIn) })
        {
            RequireConnectionCurrent(StillPublished, ct);
            OnPropertyChanged(name);
        }
        RequireConnectionCurrent(StillPublished, ct);
    }
    private static void CleanupUnpublishedConnection(ConnectionPreparation preparation)
    {
        if (preparation.Published || preparation.CandidateCleanupEntered || preparation.ReturnedTransport is not { } candidate
            || ReferenceEquals(candidate, preparation.OriginalTransport)) return;
        preparation.CandidateCleanupEntered = true; // Never replay an entered disposal after failure/reentry.
        try { candidate.Dispose(); preparation.CandidateCleanupReturned = true; }
        catch (Exception error) { preparation.RecordFailure("unpublished-candidate-disposal", error, candidate); }
    }
    private async Task<ConnectionPreparation?> InitializeConfiguredConnectionAsync(string originalSettingsPath, ICloudAuthorizationService originalAuthorization,
        BusyOperation operation, CancellationToken ct, bool deliberateConnect = false, ConnectionModeOperation? mode = null,
        Action<ConnectionModeOperation>? retainMode = null)
    {
        var oldOptions = _options; var oldTransport = _http; var oldClient = Client; var oldTokens = _tokens;
        var oldAccount = _account; var oldProfile = _currentProfile; var oldChoice = _profileChoice;
        var oldPending = _pendingProfile; var oldSwitch = _isSwitchPending;
        var oldReady = _isContextReady; var oldTransition = _isChangingContext;
        var generation = _sessionGeneration; var context = ContextVersion; var publication = _authorityPublicationVersion;
        var originalPreserve = PreserveDraftsAsync;
        bool Current() => CanEnterBusyBody(operation) && (mode is null || ModeOwnerCurrent(mode)) && ReferenceEquals(oldOptions, _options)
            && ReferenceEquals(oldTransport, _http) && ReferenceEquals(oldClient, Client) && ReferenceEquals(oldTokens, _tokens)
            && ReferenceEquals(oldAccount, _account) && ReferenceEquals(oldProfile, _currentProfile)
            && ReferenceEquals(oldChoice, _profileChoice) && ReferenceEquals(oldPending, _pendingProfile) && oldSwitch == _isSwitchPending
            && oldReady == _isContextReady && oldTransition == _isChangingContext
            && generation == _sessionGeneration && context == ContextVersion && publication == _authorityPublicationVersion;
        ConnectionPreparation? preparation = null;
        Task<CloudSessionTokens?>? actualRestore = null;
        CloudSessionTokens? restored = null;
        var gateHeld = false;
        var implicitSwitchMode = false;
        Exception? unpreparedFailure = null;
        try
        {
            RequireConnectionCleanupReleased();
            await _refreshGate.WaitAsync(ct); gateHeld = true;
            RequireConnectionCurrent(Current, ct);
            if (new FileInfo(originalSettingsPath).Length > 8192)
                throw new InvalidDataException(Aquavelle.UI.Localization.AppText.Get("ui.the.gateway.configuration.is.too.large"));
            var bytes = await File.ReadAllBytesAsync(originalSettingsPath, ct);
            RequireConnectionCurrent(Current, ct);
            var options = ReadConnectionSettings(bytes);
            if (mode is not null)
            {
                if (mode.OriginalOptions is not { } original || options with { LocalOnly = original.LocalOnly } != original)
                    throw new InvalidOperationException(Aquavelle.UI.Localization.AppText.Get("ui.connection.resolve.tuple"));
                // Explicit resume uses the saved tuple without overwriting even equivalent original raw editor bytes.
            }
            else { Gateway = options.Gateway; Issuer = options.Issuer; ClientId = options.ClientId; RedirectUri = options.RedirectUri; }
            RequireConnectionCurrent(Current, ct);
            ValidateConfiguration(options);
            if (options.LocalOnly && !deliberateConnect)
            {
                gateHeld = false; _refreshGate.Release();
                _savedConnectionEditor = new(options.Gateway, options.Issuer, options.ClientId, options.RedirectUri);
                OnPropertyChanged(nameof(HasConnectionDraft));
                RequireConnectionCurrent(Current, ct);
                mode ??= CaptureModeOperation(localOnly: true, operation, requireUneditedConnection: false, retain: retainMode);
                await DisconnectConnectionAsync(mode, options, ct, writePreference: false);
                return null;
            }
            if (deliberateConnect) options = options with { LocalOnly = false };
            preparation = CaptureConnectionPreparation(options);
            if (mode is not null) mode.Preparation = preparation;
            preparation.OriginalInitializationPreserve = originalPreserve;
            PrepareConnection(preparation, Current, ct);
            try
            {
                preparation.RestoreEntered = true;
                actualRestore = originalAuthorization.RestoreAsync(options, ct);
                preparation.RestoreTask = actualRestore; preparation.RestoreTaskReceived = actualRestore is not null;
                if (actualRestore is null) throw new InvalidOperationException("The original restoration did not return a task.");
                try { restored = await actualRestore; preparation.RestoreReturned = true; preparation.RestoreResultWasNull = restored is null; }
                finally { preparation.RestoreTaskJoined = actualRestore.IsCompleted; }
            }
            catch (Exception error) { preparation.RecordFailure("original-restore", error, originalAuthorization); throw; }
            RequireConnectionCurrent(Current, ct);
            // Old A is still coherent. Borrowed draft preservation must not run under the token gate.
            gateHeld = false; _refreshGate.Release();
            if ((oldClient is not null || oldAccount is not null) && originalPreserve is not null)
            {
                RequireConnectionCurrent(Current, ct);
                try
                {
                    preparation.InitializationPreservationEntered = true;
                    var actual = originalPreserve(ct); preparation.InitializationPreservationTask = actual;
                    await actual; preparation.InitializationPreservationReturned = true;
                }
                catch (Exception error) { preparation.RecordFailure("initialization-draft-preservation", error, originalPreserve); throw; }
            }
            RequireConnectionCurrent(Current, ct);
            // A later ordinary Initialize also owns real old-connection work. ContextChanged alone is not a drain.
            if (mode is null && oldTransport is not null)
            {
                implicitSwitchMode = true;
                mode = CaptureModeOperation(localOnly: false, operation, requireUneditedConnection: false, retain: retainMode);
                mode.Preparation = preparation;
                mode.InitialPreservationTask = preparation.InitializationPreservationTask;
                await QuiesceModeAsync(mode, Current, ct, initialPreserved: true);
            }
            RequireConnectionCurrent(Current, ct);
            await _refreshGate.WaitAsync(ct); gateHeld = true;
            RequireConnectionCurrent(Current, ct);
            var retired = oldTokens is not null || oldAccount is not null || oldProfile is not null || oldChoice is not null
                || oldPending is not null || oldSwitch || !oldReady || oldTransition;
            bool ClearedCurrent() => CanEnterBusyBody(operation) && (mode is null || ModeOwnerCurrent(mode)) && ReferenceEquals(oldOptions, _options)
                && ReferenceEquals(oldTransport, _http) && ReferenceEquals(oldClient, Client)
                && _tokens is null && _account is null && _currentProfile is null && _profileChoice is null && _pendingProfile is null && !_isSwitchPending
                && generation + (retired ? 1 : 0) == _sessionGeneration
                && context + (retired ? 1 : 0) == ContextVersion && publication + (retired ? 1 : 0) == _authorityPublicationVersion;
            if (mode is not null) mode.SourceCurrent = () => Current() || ClearedCurrent();
            if (retired)
            {
                preparation.AccountClearEntered = true;
                try { ClearAccount(); preparation.AccountClearReturned = true; }
                catch (Exception error)
                {
                    preparation.RecordFailure("original-clear", error, this);
                    if (mode is null) throw;
                    mode.RecordFailure(this, error);
                }
            }
            gateHeld = false; _refreshGate.Release();
            if (mode is not null) await JoinRetainedConnectionWorkAsync(mode);
            RequireConnectionCurrent(ClearedCurrent, ct);
            await _refreshGate.WaitAsync(ct); gateHeld = true;
            RequireConnectionCurrent(ClearedCurrent, ct);
            PublishPreparedConnection(preparation, ClearedCurrent, ct, restored, mode);
            _savedConnectionEditor = mode?.Editor ?? new(options.Gateway, options.Issuer, options.ClientId, options.RedirectUri);
            OnPropertyChanged(nameof(HasConnectionDraft));
            bool PublishedCurrent() => CanEnterBusyBody(operation) && (mode is null || ModeOwnerCurrent(mode)) && ReferenceEquals(options, _options)
                && ReferenceEquals(preparation.ReturnedTransport, _http) && ReferenceEquals(preparation.PreparedClient, Client)
                && ReferenceEquals(restored, _tokens) && _account is null && _currentProfile is null
                && generation + (retired ? 1 : 0) == _sessionGeneration && context + (retired ? 1 : 0) == ContextVersion
                && publication + (retired ? 1 : 0) == _authorityPublicationVersion;
            RequireConnectionCurrent(PublishedCurrent, ct);
            // The original published tuple is guarded; borrowed child joins and resume callbacks must not own this gate.
            gateHeld = false; _refreshGate.Release();
            RequireConnectionCurrent(PublishedCurrent, ct);
            _connectionModeLoaded = true;
            if (mode is not null) mode.SourceCurrent = PublishedCurrent;
            if (!deliberateConnect && mode is not null)
            {
                await JoinRetainedConnectionWorkAsync(mode);
                RequireMode(mode, PublishedCurrent, ct);
                PublishModeFlags(mode, blocked: false, localOnly: false, PublishedCurrent);
                await JoinRetainedConnectionWorkAsync(mode);
                ResumeConnectionWork(mode, PublishedCurrent);
                await JoinRetainedConnectionWorkAsync(mode);
                RequireMode(mode, PublishedCurrent, ct);
                // The outer Initialize still owns account loading and its actual ContextChanged children.
            }
        }
        catch (Exception error)
        {
            mode?.RecordFailure(this, error);
            if (preparation is null) unpreparedFailure = error;
            else preparation.RecordFailure("initialization", error, this, propagation: true);
            var expectedTransport = preparation is { Published: true } ? preparation.ReturnedTransport : oldTransport;
            if (implicitSwitchMode && mode is { BlockCommitted: true, Detached: false }
                && !_disposed && !_stopping && ReferenceEquals(_http, expectedTransport)
                && ReferenceEquals(_connectionModeInput, mode.Identity))
            {
                try
                {
                    bool SameCurrentTransport() => !_disposed && !_stopping && ReferenceEquals(_http, expectedTransport)
                        && ReferenceEquals(_connectionModeInput, mode.Identity);
                    PublishModeFlags(mode, blocked: false, localOnly: false, SameCurrentTransport);
                }
                catch (Exception unblockError) { mode.RecordFailure(this, unblockError); }
            }
            throw;
        }
        finally
        {
            Exception? releaseFailure = null;
            try
            {
                if (gateHeld)
                {
                    gateHeld = false;
                    try { _refreshGate.Release(); }
                    catch (Exception error)
                    {
                        if (preparation is null) releaseFailure = error;
                        else preparation.RecordFailure("initialization-gate-release", error, _refreshGate);
                    }
                }
                if (preparation is not null) CleanupUnpublishedConnection(preparation);
            }
            finally
            {
                // Never keep a second permanent credential holder in the preparation diagnostics.
                if (preparation is not null && preparation.RestoreTaskReceived && preparation.RestoreTaskJoined)
                { preparation.RestoreTask = null; preparation.RestoreTaskReferenceReleased = true; }
                if (preparation is null || !preparation.RestoreTaskReceived || preparation.RestoreTaskJoined)
                { actualRestore = null; restored = null; }
                oldTokens = null;
            }
            mode?.ReleaseCredentialTaskReferences();
            preparation?.ThrowIfFailed();
            if (releaseFailure is not null)
            {
                if (unpreparedFailure is not null) throw new AggregateException(unpreparedFailure, releaseFailure);
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(releaseFailure).Throw();
            }
        }
        return preparation;
    }
}
