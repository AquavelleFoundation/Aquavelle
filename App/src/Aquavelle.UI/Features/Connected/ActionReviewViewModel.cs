// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Platform.Contracts;
using System.Text.Json;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.Input;
using Innvt.Framework.Core.Lifetime;

#pragma warning disable MVVMTK0034 // Explicit original-context publications commit guarded backing fields.
namespace Aquavelle.UI.Features.Connected;

/// <summary>Immutable server preparation; user approval cannot replace its actor, arguments or revision.</summary>
public partial class ActionReviewViewModel : ConnectedFeatureViewModel
{
    // The original approval/context/receipt root remains here. Factual history has
    // one separate immutable presentation cell; no authority/work receiver enters it.
    private sealed record ReviewState
    {
        internal PreparedActionDto? Prepared { get; init; }
        internal string Area { get; init; } = "";
        internal Guid Idempotency { get; init; }
        internal Guid? Account { get; init; }
        internal bool Attempted { get; init; }
        internal bool MessageGuardRequired { get; init; }
        internal Func<PreparedMessageReview, bool>? MessageGuard { get; init; }
        internal bool PresentationGuardRequired { get; init; }
        internal Func<bool>? PresentationCurrent { get; init; }
        internal FeaturePublication? OriginalActor { get; init; }
        internal bool IsOpen { get; init; }
        internal bool CanApprove { get; init; }
        internal PreparedActionDisplay Display { get; init; } = new();
        internal ActionReceiptDto? Receipt { get; init; }
        internal PreparedMessageReview? MessageReview { get; init; }
    }
    private readonly ReviewState _safeReview = new();
    private readonly ObservablePublication<ReviewState> _review;
    private object _receiptReadIdentity;
    private object? _retiredReviewFrame, _retiredReviewValueIdentity;
    public ActionReviewViewModel(CloudSessionViewModel session) : base(session)
    {
        _review = new(this, _safeReview); _receiptReadIdentity = _review.Begin(this);
        // The original explicit-read recovery distinguishes a live root from its
        // constructor fallback by reference, even before any preparation exists.
        _review.TryPublish(this, _receiptReadIdentity, _ => new ReviewState(), [nameof(Display)],
            () => !IsDisposed, ReferenceEquals, _ => { }, _ => { });
        _history = new(this, ActionHistoryPresentation.Empty, 4);
        if (!_history.TryBegin(this, out var initialHistory))
            throw new InvalidOperationException("The original history publication could not be initialized.");
        var liveHistory = new ActionHistoryPresentation([], null, new Dictionary<string, string?>());
        if (_history.TryPublish(this, initialHistory, _ => liveHistory, [nameof(HistoryPresentation)],
                () => !IsDisposed, ReferenceEquals, _ => { }, _ => { }) != ObservablePublicationResult.Committed)
            throw new InvalidOperationException("The original empty history publication was not received.");
        Session.PropertyChanged += OnReviewActorChanged;
    }
    private bool _displayDisposed;
    private void OnReviewActorChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(Session.Account) or nameof(Session.CurrentProfile)) NotifyRetiredDisplay();
    }
    private void NotifyRetiredDisplay()
    {
        var frame = _retiredReviewFrame; var identity = _retiredReviewValueIdentity;
        if (frame is not null && ReferenceEquals(frame, _receiptReadIdentity)
            && identity is not null && _review.IsCurrentValue(this, identity)) OnPropertyChanged(nameof(Display));
    }
    internal override Task BeginStop(Innvt.Framework.Avalonia.Presentation.PresentationCleanup failures)
    {
        try { return base.BeginStop(failures); }
        finally { failures.Attempt(NotifyRetiredDisplay); }
    }
    public override void Dispose()
    {
        if (_displayDisposed) return;
        _displayDisposed = true;
        var failures = new Innvt.Framework.Avalonia.Presentation.PresentationCleanup();
        failures.Attempt(base.Dispose);
        failures.Attempt(() => Session.PropertyChanged -= OnReviewActorChanged);
        failures.Attempt(NotifyRetiredDisplay);
        failures.ThrowIfFailed();
    }
    private ReviewState State => _review.Value;
    private PreparedActionDto? _prepared => State.Prepared;
    private string _area => State.Area;
    private Guid _idempotency => State.Idempotency;
    private Guid? _account => State.Account;
    private bool _attempted => State.Attempted;
    private bool _messageGuardRequired => State.MessageGuardRequired;
    private Func<PreparedMessageReview, bool>? _messageApprovalGuard => State.MessageGuard;
    public Func<CancellationToken, Task>? PersistBeforeEffectAsync { get; set; }
    public bool IsOpen { get => State.IsOpen; set => SetReviewValue(nameof(IsOpen), entry => entry with { IsOpen = value }); }
    public bool CanApprove { get => State.CanApprove; set => SetReviewValue(nameof(CanApprove), entry => entry with { CanApprove = value }); }
    public PreparedActionDisplay Display => State.Display;
    public string Summary { get => Display.Summary; set => SetDisplayValue(nameof(Summary), display => display with { Summary = value }); }
    public string Arguments { get => Display.Arguments; set => SetDisplayValue(nameof(Arguments), display => display with { Arguments = value }); }
    public string Context { get => Display.Context; set => SetDisplayValue(nameof(Context), display => display with { Context = value }); }
    public string PayloadIdentity { get => Display.PayloadIdentity; set => SetDisplayValue(nameof(PayloadIdentity), display => display with { PayloadIdentity = value }); }
    private void SetDisplayValue(string property, Func<PreparedActionDisplay, PreparedActionDisplay> prepare) =>
        SetReviewValue(property, entry =>
        {
            var next = prepare(entry.Display);
            // An equal public assignment preserves the original complete presentation and owner.
            return next == entry.Display ? entry : entry with { Display = next with { HasReadableMessage = false, Publication = null, Resource = null } };
        });
    public ActionReceiptDto? Receipt { get => State.Receipt; set => SetReviewValue(nameof(Receipt), entry => entry with { Receipt = value }); }
    private static string[] ReviewNames(params string[] properties)
    {
        string[] names = properties.Any(name => name is nameof(Summary) or nameof(Arguments) or nameof(Context) or nameof(PayloadIdentity))
            ? [nameof(Display), .. properties] : properties;
        return properties.Any(name => name is nameof(IsOpen) or nameof(CanApprove))
            ? [.. names, nameof(CanApproveCurrentAction)] : names;
    }
    private void NotifyReviewChanging(string name)
    {
        if (name != nameof(Display)) OnPropertyChanging(name); // Display adds only a postcommit binding handover.
    }
    private void NotifyReviewChanged(string name, Func<bool> current)
    {
        var identity = _review.ValueIdentity; // Actual committed identity, captured before the borrowed event.
        OnPropertyChanged(name);
        if (name == nameof(CanApproveCurrentAction) && current() && _review.IsCurrentValue(this, identity))
            ApproveCommand.NotifyCanExecuteChanged();
    }
    private void SetReviewValue(string property, Func<ReviewState, ReviewState> prepare)
    {
        if (IsDisposed) return;
        var actor = CapturePublication(); var stamp = _review.Capture(this); if (stamp is null) return;
        bool Current() => IsCurrentPublication(actor);
        _review.TryPublish(this, stamp, prepare, ReviewNames(property), Current, (entry, candidate) => entry == candidate,
            NotifyReviewChanging, name => NotifyReviewChanged(name, Current));
    }
    private ReadPublication CaptureReviewRead(params string[] names)
    {
        if (!IsDisposed && !_review.IsOpen && !ReferenceEquals(State, _safeReview))
            _receiptReadIdentity = _review.Begin(this); // Explicit receipt/history read, retaining actual existing facts.
        var frame = _receiptReadIdentity; var read = CaptureRead(names);
        read.TargetCurrent = () => ReferenceEquals(frame, _receiptReadIdentity) && _review.IsCurrent(this, frame);
        return read;
    }
    private bool PublishReview(ReadPublication read, Func<ReviewState, ReviewState> prepare, params string[] properties)
    {
        read.Check(); var frame = _receiptReadIdentity; var result = ObservablePublicationResult.Refused;
        read.Step(() => result = _review.TryPublish(this, frame, prepare, ReviewNames(properties), () => read.Current,
            (entry, candidate) => entry == candidate, read.NotifyBackingChanging, name => NotifyReviewChanged(name, () => read.Current)));
        return read.Current && _review.IsCurrent(this, frame)
            && result is ObservablePublicationResult.Committed or ObservablePublicationResult.Unchanged;
    }
    public override bool HasDraft => IsOpen;
    /// <summary>Current host admission supplements the immutable server review; it never replaces that review.</summary>
    public bool CanApproveCurrentAction
    {
        get
        {
            if (IsDisposed || IsBusy || !_review.IsOpen) return false;
            var original = State;
            return original.IsOpen && original.CanApprove && !original.Attempted && original.Prepared is { } preparation
                && CurrentApprovalContext(original, preparation) && MessageApprovalAdmitted(original, preparation) && PresentationAdmitted(original)
                && !IsBusy && CurrentApprovalContext(original, preparation) && _review.IsOpen && ReferenceEquals(original, State);
        }
    }
    internal void RefreshApprovalAdmission()
    {
        if (IsDisposed) return;
        var actor = CapturePublication(); var identity = _review.ValueIdentity;
        OnPropertyChanged(nameof(CanApproveCurrentAction));
        if (IsCurrentPublication(actor) && _review.IsCurrentValue(this, identity)) ApproveCommand.NotifyCanExecuteChanged();
    }
    private bool CurrentApprovalContext(ReviewState original, PreparedActionDto preparation) => !Session.IsChangingContext
        && original.OriginalActor is { } actor && IsCurrentPublication(actor)
        && original.Account == Session.Account?.AccountId && preparation.OwnerProfileId == Session.CurrentProfile?.Id
        && preparation.ExpiresAtUtc > DateTimeOffset.UtcNow;
    private static bool PresentationAdmitted(ReviewState original)
    {
        if (!original.PresentationGuardRequired) return true;
        if (original.PresentationCurrent is null) return false;
        try { return original.PresentationCurrent(); }
        catch { return false; } // UI admission only; the actual approval operation retains raw guard failure.
    }
    private bool MessageApprovalAdmitted(ReviewState original, PreparedActionDto preparation)
    {
        if (!original.MessageGuardRequired) return true;
        var identity = original.Area == "community" && original.Account is { } account ? DescribeMessage(preparation, account, original.Attempted) : null;
        if (identity is null || original.MessageGuard is null) return false;
        try { return original.MessageGuard(identity); }
        catch { return false; } // A failed host predicate cannot authorize transport.
    }
    /// <summary>Read-only host message identity; it never exposes the approval token or grants authority.</summary>
    public PreparedMessageReview? CurrentMessageReview => State.MessageReview;

    internal static PreparedMessageReview? DescribeMessage(PreparedActionDto preparation, Guid account, bool attempted = false)
    {
        if (preparation.CapabilityId == "community.message.project-summary.send") return DescribeProjectMessage(preparation, account, attempted);
        if (preparation.CapabilityId == "community.message.context.send") return DescribeContextMessage(preparation, account, attempted);
        if (preparation.CapabilityId != "community.message.send" || preparation.Id == Guid.Empty || account == Guid.Empty
            || preparation.OwnerProfileId == Guid.Empty || preparation.Arguments.ValueKind != JsonValueKind.Object
            || preparation.PayloadSha256.Length != 64 || preparation.PayloadSha256.Any(value => !char.IsAsciiHexDigit(value))
            || !preparation.Arguments.TryGetProperty("recipientProfileId", out var recipientValue)
            || recipientValue.ValueKind != JsonValueKind.String || !recipientValue.TryGetGuid(out var recipient) || recipient == Guid.Empty
            || preparation.ResourceId != recipient
            || !preparation.Arguments.TryGetProperty("body", out var bodyValue) || bodyValue.ValueKind != JsonValueKind.String
            || !preparation.Arguments.TryGetProperty("language", out var languageValue) || languageValue.ValueKind != JsonValueKind.String)
            return null;
        var body = bodyValue.GetString(); var language = languageValue.GetString();
        if (string.IsNullOrWhiteSpace(body) || !UnicodeLimits.Fits(body, 5000, 20000)
            || language is null || !LocaleRules.IsWellFormedLanguageTag(language)) return null;
        return new(preparation.Id, account, preparation.OwnerProfileId, recipient, body, language,
            preparation.PayloadSha256, preparation.ExpiresAtUtc, attempted);
    }
    public event EventHandler? Completed;
    public void Present(string area, PreparedActionDto preparation, Func<PreparedMessageReview, bool>? messageApprovalGuard = null) =>
        _ = PresentCore(area, preparation, messageApprovalGuard, messageApprovalGuard is not null);
    // This receipt is local ownership only, never execution authority or a portable recovery token.
    // No getters expose the private frame/candidate; no view-latest receipt cache is installed.
    internal sealed class PresentationHandoff(ActionReviewViewModel owner, object frame, object preparedCandidate, FeaturePublication actor)
    {
        internal bool IsCurrent => owner.IsCurrentPublication(actor)
            && ReferenceEquals(frame, owner._receiptReadIdentity) && owner._review.IsCurrent(owner, frame)
            && ReferenceEquals(preparedCandidate, owner.State);
    }
    internal PresentationHandoff? PresentOwned(string area, PreparedActionDto preparation,
        Func<PreparedMessageReview, bool>? messageApprovalGuard = null, Func<bool>? presentationCurrent = null,
        SavedPublicationDisplay? savedPublication = null, PreparedRecipientContext? recipientContext = null, SavedResourceDisplay? savedResource = null) =>
        PresentCore(area, preparation, messageApprovalGuard, messageApprovalGuard is not null,
            presentationGuardRequired: presentationCurrent is not null, presentationCurrent: presentationCurrent, savedPublication: savedPublication, recipientContext: recipientContext, savedResource: savedResource);
    private sealed record RestoredReview(Guid Key, bool Attempted, ActionReceiptDto? Receipt);
    private PresentationHandoff? PresentCore(string area, PreparedActionDto preparation, Func<PreparedMessageReview, bool>? messageApprovalGuard,
        bool messageGuardRequired, RestoredReview? restored = null, FeaturePublication? originalActor = null,
        bool presentationGuardRequired = false, Func<bool>? presentationCurrent = null, SavedPublicationDisplay? savedPublication = null,
        PreparedRecipientContext? recipientContext = null, SavedResourceDisplay? savedResource = null)
    {
        if (IsDisposed) return null;
        messageGuardRequired |= area == "community" && preparation.CapabilityId is "community.message.context.send" or "community.message.project-summary.send";
        // Exact entry O is captured before the FIRST borrowed eligibility call. A later
        // Begin must not retire a nested B that a preflight predicate opened.
        var actor = originalActor ?? CapturePublication(); var before = State;
        var entryFrame = _receiptReadIdentity; var entryValue = _review.ValueIdentity;
        if (before.IsOpen && before.Attempted && before.Receipt?.Status is null or "unknown" or "pending") throw new InvalidDataException(Aquavelle.UI.Localization.AppText.Get("ui.check.the.uncertain.action.receipt.before.preparing.another.effect"));
        if (preparation.PayloadSha256.Length != 64 || preparation.PayloadSha256.Any(character => !char.IsAsciiHexDigit(character)))
            throw new InvalidDataException(Aquavelle.UI.Localization.AppText.Get("ui.the.server.preparation.has.no.valid.exact.payload.identity"));
        if (area is not ("content" or "community" or "app-services")) throw new ArgumentException(Aquavelle.UI.Localization.AppText.Get("ui.unsupported.action.owner"));
        if (preparation.Id == Guid.Empty || actor.Profile is not ProfileDto profile || preparation.OwnerProfileId != profile.Id || actor.Account is not AccountDto account)
            throw new InvalidDataException(Aquavelle.UI.Localization.AppText.Get("ui.this.action.belongs.to.a.different.profile"));
        if (messageApprovalGuard is not null && (area != "community" || DescribeMessage(preparation, account.AccountId) is null))
            throw new InvalidDataException(Aquavelle.UI.Localization.AppText.Get("ui.this.action.belongs.to.a.different.profile"));
        var key = restored?.Key ?? Guid.NewGuid(); var attempted = restored?.Attempted ?? false;
        var receipt = restored?.Receipt;
        if (attempted && receipt is null) receipt = new() { ActionId = preparation.Id, Status = "unknown", Message = Aquavelle.UI.Localization.AppText.Get("ui.check.the.server.receipt.this.effect.will.not.be.resent") };
        var missingPresentation = presentationGuardRequired && presentationCurrent is null;
        var canApprove = !attempted && preparation.ExpiresAtUtc > DateTimeOffset.UtcNow;
        var arguments = preparation.Arguments.GetRawText();
        var context = Aquavelle.UI.Localization.AppText.Format("ui.acting.as.0.1.revision.2.expires.3", Session.ContextName, preparation.CapabilityId,
            preparation.ResourceRevision is { } revision ? Aquavelle.UI.Localization.AppText.Value(revision) : Aquavelle.UI.Localization.AppText.Get("ui.revision.none"), Aquavelle.UI.Localization.AppText.Value(preparation.ExpiresAtUtc, "u"));
        var display = PreparedActionDisplay.Create(area, preparation, profile, arguments, context, restored is null ? savedPublication : null,
            restored is null ? recipientContext : null, restored is null ? savedResource : null);
        var status = attempted ? receipt!.Message : missingPresentation
            ? Aquavelle.UI.Localization.AppText.Get("ui.action.review.source.required") : canApprove
                ? Aquavelle.UI.Localization.AppText.Get("ui.review.the.exact.destination.audience.text.and.attachments.below.nothing.is.sent.until")
                : Aquavelle.UI.Localization.AppText.Get("ui.this.preparation.expired.prepare.the.action.again");
        var failures = new Innvt.Framework.Avalonia.Presentation.PresentationCleanup(); var failed = false;
        void Keep(Exception error)
        { failed = true; failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
        bool EntryCurrent() => IsCurrentPublication(actor) && ReferenceEquals(entryFrame, _receiptReadIdentity)
            && ReferenceEquals(before, State) && ReferenceEquals(entryValue, _review.ValueIdentity);
        // Inspection restore intentionally has no live source receiver. It must not
        // fabricate one or let its absence block factual receipts/history.
        var checkHostForPresent = restored is null && presentationGuardRequired;
        bool HostCurrent(Func<bool> exactCurrent)
        {
            if (failed || !exactCurrent()) return false;
            if (!checkHostForPresent) return exactCurrent();
            bool admitted;
            try { admitted = presentationCurrent?.Invoke() ?? false; }
            catch (Exception error) { Keep(error); return false; }
            return admitted && !failed && exactCurrent();
        }
        if (!HostCurrent(EntryCurrent)) { failures.ThrowIfFailed(); return null; }
        LastApprovalOperation = null; // The original pending Task, not this view cache, retains its old invocation.
        var frame = _review.Begin(this); _receiptReadIdentity = frame;
        ReviewState? candidate = null;
        bool OwnsEntryOrCandidate() => ReferenceEquals(frame, _receiptReadIdentity)
            && (ReferenceEquals(before, State) && ReferenceEquals(entryValue, _review.ValueIdentity)
                || candidate is not null && ReferenceEquals(candidate, State));
        bool PureCurrent() => IsCurrentPublication(actor) && _review.IsCurrent(this, frame) && OwnsEntryOrCandidate();
        bool Current() => HostCurrent(PureCurrent);
        bool CandidateCurrent() => candidate is not null && ReferenceEquals(candidate, State)
            && ReferenceEquals(frame, _receiptReadIdentity) && _review.IsCurrent(this, frame) && IsCurrentPublication(actor);
        PresentationHandoff? handoff = null;
        try
        {
            // Current never throws a borrowed host error through the shared port.
            // Raw notifier faults keep that port's close-on-failure semantics.
            // One complete immutable display subtree is rebound before any later named tail can reenter.
            var messageReview = area == "community" ? DescribeMessage(preparation, account.AccountId, attempted) : null;
            var names = new[] { nameof(Display), nameof(History), nameof(HasMoreHistory), nameof(SelectedHistory), nameof(Receipt), nameof(PayloadIdentity), nameof(Summary), nameof(Arguments), nameof(Context), nameof(IsOpen), nameof(CanApprove), nameof(CurrentMessageReview), nameof(CanApproveCurrentAction) };
            var result = _review.TryPublish(this, frame, entry => candidate = entry with
            {
                Prepared = preparation, Area = area, Account = account.AccountId, Idempotency = key, Attempted = attempted,
                MessageGuard = messageApprovalGuard, MessageGuardRequired = messageGuardRequired, OriginalActor = actor,
                PresentationGuardRequired = presentationGuardRequired, PresentationCurrent = presentationCurrent,
                Receipt = receipt, Display = display, IsOpen = true, CanApprove = canApprove, MessageReview = messageReview
            }, names, Current, (entry, next) => entry == next, NotifyReviewChanging, name => NotifyReviewChanged(name, Current));
            if (result is ObservablePublicationResult.Committed or ObservablePublicationResult.Unchanged
                && CandidateCurrent() && Current())
            {
                TryPublishStatus(actor, status, () => CandidateCurrent() && Current());
                // Check caller eligibility first; the final receipt check is pure.
                if (!failed && Current() && CandidateCurrent()) handoff = new(this, frame, candidate!, actor);
            }
        }
        catch (Exception error) { Keep(error); }
        if (handoff is null && checkHostForPresent && OwnsEntryOrCandidate())
            failures.Attempt(ClearPrivateContext); // No arbitrary post-callback root adoption; never retire B.
        failures.ThrowIfFailed();
        return handoff;
    }
    // Actual clicked preparation and original asynchronous producer facts. This bounded
    // latest operation is not part of the portable journal or a source of server authority.
    internal sealed class ApprovalOperation(ReadPublication read, object frame, PreparedActionDto preparation,
        string area, Guid account, Guid key, bool guardRequired, Func<PreparedMessageReview, bool>? guard,
        Func<CancellationToken, Task>? journal, bool presentationGuardRequired, Func<bool>? presentationCurrent)
    {
        internal ReadPublication Read { get; } = read;
        internal object Frame { get; } = frame;
        internal PreparedActionDto Preparation { get; } = preparation;
        internal string Area { get; } = area;
        internal Guid Account { get; } = account;
        internal Guid Key { get; } = key;
        internal bool GuardRequired { get; } = guardRequired;
        internal Func<PreparedMessageReview, bool>? Guard { get; } = guard;
        internal Func<CancellationToken, Task>? Journal { get; } = journal;
        internal bool PresentationGuardRequired { get; } = presentationGuardRequired;
        internal Func<bool>? PresentationCurrent { get; } = presentationCurrent;
        internal Task? ActualFullTask { get; set; }
        internal Task? JournalTask { get; set; }
        internal Task? JournalRetirementTask { get; set; }
        internal Task<ActionReceiptDto>? SendTask { get; set; }
        internal ActionReceiptDto? ReturnedReceipt { get; set; }
        internal bool ResponseReturned { get; set; }
        internal bool ReceiptValidated { get; set; }
        internal bool TransportEntered { get; set; }
        internal Exception? GuardFailure { get; set; }
        internal Exception? JournalFailure { get; set; }
        internal Exception? TransportFailure { get; set; }
        internal Exception? PresentationFailure { get; set; }
        internal Exception? FirstFailure { get; set; }
    }
    internal ApprovalOperation? LastApprovalOperation { get; private set; }
    private bool OriginalApprovalAdmitted(ApprovalOperation work)
    {
        if (!work.Read.Current || !_review.IsCurrent(this, work.Frame) || Session.IsChangingContext || work.Account != Session.Account?.AccountId
            || work.Preparation.OwnerProfileId != Session.CurrentProfile?.Id || work.Preparation.ExpiresAtUtc <= DateTimeOffset.UtcNow) return false;
        if (work.GuardRequired)
        {
            var identity = work.Area == "community" ? DescribeMessage(work.Preparation, work.Account, _attempted) : null;
            if (identity is null || work.Guard is null) return false;
            bool admitted;
            try { admitted = work.Guard(identity); }
            catch (Exception error) { work.GuardFailure ??= error; work.FirstFailure ??= error; return false; }
            if (!admitted || !work.Read.Current || !_review.IsCurrent(this, work.Frame)) return false;
        }
        // A domain callback may retire the original caller without replacing Review.State.
        // Source eligibility therefore runs last; known post-send facts never call this predicate.
        if (work.PresentationGuardRequired)
        {
            if (work.PresentationCurrent is null) return false;
            bool current;
            try { current = work.PresentationCurrent(); }
            catch (Exception error) { work.GuardFailure ??= error; work.FirstFailure ??= error; return false; }
            if (!current) return false;
        }
        return work.Read.Current && _review.IsCurrent(this, work.Frame) && !Session.IsChangingContext
            && work.Account == Session.Account?.AccountId && work.Preparation.OwnerProfileId == Session.CurrentProfile?.Id
            && work.Preparation.ExpiresAtUtc > DateTimeOffset.UtcNow;
    }
    [RelayCommand(CanExecute = nameof(CanApproveCurrentAction))] private Task ApproveAsync()
    {
        if (IsDisposed || IsBusy || !IsOpen || !CanApprove || _attempted || _prepared is not { } preparation || _account is not { } account)
            return Task.CompletedTask;
        var read = CaptureRead(nameof(IsOpen), nameof(CanApprove), nameof(Receipt), nameof(Summary), nameof(Arguments), nameof(Context), nameof(PayloadIdentity));
        var work = new ApprovalOperation(read, _receiptReadIdentity, preparation, _area, account, _idempotency,
            _messageGuardRequired, _messageApprovalGuard, PersistBeforeEffectAsync,
            State.PresentationGuardRequired, State.PresentationCurrent);
        read.TargetCurrent = () => ReferenceEquals(work.Frame, _receiptReadIdentity) && ReferenceEquals(work.Preparation, _prepared)
            && work.Area == _area && work.Account == _account && work.Key == _idempotency
            && work.GuardRequired == _messageGuardRequired && ReferenceEquals(work.Guard, _messageApprovalGuard)
            && work.PresentationGuardRequired == State.PresentationGuardRequired
            && ReferenceEquals(work.PresentationCurrent, State.PresentationCurrent);
        LastApprovalOperation = work; // Capture before the first borrowed host predicate or Busy notification.
        if (!OriginalApprovalAdmitted(work)) return Task.CompletedTask;
        var actual = StartRead(read, (current, client, ct) => ApproveOriginalAsync(work, current, client, ct), authenticated: true,
            presentationFailureStatus: () => work.ResponseReturned
                ? Aquavelle.UI.Localization.AppText.Get("ui.operation.response.received.presentation.failed")
                : work.TransportFailure is not null
                    ? Aquavelle.UI.Localization.AppText.Get("ui.the.outcome.is.unknown.approval.will.not.be.resent.automatically")
                    : work.JournalFailure is not null
                        ? Aquavelle.UI.Localization.AppText.Get("ui.action.recovery.could.not.be.saved.nothing.was.sent.keep") : null);
        work.ActualFullTask = actual; return actual;
    }
    private async Task ApproveOriginalAsync(ApprovalOperation work, ReadPublication current, Aquavelle.Platform.Client.PlatformClient client, CancellationToken ct)
    {
        try
        {
            if (!OriginalApprovalAdmitted(work)) return;
            if (!PublishReview(current, entry => entry with
            {
                Attempted = true,
                CanApprove = false,
                MessageReview = entry.Area == "community" && entry.Prepared is { } preparation && entry.Account is { } account
                    ? DescribeMessage(preparation, account, true) : null
            }, nameof(CanApprove))) return;
            current.Notify(nameof(CurrentMessageReview));
            // Await the exact captured encrypted journal before entering any effect request.
            try
            {
                var original = (work.Journal ?? throw new InvalidOperationException(Aquavelle.UI.Localization.AppText.Get("ui.private.action.recovery.is.unavailable.approval.was.not.sent")))(ct);
                work.JournalTask = original; await original;
                ct.ThrowIfCancellationRequested();
            }
            catch (Exception error)
            {
                work.JournalFailure ??= error; work.FirstFailure ??= error;
                if (ct.IsCancellationRequested || !current.Current) return;
                try
                {
                    var admitted = work.Preparation.ExpiresAtUtc > DateTimeOffset.UtcNow;
                    if (!PublishReview(current, entry => entry with
                    {
                        Attempted = false,
                        CanApprove = admitted,
                        MessageReview = entry.Area == "community" && entry.Prepared is { } preparation && entry.Account is { } account
                            ? DescribeMessage(preparation, account, false) : null
                    }, nameof(CanApprove))) return;
                    current.Notify(nameof(CurrentMessageReview));
                    current.Status(Aquavelle.UI.Localization.AppText.Get("ui.action.recovery.could.not.be.saved.nothing.was.sent.keep"));
                }
                catch (Exception failure) when (ReadPublication.IsPresentationFailure(failure))
                { throw ReadPublication.MarkPresentationFailure(new AggregateException(error, ReadPublication.UnwrapPresentationFailure(failure))); }
                return;
            }
            current.Check();
            // No request has entered. Re-evaluate only the original host guard/context after its original journal returns.
            if (!OriginalApprovalAdmitted(work))
            { await RetireUnsentApprovalAsync(work, current, ct); return; }
            var path = $"api/v1/{work.Area}/actions/{work.Preparation.Id:D}/execute";
            var approval = new ApprovalRequest(work.Preparation.ApprovalToken, work.Key);
            current.Status(Aquavelle.UI.Localization.AppText.Get("ui.sending.approval.if.the.response.is.lost.check.the.receipt"));
            if (!OriginalApprovalAdmitted(work))
            { await RetireUnsentApprovalAsync(work, current, ct); return; }
            ActionReceiptDto receipt;
            current.Check();
            try
            {
                work.TransportEntered = true;
                var actual = client.SendAsync<ActionReceiptDto>(HttpMethod.Post, path, approval, ct);
                work.SendTask = actual; receipt = await actual;
                work.ReturnedReceipt = receipt; work.ResponseReturned = true; // Before cancellation, validation or borrowed UI.
            }
            catch (Exception error)
            {
                work.TransportFailure ??= error; work.FirstFailure ??= error;
                if (!ct.IsCancellationRequested && current.Current)
                {
                    var unknown = new ActionReceiptDto { ActionId = work.Preparation.Id, Status = "unknown", Message = Aquavelle.UI.Localization.AppText.Get("ui.the.outcome.is.unknown.approval.will.not.be.resent.automatically") };
                    try { if (!PublishReview(current, entry => entry with { Receipt = unknown }, nameof(Receipt))) return; current.Status(unknown.Message); }
                    catch (Exception failure) when (ReadPublication.IsPresentationFailure(failure))
                    { throw ReadPublication.MarkPresentationFailure(new AggregateException(error, ReadPublication.UnwrapPresentationFailure(failure))); }
                }
                return;
            }
            try { ValidateReceipt(receipt, work.Preparation.Id); work.ReceiptValidated = true; }
            catch (Exception error) { work.FirstFailure ??= error; throw; }
            current.Check(); // A stopped view retains the actual return in work, without a late UI publication.
            if (!PublishReview(current, entry => entry with { Receipt = receipt }, nameof(Receipt))) return;
            current.Status(receipt.Message);
            if (receipt.Status == "succeeded" && Completed is { } completed)
            {
                var failures = new Innvt.Framework.Avalonia.Presentation.PresentationCleanup();
                foreach (EventHandler handler in completed.GetInvocationList())
                {
                    if (!current.Current) break;
                    failures.Attempt(() => handler(this, EventArgs.Empty));
                }
                try { failures.ThrowIfFailed(); }
                catch (Exception error) { throw ReadPublication.MarkPresentationFailure(error); }
            }
        }
        catch (Exception error) when (ReadPublication.IsPresentationFailure(error))
        {
            work.PresentationFailure ??= ReadPublication.UnwrapPresentationFailure(error);
            work.FirstFailure ??= work.PresentationFailure; throw;
        }
    }
    private async Task RetireUnsentApprovalAsync(ApprovalOperation work, ReadPublication current, CancellationToken ct)
    {
        current.Check();
        if (!PublishReview(current, entry => entry with
        {
            Attempted = false,
            CanApprove = false,
            MessageReview = entry.Area == "community" && entry.Prepared is { } preparation && entry.Account is { } account
                ? DescribeMessage(preparation, account, false) : null
        }, nameof(CanApprove))) return;
        current.Notify(nameof(CurrentMessageReview));
        current.Status(Aquavelle.UI.Localization.AppText.Get("ui.the.context.changed.or.approval.expired.prepare.the.action.again"));
        try
        {
            var original = work.Journal!(ct); work.JournalRetirementTask = original; await original;
        }
        catch (Exception error)
        {
            work.JournalFailure ??= error; work.FirstFailure ??= error;
            if (!ct.IsCancellationRequested && current.Current)
                try { current.Status(Aquavelle.UI.Localization.AppText.Get("ui.action.recovery.could.not.be.saved.nothing.was.sent.keep")); }
                catch (Exception failure) when (ReadPublication.IsPresentationFailure(failure))
                { throw ReadPublication.MarkPresentationFailure(new AggregateException(error, ReadPublication.UnwrapPresentationFailure(failure))); }
        }
        // The previous durable attempted record remains conservative if retirement failed.
    }
    [RelayCommand] private Task CheckReceiptAsync()
    {
        if (IsDisposed) return Task.CompletedTask;
        var read = CaptureReviewRead(nameof(Receipt));
        var preparation = _prepared; var area = _area; var account = _account;
        var key = _idempotency; var attempted = _attempted; var identity = _receiptReadIdentity;
        var rootCurrent = read.TargetCurrent;
        read.TargetCurrent = () => (rootCurrent?.Invoke() ?? true) && ReferenceEquals(identity, _receiptReadIdentity) && ReferenceEquals(preparation, _prepared)
            && area == _area && account == _account && key == _idempotency && attempted == _attempted;
        return StartRead(read, async (current, client, ct) =>
        {
            if (preparation is null || !attempted) return;
            var receipt = await client.GetAsync<ActionReceiptDto>($"api/v1/{area}/actions/{preparation.Id:D}/receipt", ct);
            current.Check(); ValidateReceipt(receipt, preparation.Id);
            if (!PublishReview(current, entry => entry with { Receipt = receipt }, nameof(Receipt))) return; current.Status(receipt.Message);
            if (receipt.Status == "succeeded" && Completed is { } completed)
                foreach (EventHandler handler in completed.GetInvocationList()) current.Step(() => handler(this, EventArgs.Empty));
        }, authenticated: true);
    }
    [RelayCommand] private void Close()
    {
        if (IsDisposed) return;
        if (_attempted && Receipt?.Status is null or "unknown" or "pending")
        { Status = Aquavelle.UI.Localization.AppText.Get("ui.check.the.uncertain.receipt.before.closing.this.review.or.preparing"); return; }
        ClearPrivateContext();
    }
    public override JsonObject CaptureDraft()
    {
        var original = State;
        return new()
        {
            ["version"] = 1, ["preparation"] = JsonSerializer.SerializeToNode(original.Prepared, DraftJsonContext.Default.PreparedActionDto),
            ["receipt"] = JsonSerializer.SerializeToNode(original.Receipt, DraftJsonContext.Default.ActionReceiptDto),
            ["area"] = original.Area, ["account"] = original.Account?.ToString(), ["idempotency"] = original.Idempotency.ToString(),
            ["attempted"] = original.Attempted, ["isOpen"] = original.IsOpen, ["messageGuardRequired"] = original.MessageGuardRequired,
            ["presentationGuardRequired"] = original.PresentationGuardRequired
        };
    }
    public override void RestoreDraft(JsonObject draft)
    {
        if (IsDisposed) return;
        var originalActor = CapturePublication();
        if (draft["version"]?.GetValue<int>() != 1) throw new InvalidDataException(Aquavelle.UI.Localization.AppText.Get("ui.this.action.review.needs.a.newer.app"));
        var prepared = draft["preparation"]?.Deserialize(DraftJsonContext.Default.PreparedActionDto);
        if (prepared is null || draft["isOpen"]?.GetValue<bool>() != true) return;
        if (!Guid.TryParse(draft["account"]?.GetValue<string>(), out var account) || account != (originalActor.Account as AccountDto)?.AccountId)
            throw new InvalidDataException(Aquavelle.UI.Localization.AppText.Get("ui.this.review.belongs.to.another.account"));
        if (!Guid.TryParse(draft["idempotency"]?.GetValue<string>(), out var idempotency) || idempotency == Guid.Empty)
            throw new InvalidDataException(Aquavelle.UI.Localization.AppText.Get("ui.the.review.has.no.valid.effect.identity"));
        var receipt = draft["receipt"]?.Deserialize(DraftJsonContext.Default.ActionReceiptDto);
        if (receipt is not null) ValidateReceipt(receipt, prepared.Id);
        var attempted = draft["attempted"]?.GetValue<bool>() ?? false;
        // Old community message journals contain no Grove/Ask provenance. An absent
        // discriminator needs fresh explicit presentation; current Ask writes false.
        var area = draft["area"]?.GetValue<string>() ?? "";
        var messageGuardRequired = draft["messageGuardRequired"]?.GetValue<bool>()
            ?? (area == "community" && prepared.CapabilityId is "community.message.send" or "community.message.context.send" or "community.message.project-summary.send");
        var presentationGuardRequired = draft["presentationGuardRequired"]?.GetValue<bool>() ?? true;
        _ = PresentCore(area, prepared, null, messageGuardRequired, new(idempotency, attempted, receipt), originalActor,
            presentationGuardRequired: presentationGuardRequired);
    }
    protected override void RetirePrivatePresentation()
    {
        LastApprovalOperation = null; // Original pending Task/holder custody is unchanged.
        if (_review is null) return;
        var cleanup = new Innvt.Framework.Avalonia.Presentation.PresentationCleanup();
        cleanup.Attempt(() =>
        {
            try
            {
                _receiptReadIdentity = _review.Retire(this, new ReviewState());
                _retiredReviewFrame = _receiptReadIdentity; _retiredReviewValueIdentity = _review.ValueIdentity;
            }
            catch (Exception first)
            {
                var failures = new Innvt.Framework.Avalonia.Presentation.PresentationCleanup(first);
                failures.Attempt(() =>
                {
                    _receiptReadIdentity = _review.Retire(this);
                    _retiredReviewFrame = _receiptReadIdentity; _retiredReviewValueIdentity = _review.ValueIdentity;
                });
                failures.ThrowIfFailed();
            }
        });
        cleanup.ThrowIfFailed();
    }
    protected override void RetireContextPresentation() => RetireHistoryPresentation();
    public override void ClearPrivateContext()
    {
        var failures = new Innvt.Framework.Avalonia.Presentation.PresentationCleanup();
        var inherited = HasPendingContextClear; // Sample genuine parent custody before it is consumed below.
        if (!inherited) { failures.Attempt(RetirePrivatePresentation); failures.Attempt(RetireHistoryPresentation); }
        // A base-owned late clear belongs to its actual earlier pure retirement, never
        // to a newer root opened by previous.Cancel or a later explicit callback.
        var identity = _retiredReviewFrame; var value = _retiredReviewValueIdentity;
        var clear = BeginReadRetirement(); // Join the actual child even when its root is obsolete.
        clear.TargetCurrent = () => identity is not null && ReferenceEquals(identity, _receiptReadIdentity)
            && _review.IsCurrentValue(this, value);
        foreach (var property in new[] { nameof(Display), nameof(HistoryPresentation), nameof(History), nameof(IsOpen), nameof(CanApprove), nameof(HasMoreHistory), nameof(Summary),
            nameof(Arguments), nameof(Context), nameof(PayloadIdentity), nameof(Receipt), nameof(SelectedHistory), nameof(CurrentMessageReview), nameof(CanApproveCurrentAction) })
            clear.Notify(property); // Retirement emits Changed only; never a false Changing after backing commit.
        clear.Step(ApproveCommand.NotifyCanExecuteChanged); failures.Attempt(clear.ThrowIfFailed); failures.ThrowIfFailed();
    }
    private static void ValidateReceipt(ActionReceiptDto receipt, Guid action)
    { if (receipt.ActionId != action) throw new InvalidDataException(Aquavelle.UI.Localization.AppText.Get("ui.the.returned.receipt.does.not.identify.this.exact.action.no.effect.will.be")); }
}

public sealed record ActionHistoryItem(string Area, ActionReceiptDto Receipt);

public sealed record PreparedMessageReview(Guid ActionId, Guid AccountId, Guid OwnerProfileId,
    Guid RecipientProfileId, string Body, string Language, string PayloadSha256,
    DateTimeOffset ExpiresAtUtc, bool HasBeenAttempted)
{
    public PublishedDiscussionContextDto? DiscussionContext { get; init; }
    public ProjectDiscussionScopeDto? ProjectDiscussion { get; init; }
}

#pragma warning restore MVVMTK0034
