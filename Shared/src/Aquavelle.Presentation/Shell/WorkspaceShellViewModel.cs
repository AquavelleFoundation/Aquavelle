using System.Linq;
using Aquavelle.Presentation.Assistant;
using Aquavelle.Presentation.Design;
using Aquavelle.Presentation.Preferences;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Aquavelle.Assistant.Core;
using Avalonia.Collections;
using Avalonia.Media;
using Avalonia.Threading;
using Innvt.Framework.Abstractions.Presentation;
using Innvt.Framework.Core.Layout;
using Innvt.Framework.Core.Localization;
using Innvt.Framework.Avalonia.Controls;
using Innvt.Framework.Avalonia.Presentation;
using ShellDeviceProfile = Innvt.Framework.Avalonia.Controls.ShellDeviceProfile;

namespace Aquavelle.Presentation.Shell;

public abstract partial class WorkspaceShellViewModel : ObservableObject, IDisposable
{
    // Only the concrete original WorkspaceShell owns these synchronous presentation callbacks.
    // No domain operation, Task, cancellation or native receiver transfers to this registration.
    internal sealed class ShellPublisher(
        Action<PresentationCleanup> retire, Func<bool> cleanupHeld, Action<object, bool> begin,
        Action<object, Action> publishOriginal, Action<object> complete)
    {
        internal bool IsCleanupHeld => cleanupHeld();
        internal void Retire(PresentationCleanup failures) => retire(failures);
        internal void Begin(object revision, bool preserveModule = false) => begin(revision, preserveModule);
        internal void PublishOriginal(object revision, Action original) => publishOriginal(revision, original);
        internal void Complete(object revision) => complete(revision);
    }
    private ShellPublisher? _shellPublisher;
    private object _shellPublisherSelection = new();
    private object _shellSourceRevision = new();
    private int _shellSourceDepth;
    internal object ShellSourceRevision => _shellSourceRevision;
    internal void PublishOwnedShellInput(ShellPublisher publisher, Action input, bool preserveModule = false)
    {
        if (_admissionClosed || !ReferenceEquals(_shellPublisher, publisher)) return;
        PublishShellChange(input, preserveModule: preserveModule);
    }
    internal bool ShellSourceSettled => _shellSourceDepth == 0;
    internal bool OwnsShellPublisher(ShellPublisher publisher, object revision) => !_admissionClosed
        && ReferenceEquals(_shellPublisher, publisher) && ReferenceEquals(_shellSourceRevision, revision);

    internal bool SelectShellPublisher(ShellPublisher publisher)
    {
        var selection = new object();
        _shellPublisherSelection = selection;
        _shellSourceRevision = new object();
        _shellSourceDepth++;
        var failures = new PresentationCleanup();
        try
        {
            var previous = _shellPublisher;
            if (previous is not null) failures.Attempt(() => previous.Retire(failures));
            // An old remover may have selected another MainView over this same VM.
            if (failures.FailureCount != 0 || previous?.IsCleanupHeld == true
                || !ReferenceEquals(selection, _shellPublisherSelection)) return false;
            _shellPublisher = publisher;
            return true;
        }
        finally
        {
            _shellSourceDepth--;
            failures.ThrowIfFailed();
        }
    }
    internal void ReleaseShellPublisher(ShellPublisher publisher, PresentationCleanup failures)
    {
        if (!ReferenceEquals(_shellPublisher, publisher)) return;
        var initialFailures = failures.FailureCount;
        publisher.Retire(failures); // Close the old actual scope before removing its registration.
        if (publisher.IsCleanupHeld || failures.FailureCount != initialFailures
            || !ReferenceEquals(_shellPublisher, publisher)) return;
        _shellPublisherSelection = new object();
        _shellSourceRevision = new object();
        _shellPublisher = null;
    }

    // The original source setter always enters exactly once, including a refused UI projection.
    protected void PublishShellChange(Action original, bool preserveModule = false) =>
        PublishShellInput(original, individualSetter: true, preserveModule: preserveModule);
    // ConfigureModules owns a compound input. Its individual setters still each begin before their own input.
    protected void PublishShellBatch(Action original, bool preserveModule = false) =>
        PublishShellInput(original, individualSetter: false, preserveModule: preserveModule);
    private void PublishShellInput(Action original, bool individualSetter, bool preserveModule = false)
    {
        var revision = new object();
        _shellSourceRevision = revision;
        var outer = _shellSourceDepth++ == 0;
        var publisher = _shellPublisher;
        var failures = new PresentationCleanup();
        var entered = false;
        void EnterOriginal() { entered = true; original(); }
        try
        {
            if (publisher is not null)
                failures.Attempt(() => publisher.Begin(revision, preserveModule));
            if (individualSetter && failures.FailureCount == 0 && publisher is not null)
                failures.Attempt(() => publisher.PublishOriginal(revision, EnterOriginal));
            if (!entered) failures.Attempt(EnterOriginal);
        }
        finally
        {
            _shellSourceDepth--;
            if (outer && _shellSourceDepth == 0)
            {
                var latest = _shellPublisher;
                if (failures.FailureCount == 0 && latest is not null)
                    failures.Attempt(() => latest.Complete(_shellSourceRevision));
                else if (latest is not null) failures.Attempt(() => latest.Retire(failures));
            }
        }
        failures.ThrowIfFailed();
    }

    private bool _disposed;
    private bool _admissionClosed;
    private ShellDeviceProfile _deviceProfile = ShellDeviceProfile.Standard;
    private double _foldableHingeGap;
    private double _viewportWidth;
    private double _viewportHeight;
    private double _appliedFontScale = 1d;
    private readonly IAdaptivePostureNavigationPlanner _posturePlanner;
    private IWindowRegionSnapshotSource? _windowRegionSource;
    private WindowRegionSnapshot _currentWindowRegionSnapshot;
    private AdaptivePreservedInteractionState _preservedInteractionState;
    private AdaptiveNavigationPlan _currentNavigationPlan;
    private static readonly AdaptiveLayoutBreakpoints ShellBreakpoints = new(
        navigationRailMinimumWidth: DesignMetrics.CompactBreakpoint,
        multiColumnContentMinimumWidth: DesignMetrics.CompactBreakpoint,
        masterDetailMinimumWidth: 1240,
        expandedContentMinimumWidth: DesignMetrics.ExpandedBreakpoint);
    protected WorkspaceShellViewModel(AppearanceViewModel appearance)
        : this(appearance, posturePlanner: null, windowRegionSource: null) { }

    protected WorkspaceShellViewModel(
        AppearanceViewModel appearance,
        IAdaptivePostureNavigationPlanner? posturePlanner,
        IWindowRegionSnapshotSource? windowRegionSource = null)
    {
        Appearance = appearance;
        Appearance.EffectsChanged += OnAppearanceEffectsChanged;
        _posturePlanner = posturePlanner ?? new AdaptivePostureNavigationPlanner();
        _currentWindowRegionSnapshot = new WindowRegionSnapshot(
            CapabilityKnowledgeKind.Unknown,
            0,
            0,
            0,
            ReadOnlySpan<WindowReservedRegion>.Empty);
        _preservedInteractionState = new AdaptivePreservedInteractionState();
        _currentNavigationPlan = _posturePlanner.Resolve(
            _currentWindowRegionSnapshot,
            _appliedFontScale,
            _preservedInteractionState);
        if (windowRegionSource is not null)
            AttachWindowRegionSource(windowRegionSource);
    }

    public AdaptiveLayoutBreakpoints LayoutBreakpoints => ShellBreakpoints;
    public bool IsLayoutCurrent { get; private set; }
    public WindowRegionSnapshot CurrentWindowRegionSnapshot => _currentWindowRegionSnapshot;
    public AdaptiveNavigationPlan CurrentNavigationPlan => _currentNavigationPlan;
    public AdaptivePreservedInteractionState PreservedInteractionState => _preservedInteractionState;
    public AdaptivePostureMode ResolvedPostureMode => _currentNavigationPlan.ResolvedPosture;
    public AdaptiveNavigationLayoutKind ResolvedNavigationLayoutKind => _currentNavigationPlan.LayoutKind;
    public bool AvoidsHingeOcclusion => _currentNavigationPlan.AvoidsHingeOcclusion;

    public void AttachWindowRegionSource(IWindowRegionSnapshotSource? source)
    {
        if (_disposed || _admissionClosed) return;
        if (ReferenceEquals(_windowRegionSource, source))
        {
            if (source is not null) ApplyWindowRegionSnapshot(source.CurrentSnapshot);
            return;
        }
        if (_windowRegionSource is { } previous)
            previous.SnapshotChanged -= OnWindowRegionSnapshotChanged;
        _windowRegionSource = source;
        if (source is not null)
        {
            source.SnapshotChanged += OnWindowRegionSnapshotChanged;
            ApplyWindowRegionSnapshot(source.CurrentSnapshot);
        }
    }

    public AdaptiveNavigationPlan ApplyWindowRegionSnapshot(
        WindowRegionSnapshot snapshot,
        AdaptivePreservedInteractionState? interactionState = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (_disposed || _admissionClosed) return _currentNavigationPlan;
        if (snapshot.Knowledge == CapabilityKnowledgeKind.Received
            && _currentWindowRegionSnapshot.Knowledge == CapabilityKnowledgeKind.Received
            && snapshot.Generation < _currentWindowRegionSnapshot.Generation)
            return _currentNavigationPlan;

        PublishShellChange(() =>
        {
            if (_disposed || _admissionClosed) return;
            var nextState = interactionState ?? _preservedInteractionState;
            var nextPlan = _posturePlanner.Resolve(snapshot, _appliedFontScale, nextState);
            var (targetProfile, targetHingeGap) = DeriveShellProfileFromPlan(snapshot, nextPlan);

            if (snapshot.Knowledge == CapabilityKnowledgeKind.Received
                && double.IsFinite(snapshot.WindowWidthDip) && snapshot.WindowWidthDip > 0
                && double.IsFinite(snapshot.WindowHeightDip) && snapshot.WindowHeightDip > 0)
            {
                _viewportWidth = snapshot.WindowWidthDip;
                _viewportHeight = snapshot.WindowHeightDip;
            }
            else if (snapshot.Knowledge != CapabilityKnowledgeKind.Received && !IsLayoutCurrent)
            {
                _viewportWidth = 0d;
                _viewportHeight = 0d;
            }

            _currentWindowRegionSnapshot = snapshot;
            _preservedInteractionState = nextState;
            _currentNavigationPlan = nextPlan;

            SetDeviceProfileCore(targetProfile);
            SetFoldableHingeGapCore(targetHingeGap);
            NotifyNavigationPlanChanged();
            PublishWhileAdmitted(() => OnPropertyChanged(nameof(CurrentViewport)));
            PublishWhileAdmitted(() => OnPropertyChanged(nameof(CurrentFormFactor)));
        });

        return _currentNavigationPlan;
    }

    private void OnWindowRegionSnapshotChanged(object? sender, EventArgs args)
    {
        if (_disposed || _admissionClosed || sender is not IWindowRegionSnapshotSource source
            || !ReferenceEquals(_windowRegionSource, source))
            return;

        if (Dispatcher.UIThread.CheckAccess())
            ApplyWindowRegionSnapshot(source.CurrentSnapshot);
        else
            Dispatcher.UIThread.Post(() =>
            {
                if (!_disposed && !_admissionClosed && ReferenceEquals(_windowRegionSource, source))
                    ApplyWindowRegionSnapshot(source.CurrentSnapshot);
            });
    }

    private static (ShellDeviceProfile Profile, double HingeGap) DeriveShellProfileFromPlan(
        WindowRegionSnapshot snapshot,
        AdaptiveNavigationPlan plan)
    {
        if (!plan.IsPostureKnown || snapshot.Knowledge != CapabilityKnowledgeKind.Received)
            return (ShellDeviceProfile.Standard, 0d);

        if (plan.ResolvedPosture == AdaptivePostureMode.SpatialWindow)
            return (ShellDeviceProfile.Spatial, 0d);

        if (plan.ResolvedPosture is AdaptivePostureMode.Book or AdaptivePostureMode.Tabletop)
        {
            WindowReservedRegion? hinge = null;
            for (var i = 0; i < snapshot.Regions.Count; i++)
            {
                if (snapshot.Regions[i].Kind == WindowReservedRegionKind.HingeOrFold)
                {
                    hinge = snapshot.Regions[i];
                    break;
                }
            }

            var minorAxis = hinge is null ? 0d : Math.Min(hinge.Width, hinge.Height);
            var effectiveGap = double.IsFinite(minorAxis) && minorAxis > 0d
                ? minorAxis
                : DesignMetrics.FoldableHingeGap;
            return (ShellDeviceProfile.Foldable, effectiveGap);
        }

        return (ShellDeviceProfile.Standard, 0d);
    }

    private void SetDeviceProfileCore(ShellDeviceProfile value)
    {
        if (_deviceProfile == value) return;
        OnPropertyChanging(nameof(DeviceProfile));
        _deviceProfile = value;
        OnPropertyChanged(nameof(DeviceProfile));
        if (!PublishWhileAdmitted(() => OnPropertyChanged(nameof(CurrentFormFactor)))) return;
        if (!PublishWhileAdmitted(() => OnPropertyChanged(nameof(RecommendedMinTouchTarget)))) return;
        if (!PublishWhileAdmitted(() => OnPropertyChanged(nameof(RecommendedContentPadding)))) return;
        if (!PublishWhileAdmitted(() => OnPropertyChanged(nameof(RecommendedWindowCornerRadius)))) return;
        PublishWhileAdmitted(() => OnPropertyChanged(nameof(RecommendedHingeGap)));
    }

    private void SetFoldableHingeGapCore(double value)
    {
        if (EqualityComparer<double>.Default.Equals(_foldableHingeGap, value)) return;
        OnPropertyChanging(nameof(FoldableHingeGap));
        _foldableHingeGap = value;
        OnPropertyChanged(nameof(FoldableHingeGap));
        if (!PublishWhileAdmitted(() => OnPropertyChanged(nameof(CurrentFormFactor)))) return;
        PublishWhileAdmitted(() => OnPropertyChanged(nameof(RecommendedHingeGap)));
    }

    private void NotifyNavigationPlanChanged()
    {
        if (!PublishWhileAdmitted(() => OnPropertyChanged(nameof(CurrentWindowRegionSnapshot)))) return;
        if (!PublishWhileAdmitted(() => OnPropertyChanged(nameof(CurrentNavigationPlan)))) return;
        if (!PublishWhileAdmitted(() => OnPropertyChanged(nameof(PreservedInteractionState)))) return;
        if (!PublishWhileAdmitted(() => OnPropertyChanged(nameof(ResolvedPostureMode)))) return;
        if (!PublishWhileAdmitted(() => OnPropertyChanged(nameof(ResolvedNavigationLayoutKind)))) return;
        PublishWhileAdmitted(() => OnPropertyChanged(nameof(AvoidsHingeOcclusion)));
    }

    public ShellDeviceProfile DeviceProfile
    {
        get => _deviceProfile;
        set
        {
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            PublishShellChange(() => SetDeviceProfileCore(value));
        }
    }

    public double FoldableHingeGap
    {
        get => _foldableHingeGap;
        set
        {
            if (!double.IsFinite(value) || value < 0) throw new ArgumentOutOfRangeException(nameof(value));
            PublishShellChange(() => SetFoldableHingeGapCore(value));
        }
    }

    public ViewportGeometry CurrentViewport => new(
        _viewportWidth,
        _viewportHeight,
        _appliedFontScale,
        HingeGap: FoldableHingeGap > 0 ? FoldableHingeGap : DeviceProfile == ShellDeviceProfile.Foldable ? DesignMetrics.FoldableHingeGap : 0,
        IsFoldableSpanning: DeviceProfile == ShellDeviceProfile.Foldable,
        IsSpatial: DeviceProfile == ShellDeviceProfile.Spatial);

    public DeviceFormFactorClass CurrentFormFactor =>
        MultiDeviceLayoutClassifier.Classify(CurrentViewport, LayoutBreakpoints);

    public double RecommendedMinTouchTarget =>
        MultiDeviceLayoutClassifier.GetRecommendedMinTouchTarget(CurrentFormFactor);

    public double RecommendedContentPadding =>
        MultiDeviceLayoutClassifier.GetRecommendedContentPadding(CurrentFormFactor);

    public double RecommendedWindowCornerRadius =>
        MultiDeviceLayoutClassifier.GetRecommendedWindowCornerRadius(CurrentFormFactor);

    public double RecommendedHingeGap =>
        MultiDeviceLayoutClassifier.GetRecommendedHingeGap(CurrentViewport);

    public bool TryCreateContinuityEnvelope(DateTimeOffset capturedAtUtc, out DeviceContinuityEnvelope? envelope,
        string? selectionId = null, string? cursorAnchor = null)
    {
        var routeKey = "/" + (SelectedModule?.Id ?? "home");
        var candidate = new DeviceContinuityEnvelope(
            DeviceContinuityLimits.CurrentSchemaVersion,
            "aquavelle",
            routeKey,
            selectionId,
            cursorAnchor,
            CurrentFormFactor,
            capturedAtUtc);
        if (candidate.Validate() != DeviceContinuityValidationStatus.Valid)
        {
            envelope = null;
            return false;
        }
        envelope = candidate;
        return true;
    }

    public abstract string ProductLabel { get; }
    public abstract string ContextLabel { get; }
    private IReadOnlyList<NavigationModule> _modules = [];
    private IReadOnlyList<NavigationModule>? _compactModules;
    public IReadOnlyList<NavigationModule> Modules
    {
        get => _modules;
        protected set => PublishShellChange(() => _modules = value);
    }
    public IReadOnlyList<NavigationModule>? CompactModules
    {
        get => _compactModules;
        protected set => PublishShellChange(() => _compactModules = value);
    }
    public IReadOnlyList<NavigationModule> CompactDestinations => CompactModules ?? Modules;
    public NavigationModule? SelectedCompactModule
    {
        get => CompactDestinations.FirstOrDefault(module => module.Id == (SelectedModule?.CompactDestinationId ?? SelectedModule?.Id));
        set { if (value is not null) Navigate(value.Id); }
    }
    private FlowDirection _textFlowDirection;
    public FlowDirection TextFlowDirection
    {
        get => _textFlowDirection;
        set
        {
            PublishShellChange(() =>
            {
                if (EqualityComparer<FlowDirection>.Default.Equals(_textFlowDirection, value)) return;
                OnPropertyChanging(nameof(TextFlowDirection));
                _textFlowDirection = value;
                OnPropertyChanged(nameof(TextFlowDirection));
            });
        }
    }
    private static readonly Lazy<LocalizationCatalog> CommonOriginal = new(CommonLocalization.CreateOriginal);
    // Standalone hosts use the one generated original; application hosts project their current composition.
    protected virtual string CommonLabel(string key) => CommonOriginal.Value.Messages[key];
    public virtual string DestinationsLabel => CommonLabel("navigation-region");
    public virtual string CurrentDestinationLabel => CommonLabel("current-item");
    public virtual string StorageLabel => Aquavelle.Presentation.Localization.PresentationText.Get("shared.on.this.device");
    public virtual string OpenAssistantLabel => Aquavelle.Presentation.Localization.PresentationText.Get("shared.open.aquavelle.local.assistant");
    public virtual string CloseAssistantLabel => CommonLabel("close-pane");
    public AppearanceViewModel Appearance { get; }
    public AssistantPanelViewModel Assistant { get; protected set; } = null!;
    private NavigationModule? _selectedModule;
    public NavigationModule? SelectedModule
    {
        get => _selectedModule;
        set
        {
            PublishShellChange(() =>
            {
                if (EqualityComparer<NavigationModule?>.Default.Equals(_selectedModule, value)) return;
                OnPropertyChanging(nameof(SelectedModule));
                _selectedModule = value;
                SelectedModuleChanged(value);
                OnPropertyChanged(nameof(SelectedModule));
            });
        }
    }
    private bool _isAssistantOpen;
    public bool IsAssistantOpen
    {
        get => _isAssistantOpen;
        set
        {
            PublishShellBatch(() =>
            {
                if (EqualityComparer<bool>.Default.Equals(_isAssistantOpen, value)) return;
                OnPropertyChanging(nameof(IsAssistantOpen));
                _isAssistantOpen = value;
                SyncSpatialPrimaryNavFlags();
                OnPropertyChanged(nameof(IsAssistantOpen));
                if (!PublishWhileAdmitted(() => OnPropertyChanged(nameof(IsSpatialAskAvaActive)))) return;
                PublishWhileAdmitted(() => OnPropertyChanged(nameof(IsSpatialSettingsActive)));
            }, preserveModule: true);
        }
    }
    [ObservableProperty] private bool _isCompact;
    [ObservableProperty] private bool _isExpanded = true;
    [ObservableProperty] private bool _canDockAssistant;
    private bool _isVendorMode;
    public bool IsVendorMode
    {
        get => _isVendorMode;
        set
        {
            PublishShellChange(() =>
            {
                if (_isVendorMode == value) return;
                OnPropertyChanging(nameof(IsVendorMode));
                _isVendorMode = value;
                OnPropertyChanged(nameof(IsVendorMode));
                if (!PublishWhileAdmitted(() => OnPropertyChanged(nameof(IsMemberMode)))) return;
                PublishWhileAdmitted(() => OnPropertyChanged(nameof(AccountModeSummary)));
            });
        }
    }
    public bool IsMemberMode => !IsVendorMode;
    public string AccountModeSummary => IsVendorMode ? "Vendor" : "Member";
    private string _searchQuery = string.Empty;
    public string SearchQuery
    {
        get => _searchQuery;
        set
        {
            PublishShellChange(() =>
            {
                var next = value ?? string.Empty;
                if (string.Equals(_searchQuery, next, StringComparison.Ordinal)) return;
                OnPropertyChanging(nameof(SearchQuery));
                _searchQuery = next;
                OnPropertyChanged(nameof(SearchQuery));
            });
        }
    }
    private bool IsDarkAppearance =>
        Appearance.Appearance == AppearanceMode.Dark ||
        (Appearance.Appearance != AppearanceMode.Light &&
         Avalonia.Application.Current?.ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark);
    public string ThemeToggleIconId => IsDarkAppearance ? "sun" : "moon";
    public bool ShowChromeDetails => IsExpanded && !IsCompact;
    [ObservableProperty] private bool _isSpatialCompact;

    private AvaloniaList<SpatialNavItem>? _spatialPrimaryNavItems;
    private AvaloniaList<SpatialCollectionItem>? _spatialCollectionItems;

    public AvaloniaList<SpatialNavItem> SpatialPrimaryNavItems => _spatialPrimaryNavItems ??= CreateSpatialPrimaryNavItems();

    public AvaloniaList<SpatialCollectionItem> SpatialCollectionItems => _spatialCollectionItems ??=
    [
        new SpatialCollectionItem { Id = "atlas", Label = "Atlas Encyclopedia", Meta = "4.2k" },
        new SpatialCollectionItem { Id = "market", Label = "Market · Vendors", Meta = "Live" },
        new SpatialCollectionItem { Id = "profile", Label = "Profile" },
    ];

    private AvaloniaList<SpatialNavItem> CreateSpatialPrimaryNavItems()
    {
        var utilityActive = IsSpatialAskAvaActive || IsSpatialSettingsActive;
        var activeSpatial = ActiveSpatialNavId;
        return
        [
            new SpatialNavItem { Id = "stream", Label = "Stream", IconId = "home", IsActive = !utilityActive && activeSpatial == "stream" },
            new SpatialNavItem { Id = "grove", Label = "Grove", IconId = "leaf", Badge = "12", IsActive = !utilityActive && activeSpatial == "grove" },
            new SpatialNavItem { Id = "bloom", Label = "Bloom Showcase", IconId = "sparkles", IsActive = !utilityActive && activeSpatial == "bloom" },
            new SpatialNavItem { Id = "haven", Label = "Nature Havens", IconId = "compass", IsActive = !utilityActive && activeSpatial == "haven" },
        ];
    }

    public string ActiveSpatialNavId => SelectedModule?.Id switch
    {
        "community" => "grove",
        "bloom" => "bloom",
        "haven" => "haven",
        _ => "stream",
    };

    public bool IsSpatialAskAvaActive => SelectedModule?.Id == "ask" || IsAssistantOpen;

    public bool IsSpatialSettingsActive =>
        !IsSpatialAskAvaActive && SelectedModule?.Id is "appearance" or "language" or "recovery" or "about";

    private void SyncSpatialPrimaryNavFlags()
    {
        var items = _spatialPrimaryNavItems;
        if (items is null)
            return;

        var utilityActive = IsSpatialAskAvaActive || IsSpatialSettingsActive;
        var activeSpatial = ActiveSpatialNavId;

        void Apply()
        {
            foreach (var item in items)
            {
                var desired = !utilityActive && string.Equals(item.Id, activeSpatial, StringComparison.Ordinal);
                if (item.IsActive != desired)
                    item.IsActive = desired;
            }
        }

        if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
            Apply();
        else
            Avalonia.Threading.Dispatcher.UIThread.Post(Apply);
    }

    public string ActiveSpatialSectionTitle => SelectedModule?.Id switch
    {
        null or "home" => "Stream",
        "community" => "Grove",
        _ => SelectedModule.Label,
    };
    private double _bodyFontSize = DesignMetrics.FontBody;
    public double BodyFontSize
    {
        get => _bodyFontSize;
        set
        {
            PublishShellChange(() =>
            {
                if (EqualityComparer<double>.Default.Equals(_bodyFontSize, value)) return;
                OnPropertyChanging(nameof(BodyFontSize));
                _bodyFontSize = value;
                BodyFontSizeChanged(value);
                OnPropertyChanged(nameof(BodyFontSize));
            });
        }
    }
    public object? CurrentModule => SelectedModule?.ViewModel;
    public string CurrentTitle => SelectedModule?.Label ?? ProductLabel;
    public string CurrentDescription => SelectedModule?.Description ?? ContextLabel;
    public double HeadingFontSize => IsCompact ? Math.Max(DesignMetrics.FontHeading, BodyFontSize)
        : BodyFontSize * DesignMetrics.FontHeading / DesignMetrics.FontBody;
    public bool ShowDockCompanion => !IsCompact && Appearance.ShowCompanion;
    public bool ShowCompactCompanion => IsCompact && Appearance.ShowCompanion;
    public bool IsCompanionMotionReduced => Appearance.EffectiveReduceMotion || !Appearance.ShowCompanion;

    private void SelectedModuleChanged(NavigationModule? value)
    {
        SyncSpatialPrimaryNavFlags();
        if (!PublishWhileAdmitted(() => OnPropertyChanged(nameof(CurrentModule)))) return;
        if (!PublishWhileAdmitted(() => OnPropertyChanged(nameof(CurrentTitle)))) return;
        if (!PublishWhileAdmitted(() => OnPropertyChanged(nameof(CurrentDescription)))) return;
        if (!PublishWhileAdmitted(() => OnPropertyChanged(nameof(SelectedCompactModule)))) return;
        if (!PublishWhileAdmitted(() => OnPropertyChanged(nameof(ActiveSpatialNavId)))) return;
        if (!PublishWhileAdmitted(() => OnPropertyChanged(nameof(ActiveSpatialSectionTitle)))) return;
        if (!PublishWhileAdmitted(() => OnPropertyChanged(nameof(IsSpatialAskAvaActive)))) return;
        if (!PublishWhileAdmitted(() => OnPropertyChanged(nameof(IsSpatialSettingsActive)))) return;
        ModuleChanged?.Invoke(this, EventArgs.Empty);
    }
    private void BodyFontSizeChanged(double value)
    {
        if (!_admissionClosed) OnPropertyChanged(nameof(HeadingFontSize));
    }
    partial void OnIsCompactChanged(bool value)
    {
        if (!PublishWhileAdmitted(() => OnPropertyChanged(nameof(HeadingFontSize)))) return;
        if (!PublishWhileAdmitted(() => OnPropertyChanged(nameof(ShowDockCompanion)))) return;
        if (!PublishWhileAdmitted(() => OnPropertyChanged(nameof(ShowCompactCompanion)))) return;
        PublishWhileAdmitted(() => OnPropertyChanged(nameof(ShowChromeDetails)));
    }
    partial void OnIsExpandedChanged(bool value)
    {
        PublishWhileAdmitted(() => OnPropertyChanged(nameof(ShowChromeDetails)));
    }
    private void OnAppearanceEffectsChanged(object? sender, EventArgs args)
    {
        if (!PublishWhileAdmitted(() => OnPropertyChanged(nameof(ShowDockCompanion)))) return;
        if (!PublishWhileAdmitted(() => OnPropertyChanged(nameof(ShowCompactCompanion)))) return;
        if (!PublishWhileAdmitted(() => OnPropertyChanged(nameof(IsCompanionMotionReduced)))) return;
        PublishWhileAdmitted(() => OnPropertyChanged(nameof(ThemeToggleIconId)));
    }

    public event EventHandler? ModuleChanged;
    protected void RefreshNavigationLabels()
    {
        foreach (var property in new[] { nameof(Modules), nameof(CompactDestinations), nameof(SelectedCompactModule),
            nameof(CurrentTitle), nameof(CurrentDescription), nameof(ContextLabel), nameof(DestinationsLabel), nameof(CurrentDestinationLabel),
            nameof(StorageLabel), nameof(OpenAssistantLabel), nameof(CloseAssistantLabel) })
            if (!PublishWhileAdmitted(() => OnPropertyChanged(property))) return;
    }
    protected IEnumerable<ICapabilityHandler> NavigationCapabilities(string prefix,
        Func<NavigationModule, CapabilityAvailability> availability) => Modules.Select(module =>
        (ICapabilityHandler)new DelegateCapabilityHandler(
            new(prefix + ".open." + module.Id, Aquavelle.Presentation.Localization.PresentationText.Format("shared.open.destination", module.Label), module.Description, module.Id),
            () => availability(module), ct =>
            {
                ct.ThrowIfCancellationRequested();
                var success = NavigateFromAssistant(module.Id);
                return Task.FromResult(success ? CapabilityResult.Succeeded(Aquavelle.Presentation.Localization.PresentationText.Format("shared.destination.is.open", module.Label), module.Id)
                    : CapabilityResult.Failed(Aquavelle.Presentation.Localization.PresentationText.Get("shared.this.destination.is.unavailable")));
            }));
    public bool Navigate(string destination)
    {
        if (_admissionClosed) return false;
        var module = Modules.FirstOrDefault(item => item.Id == destination);
        if (module is null) return false;
        SelectedModule = module;
        return true;
    }

    public bool NavigateFromAssistant(string destination)
    {
        if (!Navigate(destination)) return false;
        if (!_admissionClosed && !CanDockAssistant) IsAssistantOpen = false;
        return true;
    }

    public void Arrange(double width)
    {
        PublishShellChange(() =>
        {
            if (_admissionClosed) return;
            var revision = _shellSourceRevision;
            bool Current() => !_admissionClosed && ReferenceEquals(revision, _shellSourceRevision);
            var usable = width / Math.Max(1, BodyFontSize / DesignMetrics.FontBody);
            _viewportWidth = double.IsFinite(width) && width > 0 ? width : 0;
            _viewportHeight = _viewportWidth;
            _appliedFontScale = Math.Max(1, BodyFontSize / DesignMetrics.FontBody);
            if (!PublishLayoutWhileCurrent(Current, () => IsCompact = AdaptiveLayoutPolicy.GetNavigationLayout(usable, ShellBreakpoints) == NavigationLayout.BottomBar)) return;
            if (!PublishLayoutWhileCurrent(Current, () => IsExpanded = AdaptiveLayoutPolicy.GetContentLayout(usable, ShellBreakpoints) == ContentLayout.Expanded)) return;
            PublishLayoutWhileCurrent(Current, () => CanDockAssistant = AdaptiveLayoutPolicy.UseMasterDetail(usable, ShellBreakpoints));
        });
    }

    /// <summary>The host supplies only the canonical frame's current public outcomes, never placement arithmetic.</summary>
    public void PublishLayoutState(bool current, NavigationLayout navigation, bool assistantDocked, double availableWidth, double appliedFontScale)
    {
        PublishShellChange(() =>
        {
            if (_admissionClosed) return;
            var revision = _shellSourceRevision;
            PublishLayoutStateCore(current, navigation, assistantDocked, availableWidth, appliedFontScale,
                () => !_admissionClosed && ReferenceEquals(revision, _shellSourceRevision));
        });
    }
    internal void PublishOwnedLayoutState(ShellPublisher publisher, object revision, bool current,
        NavigationLayout navigation, bool assistantDocked, double availableWidth, double appliedFontScale, double availableHeight = 0)
    {
        bool Current() => OwnsShellPublisher(publisher, revision);
        if (Current()) PublishLayoutStateCore(current, navigation, assistantDocked, availableWidth, appliedFontScale, Current, availableHeight);
    }
    private void PublishLayoutStateCore(bool current, NavigationLayout navigation, bool assistantDocked,
        double availableWidth, double appliedFontScale, Func<bool> owns, double availableHeight = 0)
    {
        if (!owns()) return;
        current &= double.IsFinite(availableWidth) && availableWidth > 0 && double.IsFinite(appliedFontScale) && appliedFontScale > 0;
        _viewportWidth = current ? availableWidth : 0;
        _viewportHeight = current ? (double.IsFinite(availableHeight) && availableHeight > 0 ? availableHeight : availableWidth) : 0;
        _appliedFontScale = current ? appliedFontScale : 1d;
        if (IsLayoutCurrent != current)
        {
            IsLayoutCurrent = current;
            if (!PublishLayoutWhileCurrent(owns, () => OnPropertyChanged(nameof(IsLayoutCurrent)))) return;
        }
        if (current)
        {
            if (!PublishLayoutWhileCurrent(owns, () => IsCompact = navigation == NavigationLayout.BottomBar)) return;
            if (!PublishLayoutWhileCurrent(owns, () => IsExpanded = AdaptiveLayoutPolicy.GetContentLayout(availableWidth, appliedFontScale, ShellBreakpoints) == ContentLayout.Expanded)) return;
        }
        PublishLayoutWhileCurrent(owns, () => CanDockAssistant = current && assistantDocked);
    }
    private bool PublishLayoutWhileCurrent(Func<bool> owns, Action publication)
    {
        if (!owns()) return false;
        publication();
        return owns();
    }

    [RelayCommand] private void OpenAssistant() { if (!_admissionClosed) IsAssistantOpen = true; }
    [RelayCommand] private void CloseAssistant() { if (!_admissionClosed) IsAssistantOpen = false; }
    [RelayCommand] private void SelectMemberMode() => IsVendorMode = false;
    [RelayCommand] private void SelectVendorMode() => IsVendorMode = true;
    [RelayCommand] private void ToggleAccountMode() { if (!_admissionClosed) IsVendorMode = !IsVendorMode; }
    [RelayCommand] private void OpenSearch() { if (!_admissionClosed) Navigate("explore"); }
    [RelayCommand] private void OpenAskAva()
    {
        if (_admissionClosed) return;
        if (!Navigate("ask")) IsAssistantOpen = true;
    }
    [RelayCommand] private void OpenSettings() { if (!_admissionClosed) Navigate("appearance"); }
    [RelayCommand] private void OpenWorkspace()
    {
        if (_admissionClosed) return;
        if (!Navigate("workspace")) Navigate("profile");
    }

    public bool OpenSpatialDestination(string destination) => destination switch
    {
        "stream" => Navigate("home"),
        "grove" => Navigate("community"),
        _ => Navigate(destination),
    };

    public bool OpenSpatialCollection(string collectionId) => collectionId switch
    {
        "atlas" => Navigate("atlas"),
        "market" => Navigate("market"),
        "profile" => Navigate("profile"),
        _ => Navigate(collectionId),
    };
    [RelayCommand] private void ToggleTheme()
    {
        if (_admissionClosed) return;
        Appearance.Appearance = IsDarkAppearance ? AppearanceMode.Light : AppearanceMode.Dark;
    }
    [RelayCommand] private void OpenShare()
    {
        if (_admissionClosed) return;
        if (!Navigate("create")) IsAssistantOpen = true;
    }
    private bool PublishWhileAdmitted(Action publication)
    {
        if (_admissionClosed) return false;
        publication();
        return !_admissionClosed;
    }
    // Admission closes independently of the once-only physical cleanup sequence.
    protected void CloseAdmission() => _admissionClosed = true;

    public virtual void Dispose()
    {
        if (_disposed) return; _disposed = true;
        CloseAdmission();
        var cleanup = new PresentationCleanup();
        if (_windowRegionSource is { } regionSource)
        {
            cleanup.Attempt(() => regionSource.SnapshotChanged -= OnWindowRegionSnapshotChanged);
            _windowRegionSource = null;
        }
        var publisher = _shellPublisher;
        if (publisher is not null) cleanup.Attempt(() => ReleaseShellPublisher(publisher, cleanup));
        cleanup.Attempt(() => Appearance.EffectsChanged -= OnAppearanceEffectsChanged);
        cleanup.Attempt(() => Assistant?.Dispose());
        cleanup.Attempt(Appearance.Dispose);
        cleanup.ThrowIfFailed();
    }
}
