// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using Innvt.Framework.Core.Lifetime;
using Innvt.Framework.Core.Recovery;
using Aquavelle.UI.Recovery;
using Aquavelle.UI.Features.Connected;
using Aquavelle.Assistant.Core;
using Aquavelle.Presentation.Assistant;
using Aquavelle.Presentation.Preferences;
using Aquavelle.Presentation.Shell;
using Aquavelle.UI.Features.Home;
using Aquavelle.UI.Features.Onboarding;
using Aquavelle.UI.Features.Profile;
using Aquavelle.UI.Features.Welcome;
#if !INNVT_FRAMEWORK_OPENSOURCE
using Innvt.Framework.Abstractions.Lifecycle;
using Innvt.Framework.Abstractions.Onboarding;
using Innvt.Framework.Avalonia.Controls;
using Innvt.Framework.Avalonia.Controls.Onboarding;
#else
using Innvt.Framework.Contracts.Onboarding;
#endif
using CommunityToolkit.Mvvm.Input;
using Aquavelle.UI.Localization;
using Innvt.Framework.Avalonia.Presentation;
using CapabilityMessageKind = Innvt.Framework.Core.Capabilities.CapabilityMessageKind;

namespace Aquavelle.UI.Shell;

public sealed class MainViewModel : WorkspaceShellViewModel
{
    public override string ProductLabel => "Aquavelle";
    public override string ContextLabel => Workspace?.Session.ContextName ?? AppText.Get("nav.local.context");
    public PlatformWorkspace? Workspace { get; }
    // Retain the original memory participants; a checkpoint never resolves departure.
    internal FormRecoverySession<LocalProfileRawForm> LocalProfileForm { get; }
    internal FormRecoverySession<LocalWorkspaceRawForm>? LocalWorkspaceForm { get; }
    internal FormRecoverySession<LanguageRawForm>? LanguageForm { get; }
    public WelcomeViewModel? Welcome { get; }
    public AquavelleOnboardingCoordinator? Onboarding { get; }
    private bool _showWelcome;
    private bool _showStartupRecovery;
    private bool _showOnboarding;
    private bool _showWhatsNew;
    private bool _showBackupPreferencesSheet;
    private bool _showTermsSheet;
    private bool _isStartupRecoveryBusy;
    private string? _startupRecoveryBusyMessage;
    private string? _startupRecoveryStatusMessage;
    private Action? _quitHandler;
    private Func<CancellationToken, Task<string>>? _archiveAndResetOverride;
    private Func<CancellationToken, Task>? _legacyMigrationOverride;
    private Func<CancellationToken, Task<bool>>? _restoreFromBackupOverride;
    private string? _backupSummaryOverride;
    private bool _disposed;
    private bool _stopping;
    private bool _refreshPending;
    private bool _refreshRunning;
    private Task _refreshTask = Task.CompletedTask;
    private Task _refreshObserver = Task.CompletedTask;
    private readonly OperationAdmission _initialization = new(2);
    private readonly OperationAdmission _refresh = new(1);
    private Exception? _operationFailure;
    private Action<Exception>? _operationDiagnostic;
    private void RecordOperationFailure(Exception error)
    { _operationFailure ??= error; _operationDiagnostic?.Invoke(error); }
    internal void SetOperationDiagnostic(Action<Exception> diagnostic)
    {
        _operationDiagnostic = diagnostic;
        Profile.OperationDiagnostic = diagnostic;
        Appearance.OperationDiagnostic = diagnostic;
        Assistant.OperationDiagnostic = diagnostic;
        Workspace?.SetOperationDiagnostic(diagnostic);
    }
    internal bool TryResolveDeparture()
    {
        if (ShowStartupRecovery) return true;
        if (Profile.IsInitializing || Profile.IsSaving)
        { Navigate("profile"); Profile.SaveMessage = AppText.Get("ui.departure.wait.profile"); return false; }
        if (Profile.IsDirty)
        { Navigate("profile"); Profile.SaveMessage = AppText.Get("ui.departure.profile"); return false; }
        if (Workspace is { } workspace)
        {
            if (workspace.Local.IsBusy)
            { Navigate("workspace"); workspace.Local.Message = AppText.Get("ui.departure.wait.workspace"); return false; }
            if (workspace.Local.HasProjectDraft || workspace.Local.HasEntryDraft)
            { Navigate("workspace"); workspace.Local.Message = AppText.Get("ui.save.or.discard.your.current.draft.first"); return false; }
            if (workspace.Session.IsBusy)
            { Navigate("profile"); workspace.Session.Message = AppText.Get("ui.departure.wait.connection"); return false; }
            if (workspace.Session.HasConnectionDraft)
            { Navigate("profile"); workspace.Session.Message = AppText.Get("ui.departure.connection"); return false; }
            if (workspace.Session.HasProfileCreationDraft)
            { Navigate("profile"); workspace.Session.Message = AppText.Get("ui.departure.creation"); return false; }
            if (workspace.Language.IsSaving || workspace.Language.IsDirty)
            { Navigate("language"); workspace.Language.Message = AppText.Get("ui.departure.language"); return false; }
            if (workspace.Recovery.IsBusy || workspace.Recovery.HasPreview || workspace.Recovery.Password.Length != 0)
            { Navigate("recovery"); workspace.Recovery.Message = AppText.Get("ui.departure.recovery"); return false; }
            if (workspace.Market.HasPendingUploadWork)
            { Navigate("market"); workspace.Market.NotifyDepartureHold(waiting: true); return false; }
            if (workspace.Market.HasDraft)
            { Navigate("market"); workspace.Market.NotifyDepartureHold(waiting: false); return false; }
            if (workspace.Haven.HasPendingUploadWork)
            { Navigate("haven"); workspace.Haven.NotifyDepartureHold(waiting: true); return false; }
            if (workspace.Haven.HasDraft)
            { Navigate("haven"); workspace.Haven.NotifyDepartureHold(waiting: false); return false; }
        }
        if (Appearance.HasUnresolvedPreferences)
        { Navigate("appearance"); Appearance.SaveMessage = Aquavelle.Presentation.Localization.PresentationText.Get("shared.appearance.departure.review"); return false; }
        return true;
    }

    internal void SealInteractiveAdmission()
    {
        _stopping = true;
        LocalProfileForm.CloseInput(); LocalWorkspaceForm?.CloseInput();
        LanguageForm?.CloseInput();
        CloseAdmission(); // Pure inherited boolean closure: no callbacks or cancellation.
        _initialization.CloseAdmission(); _refresh.CloseAdmission();
        Profile.SealInteractiveAdmission(); Appearance.SealInteractiveAdmission(); Assistant.SealInteractiveAdmission();
        Workspace?.SealInteractiveAdmission();
    }
    internal async Task PrepareShutdownAsync()
    {
        SealInteractiveAdmission();
        var failures = new PresentationCleanup();
        var startup = _initialization.CloseAdmission();
        var refresh = _refresh.CloseAdmission();
        var profile = Profile.BeginStop(failures);
        var appearance = Appearance.BeginStop();
        var assistant = Assistant.BeginStop(failures);
        var workspace = Workspace?.BeginStop(failures) ?? Task.CompletedTask;
        // Keep the actual join alive even after an immediate cancellation failure is reported.
        try { failures.ThrowIfFailed(); }
        catch (Exception error) { RecordOperationFailure(error); }
        await Task.WhenAll(startup, refresh, _refreshTask, _refreshObserver, profile, appearance, assistant, workspace);
        failures.ThrowIfFailed(); ThrowOperationFailure();
        if (Workspace is not null) await Workspace.FinishShutdownAsync();
        ThrowOperationFailure();
    }
    private void ThrowOperationFailure()
    {
        var error = _operationFailure ?? Profile.OperationFailure ?? Appearance.OperationFailure ?? Assistant.OperationFailure;
        if (error is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
        Workspace?.ThrowOperationFailure();
    }
    private IReadOnlyDictionary<CapabilityMessageKind, string> _assistantMessages = ReadAssistantMessages();
    public bool ShowWelcome
    {
        get => _showWelcome;
        private set
        {
            PublishShellChange(() =>
            {
                if (_showWelcome == value) return;
                OnPropertyChanging(nameof(ShowWelcome));
                OnPropertyChanging(nameof(IsWorkspaceShellVisible));
                OnPropertyChanging(nameof(ActiveStartupStage));
                _showWelcome = value;
                OnPropertyChanged(nameof(ShowWelcome));
                OnPropertyChanged(nameof(IsWorkspaceShellVisible));
                OnPropertyChanged(nameof(ActiveStartupStage));
            });
        }
    }

    public bool ShowStartupRecovery
    {
        get => _showStartupRecovery;
        private set
        {
            PublishShellChange(() =>
            {
                if (_showStartupRecovery == value) return;
                OnPropertyChanging(nameof(ShowStartupRecovery));
                OnPropertyChanging(nameof(IsWorkspaceShellVisible));
                OnPropertyChanging(nameof(ActiveStartupStage));
                _showStartupRecovery = value;
                OnPropertyChanged(nameof(ShowStartupRecovery));
                OnPropertyChanged(nameof(IsWorkspaceShellVisible));
                OnPropertyChanged(nameof(ActiveStartupStage));
            });
        }
    }

    public bool ShowOnboarding
    {
        get => _showOnboarding;
        private set
        {
            PublishShellChange(() =>
            {
                if (_showOnboarding == value) return;
                OnPropertyChanging(nameof(ShowOnboarding));
                OnPropertyChanging(nameof(IsWorkspaceShellVisible));
                OnPropertyChanging(nameof(ActiveStartupStage));
                _showOnboarding = value;
                OnPropertyChanged(nameof(ShowOnboarding));
                OnPropertyChanged(nameof(IsWorkspaceShellVisible));
                OnPropertyChanged(nameof(ActiveStartupStage));
            });
        }
    }

    public bool IsWorkspaceShellVisible => !ShowWelcome && !ShowStartupRecovery && !ShowOnboarding && !ShowWhatsNew;

    public bool ShowWhatsNew
    {
        get => _showWhatsNew;
        private set
        {
            if (_showWhatsNew == value) return;
            OnPropertyChanging(nameof(ShowWhatsNew));
            OnPropertyChanging(nameof(IsWorkspaceShellVisible));
            OnPropertyChanging(nameof(ActiveStartupStage));
            _showWhatsNew = value;
            OnPropertyChanged(nameof(ShowWhatsNew));
            OnPropertyChanged(nameof(IsWorkspaceShellVisible));
            OnPropertyChanged(nameof(ActiveStartupStage));
        }
    }

#if !INNVT_FRAMEWORK_OPENSOURCE
    public InnvtStartupStage ActiveStartupStage =>
        ShowStartupRecovery
            ? InnvtStartupStage.StartupRecovery
            : ShowOnboarding
                ? InnvtStartupStage.FirstTimeOnboarding
                : ShowWhatsNew
                    ? InnvtStartupStage.WhatsNew
                    : InnvtStartupStage.Workspace;

    public InnvtStartupRecoveryReason StartupRecoveryReason =>
        AquavelleStartupRecovery.ClassifyReason(Profile.LastInitializationException, Profile.StartupRecoveryDetails);

    public bool CanMigrateLegacyStartupWorkspace =>
        StartupRecoveryReason == InnvtStartupRecoveryReason.LegacyMigrationAvailable;

    public bool CanRetryStartupRecovery =>
        StartupRecoveryReason != InnvtStartupRecoveryReason.DowngradeRequired;
#else
    public AquavelleStartupStage ActiveStartupStage =>
        ShowStartupRecovery
            ? AquavelleStartupStage.StartupRecovery
            : ShowOnboarding
                ? AquavelleStartupStage.FirstTimeOnboarding
                : ShowWhatsNew
                    ? AquavelleStartupStage.WhatsNew
                    : AquavelleStartupStage.Workspace;

    public AquavelleStartupRecoveryReason StartupRecoveryReason =>
        AquavelleStartupRecovery.ClassifyReason(Profile.LastInitializationException, Profile.StartupRecoveryDetails);

    public bool CanMigrateLegacyStartupWorkspace =>
        StartupRecoveryReason == AquavelleStartupRecoveryReason.LegacyMigrationAvailable;

    public bool CanRetryStartupRecovery =>
        StartupRecoveryReason != AquavelleStartupRecoveryReason.DowngradeRequired;
#endif

    public string? StartupRecoveryDiagnostics =>
        AquavelleStartupRecovery.BuildSafeDiagnostics(Profile.StartupRecoveryDetails, Profile.LastInitializationException);

    public string? StartupRecoveryArchivePreview =>
        Onboarding is null ? null : AquavelleStartupRecovery.GetArchiveDestinationPreview(Onboarding.StorageIdentity);

    public string? StartupRecoveryBackupSummary =>
        _backupSummaryOverride ?? AquavelleStartupRecovery.TryDiscoverLatestBackupSummary(Onboarding);

    public bool CanRestoreFromBackup =>
        _restoreFromBackupOverride is not null || !string.IsNullOrWhiteSpace(StartupRecoveryBackupSummary);

    public bool CanArchiveAndStartFresh => Onboarding is not null || _archiveAndResetOverride is not null;

    public bool IsStartupRecoveryBusy
    {
        get => _isStartupRecoveryBusy;
        private set
        {
            if (_isStartupRecoveryBusy == value) return;
            OnPropertyChanging(nameof(IsStartupRecoveryBusy));
            _isStartupRecoveryBusy = value;
            OnPropertyChanged(nameof(IsStartupRecoveryBusy));
        }
    }

    public string? StartupRecoveryBusyMessage
    {
        get => _startupRecoveryBusyMessage;
        private set
        {
            if (_startupRecoveryBusyMessage == value) return;
            OnPropertyChanging(nameof(StartupRecoveryBusyMessage));
            _startupRecoveryBusyMessage = value;
            OnPropertyChanged(nameof(StartupRecoveryBusyMessage));
        }
    }

    public string? StartupRecoveryStatusMessage
    {
        get => _startupRecoveryStatusMessage;
        private set
        {
            if (_startupRecoveryStatusMessage == value) return;
            OnPropertyChanging(nameof(StartupRecoveryStatusMessage));
            _startupRecoveryStatusMessage = value;
            OnPropertyChanged(nameof(StartupRecoveryStatusMessage));
        }
    }

    public IAsyncRelayCommand RetryStartupRecoveryCommand { get; }
    public IAsyncRelayCommand MigrateLegacyStartupWorkspaceCommand { get; }
    public IAsyncRelayCommand RestoreFromBackupCommand { get; }
    public IAsyncRelayCommand ArchiveAndStartFreshCommand { get; }
    public IRelayCommand QuitStartupRecoveryCommand { get; }

    internal void AttachQuitHandler(Action? quitHandler) => _quitHandler = quitHandler;

    internal void AttachArchiveAndResetHandler(Func<CancellationToken, Task<string>>? handler)
    {
        _archiveAndResetOverride = handler;
        OnPropertyChanged(nameof(CanArchiveAndStartFresh));
    }

    internal void AttachLegacyMigrationHandler(Func<CancellationToken, Task>? handler) => _legacyMigrationOverride = handler;

    internal void AttachRestoreFromBackupHandler(Func<CancellationToken, Task<bool>>? handler, string? summaryPreview = null)
    {
        _restoreFromBackupOverride = handler;
        _backupSummaryOverride = summaryPreview;
        OnPropertyChanged(nameof(StartupRecoveryBackupSummary));
        OnPropertyChanged(nameof(CanRestoreFromBackup));
    }

    public bool ShowBackupPreferencesSheet
    {
        get => _showBackupPreferencesSheet;
        private set
        {
            if (_showBackupPreferencesSheet == value) return;
            OnPropertyChanging(nameof(ShowBackupPreferencesSheet));
            OnPropertyChanging(nameof(HasSettingsSheet));
            _showBackupPreferencesSheet = value;
            OnPropertyChanged(nameof(ShowBackupPreferencesSheet));
            OnPropertyChanged(nameof(HasSettingsSheet));
        }
    }

    public bool ShowTermsSheet
    {
        get => _showTermsSheet;
        private set
        {
            if (_showTermsSheet == value) return;
            OnPropertyChanging(nameof(ShowTermsSheet));
            OnPropertyChanging(nameof(HasSettingsSheet));
            _showTermsSheet = value;
            OnPropertyChanged(nameof(ShowTermsSheet));
            OnPropertyChanged(nameof(HasSettingsSheet));
        }
    }

    public bool HasSettingsSheet => ShowBackupPreferencesSheet || ShowTermsSheet;

    public IRelayCommand OpenWhatsNewCommand { get; }
    public IRelayCommand OpenTermsCommand { get; }
    public IRelayCommand OpenBackupPreferencesCommand { get; }
    public IRelayCommand DismissWhatsNewCommand { get; }
    public IRelayCommand DismissSettingsSheetCommand { get; }
    protected override string CommonLabel(string key) => Workspace?.Locale.ResolveCommon(key).Value.Text ?? base.CommonLabel(key);
    public override string StorageLabel => Workspace?.Locale["local"] ?? base.StorageLabel;
    public override string OpenAssistantLabel => Workspace?.Locale["openAssistant"] ?? base.OpenAssistantLabel;
    public LocalProfileViewModel Profile { get; }

    private readonly Action<Action>? _originalConnectedPresentationPublisher;
    private readonly Action<Action>? _originalLocalePresentationPublisher;
    private void PublishConnectedPresentationInput(Action original)
    {
        if (_disposed || _stopping || Workspace is null
            || !ReferenceEquals(Workspace.Session.OriginalPresentationPublisher, _originalConnectedPresentationPublisher))
        { original(); return; }
        // This actual source owner closes its retained shell cohort before the original Session input.
        PublishShellChange(original);
    }

    private void PublishLocalePresentationInput(Action original)
    {
        if (_disposed || _stopping || Workspace is null
            || !ReferenceEquals(Workspace.Locale.OriginalPresentationPublisher, _originalLocalePresentationPublisher))
        { original(); return; }
        PublishShellBatch(original); // Same Main owner, before the original locale backing/resources.
    }

    public MainViewModel(
        LocalProfileViewModel profile,
        AppearanceViewModel appearance,
        PlatformWorkspace? workspace = null,
        AquavelleOnboardingCoordinator? onboarding = null) : base(appearance)
    {
        Profile = profile; Workspace = workspace; Onboarding = onboarding;
        LocalProfileForm = profile.FormRecovery;
        LocalWorkspaceForm = workspace?.Local.FormRecovery;
        LanguageForm = workspace?.Language.FormRecovery;

        OpenWhatsNewCommand = new RelayCommand(() =>
        {
            if (_disposed || _stopping || Onboarding is null) return;
            ShowBackupPreferencesSheet = false;
            ShowTermsSheet = false;
            ShowWhatsNew = true;
        });
        OpenTermsCommand = new RelayCommand(() =>
        {
            if (_disposed || _stopping || Onboarding is null) return;
            ShowBackupPreferencesSheet = false;
            ShowWhatsNew = false;
            ShowTermsSheet = true;
        });
        OpenBackupPreferencesCommand = new RelayCommand(() =>
        {
            if (_disposed || _stopping || Onboarding is null) return;
            ShowTermsSheet = false;
            ShowWhatsNew = false;
            ShowBackupPreferencesSheet = true;
        });
        DismissWhatsNewCommand = new RelayCommand(() =>
        {
            if (_disposed || _stopping) return;
            Onboarding?.MarkWhatsNewSeen();
            ShowWhatsNew = false;
        });
        DismissSettingsSheetCommand = new RelayCommand(() =>
        {
            if (_disposed || _stopping) return;
            ShowBackupPreferencesSheet = false;
            ShowTermsSheet = false;
        });
        RetryStartupRecoveryCommand = new AsyncRelayCommand(RetryStartupRecoveryAsync);
        MigrateLegacyStartupWorkspaceCommand = new AsyncRelayCommand(MigrateLegacyStartupWorkspaceAsync);
        RestoreFromBackupCommand = new AsyncRelayCommand(RestoreFromBackupAsync);
        ArchiveAndStartFreshCommand = new AsyncRelayCommand(ArchiveAndStartFreshAsync);
        QuitStartupRecoveryCommand = new RelayCommand(QuitStartupRecovery);

        if (workspace is not null)
        {
            Welcome = new(profile, appearance, workspace.Locale, () => { if (Profile.IsReady) ShowWelcome = false; }, isVendor => IsVendorMode = isVendor);
            if (onboarding is not null)
            {
                _showStartupRecovery = Profile.HasError;
                ApplyOnboardingRouteCore(onboarding.EvaluateStartupRoute(hasReleaseHighlights: true), notify: false);
                _showWelcome = false;
            }
            else
            {
                ShowWelcome = true;
            }
        }
        BodyFontSize = profile.BodyFontSize;
        Modules = [new("home", AppText.Get("home"), Aquavelle.UI.Localization.AppText.Get("ui.a.calm.place.to.begin"), new HomeViewModel(this, profile), "home"),
            new("profile", AppText.Get("profile"), Aquavelle.UI.Localization.AppText.Get("ui.preferences.that.stay.on.this.device"), profile, "profile"),
            new("appearance", AppText.Get("appearance"), Aquavelle.UI.Localization.AppText.Get("ui.make.your.workspace.comfortable"), appearance, "appearance")];
        if (workspace is not null) ConfigureModules();
        SelectedModule = Modules[0];
        var handlers = NavigationCapabilities("app", module => module.Id == "profile" && !Profile.IsReady
            ? CapabilityAvailability.Unavailable(Aquavelle.UI.Localization.AppText.Get("ui.open.your.local.workspace.first.you.can.retry.from.home"))
            : CapabilityAvailability.Ready).ToList();
        handlers.Add(new DelegateCapabilityHandler(new("app.status", Aquavelle.UI.Localization.AppText.Get("ui.check.local.workspace"), Aquavelle.UI.Localization.AppText.Get("ui.show.the.current.storage.readiness.on.this.device")),
            () => CapabilityAvailability.Ready, ct =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(CapabilityResult.Succeeded(Profile.StatusMessage));
            }));
        Assistant = new AssistantPanelViewModel(new AquavelleAssistant(new CapabilityRegistry(handlers, ResolveAssistantMessage)),
            descriptor => Modules.FirstOrDefault(module => module.Id == descriptor.Destination)?.IconId ?? "check",
            descriptor => Modules.FirstOrDefault(module => module.Id == descriptor.Destination)?.UsesCompanionMark == true);
        Profile.PropertyChanged += OnProfileChanged;
        if (workspace is not null)
        {
            _originalConnectedPresentationPublisher = PublishConnectedPresentationInput;
            workspace.Session.OriginalPresentationPublisher = _originalConnectedPresentationPublisher;
            _originalLocalePresentationPublisher = PublishLocalePresentationInput;
            workspace.Locale.OriginalPresentationPublisher = _originalLocalePresentationPublisher;
            workspace.Locale.Changed += OnLocaleChanged;
            workspace.Session.ContextChanged += OnCloudContextChanged;
            workspace.Recovery.Restored += OnRestored;
            ModuleChanged += OnModuleChanged;
            PropertyChanged += OnShellChanged;
        }
    }

    public Task InitializeAsync() => _disposed || _stopping ? Task.CompletedTask
        : ConnectedFeatureViewModel.StartOwned(_initialization, InitializeCoreAsync, RecordOperationFailure,
            () => { if (!_disposed && !_stopping) Profile.StatusMessage = AppText.Get("retry"); });
    private async Task InitializeCoreAsync()
    {
        if (_disposed || _stopping) return;
        var workspace = Workspace;
        using var initialEditor = workspace?.Language.CaptureInitialLocaleEditor();
        var local = Profile.InitializeCommand.ExecuteAsync(null);
        if (_disposed || _stopping) { await local; return; }
        var appearance = Appearance.InitializeAsync();
        var publications = new PresentationCleanup();
        if (!_disposed && !_stopping && workspace is not null)
        {
            LocaleInitializationOperation? initialization = null;
            try
            {
                var actual = workspace.Locale.InitializeAsync(); initialization = workspace.Locale.LastInitialization;
                await actual;
                if (!_disposed && !_stopping && initialization is not null
                    && workspace.Language.CanCompleteInitialLocale(initialEditor!, initialization))
                {
                    OnLocaleChanged(this, EventArgs.Empty);
                    if (!_disposed && !_stopping) workspace.Language.TryReloadInitialLocale(initialEditor!, initialization);
                }
            }
            catch (Exception error)
            {
                if (initialization?.ServiceTask?.IsCompletedSuccessfully == true) initialization.CompletionFailure ??= error;
                if (!_disposed && !_stopping)
                {
                    try { workspace.Language.TryPublishInitialLocaleWarning(initialEditor!, initialization,
                        Aquavelle.UI.Localization.AppText.Get("ui.existing.language.preferences.need.attention.and.have.been.kept.the")); }
                    catch (Exception warning) { publications.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(warning).Throw()); }
                }
            }
        }
        try { await Task.WhenAll(local, appearance); }
        catch (Exception error) { publications.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
        publications.ThrowIfFailed();
        if (_disposed || _stopping) return;
        if (Onboarding is null)
            ShowWelcome = workspace is not null && !Profile.IsReady;
        if (_disposed || _stopping) return;
        // Cloud discovery and restored sign-in never delay the local first usable view.
        if (workspace is not null) await workspace.Session.InitializeAsync();
    }
    private void ConfigureModules() => PublishShellBatch(ConfigureModulesCore);
    private void ConfigureModulesCore()
    {
        var w = Workspace!; var locale = w.Locale; var selected = SelectedModule?.Id ?? "home";
        w.Local.CaptureWatchParentScope = () =>
        {
            var originalProfile = Profile; var originalInput = originalProfile.FormRecovery;
            if (_disposed || _stopping || !originalProfile.IsReady || !IsWorkspaceShellVisible || !ReferenceEquals(w, Workspace)
                || !originalInput.TryGetOwnedInputStamp(out var captured)) return null;
            var version = captured.InputVersion;
            return () => !_disposed && !_stopping && ReferenceEquals(w, Workspace) && ReferenceEquals(Profile, originalProfile)
                && originalProfile.IsReady && IsWorkspaceShellVisible && originalInput.TryGetOwnedInputStamp(out var current)
                && current.InputVersion == version;
        };
        w.Local.WatchParentCurrent = () => !_disposed && !_stopping && Profile.IsReady && IsWorkspaceShellVisible
            && ReferenceEquals(w, Workspace) && SelectedModule?.Id == "workspace";
        w.Local.WatchContinueOriginal = () =>
        {
            if (_disposed || _stopping || !Profile.IsReady || !IsWorkspaceShellVisible || !ReferenceEquals(w, Workspace)) return false;
            Navigate("workspace"); return !_disposed && !_stopping && SelectedModule?.Id == "workspace";
        };
        var home = Modules.FirstOrDefault(module => module.Id == "home")?.ViewModel as HomeViewModel ?? new HomeViewModel(this, Profile);
        FeatureShortcut Shortcut(string id, string description, Action? prepare = null, bool requiresConnection = false) => new(locale[id], description, id switch
        { "workspace" => "project", "recovery" => "save", "bloom" => "folder", "market" => "folder", "haven" => "home", "atlas" => "search", "ask" => "help", _ => "profile" },
            new RelayCommand(() =>
            {
                if (_disposed || _stopping) return;
                if (requiresConnection && !w.Session.AcceptsConnectedWork)
                { Navigate("profile"); w.Session.ShowLocalOnlyGuidance(); return; }
                prepare?.Invoke(); Navigate(id);
            })) { UsesCompanionMark = id == "ask" };
        var create = new FeatureHubViewModel(locale["nav.create.description"],
            [Shortcut("projects", locale["nav.projects.create"], w.Projects.NewProject, requiresConnection: true), Shortcut("workspace", locale["nav.workspace.create"], () => w.Local.NewProjectCommand.Execute(null)),
             Shortcut("bloom", locale["nav.bloom.create"], w.Bloom.NewDocument, requiresConnection: true),
             Shortcut("market", locale["nav.market.create"], w.Market.NewDraft, requiresConnection: true),
             Shortcut("haven", locale["nav.haven.create"], w.Haven.NewDraft, requiresConnection: true),
             Shortcut("atlas", locale["nav.atlas.create"], w.Atlas.NewDocument, requiresConnection: true)]);
        var explore = new FeatureHubViewModel(locale["nav.explore.description"],
            [Shortcut("bloom", locale["nav.bloom.description"]), Shortcut("market", locale["nav.market.description"]),
             Shortcut("haven", locale["nav.haven.description"]), Shortcut("atlas", locale["nav.atlas.description"]), Shortcut("ask", locale["nav.ask.description"])]);
        foreach (var document in new[] { w.Stream, w.Bloom, w.Atlas }) document.OpenPublicProfile = async id => { Navigate("profile"); await w.People.OpenProfileAsync(id); };
        w.Grove.OpenPublicProfile = async id => { Navigate("profile"); await w.People.OpenProfileAsync(id); };
        foreach (var document in new[] { w.Bloom, w.Atlas }) document.OfferDiscussionContext = (context, sourceCurrent) =>
        {
            var accepted = false; var entered = false;
            PublishShellBatch(() =>
            {
                if (entered) return; entered = true;
                if (_disposed || _stopping || !ReferenceEquals(w, Workspace) || !sourceCurrent()) return;
                accepted = w.Grove.TryPublishDiscussionContext(context, requireEmpty: true, sourceCurrent: sourceCurrent);
                if (accepted && !_disposed && !_stopping && ReferenceEquals(w, Workspace) && sourceCurrent()) Navigate("community");
            });
            return accepted;
        };
        w.Projects.OfferProjectDiscussion = (summary, sourceCurrent) =>
        {
            var accepted = false; var entered = false;
            PublishShellBatch(() =>
            {
                if (entered) return; entered = true;
                if (_disposed || _stopping || !ReferenceEquals(w, Workspace) || !sourceCurrent()) return;
                accepted = w.Grove.TryPublishProjectDiscussion(summary, true, sourceCurrent);
                if (accepted && !_disposed && !_stopping && ReferenceEquals(w, Workspace) && sourceCurrent()) Navigate("community");
            });
            return accepted;
        };
        w.Grove.OpenDiscussionDocument = (snapshot, sourceCurrent) =>
        {
            var accepted = false; var entered = false;
            PublishShellBatch(() =>
            {
                if (entered) return; entered = true;
                if (_disposed || _stopping || !ReferenceEquals(w, Workspace) || !sourceCurrent()) return;
                var editor = snapshot.Kind == "knowledge" ? w.Atlas : w.Bloom;
                accepted = editor.TryOpenDiscussionDocument(snapshot, sourceCurrent);
                if (accepted && !_disposed && !_stopping && ReferenceEquals(w, Workspace) && sourceCurrent())
                    Navigate(ReferenceEquals(editor, w.Atlas) ? "atlas" : "bloom");
            });
            return accepted;
        };
        foreach (var discovery in new[] { w.Market, w.Haven })
        {
            discovery.OpenPublicProfile = async id => { Navigate("profile"); await w.People.OpenProfileAsync(id); };
            discovery.NavigateBackFromDiscovery = () => { if (!_disposed && !_stopping && ReferenceEquals(w, Workspace)) Navigate("home"); };
        }
        w.Bloom.OpenLinkedProject = async id => { Navigate("projects"); await w.Projects.OpenProjectAsync(id); };
        Aquavelle.UI.Features.Content.DocumentsViewModel? DraftEditor(string kind) => new[] { w.Stream, w.Bloom, w.Atlas }.FirstOrDefault(editor => editor.Kinds.Contains(kind, StringComparer.Ordinal));
        w.Moderation.Ingestion.CanOpenDraft = kind => DraftEditor(kind) is { HasDraft: false };
        w.Moderation.Ingestion.OpenDraft = item =>
        { var editor = DraftEditor(item.Kind); var opened = editor?.TryEditDraft(item) == true; if (opened) Navigate(ReferenceEquals(editor, w.Stream) ? "home" : ReferenceEquals(editor, w.Bloom) ? "bloom" : "atlas"); return Task.FromResult(opened); };
        w.Recovery.AttachOnboarding(Onboarding, Onboarding is null ? null : () => OpenBackupPreferencesCommand.Execute(null));
        var profileHub = new ProfileHubViewModel(
            Profile, w.Session, w.People, w.Weather, Navigate,
            openBackupPreferences: Onboarding is null ? null : () => OpenBackupPreferencesCommand.Execute(null),
            openWhatsNew: Onboarding is null ? null : () => OpenWhatsNewCommand.Execute(null),
            openTerms: Onboarding is null ? null : () => OpenTermsCommand.Execute(null));
        Modules = [new("home", locale["home"], locale["stream"], home, "home"),
            new("community", locale["community"], locale["grove"], w.Grove, "group-filled"),
            new("create", locale["create"], locale["nav.create.short"], create, "add-circle-filled"),
            new("explore", locale["explore"], locale["nav.explore.short"], explore, "search"),
            new("profile", locale["profile"], locale["nav.profile.description"], profileHub, "profile"),
            new("bloom", locale["bloom"], locale["nav.bloom.description"], w.Bloom, "folder", "explore"),
            new("market", locale["market"], locale["nav.market.description"], w.Market, "folder", "explore"),
            new("haven", locale["haven"], locale["nav.haven.description"], w.Haven, "home", "explore"),
            new("atlas", locale["atlas"], locale["nav.atlas.description"], w.Atlas, "search", "explore"),
            new("ask", locale["ask"], locale["nav.ask.description"], w.Ask, "help", "explore") { UsesCompanionMark = true },
            new("projects", locale["projects"], locale["nav.projects.description"], w.Projects, "project", "profile"),
            new("moderation", locale["moderation"], locale["nav.moderation.description"], w.Moderation, "check", "profile"),
            new("workspace", locale["workspace"], locale["nav.workspace.description"], w.Local, "project", "profile"),
            new("recovery", locale["recovery"], locale["nav.recovery.description"], w.Recovery, "save", "profile"),
            new("appearance", locale["appearance"], locale["nav.appearance.description"], Appearance, "appearance", "profile"),
            new("language", locale["language"], locale["nav.language.description"], w.Language, "appearance", "profile"),
            new("about", locale["about"], locale["nav.about.description"],
                new AboutViewModel(
                    openWhatsNew: Onboarding is null ? null : () => OpenWhatsNewCommand.Execute(null),
                    openTerms: Onboarding is null ? null : () => OpenTermsCommand.Execute(null),
                    getTermsAcceptanceSummary: Onboarding is null ? null : () => Onboarding.TermsAcceptanceSummary),
                "help", "profile")];
        CompactModules = Modules.Take(5).ToArray();
        SelectedModule = Modules.FirstOrDefault(module => module.Id == selected) ?? Modules[0];
        if (_disposed || _stopping) return;
        TextFlowDirection = w.Locale.FlowDirection; if (_disposed || _stopping) return;
        RefreshNavigationLabels();
    }
    private static IReadOnlyDictionary<CapabilityMessageKind, string> ReadAssistantMessages() =>
        new Dictionary<CapabilityMessageKind, string>
        {
            [CapabilityMessageKind.Unregistered] = AppText.Get("assistant.local.unregistered"),
            [CapabilityMessageKind.ClosedSession] = AppText.Get("assistant.local.closed"),
            [CapabilityMessageKind.Busy] = AppText.Get("assistant.local.busy"),
            [CapabilityMessageKind.DestinationMismatch] = AppText.Get("assistant.local.destinationMismatch"),
            [CapabilityMessageKind.Cancelled] = AppText.Get("assistant.local.cancelled"),
            [CapabilityMessageKind.HandlerFailed] = AppText.Get("assistant.local.failed")
        };
    private string ResolveAssistantMessage(CapabilityMessageKind kind) => Volatile.Read(ref _assistantMessages)[kind];
    private void OnLocaleChanged(object? sender, EventArgs args)
    {
        if (_disposed || _stopping) return;
        Volatile.Write(ref _assistantMessages, ReadAssistantMessages());
        ConfigureModules(); if (_disposed || _stopping) return;
        Appearance.RefreshEnvironment(); if (_disposed || _stopping) return;
        Assistant.RefreshAvailability();
    }
    public string WorkspaceDisplayName => Profile.IsReady && !string.IsNullOrWhiteSpace(Profile.SavedDisplayName)
        ? Profile.SavedDisplayName
        : "Personal Workspace";

    public string WorkspaceStatusSummary => Workspace?.Session.IsSignedIn == true
        ? "Encrypted · Connected"
        : Profile.IsReady
            ? "Encrypted · Local"
            : "Opening Local Workspace";

    public string WorkspaceInitials => DeriveWorkspaceInitials(Profile.IsReady ? Profile.SavedDisplayName : null);

    private static string DeriveWorkspaceInitials(string? displayName)
    {
        if (string.IsNullOrWhiteSpace(displayName)) return "AQ";
        var parts = displayName.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2)
            return string.Concat(char.ToUpperInvariant(parts[0][0]), char.ToUpperInvariant(parts[1][0]));
        var word = parts[0];
        return word.Length >= 2
            ? string.Concat(char.ToUpperInvariant(word[0]), char.ToUpperInvariant(word[1]))
            : char.ToUpperInvariant(word[0]).ToString();
    }

    private void OnCloudContextChanged(object? sender, EventArgs args)
    {
        if (_disposed || _stopping) return;
        OnPropertyChanged(nameof(ContextLabel));
        if (_disposed || _stopping) return;
        OnPropertyChanged(nameof(WorkspaceStatusSummary));
        if (_disposed || _stopping) return;
        if (Workspace is not null)
        {
            _ = Workspace.StopPlaybackAsync();
            if (_disposed || _stopping) return;
            Workspace.Ask.HideEnrollment();
        }
    }
    private void OnRestored(object? sender, EventArgs args)
    {
        if (_disposed || _stopping) return;
        _refreshPending = true;
        if (_refreshRunning) return;
        _refreshRunning = true;
        _refreshTask = ConnectedFeatureViewModel.StartOwned(_refresh, RefreshPendingAsync, RecordOperationFailure,
            () =>
            {
                _refreshRunning = false;
                RecordOperationFailure(new InvalidOperationException(AppText.Get("retry")));
                if (!_stopping && !_disposed) Profile.StatusMessage = AppText.Get("retry");
            });
        _refreshObserver = ObserveRefreshAsync(_refreshTask);
    }
    private async Task RefreshPendingAsync()
    {
        try
        {
            while (_refreshPending && !_stopping && !_disposed)
            {
                _refreshPending = false;
                await Profile.InitializeCommand.ExecuteAsync(null);
                if (!_stopping && !_disposed && Workspace is not null) await Workspace.Local.RefreshAsync();
            }
        }
        finally { _refreshRunning = false; }
    }
    private async Task ObserveRefreshAsync(Task actual)
    {
        try { await actual; }
        catch (Exception error) { RecordOperationFailure(error); }
    }
    private void OnModuleChanged(object? sender, EventArgs args) { if (_disposed || _stopping) return; if (Workspace is not null) { _ = Workspace.StopPlaybackAsync(); if (_disposed || _stopping) return; if (SelectedModule?.Id != "ask") Workspace.Ask.HideEnrollment(); if (_disposed || _stopping) return; if (SelectedModule?.Id != "community") Workspace.Grove.WatchUpdatesCommand.Cancel(); } }
    private void OnShellChanged(object? sender, PropertyChangedEventArgs args)
    { if (_disposed || _stopping) return; if (args.PropertyName == nameof(IsAssistantOpen) && IsAssistantOpen && Workspace is not null) _ = Workspace.StopPlaybackAsync(); }

    private void OnProfileChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (_disposed || _stopping) return;
        if (args.PropertyName == nameof(Profile.BodyFontSize)) BodyFontSize = Profile.BodyFontSize;
        if (_disposed || _stopping) return;
        if (args.PropertyName is nameof(Profile.IsReady) or nameof(Profile.IsInitializing) or nameof(Profile.SavedDisplayName))
        {
            OnPropertyChanged(nameof(WorkspaceDisplayName));
            if (_disposed || _stopping) return;
            OnPropertyChanged(nameof(WorkspaceStatusSummary));
            if (_disposed || _stopping) return;
            OnPropertyChanged(nameof(WorkspaceInitials));
        }
        if (_disposed || _stopping) return;
        if (args.PropertyName is nameof(Profile.HasError) or nameof(Profile.IsReady) or nameof(Profile.StartupRecoveryDetails))
        {
            if (Onboarding is not null)
            {
                if (Profile.HasError)
                {
                    ShowStartupRecovery = true;
                }
                else if (ShowStartupRecovery && !Profile.IsInitializing)
                {
                    EvaluateAndApplyOnboardingRoute();
                    ShowStartupRecovery = false;
                }

                if (_disposed || _stopping) return;
                NotifyStartupRecoveryMetadataChanged();
            }
        }
        if (_disposed || _stopping) return;
        if (args.PropertyName is nameof(Profile.IsReady) or nameof(Profile.IsInitializing))
        { Assistant.RefreshAvailability(); if (_disposed || _stopping) return; if (Onboarding is null && Workspace is not null && Profile.IsReady) ShowWelcome = false; }
    }

    private void EvaluateAndApplyOnboardingRoute()
    {
        if (Onboarding is null) return;
        ApplyOnboardingRouteCore(Onboarding.EvaluateStartupRoute(hasReleaseHighlights: true), notify: true);
    }

#if !INNVT_FRAMEWORK_OPENSOURCE
    private void ApplyOnboardingRouteCore(InnvtStartupRouteDecision route, bool notify)
    {
        var showOnboarding = route == InnvtStartupRouteDecision.FirstTimeOnboarding;
        var showWhatsNew = route == InnvtStartupRouteDecision.WhatsNewUpdate;
#else
    private void ApplyOnboardingRouteCore(InnvtContractStartupRoute route, bool notify)
    {
        var showOnboarding = route == InnvtContractStartupRoute.FirstTimeOnboarding;
        var showWhatsNew = route == InnvtContractStartupRoute.WhatsNewUpdate;
#endif
        if (notify)
        {
            ShowOnboarding = showOnboarding;
            ShowWhatsNew = showWhatsNew;
        }
        else
        {
            _showOnboarding = showOnboarding;
            _showWhatsNew = showWhatsNew;
        }
    }

    private async Task RetryStartupRecoveryAsync()
    {
        if (_disposed || _stopping) return;
        IsStartupRecoveryBusy = true;
        StartupRecoveryBusyMessage = "Checking your local workspace…";
        StartupRecoveryStatusMessage = null;
        try
        {
            await Profile.InitializeCommand.ExecuteAsync(null);
            if (_disposed || _stopping) return;
            NotifyStartupRecoveryMetadataChanged();
            if (!Profile.HasError)
            {
                StartupRecoveryStatusMessage = null;
                EvaluateAndApplyOnboardingRoute();
                ShowStartupRecovery = false;
            }
        }
        finally
        {
            if (!_disposed && !_stopping)
            {
                IsStartupRecoveryBusy = false;
                StartupRecoveryBusyMessage = null;
            }
        }
    }

    private async Task MigrateLegacyStartupWorkspaceAsync()
    {
        if (_disposed || _stopping) return;
        IsStartupRecoveryBusy = true;
        StartupRecoveryBusyMessage = "Updating your existing workspace…";
        StartupRecoveryStatusMessage = null;
        try
        {
            if (_legacyMigrationOverride is not null)
            {
                await _legacyMigrationOverride(CancellationToken.None);
            }

            if (_disposed || _stopping) return;
            await Profile.InitializeCommand.ExecuteAsync(null);
            if (_disposed || _stopping) return;
            NotifyStartupRecoveryMetadataChanged();
            if (!Profile.HasError)
            {
                StartupRecoveryStatusMessage = null;
                EvaluateAndApplyOnboardingRoute();
                ShowStartupRecovery = false;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (!_disposed && !_stopping)
            {
                StartupRecoveryStatusMessage = "Your existing files are untouched. Try again or safely archive them to start fresh.";
                NotifyStartupRecoveryMetadataChanged();
            }
        }
        finally
        {
            if (!_disposed && !_stopping)
            {
                IsStartupRecoveryBusy = false;
                StartupRecoveryBusyMessage = null;
            }
        }
    }

    private async Task RestoreFromBackupAsync()
    {
        if (_disposed || _stopping || !CanRestoreFromBackup) return;
        IsStartupRecoveryBusy = true;
        StartupRecoveryBusyMessage = "Restoring your saved workspace backup…";
        StartupRecoveryStatusMessage = null;
        try
        {
            var restored = false;
            if (_restoreFromBackupOverride is not null)
            {
                restored = await _restoreFromBackupOverride(CancellationToken.None);
            }
            else if (Onboarding is not null)
            {
                restored = await Task.Run(() =>
                    AquavelleStartupRecovery.TryRestoreLatestVerifiedMigrationSnapshot(Onboarding.StorageIdentity));
            }

            if (_disposed || _stopping) return;
            if (!restored)
            {
                StartupRecoveryStatusMessage = "Your existing files remain untouched. We couldn't restore a verified local snapshot automatically.";
                return;
            }

            EvaluateAndApplyOnboardingRoute();
            await Profile.InitializeCommand.ExecuteAsync(null);
            if (_disposed || _stopping) return;
            NotifyStartupRecoveryMetadataChanged();
            if (!Profile.HasError)
            {
                StartupRecoveryStatusMessage = null;
                ShowStartupRecovery = false;
            }
            else
            {
                StartupRecoveryStatusMessage = "We restored your latest backup snapshot, though opening the workspace needs another look.";
            }
        }
        catch (Exception)
        {
            if (!_disposed && !_stopping)
            {
                StartupRecoveryStatusMessage = "Your existing files remain untouched. We couldn't finish restoring from backup right now.";
            }
        }
        finally
        {
            if (!_disposed && !_stopping)
            {
                IsStartupRecoveryBusy = false;
                StartupRecoveryBusyMessage = null;
            }
        }
    }

    private async Task ArchiveAndStartFreshAsync()
    {
        if (_disposed || _stopping || !CanArchiveAndStartFresh) return;
        IsStartupRecoveryBusy = true;
        StartupRecoveryBusyMessage = "Archiving your existing workspace safely…";
        StartupRecoveryStatusMessage = null;
        string? archivedFolder = null;
        try
        {
            if (_archiveAndResetOverride is not null)
            {
                archivedFolder = await _archiveAndResetOverride(CancellationToken.None);
                Onboarding?.ResetForFreshStart();
            }
            else if (Onboarding is not null)
            {
                archivedFolder = await Task.Run(() =>
                    AquavelleStartupRecovery.ArchiveWorkspaceAndReset(Onboarding.StorageIdentity, Onboarding));
            }

            if (_disposed || _stopping) return;
            EvaluateAndApplyOnboardingRoute();
            await Profile.InitializeCommand.ExecuteAsync(null);
            if (_disposed || _stopping) return;
            NotifyStartupRecoveryMetadataChanged();
            if (!Profile.HasError)
            {
                StartupRecoveryStatusMessage = null;
                ShowStartupRecovery = false;
            }
            else
            {
                var folderLabel = string.IsNullOrWhiteSpace(archivedFolder) ? "recovery-archives" : Path.GetFileName(archivedFolder);
                StartupRecoveryStatusMessage = $"Previous data was safely archived under {folderLabel}, though opening the new workspace needs another look.";
            }
        }
        catch (Exception)
        {
            if (!_disposed && !_stopping)
            {
                StartupRecoveryStatusMessage = "Your existing files remain untouched. We couldn't finish archiving right now.";
            }
        }
        finally
        {
            if (!_disposed && !_stopping)
            {
                IsStartupRecoveryBusy = false;
                StartupRecoveryBusyMessage = null;
            }
        }
    }

    private void NotifyStartupRecoveryMetadataChanged()
    {
        OnPropertyChanged(nameof(StartupRecoveryReason));
        if (_disposed || _stopping) return;
        OnPropertyChanged(nameof(StartupRecoveryDiagnostics));
        if (_disposed || _stopping) return;
        OnPropertyChanged(nameof(CanMigrateLegacyStartupWorkspace));
        if (_disposed || _stopping) return;
        OnPropertyChanged(nameof(CanRetryStartupRecovery));
        if (_disposed || _stopping) return;
        OnPropertyChanged(nameof(StartupRecoveryBackupSummary));
        if (_disposed || _stopping) return;
        OnPropertyChanged(nameof(CanRestoreFromBackup));
    }

    private void QuitStartupRecovery()
    {
        if (_quitHandler is { } handler)
        {
            handler();
        }
    }

#if !INNVT_FRAMEWORK_OPENSOURCE
    public void CompleteOnboarding(InnvtOnboardingCompletionArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (_disposed || _stopping || Onboarding is null) return;
        Onboarding.CompleteOnboarding(args.BackupProvider, args.BackupCustomPath, args.BackupCadence);
        (Modules.FirstOrDefault(m => m.Id == "about")?.ViewModel as AboutViewModel)?.NotifyTermsAcceptanceChanged();
        ShowOnboarding = false;
    }
#else
    public void CompleteOnboarding(InnvtContractBackupProvider provider, string? customPath, InnvtContractBackupCadence cadence)
    {
        if (_disposed || _stopping || Onboarding is null) return;
        Onboarding.CompleteOnboarding(provider, customPath, cadence);
        (Modules.FirstOrDefault(m => m.Id == "about")?.ViewModel as AboutViewModel)?.NotifyTermsAcceptanceChanged();
        ShowOnboarding = false;
    }
#endif
    public override void Dispose()
    {
        if (_disposed) return; _disposed = true; _stopping = true;
        LocalProfileForm.CloseInput(); LocalWorkspaceForm?.CloseInput();
        LanguageForm?.CloseInput();
        _initialization.CloseAdmission(); _refresh.CloseAdmission();
        CloseAdmission();
        var cleanup = new PresentationCleanup();
        if (Workspace is not null)
        {
            // Only this exact retained Main callback is released; a later owner is never cleared.
            if (ReferenceEquals(Workspace.Session.OriginalPresentationPublisher, _originalConnectedPresentationPublisher))
                Workspace.Session.OriginalPresentationPublisher = null;
            if (ReferenceEquals(Workspace.Locale.OriginalPresentationPublisher, _originalLocalePresentationPublisher))
                Workspace.Locale.OriginalPresentationPublisher = null;
            cleanup.Attempt(() => Workspace.Locale.Changed -= OnLocaleChanged);
            cleanup.Attempt(() => Workspace.Session.ContextChanged -= OnCloudContextChanged);
            cleanup.Attempt(() => Workspace.Recovery.Restored -= OnRestored);
            cleanup.Attempt(() => ModuleChanged -= OnModuleChanged);
            cleanup.Attempt(() => PropertyChanged -= OnShellChanged);
            cleanup.Attempt(Workspace.Dispose);
        }
        foreach (var module in Modules)
            if (module.ViewModel is HomeViewModel home) cleanup.Attempt(home.Dispose);
        cleanup.Attempt(() => Profile.PropertyChanged -= OnProfileChanged);
        cleanup.Attempt(() => Welcome?.Dispose());
        cleanup.Attempt(Profile.Dispose);
        cleanup.Attempt(() => base.Dispose());
        cleanup.ThrowIfFailed();
    }
}
