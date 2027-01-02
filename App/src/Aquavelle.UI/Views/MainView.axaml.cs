// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Aquavelle.UI.Features.Onboarding;
using Aquavelle.UI.Features.Welcome;
using Aquavelle.UI.Platform;
using Aquavelle.UI.Shell;
using System.ComponentModel;
using Innvt.Framework.Avalonia.Presentation;
#if !INNVT_FRAMEWORK_OPENSOURCE
using Innvt.Framework.Abstractions.Onboarding;
using Innvt.Framework.Avalonia.Controls.Onboarding;
#endif

namespace Aquavelle.UI.Views;
public partial class MainView : UserControl
{
    private TopLevel? _attachedTopLevel;
    private readonly PresentationCommandScope _welcomeCommands;
    private PresentationTemplatePublication<WelcomeViewModel>? _welcomePublication;
    private MainViewModel? _welcomeSource;
    private object _sourceRequest = new();
    private object? _welcomeToken;
    private bool _welcomeRetiring, _completingWelcome, _welcomeComplete;
    private int _publishingSource;
    private MainViewModel? _wave33SubscribedVm;
#if !INNVT_FRAMEWORK_OPENSOURCE
    private readonly InnvtStartupGateOverlayHost _startupGateHost;
#else
    private readonly Grid _openSourceGateRoot;
    private readonly Border _openSourceWindowDragStrip;
    private readonly ContentControl _openSourceWorkspaceLayer;
    private readonly ContentControl _openSourceRecoveryLayer;
    private readonly ContentControl _openSourceOnboardingLayer;
    private readonly ContentControl _openSourceWhatsNewLayer;
#endif
    private Control? _startupRecoveryControl;
    private Control? _onboardingControl;
    private Control? _whatsNewControl;
    private EventHandler? _appearanceEffectsChanged;
    public MainView(MainViewModel source) : this() => PublishSource(source);

    public void PublishSource(MainViewModel source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var request = new object(); _sourceRequest = request;
        var failures = new PresentationCleanup();
        _publishingSource++;
        try
        {
            failures.Attempt(() => CloseWelcome(failures));
            if (!ReferenceEquals(request, _sourceRequest)) return;
            if (failures.FailureCount == 0 && !WelcomeCleanupHeld)
            {
                _welcomeSource = source;
                failures.Attempt(() =>
                {
                    var token = _welcomeCommands.BeginChange(source);
                    if (ReferenceEquals(request, _sourceRequest) && ReferenceEquals(_welcomeSource, source))
                        _welcomeToken = token;
                });
            }
            if (ReferenceEquals(request, _sourceRequest) && failures.FailureCount == 0
                && _welcomeToken is { } capturedToken && !WelcomeCleanupHeld)
                failures.Attempt(() =>
                {
                    // Retain before the outer source setter can expose any original model binding.
                    _welcomePublication = WelcomePresenter.BeginOwnedTemplate<WelcomeViewModel>(
                        PresentationTemplateParent.ForHost(_welcomeCommands, capturedToken, source));
                });
            // Presentation refusal never erases the original root source assignment.
            if (ReferenceEquals(request, _sourceRequest))
                failures.Attempt(() => Workspace.PublishSource(source, () =>
                {
                    if (!ReferenceEquals(request, _sourceRequest)) return;
                    var entered = false;
                    void Once() { entered = true; DataContext = source; }
                    if (_welcomeToken is { } token && !WelcomeCleanupHeld)
                        _welcomeCommands.Publish(token, Once);
                    if (!entered) Once(); // Never repeat an entered/throwing setter.
                }, ViewLocator.CreateOwnedModule));
            SyncWave33Subscription(source);
            SyncWave33Overlays(source);
            if (failures.FailureCount != 0 || !ReferenceEquals(request, _sourceRequest)
                || _welcomeToken is not { } originalToken || WelcomeCleanupHeld
                || !ReferenceEquals(DataContext, source)) return;
            failures.Attempt(() =>
            {
                var received = _welcomePublication;
                if (received is null || !WelcomeCurrent(source, originalToken, request)) return;
                var welcome = source.Welcome;
                if (!WelcomeCurrent(source, originalToken, request)) return;
                if (welcome is null) { CloseWelcome(failures); return; }
                received.Build(welcome, WelcomeView.BuildOwned);
            });
        }
        finally
        {
            _publishingSource--;
            if (_publishingSource == 0 && ReferenceEquals(request, _sourceRequest)
                && failures.FailureCount == 0) failures.Attempt(CompleteWelcome);
            failures.ThrowIfFailed();
        }
    }

    private bool WelcomeCleanupHeld => _welcomeRetiring || _welcomeCommands.IsCleanupHeld
        || _welcomePublication?.IsCleanupHeld == true || WelcomePresenter.IsCleanupHeld;
    private bool WelcomeCurrent(MainViewModel source, object token, object request) =>
        ReferenceEquals(request, _sourceRequest) && ReferenceEquals(_welcomeSource, source)
        && ReferenceEquals(_welcomeToken, token) && ReferenceEquals(DataContext, source) && !WelcomeCleanupHeld;

    private void CompleteWelcome()
    {
        if (_completingWelcome || _publishingSource != 0 || WelcomeCleanupHeld
            || _welcomeSource is not { } source || _welcomeToken is not { } token
            || _welcomePublication is not { } publication) return;
        var request = _sourceRequest;
        if (!WelcomeCurrent(source, token, request)) return;
        _completingWelcome = true;
        try
        {
            if (!_welcomeComplete) _welcomeComplete = _welcomeCommands.TryCompleteChange(token);
            if (!_welcomeComplete || !WelcomeCurrent(source, token, request)) return;
            publication.TryComplete(); // Same receiver only; never reconstruct on attachment/layout.
        }
        finally { _completingWelcome = false; }
    }

    private void CloseWelcome(PresentationCleanup failures)
    {
        _welcomeToken = null; _welcomeSource = null; _welcomeComplete = false; // Close admission before borrowed cleanup.
        if (_welcomeRetiring) return;
        _welcomeRetiring = true;
        var publication = _welcomePublication;
        try
        {
            failures.Attempt(() => _welcomeCommands.Close(failures));
            if (publication is not null) failures.Attempt(() => publication.Close(failures));
            if (ReferenceEquals(publication, _welcomePublication) && publication?.IsCleanupHeld != true)
                _welcomePublication = null;
        }
        finally { _welcomeRetiring = false; }
    }

    // Explicit quiescent old-debt recovery; it neither republishes a source nor retries a factory.
    internal void RetryWelcomeCleanup()
    {
        if (_publishingSource != 0 || _welcomeRetiring || _completingWelcome)
            throw new InvalidOperationException("Welcome cleanup requires the original publication's full return.");
        var failures = new PresentationCleanup();
        var publication = _welcomePublication;
        _welcomeToken = null; _welcomeSource = null; _welcomeComplete = false;
        failures.Attempt(() => _welcomeCommands.RetryCleanup(failures));
        if (publication is not null) failures.Attempt(() => publication.RetryCleanup(failures));
        if (ReferenceEquals(publication, _welcomePublication) && publication?.IsCleanupHeld != true)
            _welcomePublication = null;
        failures.ThrowIfFailed();
    }

    private void SyncSpatialCompact()
    {
        if (DataContext is MainViewModel vm)
            vm.IsSpatialCompact = SpatialShell.IsCompactLayout;
    }

    public MainView()
    {
        InitializeComponent();
        var workspaceLayer = WorkspaceLayerRoot;
        StartupGateHostSlot.Content = null;
#if !INNVT_FRAMEWORK_OPENSOURCE
        _startupGateHost = new InnvtStartupGateOverlayHost
        {
            Name = "StartupGateHost",
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch,
            WorkspaceContent = workspaceLayer,
        };
        StartupGateHostSlot.Content = _startupGateHost;
#else
        _openSourceWorkspaceLayer = CreateOpenSourceStageLayer("PART_WorkspaceLayer", workspaceLayer);
        _openSourceWindowDragStrip = CreateOpenSourceWindowDragStrip();
        _openSourceRecoveryLayer = CreateOpenSourceStageLayer("PART_StartupRecoveryLayer");
        _openSourceOnboardingLayer = CreateOpenSourceStageLayer("PART_OnboardingLayer");
        _openSourceWhatsNewLayer = CreateOpenSourceStageLayer("PART_WhatsNewLayer");
        _openSourceWorkspaceLayer.ZIndex = 0;
        _openSourceWindowDragStrip.ZIndex = 1;
        _openSourceRecoveryLayer.ZIndex = 2;
        _openSourceOnboardingLayer.ZIndex = 2;
        _openSourceWhatsNewLayer.ZIndex = 2;
        _openSourceGateRoot = new Grid
        {
            Name = "PART_StartupGateRoot",
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch,
            Children =
            {
                _openSourceWorkspaceLayer,
                _openSourceWindowDragStrip,
                _openSourceRecoveryLayer,
                _openSourceOnboardingLayer,
                _openSourceWhatsNewLayer,
            },
        };
        StartupGateHostSlot.Content = _openSourceGateRoot;
#endif
        _welcomeCommands = PresentationCommandScope.ForHost(this);
        LayoutUpdated += (_, _) => { SyncSpatialCompact(); CompleteWelcome(); };
        DataContextChanged += (_, _) =>
        {
            SyncSpatialCompact();
            SyncWave33Subscription(DataContext as MainViewModel);
            SyncWave33Overlays(DataContext as MainViewModel);
            if (_welcomeSource is null || ReferenceEquals(DataContext, _welcomeSource)) return;
            var failures = new PresentationCleanup(); CloseWelcome(failures); failures.ThrowIfFailed();
        };
        SpatialShell.NavItemSelected += (_, args) =>
        {
            if (DataContext is MainViewModel vm)
                vm.OpenSpatialDestination(args.Item.Id);
        };
        SpatialShell.CollectionItemSelected += (_, args) =>
        {
            if (DataContext is MainViewModel vm)
                vm.OpenSpatialCollection(args.Item.Id);
        };
        SpatialShell.SizeChanged += (_, _) => SyncSpatialCompact();
        SpatialShell.PropertyChanged += (_, args) =>
        {
            if (args.Property == Innvt.Framework.Avalonia.Controls.InnvtSpatialShell.IsCompactLayoutProperty
                || args.Property == BoundsProperty)
                SyncSpatialCompact();
        };
        AttachedToVisualTree += (_, _) =>
        {
            _attachedTopLevel = TopLevel.GetTopLevel(this);
            NativeHost.TopLevel = _attachedTopLevel;
            Workspace.SetOuterMotionTopLevel(_attachedTopLevel);
            CompleteWelcome();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            SyncWave33Subscription(null);
            _startupRecoveryControl = null;
            _onboardingControl = null;
            _whatsNewControl = null;
#if !INNVT_FRAMEWORK_OPENSOURCE
            _startupGateHost.StartupRecoveryContent = null;
            _startupGateHost.OnboardingContent = null;
            _startupGateHost.WhatsNewContent = null;
#else
            _openSourceRecoveryLayer.Content = null;
            _openSourceOnboardingLayer.Content = null;
            _openSourceWhatsNewLayer.Content = null;
#endif
            SettingsSheetPresenter.Content = null;
            var attachedTopLevel = _attachedTopLevel;
            _attachedTopLevel = null;
            Workspace.SetOuterMotionTopLevel(null);
            var failures = new PresentationCleanup(); CloseWelcome(failures);
            failures.Attempt(() =>
            {
                if (_attachedTopLevel is not null || attachedTopLevel is null
                    || !ReferenceEquals(NativeHost.TopLevel, attachedTopLevel)) return;
                NativeHost.TopLevel = null;
                if (DataContext is MainViewModel { Workspace: { } workspace }) _ = workspace.StopPlaybackAsync();
            });
            failures.ThrowIfFailed();
        };
    }

    private void SyncWave33Subscription(MainViewModel? next)
    {
        if (ReferenceEquals(_wave33SubscribedVm, next)) return;
        if (_wave33SubscribedVm is { } prev)
        {
            prev.PropertyChanged -= OnWave33VmPropertyChanged;
            if (_appearanceEffectsChanged is not null)
            {
                prev.Appearance.EffectsChanged -= _appearanceEffectsChanged;
                _appearanceEffectsChanged = null;
            }
        }
        _wave33SubscribedVm = next;
        if (next is not null)
        {
            next.PropertyChanged += OnWave33VmPropertyChanged;
            _appearanceEffectsChanged = (_, _) =>
            {
                if (_wave33SubscribedVm is { } active)
                {
                    AquavelleOnboardingOverlayFactory.UpdateStartupRecoveryHost(_startupRecoveryControl, active);
                }
            };
            next.Appearance.EffectsChanged += _appearanceEffectsChanged;
        }
    }

    private void OnWave33VmPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (sender is not MainViewModel vm) return;
        if (args.PropertyName is nameof(MainViewModel.ShowStartupRecovery)
            or nameof(MainViewModel.ActiveStartupStage)
            or nameof(MainViewModel.StartupRecoveryReason)
            or nameof(MainViewModel.StartupRecoveryDiagnostics)
            or nameof(MainViewModel.CanRetryStartupRecovery)
            or nameof(MainViewModel.CanRestoreFromBackup)
            or nameof(MainViewModel.StartupRecoveryBackupSummary)
            or nameof(MainViewModel.CanMigrateLegacyStartupWorkspace)
            or nameof(MainViewModel.IsStartupRecoveryBusy)
            or nameof(MainViewModel.StartupRecoveryBusyMessage)
            or nameof(MainViewModel.StartupRecoveryStatusMessage)
            or nameof(MainViewModel.ShowOnboarding)
            or nameof(MainViewModel.ShowWhatsNew)
            or nameof(MainViewModel.ShowBackupPreferencesSheet)
            or nameof(MainViewModel.ShowTermsSheet)
            or nameof(MainViewModel.HasSettingsSheet))
        {
            SyncWave33Overlays(vm);
        }
    }

    private void SyncWave33Overlays(MainViewModel? vm)
    {
        if (vm is null || vm.Onboarding is null)
        {
            _startupRecoveryControl = null;
            _onboardingControl = null;
            _whatsNewControl = null;
#if !INNVT_FRAMEWORK_OPENSOURCE
            _startupGateHost.StartupRecoveryContent = null;
            _startupGateHost.OnboardingContent = null;
            _startupGateHost.WhatsNewContent = null;
            _startupGateHost.ActiveStage = InnvtStartupStage.Workspace;
#else
            _openSourceRecoveryLayer.Content = null;
            _openSourceOnboardingLayer.Content = null;
            _openSourceWhatsNewLayer.Content = null;
            ApplyOpenSourceStage(AquavelleStartupStage.Workspace);
#endif
            SettingsSheetPresenter.Content = null;
            return;
        }

        if (vm.ShowStartupRecovery)
        {
            if (_startupRecoveryControl is null)
            {
                _startupRecoveryControl = AquavelleOnboardingOverlayFactory.BuildStartupRecoveryHost(vm);
            }
            else
            {
                AquavelleOnboardingOverlayFactory.UpdateStartupRecoveryHost(_startupRecoveryControl, vm);
            }
        }
        else
        {
            _startupRecoveryControl = null;
        }

        if (vm.ShowOnboarding)
        {
            _onboardingControl ??= AquavelleOnboardingOverlayFactory.BuildOnboardingFlowHost(
                vm.Onboarding,
                vm.Appearance,
                vm.IsVendorMode,
                v => vm.IsVendorMode = v,
#if !INNVT_FRAMEWORK_OPENSOURCE
                args => vm.CompleteOnboarding(args));
#else
                (provider, path, cadence) => vm.CompleteOnboarding(provider, path, cadence));
#endif
        }
        else
        {
            _onboardingControl = null;
        }

        if (vm.ShowWhatsNew)
        {
            _whatsNewControl ??= AquavelleOnboardingOverlayFactory.BuildWhatsNewDialog(
                vm.Appearance,
                () => vm.DismissWhatsNewCommand.Execute(null));
        }
        else
        {
            _whatsNewControl = null;
        }

#if !INNVT_FRAMEWORK_OPENSOURCE
        _startupGateHost.StartupRecoveryContent = _startupRecoveryControl;
        _startupGateHost.OnboardingContent = _onboardingControl;
        _startupGateHost.WhatsNewContent = _whatsNewControl;
        _startupGateHost.ActiveStage = vm.ActiveStartupStage;
#else
        _openSourceRecoveryLayer.Content = _startupRecoveryControl;
        _openSourceOnboardingLayer.Content = _onboardingControl;
        _openSourceWhatsNewLayer.Content = _whatsNewControl;
        ApplyOpenSourceStage(vm.ActiveStartupStage);
#endif

        if (vm.ShowBackupPreferencesSheet)
        {
            SettingsSheetPresenter.Content = AquavelleOnboardingOverlayFactory.BuildBackupPreferencesSheet(
                vm.Onboarding,
                vm.Appearance,
                () => vm.DismissSettingsSheetCommand.Execute(null),
                onWorkspaceRestored: () => _ = vm.RefreshWorkspaceAfterBackupRestoreAsync());
        }
        else if (vm.ShowTermsSheet)
        {
            SettingsSheetPresenter.Content = AquavelleOnboardingOverlayFactory.BuildTermsReviewSheet(
                vm.Onboarding,
                vm.Appearance,
                () => vm.DismissSettingsSheetCommand.Execute(null));
        }
        else
        {
            SettingsSheetPresenter.Content = null;
        }
    }

#if INNVT_FRAMEWORK_OPENSOURCE
    private static ContentControl CreateOpenSourceStageLayer(string name, object? content = null) => new()
    {
        Name = name,
        Content = content,
        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch,
        HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
        VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Stretch,
        IsVisible = content is not null,
        IsEnabled = content is not null,
    };

    private static Border CreateOpenSourceWindowDragStrip()
    {
        var strip = new Border
        {
            Name = "PART_WindowDragStrip",
            Height = 44d,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top,
            Margin = new Thickness(OperatingSystem.IsMacOS() ? 78d : 0d, 0d, 0d, 0d),
            Background = global::Avalonia.Media.Brushes.Transparent,
            IsHitTestVisible = false,
            IsVisible = false,
        };
        strip.PointerPressed += static (sender, e) =>
        {
            if (sender is Visual visual && e.GetCurrentPoint(visual).Properties.IsLeftButtonPressed)
            {
                (TopLevel.GetTopLevel(visual) as Window)?.BeginMoveDrag(e);
            }
        };
        return strip;
    }

    private void ApplyOpenSourceStage(AquavelleStartupStage stage)
    {
        var showWorkspace = stage == AquavelleStartupStage.Workspace;
        var showRecovery = stage == AquavelleStartupStage.StartupRecovery;
        var showOnboarding = stage == AquavelleStartupStage.FirstTimeOnboarding;
        var showWhatsNew = stage == AquavelleStartupStage.WhatsNew;

        _openSourceWorkspaceLayer.IsVisible = showWorkspace;
        _openSourceWorkspaceLayer.IsEnabled = showWorkspace;
        _openSourceWindowDragStrip.IsVisible = !showWorkspace;
        _openSourceWindowDragStrip.IsHitTestVisible = !showWorkspace;
        _openSourceRecoveryLayer.IsVisible = showRecovery;
        _openSourceRecoveryLayer.IsEnabled = showRecovery;
        _openSourceOnboardingLayer.IsVisible = showOnboarding;
        _openSourceOnboardingLayer.IsEnabled = showOnboarding;
        _openSourceWhatsNewLayer.IsVisible = showWhatsNew;
        _openSourceWhatsNewLayer.IsEnabled = showWhatsNew;
    }
#endif
}
