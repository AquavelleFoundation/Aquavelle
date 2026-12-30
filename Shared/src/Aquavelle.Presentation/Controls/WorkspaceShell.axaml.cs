// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Aquavelle.Presentation.Shell;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.Animation;
using Avalonia.Media;
using Avalonia.Styling;
using Aquavelle.Assistant.Core;
using Aquavelle.Presentation.Design;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.VisualTree;
using Avalonia.Interactivity;
using Avalonia.Automation;
using Innvt.Framework.Avalonia.Controls;
using Innvt.Framework.Avalonia.Presentation;
using Innvt.Framework.Core.Layout;

namespace Aquavelle.Presentation.Controls;

public partial class WorkspaceShell : UserControl
{
    public static readonly StyledProperty<bool> SuppressOuterChromeProperty =
        AvaloniaProperty.Register<WorkspaceShell, bool>(nameof(SuppressOuterChrome));

    public bool SuppressOuterChrome
    {
        get => GetValue(SuppressOuterChromeProperty);
        set => SetValue(SuppressOuterChromeProperty, value);
    }

    private static bool s_expanderRealizationRegistered;
    static WorkspaceShell()
    {
        EnsureExpanderContentRealization();
        SuppressOuterChromeProperty.Changed.AddClassHandler<WorkspaceShell>(static (shell, _) => shell.ApplyOuterChromeSuppression());
        Visual.IsVisibleProperty.Changed.AddClassHandler<Control>((control, args) =>
        {
            if (args.NewValue is true) QueueModuleAvailabilityRefreshFor(control);
        });
        Expander.IsExpandedProperty.Changed.AddClassHandler<Expander>((expander, args) =>
        {
            if (args.NewValue is true) QueueModuleAvailabilityRefreshFor(expander);
        });
        InputElement.IsEnabledProperty.Changed.AddClassHandler<InputElement>((element, args) =>
        {
            if (args.NewValue is true) QueueModuleAvailabilityRefreshFor(element);
        });
    }

    public static void EnsureExpanderContentRealization()
    {
        if (s_expanderRealizationRegistered) return;
        s_expanderRealizationRegistered = true;
        TemplatedControl.TemplateAppliedEvent.AddClassHandler<Expander>((expander, args) =>
            RealizeExpanderContent(expander, args.NameScope));
        Expander.IsExpandedProperty.Changed.AddClassHandler<Expander>((expander, args) =>
        {
            if (args.NewValue is true) RealizeExpanderContent(expander, nameScope: null);
        });
    }

    [ThreadStatic]
    private static HashSet<Expander>? s_realizingExpanders;

    private static void RealizeExpanderContent(Expander expander, INameScope? nameScope)
    {
        var active = s_realizingExpanders ??= new HashSet<Expander>(ReferenceEqualityComparer.Instance);
        if (!active.Add(expander)) return;
        try
        {
            if (nameScope is null && expander.Presenter is null)
            {
                expander.ApplyStyling();
                expander.ApplyTemplate();
            }
            var presenter = expander.Presenter
                ?? nameScope?.Find<ContentPresenter>("PART_ContentPresenter")
                ?? expander.GetTemplateDescendants().OfType<ContentPresenter>()
                    .FirstOrDefault(child => child.Name == "PART_ContentPresenter");
            presenter?.UpdateChild();
        }
        finally
        {
            active.Remove(expander);
        }
    }

    private static readonly ConditionalWeakTable<Visual, Func<bool>> s_availabilityRefreshes = new();
    private static readonly ConditionalWeakTable<Visual, object> s_retiredScopes = new();
    private static readonly object s_retiredMarker = new();

    public static void RegisterAvailabilityRefresh(Visual scopeRoot, Func<bool> refresh)
    {
        ArgumentNullException.ThrowIfNull(scopeRoot);
        ArgumentNullException.ThrowIfNull(refresh);
        s_availabilityRefreshes.AddOrUpdate(scopeRoot, refresh);
    }

    public static void MarkScopeRetired(Visual scopeRoot)
    {
        ArgumentNullException.ThrowIfNull(scopeRoot);
        s_retiredScopes.AddOrUpdate(scopeRoot, s_retiredMarker);
        var shell = scopeRoot.FindAncestorOfType<WorkspaceShell>(includeSelf: false);
        if (shell is not null)
        {
            if (!shell._moduleRetiring && shell._modulePublication is not null
                && (ReferenceEquals(scopeRoot, shell.ModuleContent) || shell.ModuleContent.IsVisualAncestorOf(scopeRoot)))
            {
                shell._moduleDescendantRetired = true;
            }
            return;
        }
        for (Avalonia.LogicalTree.ILogical? current = scopeRoot; current is not null; current = current.LogicalParent)
        {
            if (current is WorkspaceShell logicalShell)
            {
                if (!logicalShell._moduleRetiring && logicalShell._modulePublication is not null)
                {
                    for (Avalonia.LogicalTree.ILogical? node = scopeRoot; node is not null && !ReferenceEquals(node, logicalShell); node = node.LogicalParent)
                    {
                        if (ReferenceEquals(node, logicalShell.ModuleContent))
                        {
                            logicalShell._moduleDescendantRetired = true;
                            break;
                        }
                    }
                }
                return;
            }
        }
    }

    private static bool IsScopeRetired(Visual visual) => s_retiredScopes.TryGetValue(visual, out _);

    private static bool HasRetiredDescendant(Visual root)
    {
        if (IsScopeRetired(root)) return true;
        foreach (var descendant in root.GetVisualDescendants())
            if (IsScopeRetired(descendant)) return true;
        return false;
    }

    private static bool IsWithinRetiredScope(Visual visual, Visual stopAt)
    {
        for (Visual? current = visual; current is not null; current = current.GetVisualParent())
        {
            if (IsScopeRetired(current)) return true;
            if (ReferenceEquals(current, stopAt)) break;
        }
        return false;
    }

    private static void QueueModuleAvailabilityRefreshFor(AvaloniaObject target)
    {
        if (target is not Visual visual) return;
        var shell = visual.FindAncestorOfType<WorkspaceShell>(includeSelf: false);
        if (shell is null) return;
        if (ReferenceEquals(visual, shell.ModuleContent) || shell.ModuleContent.IsVisualAncestorOf(visual))
            shell.QueueModuleAvailabilityRefresh(visual);
        else if (ReferenceEquals(visual, shell.MainColumn))
            shell.QueueModuleAvailabilityRefresh(shell.ModuleContent);
        else if (ReferenceEquals(visual, shell.AssistantRegion) || shell.AssistantRegion.IsVisualAncestorOf(visual))
            shell.QueueModuleAvailabilityRefresh(null);
    }

    // The actual product publisher retains the common original-before receiver; no per-view lifecycle copy.
    private Func<object, Action<PresentationTemplatePublication<object>>?>? _moduleViewFactory;
    private readonly ExplicitTemplatePresenter _modulePresenter = new();
    private PresentationTemplatePublication<object>? _modulePublication;
    private object? _moduleAttemptedToken;
    private bool _moduleRetiring;
    private readonly HashSet<Visual> _pendingAvailabilityTargets = new(ReferenceEqualityComparer.Instance);
    private readonly PresentationCommandScope _commands;
    private readonly PresentationCommandScope _navigationCommands;
    private readonly PresentationCommandScope _assistantCommands;
    private WorkspaceShellViewModel? _preparedSource;
    private WorkspaceShellViewModel.ShellPublisher? _publisher;
    private object _sourceRequest = new();
    private object? _commandRevision, _rootToken, _navigationToken, _assistantToken, _ownedPublisherToken;
    private object? _attemptedRootToken, _registeredRootToken, _attemptedNavigationToken, _registeredNavigationToken;
    private object? _attemptedAssistantToken, _registeredAssistantToken;
    private PresentationCommandSlot _frameOpenSlot = null!, _overlayCloseSlot = null!,
        _openSlot = null!, _compactOpenSlot = null!, _closeSlot = null!, _navigationSlot = null!;
    private int _publishingSource;
    private bool _explicitSource, _commandsRetiring, _completingCommands, _rootComplete, _navigationComplete, _assistantComplete, _moduleComplete, _moduleDescendantRetired, _moduleAvailabilityQueued, _moduleLayoutNotified;
    private bool? _navigationCompact, _attemptedNavigationCompact;

    private bool CommandCleanupHeld => _cleanupHeld || _commands.IsCleanupHeld || _navigationCommands.IsCleanupHeld
        || _assistantCommands.IsCleanupHeld
        || _moduleRetiring || _modulePresenter.IsCleanupHeld || _modulePublication?.IsCleanupHeld == true
        || AssistantPanel.ActionRowsCleanupHeld;
    private bool PublisherCurrent(WorkspaceShellViewModel owner, object revision) => _explicitSource
        && ReferenceEquals(_preparedSource, owner) && _publisher is { } publisher
        && owner.OwnsShellPublisher(publisher, revision);
    private bool CommandCohortCurrent(WorkspaceShellViewModel owner, object revision, object token) =>
        !_commandsRetiring && !CommandCleanupHeld && PublisherCurrent(owner, revision)
        && ReferenceEquals(_commandRevision, revision) && ReferenceEquals(_rootToken, token)
        && ReferenceEquals(DataContext, owner);

    // Only explicit application/fixture source owners enter here. A later DataContext event cannot invent admission.
    public void PublishSource(WorkspaceShellViewModel source, Action? publishOuterSource = null,
        Func<object, Action<PresentationTemplatePublication<object>>?>? moduleViewFactory = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        var request = new object(); _sourceRequest = request;
        _publishingSource++;
        var failures = new PresentationCleanup();
        try
        {
            failures.Attempt(() => Detach(releasePublisher: true));
            if (!ReferenceEquals(request, _sourceRequest)) return;
            var selected = false;
            if (CommandCleanupHeld || failures.FailureCount != 0)
            {
                // Keep the exact old publisher/receivers while their retirement is held. Replacing this
                // field would make its captured Retire/IsCleanupHeld closures falsely appear released.
                _explicitSource = false;
                if (failures.FailureCount == 0)
                {
                    var held = _commands.Failure ?? _navigationCommands.Failure ?? _assistantCommands.Failure
                        ?? new InvalidOperationException("Original shell presentation cleanup is still held.");
                    failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(held).Throw());
                }
            }
            else
            {
                _preparedSource = source; _explicitSource = true;
                _moduleViewFactory = moduleViewFactory;
                WorkspaceShellViewModel.ShellPublisher? publisher = null;
                publisher = new WorkspaceShellViewModel.ShellPublisher(
                    cleanup => { if (ReferenceEquals(_publisher, publisher)) RetireCommands(cleanup); },
                    () => ReferenceEquals(_publisher, publisher) && CommandCleanupHeld,
                    (revision, preserveModule) => { if (ReferenceEquals(_publisher, publisher)) BeginCommandInput(source, revision, preserveModule); },
                    (revision, original) =>
                    {
                        if (ReferenceEquals(_publisher, publisher)) PublishOriginalSource(source, revision, original);
                        else original();
                    },
                    revision => { if (ReferenceEquals(_publisher, publisher)) CompleteCommands(source, revision); });
                _publisher = publisher;
                failures.Attempt(() => selected = source.SelectShellPublisher(publisher));
                if (!ReferenceEquals(request, _sourceRequest)) return;
                if (selected) failures.Attempt(() => BeginCommandInput(source, source.ShellSourceRevision));
            }
            // UI refusal alone cannot erase the original root source assignment; superseded requests cannot overwrite a newer one.
            if (ReferenceEquals(request, _sourceRequest) && publishOuterSource is not null)
                failures.Attempt(() => PublishOriginalSource(source, source.ShellSourceRevision, publishOuterSource));
            if (ReferenceEquals(request, _sourceRequest))
                failures.Attempt(() => PublishOriginalSource(source, source.ShellSourceRevision, () => DataContext = source));
            if (ReferenceEquals(request, _sourceRequest))
                failures.Attempt(() => PublishOriginalSource(source, source.ShellSourceRevision, () => Destinations.DataContext = source));
            if (ReferenceEquals(request, _sourceRequest))
                failures.Attempt(() => PublishOriginalSource(source, source.ShellSourceRevision, () => AssistantRegion.DataContext = source));
            if (selected && ReferenceEquals(request, _sourceRequest)) _sourcePending = true;
        }
        finally
        {
            _publishingSource--;
            if (_publishingSource == 0 && _sourcePending && _explicitSource && !CommandCleanupHeld)
                failures.Attempt(Attach);
            failures.ThrowIfFailed();
        }
    }

    private void BeginCommandInput(WorkspaceShellViewModel owner, object revision, bool preserveModule = false)
    {
        if (!PublisherCurrent(owner, revision)) return;
        _navigationComplete = _assistantComplete = false;
        var keepRoot = preserveModule && _rootComplete && _rootToken is { } existingRoot
            && ReferenceEquals(_registeredRootToken, existingRoot)
            && ReferenceEquals(_moduleAttemptedToken, existingRoot)
            && !_moduleRetiring && !_modulePresenter.IsCleanupHeld
            && _modulePublication?.IsCleanupHeld != true;
        _commandRevision = revision; _navigationToken = _assistantToken = null;
        _attemptedNavigationToken = _registeredNavigationToken = null;
        _attemptedAssistantToken = _registeredAssistantToken = null;
        _navigationCompact = _attemptedNavigationCompact = null;
        if (!keepRoot)
        {
            _rootComplete = false; _rootToken = null;
            _attemptedRootToken = _registeredRootToken = null;
            _moduleAttemptedToken = null;
            _moduleComplete = _moduleLayoutNotified = _moduleDescendantRetired = false;
        }
        if (CommandCleanupHeld)
        {
            var failure = _commands.Failure ?? _navigationCommands.Failure ?? _assistantCommands.Failure;
            if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            throw new InvalidOperationException("Original shell presentation cleanup is still held.");
        }
        _commandsRetiring = false;
        var moduleCleanup = new PresentationCleanup();
        if (keepRoot)
        {
            var preservedRoot = _rootToken!;
            // Parent invalidation precedes every borrowed child target/remover callback.
            var navChild = _navigationCommands.BeginChange(owner);
            if (!PublisherCurrent(owner, revision) || !ReferenceEquals(_rootToken, preservedRoot)) return;
            _navigationToken = navChild;
            var assistantChild = _assistantCommands.BeginChange(owner);
            if (!PublisherCurrent(owner, revision) || !ReferenceEquals(_rootToken, preservedRoot)) return;
            _assistantToken = assistantChild;
            AssistantPanel.RetireActionRows(moduleCleanup);
            moduleCleanup.ThrowIfFailed();
            return;
        }
        var root = _commands.BeginChange(owner);
        if (!PublisherCurrent(owner, revision) || !ReferenceEquals(_commandRevision, revision)) return;
        _rootToken = root;
        // Parent invalidation precedes every borrowed child target/remover callback.
        AssistantPanel.RetireActionRows(moduleCleanup);
        RetireModuleCommands(moduleCleanup, releaseView: false);
        moduleCleanup.ThrowIfFailed();
        if (!PublisherCurrent(owner, revision) || !ReferenceEquals(_rootToken, root) || CommandCleanupHeld) return;
        var child = _navigationCommands.BeginChange(owner);
        if (!PublisherCurrent(owner, revision) || !ReferenceEquals(_rootToken, root)) return;
        _navigationToken = child;
        var assistant = _assistantCommands.BeginChange(owner);
        if (!PublisherCurrent(owner, revision) || !ReferenceEquals(_rootToken, root)) return;
        _assistantToken = assistant;
    }

    private void PublishOriginalSource(WorkspaceShellViewModel owner, object revision, Action original)
    {
        var entered = false;
        void Once()
        {
            entered = true;
            var previous = _ownedPublisherToken; _ownedPublisherToken = _rootToken;
            try { original(); }
            finally { _ownedPublisherToken = previous; }
        }
        var token = _rootToken;
        if (token is not null && PublisherCurrent(owner, revision) && !CommandCleanupHeld)
            _commands.Publish(token, Once);
        if (!entered) Once(); // Same original setter, never a second invocation after it entered/threw.
    }

    private bool PublishVisualProjection(WorkspaceShellViewModel owner, Action projection)
    {
        var revision = _commandRevision; var token = _rootToken;
        if (revision is null || token is null || !CommandCohortCurrent(owner, revision, token)) return false;
        bool Current() => CommandCohortCurrent(owner, revision, token);
        // Join only this exact already-entered owner publication, never an ambient depth or an observed foreign value.
        if (ReferenceEquals(_ownedPublisherToken, token)) { projection(); return Current(); }
        return _commands.Publish(token, projection) && Current();
    }

    private void RetireCommands(PresentationCleanup failures)
    {
        _rootComplete = _navigationComplete = _assistantComplete = _moduleComplete = _moduleLayoutNotified = _moduleDescendantRetired = false;
        _commandsRetiring = true; _rootToken = _navigationToken = _assistantToken = null;
        _commandRevision = null; _navigationCompact = _attemptedNavigationCompact = null;
        failures.Attempt(() => _commands.Close(failures));
        failures.Attempt(() => _navigationCommands.Close(failures));
        failures.Attempt(() => _assistantCommands.Close(failures));
        failures.Attempt(() => AssistantPanel.RetireActionRows(failures));
        failures.Attempt(() => RetireModuleCommands(failures, releaseView: true));
    }

    private void CompleteCommands(WorkspaceShellViewModel owner, object revision)
    {
        var token = _rootToken;
        if (_completingCommands || _changingSource || _publishingSource != 0 || !owner.ShellSourceSettled || token is null
            || !ReferenceEquals(_viewModel, owner) || _navigation is null
            || !CommandCohortCurrent(owner, revision, token)) return;
        _completingCommands = true;
        try
        {
            bool Current() => CommandCohortCurrent(owner, revision, token);
            if (!PublishAssistantSource(owner) || !Current()) return;
            if (!PublishModuleContent(owner) || !Current()) return;
            if (!ReferenceEquals(_attemptedRootToken, token))
            {
                _attemptedRootToken = token; // A partial/refused factory is not retried by layout/attachment callbacks.
                if (!_commands.TryCreateSlot(token, ShellFrame, PresentationCommandRole.AssistantAccess,
                    source => ((WorkspaceShellViewModel)source).OpenAssistantCommand, _ => null,
                    () => ShellFrame.OpenAssistantCommand, value => ShellFrame.OpenAssistantCommand = value,
                    () => null, _ => { }, _ => Current() && ShellFrame.AssistantPresentation == ShellPanePresentation.CollapsedWithConfiguredRoute,
                    out _frameOpenSlot) || !Current()) return;
                if (!_commands.TryCreateOverlayCloseSlot(token, source => ((WorkspaceShellViewModel)source).CloseAssistantCommand,
                    out _overlayCloseSlot) || !Current()) return;
                if (!_commands.TryCreateSlot(token, AssistantEntry, PresentationCommandRole.AssistantAccess,
                    source => ((WorkspaceShellViewModel)source).OpenAssistantCommand, _ => null,
                    () => AssistantEntry.Command, value => AssistantEntry.Command = value,
                    () => AssistantEntry.CommandParameter, value => AssistantEntry.CommandParameter = value,
                    _ => Current(), out _openSlot) || !Current()) return;
                if (!_commands.TryCreateSlot(token, CompactAssistantEntry, PresentationCommandRole.AssistantAccess,
                    source => ((WorkspaceShellViewModel)source).OpenAssistantCommand, _ => null,
                    () => CompactAssistantEntry.Command, value => CompactAssistantEntry.Command = value,
                    () => CompactAssistantEntry.CommandParameter, value => CompactAssistantEntry.CommandParameter = value,
                    _ => Current(), out _compactOpenSlot) || !Current()) return;
                _registeredRootToken = token;
            }
            if (!ReferenceEquals(_registeredRootToken, token) || !Current()) return;
            RefreshNavigationProjection(owner, revision, force: false);
            if (!Current()) return;
            // Structural completion precedes physical layout currentness. Waiting for layout here creates a close-input cycle.
            if (!_navigationComplete && _registeredNavigationToken is { } navigation && ReferenceEquals(navigation, _navigationToken))
                _navigationComplete = _navigationCommands.TryCompleteChange(navigation);
            if (!Current()) return;
            if (!_rootComplete) _rootComplete = _commands.TryCompleteChange(token);
            if (!Current()) { _rootComplete = false; return; }
            // Structure alone leaves stock Button command caches closed. Service only this exact
            // cohort's fixed targets at the current-layout boundary, never overlay configuration.
            var layoutReady = ShellFrame.IsLayoutCurrent && !ShellFrame.IsCleanupHeld;
            if (_rootComplete && layoutReady)
            {
                _commands.NotifyFixedAvailability(token);
                if (!Current()) return;
            }
            // The parent notifier has returned; child service is still under this original owner guard.
            // Track initial structural completion separately from the first layout-ready notification,
            // and never re-enter parent TryComplete if a child scope (e.g. ConnectedContextHost) has retired.
            if (_rootComplete && Current() && _modulePublication is { } publication)
            {
                if (!_moduleComplete)
                {
                    var completed = publication.TryComplete();
                    if (!Current() || !ReferenceEquals(publication, _modulePublication)) return;
                    if (completed)
                    {
                        _moduleComplete = true;
                        if (layoutReady) _moduleLayoutNotified = true;
                    }
                }
                else if (layoutReady && !_moduleLayoutNotified)
                {
                    _moduleLayoutNotified = true;
                    if (!_moduleDescendantRetired && !HasRetiredDescendant(ModuleContent))
                    {
                        publication.TryComplete();
                        if (!Current() || !ReferenceEquals(publication, _modulePublication)) return;
                    }
                    else
                    {
                        RefreshRegisteredModuleScopes(owner, revision, token, [ModuleContent]);
                        if (!Current() || !ReferenceEquals(publication, _modulePublication)) return;
                    }
                }
            }
        }
        finally { _completingCommands = false; }
        ServiceNavigationAvailability();
        ServiceAssistantAvailability();
    }

    private void RefreshNavigationProjection(WorkspaceShellViewModel owner, object revision, bool force)
    {
        var root = _rootToken;
        var adapter = _navigation;
        if (root is null || adapter is null || !CommandCohortCurrent(owner, revision, root)) return;
        var compact = owner.IsCompact;
        if (!force && _navigationCompact == compact && ReferenceEquals(_registeredNavigationToken, _navigationToken)) return;
        var child = _navigationToken;
        // A layout/attachment service may finish a received token, but cannot retry its refused item publication.
        if (!force && child is not null && ReferenceEquals(_attemptedNavigationToken, child)
            && _attemptedNavigationCompact == compact) return;
        if (child is null || ReferenceEquals(_attemptedNavigationToken, child))
        {
            // This is a new actual item projection (e.g. compact destinations), not a physical-layout/root rebuild.
            child = _navigationCommands.BeginChange(owner);
            if (!CommandCohortCurrent(owner, revision, root)) return;
            _navigationToken = child;
        }
        _navigationComplete = false;
        var currentChild = child;
        bool Current() => CommandCohortCurrent(owner, revision, root) && ReferenceEquals(_navigationToken, currentChild);
        _attemptedNavigationToken = currentChild; _attemptedNavigationCompact = compact;
        if (!_navigationCommands.Publish(currentChild, () => adapter.Refresh(compact)) || !Current()) return;
        if (!_navigationCommands.TryCreateNavigationSlot(currentChild, Destinations, _ => adapter.OriginalCommand,
            _ => Current(), out _navigationSlot) || !Current()) return;
        _registeredNavigationToken = currentChild; _navigationCompact = compact;
        _navigationComplete = _navigationCommands.TryCompleteChange(currentChild);
    }

    private void ServiceNavigationAvailability()
    {
        var owner = _viewModel; var revision = _commandRevision; var token = _rootToken;
        if (owner is null || revision is null || token is null || !_rootComplete || !_navigationComplete
            || !CommandCohortCurrent(owner, revision, token) || !ShellFrame.IsLayoutCurrent || ShellFrame.IsCleanupHeld) return;
        // README62: the shell-close slot must never be notified from its own layout/currentness observer.
        _navigationCommands.NotifyAvailability();
    }

    private void ServiceAssistantAvailability()
    {
        var owner = _viewModel; var revision = _commandRevision; var token = _rootToken; var assistantToken = _assistantToken;
        if (owner is null || revision is null || token is null || assistantToken is null || _completingCommands || !_rootComplete
            || !ReferenceEquals(_registeredRootToken, token) || !ReferenceEquals(_registeredAssistantToken, assistantToken)
            || !CommandCohortCurrent(owner, revision, token)) return;
        if (!_assistantComplete)
        {
            _assistantComplete = _assistantCommands.TryCompleteChange(assistantToken);
            if (!CommandCohortCurrent(owner, revision, token)) { _assistantComplete = false; return; }
        }
        if (!_assistantComplete || !ShellFrame.IsLayoutCurrent || ShellFrame.IsCleanupHeld
            || !AssistantRegion.IsEffectivelyVisible || !AssistantRegion.IsEffectivelyEnabled) return;
        _assistantCommands.NotifyFixedAvailability(assistantToken);
        if (CommandCohortCurrent(owner, revision, token)) AssistantPanel.CompleteActionRows();
    }

    private void OnOwnedDataContextChanged()
    {
        if (_publishingSource != 0) return;
        // No BeginUpdate/event-after-write inference: unknown source is closed and cannot be adopted by Attach.
        if (!_explicitSource || !ReferenceEquals(DataContext, _preparedSource))
        {
            _explicitSource = false;
            var request = new object(); _sourceRequest = request;
            try { Detach(releasePublisher: true); }
            finally
            {
                if (ReferenceEquals(request, _sourceRequest) && !CommandCleanupHeld)
                { _preparedSource = null; _publisher = null; }
            }
        }
    }

    private void OnOwnedDetached()
    {
        _attached = false;
        var request = _sourceRequest;
        Detach();
        // Preserve an explicit original intent and prepare before its next attachment; never adopt a foreign effective value.
        if (ReferenceEquals(request, _sourceRequest) && _explicitSource && _preparedSource is { } owner
            && _publisher is { } publisher && owner.OwnsShellPublisher(publisher, owner.ShellSourceRevision) && !CommandCleanupHeld)
        {
            BeginCommandInput(owner, owner.ShellSourceRevision);
            PublishOriginalSource(owner, owner.ShellSourceRevision, () => Destinations.DataContext = owner);
            if (ReferenceEquals(request, _sourceRequest))
                PublishOriginalSource(owner, owner.ShellSourceRevision, () => AssistantRegion.DataContext = owner);
        }
    }

    private WorkspaceShellViewModel? _viewModel;
    private IInputPane? _inputPane;
    private Window? _window;
    private TopLevel? _topLevel;
    private TopLevel? _outerMotionTopLevel;
    private WorkspaceShellViewModel? _outerEffectsSource;
    private EventHandler? _outerEffectsHandler;
    private TopLevel? _loadingMotionHost;
    private bool _loadingMotionClassPublished;
    private long _loadingMotionPublicationVersion;
    private WorkspaceNavigationAdapter? _navigation;
    private readonly PresentationSubscriptions _subscriptions = new();
    private bool _attached;
    private bool _cleanupHeld;
    private bool _arranging;
    private bool _synchronizing;
    private bool _changingSource;
    private bool _sourcePending;
    private bool _needsAssistantFocus;
    private int? _queuedLayoutVersion;
    private bool _assistantOpenObserved;
    private int _assistantTransitionVersion;
    private (int Attachment, int Transition)? _queuedAssistantFocus;
    private Control? _returnFocus;
    private string? _returnModule;
    private bool _keyboardOpen;
    private Rect _keyboardRectangle;
    private double _lastFontScale = -1;
    private CancellationTokenSource? _journeyCancellation;
    private readonly TranslateTransform _travelTransform = new();
    private int _attachmentVersion;
    private bool _headerInScroller;
    private int _focusRevealVersion;

    public WorkspaceShell()
    {
        InitializeComponent();
        _commands = PresentationCommandScope.ForShell(this, ShellFrame);
        _navigationCommands = PresentationCommandScope.ForShell(Destinations, ShellFrame, _commands);
        _assistantCommands = PresentationCommandScope.ForShell(AssistantRegion, ShellFrame, _commands);
        TravelMark.RenderTransform = _travelTransform;
        KeyboardNavigation.SetTabNavigation(AssistantRegion, KeyboardNavigationMode.Continue);
        AssistantRegion.AttachedToVisualTree += (_, _) => ServiceAssistantAvailability();
        AssistantRegion.PropertyChanged += (_, args) =>
        {
            if (args.Property == Visual.IsVisibleProperty || args.Property == InputElement.IsEffectivelyEnabledProperty)
                ServiceAssistantAvailability();
        };
        AssistantPanel.CancelTarget.PropertyChanged += (_, args) =>
        {
            if (args.Property == Visual.IsVisibleProperty || args.Property == InputElement.IsEffectivelyEnabledProperty)
                ServiceAssistantAvailability();
        };
        SizeChanged += (_, _) => { UpdateKeyboardInsets(); ArrangeShell(); };
        ContentScroller.SizeChanged += (_, _) => QueueFocusedControlReveal();
        AssistantPanel.SizeChanged += (_, _) => QueueFocusedControlReveal();
        ShellFrame.PropertyChanged += OnFrameChanged;
        DataContextChanged += (_, _) => OnOwnedDataContextChanged();
        AttachedToVisualTree += (_, _) => { _attached = true; if (_explicitSource) Attach(); };
        DetachedFromVisualTree += (_, _) => OnOwnedDetached();
        KeyDown += (_, args) =>
        {
            // Bubble after the focused control/IME has had its ordinary chance to consume Escape.
            if (!args.Handled && args.Key == Key.Escape && args.KeyModifiers == KeyModifiers.None && TryCloseAssistant())
                args.Handled = true;
        };
        GotFocus += (_, args) =>
        {
            if (args.Source is TextBox) StopJourney();
            UpdateCompanionActivity();
        };
        LostFocus += (_, _) =>
        {
            var version = _attachmentVersion;
            Dispatcher.UIThread.Post(() =>
            {
                if (version == _attachmentVersion && _viewModel is not null) UpdateCompanionActivity();
            });
        };
    }

    private bool Owns(WorkspaceShellViewModel owner, int version) => _attached && !CommandCleanupHeld && !_commandsRetiring
        && version == _attachmentVersion && ReferenceEquals(_viewModel, owner) && ReferenceEquals(DataContext, owner)
        && _commandRevision is { } revision && PublisherCurrent(owner, revision);

    private void Attach()
    {
        if (!_explicitSource || _preparedSource is null || _rootToken is null || _publishingSource != 0) return;
        if (!_attached) { SyncOuterMotionPolicy(); return; }
        _attachmentVersion++; _sourcePending = true;
        if (_changingSource) return;
        _changingSource = true;
        try
        {
            do { _sourcePending = false; AcquireSource(); }
            while (_sourcePending && _attached && !_cleanupHeld);
        }
        finally { _changingSource = false; }
        // Initial acquisition deliberately keeps commands/focus closed until its owned cohort is complete.
        ArrangeShell();
        if (_preparedSource is { } owner && _commandRevision is { } revision) CompleteCommands(owner, revision);
    }

    private void AcquireSource()
    {
        if (_preparedSource is not { } owner || _commandRevision is not { } revision || _rootToken is not { } token
            || !CommandCohortCurrent(owner, revision, token)) return;
        _commands.Publish(token, () =>
        {
            var previous = _ownedPublisherToken; _ownedPublisherToken = token;
            try { AcquireSourceCore(); }
            finally { _ownedPublisherToken = previous; }
        });
    }

    private void AcquireSourceCore()
    {
        if (!_attached || CommandCleanupHeld || !_explicitSource || _preparedSource is not { } owner
            || !ReferenceEquals(DataContext, owner) || _rootToken is null) return;
        _viewModel = owner; var version = _attachmentVersion;
        var cleanup = new PresentationCleanup();
        try
        {
            UnsubscribeOuterMotionEffects();
            if (!PublishFontScale(owner, version)) return; // App/Chat admission follows the actual resource publication.
            _topLevel = TopLevel.GetTopLevel(this); var top = _topLevel;
            _inputPane = top?.InputPane; var pane = _inputPane;
            _window = top as Window; var window = _window;
            _subscriptions.Begin();
            PropertyChangedEventHandler changed = (sender, args) => { if (ReferenceEquals(sender, owner) && Owns(owner, version)) OnViewModelChanged(sender, args); };
            EventHandler module = (sender, args) => { if (ReferenceEquals(sender, owner) && Owns(owner, version)) OnModuleChanged(sender, args); };
            EventHandler assistant = (sender, args) => { if (ReferenceEquals(sender, owner.Assistant) && Owns(owner, version)) OnAssistantStateChanged(sender, args); };
            EventHandler effects = (sender, args) => { if (ReferenceEquals(sender, owner.Appearance) && Owns(owner, version)) OnEffectsChanged(sender, args); };
            if (!_subscriptions.TryAdd(() => owner.PropertyChanged += changed, () => owner.PropertyChanged -= changed)
                || !Owns(owner, version) || !_subscriptions.TryAdd(() => owner.ModuleChanged += module, () => owner.ModuleChanged -= module)
                || !Owns(owner, version) || (owner.Assistant is { } assistantSource && !_subscriptions.TryAdd(() => assistantSource.StateChanged += assistant, () => assistantSource.StateChanged -= assistant))
                || !Owns(owner, version) || !_subscriptions.TryAdd(() => owner.Appearance.EffectsChanged += effects, () => owner.Appearance.EffectsChanged -= effects)) return;
            if (top is not null)
            {
                // Avalonia owns system safe-area padding; the host applies actual keyboard overlap once.
                TopLevel.SetAutoSafeAreaPadding(top, true);
                EventHandler<RoutedEventArgs> back = (sender, args) =>
                {
                    if (!args.Handled && ReferenceEquals(sender, top) && ReferenceEquals(TopLevel.GetTopLevel(this), top)
                        && Owns(owner, version) && !_keyboardOpen && TryCloseAssistant()) args.Handled = true;
                };
                if (!Owns(owner, version) || !_subscriptions.TryAdd(() => top.BackRequested += back, () => top.BackRequested -= back)) return;
            }
            if (pane is not null)
            {
                EventHandler<InputPaneStateEventArgs> input = (sender, args) =>
                { if (ReferenceEquals(sender, pane) && Owns(owner, version)) OnInputPaneChanged(sender, args); };
                if (!Owns(owner, version) || !_subscriptions.TryAdd(() => pane.StateChanged += input, () => pane.StateChanged -= input)) return;
                _keyboardOpen = pane.State == InputPaneState.Open; _keyboardRectangle = pane.OccludedRect;
            }
            if (window is not null)
            {
                EventHandler activated = (sender, args) => { if (ReferenceEquals(sender, window) && Owns(owner, version)) OnWindowActivated(sender, args); };
                EventHandler deactivated = (sender, args) => { if (ReferenceEquals(sender, window) && Owns(owner, version)) OnWindowDeactivated(sender, args); };
                if (!Owns(owner, version) || !_subscriptions.TryAdd(() => window.Activated += activated, () => window.Activated -= activated)
                    || !Owns(owner, version) || !_subscriptions.TryAdd(() => window.Deactivated += deactivated, () => window.Deactivated -= deactivated)) return;
            }
            if (!Owns(owner, version)) return;
            _navigation = new WorkspaceNavigationAdapter(Destinations, owner,
                () => Owns(owner, version)); // Shared slots now own layout/modality; the original command still owns local navigation.
            _navigation.Attach();
            if (!Owns(owner, version)) return;
            PublishLoadingMotionPolicy();
            if (!Owns(owner, version)) return;
            // The static assistant source is published by CompleteCommands after this owner turn returns.
            if (!Owns(owner, version)) return;
            ShellFrame.IsEnabled = true;
            if (!Owns(owner, version)) return;
            ShellFrame.IsVisible = true;
            if (!Owns(owner, version)) return;
            _needsAssistantFocus = owner.IsAssistantOpen;
            SyncAssistantAccessLabel();
            UpdateKeyboardInsets(); ArrangeShell();
        }
        catch (Exception error)
        {
            _cleanupHeld = true;
            cleanup.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw());
            cleanup.Attempt(() => Detach());
            cleanup.ThrowIfFailed();
        }
    }

    private void Detach(bool releasePublisher = false)
    {
        var request = _sourceRequest;
        var publisher = _publisher; var revision = _commandRevision;
        _attachmentVersion++; _focusRevealVersion++;
        // Close borrowed source admission before any external remover/property callback.
        var navigation = _navigation; _navigation = null;
        var owner = _viewModel; _viewModel = null;
        var publisherOwner = owner ?? _preparedSource;
        var oldModule = ModuleContent.Content;
        var oldAssistant = owner?.Assistant;
        var journey = _journeyCancellation; _journeyCancellation = null;
        var loadingHost = _loadingMotionHost; var loadingClassPublished = _loadingMotionClassPublished;
        _loadingMotionHost = null; _loadingMotionClassPublished = false;
        UnsubscribeOuterMotionEffects();
        _inputPane = null; _window = null; _topLevel = null;
        _needsAssistantFocus = false; _keyboardOpen = false; _keyboardRectangle = default;
        _queuedLayoutVersion = null; _queuedAssistantFocus = null;
        _assistantOpenObserved = false; _assistantTransitionVersion++;
        _pendingAvailabilityTargets.Clear();
        _returnFocus = null; _returnModule = null;
        var cleanup = new PresentationCleanup();
        RetireCommands(cleanup);
        if (publisherOwner is not null && publisher is not null && releasePublisher)
            cleanup.Attempt(() => publisherOwner.ReleaseShellPublisher(publisher, cleanup));
        if (loadingClassPublished && loadingHost is not null)
            cleanup.Attempt(() => loadingHost.Classes.Remove("innvt-motion-enabled"));
        if (owner is not null && publisher is not null && revision is not null)
            cleanup.Attempt(() => owner.PublishOwnedLayoutState(publisher, revision, false, default, false, 0, 0));
        if (navigation is not null) cleanup.Attempt(navigation.Dispose);
        _subscriptions.Clear(cleanup);
        cleanup.Attempt(() => { if (ReferenceEquals(request, _sourceRequest)) ShellFrame.IsEnabled = false; });
        cleanup.Attempt(() => { if (ReferenceEquals(request, _sourceRequest)) ShellFrame.IsVisible = false; });
        cleanup.Attempt(() => { if (ReferenceEquals(request, _sourceRequest)) DockMark.StopMotion(); });
        cleanup.Attempt(() => { if (ReferenceEquals(request, _sourceRequest)) CompactMark.StopMotion(); });
        if (journey is not null) { cleanup.Attempt(journey.Cancel); cleanup.Attempt(journey.Dispose); }
        cleanup.Attempt(() => { if (ReferenceEquals(request, _sourceRequest)) { TravelMark.IsVisible = false; DockMark.Opacity = 1; } });
        cleanup.Attempt(() =>
        {
            if (ReferenceEquals(request, _sourceRequest) && ReferenceEquals(Destinations.DataContext, publisherOwner))
                Destinations.DataContext = null;
        });
        cleanup.Attempt(() =>
        {
            if (ReferenceEquals(request, _sourceRequest) && ReferenceEquals(AssistantRegion.DataContext, publisherOwner))
                AssistantRegion.DataContext = null;
        });
        cleanup.Attempt(() =>
        {
            if (ReferenceEquals(request, _sourceRequest) && ReferenceEquals(AssistantPanel.DataContext, oldAssistant))
                AssistantPanel.DataContext = null;
        });
        cleanup.Attempt(() =>
        {
            if (ReferenceEquals(request, _sourceRequest) && ReferenceEquals(ModuleContent.Content, oldModule))
                ModuleContent.Content = null;
        });
        _cleanupHeld |= cleanup.FailureCount != 0 || _subscriptions.IsCleanupHeld;
        if (!CommandCleanupHeld)
        {
            _frameOpenSlot = _overlayCloseSlot = _openSlot = _compactOpenSlot = _closeSlot = _navigationSlot = null!;
        }
        cleanup.ThrowIfFailed();
    }

    private bool TryCloseAssistant()
    {
        var owner = _viewModel; var version = _attachmentVersion;
        var revision = _commandRevision; var token = _rootToken;
        var top = TopLevel.GetTopLevel(this); var layout = ShellFrame.LayoutGeneration;
        if (owner is not { IsAssistantOpen: true } || revision is null || token is null || !_rootComplete
            || _changingSource || !Owns(owner, version) || top is null) return false;
        var command = owner.CloseAssistantCommand;
        bool Current() => _rootComplete && Owns(owner, version) && CommandCohortCurrent(owner, revision, token)
            && ReferenceEquals(top, TopLevel.GetTopLevel(this)) && ReferenceEquals(layout, ShellFrame.LayoutGeneration)
            && ShellFrame.IsLayoutCurrent && !ShellFrame.IsCleanupHeld && ShellFrame.IsEffectivelyVisible
            && ShellFrame.IsEffectivelyEnabled && owner.IsAssistantOpen
            && ReferenceEquals(command, owner.CloseAssistantCommand);
        if (!Current() || !command.CanExecute(null) || !Current()) return false;
        command.Execute(null); // One original ordinary-bool operation, not a void-slot inference.
        return true;
    }

    private void OnWindowActivated(object? sender, EventArgs args)
    {
        var owner = _viewModel; var version = _attachmentVersion;
        if (owner is null || !Owns(owner, version)) return;
        owner.Appearance.SetActive(true);
        if (Owns(owner, version)) owner.Appearance.RefreshEnvironment();
    }
    private void OnWindowDeactivated(object? sender, EventArgs args) => _viewModel?.Appearance.SetActive(false);
    private void CaptureAssistantTransition(WorkspaceShellViewModel owner, int version)
    {
        if (!Owns(owner, version) || owner.IsAssistantOpen == _assistantOpenObserved) return;
        _assistantOpenObserved = owner.IsAssistantOpen;
        _assistantTransitionVersion++;
        _needsAssistantFocus = owner.IsAssistantOpen;
        if (!owner.IsAssistantOpen) return;
        // Open bindings can invalidate the frame before the later VM multicast handler runs.
        // Capture the one current primary target before this host disables/hides that region.
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
        if (!Owns(owner, version)) return;
        _returnFocus = focused is { IsEffectivelyEnabled: true, IsEffectivelyVisible: true }
            && MainColumn.IsVisualAncestorOf(focused) ? focused : null;
        _returnModule = owner.SelectedModule?.Id;
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs args)
    {
        var owner = _viewModel; var version = _attachmentVersion;
        if (owner is null || !Owns(owner, version)) return;
        if (args.PropertyName is nameof(WorkspaceShellViewModel.IsAssistantOpen))
        {
            CaptureAssistantTransition(owner, version);
            if (!Owns(owner, version)) return;
            var transition = _assistantTransitionVersion;
            if (owner.IsAssistantOpen)
            {
                QueueAssistantFocus(owner, version);
                Dispatcher.UIThread.Post(() =>
                {
                    if (!Owns(owner, version) || transition != _assistantTransitionVersion || !owner.IsAssistantOpen) return;
                    UpdateCompanionActivity();
                    if (!Owns(owner, version) || transition != _assistantTransitionVersion || !owner.IsAssistantOpen) return;
                    if (owner.IsCompact) CompactMark.Greet(); else DockMark.Greet();
                });
            }
            else
            {
                var target = _returnFocus; var sourceModule = _returnModule;
                Dispatcher.UIThread.Post(() =>
                {
                    if (!Owns(owner, version) || transition != _assistantTransitionVersion || owner.IsAssistantOpen) return;
                    if (sourceModule != owner.SelectedModule?.Id) { TitleAnchor.Focus(); return; }
                    var returned = target is { IsEffectivelyEnabled: true, IsEffectivelyVisible: true, Focusable: true }
                        && ReferenceEquals(TopLevel.GetTopLevel(target), TopLevel.GetTopLevel(this)) && target.Focus();
                    if (!returned && Owns(owner, version) && transition == _assistantTransitionVersion && !owner.IsAssistantOpen)
                        (owner.IsCompact ? CompactAssistantEntry : AssistantEntry).Focus();
                });
            }
        }
        if (args.PropertyName is nameof(WorkspaceShellViewModel.BodyFontSize) or nameof(WorkspaceShellViewModel.IsAssistantOpen)) ArrangeShell();
        else if (args.PropertyName == nameof(WorkspaceShellViewModel.OpenAssistantLabel))
            SyncAssistantAccessLabel();
        else if (_commandRevision is { } revision && args.PropertyName is nameof(WorkspaceShellViewModel.Modules)
            or nameof(WorkspaceShellViewModel.CompactDestinations) or nameof(WorkspaceShellViewModel.SelectedCompactModule)
            or nameof(WorkspaceShellViewModel.SelectedModule) or nameof(WorkspaceShellViewModel.DestinationsLabel)
            or nameof(WorkspaceShellViewModel.CurrentDestinationLabel))
            RefreshNavigationProjection(owner, revision, force: true);
        else if (_commandRevision is { } compactRevision && args.PropertyName == nameof(WorkspaceShellViewModel.IsCompact))
            RefreshNavigationProjection(owner, compactRevision, force: false);
    }

    private bool PublishAssistantSource(WorkspaceShellViewModel owner)
    {
        var revision = _commandRevision; var token = _rootToken; var assistantToken = _assistantToken;
        if (revision is null || token is null || assistantToken is null
            || !CommandCohortCurrent(owner, revision, token)
            || !ReferenceEquals(_assistantToken, assistantToken)) return false;
        bool Current() => CommandCohortCurrent(owner, revision, token)
            && ReferenceEquals(_assistantToken, assistantToken);
        if (ReferenceEquals(_attemptedAssistantToken, assistantToken))
            return ReferenceEquals(_registeredAssistantToken, assistantToken) && Current();
        // CompleteCommands owns this quiescent pending turn; never register from AcquireSource's entered publisher.
        _attemptedAssistantToken = assistantToken; // Reserve before original source/target or property callbacks; never layout-replay.
        if (!_assistantCommands.TryCreateSlot(assistantToken, CloseAssistant, PresentationCommandRole.AssistantClose,
            source => ((WorkspaceShellViewModel)source).CloseAssistantCommand, _ => null,
            () => CloseAssistant.Command, value => CloseAssistant.Command = value,
            () => CloseAssistant.CommandParameter, value => CloseAssistant.CommandParameter = value,
            _ => Current() && ReferenceEquals(_assistantToken, assistantToken), out _closeSlot) || !Current()) return false;
        if (owner.Assistant is not { } original)
        {
            return _assistantCommands.Publish(assistantToken, () =>
            {
                if (!Current()) return;
                AssistantPanel.DataContext = null;
                if (Current() && owner.Assistant is null && AssistantPanel.DataContext is null)
                    _registeredAssistantToken = assistantToken;
            }) && ReferenceEquals(_registeredAssistantToken, assistantToken) && Current();
        }
        var parent = PresentationTemplateParent.ForShell(_assistantCommands, assistantToken, owner, ShellFrame,
            PresentationCommandRole.AssistantContent);
        var rows = AssistantPanel.BeginActionRows(parent); // Before the original Assistant source getter.
        if (!Current()) return false;
        var target = AssistantPanel.CancelTarget;
        if (!Current()) return false;
        if (!_assistantCommands.TryCreateSlot(assistantToken, target, PresentationCommandRole.AssistantContent,
            _ => original.CancelCommand, _ => null,
            () => target.Command, value => target.Command = value,
            () => target.CommandParameter, value => target.CommandParameter = value,
            _ => Current() && ReferenceEquals(owner.Assistant, original)
                && ReferenceEquals(AssistantPanel.DataContext, original), out _) || !Current()) return false;
        if (!AssistantPanel.ConnectActionRows(original, parent, rows, Current, ServiceAssistantAvailability) || !Current()) return false;
        // The existing root scope owns the fixed target before this original Panel source exposure.
        return _assistantCommands.Publish(assistantToken, () =>
        {
            if (!Current()) return;
            AssistantPanel.DataContext = original;
            if (Current() && ReferenceEquals(owner.Assistant, original)
                && ReferenceEquals(AssistantPanel.DataContext, original)) _registeredAssistantToken = assistantToken;
        }) && ReferenceEquals(_registeredAssistantToken, assistantToken) && Current();
    }

    private void RetireModuleCommands(PresentationCleanup cleanup, bool releaseView)
    {
        _moduleAttemptedToken = null;
        _moduleComplete = _moduleLayoutNotified = _moduleDescendantRetired = false;
        var publication = _modulePublication;
        if (publication is null || _moduleRetiring) return;
        _moduleRetiring = true;
        try
        {
            cleanup.Attempt(() => publication.Close(cleanup));
            if (releaseView && ReferenceEquals(publication, _modulePublication) && !publication.IsCleanupHeld)
                _modulePublication = null;
        }
        finally { _moduleRetiring = false; }
    }

    private void QueueModuleAvailabilityRefresh(Visual? moduleTarget = null)
    {
        if (moduleTarget is not null) _pendingAvailabilityTargets.Add(moduleTarget);
        if (_moduleAvailabilityQueued) return;
        _moduleAvailabilityQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _moduleAvailabilityQueued = false;
            var targets = _pendingAvailabilityTargets.Count == 0 ? Array.Empty<Visual>() : _pendingAvailabilityTargets.ToArray();
            _pendingAvailabilityTargets.Clear();
            var owner = _viewModel; var revision = _commandRevision; var token = _rootToken;
            if (owner is null || revision is null || token is null || _completingCommands || !_rootComplete
                || !ReferenceEquals(_registeredRootToken, token) || !CommandCohortCurrent(owner, revision, token)
                || !ShellFrame.IsLayoutCurrent || ShellFrame.IsCleanupHeld) return;
            _commands.NotifyFixedAvailability(token);
            if (targets.Length != 0 && CommandCohortCurrent(owner, revision, token))
                RefreshRegisteredModuleScopes(owner, revision, token, targets);
            if (CommandCohortCurrent(owner, revision, token))
                ServiceAssistantAvailability();
        }, DispatcherPriority.Loaded);
    }

    private void RefreshRegisteredModuleScopes(WorkspaceShellViewModel owner, object revision, object token, IReadOnlyList<Visual> targets)
    {
        var refreshes = new HashSet<Func<bool>>(ReferenceEqualityComparer.Instance);
        foreach (var target in targets)
        {
            if (!ReferenceEquals(target, ModuleContent) && !ModuleContent.IsVisualAncestorOf(target)) continue;
            if (IsWithinRetiredScope(target, ModuleContent)) continue;
            for (Visual? current = target; current is not null && !ReferenceEquals(current, ModuleContent); current = current.GetVisualParent())
            {
                if (s_availabilityRefreshes.TryGetValue(current, out var ancestorRefresh))
                {
                    if (!IsWithinRetiredScope(current, ModuleContent))
                        refreshes.Add(ancestorRefresh);
                    break; // Stop at the nearest registered scope; never cascade into a mixed parent like ProfileHubView/HomeView.
                }
            }
            foreach (var descendant in target.GetVisualDescendants())
            {
                if (s_availabilityRefreshes.TryGetValue(descendant, out var descendantRefresh)
                    && !IsWithinRetiredScope(descendant, ModuleContent))
                    refreshes.Add(descendantRefresh);
            }
        }
        foreach (var refresh in refreshes)
        {
            if (!CommandCohortCurrent(owner, revision, token)) return;
            refresh();
        }
    }

    private bool PublishModuleContent(WorkspaceShellViewModel owner)
    {
        var revision = _commandRevision; var token = _rootToken;
        if (revision is null || token is null || !CommandCohortCurrent(owner, revision, token)) return false;
        bool Current() => CommandCohortCurrent(owner, revision, token);
        if (ReferenceEquals(_moduleAttemptedToken, token))
            return Current(); // Attachment/layout service never rereads a source or retries a partial Build.
        return PublishVisualProjection(owner, () =>
        {
            if (!Current()) return;
            _moduleAttemptedToken = token; // Reserve this original attempt before cleanup/factory/source callbacks.
            var parent = PresentationTemplateParent.ForShell(_commands, token, owner, ShellFrame,
                PresentationCommandRole.Primary);
            var publication = _modulePresenter.BeginOwnedTemplate<object>(parent);
            _modulePublication = publication; // Exact common receiver BEFORE the original selected-source getter.
            _moduleComplete = _moduleLayoutNotified = _moduleDescendantRetired = false;
            if (!Current()) return;
            var original = owner.CurrentModule;
            if (!Current()) return;
            var builder = original is null ? null : _moduleViewFactory?.Invoke(original);
            if (!Current()) return;
            if (builder is not null)
            {
                // Build owns the entire factory/renderer lifetime; a refusal never falls back to raw commands.
                if (!publication.Build(original!, builder) || !Current()) return;
                ModuleContent.Content = _modulePresenter;
            }
            else
            {
                // Uncomposed routes keep their original ContentControl/ViewLocator behavior, without Local20 credit.
                var cleanup = new PresentationCleanup(); publication.Close(cleanup); cleanup.ThrowIfFailed();
                if (!Current() || !ReferenceEquals(publication, _modulePublication)) return;
                _modulePublication = null;
                ModuleContent.Content = original;
            }
        }) && Current();
    }

    private void OnModuleChanged(object? sender, EventArgs args)
    {
        var owner = _viewModel; var version = _attachmentVersion;
        if (owner is null || !Owns(owner, version)) return;
        _focusRevealVersion++;
        StopJourney();
        if (!Owns(owner, version)) return;
        if (!ReferenceEquals(_ownedPublisherToken, _rootToken) && !PublishModuleContent(owner)) return;
        if (!Owns(owner, version)) return;
        if (_commandRevision is { } revision) RefreshNavigationProjection(owner, revision, force: true);
        if (!Owns(owner, version)) return;
        ContentScroller.Offset = default;
        DockMark.JourneyDistance = owner.IsCompact || _keyboardOpen ? 0 : 12;
    }

    private void OnEffectsChanged(object? sender, EventArgs args)
    {
        var owner = _viewModel; var version = _attachmentVersion;
        if (owner is null || !Owns(owner, version)) return;
        PublishLoadingMotionPolicy();
        if (!Owns(owner, version)) return;
        if (!CanTravel()) StopJourney();
        UpdateCompanionActivity();
    }

    public void SetOuterMotionTopLevel(TopLevel? topLevel)
    {
        var previousHost = _outerMotionTopLevel;
        _outerMotionTopLevel = topLevel;
        if (topLevel is not null)
        {
            SyncOuterMotionPolicy();
            return;
        }

        UnsubscribeOuterMotionEffects();
        if (!_attached && _loadingMotionClassPublished && _loadingMotionHost is { } host
            && ReferenceEquals(host, previousHost))
        {
            _loadingMotionHost = null;
            _loadingMotionClassPublished = false;
            host.Classes.Remove("innvt-motion-enabled");
        }
    }

    private void UnsubscribeOuterMotionEffects()
    {
        if (_outerEffectsSource is { } oldSource && _outerEffectsHandler is { } oldHandler)
            oldSource.Appearance.EffectsChanged -= oldHandler;
        _outerEffectsSource = null;
        _outerEffectsHandler = null;
    }

    private void SyncOuterMotionPolicy()
    {
        if (_attached || _outerMotionTopLevel is not { } host || !_explicitSource || CommandCleanupHeld
            || _preparedSource is not { } owner || !ReferenceEquals(DataContext, owner))
        {
            UnsubscribeOuterMotionEffects();
            return;
        }

        if (!ReferenceEquals(_outerEffectsSource, owner))
        {
            UnsubscribeOuterMotionEffects();
            _outerEffectsSource = owner;
            _outerEffectsHandler = (_, _) =>
            {
                if (!_attached && ReferenceEquals(_outerEffectsSource, owner))
                    ApplyMotionPolicyCore(owner, host, () => !_attached && ReferenceEquals(_outerMotionTopLevel, host) && ReferenceEquals(_preparedSource, owner) && !CommandCleanupHeld);
            };
            owner.Appearance.EffectsChanged += _outerEffectsHandler;
        }

        ApplyMotionPolicyCore(owner, host, () => !_attached && ReferenceEquals(_outerMotionTopLevel, host) && ReferenceEquals(_preparedSource, owner) && !CommandCleanupHeld);
    }

    private void PublishLoadingMotionPolicy()
    {
        var owner = _viewModel; var version = _attachmentVersion; var host = _topLevel;
        if (owner is null || host is null || !Owns(owner, version)
            || !ReferenceEquals(TopLevel.GetTopLevel(this), host)) return;
        ApplyMotionPolicyCore(owner, host, () => Owns(owner, version));
    }

    private void ApplyMotionPolicyCore(WorkspaceShellViewModel owner, TopLevel host, Func<bool> stillValid)
    {
        if (_loadingMotionHost is null)
        {
            // A pre-existing positive class belongs to another publisher; keep its custody.
            if (host.Classes.Contains("innvt-motion-enabled")) return;
            _loadingMotionHost = host;
        }
        if (!ReferenceEquals(_loadingMotionHost, host)) return;
        if (!_loadingMotionClassPublished && host.Classes.Contains("innvt-motion-enabled"))
        {
            _loadingMotionHost = null;
            return;
        }
        var publication = ++_loadingMotionPublicationVersion;
        var enabled = !owner.Appearance.EffectiveReduceMotion;
        if (!stillValid()) return;
        if (enabled)
        {
            // Retain the lease before a class-change callback can detach this host.
            _loadingMotionClassPublished = true;
            host.Classes.Set("innvt-motion-enabled", true);
        }
        else if (_loadingMotionClassPublished)
        {
            host.Classes.Remove("innvt-motion-enabled");
            if (publication == _loadingMotionPublicationVersion
                && stillValid() && ReferenceEquals(_loadingMotionHost, host))
                _loadingMotionClassPublished = false;
        }
    }
    private bool CanTravel() => _viewModel is { IsExpanded: true, IsLayoutCurrent: true } && ShellFrame.IsLayoutCurrent && !_cleanupHeld && !_changingSource
        && !_viewModel.Appearance.EffectiveReduceMotion && _viewModel.Appearance.ShowCompanion
        && _viewModel.Appearance.IsActive && !_keyboardOpen
        && TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is not TextBox;

    private void OnAssistantStateChanged(object? sender, EventArgs args)
    {
        StopJourney();
        if (_viewModel?.Assistant is not { State: AssistantState.Succeeded, Destination: { } destination }) return;
        var revision = _viewModel.Assistant.Revision;
        var version = _attachmentVersion;
        var viewModel = _viewModel;
        Dispatcher.UIThread.Post(() =>
        {
            if (version != _attachmentVersion || !ReferenceEquals(_viewModel, viewModel) || !CanTravel()
                || viewModel.SelectedModule?.Id != destination || viewModel.Assistant?.State != AssistantState.Succeeded
                || viewModel.Assistant?.Destination != destination || viewModel.Assistant?.Revision != revision) return;
            StartJourney();
        }, DispatcherPriority.Loaded);
    }

    private void StartJourney()
    {
        var from = AssistantEntry.TranslatePoint(new Point((AssistantEntry.Bounds.Width - TravelMark.Width) / 2, 0), JourneyLayer);
        var besideHeading = TitleAnchor.TranslatePoint(new Point(TitleAnchor.Bounds.Width + 8,
            (TitleAnchor.Bounds.Height - TravelMark.Height) / 2), JourneyLayer);
        if (from is not { } start || besideHeading is not { } destination) return;
        // Anchors are measured after destination layout; clamp to the viewport, without changing layout per frame.
        var end = new Point(Math.Clamp(destination.X, 8, Math.Max(8, JourneyLayer.Bounds.Width - TravelMark.Width - 8)),
            Math.Clamp(destination.Y, 8, Math.Max(8, JourneyLayer.Bounds.Height - TravelMark.Height - 8)));
        _journeyCancellation = new CancellationTokenSource();
        _travelTransform.X = start.X;
        _travelTransform.Y = start.Y;
        TravelMark.IsVisible = true;
        DockMark.Opacity = 0;
        _ = TravelAsync(start, end, _journeyCancellation.Token);
    }

    private async Task TravelAsync(Point start, Point end, CancellationToken ct)
    {
        var animation = new Animation
        {
            Duration = DesignMetrics.Motion.Swim, FillMode = FillMode.None,
            Children =
            {
                JourneyFrame(0, start), JourneyFrame(0.42, end), JourneyFrame(0.62, end), JourneyFrame(1, start)
            }
        };
        try { await animation.RunAsync(_travelTransform, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally
        {
            if (!ct.IsCancellationRequested) { TravelMark.IsVisible = false; DockMark.Opacity = 1; }
        }
    }

    private static KeyFrame JourneyFrame(double cue, Point point) => new()
    {
        Cue = new Cue(cue), Setters =
        {
            new Setter(TranslateTransform.XProperty, point.X), new Setter(TranslateTransform.YProperty, point.Y)
        }
    };

    private void StopJourney()
    {
        _journeyCancellation?.Cancel();
        _journeyCancellation?.Dispose();
        _journeyCancellation = null;
        TravelMark.IsVisible = false;
        DockMark.Opacity = 1;
    }

    private bool PublishFontScale(WorkspaceShellViewModel owner, int version)
    {
        var revision = _commandRevision; var token = _rootToken;
        bool Current() => revision is not null && token is not null && Owns(owner, version)
            && CommandCohortCurrent(owner, revision, token);
        var scale = owner.BodyFontSize / DesignMetrics.FontBody;
        if (!double.IsFinite(scale) || scale <= 0) throw new InvalidOperationException("The current text scale is unavailable.");
        if (!Current()) return false;
        if (scale == _lastFontScale) return true;
        _lastFontScale = -1; // A partial publication cannot be mistaken for the preceding complete scale.
        Resources["AquavelleAppliedFontScale"] = scale;
        if (!Current()) return false;
        foreach (var (role, size) in new[] { ("Micro", DesignMetrics.FontMicro), ("Caption", DesignMetrics.FontCaption),
            ("BodyDesktop", DesignMetrics.FontBodyDesktop), ("Section", DesignMetrics.FontSection),
            ("Heading", DesignMetrics.FontHeading), ("Display", DesignMetrics.FontDisplay) })
        {
            Resources["InnvtFont" + role] = size * scale;
            if (!Current()) return false;
            Resources["AquaFont" + role] = size * scale;
            if (!Current()) return false;
        }
        _lastFontScale = scale;
        return true;
    }

    private void ArrangeShell()
    {
        var version = _attachmentVersion;
        if (_arranging) { QueueLayoutRefresh(); return; }
        if (_viewModel is not { } owner) return;
        var revision = _commandRevision; var token = _rootToken;
        bool Current() => revision is not null && token is not null && Owns(owner, version)
            && CommandCohortCurrent(owner, revision, token);
        if (!Current()) return;
        _arranging = true;
        try
        {
            StopJourney();
            if (!Current() || !PublishFontScale(owner, version)) return;
            // Explicit product pane budgets; the canonical frame owns all placement/breakpoint arithmetic.
            ShellFrame.NavigationRailWidth = DesignMetrics.SidebarWidth * ShellFrame.AppliedFontScale;
            if (!Current()) return;
            ShellFrame.AssistantWidth = 360 * ShellFrame.AppliedFontScale;
            if (!Current()) return;
            SynchronizeFrameState();
        }
        finally { _arranging = false; }
    }

    private void OnFrameChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
    {
        if (args.Property == AdaptiveShell.IsLayoutCurrentProperty || args.Property == AdaptiveShell.ResolvedNavigationLayoutProperty
            || args.Property == AdaptiveShell.AssistantPresentationProperty || args.Property == AdaptiveShell.IsAssistantOverlayVisibleProperty
            || args.Property == AdaptiveShell.HasMeasuredViewportProperty || args.Property == AdaptiveShell.IsCleanupHeldProperty)
            SynchronizeFrameState();
    }

    private void SynchronizeFrameState()
    {
        if (_synchronizing) { QueueLayoutRefresh(); return; }
        var owner = _viewModel; var version = _attachmentVersion;
        if (owner is null) return;
        var entryRevision = _commandRevision; var entryToken = _rootToken;
        bool Current() => entryRevision is not null && entryToken is not null && Owns(owner, version)
            && CommandCohortCurrent(owner, entryRevision, entryToken);
        if (!Current()) return;
        _synchronizing = true;
        try
        {
            CaptureAssistantTransition(owner, version);
            if (!Current()) return;
            var current = ShellFrame.IsLayoutCurrent && ShellFrame.HasMeasuredViewport && !ShellFrame.IsCleanupHeld;
            var navigation = ShellFrame.ResolvedNavigationLayout;
            var assistant = ShellFrame.AssistantPresentation;
            var dock = current && assistant == ShellPanePresentation.Docked;
            if (_publisher is not { } publisher || _commandRevision is not { } revision) return;
            owner.PublishOwnedLayoutState(publisher, revision, current, navigation, dock, ShellFrame.Bounds.Width, ShellFrame.AppliedFontScale, ShellFrame.Bounds.Height);
            if (!Current()) return;
            ArrangeCompactChrome(owner.IsCompact);
            if (!Current()) return;
            RefreshNavigationProjection(owner, revision, force: false);
            if (!Current()) return;
            // VM/visual publication may request a new canonical pass; never keep a stale dock/modal outcome.
            current &= ShellFrame.IsLayoutCurrent && !ShellFrame.IsCleanupHeld
                && navigation == ShellFrame.ResolvedNavigationLayout && assistant == ShellFrame.AssistantPresentation;
            dock &= current;
            if (!current) owner.PublishOwnedLayoutState(publisher, revision, false, default, false, 0, 0);
            if (!Current()) return;
            CloseAssistant.IsVisible = dock; // The canonical overlay owns its single measured close header.
            if (!Current()) return;
            var modal = owner.IsAssistantOpen && !dock;
            MainColumn.IsEnabled = !modal;
            if (!Current()) return;
            MainColumn.IsVisible = !modal; // Hosted native views cannot serve as the visual background of an Avalonia overlay.
            if (!Current()) return;
            Destinations.IsEnabled = !modal;
            if (!Current()) return;
            KeyboardNavigation.SetTabNavigation(ShellFrame, modal ? KeyboardNavigationMode.Cycle : KeyboardNavigationMode.Continue);
            DockMark.JourneyDistance = owner.IsCompact || _keyboardOpen ? 0 : 12;
            UpdateCompanionActivity();
            if (_needsAssistantFocus && owner.IsAssistantOpen && current) QueueAssistantFocus(owner, version);
        }
        finally { _synchronizing = false; }
        // These are outputs from an existing cohort. Do not BeginChange or recreate root close inputs here.
        if (!Current()) return;
        CompleteCommands(owner, entryRevision!);
        if (Current()) ServiceNavigationAvailability();
    }

    private void QueueLayoutRefresh()
    {
        var owner = _viewModel; var version = _attachmentVersion;
        if (owner is null || !Owns(owner, version) || _queuedLayoutVersion == version) return;
        _queuedLayoutVersion = version;
        Dispatcher.UIThread.Post(() =>
        {
            if (_queuedLayoutVersion != version) return;
            _queuedLayoutVersion = null;
            if (Owns(owner, version)) ArrangeShell();
        }, DispatcherPriority.Loaded);
    }

    private void QueueAssistantFocus(WorkspaceShellViewModel owner, int version)
    {
        var transition = _assistantTransitionVersion;
        var identity = (version, transition);
        if (!Owns(owner, version) || _queuedAssistantFocus == identity) return;
        _queuedAssistantFocus = identity;
        // The frame publishes current while its apply callback still owns the turn.
        // One queued attempt consumes its public focus admission after that callback returns.
        Dispatcher.UIThread.Post(() =>
        {
            if (_queuedAssistantFocus != identity) return;
            _queuedAssistantFocus = null;
            if (Owns(owner, version) && transition == _assistantTransitionVersion && owner.IsAssistantOpen && _needsAssistantFocus)
                FocusAssistant(owner, version);
        }, DispatcherPriority.Loaded);
    }

    private void FocusAssistant(WorkspaceShellViewModel owner, int version)
    {
        if (!Owns(owner, version) || _changingSource || !owner.IsAssistantOpen || !ShellFrame.IsLayoutCurrent) return;
        var focused = ShellFrame.AssistantPresentation == ShellPanePresentation.Overlay
            ? ShellFrame.TryFocusAssistantOverlayClose()
            : ShellFrame.AssistantPresentation == ShellPanePresentation.Docked && CloseAssistant.Focus();
        if (focused && Owns(owner, version) && owner.IsAssistantOpen) _needsAssistantFocus = false;
    }

    private void UpdateCompanionActivity()
    {
        var owner = _viewModel; var version = _attachmentVersion;
        if (owner is null || !Owns(owner, version)) return;
        var active = owner.Appearance.ShowCompanion && owner.Appearance.IsActive && ShellFrame.IsLayoutCurrent
            && ShellFrame.IsEffectivelyVisible && ShellFrame.IsEffectivelyEnabled && !_keyboardOpen
            && TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is not TextBox;
        DockMark.IsActive = active && !owner.IsCompact;
        if (Owns(owner, version)) CompactMark.IsActive = active && owner.IsCompact;
    }

    private void ApplyOuterChromeSuppression()
    {
        SyncAssistantAccessLabel();
        UpdateKeyboardInsets();
        ModuleContent.Margin = SuppressOuterChrome ? new Thickness(4, 2, 4, 12) : new Thickness(8, 8, 8, 24);
    }

    private void SyncAssistantAccessLabel()
    {
        ShellFrame.AssistantAccessLabel = SuppressOuterChrome
            ? string.Empty
            : (_viewModel?.OpenAssistantLabel ?? string.Empty);
    }

    private void ArrangeCompactChrome(bool compact)
    {
        if (SuppressOuterChrome) return;
        if (_headerInScroller != compact)
        {
            // Preserve the single header and module instances: only their scroll ownership changes.
            if (compact)
            {
                MainColumn.Children.Remove(HeaderChrome);
                ScrollingContent.Children.Insert(0, HeaderChrome);
            }
            else
            {
                ScrollingContent.Children.Remove(HeaderChrome);
                MainColumn.Children.Insert(0, HeaderChrome);
            }
            _headerInScroller = compact;
        }
        // Large text uses full-width, separate rows rather than competing Auto columns.
        Grid.SetColumn(CloseAssistant, compact ? 0 : 1);
        Grid.SetRow(CloseAssistant, compact ? 1 : 0);
        AssistantHeader.ColumnDefinitions[1].Width = new GridLength(compact ? 0 : 1, compact ? GridUnitType.Pixel : GridUnitType.Auto);
        CloseAssistant.Margin = compact ? new Thickness(0, 8, 0, 0) : default;
        CloseAssistant.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right;
        var hasUnifiedMacChrome = OperatingSystem.IsMacOS() && !compact && _window is { ExtendClientAreaToDecorationsHint: true };
        var navTopMargin = hasUnifiedMacChrome ? InnvtWindowChrome.DefaultTitleBarHeight : 0d;
        if (Destinations.Margin.Top != navTopMargin)
            Destinations.Margin = new Thickness(0, navTopMargin, 0, 0);
    }

    private void OnInputPaneChanged(object? sender, InputPaneStateEventArgs args)
    {
        var owner = _viewModel; var version = _attachmentVersion;
        if (owner is null || !Owns(owner, version)) return;
        if (_publisher is not { } publisher) return;
        owner.PublishOwnedShellInput(publisher, () =>
        {
            if (!Owns(owner, version)) return;
            _keyboardOpen = args.NewState == InputPaneState.Open;
            _keyboardRectangle = args.EndRect;
            UpdateKeyboardInsets();
            if (!Owns(owner, version)) return;
            if (_keyboardOpen) DockMark.StopMotion();
            if (!Owns(owner, version)) return;
            if (_keyboardOpen) CompactMark.StopMotion();
            if (!Owns(owner, version)) return;
            if (_keyboardOpen) StopJourney();
            if (Owns(owner, version)) ArrangeShell();
        }, preserveModule: true);
    }

    private void UpdateKeyboardInsets()
    {
        var top = TopLevel.GetTopLevel(this);
        var delegatedToSpatialShell = SuppressOuterChrome &&
            this.FindAncestorOfType<Innvt.Framework.Avalonia.Controls.InnvtSpatialShell>() is { AdjustForInputPane: true };
        var bottomInset = !delegatedToSpatialShell && _keyboardOpen
            ? Innvt.Framework.Avalonia.Presentation.KeyboardViewportReflowHelper.ComputeBottomOcclusionInset(
                this,
                top,
                InputPaneState.Open,
                _keyboardRectangle)
            : 0d;
        var pad = SuppressOuterChrome ? 0d : 12d;
        var margin = new Thickness(pad, pad, pad, pad + bottomInset);
        if (LayoutRoot.Margin == margin) return;
        LayoutRoot.Margin = margin;
        QueueFocusedControlReveal();
    }

    private void QueueFocusedControlReveal()
    {
        var viewModel = _viewModel;
        var top = TopLevel.GetTopLevel(this);
        if (viewModel is null || top is null || top.FocusManager?.GetFocusedElement() is not Control focused
            || !this.IsVisualAncestorOf(focused)) return;
        var attachmentVersion = _attachmentVersion;
        var revealVersion = ++_focusRevealVersion;
        var module = viewModel.CurrentModule;
        var assistantOpen = viewModel.IsAssistantOpen;
        // Focus bring-into-view is synchronous in Avalonia. Keyboard insets can invalidate its viewport
        // during or after that event; reveal again against completed layout without changing focus.
        Dispatcher.UIThread.Post(() =>
        {
            if (attachmentVersion != _attachmentVersion || revealVersion != _focusRevealVersion
                || !ReferenceEquals(_viewModel, viewModel) || !ReferenceEquals(viewModel.CurrentModule, module)
                || viewModel.IsAssistantOpen != assistantOpen || !ReferenceEquals(TopLevel.GetTopLevel(this), top)
                || !ReferenceEquals(top.FocusManager?.GetFocusedElement(), focused)
                || !focused.IsEffectivelyVisible || !focused.IsEffectivelyEnabled
                || !this.IsVisualAncestorOf(focused)
                || (assistantOpen && !viewModel.CanDockAssistant && !AssistantRegion.IsVisualAncestorOf(focused)
                    && !(ShellFrame.IsLayoutCurrent && ShellFrame.IsAssistantOverlayVisible
                        && focused is Button && AutomationProperties.GetName(focused) == viewModel.CloseAssistantLabel))) return;
            focused.BringIntoView();
        }, DispatcherPriority.Loaded);
    }
}
