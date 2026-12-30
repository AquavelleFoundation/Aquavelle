// SPDX-License-Identifier: MPL-2.0
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows.Input;
using Avalonia.Controls.Templates;
using Avalonia.Threading;
using Aquavelle.Platform.Client;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Localization;
using Innvt.Framework.Avalonia.Presentation;
using Innvt.Framework.Modules.Chat;
using Innvt.Framework.Core.Layout;

namespace Aquavelle.UI.Features.Community;

/// <summary>View-owned presentation only. The borrowed Grove VM owns drafts, requests and review authority.</summary>
public sealed class GroveChatPresentation : IChatPresentation, IDisposable
{
    private readonly CommunityViewModel owner;
    private readonly AppLocaleService locale;
    private readonly Func<bool, bool>? shellCommandAdmitted;
    private readonly PresentationSubscriptions subscriptions = new();
    // The three source collections may hand over at private retirement. Each removal owns
    // the exact instance acquired, never the current value of a borrowed getter.
    private readonly PresentationSubscriptions?[] rowSubscriptions = new PresentationSubscriptions?[3];
    private readonly INotifyCollectionChanged?[] rowTargets = new INotifyCollectionChanged?[3];
    private readonly GroveRows<IChatConversationPresentation> conversations = new();
    private readonly GroveRows<IChatMessagePresentation> messages = new();
    private Scope? scope;
    private object revision = new();
    private bool updating;
    private bool requested;
    private bool disposed;
    private bool attachStarted;
    private bool attached;
    private bool acquiring;
    private bool cleanupHeld;
    private ChatText text = new("", "", "", "", "", "", "", "", "", "");
    private ChatViewMode mode;
    private bool layoutReady;
    private double controlsMaximumHeight;

    public GroveChatPresentation(CommunityViewModel owner, AppLocaleService locale, ChatPresentationTemplates templates,
        Func<bool, bool>? isShellCommandAdmitted = null)
    {
        // No external event accessor or projection runs until the view owns this closed instance.
        this.owner = owner; this.locale = locale; Templates = templates; shellCommandAdmitted = isShellCommandAdmitted;
    }

    internal bool IsShellCommandAdmitted(bool forExecute) => shellCommandAdmitted is null || shellCommandAdmitted(forExecute);

    internal void NotifyShellAdmissionChanged()
    {
        if (disposed || !attached) return;
        PropertyChanged?.Invoke(this, new(nameof(CanSend)));
        PropertyChanged?.Invoke(this, new(nameof(CanSelectConversation)));
        scope?.Composer.Notify();
        scope?.Select.Raise();
        scope?.OpenHistory.Raise();
    }

    internal void Attach()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (attachStarted || disposed) throw new InvalidOperationException(AppText.Get("ui.community.presentation.unavailable"));
        attachStarted = true; acquiring = true;
        try
        {
            subscriptions.Begin();
            if (!subscriptions.TryAdd(() => owner.PropertyChanged += Changed, () => owner.PropertyChanged -= Changed) ||
                !subscriptions.TryAdd(() => owner.Session.PropertyChanged += Changed, () => owner.Session.PropertyChanged -= Changed) ||
                !subscriptions.TryAdd(() => owner.People.PropertyChanged += Changed, () => owner.People.PropertyChanged -= Changed) ||
                !subscriptions.TryAdd(() => owner.Review.PropertyChanged += Changed, () => owner.Review.PropertyChanged -= Changed) ||
                !subscriptions.TryAdd(() => locale.Changed += LocaleChanged, () => locale.Changed -= LocaleChanged))
                throw new InvalidOperationException(AppText.Get("ui.community.presentation.unavailable"));
            RebindRows();
            if (disposed) throw new InvalidOperationException(AppText.Get("ui.community.presentation.unavailable"));
            text = Labels(); attached = true;
            Refresh();
        }
        catch (Exception error)
        {
            disposed = true; attached = false; scope = null; revision = new();
            var cleanup = new PresentationCleanup(error); var failures = cleanup.FailureCount;
            cleanup.Attempt(Close); ClearRows(cleanup); subscriptions.Clear(cleanup);
            cleanupHeld |= cleanup.FailureCount > failures || subscriptions.IsCleanupHeld || RowsCleanupHeld;
            cleanup.ThrowIfFailed();
            throw;
        }
        finally { acquiring = false; }
    }

    // Acquisition is a host lifetime witness, not a second subscription/removal policy.
    internal bool CanReleaseClosed => disposed && !acquiring && !updating && !cleanupHeld && !subscriptions.IsCleanupHeld && !RowsCleanupHeld;

    public event PropertyChangedEventHandler? PropertyChanged;
    public ChatPresentationTemplates Templates { get; }
    public ChatTextRenderingMode TextRenderingMode => ChatTextRenderingMode.HostTemplates;
    public ChatText Text => text;
    public IReadOnlyList<IChatConversationPresentation> Conversations => conversations;
    public IReadOnlyList<IChatMessagePresentation> Messages => messages;
    public IChatConversationPresentation? SelectedConversation => IsAdmitted
        ? conversations.OfType<GroveConversationRow>().FirstOrDefault(row => row.Source.ProfileId == owner.Conversation?.ProfileId) : null;
    // The full custom composer owns raw text. The shared default editor never receives it.
    public string DraftText { get => ""; set { } }
    public int MaximumDraftCharacters => ChatPresentationLimits.DraftCharacters;
    public bool IsAdmitted => scope is { } current && Current(current);
    public object? PresentationScope => IsAdmitted ? scope : null;
    public bool IsAvailable => IsAdmitted;
    public bool IsBusy => IsAdmitted && (owner.IsBusy || owner.Review.IsBusy || owner.Session.IsBusy);
    public bool CanSend => Composer?.PrepareCommand.CanExecute(null) == true;
    public bool CanCancel => false;
    public bool CanSelectConversation => IsAdmitted && !IsBusy && IsShellCommandAdmitted(forExecute: false);
    public ICommand? SendCommand => Composer?.PrepareCommand;
    public ICommand? CancelCommand => null;
    public ICommand? SelectConversationCommand => scope?.Select;
    public ICommand? OpenHistoryCommand => scope?.OpenHistory;
    public GroveComposer? Composer => IsAdmitted ? scope?.Composer : null;
    public ChatViewMode Mode => mode;
    public string StatusText => IsAdmitted ? owner.Status : "";
    public string ErrorText => "";
    public string AdmissionText => AppText.Get("ui.messaging.depends.on.consent.and.age.guardian.policy.drafts.are");
    public string DisclosureText => AppText.Get("ui.community.message.receipt.boundary");

    private ChatText Labels() => new(AppText.Get("ui.consent.based.messages"),
        AppText.Get("ui.previous.conversations"), AppText.Get("ui.community.messages"),
        AppText.Get("ui.private.message.draft"), "", AppText.Get("ui.review.message"),
        AppText.Get("cancel"), "", "", AppText.Get("ui.community.presentation.unavailable"),
        AppText.Get("ui.previous.conversations"));

    internal bool Current(Scope expected) => attached && layoutReady && !disposed && owner.IsPresentationAlive && owner.Session.IsContextReady && !owner.Session.IsChangingContext &&
        ReferenceEquals(scope, expected) && expected.Stamp.Matches(owner, locale);
    internal CommunityViewModel Owner => owner;
    internal string Value(Scope expected, Func<string> value) => Current(expected) ? value() : "";

    private bool RowsCleanupHeld => rowSubscriptions.Any(item => item?.IsCleanupHeld == true);
    private INotifyCollectionChanged CurrentRows(int index) => index switch
    { 0 => owner.Conversations, 1 => owner.Messages, 2 => owner.People.People, _ => throw new ArgumentOutOfRangeException(nameof(index)) };
    private void RebindRows()
    {
        for (var index = 0; index < rowSubscriptions.Length; index++)
        {
            if (disposed) return;
            var target = CurrentRows(index);
            if (ReferenceEquals(rowTargets[index], target)) continue;
            if (rowSubscriptions[index] is { } previous)
            {
                var failures = new PresentationCleanup(); previous.Clear(failures);
                cleanupHeld |= previous.IsCleanupHeld;
                failures.ThrowIfFailed();
                if (previous.IsCleanupHeld) throw new InvalidOperationException(AppText.Get("ui.community.presentation.unavailable"));
            }
            var acquired = new PresentationSubscriptions(); acquired.Begin();
            rowSubscriptions[index] = acquired; rowTargets[index] = target;
            // Capture the exact target in both accessors. Failed acquisition remains owned.
            if (!acquired.TryAdd(() => target.CollectionChanged += RowsChanged, () => target.CollectionChanged -= RowsChanged))
                throw new InvalidOperationException(AppText.Get("ui.community.presentation.unavailable"));
        }
    }
    private void ClearRows(PresentationCleanup failures, bool retry = false)
    {
        for (var index = 0; index < rowSubscriptions.Length; index++)
        {
            if (rowSubscriptions[index] is not { } acquired) continue;
            if (retry) failures.Attempt(() => acquired.RetryCleanup(failures));
            else failures.Attempt(() => acquired.Clear(failures));
            if (!acquired.IsCleanupHeld && ReferenceEquals(rowSubscriptions[index], acquired))
            { rowSubscriptions[index] = null; rowTargets[index] = null; }
        }
    }
    private void Changed(object? sender, PropertyChangedEventArgs args)
    {
        if (disposed) return;
        try
        {
            // A preceding subscriber may have thrown before the handover notification reached us.
            // Every subsequent real owner notification rechecks the three exact targets.
            RebindRows();
        }
        catch (Exception error)
        {
            disposed = true; attached = false; scope = null; revision = new();
            var failures = new PresentationCleanup(error); var before = failures.FailureCount;
            failures.Attempt(Close); ClearRows(failures); subscriptions.Clear(failures);
            cleanupHeld |= failures.FailureCount > before || RowsCleanupHeld || subscriptions.IsCleanupHeld;
            failures.ThrowIfFailed(); throw;
        }
        Refresh(); // retain the existing recoverable projection-failure policy
    }
    private void RowsChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        if (!attached || disposed) return;
        for (var index = 0; index < rowTargets.Length; index++)
            if (ReferenceEquals(sender, rowTargets[index]) && ReferenceEquals(sender, CurrentRows(index)))
            { Refresh(); return; }
    }
    private void LocaleChanged(object? sender, EventArgs args) { scope = null; Changed(sender, new(null)); }

    private void Refresh()
    {
        Dispatcher.UIThread.VerifyAccess(); revision = new(); requested = true;
        if (!attached || disposed || updating) return;
        updating = true;
        try
        {
            for (var pass = 0; pass < 2 && requested; pass++)
            {
                requested = false; var expected = revision; text = Labels();
                var stamp = layoutReady ? Stamp.Capture(owner, locale) : null;
                if (stamp is null) { Close(); if (!ReferenceEquals(expected, revision)) requested = true; continue; }
                if (scope is null || !scope.Stamp.Same(stamp))
                {
                    Close();
                    if (disposed || !ReferenceEquals(expected, revision)) { requested = true; continue; }
                    scope = new(this, stamp); mode = ChatViewMode.Conversation;
                }
                var active = scope;
                if (!Current(active)) { Close(); continue; }
                var nextConversations = owner.Conversations.Select(source =>
                    conversations.OfType<GroveConversationRow>().FirstOrDefault(row => row.InScope(active) && ReferenceEquals(row.Source, source))
                    ?? new GroveConversationRow(this, active, source)).Cast<IChatConversationPresentation>().ToArray();
                var nextMessages = owner.HasCurrentMessageWindow ? owner.Messages.Select(source =>
                    messages.OfType<GroveMessageRow>().FirstOrDefault(row => row.InScope(active) && ReferenceEquals(row.Source, source))
                    ?? new GroveMessageRow(this, active, source)).Cast<IChatMessagePresentation>().ToArray() : [];
                if (nextConversations.Length > ChatPresentationLimits.Conversations || nextMessages.Length > ChatPresentationLimits.Messages)
                { Close(); continue; }
                conversations.Publish(nextConversations);
                if (disposed || !Current(active) || !ReferenceEquals(expected, revision)) { requested = true; continue; }
                messages.Publish(nextMessages);
                if (disposed || !Current(active) || !ReferenceEquals(expected, revision)) { requested = true; continue; }
                active.Composer.RefreshPeople();
                Notify();
                if (!ReferenceEquals(expected, revision)) requested = true;
            }
            // A callback that continually changes custody cannot reopen a partial publication.
            if (requested) Close();
        }
        catch (Exception error)
        {
            scope = null; revision = new();
            var cleanup = new PresentationCleanup(error);
            cleanup.Attempt(() => conversations.Publish([])); cleanup.Attempt(() => messages.Publish([])); cleanup.Attempt(Notify);
            cleanup.ThrowIfFailed(); throw;
        }
        finally { updating = false; }
    }

    private void Close()
    {
        scope = null; mode = ChatViewMode.Conversation;
        var cleanup = new PresentationCleanup();
        cleanup.Attempt(() => conversations.Publish([])); cleanup.Attempt(() => messages.Publish([])); cleanup.Attempt(Notify);
        cleanup.ThrowIfFailed();
    }
    private void Notify()
    {
        PropertyChanged?.Invoke(this, new(null));
        scope?.Composer.Notify(); scope?.Select.Raise(); scope?.OpenHistory.Raise();
    }
    public void Dispose()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (disposed) return;
        disposed = true; attached = false; scope = null; revision = new();
        var cleanup = new PresentationCleanup();
        cleanup.Attempt(Close); ClearRows(cleanup); subscriptions.Clear(cleanup);
        cleanupHeld |= cleanup.FailureCount != 0 || subscriptions.IsCleanupHeld || RowsCleanupHeld;
        cleanup.ThrowIfFailed();
        // Only our subscriptions/projections are retired. Never dispose or cancel the borrowed VM.
    }

    internal void RetryCleanup(PresentationCleanup cleanup)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!disposed || acquiring || updating) throw new InvalidOperationException(AppText.Get("ui.community.presentation.unavailable"));
        var failures = cleanup.FailureCount;
        cleanup.Attempt(Close);
        ClearRows(cleanup, retry: true);
        cleanup.Attempt(() => subscriptions.RetryCleanup(cleanup));
        cleanupHeld = cleanup.FailureCount > failures || subscriptions.IsCleanupHeld || RowsCleanupHeld;
    }

    internal sealed class Scope
    {
        public Stamp Stamp { get; }
        public GroveComposer Composer { get; }
        public GroveCommand Select { get; }
        public GroveCommand OpenHistory { get; }
        public Scope(GroveChatPresentation adapter, Stamp stamp)
        {
            Stamp = stamp; Composer = new(adapter, this);
            Select = new(adapter, this, () => adapter.owner.SelectConversationCommand,
                parameter => parameter is GroveConversationRow row && row.InScope(this) &&
                    adapter.conversations.Contains(row) && adapter.owner.Conversations.Any(item => ReferenceEquals(item, row.Source)),
                parameter => ((GroveConversationRow)parameter!).Source, after: parameter =>
                { if (parameter is GroveConversationRow row && adapter.owner.Conversation?.ProfileId == row.Source.ProfileId) adapter.ReturnToConversation(this); });
            OpenHistory = new(adapter, this, () => null, _ => true, local: () =>
            { adapter.mode = ChatViewMode.ConversationHistory; adapter.Notify(); });
        }
    }

    internal sealed record Stamp(Guid Account, ProfileDto Profile, PlatformClient Client, long Context,
        FamilyPolicyDto Policy, string AgeBand, bool GuardianManaged, bool EmailVerified,
        string[] Permissions, Guid? Peer, string UiLanguage, string ContentLanguage,
        object PrivateInput, object RecipientInput, object ConversationRows, object MessageRows, object PeopleRows)
    {
        public static Stamp? Capture(CommunityViewModel owner, AppLocaleService locale)
        {
            var session = owner.Session;
            if (owner.PrivatePresentationInput is not { } privateInput || owner.People.SelectedPresentationInput is not { } recipientInput ||
                !owner.IsPresentationAlive || !session.IsContextReady || session.IsChangingContext || session.Account is not { } account ||
                session.CurrentProfile is not { } profile || session.Client is not { } client ||
                account.FamilyPolicy.IsMinor || !account.FamilyPolicy.CanMessage) return null;
            return new(account.AccountId, profile, client, session.ContextVersion, account.FamilyPolicy,
                account.AgeBand, account.GuardianManaged, account.EmailVerified,
                account.Permissions.Order(StringComparer.Ordinal).ToArray(), owner.Conversation?.ProfileId ?? owner.People.Selected?.Id,
                locale.Preferences.UiLanguage, locale.Preferences.ContentLanguage,
                privateInput, recipientInput, owner.Conversations, owner.Messages, owner.People.People);
        }
        public bool Same(Stamp other) => Account == other.Account && Profile == other.Profile &&
            ReferenceEquals(Client, other.Client) && Context == other.Context && Policy == other.Policy &&
            AgeBand == other.AgeBand && GuardianManaged == other.GuardianManaged && EmailVerified == other.EmailVerified &&
            Permissions.SequenceEqual(other.Permissions, StringComparer.Ordinal) && Peer == other.Peer &&
            UiLanguage == other.UiLanguage && ContentLanguage == other.ContentLanguage
            && ReferenceEquals(PrivateInput, other.PrivateInput) && ReferenceEquals(RecipientInput, other.RecipientInput)
            && ReferenceEquals(ConversationRows, other.ConversationRows) && ReferenceEquals(MessageRows, other.MessageRows)
            && ReferenceEquals(PeopleRows, other.PeopleRows);
        public bool Matches(CommunityViewModel owner, AppLocaleService locale) => Capture(owner, locale) is { } current && Same(current);
    }

    internal double ControlsMaximumHeight => controlsMaximumHeight;
    internal void UpdateLayout(double availableHeight, double appliedFontScale, AdaptiveLayoutBreakpoints? breakpoints)
    {
        Dispatcher.UIThread.VerifyAccess();
        layoutReady = double.IsFinite(availableHeight) && availableHeight > 0 && double.IsFinite(appliedFontScale) && appliedFontScale > 0;
        controlsMaximumHeight = layoutReady ? AdaptiveLayoutPolicy.GetMaximumControlsHeight(availableHeight, appliedFontScale, breakpoints) : 0;
        Refresh();
    }

    internal void ReturnToConversation(Scope expected)
    { if (Current(expected)) { mode = ChatViewMode.Conversation; Notify(); } }
}

// Both windows keep the same observable instance and notify only after a complete bounded projection.
internal sealed class GroveRows<T> : ObservableCollection<T>
{
    public void Publish(IReadOnlyList<T> rows)
    {
        if (Count == rows.Count && this.Select((row, index) => ReferenceEquals(row, rows[index])).All(same => same)) return;
        Items.Clear(); foreach (var row in rows) Items.Add(row);
        OnPropertyChanged(new(nameof(Count))); OnPropertyChanged(new("Item[]"));
        OnCollectionChanged(new(NotifyCollectionChangedAction.Reset));
    }
}

public sealed class GroveCommand : ICommand
{
    private readonly GroveChatPresentation adapter;
    private readonly GroveChatPresentation.Scope scope;
    private readonly Func<ICommand?> source;
    private readonly Func<object?, bool> accepts;
    private readonly Func<object?, object?> parameter;
    private readonly Action? local;
    private readonly Action<object?>? after;
    internal GroveCommand(GroveChatPresentation adapter, GroveChatPresentation.Scope scope, Func<ICommand?> source,
        Func<object?, bool>? accepts = null, Func<object?, object?>? parameter = null, Action? local = null, Action<object?>? after = null)
    { this.adapter = adapter; this.scope = scope; this.source = source; this.accepts = accepts ?? (_ => true); this.parameter = parameter ?? (_ => null); this.local = local; this.after = after; }
    public event EventHandler? CanExecuteChanged;
    public bool CanExecute(object? value)
    {
        if (!adapter.Current(scope) || adapter.IsBusy || !adapter.IsShellCommandAdmitted(forExecute: false) || !accepts(value)) return false;
        var command = source();
        return (local is not null || command?.CanExecute(parameter(value)) == true) &&
            adapter.Current(scope) && !adapter.IsBusy && adapter.IsShellCommandAdmitted(forExecute: false) && accepts(value) && ReferenceEquals(command, source());
    }
    public void Execute(object? value)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!CanExecute(value) || !adapter.IsShellCommandAdmitted(forExecute: true)) return;
        var command = source(); var argument = parameter(value);
        if (!adapter.Current(scope) || adapter.IsBusy || !adapter.IsShellCommandAdmitted(forExecute: false) || !accepts(value)) return;
        if (local is not null) local();
        else if (command is not null && command.CanExecute(argument) && adapter.Current(scope) &&
            !adapter.IsBusy && accepts(value) && ReferenceEquals(command, source()))
        { command.Execute(argument); if (adapter.Current(scope) && accepts(value)) after?.Invoke(value); }
    }
    internal void Raise() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

public sealed class GroveComposer : INotifyPropertyChanged
{
    private readonly GroveChatPresentation adapter;
    private readonly GroveChatPresentation.Scope scope;
    private readonly GroveRows<GrovePersonRow> people = new();
    private readonly GroveCommand[] commands;
    internal GroveComposer(GroveChatPresentation adapter, GroveChatPresentation.Scope scope)
    {
        this.adapter = adapter; this.scope = scope;
        RefreshCommand = Command(() => Owner.LoadConversationsCommand);
        MoreCommand = Command(() => Owner.MoreConversationsCommand);
        ReadCommand = Command(() => Owner.LoadMessagesCommand);
        OlderCommand = Command(() => Owner.OlderMessagesCommand);
        SearchCommand = Command(() => Owner.People.SearchCommand);
        ConsentCommand = Command(() => Owner.GrantMessagingConsentCommand);
        PrepareCommand = Command(() => Owner.PrepareMessageCommand);
        BlockCommand = Command(() => Owner.BlockCommand);
        ReturnCommand = new(adapter, scope, () => null, local: () => adapter.ReturnToConversation(scope));
        commands = [RefreshCommand, MoreCommand, ReadCommand, OlderCommand, SearchCommand, ConsentCommand, PrepareCommand, BlockCommand, ReturnCommand];
    }
    private CommunityViewModel Owner => adapter.Owner;
    private GroveCommand Command(Func<ICommand?> command) => new(adapter, scope, command);
    public event PropertyChangedEventHandler? PropertyChanged;
    public bool IsCurrent => adapter.Current(scope);
    public bool IsEnabled => IsCurrent && !adapter.IsBusy;
    public double ControlsMaximumHeight => IsCurrent ? adapter.ControlsMaximumHeight : 0;
    public bool IsHistory => IsCurrent && adapter.Mode == ChatViewMode.ConversationHistory;
    public string Status => adapter.Value(scope, () => Owner.Status);
    public string PeerName => adapter.Value(scope, () => Owner.Conversation?.DisplayName ?? Owner.People.Selected?.DisplayName ?? "");
    public bool HasMoreConversations => IsCurrent && Owner.HasMoreConversations;
    public bool HasMoreMessages => IsCurrent && Owner.HasCurrentMessageWindow && Owner.HasMoreMessages;
    public string MessageBody { get => adapter.Value(scope, () => Owner.MessageBody); set { if (IsEnabled) Owner.MessageBody = value ?? ""; } }
    public string PeopleQuery { get => adapter.Value(scope, () => Owner.People.Query); set { if (IsEnabled) Owner.People.Query = value ?? ""; } }
    public string PeopleStatus => adapter.Value(scope, () => Owner.People.Status);
    public IReadOnlyList<GrovePersonRow> People => people;
    public GrovePersonRow? SelectedPerson
    {
        get => IsCurrent ? people.FirstOrDefault(row => ReferenceEquals(row.Source, Owner.People.Selected)) : null;
        set
        {
            if (!IsEnabled) return;
            if (value is null) Owner.People.Selected = null;
            else if (value.InScope(scope) && people.Contains(value) &&
                Owner.People.People.Any(row => ReferenceEquals(row, value.Source))) Owner.People.Selected = value.Source;
        }
    }
    public GroveCommand RefreshCommand { get; }
    public GroveCommand MoreCommand { get; }
    public GroveCommand ReadCommand { get; }
    public GroveCommand OlderCommand { get; }
    public GroveCommand SearchCommand { get; }
    public GroveCommand ConsentCommand { get; }
    public GroveCommand PrepareCommand { get; }
    public GroveCommand BlockCommand { get; }
    public GroveCommand ReturnCommand { get; }
    internal void RefreshPeople() => people.Publish(IsCurrent ? Owner.People.People.Select(source =>
        people.FirstOrDefault(row => ReferenceEquals(row.Source, source)) ?? new GrovePersonRow(adapter, scope, source)).ToArray() : []);
    internal void Notify() { PropertyChanged?.Invoke(this, new(null)); foreach (var command in commands) command.Raise(); }
}

public sealed class GroveConversationRow : IChatConversationPresentation
{
    private readonly GroveChatPresentation adapter; private readonly GroveChatPresentation.Scope scope;
    internal GroveConversationRow(GroveChatPresentation adapter, GroveChatPresentation.Scope scope, ConversationDto source)
    { this.adapter = adapter; this.scope = scope; Source = source; }
    internal ConversationDto Source { get; }
    internal bool InScope(GroveChatPresentation.Scope expected) => ReferenceEquals(scope, expected);
    public string Id => adapter.Value(scope, () => Source.ProfileId.ToString("D"));
    public string Title => adapter.Value(scope, () => Source.DisplayName);
    public string DetailText => adapter.Value(scope, () => AppText.Get(Source.ConsentStatus == "granted"
        ? "ui.community.consent.granted" : "ui.community.consent.not.granted"));
    public string? SelectionAccessibleLabel => Title;
}
public sealed class GroveMessageRow : IChatMessagePresentation
{
    private readonly GroveChatPresentation adapter; private readonly GroveChatPresentation.Scope scope;
    internal GroveMessageRow(GroveChatPresentation adapter, GroveChatPresentation.Scope scope, MessageDto source)
    { this.adapter = adapter; this.scope = scope; Source = source; }
    internal MessageDto Source { get; }
    internal bool InScope(GroveChatPresentation.Scope expected) => ReferenceEquals(scope, expected);
    public string Id => adapter.Value(scope, () => Source.Id.ToString("D"));
    public string ContextText => adapter.Value(scope, () => Source.Context is { } context
        ? context.Availability == "available" ? context.Title ?? "" : AppText.Get("ui.discussion.availability." + context.Availability) : "");
    public string SpeakerLabel => "";
    public string Text => adapter.Value(scope, () => Source.Body);
    public string DetailText => adapter.Value(scope, () => AppText.Get(Source.Status == "read"
        ? "ui.community.message.read" : "ui.community.message.available"));
    public ChatMessageRole Role => !adapter.Current(scope) ? ChatMessageRole.Notice : Source.SenderProfileId == scope.Stamp.Profile.Id ? ChatMessageRole.Outgoing : ChatMessageRole.Incoming;
}
public sealed class GrovePersonRow
{
    private readonly GroveChatPresentation adapter; private readonly GroveChatPresentation.Scope scope;
    internal GrovePersonRow(GroveChatPresentation adapter, GroveChatPresentation.Scope scope, ProfileDto source)
    { this.adapter = adapter; this.scope = scope; Source = source; }
    internal ProfileDto Source { get; }
    internal bool InScope(GroveChatPresentation.Scope expected) => ReferenceEquals(scope, expected);
    public string DisplayName => adapter.Value(scope, () => Source.DisplayName);
    public string Bio => adapter.Value(scope, () => Source.Bio);
    public string CountryCode => adapter.Value(scope, () => Source.CountryCode);
    public string Kind => adapter.Value(scope, () => Source.Kind);
}
