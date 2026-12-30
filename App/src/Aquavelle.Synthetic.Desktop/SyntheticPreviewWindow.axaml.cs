// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Threading;
using Innvt.Framework.Avalonia.Controls;
using Innvt.Framework.Avalonia.Presentation;
using Aquavelle.UI.Features.Profile;
using Aquavelle.UI.Features.Workspace;
using Aquavelle.UI.Preview;
using Aquavelle.Synthetic.Desktop.Views;

namespace Aquavelle.Synthetic.Desktop;

/// <summary>One fresh, owned 27-target route. No runtime removal of a compiled binding.</summary>
public partial class SyntheticPreviewWindow : Window
{
    private readonly SyntheticPreviewSession _session;
    private readonly MemoryWorkspace _memory;
    private readonly SyntheticWelcomeView _welcome = new();
    private readonly SyntheticLocalWorkspaceView _local = new();
    private readonly AdaptiveShell _shell = new() { ShowNavigation = false, AssistantIsOpen = false, DetailsIsOpen = false, IsVisible = false };
    private readonly PresentationCommandSlot[] _welcomeSlots = new PresentationCommandSlot[1];
    private readonly PresentationCommandSlot[] _localSlots = new PresentationCommandSlot[26];
    private readonly Button[] _welcomeTargets = new Button[1], _localTargets = new Button[26];
    private PresentationCommandScope? _welcomeScope, _localScope;
    private object? _welcomeToken, _localToken;
    private bool _prepareAttempted, _prepared, _startObserved, _failed, _closing, _welcomeRetired, _welcomeComplete, _localComplete;
    private bool _welcomeCompletionQueued, _localCompletionQueued;
    private long _welcomeAvailability, _localAvailability, _lastWelcomeAvailability = -1, _lastLocalAvailability = -1;
    private object? _lastShellGeneration;
    public Exception? PresentationFailure { get; private set; }
    public Task OriginalStartupObservationTask { get; private set; } = Task.CompletedTask;
    public Task OriginalWelcomeAttachmentTask { get; private set; } = Task.CompletedTask;
    public Task OriginalLocalAttachmentTask { get; private set; } = Task.CompletedTask;
    public Task? OriginalCloseTask { get; private set; }
    public Task? OriginalCloseObservationTask { get; private set; }
    public bool ExitAllowed { get; private set; }

    public SyntheticPreviewWindow()
    {
        if (!Design.IsDesignMode)
            throw new InvalidOperationException("Use SyntheticPreviewWindow.CreateMemoryOnly().");
        _session = null!;
        _memory = null!;
        InitializeComponent();
    }

    private SyntheticPreviewWindow(SyntheticPreviewSession session, MemoryWorkspace memory)
    { _session = session; _memory = memory; InitializeComponent(); Closing += PreviewClosing; }
    public static SyntheticPreviewWindow CreateMemoryOnly()
    {
        Dispatcher.UIThread.VerifyAccess();
        var memory = new MemoryWorkspace();
        try
        {
            var session = new SyntheticPreviewSession(new MemoryAppInfo(), new MemoryInitialization(), new MemoryProfile(),
                new MemoryAccessibility(), new MemoryAppearance(), new SyntheticVisualEnvironment(), memory, new UnavailablePreviewFiles());
            return new(session, memory);
        }
        catch { memory.Dispose(); throw; }
    }
    private bool Current => !_failed && !_closing;
    public bool Prepare()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_prepareAttempted || !Current) return false;
        _prepareAttempted = true; // Never automatically reacquire a partial/failed graph.
        try
        {
            if (IsVisible || _welcome.Parent is not null || _local.Parent is not null
                || TopLevel.GetTopLevel(_welcome) is not null || TopLevel.GetTopLevel(_local) is not null)
                throw new InvalidOperationException("Prepare requires this original fresh, unexposed preview graph.");
            // Retain the actual roots and complete target roster while still unparented/unexposed.
            RetainTargets(_welcome, GeneratedPreviewTargets.Welcome, _welcomeTargets);
            RetainTargets(_local, GeneratedPreviewTargets.Local, _localTargets);
            _welcomeScope = PresentationCommandScope.ForHost(_welcome);
            _localScope = PresentationCommandScope.ForShell(_local, _shell);
            _welcomeToken = _welcomeScope.BeginChange(_session.Welcome);
            _localToken = _localScope.BeginChange(_session.Local);
            if (!Current) throw new InvalidOperationException("The original preview request changed.");
            PublishSlots(_welcomeScope, _welcomeToken, GeneratedPreviewTargets.Welcome, _welcomeTargets, _welcomeSlots);
            PublishSlots(_localScope, _localToken, GeneratedPreviewTargets.Local, _localTargets, _localSlots);
            // All 27 out receivers are retained before the first actual DataContext publication.
            if (!_welcomeScope.Publish(_welcomeToken, () => _welcome.DataContext = _session.Welcome) || !Current)
                throw new InvalidOperationException("The original Welcome source was not published.");
            if (!_localScope.Publish(_localToken, () => _local.DataContext = _session.Local) || !Current)
                throw new InvalidOperationException("The original local source was not published.");
            RequireSources();
            _welcome.AttachedToVisualTree += WelcomeAttached;
            _local.AttachedToVisualTree += LocalAttached;
            _session.Profile.PropertyChanged += ProfileChanged;
            _session.Local.PropertyChanged += LocalChanged;
            LayoutUpdated += ActualLayoutUpdated;
            // This is an explicit direct Control route, not an anonymous data-template factory.
            _shell.PrimaryContent = new ScrollViewer { Content = _local, Margin = new(24), MaxWidth = 1120,
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
            PreviewContent.Children.Add(_welcome); if (!Current) throw new InvalidOperationException("Preview retired while attaching Welcome.");
            PreviewContent.Children.Add(_shell); if (!Current) throw new InvalidOperationException("Preview retired while attaching the local shell.");
            _prepared = true; return true;
        }
        catch (Exception error) { Hold(error); return false; }
    }
    private static void RetainTargets(Control root, PreviewTarget[] specification, Button[] targets)
    {
        for (var index = 0; index < specification.Length; index++)
        {
            var button = root.FindControl<Button>(specification[index].Name)
                ?? throw new InvalidOperationException("A generated exact preview target is missing.");
            targets[index] = button;
            if (button.Command is not null || button.CommandParameter is not null)
                throw new InvalidOperationException("Fresh synthetic targets must have no other command/parameter publisher.");
        }
    }
    private void PublishSlots(PresentationCommandScope scope, object token, PreviewTarget[] specification,
        Button[] targets, PresentationCommandSlot[] slots)
    {
        for (var index = 0; index < specification.Length; index++)
        {
            var button = targets[index]; var descriptor = specification[index];
            // The array element is the actual out receiver, assigned before the factory's borrowed callbacks.
            if (!scope.TryCreateSlot(token, button, PresentationCommandRole.Primary, descriptor.Original, _ => null,
                () => button.Command, value => button.Command = value, () => button.CommandParameter,
                value => button.CommandParameter = value, _ => Current && descriptor.Available, out slots[index]) || !Current)
                throw new InvalidOperationException("A selected preview command did not publish. The original graph is held.");
        }
    }
    private void RequireSources()
    {
        if (!ReferenceEquals(_welcome.DataContext, _session.Welcome) || !ReferenceEquals(_local.DataContext, _session.Local))
            throw new InvalidOperationException("The original preview sources changed.");
    }
    public void Start()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!_prepared || _startObserved || !Current) return;
        _startObserved = true;
        try { OriginalStartupObservationTask = ObserveStartupAsync(_session.StartAsync()); }
        catch (Exception error) { Hold(error); }
    }
    private async Task ObserveStartupAsync(Task original)
    { try { await original; } catch (Exception error) { Hold(error); } }
    private void WelcomeAttached(object? sender, Avalonia.VisualTreeAttachmentEventArgs args)
    {
        if (_welcomeCompletionQueued || _welcomeComplete || _welcomeRetired || !Current) return;
        _welcomeCompletionQueued = true;
        OriginalWelcomeAttachmentTask = CompleteAttachedAsync(welcome: true);
    }
    private void LocalAttached(object? sender, Avalonia.VisualTreeAttachmentEventArgs args)
    {
        if (_localCompletionQueued || _localComplete || !Current) return;
        _localCompletionQueued = true;
        OriginalLocalAttachmentTask = CompleteAttachedAsync(welcome: false);
    }
    private async Task CompleteAttachedAsync(bool welcome)
    {
        try { await Dispatcher.UIThread.InvokeAsync(() => CompleteAttached(welcome), DispatcherPriority.Loaded); }
        catch (Exception error) { Hold(error); }
    }
    private void CompleteAttached(bool welcome)
    {
        if (!Current || (welcome && _welcomeRetired)) return;
        try
        {
            RequireSources();
            var scope = welcome ? _welcomeScope! : _localScope!; var token = welcome ? _welcomeToken! : _localToken!;
            if (!scope.TryCompleteChange(token)) throw new InvalidOperationException("The attached original preview structure was refused.");
            if (!Current) return;
            if (welcome) _welcomeComplete = true; else _localComplete = true;
            RefreshActualAvailability();
        }
        catch (Exception error) { Hold(error); }
    }
    private void ProfileChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (!ReferenceEquals(sender, _session.Profile) || !Current) return;
        if (args.PropertyName == nameof(LocalProfileViewModel.HasError)) _welcomeAvailability++;
        if (args.PropertyName != nameof(LocalProfileViewModel.IsReady) || !_session.Profile.IsReady || _welcomeRetired) return;
        try
        {
            _welcomeRetired = true; // Pure UI admission closure precedes all hide/source/attachment callbacks.
            var cleanup = new PresentationCleanup(); _welcomeScope!.Close(cleanup); cleanup.ThrowIfFailed();
            if (!Current) return; _welcome.IsVisible = false;
            if (!Current) return; _shell.IsVisible = true;
        }
        catch (Exception error) { Hold(error); throw; }
    }
    private void LocalChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (!ReferenceEquals(sender, _session.Local) || !Current) return;
        if (string.IsNullOrEmpty(args.PropertyName) || args.PropertyName is nameof(LocalWorkspaceViewModel.IsBusy) or nameof(LocalWorkspaceViewModel.HasCurrentProject)
            or nameof(LocalWorkspaceViewModel.HasSavedEntry) or nameof(LocalWorkspaceViewModel.HasProjectDraft)
            or nameof(LocalWorkspaceViewModel.HasEntryDraft) or nameof(LocalWorkspaceViewModel.HasCreateReconciliation)
            or nameof(LocalWorkspaceViewModel.HasFreshSavedCreateCheck) or nameof(LocalWorkspaceViewModel.ReconciliationUnknown)
            or nameof(LocalWorkspaceViewModel.IsProjectDeleteOpen)
            or nameof(LocalWorkspaceViewModel.IsDeleteConfirmationOpen) or nameof(LocalWorkspaceViewModel.IsAttachmentDeleteOpen))
            _localAvailability++;
    }
    private void ActualLayoutUpdated(object? sender, EventArgs args)
    { if (Current) { try { RefreshActualAvailability(); } catch (Exception error) { Hold(error); } } }
    private void RefreshActualAvailability()
    {
        RequireSources();
        // Notify only real pending availability changes after physical layout; never from shell output callbacks.
        if (_welcomeComplete && !_welcomeRetired && _lastWelcomeAvailability != _welcomeAvailability)
        {
            var version = _welcomeAvailability; _welcomeScope!.NotifyFixedAvailability(_welcomeToken!);
            if (Current && version == _welcomeAvailability) _lastWelcomeAvailability = version;
        }
        if (_localComplete && _shell.IsLayoutCurrent && (_lastLocalAvailability != _localAvailability || !ReferenceEquals(_lastShellGeneration, _shell.LayoutGeneration)))
        {
            var version = _localAvailability; var generation = _shell.LayoutGeneration;
            _localScope!.NotifyFixedAvailability(_localToken!);
            if (Current && version == _localAvailability && _shell.IsLayoutCurrent && ReferenceEquals(generation, _shell.LayoutGeneration))
            { _lastLocalAvailability = version; _lastShellGeneration = generation; }
        }
    }
    private void Hold(Exception error)
    {
        _failed = true;
        var cleanup = new PresentationCleanup(PresentationFailure);
        if (!ReferenceEquals(PresentationFailure, error))
            cleanup.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw());
        cleanup.Attempt(() => _welcomeScope?.Close(cleanup)); cleanup.Attempt(() => _localScope?.Close(cleanup));
        if (!_closing) cleanup.Attempt(() => SyntheticBanner.Text = "SYNTHETIC PREVIEW — Memory only, lost on close. Presentation is closed after a failure; no controls were reopened.");
        try { cleanup.ThrowIfFailed(); } catch (Exception actual) { PresentationFailure = actual; }
        // Roots, all out receivers and original removers stay in this owner. No layout/retry reacquisition.
    }
    private void PreviewClosing(object? sender, WindowClosingEventArgs args)
    {
        if (ExitAllowed || TryAllowTerminalFailureExit()) return;
        args.Cancel = true; RequestClose();
    }
    internal bool TryAllowTerminalFailureExit()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (ExitAllowed) return true;
        if (PresentationFailure is null
            || OriginalCloseTask is not { IsCompleted: true }
            || OriginalCloseObservationTask is not { IsCompleted: true })
            return false;
        ExitAllowed = true;
        return true;
    }
    public void RequestClose()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (OriginalCloseTask is not null) return;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cleanup = new PresentationCleanup(PresentationFailure);
        var actual = CloseCoreAsync(entered.Task, cleanup); OriginalCloseTask = actual;
        _closing = true; // Admission retires before original close callbacks.
        cleanup.Attempt(() => _welcomeScope?.Close(cleanup)); cleanup.Attempt(() => _localScope?.Close(cleanup));
        entered.SetResult(); OriginalCloseObservationTask = ObserveCloseAsync(actual);
    }
    private async Task CloseCoreAsync(Task entered, PresentationCleanup cleanup)
    {
        await entered;
        try { await _session.BeginStop(); }
        catch (Exception error) { cleanup.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
        foreach (var task in new[] { OriginalStartupObservationTask, OriginalWelcomeAttachmentTask, OriginalLocalAttachmentTask })
        {
            try { await task; }
            catch (Exception error) { cleanup.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
        }
        cleanup.Attempt(() => _session.Profile.PropertyChanged -= ProfileChanged);
        cleanup.Attempt(() => _session.Local.PropertyChanged -= LocalChanged);
        cleanup.Attempt(() => _welcome.AttachedToVisualTree -= WelcomeAttached);
        cleanup.Attempt(() => _local.AttachedToVisualTree -= LocalAttached);
        cleanup.Attempt(() => LayoutUpdated -= ActualLayoutUpdated);
        cleanup.Attempt(_memory.Dispose); cleanup.ThrowIfFailed();
    }
    private async Task ObserveCloseAsync(Task original)
    {
        try { await original; ExitAllowed = true; Close(); }
        catch (Exception error)
        {
            PresentationFailure ??= error;
            SyntheticBanner.Text = "SYNTHETIC PREVIEW — Closing encountered a failure. The original work and presentation graph remain retained; no automatic retry.";
        }
    }
}
