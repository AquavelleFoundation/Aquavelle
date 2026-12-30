// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Windows.Input;
using Avalonia.Data;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Aquavelle.UI.Localization;
using Innvt.Framework.Avalonia.Presentation;
using Innvt.Framework.Modules.Chat;
using AdaptiveShell = Innvt.Framework.Avalonia.Controls.AdaptiveShell;

namespace Aquavelle.UI.Features.Community;

public partial class CommunityView : UserControl
{
    private readonly PresentationSubscriptions subscriptions = new();
    private readonly ChatView chat;
    private GroveChatPresentation? presentation;
    private ScrollViewer? viewport;
    private AdaptiveShell? shell;
    private PresentationCommandScope? chatCommandScope;
    private object? chatCommandChange;
    private bool chatCommandScopeComplete;
    private bool attached;
    private bool changing;
    private bool cleanupHeld;
    private object revision = new();

    public CommunityView()
    {
        InitializeComponent();
        chat = this.FindControl<ChatView>("GroveChat") ?? throw new InvalidOperationException(AppText.Get("ui.community.presentation.unavailable"));
        chat.IsVisible = false;
    }

    private Aquavelle.UI.Features.Connected.ActionReviewView? originalReview;
    private Innvt.Framework.Avalonia.Controls.ExplicitTemplatePresenter? ownedReviewPlaceholder;
    internal Aquavelle.UI.Features.Connected.ActionReviewView OwnedReview => originalReview ?? throw new InvalidOperationException("The original Review view was not retained.");
    internal Innvt.Framework.Avalonia.Controls.ExplicitTemplatePresenter ReviewPlaceholder => ownedReviewPlaceholder
        ?? throw new InvalidOperationException("The original Review placeholder was not retained.");
    private Aquavelle.UI.Features.Profile.PeoplePickerView? originalPeople;
    private Innvt.Framework.Avalonia.Controls.ExplicitTemplatePresenter? ownedPeoplePlaceholder;
    internal Aquavelle.UI.Features.Profile.PeoplePickerView OwnedPeople => originalPeople ?? throw new InvalidOperationException("The original People view was not retained.");
    internal Innvt.Framework.Avalonia.Controls.ExplicitTemplatePresenter PeoplePlaceholder => ownedPeoplePlaceholder
        ?? throw new InvalidOperationException("The original People placeholder was not retained.");

    // Called only after actual OwnView/materialization and before this owned instance exposes its source.
    // Raw legacy consumers keep their bindings. Retain every exact receiver before any remover; no retry.
    private BindingExpressionBase?[]? originalCommandBindings;
    internal (Button Target, Func<CommunityViewModel, ICommand?> ReadCommand,
        Func<CommunityViewModel, object?> ReadParameter)[] PrepareOwnedCommandTargets()
    {
        if (DataContext is not null || originalCommandBindings is not null)
            throw new InvalidOperationException("The fixed source has already been exposed or prepared.");
        var targets = GetCommandTargetDeclarations();
        originalCommandBindings = new BindingExpressionBase?[targets.Length];
        for (var i = 0; i < targets.Length; i++)
            originalCommandBindings[i] = BindingOperations.GetBindingExpressionBase(targets[i].Target, Button.CommandProperty)
                ?? throw new InvalidOperationException("The original command binding was not received.");
        originalReview = this.FindControl<Aquavelle.UI.Features.Connected.ActionReviewView>("OriginalReview")
            ?? throw new InvalidOperationException("The original Review view was not received.");
        ownedReviewPlaceholder = new() { DataContext = null };
        ViewLocator.ReplaceSourceClosedLeaf(originalReview, ownedReviewPlaceholder);
        originalPeople = this.FindControl<Aquavelle.UI.Features.Profile.PeoplePickerView>("OriginalPeoplePicker")
            ?? throw new InvalidOperationException("The original People view was not received.");
        ownedPeoplePlaceholder = new() { DataContext = null };
        ViewLocator.ReplaceSourceClosedLeaf(originalPeople, ownedPeoplePlaceholder);
        for (var i = 0; i < targets.Length; i++)
        {
            originalCommandBindings[i]!.Dispose();
            if (BindingOperations.GetBindingExpressionBase(targets[i].Target, Button.CommandProperty) is not null)
                throw new InvalidOperationException("The original command binding did not retire.");
        }
        return targets;
    }

    internal (Button Target, Func<CommunityViewModel, ICommand?> ReadCommand,
        Func<CommunityViewModel, object?> ReadParameter)[] GetCommandTargetDeclarations() =>
    [
        (RemoveProjectDiscussionAction, source => source.RemoveProjectDiscussionCommand, _ => null),
        (RevokeProjectShareAction, source => source.RevokeProjectShareCommand, _ => null),
        (OpenSharedProjectMediaAction, source => source.OpenSharedProjectMediaCommand, _ => null),
        (RemoveDiscussionContextAction, source => source.RemoveDiscussionContextCommand, _ => null),
        (OpenMessageContextAction, source => source.OpenMessageContextCommand, _ => null),
        (RefreshAction, source => source.RefreshCommand, _ => null),
        (MoreGroupsAction, source => source.MoreGroupsCommand, _ => null),
        (LoadDraftsAction, source => source.LoadDraftsCommand, _ => null),
        (MoreDraftsAction, source => source.MoreDraftsCommand, _ => null),
        (EditDraftAction, source => source.EditDraftCommand, _ => null),
        (CreateGroupAction, source => source.CreateGroupCommand, _ => null),
        (PrepareGroupAction, source => source.PrepareGroupCommand, _ => null),
        (JoinAction, source => source.JoinCommand, _ => null),
        (LeaveAction, source => source.LeaveCommand, _ => null),
        (ReloadChannelsAction, source => source.ReloadChannelsCommand, _ => null),
        (MoreChannelsAction, source => source.MoreChannelsCommand, _ => null),
        (LoadPostsAction, source => source.LoadPostsCommand, _ => null),
        (MorePostsAction, source => source.MorePostsCommand, _ => null),
        (OpenCreatorAction, source => source.OpenCreatorCommand, _ => null),
        (SavePostDraftAction, source => source.SavePostDraftCommand, _ => null),
        (PreparePostAction, source => source.PreparePostCommand, _ => null),
        (DiscardPostAction, source => source.DiscardPostCommand, _ => null),
        (ReportPostAction, source => source.ReportPostCommand, _ => null),
        (CreateChannelAction, source => source.CreateChannelCommand, _ => null),
        (InviteAction, source => source.InviteCommand, _ => null),
        (LoadInvitationsAction, source => source.LoadInvitationsCommand, _ => null),
        (AcceptInvitationAction, source => source.AcceptInvitationCommand, _ => null),
        (DeclineInvitationAction, source => source.DeclineInvitationCommand, _ => null),
        (WatchUpdatesAction, source => source.WatchUpdatesCommand, _ => null),
        (WatchUpdatesCancelAction, source => source.WatchUpdatesCancelCommand, _ => null),
        (LoadNotificationsAction, source => source.LoadNotificationsCommand, _ => null),
        (FirstNotificationsAction, source => source.FirstNotificationsCommand, _ => null),
        (NextNotificationsAction, source => source.NextNotificationsCommand, _ => null),
        (MarkReadAction, source => source.MarkReadCommand, _ => null),
    ];

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == DataContextProperty && attached) ReplacePresentation();
    }
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    { base.OnAttachedToVisualTree(e); attached = true; ReplacePresentation(); }
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        attached = false; revision = new();
        var cleanup = new PresentationCleanup();
        ClearPresentation(cleanup);
        cleanup.Attempt(() => base.OnDetachedFromVisualTree(e));
        cleanupHeld |= cleanup.FailureCount != 0;
        cleanup.ThrowIfFailed();
    }

    /// <summary>Explicit recovery request after the host has recovered any failed visual/event cleanup.</summary>
    public void RefreshChatPresentation()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (changing) return;
        changing = true; revision = new();
        try
        {
            var cleanup = new PresentationCleanup();
            ClearPresentation(cleanup, retryHeld: true);
            cleanup.Attempt(chat.RefreshPresentation);
            ReleaseClosedPresentation();
            cleanupHeld = cleanup.FailureCount != 0 || presentation is not null || subscriptions.IsCleanupHeld || chat.IsCleanupHeld;
            cleanup.ThrowIfFailed();
        }
        finally { changing = false; }
        if (!cleanupHeld && attached) ReplacePresentation();
    }

    private void ReplacePresentation()
    {
        revision = new();
        if (changing || cleanupHeld) return;
        changing = true;
        try
        {
            var cleanup = new PresentationCleanup(); ClearPresentation(cleanup); cleanup.ThrowIfFailed();
            if (cleanupHeld || presentation is not null || subscriptions.IsCleanupHeld || chat.IsCleanupHeld) return;
            var expected = revision;
            if (!attached || DataContext is not CommunityViewModel owner ||
                Avalonia.Application.Current?.Resources.TryGetValue("AquavelleLocale", out var value) != true || value is not AppLocaleService locale) return;
            // Observation custody survives initial restore; the adapter alone gates private scope/rows/actions.
            if (!owner.IsPresentationAlive) return;
            var session = owner.Session; var context = session.ContextVersion;
            var account = session.Account; var profile = session.CurrentProfile; var client = session.Client;
            viewport = this.GetVisualAncestors().OfType<ScrollViewer>().FirstOrDefault();
            shell = this.FindAncestorOfType<AdaptiveShell>();
            subscriptions.Begin();
            if (viewport is { } parent && !subscriptions.TryAdd(() => parent.PropertyChanged += ViewportChanged,
                () => parent.PropertyChanged -= ViewportChanged))
                throw new InvalidOperationException(AppText.Get("ui.community.presentation.unavailable"));
            if (shell is { } hostShell)
            {
                if (!subscriptions.TryAdd(() => hostShell.PropertyChanged += ShellMaterialChanged,
                    () => hostShell.PropertyChanged -= ShellMaterialChanged))
                    throw new InvalidOperationException(AppText.Get("ui.community.presentation.unavailable"));
                chat.IsSolid = hostShell.IsSolid;
            }
            var chatScope = shell is { } activeShell
                ? PresentationCommandScope.ForShell(chat, activeShell)
                : PresentationCommandScope.ForHost(chat);
            chatCommandScope = chatScope;
            var scopeChange = chatScope.BeginChange(owner);
            chatCommandChange = scopeChange;
            chatCommandScopeComplete = chatScope.TryCompleteChange(scopeChange);
            if (!subscriptions.TryAdd(() => chat.PropertyChanged += ChatScopePropertyChanged, () => chat.PropertyChanged -= ChatScopePropertyChanged))
                throw new InvalidOperationException(AppText.Get("ui.community.presentation.unavailable"));
            bool IsChatShellCommandAdmitted(bool forExecute)
            {
                if (!attached || cleanupHeld || !ReferenceEquals(expected, revision)
                    || !ReferenceEquals(chatCommandScope, chatScope) || !ReferenceEquals(chatCommandChange, scopeChange)
                    || chatScope.IsCleanupHeld || chat.IsCleanupHeld)
                    return false;
                if (TopLevel.GetTopLevel(chat) is null || !chat.IsEffectivelyVisible || !chat.IsEffectivelyEnabled)
                    return false;
                if (!chatCommandScopeComplete)
                    chatCommandScopeComplete = chatScope.TryCompleteChange(scopeChange);
                if (!chatCommandScopeComplete)
                    return false;
                if (shell is { } boundShell && (boundShell.IsCleanupHeld || !boundShell.IsEffectivelyVisible
                    || !boundShell.IsEffectivelyEnabled || !boundShell.IsLayoutCurrent
                    || (boundShell.AssistantIsOpen && boundShell.AssistantPresentation != Innvt.Framework.Avalonia.Controls.ShellPanePresentation.Docked)))
                    return false;
                return !forExecute || (chatScope.TryInvokeBoolean(scopeChange, chat, PresentationCommandRole.Primary,
                    static _ => static () => true, null, out var admitted) && admitted);
            }
            // Assign custody before the first external event accessor can reenter this view.
            var current = new GroveChatPresentation(owner, locale, new ChatPresentationTemplates(
                Message: CreateTemplate("GroveMessageTemplate"), Status: CreateTemplate("GroveStatusTemplate"),
                Conversation: CreateTemplate("GroveConversationTemplate"), Composer: CreateTemplate("GroveFullComposerTemplate")),
                IsChatShellCommandAdmitted);
            presentation = current;
            current.Attach();
            bool CurrentObservation() => attached && !cleanupHeld && ReferenceEquals(expected, revision)
                && ReferenceEquals(DataContext, owner) && ReferenceEquals(presentation, current) && owner.IsPresentationAlive
                && session.ContextVersion == context
                && ReferenceEquals(session.Account, account) && ReferenceEquals(session.CurrentProfile, profile) && ReferenceEquals(session.Client, client);
            PropertyChangedEventHandler modeChanged = (_, _) =>
            {
                if (attached && !changing && !cleanupHeld && current.IsAdmitted && ReferenceEquals(presentation, current) && ReferenceEquals(DataContext, owner))
                    chat.Mode = current.Mode;
            };
            if (!subscriptions.TryAdd(() => chat.PropertyChanged += ChatLayoutChanged, () => chat.PropertyChanged -= ChatLayoutChanged) ||
                !subscriptions.TryAdd(() => current.PropertyChanged += modeChanged, () => current.PropertyChanged -= modeChanged))
                throw new InvalidOperationException(AppText.Get("ui.community.presentation.unavailable"));
            if (!CurrentObservation())
            { var stale = new PresentationCleanup(); ClearPresentation(stale); stale.ThrowIfFailed(); return; }
            chat.Mode = current.Mode; chat.Presentation = current;
            if (!CurrentObservation())
            { var stale = new PresentationCleanup(); ClearPresentation(stale); stale.ThrowIfFailed(); return; }
            ApplyViewport();
            if (!CurrentObservation())
            { var stale = new PresentationCleanup(); ClearPresentation(stale); stale.ThrowIfFailed(); }
        }
        catch (Exception error)
        {
            cleanupHeld = true;
            var cleanup = new PresentationCleanup(error); ClearPresentation(cleanup); cleanup.ThrowIfFailed(); throw;
        }
        finally { changing = false; }
    }
    private IDataTemplate CreateTemplate(string key) => Resources[key] as IDataTemplate
        ?? throw new InvalidOperationException(AppText.Get("ui.community.presentation.unavailable"));
    private void ViewportChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
    { if (args.Property == ScrollViewer.ViewportProperty && ReferenceEquals(sender, viewport)) ApplyViewport(); }
    private void ChatLayoutChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
    { if (args.Property == ChatView.AppliedFontScaleProperty || args.Property == ChatView.BreakpointsProperty) ApplyViewport(); }
    private void ShellMaterialChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
    {
        if (sender is not AdaptiveShell currentShell || !ReferenceEquals(currentShell, shell)) return;
        if (args.Property == AdaptiveShell.IsSolidProperty) chat.IsSolid = currentShell.IsSolid;
        if (args.Property == AdaptiveShell.IsLayoutCurrentProperty || args.Property == AdaptiveShell.AssistantIsOpenProperty
            || args.Property == AdaptiveShell.AssistantPresentationProperty || args.Property == AdaptiveShell.IsCleanupHeldProperty
            || args.Property == Visual.IsVisibleProperty || args.Property == Avalonia.Input.InputElement.IsEffectivelyEnabledProperty)
        {
            if (chatCommandScope is { } scope && chatCommandChange is { } change && !chatCommandScopeComplete)
                chatCommandScopeComplete = scope.TryCompleteChange(change);
            presentation?.NotifyShellAdmissionChanged();
        }
    }
    private void ChatScopePropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
    {
        if (!ReferenceEquals(sender, chat)) return;
        if (args.Property == Visual.VisualParentProperty || args.Property == Visual.IsVisibleProperty
            || args.Property == Avalonia.Input.InputElement.IsEffectivelyEnabledProperty || args.Property == StyledElement.DataContextProperty)
        {
            if (chatCommandScope is { } scope && chatCommandChange is { } change && !chatCommandScopeComplete)
                chatCommandScopeComplete = scope.TryCompleteChange(change);
            presentation?.NotifyShellAdmissionChanged();
        }
    }
    private void ApplyViewport()
    {
        // The host's actual finite available region, never a guessed device size or breakpoint.
        var height = viewport?.Viewport.Height;
        var visible = attached && !cleanupHeld && height is { } available && double.IsFinite(available) && available > 0;
        presentation?.UpdateLayout(visible ? height!.Value : 0, chat.AppliedFontScale, chat.Breakpoints);
        chat.Height = visible ? height!.Value : 0;
        chat.IsVisible = visible;
    }
    private void ClearPresentation(PresentationCleanup cleanup, bool retryHeld = false)
    {
        // Close the adapter before any visual/event callback can target the borrowed workspace.
        var previous = presentation;
        if (previous is not null)
        {
            cleanup.Attempt(previous.Dispose);
            if (retryHeld) cleanup.Attempt(() => previous.RetryCleanup(cleanup));
        }
        var activeScope = chatCommandScope;
        if (activeScope is not null)
        {
            if (retryHeld) cleanup.Attempt(() => activeScope.RetryCleanup(cleanup));
            else cleanup.Attempt(() => activeScope.Close(cleanup));
        }
        if (activeScope is null || !activeScope.IsCleanupHeld)
        {
            chatCommandScope = null;
            chatCommandChange = null;
            chatCommandScopeComplete = false;
        }
        cleanup.Attempt(() => chat.Presentation = null);
        if (retryHeld) cleanup.Attempt(() => subscriptions.RetryCleanup(cleanup));
        else subscriptions.Clear(cleanup);
        viewport = null;
        shell = null;
        cleanup.Attempt(() => chat.IsVisible = false);
        ReleaseClosedPresentation();
        cleanupHeld |= cleanup.FailureCount != 0 || presentation is not null || subscriptions.IsCleanupHeld || chat.IsCleanupHeld || activeScope?.IsCleanupHeld == true;
    }
    private void ReleaseClosedPresentation()
    {
        if (presentation?.CanReleaseClosed == true && !subscriptions.IsCleanupHeld && !chat.IsCleanupHeld) presentation = null;
    }
}
