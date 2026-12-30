// SPDX-License-Identifier: MPL-2.0
using System.Collections.ObjectModel;
using Innvt.Framework.Core.Lifetime;
using Innvt.Framework.Core.Recovery;
using Innvt.Framework.Abstractions.Recovery;
using Aquavelle.UI.Recovery;
using System.Text.Json;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Platform.Client;
using Aquavelle.Platform.Contracts;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Features.Connected;

/// <summary>Cloud authority is server-issued. The account/profile never replaces the independent local profile.</summary>
public partial class CloudSessionViewModel(ICloudAuthorizationService authorization, string settingsPath,
    Func<Uri, HttpClient>? transportFactory = null, TimeProvider? timeProvider = null) : ObservableObject, IDisposable
{
    // Memory-only raw participants. A copy/refusal is never permission to retire live input.
    private readonly long _formRecoveryMaximumVersion = long.MaxValue;
    internal CloudSessionViewModel(ICloudAuthorizationService authorization, string settingsPath,
        Func<Uri, HttpClient>? transportFactory, TimeProvider? timeProvider, long formRecoveryMaximumVersion)
        : this(authorization, settingsPath, transportFactory, timeProvider)
    {
        if (formRecoveryMaximumVersion <= 0) throw new ArgumentOutOfRangeException(nameof(formRecoveryMaximumVersion));
        _formRecoveryMaximumVersion = formRecoveryMaximumVersion;
    }
    private FormRecoverySession<ConnectionRawForm>? _connectionRecovery;
    private FormRecoveryRetentionScope? _connectionRetentionScope;
    private FormRecoveryRetentionScope.HistoryUseIdentity? _connectionHistoryUse;
    internal FormRecoveryRetentionScope? ConnectionRetentionScope => _connectionRetentionScope;
    private FormRecoverySession<ProfileCreationRawForm>? _profileCreationRecovery;
    private readonly List<CloudFormSubmission<ConnectionRawForm>> _connectionSubmissions = new(16);
    private readonly List<CloudFormSubmission<ProfileCreationRawForm>> _profileCreationSubmissions = new(16);
    internal FormRecoverySession<ConnectionRawForm>? ConnectionRecovery => _connectionRecovery;
    internal FormRecoverySession<ProfileCreationRawForm>? ProfileCreationRecovery => _profileCreationRecovery;
    internal IReadOnlyList<CloudFormSubmission<ConnectionRawForm>> ConnectionSubmissions => _connectionSubmissions.AsReadOnly();
    internal IReadOnlyList<CloudFormSubmission<ProfileCreationRawForm>> ProfileCreationSubmissions => _profileCreationSubmissions.AsReadOnly();
    internal Exception? ConnectionCaptureFailure { get; private set; }
    internal Exception? ProfileCaptureFailure { get; private set; }

    internal sealed record ConnectionDraftValues(string? Gateway, string? Issuer, string? ClientId, string? RedirectUri);
    internal sealed record ProfileCreationContextValues(Guid? AccountId, Guid? CurrentProfileId, string? ConfiguredGateway,
        long ContextVersion, long SessionGeneration, long AuthorityPublicationVersion,
        Guid? ProfileFormAccountId, string? ProfileFormGateway, long ProfileFormRevision);
    internal sealed record ProfileCreationDraftValues(string? Kind, string? Name, string? Bio, string? Country,
        string? Locale, bool IsPublic, ProfileCreationContextValues? Context);
    private FormRecoverySession<ProfileCreationRawForm>? _profileCreationAcceptedSession;
    private FormRecoverySession<ProfileCreationRawForm>.OwnedInputStamp? _profileCreationAcceptedStamp;
    private ProfileCreationDraftValues? _profileCreationAcceptedValues;
    /// <summary>Original live action facts, separate from portable raw input and handled presentation.</summary>
    internal sealed class CloudFormSubmission<T>(FormRecoverySession<T> session, T raw, object receiver,
        PlatformClient? client, AccountDto? account, CloudConnectionOptions? options,
        long generation, long context, long publication, Func<CancellationToken, Task>? preserveDrafts,
        object? profileCreationEpoch = null) where T : class
    {
        public FormRecoverySession<T> Session { get; } = session;
        public T Raw { get; } = raw;
        // Owned family overloads supply inert stamps instead of a raw operand.
        // Each actual producer retains its separate capture, values, authority and epoch path.
        internal CloudFormSubmission(FormRecoverySession<T> session,
            FormRecoverySession<T>.OwnedInputStamp inputStamp, object receiver,
            PlatformClient? client, AccountDto? account, CloudConnectionOptions? options,
            long generation, long context, long publication, Func<CancellationToken, Task>? preserveDrafts)
            : this(session, (T)null!, receiver, client, account, options, generation, context, publication, preserveDrafts)
        {
            if (typeof(T) != typeof(ConnectionRawForm))
                throw new InvalidOperationException("Only the original Connection family uses this owned-input constructor.");
            ConnectionInputStamp = inputStamp;
        }
        internal CloudFormSubmission(FormRecoverySession<T> session,
            FormRecoverySession<T>.OwnedInputStamp inputStamp, object receiver,
            PlatformClient? client, AccountDto? account, CloudConnectionOptions? options,
            long generation, long context, long publication, Func<CancellationToken, Task>? preserveDrafts,
            object profileCreationEpoch)
            : this(session, (T)null!, receiver, client, account, options, generation, context, publication,
                preserveDrafts, profileCreationEpoch)
        {
            if (typeof(T) != typeof(ProfileCreationRawForm))
                throw new InvalidOperationException("Only original Profile creation uses this owned epoch constructor.");
            ProfileInputStamp = inputStamp;
        }
        internal FormRecoverySession<T>.OwnedInputStamp? ProfileInputStamp { get; }
        internal ProfileCreationDraftValues? ProfileValues { get; set; }
        internal FormRecoverySession<T>.SnapshotBorrow? ProfileInputReadBorrow { get; set; }
        internal bool ProfileInputReadReturned { get; set; }
        internal Exception? ProfileInputReadFailure { get; set; }
        internal bool ProfileInputReadKnownFailedReturned { get; set; }
        internal FormRecoverySession<T>.OwnedInputStamp? ConnectionInputStamp { get; }
        internal ConnectionDraftValues? ConnectionValues { get; set; }
        internal FormRecoverySession<T>.SnapshotBorrow? ConnectionInputReadBorrow { get; set; }
        internal bool ConnectionInputReadReturned { get; set; }
        internal Exception? ConnectionInputReadFailure { get; set; }
        internal bool ConnectionInputReadKnownFailedReturned { get; set; }
        public object OriginalService { get; } = receiver;
        public PlatformClient? OriginalClient { get; } = client;
        public AccountDto? OriginalAccount { get; } = account;
        public CloudConnectionOptions? OriginalOptions { get; } = options;
        public long Generation { get; } = generation;
        public long Context { get; } = context;
        public long Publication { get; } = publication;
        public Func<CancellationToken, Task>? OriginalPreserveDrafts { get; } = preserveDrafts;
        public object? ProfileCreationEpoch { get; } = profileCreationEpoch; // Opaque actual privacy owner, no outcome/capacity authority.
        public FormRecoverySession<T>.CaptureAdmission? CaptureAdmission { get; set; }
        public FormRecoverySession<T>.ReturnFacts? RequiredReturns { get; set; }
        public FormRecoverySession<T>.RetirementPreparation? RetirementPreparation { get; set; }
        public FormRecoveryRetirementReceipt? RetirementReceipt { get; set; }
        public Task? CommandTask { get; set; }
        public Task? BodyTask { get; set; }
        public bool OriginalProducerEntered { get; set; } // Actual same-frame entry report only; never outcome authority.
        public Task? ConnectTask { get; set; }
        internal Task<ConnectionPreparation?>? DirectInitializationTask { get; set; }
        public object? DomainAcknowledgement { get; set; }
        public Task? PreservationTask { get; set; }
        internal Task? ProfilePreservationEnvelopeTask { get; set; }
        public Task? ProfileSelectionTask { get; set; }
        public bool ProfileSelectionEntered { get; set; }
        public Func<CancellationToken, Task>? ProfileRestoreReceiver { get; set; }
        public Task? ProfileRestoreTask { get; set; }
        public bool ProfileRestoreEntered { get; set; }
        public bool ProfileRestoreReturned { get; set; }
        public Task? QuiesceTask { get; set; }
        public Task? AfterClearJoinTask { get; set; }
        public Task? BeforeResumeJoinTask { get; set; }
        public Task? FinalJoinTask { get; set; }
        public FormRecoverySession<T>.OriginalAction Action { get; set; } = null!;
        public object? ParsedRequest { get; set; }
        public Task? ProducerTask { get; private set; }
        public Task? RequestTask { get; set; }
        internal ConnectionPreparation? ConnectionPreparation { get; set; }
        internal ConnectionModeOperation? ConnectionMode { get; set; }
        public object? ReturnedValue { get; private set; }
        public bool ReturnObserved { get; private set; }
        public Exception? FirstFailure { get; private set; }
        public object? FirstFailureReceiver { get; private set; }
        public Exception? BookkeepingFailure { get; private set; }
        private Exception? _lastRecorded;
        public void RetainProducer(Task actual)
        {
            ProducerTask = actual; // Direct retention precedes fallible common bookkeeping.
            try { Session.RetainActionTask(Action, actual); }
            catch (Exception error) { BookkeepingFailure ??= error; }
        }
        public void ObserveReturn(object? actual)
        {
            ReturnedValue = actual; ReturnObserved = true;
            try { Session.ObserveActionReturn(Action, actual); }
            catch (Exception error) { BookkeepingFailure ??= error; }
        }
        public void RecordFailure(Exception error, object? receiver = null)
        {
            receiver ??= OriginalService;
            FirstFailure ??= error; FirstFailureReceiver ??= receiver;
            // The outer presentation catch can see the same exception already recorded at its seam.
            if (ReferenceEquals(_lastRecorded, error)) return;
            _lastRecorded = error;
            try { if (Action is { } frame) Session.RecordActionFailure(frame, receiver, error); }
            catch (Exception bookkeeping) { BookkeepingFailure ??= bookkeeping; }
        }
    }
    private ConnectedFormContextFacts CaptureFormContext() => new(_account?.AccountId, _currentProfile?.Id,
        ConfiguredGateway, ContextVersion, _sessionGeneration, _authorityPublicationVersion,
        _newProfileAccount, _newProfileGateway, _newProfileRevision);
    private void UpdateConnectionInput(bool required = false)
    {
        try
        {
            var raw = new ConnectionRawForm(Gateway, Issuer, ClientId, RedirectUri, CaptureFormContext());
            if (_connectionRecovery is null)
            {
                // Retain the same original family across failed construction and every actor change.
                var scope = _connectionRetentionScope ??= new(16, 1, this);
                var use = _connectionHistoryUse ??= scope.CreateHistoryUseIdentity(this);
                _connectionRecovery = new(this, raw, originalStore: null,
                    maximumVersion: _formRecoveryMaximumVersion, retentionPolicy: new(16, 1),
                    retentionScope: scope, sameOriginalFamilyRoot: this, originalHistoryUseIdentity: use);
            }
            else _connectionRecovery.AcceptOwnedInput(raw);
            ConnectionCaptureFailure = null;
        }
        catch (Exception error)
        { ConnectionCaptureFailure = error; if (required) throw; }
    }
    private void UpdateProfileCreationInput(bool required = false)
    {
        try
        {
            var raw = new ProfileCreationRawForm(_newProfileKind, _newProfileName, _newProfileBio,
                _newProfileCountry, _newProfileLocale, _newProfilePublic, CaptureFormContext());
            // Prepare independent values before accepting raw; after acceptance only cache fields commit.
            var values = CopyProfileCreationValues(raw);
            FormRecoverySession<ProfileCreationRawForm>.OwnedInputStamp accepted;
            if (_profileCreationRecovery is null)
            {
                var scope = ProfileCreationRetentionScope;
                var use = _profileCreationHistoryUse ??= scope.CreateHistoryUseIdentity(this);
                _profileCreationRecovery = new(this, raw, originalStore: null,
                    maximumVersion: _formRecoveryMaximumVersion, retentionPolicy: ProfileCreationRetention,
                    retentionScope: scope, sameOriginalFamilyRoot: this, originalHistoryUseIdentity: use);
                if (!_profileCreationRecovery.TryGetOwnedInputStamp(out var initial))
                    throw new InvalidOperationException("The original Profile epoch input stamp was not received.");
                accepted = initial;
            }
            else accepted = _profileCreationRecovery.AcceptOwnedInput(raw);
            _profileCreationAcceptedSession = _profileCreationRecovery;
            _profileCreationAcceptedStamp = accepted; _profileCreationAcceptedValues = values;
            ProfileCaptureFailure = null;
        }
        catch (Exception error)
        { ProfileCaptureFailure = error; if (required) throw; }
    }
    partial void OnGatewayChanged(string value) => UpdateConnectionInput();
    partial void OnIssuerChanged(string value) => UpdateConnectionInput();
    partial void OnClientIdChanged(string value) => UpdateConnectionInput();
    partial void OnRedirectUriChanged(string value) => UpdateConnectionInput();
    private Task StartProfileCreationSubmission(CloudFormSubmission<ProfileCreationRawForm> work, Func<CancellationToken, Task> originalBody)
    {
        var command = ConnectedFeatureViewModel.StartOwned(_operations, () =>
        {
            work.Session.BeginOriginalProducer(work.RequiredReturns!); work.OriginalProducerEntered = true;
            var actual = RunCoreAsync(ct =>
            {
                work.Session.BeginRequiredReturn(work.RequiredReturns!, 0);
                var body = originalBody(ct); work.BodyTask = body; // Exact entered original body, before any later bookkeeping.
                RetainProfileCreationRequiredTask(work, 0, body);
                return body;
            }, error => work.RecordFailure(error, this),
                () => work.ConnectionMode is null || ModePresentationCurrent(work.ConnectionMode),
                text => { if (work.ConnectionMode is { } mode) PublishModeMessage(mode, text); else Message = text; });
            work.RetainProducer(actual); // Whole original RunCore Task; never the body or a binding-failure envelope.
            return actual;
        }, error => { work.RecordFailure(error, _operations); RecordOperationFailure(error); },
            () => { if (!_disposed && !_stopping) Message = Aquavelle.UI.Localization.AppText.Get("retry"); });
        work.CommandTask = command; // Actual returned command/admission envelope, distinct if original setup failed.
        _profileCreationCommandOwner = work; // Same invocation as the generated command binding; Task objects may be cached/shared.
        return command;
    }
    private async Task PreserveFormDraftsAsync<T>(CloudFormSubmission<T> work, CancellationToken ct) where T : class
    {
        if (work.OriginalPreserveDrafts is not { } original) return;
        try
        {
            Task actual;
            var previous = _insideModePreservation.Value;
            if (work.ConnectionMode is not null) _insideModePreservation.Value = true;
            try { actual = original(ct); work.PreservationTask = actual; }
            finally { _insideModePreservation.Value = previous; }
            await actual;
        }
        catch (Exception error) { work.RecordFailure(error, original); throw; }
    }
    private Task RefuseFormCapture(Exception error)
    {
        // No producer was entered. The live editor and previous successful raw copy stay untouched.
        if (!_disposed && !_stopping) Message = error.Message;
        return Task.CompletedTask;
    }
    private bool OriginalFormContext<T>(CloudFormSubmission<T> work) where T : class =>
        !_disposed && !_stopping && ReferenceEquals(work.OriginalClient, Client) && ReferenceEquals(work.OriginalAccount, Account)
        && ReferenceEquals(work.OriginalOptions, _options) && work.Generation == _sessionGeneration
        && work.Context == ContextVersion && work.Publication == _authorityPublicationVersion
        && (work.ConnectionMode is null || ModeOwnerCurrent(work.ConnectionMode));

    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private HttpClient? _http;
    private CloudConnectionOptions? _options;
    private CloudSessionTokens? _tokens;
    private bool _disposed;
    internal bool IsDisposed => _disposed;
    private bool _stopping;
    private bool _stopInitiated;
    private CancellationTokenSource? _activeCancellation;
    private Task _selectionObservation = Task.CompletedTask;
    private readonly OperationAdmission _operations = new(4);
    private readonly OperationAdmission _tokenOperations = new(64);
    internal Exception? OperationFailure { get; private set; }
    internal Action<Exception>? OperationDiagnostic { get; set; }
    private void RecordOperationFailure(Exception error)
    { OperationFailure ??= error; OperationDiagnostic?.Invoke(error); }
    internal void SealInteractiveAdmission()
    { _stopping = true; _connectionRecovery?.CloseInput(); _profileCreationRecovery?.CloseInput(); _operations.CloseAdmission(); }
    internal Task BeginStop(PresentationCleanup failures)
    {
        SealInteractiveAdmission();
        if (_stopInitiated) return Task.WhenAll(_operations.CloseAdmission(), _selectionObservation);
        _stopInitiated = true;
        var settled = _operations.CloseAdmission();
        if (!_disposed && !_disposeCleanupAttempted) failures.Attempt(_lifetime.Cancel);
        return Task.WhenAll(settled, _selectionObservation);
    }
    internal Task CloseTokenAdmission() => _tokenOperations.CloseAdmission();
    private bool _disposeCleanupAttempted;
    private long _sessionGeneration;
    private long _authorityPublicationVersion;
    public PlatformClient? Client { get; private set; }
    public ObservableCollection<ProfileDto> Profiles { get; } = [];
    public Func<bool>? HasConnectedDrafts { get; set; }
    public Func<CancellationToken, Task>? PreserveDraftsAsync { get; set; }
    public Func<CancellationToken, Task>? RestoreDraftsAsync { get; set; }
    public Func<string, Guid, CancellationToken, Task>? ClearConnectedDraftsAsync { get; set; }
    private bool _isChangingContext;
    private bool _isContextReady = true;
    /// <summary>Completed in-memory publication only; never a grant of server authority.</summary>
    public bool IsContextReady => _isContextReady;
    private void PublishContextReady(bool value)
    {
        if ((_disposed && value) || _isContextReady == value) return;
        PublishOriginalPresentationInput(() => PublishContextReadyCore(value));
    }
    private void PublishContextReadyCore(bool value)
    {
        if ((_disposed && value) || _isContextReady == value) return;
        _isContextReady = value; OnPropertyChanged(nameof(IsContextReady));
    }
    private void BeginContextTransition() => PublishOriginalPresentationInput(() =>
    {
        var wasReady = _isContextReady; var wasChanging = _isChangingContext;
        _isContextReady = false; _isChangingContext = true;
        var cleanup = new PresentationCleanup();
        if (wasReady) cleanup.Attempt(() => OnPropertyChanged(nameof(IsContextReady)));
        if (!wasChanging) cleanup.Attempt(() => OnPropertyChanged(nameof(IsChangingContext)));
        cleanup.ThrowIfFailed();
    });
    /// <summary>Closes borrowed private presentation while account/profile publication and restoration are in progress.</summary>
    public bool IsChangingContext => _isChangingContext;
    private void PublishContextTransition(bool value)
    {
        if ((_disposed && !value) || _isChangingContext == value) return;
        PublishOriginalPresentationInput(() => PublishContextTransitionCore(value));
    }
    private void PublishContextTransitionCore(bool value)
    {
        if ((_disposed && !value) || _isChangingContext == value) return;
        _isChangingContext = value; // Admission commits before any borrowed observer is called.
        OnPropertyChanged(nameof(IsChangingContext));
    }
    private long _connectionEditorRevision;
    protected override void OnPropertyChanging(System.ComponentModel.PropertyChangingEventArgs args)
    {
        if (args.PropertyName is nameof(Gateway) or nameof(Issuer) or nameof(ClientId) or nameof(RedirectUri))
            _connectionEditorRevision = checked(_connectionEditorRevision + 1);
        base.OnPropertyChanging(args);
    }
    internal readonly record struct ConnectionEditor(string Gateway, string Issuer, string ClientId, string RedirectUri);
    private ConnectionEditor _savedConnectionEditor = new("", "", "", OperatingSystem.IsIOS() || OperatingSystem.IsAndroid()
        ? "com.innvt.aquavelle:/oauth/callback" : "http://127.0.0.1:54123/oauth/callback");
    private ConnectionEditor CaptureConnectionEditor() => new(Gateway, Issuer, ClientId, RedirectUri);
    public bool HasConnectionDraft => CaptureConnectionEditor() != _savedConnectionEditor;
    [RelayCommand] private void DiscardConnection()
    {
        var previous = _connectionDiscardBorrow; _connectionDiscardBorrow = new object();
        try { DiscardConnectionCore(); }
        finally { _connectionDiscardBorrow = previous; }
    }
    private void DiscardConnectionCore()
    {
        if (_disposed || _stopping || IsBusy) return;
        var saved = _savedConnectionEditor;
        // Explicit Discard restores the saved connection tuple together before original input capture and borrowed notifications.
#pragma warning disable MVVMTK0034
        _gateway = saved.Gateway; _issuer = saved.Issuer; _clientId = saved.ClientId; _redirectUri = saved.RedirectUri;
#pragma warning restore MVVMTK0034
        UpdateConnectionInput();
        var cleanup = new PresentationCleanup();
        foreach (var property in new[] { nameof(Gateway), nameof(Issuer), nameof(ClientId), nameof(RedirectUri), nameof(HasConnectionDraft) })
            cleanup.Attempt(() => OnPropertyChanged(property));
        cleanup.ThrowIfFailed(); Message = Aquavelle.UI.Localization.AppText.Get("ui.departure.connection.discarded");
    }
    [RelayCommand] private void CancelPending()
    {
        if (_disposed || _stopping || !IsBusy || _activeCancellation is not { } original) return;
        var cleanup = new PresentationCleanup();
        cleanup.Attempt(original.Cancel);
        cleanup.Attempt(() => Message = Aquavelle.UI.Localization.AppText.Get("ui.departure.cancel.requested"));
        try { cleanup.ThrowIfFailed(); }
        catch (Exception error)
        {
            try { RecordOperationFailure(error); }
            catch (Exception diagnostic) { OperationFailure = new AggregateException(OperationFailure ?? error, diagnostic); }
        }
        // The original admitted task remains busy and retained until its actual return.
    }
    public string ConfiguredGateway => _options?.Gateway ?? "";
    // The original Main owner supplies only its existing shell source publisher, never domain authority.
    internal Action<Action>? OriginalPresentationPublisher { get; set; }
    internal event EventHandler? PresentationInputChanging;
    private object? _originalPresentationInput;
    internal bool RetainsProfileValue(ProfileDto returned) =>
        _connectionSubmissions.Any(work => ProfileAccountContainsReference(work.OriginalAccount, returned)
            || ModeBorrowsProfileValue(work.ConnectionMode, returned))
        || _profileCreationSubmissions.Any(work => ProfileAccountContainsReference(work.OriginalAccount, returned))
        || _profileCreationCaptureOwners.Any(prefix => ProfileAccountContainsReference(prefix.Work?.OriginalAccount, returned))
        || ModeBorrowsProfileValue(LastConnectionMode, returned)
        || _connectionModes.Any(mode => ModeBorrowsProfileValue(mode, returned));
    private static bool ModeBorrowsProfileValue(ConnectionModeOperation? mode, ProfileDto returned) => mode is not null
        && (ReferenceEquals(mode.OriginalProfile, returned) || ProfileAccountContainsReference(mode.OriginalAccount as AccountDto, returned)
            || ProfileAccountContainsReference(mode.OriginalConnectForm?.OriginalAccount, returned));
    private static bool ProfileAccountContainsReference(AccountDto? account, ProfileDto returned) =>
        account?.Profiles?.Any(profile => ReferenceEquals(profile, returned)) == true;
    private readonly object _profilePresentationBorrowGate = new();
    private ProfilePresentationBorrow? _profilePresentationBorrows;
    internal bool HasProfilePresentationBorrow { get { lock (_profilePresentationBorrowGate)
        return _profilePresentationBorrows is not null || _connectionCapturePrefixes.Count != 0; } }
    private sealed class ProfilePresentationBorrow(CloudSessionViewModel owner, Action? original)
    {
        internal ProfilePresentationBorrow? Previous;
        internal Action? Original = original;
        internal bool CallerReturned, CallbackEntered, CallbackReturned = original is null;
        internal void Invoke()
        {
            Action? call;
            lock (owner._profilePresentationBorrowGate)
            {
                if (CallbackEntered) return;
                CallbackEntered = true; call = Original;
            }
            try { call!(); }
            finally
            {
                lock (owner._profilePresentationBorrowGate)
                { CallbackReturned = true; owner.ReleaseProfilePresentationBorrow(this); }
            }
        }
    }
    private ProfilePresentationBorrow BeginProfilePresentationBorrow()
    {
        var borrow = new ProfilePresentationBorrow(this, null);
        lock (_profilePresentationBorrowGate) { borrow.Previous = _profilePresentationBorrows; _profilePresentationBorrows = borrow; }
        return borrow;
    }
    private ProfilePresentationBorrow BeginProfilePresentationBorrowCallback(Action original, out Action callback)
    {
        var borrow = new ProfilePresentationBorrow(this, original);
        callback = borrow.Invoke; // Delegate targets the cell, so a consumed callback cannot retain/replay original DTOs.
        lock (_profilePresentationBorrowGate) { borrow.Previous = _profilePresentationBorrows; _profilePresentationBorrows = borrow; }
        return borrow;
    }
    private void EndProfilePresentationBorrow(ProfilePresentationBorrow borrow)
    {
        lock (_profilePresentationBorrowGate) { borrow.CallerReturned = true; ReleaseProfilePresentationBorrow(borrow); }
    }
    // Only exact returned call/callback prefixes are unlinked; an uncalled custom publisher remains held.
    private void ReleaseProfilePresentationBorrow(ProfilePresentationBorrow borrow)
    {
        if (!borrow.CallerReturned || !borrow.CallbackReturned) return;
        ProfilePresentationBorrow? previous = null, current = _profilePresentationBorrows;
        while (current is not null && !ReferenceEquals(current, borrow)) { previous = current; current = current.Previous; }
        if (current is null) return;
        if (previous is null) _profilePresentationBorrows = borrow.Previous; else previous.Previous = borrow.Previous;
        borrow.Previous = null; borrow.Original = null;
    }

    private void PublishOriginalPresentationInput(Action original, bool terminal = false)
    {
        var publisher = OriginalPresentationPublisher;
        if (publisher is null)
        {
            var borrow = BeginProfilePresentationBorrow();
            try { _originalPresentationInput = null; original(); return; }
            finally { EndProfilePresentationBorrow(borrow); }
        } // Independent Session use retains the original body and notification path.
        var input = new object(); _originalPresentationInput = input;
        var publicationBorrow = BeginProfilePresentationBorrowCallback(() =>
        {
            // The existing shell's old-target cleanup may enter a newer actual Session publication.
            if (!terminal && !ReferenceEquals(input, _originalPresentationInput))
                throw new InvalidOperationException(Aquavelle.UI.Localization.AppText.Get("ui.profile.context.changed.refresh.to.load.this.profile.s.content"));
            var cleanup = new PresentationCleanup();
            var callbacks = PresentationInputChanging?.GetInvocationList();
            if (callbacks is not null)
                foreach (EventHandler callback in callbacks) cleanup.Attempt(() => callback(this, EventArgs.Empty));
            // UI cleanup failure cannot suppress the original domain/body publication. A newer actual input can.
            cleanup.Attempt(() =>
            {
                if (!terminal && !ReferenceEquals(input, _originalPresentationInput))
                    throw new InvalidOperationException(Aquavelle.UI.Localization.AppText.Get("ui.profile.context.changed.refresh.to.load.this.profile.s.content"));
                original();
            });
            cleanup.ThrowIfFailed();
        }, out var callback);
        try { publisher(callback); }
        finally { EndProfilePresentationBorrow(publicationBorrow); }
    }
    public event EventHandler? ContextChanged;
    public long ContextVersion { get; private set; }
    public bool IsConfigured => Client is not null;
    public bool IsSignedIn => Account is not null;
    public bool CanReview => Account?.Permissions.Any(permission => permission is "platform.moderate" or "family.verify") == true;
    public FamilyPolicyDto Policy => Account?.FamilyPolicy ?? new();
    public string ContextName => CurrentProfile?.DisplayName ?? Aquavelle.UI.Localization.AppText.Get("ui.browsing.without.an.account");
    public string[] ProfileKinds { get; } = ["personal", "vendor", "farm", "organization"];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasConnectionDraft))] private string _gateway = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasConnectionDraft))] private string _issuer = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasConnectionDraft))] private string _clientId = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasConnectionDraft))] private string _redirectUri = OperatingSystem.IsIOS() || OperatingSystem.IsAndroid()
        ? "com.innvt.aquavelle:/oauth/callback" : "http://127.0.0.1:54123/oauth/callback";
    // These authority properties own their backing state so ClearAccount can commit
    // every field before any borrowed observer is called, including a throwing one.
    private AccountDto? _account;
    private ProfileDto? _currentProfile;
    private ProfileDto? _profileChoice;
    private ProfileDto? _pendingProfile;
    private bool _isSwitchPending;
    public AccountDto? Account { get => _account; set => SetAccount(value); }
    private void SetAccount(AccountDto? value, AccountPublication? load = null)
    {
        if (load is not null && !load.Current) return;
        if (EqualityComparer<AccountDto?>.Default.Equals(_account, value)) return;
        var setupBorrow = BeginProfilePresentationBorrow();
        try
        {
            PublishOriginalPresentationInput(() =>
            {
                if (load is not null && !load.Current) return;
                if (EqualityComparer<AccountDto?>.Default.Equals(_account, value)) return;
                var publication = _authorityPublicationVersion;
                var reset = _account?.AccountId != value?.AccountId;
                if (reset) CommitProfileCreationReset();
                var formRevision = _newProfileRevision;
                OnPropertyChanging(nameof(Account));
                RequireOriginalAuthorityPublication(publication);
                if (load is not null && !load.Current) return;
                if (reset && formRevision != _newProfileRevision) CommitProfileCreationReset();
                _account = value; _authorityPublicationVersion++;
                load?.AcceptAccountCommit(value); // This actual owned backing write, before borrowed notifications.
                var cleanup = new PresentationCleanup();
                if (reset) PublishProfileCreationReset(cleanup);
                cleanup.Attempt(() => { if (load is null || load.Current) OnAccountChanged(value, load); });
                cleanup.Attempt(() => { if (load is null || load.Current) OnPropertyChanged(nameof(Account)); });
                cleanup.ThrowIfFailed();
            });
        }
        finally { EndProfilePresentationBorrow(setupBorrow); }
    }
    public ProfileDto? CurrentProfile { get => _currentProfile; set => SetCurrentProfile(value); }
    private void SetCurrentProfile(ProfileDto? value, AccountPublication? load = null)
    {
        if (load is not null && !load.Current) return;
        if (EqualityComparer<ProfileDto?>.Default.Equals(_currentProfile, value)) return;
        var setupBorrow = BeginProfilePresentationBorrow();
        try
        {
            PublishOriginalPresentationInput(() =>
            {
                if (load is not null && !load.Current) return;
                if (EqualityComparer<ProfileDto?>.Default.Equals(_currentProfile, value)) return;
                var publication = _authorityPublicationVersion;
                OnPropertyChanging(nameof(CurrentProfile));
                RequireOriginalAuthorityPublication(publication);
                if (load is not null && !load.Current) return;
                _currentProfile = value; _authorityPublicationVersion++;
                load?.AcceptCurrentProfileCommit(value);
                OnCurrentProfileChanged(value);
                if (load is null || load.Current) OnPropertyChanged(nameof(CurrentProfile));
            });
        }
        finally { EndProfilePresentationBorrow(setupBorrow); }
    }
    public ProfileDto? ProfileChoice { get => _profileChoice; set => SetProfileChoice(value); }
    private void SetProfileChoice(ProfileDto? value, AccountPublication? load = null)
    {
        if (load is not null && !load.Current) return;
        if (EqualityComparer<ProfileDto?>.Default.Equals(_profileChoice, value)) return;
        var publication = _authorityPublicationVersion;
        var setupBorrow = BeginProfilePresentationBorrow();
        try
        {
            OnPropertyChanging(nameof(ProfileChoice));
            RequireOriginalAuthorityPublication(publication);
            if (load is not null && !load.Current) return;
            _profileChoice = value; _authorityPublicationVersion++;
            load?.AcceptProfileChoiceCommit(value);
            OnProfileChoiceChanged(value);
            if (load is null || load.Current) OnPropertyChanged(nameof(ProfileChoice));
        }
        finally { EndProfilePresentationBorrow(setupBorrow); }
    }
    private void RequireOriginalAuthorityPublication(long version)
    {
        // A borrowed PropertyChanging callback may publish a newer actor/selection before this write.
        // Refuse the original write without rewinding that callback-owned state.
        if (version != _authorityPublicationVersion)
            throw new InvalidOperationException(Aquavelle.UI.Localization.AppText.Get("ui.profile.creation.context.changed"));
    }
    public ProfileDto? PendingProfile
    {
        get => _pendingProfile;
        set
        {
            if (EqualityComparer<ProfileDto?>.Default.Equals(_pendingProfile, value)) return;
            var setupBorrow = BeginProfilePresentationBorrow();
            try { SetProperty(ref _pendingProfile, value); }
            finally { EndProfilePresentationBorrow(setupBorrow); }
        }
    }
    public bool IsSwitchPending
    {
        get => _isSwitchPending;
        set => SetProperty(ref _isSwitchPending, value);
    }
    [ObservableProperty] private bool _isBusy;
    private sealed class BusyOperation { }
    private BusyOperation? _busyOperation;
    // An unequal public setter is a new owner. Owned writes below bypass only this hook.
    partial void OnIsBusyChanging(bool value) => _busyOperation = null;
    private bool OwnsBusy(BusyOperation operation) => ReferenceEquals(_busyOperation, operation);
    private bool CanEnterBusyBody(BusyOperation operation) => OwnsBusy(operation) && !_disposed && !_stopping;
    private bool TryEnterBusy(BusyOperation operation)
    {
        if (IsBusy || _busyOperation is not null || _disposed || _stopping) return false;
        _busyOperation = operation; // Reserve before borrowed Changing can reenter.
        OnPropertyChanging(nameof(IsBusy));
        if (!CanEnterBusyBody(operation)) return false;
#pragma warning disable MVVMTK0034 // This owner commits the generated property's backing value once.
        _isBusy = true;
#pragma warning restore MVVMTK0034
        OnPropertyChanged(nameof(IsBusy));
        return CanEnterBusyBody(operation);
    }
    private void ReleaseBusy(BusyOperation operation, PresentationCleanup cleanup)
    {
        if (!OwnsBusy(operation)) return;
        if (IsBusy && !_disposed) cleanup.Attempt(() => OnPropertyChanging(nameof(IsBusy)));
        if (OwnsBusy(operation))
        {
            var changed = IsBusy;
#pragma warning disable MVVMTK0034
            _isBusy = false; _busyOperation = null; // Mandatory own release precedes Changed callbacks.
#pragma warning restore MVVMTK0034
            if (changed && !_disposed) cleanup.Attempt(() => OnPropertyChanged(nameof(IsBusy)));
        }
    }
    private void CompleteBusy(BusyOperation operation, CancellationTokenSource? linked, PresentationCleanup cleanup)
    {
        // Never detach a callback-created operation's CTS; the original Task still disposes its own.
        if (linked is not null && ReferenceEquals(_activeCancellation, linked)) _activeCancellation = null;
        ReleaseBusy(operation, cleanup);
        if (linked is not null) cleanup.Attempt(linked.Dispose);
    }
    [ObservableProperty] private string _message = Aquavelle.UI.Localization.AppText.Get("ui.local.work.needs.no.account.configure.a.trusted.gateway.to.browse.or.sign");
    private string _newProfileKind = "personal";
    public string NewProfileKind { get => _newProfileKind; set => SetProfileCreationField(ref _newProfileKind, value, nameof(NewProfileKind)); }
    private string _newProfileName = "";
    public string NewProfileName { get => _newProfileName; set => SetProfileCreationField(ref _newProfileName, value, nameof(NewProfileName)); }
    private string _newProfileBio = "";
    public string NewProfileBio { get => _newProfileBio; set => SetProfileCreationField(ref _newProfileBio, value, nameof(NewProfileBio)); }
    private string _newProfileCountry = "IN";
    public string NewProfileCountry { get => _newProfileCountry; set => SetProfileCreationField(ref _newProfileCountry, value, nameof(NewProfileCountry)); }
    private string _newProfileLocale = "en";
    public string NewProfileLocale { get => _newProfileLocale; set => SetProfileCreationField(ref _newProfileLocale, value, nameof(NewProfileLocale)); }
    private bool _newProfilePublic = false;
    public bool NewProfilePublic { get => _newProfilePublic; set => SetProfileCreationField(ref _newProfilePublic, value, nameof(NewProfilePublic)); }
    private long _newProfileRevision;
    private object _profileCreationEpoch = new(); // Renewed only by actual privacy reset, not ordinary raw edits.
    private Guid? _newProfileAccount;
    private string? _newProfileGateway;
    internal Task<ProfileDto>? ProfileCreationRequest { get; private set; }
    internal Exception? ProfileCreationFailure { get; private set; }
    public bool HasProfileCreationDraft => NewProfileKind != "personal" || NewProfileName.Length != 0 || NewProfileBio.Length != 0
        || NewProfileCountry != "IN" || NewProfileLocale != "en" || NewProfilePublic;
    private void ProfileCreationEdited()
    {
        _newProfileRevision++;
        if (_newProfileAccount is null && Account is { } account)
        { _newProfileAccount = account.AccountId; _newProfileGateway = ConfiguredGateway; }
        UpdateProfileCreationInput();
        OnPropertyChanged(nameof(HasProfileCreationDraft));
    }
    private void SetProfileCreationField<T>(ref T field, T value, string property)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        var publication = _authorityPublicationVersion; var revision = _newProfileRevision;
        var generation = _sessionGeneration; var context = ContextVersion;
        OnPropertyChanging(property);
        RequireOriginalAuthorityPublication(publication);
        if (revision != _newProfileRevision || generation != _sessionGeneration || context != ContextVersion)
            throw new InvalidOperationException(Aquavelle.UI.Localization.AppText.Get("ui.profile.creation.context.changed"));
        field = value; // The proposed original field and its owner commit before any changed observer.
        ProfileCreationEdited();
        OnPropertyChanged(property);
    }
    private void CommitProfileCreationReset(AccountPublication? originalCreation = null)
    {
        var nextPrivacyEpoch = new object(); // Prepare fallible identities before any original backing input changes.
        var nextHistoryUse = ProfileCreationRetentionScope.CreateHistoryUseIdentity(this);
        // All six backing fields and their owner commit together before a throwing presentation listener.
        _newProfileKind = "personal"; _newProfileName = _newProfileBio = "";
        _newProfileCountry = "IN"; _newProfileLocale = "en"; _newProfilePublic = false;
        _newProfileAccount = null; _newProfileGateway = null; _newProfileRevision++;
        _profileCreationEpoch = nextPrivacyEpoch; _profileCreationHistoryUse = nextHistoryUse;
        originalCreation?.AcceptProfileCreationReset(); // Only this actual owned backing reset, before borrowed notices.
        var previous = _profileCreationRecovery;
        _profileCreationRecovery = null; // Fresh privacy input never borrows an old closed editable root.
        _profileCreationAcceptedSession = null; _profileCreationAcceptedStamp = null; _profileCreationAcceptedValues = null;
        previous?.CloseInput();
        ProfileCaptureFailure = null; // Cleared privacy input is not reconstructed from old submissions.
        if (previous is not null)
        {
            try
            {
                if (previous.TryGetOwnedInputStamp(out var exactCurrent))
                    previous.TryRelinquishClosedInput(this, exactCurrent, out _);
            }
            catch (Exception error) { ProfileCaptureBookkeepingFailure ??= error; }
            // Optional metadata failure cannot skip the original cleared-input publication.
            // Captured raw/Tasks/errors and shared charges remain with their original owners.
        }
    }
    private void PublishProfileCreationReset(PresentationCleanup cleanup)
    {
        UpdateProfileCreationInput();
        foreach (var property in new[] { nameof(NewProfileKind), nameof(NewProfileName), nameof(NewProfileBio),
            nameof(NewProfileCountry), nameof(NewProfileLocale), nameof(NewProfilePublic), nameof(HasProfileCreationDraft) })
            cleanup.Attempt(() => OnPropertyChanged(property));
    }
    [RelayCommand] private void DiscardProfileCreation()
    {
        if (_disposed || _stopping || IsBusy) return;
        CommitProfileCreationReset(); var cleanup = new PresentationCleanup(); PublishProfileCreationReset(cleanup);
        cleanup.ThrowIfFailed(); Message = Aquavelle.UI.Localization.AppText.Get("ui.profile.creation.discarded");
    }
    private void OnAccountChanged(AccountDto? value, AccountPublication? load = null)
    {
        if (load is not null && !load.Current) return;
        OnPropertyChanged(nameof(IsSignedIn));
        if (load is not null && !load.Current) return;
        OnPropertyChanged(nameof(CanSignIn));
        if (load is not null && !load.Current) return;
        OnPropertyChanged(nameof(CanForgetSavedSignIn));
        if (load is not null && !load.Current) return;
        OnPropertyChanged(nameof(Policy));
        if (load is not null && !load.Current) return;
        OnPropertyChanged(nameof(CanReview));
    }
    private void OnCurrentProfileChanged(ProfileDto? value) => OnPropertyChanged(nameof(ContextName));
    private void OnProfileChoiceChanged(ProfileDto? value)
    {
        if (_stopping || _disposed || value is null || value.Id == CurrentProfile?.Id) return;
        if (!IsContextReady || IsChangingContext)
        { _profileChoice = _currentProfile; OnPropertyChanged(nameof(ProfileChoice)); return; }
        if (HasConnectedDrafts?.Invoke() == true) { PendingProfile = value; IsSwitchPending = true; return; }
        _selectionObservation = ObserveSelectionAsync(RunAsync(ct => SelectProfileAsync(value, ct)));
    }
    private async Task ObserveSelectionAsync(Task actual)
    {
        try { await actual; }
        catch (Exception error) { RecordOperationFailure(error); }
    }
    [RelayCommand] private Task ConfirmSwitchAsync() => RunAsync(async ct => { if (PendingProfile is { } profile) await SelectProfileAsync(profile, ct); PendingProfile = null; IsSwitchPending = false; });
    [RelayCommand] private void CancelSwitch() { if (_disposed || _stopping) return; PendingProfile = null; IsSwitchPending = false; ProfileChoice = CurrentProfile; }
    private async Task SelectProfileAsync(ProfileDto profile, CancellationToken ct, bool forceContextChange = false, bool draftsPreserved = false,
        Func<bool>? actorIsCurrent = null, AccountPublication? load = null,
        CloudFormSubmission<ProfileCreationRawForm>? profileCreation = null)
    {
        var profileBorrow = BeginProfilePresentationBorrow();
        try
        {
            if (load is not null && !load.Current) return;
            if ((!IsContextReady || IsChangingContext) && !draftsPreserved)
                throw new InvalidOperationException(Aquavelle.UI.Localization.AppText.Get("ui.profile.context.changed.refresh.to.load.this.profile.s.content"));
            if (!Profiles.Any(item => item.Id == profile.Id)) throw new InvalidOperationException(Aquavelle.UI.Localization.AppText.Get("ui.this.profile.is.not.in.the.current.account"));
            var changed = CurrentProfile?.Id != profile.Id || forceContextChange;
            if (changed && !draftsPreserved && PreserveDraftsAsync is not null) await PreserveDraftsAsync(ct);
            ct.ThrowIfCancellationRequested();
            if (actorIsCurrent?.Invoke() == false) throw new InvalidOperationException(Aquavelle.UI.Localization.AppText.Get("ui.profile.creation.context.changed"));
            if (load is not null && !load.Current) return;
            var previousTransition = IsChangingContext; var previousContext = ContextVersion;
            Exception? failure = null;
            try
            {
                BeginContextTransition();
                if (load is not null && !load.Current) return;
                if (actorIsCurrent?.Invoke() == false) throw new InvalidOperationException(Aquavelle.UI.Localization.AppText.Get("ui.profile.creation.context.changed"));
                if (load is null) CurrentProfile = profile; else SetCurrentProfile(profile, load);
                if (load is not null && !load.Current) return;
                if (actorIsCurrent?.Invoke() == false) throw new InvalidOperationException(Aquavelle.UI.Localization.AppText.Get("ui.profile.creation.context.changed"));
                if (load is null) ProfileChoice = profile; else SetProfileChoice(profile, load);
                if (load is not null && !load.Current) return;
                if (changed)
                {
                    if (load is null) ContextVersion++; else if (!load.AdvanceContext()) return;
                    PublishContextChanged();
                    if (load is not null && !load.Current) return;
                    if (actorIsCurrent?.Invoke() == false) throw new InvalidOperationException(Aquavelle.UI.Localization.AppText.Get("ui.profile.creation.context.changed"));
                    if (load is null)
                    {
                        if (RestoreDraftsAsync is { } restore)
                        {
                            if (profileCreation is not null)
                            { profileCreation.ProfileRestoreReceiver = restore; profileCreation.ProfileRestoreEntered = true; }
                            try
                            {
                                var original = restore(ct);
                                if (profileCreation is not null) profileCreation.ProfileRestoreTask = original;
                                await original;
                                if (profileCreation is not null) profileCreation.ProfileRestoreReturned = true;
                            }
                            catch (Exception error) { profileCreation?.RecordFailure(error, restore); throw; }
                        }
                    }
                    else if (load.OriginalRestore is { } restore)
                    {
                        if (profileCreation is not null)
                        { profileCreation.ProfileRestoreReceiver = restore; profileCreation.ProfileRestoreEntered = true; }
                        try
                        {
                            var original = restore(ct);
                            if (profileCreation is not null) profileCreation.ProfileRestoreTask = original;
                            await original;
                            if (profileCreation is not null) profileCreation.ProfileRestoreReturned = true;
                        }
                        catch (Exception error) { profileCreation?.RecordFailure(error, restore); throw; }
                    }
                    if (load is not null && !load.Current) return;
                    if (actorIsCurrent?.Invoke() == false) throw new InvalidOperationException(Aquavelle.UI.Localization.AppText.Get("ui.profile.creation.context.changed"));
                }
            }
            catch (Exception error) { failure = error; }
            CompleteContextTransition(previousTransition, previousContext, failure, load);
        }
        finally { EndProfilePresentationBorrow(profileBorrow); }
    }
    public Task InitializeAsync(CancellationToken cancellationToken = default) => _disposed || _stopping
        ? Task.CompletedTask : ConnectedFeatureViewModel.StartOwned(_operations, () => InitializeCoreAsync(cancellationToken),
            RecordOperationFailure, () => { if (!_disposed && !_stopping) Message = Aquavelle.UI.Localization.AppText.Get("retry"); });
    private async Task InitializeCoreAsync(CancellationToken cancellationToken)
    {
        if (_disposed || _stopping || IsBusy || _connectionModeLoaded && _connectionBlocked || !File.Exists(settingsPath)) return;
        var operation = new BusyOperation(); var cleanup = new PresentationCleanup();
        ConnectionModeOperation? mode = null;
        CancellationTokenSource? linked = null;
        try
        {
            if (!TryEnterBusy(operation)) return;
            linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
            if (!CanEnterBusyBody(operation)) return;
            _activeCancellation = linked;
            var ct = linked.Token;
            try
            {
                await InitializeConfiguredConnectionAsync(settingsPath, authorization, operation, ct,
                    retainMode: actual => mode = actual);
                if (_tokens is not null && !_disposed && !_stopping)
                {
                    var publishedClient = Client; var publishedOptions = _options;
                    var actual = LoadAccountAsync(ct, guard =>
                    {
                        if (mode is not null) mode.SourceCurrent = () => guard()
                            && ReferenceEquals(publishedClient, Client) && ReferenceEquals(publishedOptions, _options);
                    });
                    if (mode is not null) mode.AccountLoadTask = actual;
                    await actual;
                }
                if (mode is not null)
                {
                    await JoinRetainedConnectionWorkAsync(mode);
                    if (!ModePresentationCurrent(mode)) throw ModeChanged();
                    mode.Complete = true;
                }
            }
            catch (OperationCanceledException error) when (ct.IsCancellationRequested) { mode?.RecordFailure(this, error); }
            catch (Exception error)
            {
                mode?.RecordFailure(this, error);
                var text = Aquavelle.UI.Localization.AppText.Get("ui.cloud.sign.in.needs.attention.local.work.is.available.check");
                if (mode is not null) PublishModeMessage(mode, text);
                else if (!_disposed) Message = text;
            }
        }
        catch (Exception error) { cleanup.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
        finally
        {
            CompleteBusy(operation, linked, cleanup);
            try { cleanup.ThrowIfFailed(); }
            catch (Exception error) { mode?.RecordFailure(this, error); throw; }
        }
    }
    [RelayCommand] private Task ConfigureAsync()
    {
        if (_disposed || _stopping || IsBusy) return Task.CompletedTask;
        CloudFormSubmission<ConnectionRawForm> work;
        try
        {
            RetireCompletedConnectionForms();
            if (_disposed || _stopping || IsBusy) return Task.CompletedTask;
            UpdateConnectionInput(required: true);
            work = CaptureBoundedConnectionForm(authorization, out var capacityRefused)!;
            if (work is null)
            {
                if (capacityRefused) PublishConnectionCapacityFeedback();
                return Task.CompletedTask;
            }
        }
        catch (Exception error) { ConnectionCaptureFailure = error; return RefuseFormCapture(error); }
        return StartConnectionFormSubmission(work, ct => ConfigureFormAsync(work, ct));
    }
    private async Task ConfigureFormAsync(CloudFormSubmission<ConnectionRawForm> work, CancellationToken ct)
    {
        ConnectionPreparation? preparation = null;
        ConnectionModeOperation? mode = null;
        try
        {
            if (!OriginalFormContext(work)) throw new InvalidOperationException(Aquavelle.UI.Localization.AppText.Get("ui.profile.creation.context.changed"));
            var values = work.ConnectionValues
                ?? throw new InvalidOperationException("The original Connection values were not received.");
            var editor = new ConnectionEditor(values.Gateway!, values.Issuer!, values.ClientId!, values.RedirectUri!);
            mode = CaptureModeOperation(localOnly: false, _busyOperation, requireUneditedConnection: false,
                retain: actual => work.ConnectionMode = actual);
            RequireOutsideConnectionWork();
            RequireConnectionCleanupReleased();
            await PreserveFormDraftsAsync(work, ct);
            mode.InitialPreservationTask = work.PreservationTask;
            ct.ThrowIfCancellationRequested();
            if (!OriginalFormContext(work)) throw new InvalidOperationException(Aquavelle.UI.Localization.AppText.Get("ui.profile.creation.context.changed"));
            var options = new CloudConnectionOptions(1, editor.Gateway.Trim().TrimEnd('/') + "/", editor.Issuer.Trim(), editor.ClientId.Trim(), editor.RedirectUri.Trim());
            work.ParsedRequest = options;
            ValidateConfiguration(options);
            // Canonical origin issuers retain their trailing slash; issuer paths remain exactly configured.
            options = options with { Issuer = new Uri(options.Issuer, UriKind.Absolute).AbsoluteUri };
            work.ParsedRequest = options;
            await _refreshGate.WaitAsync(ct);
            var connectionGateHeld = true;
            try
            {
                if (!OriginalFormContext(work)) throw new InvalidOperationException(Aquavelle.UI.Localization.AppText.Get("ui.profile.creation.context.changed"));
                preparation = CaptureConnectionPreparation(options, (error, receiver) => work.RecordFailure(error, receiver)); work.ConnectionPreparation = preparation;
                mode.Preparation = preparation;
                PrepareConnection(preparation, () => OriginalFormContext(work) && ReferenceEquals(_http, preparation.OriginalTransport), ct);
                ct.ThrowIfCancellationRequested();
                // Preserve R1039: a refused factory cannot disturb the original working connection.
                // Only a fully prepared replacement requests old-work cancellation; no borrowed preservation runs under the token gate.
                connectionGateHeld = false; _refreshGate.Release();
                var quiesce = QuiesceModeAsync(mode, () => OriginalFormContext(work), ct, initialPreserved: true);
                work.QuiesceTask = quiesce; await quiesce;
                await _refreshGate.WaitAsync(ct); connectionGateHeld = true;
                if (!OriginalFormContext(work) || !ReferenceEquals(_http, preparation.OriginalTransport)) throw ModeChanged();
                var generation = ++_sessionGeneration;
                if (work.OriginalOptions is { } originalOptions)
                {
                    try
                    {
                        preparation.SignOutEntered = true;
                        var actual = authorization.SignOutAsync(originalOptions, _tokens, ct);
                        work.RequestTask = preparation.SignOutTask = actual;
                        await actual;
                        preparation.SignOutReturned = true;
                    }
                    catch (Exception error) { preparation.RecordFailure("original-signout", error, authorization); throw; }
                }
                ct.ThrowIfCancellationRequested();
                if (_disposed || _stopping || generation != _sessionGeneration || work.Context != ContextVersion
                    || work.Publication != _authorityPublicationVersion || !ReferenceEquals(work.OriginalAccount, Account)
                    || !ReferenceEquals(work.OriginalClient, Client) || !ReferenceEquals(work.OriginalOptions, _options)
                    || !ReferenceEquals(_http, preparation.OriginalTransport))
                    throw new InvalidOperationException(Aquavelle.UI.Localization.AppText.Get("ui.profile.creation.context.changed"));
                bool BeforeClear() => ModeOwnerCurrent(mode) && generation == _sessionGeneration
                    && work.Context == ContextVersion && work.Publication == _authorityPublicationVersion
                    && ReferenceEquals(work.OriginalAccount, _account) && ReferenceEquals(work.OriginalClient, Client)
                    && ReferenceEquals(work.OriginalOptions, _options) && ReferenceEquals(_http, preparation.OriginalTransport);
                bool ClearedCurrent() => ModeOwnerCurrent(mode) && !_disposed && !_stopping && !ct.IsCancellationRequested
                    && generation + 1 == _sessionGeneration && work.Context + 1 == ContextVersion
                    && work.Publication + 1 == _authorityPublicationVersion && _account is null && _currentProfile is null
                    && ReferenceEquals(work.OriginalClient, Client) && ReferenceEquals(work.OriginalOptions, _options)
                    && ReferenceEquals(_http, preparation.OriginalTransport);
                mode.SourceCurrent = () => BeforeClear() || ClearedCurrent();
                preparation.AccountClearEntered = true;
                try { ClearAccount(); preparation.AccountClearReturned = true; }
                catch (Exception error) { mode.RecordFailure(this, error); preparation.RecordFailure("original-clear", error, this); }
                connectionGateHeld = false; _refreshGate.Release();
                var afterClear = JoinRetainedConnectionWorkAsync(mode);
                work.AfterClearJoinTask = afterClear; await afterClear;
                RequireMode(mode, ClearedCurrent, ct);
                await _refreshGate.WaitAsync(ct); connectionGateHeld = true;
                RequireMode(mode, ClearedCurrent, ct);
                PublishPreparedConnection(preparation, ClearedCurrent, ct, mode: mode);
                mode.SourceCurrent = () => ModeOwnerCurrent(mode) && ReferenceEquals(preparation.Options, _options)
                    && ReferenceEquals(preparation.PreparedClient, Client) && ReferenceEquals(preparation.ReturnedTransport, _http)
                    && _account is null && _currentProfile is null && work.Generation + 2 == _sessionGeneration
                    && work.Context + 1 == ContextVersion && work.Publication + 1 == _authorityPublicationVersion;
            }
            finally { if (connectionGateHeld) _refreshGate.Release(); }
            Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);
            var temporary = settingsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                work.Session.BeginRequiredReturn(work.RequiredReturns!, 1);
                var actual = File.WriteAllBytesAsync(temporary, JsonSerializer.SerializeToUtf8Bytes(options, CloudConnectionJsonContext.Default.CloudConnectionOptions), ct);
                preparation.SettingsWriteTask = actual;
                try { work.Session.RetainRequiredTask(work.RequiredReturns!, 1, actual); }
                catch (Exception error) { work.RecordFailure(error, work.Session); }
                await actual;
                ct.ThrowIfCancellationRequested(); preparation.SettingsMoveEntered = true;
                File.Move(temporary, settingsPath, true); preparation.SettingsMoveReturned = true;
                work.ObserveReturn(options); // Actual file commit, independently of active transport and revocation.
                _savedConnectionEditor = editor;
                work.DomainAcknowledgement = options; // Exact original file-return/editor-baseline commit, before borrowed notice.
                OnPropertyChanged(nameof(HasConnectionDraft));
            }
            catch (Exception error) { preparation.RecordFailure("settings-write-or-commit", error, this); throw; }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); }
                catch (Exception error) { preparation.RecordFailure("settings-temporary-cleanup", error, this); throw; }
            }
            bool PublishedCurrent() => ModeOwnerCurrent(mode) && ReferenceEquals(preparation.Options, _options)
                && ReferenceEquals(preparation.PreparedClient, Client) && ReferenceEquals(preparation.ReturnedTransport, _http)
                && _account is null && _currentProfile is null && work.Generation + 2 == _sessionGeneration
                && work.Context + 1 == ContextVersion && work.Publication + 1 == _authorityPublicationVersion
                && IsContextReady && !IsChangingContext;
            var beforeResume = JoinRetainedConnectionWorkAsync(mode);
            work.BeforeResumeJoinTask = beforeResume; await beforeResume;
            RequireMode(mode, PublishedCurrent, ct);
            PublishModeFlags(mode, blocked: false, localOnly: false, PublishedCurrent);
            await JoinRetainedConnectionWorkAsync(mode);
            ResumeConnectionWork(mode, PublishedCurrent);
            RequireMode(mode, PublishedCurrent, ct);
            PublishModeMessage(mode, Aquavelle.UI.Localization.AppText.Get("ui.gateway.configured.browsing.is.available.signing.in.is.a.separate"));
            var finalJoin = JoinRetainedConnectionWorkAsync(mode);
            work.FinalJoinTask = finalJoin; await finalJoin;
            RequireMode(mode, PublishedCurrent, ct);
            mode.Complete = true;
        }
        catch (Exception error)
        { mode?.RecordFailure(this, error); if (preparation is null) work.RecordFailure(error, this); else preparation.RecordFailure("configuration", error, this, propagation: true); throw; }
        finally
        {
            mode?.ReleaseCredentialTaskReferences();
            if (preparation is not null)
            {
                CleanupUnpublishedConnection(preparation);
                preparation.ThrowIfFailed();
            }
        }
    }
    [RelayCommand] private Task SignInAsync() => RunAsync(async ct =>
    {
        if (!IsContextReady || IsChangingContext)
        { Message = Aquavelle.UI.Localization.AppText.Get("ui.profile.context.changed.refresh.to.load.this.profile.s.content"); return; }
        if (!AcceptsConnectedWork) { Message = Aquavelle.UI.Localization.AppText.Get("ui.connection.local.only"); return; }
        if (_options is null) { Message = Aquavelle.UI.Localization.AppText.Get("ui.configure.a.gateway.first"); return; }
        await _refreshGate.WaitAsync(ct);
        try
        {
            var options = _options;
            _sessionGeneration++;
            var generation = _sessionGeneration;
            var signedIn = await authorization.SignInAsync(options, ct);
            ct.ThrowIfCancellationRequested();
            if (_disposed || generation != _sessionGeneration || !ReferenceEquals(options, _options)) return;
            _tokens = signedIn;
        }
        finally { _refreshGate.Release(); }
        await LoadAccountAsync(ct); Message = Aquavelle.UI.Localization.AppText.Get("ui.signed.in.choose.the.profile.you.want.to.act.as");
    });
    [RelayCommand] private Task RefreshAccountAsync() => RunAsync(ct => LoadAccountAsync(ct));
    [RelayCommand] private Task SignOutAsync() => RunAsync(async ct =>
    {
        if (_options is null) return;
        var revoked = false; var gateway = ConfiguredGateway; var accountId = Account?.AccountId;
        // Capture this partition's cleanup before any sign-out callback can replace it.
        var clearDrafts = ClearConnectedDraftsAsync;
        Exception? failure = null;
        try
        {
            if (AcceptsConnectedWork && Client is not null && _tokens is not null)
            {
                try { await Client.SendAsync(HttpMethod.Post, "api/v1/identity/sessions/current/revoke", null, ct); revoked = true; }
                catch (HttpRequestException) { }
                catch (PlatformApiException) { }
            }
            await _refreshGate.WaitAsync(ct);
            try { _sessionGeneration++; await authorization.SignOutAsync(_options, _tokens, ct); }
            finally { _refreshGate.Release(); }
        }
        catch (Exception error) { failure = error; }
        var cleanup = new PresentationCleanup(failure);
        cleanup.Attempt(ClearAccount);
        if (accountId is { } id && clearDrafts is not null)
        {
            try
            {
                Task actual;
                var previous = _insideModePreservation.Value; _insideModePreservation.Value = true;
                try { actual = clearDrafts(gateway, id, CancellationToken.None); }
                finally { _insideModePreservation.Value = previous; }
                await actual;
            }
            catch (Exception error) { cleanup.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
        }
        cleanup.ThrowIfFailed();
        Message = Aquavelle.UI.Localization.AppText.Get("ui.signed.out.on.this.device.connected.private.views.are.cleared")
            + (revoked ? Aquavelle.UI.Localization.AppText.Get("ui.the.server.session.was.revoked") : Aquavelle.UI.Localization.AppText.Get("ui.server.revocation.could.not.be.confirmed.while.offline"));
    });
    [RelayCommand] private Task CreateProfileAsync()
    {
        if (_disposed || _stopping || IsBusy) return Task.CompletedTask;
        if (_profileCreationAdmissionFailure?.FirstFailure is { } heldAdmissionFailure)
        {
            ProfileCaptureFailure = heldAdmissionFailure;
            PublishProfileCreationRefusalFeedback(heldAdmissionFailure);
            return Task.CompletedTask; // Refuse before a closed old session can replace the held original with a copy error.
        }
        RetireCompletedProfileCreations();
        if (_disposed || _stopping || IsBusy) return Task.CompletedTask;
        CloudFormSubmission<ProfileCreationRawForm>? work; bool capacityRefused;
        try
        {
            UpdateProfileCreationInput(required: true);
            work = CaptureBoundedProfileCreationForm(out capacityRefused);
        }
        catch (Exception error) { ProfileCaptureFailure = error; return RefuseFormCapture(error); }
        if (work is null)
        {
            if (_profileCreationAdmissionFailure?.FirstFailure is { } heldFailure)
            {
                ProfileCaptureFailure = heldFailure;
                PublishProfileCreationRefusalFeedback(heldFailure); // Same original; no rethrow/stack mutation or new probe.
            }
            else if (capacityRefused) PublishProfileCreationRefusalFeedback();
            return Task.CompletedTask; // Actual nonentry, never supplied as a captured action's full Task.
        }
        return StartProfileCreationSubmission(work, ct => CreateProfileFormAsync(work, ct));
    }
    private async Task CreateProfileFormAsync(CloudFormSubmission<ProfileCreationRawForm> work, CancellationToken ct)
    {
        var profileBorrow = BeginProfilePresentationBorrow();
        try
        {
            if (!IsContextReady || IsChangingContext)
            { Message = Aquavelle.UI.Localization.AppText.Get("ui.profile.context.changed.refresh.to.load.this.profile.s.content"); return; }
            if (!IsSignedIn || Client is null) { Message = Aquavelle.UI.Localization.AppText.Get("ui.sign.in.to.create.a.profile"); return; }
            if (!OriginalFormContext(work)) throw new InvalidOperationException(Aquavelle.UI.Localization.AppText.Get("ui.profile.creation.context.changed"));
            var client = work.OriginalClient!; var account = work.OriginalAccount!;
            var generation = work.Generation; var context = work.Context;
            var values = work.ProfileValues
                ?? throw new InvalidOperationException("The original Profile values were not received.");
            var revision = values.Context!.ProfileFormRevision;
            if (_newProfileAccount is { } owner && (owner != account!.AccountId || _newProfileGateway != ConfiguredGateway))
                throw new InvalidOperationException(Aquavelle.UI.Localization.AppText.Get("ui.profile.creation.context.changed"));
            var originalPublication = new AccountPublication(this, client, ct, work.ProfileCreationEpoch);
            bool SameActor() => originalPublication.Current && !_disposed && !_stopping
                && ReferenceEquals(client, Client) && ReferenceEquals(account, Account) && generation == _sessionGeneration;
            bool SameContext() => SameActor() && context == ContextVersion && IsContextReady && !IsChangingContext;
            var input = new ProfileInput(values.Kind!, values.Name!, values.Bio!, values.Country!.ToUpperInvariant(), values.Locale!, values.IsPublic);
            work.ParsedRequest = input;
            // Snapshot known identities before POST entry; a later honest roster load is not evidence of reuse.
            var knownProfileIds = Profiles.Select(known => known.Id).Concat(account.Profiles.Select(known => known.Id)).ToArray();
            work.Session.BeginRequiredReturn(work.RequiredReturns!, 1);
            var actualRequest = client.SendAsync<ProfileDto>(HttpMethod.Post, "api/v1/identity/profiles", input, ct);
            ProfileCreationRequest = actualRequest; work.RequestTask = actualRequest;
            RetainProfileCreationRequiredTask(work, 1, actualRequest);
            ProfileDto profile;
            try { profile = await actualRequest; }
            catch (Exception error) { ProfileCreationFailure ??= error; work.RecordFailure(error, client); throw; }
            work.ObserveReturn(profile);
            // The original POST may have committed. Refuse stale presentation without replaying that effect.
            ct.ThrowIfCancellationRequested();
            if (!SameContext())
            {
                var changed = new InvalidOperationException(Aquavelle.UI.Localization.AppText.Get("ui.profile.creation.context.changed"));
                work.RecordFailure(changed, this);
                if (!_disposed) Message = changed.Message;
                return;
            }
            RequireCreatedProfileCorrespondence(input, profile, knownProfileIds);
            if (work.OriginalPreserveDrafts is not null) work.Session.BeginRequiredReturn(work.RequiredReturns!, 3);
            var preservation = PreserveFormDraftsAsync(work, ct); work.ProfilePreservationEnvelopeTask = preservation;
            if (work.OriginalPreserveDrafts is not null) RetainProfileCreationRequiredTask(work, 3, preservation);
            await preservation;
            ct.ThrowIfCancellationRequested();
            if (!SameContext())
            {
                var changed = new InvalidOperationException(Aquavelle.UI.Localization.AppText.Get("ui.profile.creation.context.changed"));
                work.RecordFailure(changed, this);
                if (!_disposed) Message = changed.Message;
                return;
            }
            Profiles.Add(profile);
            if (!SameContext())
            {
                var changed = new InvalidOperationException(Aquavelle.UI.Localization.AppText.Get("ui.profile.creation.context.changed"));
                work.RecordFailure(changed, this);
                if (!_disposed) Message = changed.Message;
                return;
            }
            work.Session.BeginRequiredReturn(work.RequiredReturns!, 2);
            work.ProfileSelectionEntered = true;
            var selection = SelectProfileAsync(profile, ct, draftsPreserved: true, actorIsCurrent: SameActor,
                load: originalPublication, profileCreation: work);
            work.ProfileSelectionTask = selection; // Retain the actual original selection/restore owner before await.
            RetainProfileCreationRequiredTask(work, 2, selection);
            await selection;
            if (!SameActor() || CurrentProfile?.Id != profile.Id || ContextVersion != context + 1 || !IsContextReady || IsChangingContext)
                throw new InvalidOperationException(Aquavelle.UI.Localization.AppText.Get("ui.profile.creation.context.changed"));
            // Actual ready backing/roster ACK only; a POST return or status text alone
            // supplies no known whole-form outcome. Unknown/default returns stay held.
            if (profile.Id != Guid.Empty && ReferenceEquals(CurrentProfile, profile) && ReferenceEquals(ProfileChoice, profile)
                && Profiles.Any(row => ReferenceEquals(row, profile))) work.DomainAcknowledgement = profile;
            if (_newProfileRevision == revision)
            { CommitProfileCreationReset(originalPublication); var cleanup = new PresentationCleanup(); PublishProfileCreationReset(cleanup); cleanup.ThrowIfFailed(); }
            if (!SameActor()) throw new InvalidOperationException(Aquavelle.UI.Localization.AppText.Get("ui.profile.creation.context.changed"));
            Message = Aquavelle.UI.Localization.AppText.Get("ui.profile.created");
        }
        finally { EndProfilePresentationBorrow(profileBorrow); }
    }
    private static void RequireCreatedProfileCorrespondence(ProfileInput input, ProfileDto returned, Guid[] knownProfileIds)
    {
        // The original POST creates revision1/owner and applies these Server normalizations.
        // ProfileDto has no OwnerAccountId: response correspondence does not grant account authority.
        var name = (input.DisplayName ?? "").Trim().Normalize(System.Text.NormalizationForm.FormC);
        var bio = (input.Bio ?? "").Trim().Normalize(System.Text.NormalizationForm.FormC);
        var country = (input.CountryCode ?? "").ToUpperInvariant();
        var language = (input.Locale ?? "").Trim().Normalize(System.Text.NormalizationForm.FormC);
        var validLanguage = UnicodeLimits.Fits(language, 255, 512) && LocaleRules.IsWellFormedLanguageTag(language);
        var normalizedLanguage = validLanguage ? LocaleRules.NormalizeLanguageTag(language) : null;
        if (returned.Id != Guid.Empty && returned.Revision == 1 && returned.Role == "owner"
            && input.Kind is "personal" or "vendor" or "farm" or "organization"
            && name.Length != 0 && !name.Contains('\0') && UnicodeLimits.Fits(name, 100, 400)
            && !bio.Contains('\0') && UnicodeLimits.Fits(bio, 2000, 8000)
            && country.Length == 2 && country.All(character => character is >= 'A' and <= 'Z') && validLanguage
            && returned.Kind == input.Kind && returned.IsPublic == input.IsPublic
            && returned.DisplayName == name && returned.Bio == bio && returned.CountryCode == country
            && returned.Locale == normalizedLanguage && !knownProfileIds.Contains(returned.Id)) return;
        throw new InvalidDataException(Aquavelle.UI.Localization.AppText.Get("ui.the.service.could.not.finish.this.operation.keep.your.draft"));
    }
    public async Task<string?> GetAccessTokenAsync(CancellationToken ct)
    {
        Task<string?>? actual = null;
        if (!AcceptsConnectedWork && !_restoringDeliberateConnection.Value)
            throw new OperationCanceledException(Aquavelle.UI.Localization.AppText.Get("ui.connection.local.only"), ct);
        await ConnectedFeatureViewModel.StartOwned(_tokenOperations,
            () => actual = TrackConnectionWork(this, () => GetAccessTokenCoreAsync(ct), credentialBearing: true), RecordOperationFailure,
            () => throw new InvalidOperationException(Aquavelle.UI.Localization.AppText.Get("retry")));
        return await actual!;
    }
    private async Task<string?> GetAccessTokenCoreAsync(CancellationToken ct)
    {
        if (_tokens is null || _options is null) return null;
        var options = _options; var generation = _sessionGeneration; var context = ContextVersion;
        await _refreshGate.WaitAsync(ct);
        try
        {
            if (_disposed || !ReferenceEquals(options, _options) || generation != _sessionGeneration || context != ContextVersion)
                throw new OperationCanceledException(Aquavelle.UI.Localization.AppText.Get("ui.the.cloud.session.or.acting.profile.changed"), ct);
            if (_tokens is null) return null;
            if (_tokens.ExpiresAtUtc <= (timeProvider ?? TimeProvider.System).GetUtcNow().AddSeconds(30))
            {
                var renewed = await authorization.RefreshAsync(options, _tokens, ct);
                if (_disposed || !ReferenceEquals(options, _options) || generation != _sessionGeneration || context != ContextVersion)
                    throw new OperationCanceledException(Aquavelle.UI.Localization.AppText.Get("ui.the.cloud.session.or.acting.profile.changed"), ct);
                _tokens = renewed;
            }
            return _tokens.AccessToken;
        }
        finally { _refreshGate.Release(); }
    }
    // One original account adoption/creation selection publication, not server authority
    // or a new session/lifetime owner. Only actual owned backing writes acknowledge it.
    private sealed class AccountPublication(CloudSessionViewModel owner, PlatformClient client, CancellationToken token,
        object? originalProfileCreationEpoch = null)
    {
        private readonly long generation = owner._sessionGeneration;
        private readonly CloudConnectionOptions? options = owner._options;
        private object? creationEpoch = originalProfileCreationEpoch;
        private long publication = owner._authorityPublicationVersion, context = owner.ContextVersion;
        private AccountDto? account = owner._account;
        private ProfileDto? profile = owner._currentProfile, choice = owner._profileChoice;
        internal AccountDto? OriginalAccount { get; } = owner._account;
        internal ProfileDto? OriginalProfile { get; } = owner._currentProfile;
        internal bool Recovering { get; } = !owner.IsContextReady;
        internal bool PreviousTransition { get; } = owner.IsChangingContext;
        internal long PreviousContext { get; } = owner.ContextVersion;
        internal Func<CancellationToken, Task>? OriginalPreserve { get; } = owner.PreserveDraftsAsync;
        internal Func<CancellationToken, Task>? OriginalRestore { get; } = owner.RestoreDraftsAsync;
        internal bool Current => !owner._disposed && !owner._stopping && !token.IsCancellationRequested
            && generation == owner._sessionGeneration && ReferenceEquals(client, owner.Client) && ReferenceEquals(options, owner._options)
            && publication == owner._authorityPublicationVersion && context == owner.ContextVersion
            && ReferenceEquals(account, owner._account) && ReferenceEquals(profile, owner._currentProfile) && ReferenceEquals(choice, owner._profileChoice)
            && (creationEpoch is null || ReferenceEquals(creationEpoch, owner._profileCreationEpoch));
        internal void AcceptProfileCreationReset()
        { if (creationEpoch is not null) creationEpoch = owner._profileCreationEpoch; } // Original reset only; external reset cannot acknowledge itself here.
        internal void AcceptAccountCommit(AccountDto? actual) { account = actual; publication++; }
        internal void AcceptCurrentProfileCommit(ProfileDto? actual) { profile = actual; publication++; }
        internal void AcceptProfileChoiceCommit(ProfileDto? actual) { choice = actual; publication++; }
        internal bool AdvanceContext()
        {
            if (!Current) return false;
            owner.ContextVersion++; context++; // Actual owned increment, before ContextChanged callbacks.
            return Current;
        }
    }
    private async Task LoadAccountAsync(CancellationToken ct, Action<Func<bool>>? retainCurrent = null)
    {
        if (Client is not { } client || _tokens is null) return;
        var profileBorrow = BeginProfilePresentationBorrow();
        try
        {
            var load = new AccountPublication(this, client, ct);
            retainCurrent?.Invoke(() => load.Current); // Original operation guard, captured before any GET/callback.
            var originalRequest = client.GetAsync<AccountDto>("api/v1/identity/me", ct);
            var account = await originalRequest;
            ct.ThrowIfCancellationRequested(); if (!load.Current) return;
            var oldAccount = load.OriginalAccount; var oldProfile = load.OriginalProfile;
            var profiles = account.Profiles.ToArray();
            var selected = profiles.FirstOrDefault(profile => profile.Id == oldProfile?.Id) ?? profiles.FirstOrDefault();
            var authorityChanged = load.Recovering || oldAccount is not null && (oldAccount.AccountId != account.AccountId
                || oldAccount.EmailVerified != account.EmailVerified || oldAccount.AgeBand != account.AgeBand
                || oldAccount.GuardianManaged != account.GuardianManaged || oldAccount.FamilyPolicy != account.FamilyPolicy
                || !oldAccount.Permissions.Order(StringComparer.Ordinal).SequenceEqual(account.Permissions.Order(StringComparer.Ordinal), StringComparer.Ordinal)
                || oldProfile != selected);
            // Preserve through the original receiver under the original actor, never a callback's newer actor.
            if (!load.Recovering && load.OriginalPreserve is { } preserve) await preserve(ct);
            ct.ThrowIfCancellationRequested(); if (!load.Current) return;
            Exception? failure = null;
            try
            {
                if (oldAccount?.AccountId != account.AccountId) CommitProfileCreationReset();
                BeginContextTransition(); if (!load.Current) return;
                SetAccount(account, load); if (!load.Current) return;
                SetProfileChoice(null, load); if (!load.Current) return; // Own the ItemsSource Reset -> null binding before clearing.
                Profiles.Clear(); if (!load.Current) return;
                foreach (var profile in profiles) { Profiles.Add(profile); if (!load.Current) return; }
                if (selected is not null) await SelectProfileAsync(selected, ct, authorityChanged, true, load: load);
                else
                {
                    SetCurrentProfile(null, load); if (!load.Current) return;
                    SetProfileChoice(null, load); if (!load.Current) return;
                    if (!load.AdvanceContext()) return;
                    PublishContextChanged(); if (!load.Current) return;
                }
            }
            catch (Exception error) { failure = error; }
            CompleteContextTransition(load.PreviousTransition, load.PreviousContext, failure, load);
        }
        finally { EndProfilePresentationBorrow(profileBorrow); }
    }
    private ConnectionPreparation CaptureConnectionPreparation(CloudConnectionOptions options, Action<Exception, object>? recordFailure = null) =>
        CaptureConnectionPreparation(options, transportFactory ?? (gateway => PlatformTransport.Create(gateway)), recordFailure);
    private static void ValidateConfiguration(CloudConnectionOptions options)
    {
        if (options.Version != 1 || !Uri.TryCreate(options.Gateway, UriKind.Absolute, out var gateway)
            || (gateway.Scheme != "https" && !(gateway.Scheme == "http" && gateway.IsLoopback))
            || gateway.UserInfo.Length != 0 || gateway.Query.Length != 0 || gateway.Fragment.Length != 0
            || !Uri.TryCreate(options.Issuer, UriKind.Absolute, out var issuer)
            || issuer.AbsoluteUri != new Uri(gateway.GetLeftPart(UriPartial.Authority)).AbsoluteUri
            || string.IsNullOrWhiteSpace(options.ClientId) || !Uri.TryCreate(options.RedirectUri, UriKind.Absolute, out _))
            throw new ArgumentException(Aquavelle.UI.Localization.AppText.Get("ui.use.a.trusted.https.gateway.its.issuer.and.an.operator.registered.native.client"));
    }
    private void ClearAccount() => PublishOriginalPresentationInput(() =>
    {
        // Close the actual authority state before collection, property or context callbacks.
        var previousTransition = _isChangingContext; var wasReady = _isContextReady;
        var hadAccount = _account is not null; var hadCurrent = _currentProfile is not null;
        var hadChoice = _profileChoice is not null; var hadPending = _pendingProfile is not null;
        var hadSwitch = _isSwitchPending;
        _sessionGeneration++; _isContextReady = false; _isChangingContext = true; _tokens = null;
        _account = null; _currentProfile = _profileChoice = _pendingProfile = null; _isSwitchPending = false;
        _authorityPublicationVersion++; ContextVersion++;
        CommitProfileCreationReset();
        var cleanup = new PresentationCleanup();
        PublishProfileCreationReset(cleanup);
        if (wasReady) cleanup.Attempt(() => OnPropertyChanged(nameof(IsContextReady)));
        if (!previousTransition) cleanup.Attempt(() => OnPropertyChanged(nameof(IsChangingContext)));
        if (hadAccount)
        {
            cleanup.Attempt(() => OnPropertyChanged(nameof(Account)));
            cleanup.Attempt(() => OnPropertyChanged(nameof(IsSignedIn)));
            cleanup.Attempt(() => OnPropertyChanged(nameof(CanSignIn)));
            cleanup.Attempt(() => OnPropertyChanged(nameof(CanForgetSavedSignIn)));
            cleanup.Attempt(() => OnPropertyChanged(nameof(Policy)));
            cleanup.Attempt(() => OnPropertyChanged(nameof(CanReview)));
        }
        if (hadCurrent)
        {
            cleanup.Attempt(() => OnPropertyChanged(nameof(CurrentProfile)));
            cleanup.Attempt(() => OnPropertyChanged(nameof(ContextName)));
        }
        if (hadChoice) cleanup.Attempt(() => OnPropertyChanged(nameof(ProfileChoice)));
        if (hadPending) cleanup.Attempt(() => OnPropertyChanged(nameof(PendingProfile)));
        cleanup.Attempt(Profiles.Clear);
        if (hadSwitch) cleanup.Attempt(() => OnPropertyChanged(nameof(IsSwitchPending)));
        cleanup.Attempt(PublishContextChangedCore);
        cleanup.Attempt(() => PublishContextTransitionCore(previousTransition));
        var offeredReady = cleanup.FailureCount == 0 && !previousTransition;
        if (offeredReady) cleanup.Attempt(() => PublishContextReadyCore(true));
        if (cleanup.FailureCount != 0)
        {
            CloseContextReadyCore(cleanup);
            if (offeredReady) InvalidateFailedCompletionCore(previousTransition, cleanup);
        }
        cleanup.ThrowIfFailed();
    });
    private void CloseContextReady(PresentationCleanup cleanup) => PublishOriginalPresentationInput(() => CloseContextReadyCore(cleanup));
    private void CloseContextReadyCore(PresentationCleanup cleanup)
    {
        var wasReady = _isContextReady; _isContextReady = false;
        if (wasReady) cleanup.Attempt(() => OnPropertyChanged(nameof(IsContextReady)));
    }
    private void CompleteContextTransition(bool previousTransition, long previousContext, Exception? failure, AccountPublication? load = null)
    {
        var cleanup = new PresentationCleanup(failure);
        // A failed publication may have stopped before ordinary feature invalidation was reached.
        var invalidated = ContextVersion != previousContext;
        if ((load is null || load.Current) && failure is not null && !invalidated)
        { cleanup.Attempt(PublishContextChanged); invalidated = true; }
        if (load is null || load.Current) cleanup.Attempt(() => PublishContextTransition(previousTransition));
        var offeredReady = (load is null || load.Current) && cleanup.FailureCount == 0 && !previousTransition;
        if (offeredReady) cleanup.Attempt(() => PublishContextReady(true));
        if (load is not null && !load.Current && offeredReady) CloseContextReady(cleanup);
        if ((load is null || load.Current) && cleanup.FailureCount != 0)
        {
            CloseContextReady(cleanup);
            if (!invalidated || offeredReady) InvalidateFailedCompletion(previousTransition, cleanup);
        }
        cleanup.ThrowIfFailed();
    }
    private void InvalidateFailedCompletion(bool previousTransition, PresentationCleanup cleanup) =>
        PublishOriginalPresentationInput(() => InvalidateFailedCompletionCore(previousTransition, cleanup));
    private void InvalidateFailedCompletionCore(bool previousTransition, PresentationCleanup cleanup)
    {
        // Retain one observed completion notice; synchronous failure cleanup stays closed.
        _isChangingContext = true;
        try { cleanup.Attempt(PublishContextChangedCore); }
        finally { _isChangingContext = _disposed || previousTransition; }
    }
    private void PublishContextChanged() => PublishOriginalPresentationInput(PublishContextChangedCore);
    private void PublishContextChangedCore()
    {
        // This publisher owns only its finite callback snapshot, never the borrowed subscribers.
        var callbacks = ContextChanged?.GetInvocationList();
        if (callbacks is null) return;
        var cleanup = new PresentationCleanup();
        foreach (EventHandler callback in callbacks) cleanup.Attempt(() => callback(this, EventArgs.Empty));
        cleanup.ThrowIfFailed();
    }
    private Task RunAsync(Func<CancellationToken, Task> action) => _disposed || _stopping
        ? Task.CompletedTask : ConnectedFeatureViewModel.StartOwned(_operations, () => RunCoreAsync(action), RecordOperationFailure,
            () => { if (!_disposed && !_stopping) Message = Aquavelle.UI.Localization.AppText.Get("retry"); });
    private async Task RunCoreAsync(Func<CancellationToken, Task> action, Action<Exception>? retainFailure = null,
        Func<bool>? presentationCurrent = null, Action<string>? publishFeedback = null)
    {
        void Feedback(string text)
        {
            if (!(presentationCurrent?.Invoke() ?? true)) return;
            if (publishFeedback is not null) publishFeedback(text); else Message = text;
        }
        var operation = new BusyOperation(); var cleanup = new PresentationCleanup();
        CancellationTokenSource? linked = null;
        try
        {
            if (!TryEnterBusy(operation)) return;
            linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            if (!CanEnterBusyBody(operation)) return;
            _activeCancellation = linked;
            try { await action(linked.Token); }
            catch (OperationCanceledException error) when (linked.IsCancellationRequested)
            { retainFailure?.Invoke(error); if (!_disposed && !_stopping && (presentationCurrent?.Invoke() ?? true)) Feedback(Aquavelle.UI.Localization.AppText.Get("ui.departure.cancel.returned")); }
            catch (PlatformApiException error)
            { retainFailure?.Invoke(error); if (!_disposed && (presentationCurrent?.Invoke() ?? true)) Feedback(error.Problem.Detail ?? error.Problem.Title); }
            catch (Exception error) when (error is ArgumentException or InvalidDataException or NotSupportedException or InvalidOperationException)
            { retainFailure?.Invoke(error); if (!_disposed && (presentationCurrent?.Invoke() ?? true)) Feedback(error.Message); }
            catch (Exception error)
            { retainFailure?.Invoke(error); if (!_disposed && (presentationCurrent?.Invoke() ?? true)) Feedback(Aquavelle.UI.Localization.AppText.Get("ui.the.connected.service.is.unavailable.local.work.remains.available.try")); }
        }
        catch (Exception error)
        {
            cleanup.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw());
            cleanup.Attempt(() => retainFailure?.Invoke(error));
        }
        finally
        {
            CompleteBusy(operation, linked, cleanup);
            try { cleanup.ThrowIfFailed(); }
            catch (Exception error) { retainFailure?.Invoke(error); throw; }
        }
    }
    /// <summary>Workspace-owned logical closure precedes every external cleanup callback.</summary>
    internal void ClosePresentationForDisposal(PresentationCleanup cleanup)
    {
        if (_disposed) return;
        // Terminal closure is not superseded by an ordinary input entered during UI retirement.
        // The supplied collector also keeps a UI publisher failure from skipping original Dispose cleanup.
        cleanup.Attempt(() => PublishOriginalPresentationInput(() =>
        {
            if (_disposed) return;
            var useInnerNotices = OriginalPresentationPublisher is not null;
            var notices = useInnerNotices ? new PresentationCleanup() : cleanup;
            var wasReady = _isContextReady; var wasChanging = _isChangingContext;
            _disposed = true; _isContextReady = false; _isChangingContext = true;
            _connectionRecovery?.CloseInput(); _profileCreationRecovery?.CloseInput();
            try { TryRelinquishClosedConnectionInput(out _); }
            catch (Exception error) { ConnectionCaptureBookkeepingFailure ??= error; }
            try { TryRelinquishClosedProfileCreationInput(out _); }
            catch (Exception error) { ProfileCaptureBookkeepingFailure ??= error; }
            _sessionGeneration++; _authorityPublicationVersion++; ContextVersion++;
            if (wasReady) notices.Attempt(() => OnPropertyChanged(nameof(IsContextReady)));
            if (!wasChanging) notices.Attempt(() => OnPropertyChanged(nameof(IsChangingContext)));
            notices.Attempt(PublishContextChangedCore);
            // Return body errors through the publisher so earlier retirement FIRST remains first.
            if (useInnerNotices) notices.ThrowIfFailed();
        }, terminal: true));
    }
    public void Dispose()
    {
        if (_disposeCleanupAttempted) return;
        _disposeCleanupAttempted = true; _stopping = true;
        _operations.CloseAdmission(); _tokenOperations.CloseAdmission();
        var cleanup = new PresentationCleanup();
        ClosePresentationForDisposal(cleanup);
        cleanup.Attempt(_lifetime.Cancel); cleanup.Attempt(_lifetime.Dispose);
        if (_http is { } http) cleanup.Attempt(http.Dispose);
        cleanup.ThrowIfFailed();
    }
}
