// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Assistant.Core;
using Aquavelle.Domain.Enums;
using Aquavelle.Presentation.Assistant;
using Aquavelle.Presentation.Preferences;
using Aquavelle.Presentation.Shell;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Home;
using Aquavelle.UI.Features.Profile;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Shell;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Microsoft.Extensions.Logging.Abstractions;

namespace Aquavelle.UI.Tests.Features.Connected;

/// <summary>Actual owned parent/local lifetimes; physical unsubscribe and pending native completion remain qualified.</summary>
public sealed partial class CloudSessionTests
{
    [AvaloniaFact] public async Task MainClosesInheritedAdmissionBeforeWorkspaceFailureAndAttemptsEveryLaterOwnedCleanupOnce()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var gateway = new Gateway();
        var failure = new InvalidOperationException("Owned workspace transport disposal failed");
        var transport = new LifecycleTransport(gateway, failure);
        var session = await CreateLifecycleSessionAsync(auth, clock, transport);
        var workspace = new PlatformWorkspace(new AppLocaleService(Path.Combine(_directory, "parent-lifetime-locale.json")),
            session, new LifecycleLocal(), new LifecycleArchives(), new LifecycleArchiveFiles(), new NoFiles(),
            new LifecyclePlayback(ValueTask.CompletedTask), new ConnectedDraftStore(new SecureStorage(), Path.Combine(_directory, "parent-lifetime-drafts")));
        var order = new List<string>(); var accessibility = new ShellLifetimeAccessibility();
        var profile = new ShellLifetimeProfile(new ShellLifetimeProfileServices(), accessibility);
        var environment = new ShellLifetimeEnvironment();
        var appearance = new AppearanceViewModel(new ShellLifetimePreferences(), environment);
        var main = new MainViewModel(profile, appearance, workspace);
        var home = Assert.IsType<HomeViewModel>(main.Modules[0].ViewModel);
        var selected = main.SelectedModule; var mainChanges = new List<string?>(); var homeChanges = 0; var welcomeChanges = 0;
        main.PropertyChanged += (_, change) => mainChanges.Add(change.PropertyName);
        home.PropertyChanged += (_, _) => homeChanges++;
        main.Welcome!.PropertyChanged += (_, _) => welcomeChanges++;
        accessibility.OnRemove = () => order.Add("profile"); environment.OnRemove = () => order.Add("appearance");
        transport.OnDispose = () =>
        {
            order.Add("workspace"); main.Dispose();
            Assert.False(main.Navigate("profile")); main.OpenAssistantCommand.Execute(null);
            main.Arrange(390); main.PublishLayoutState(true, Innvt.Framework.Core.Layout.NavigationLayout.BottomBar, false, 390, 1);
            environment.Emit();
            Assert.Same(selected, main.SelectedModule); Assert.False(main.IsAssistantOpen);
            Assert.False(main.IsCompact); Assert.False(main.IsLayoutCurrent); Assert.Empty(mainChanges);
        };
        var observed = Assert.Throws<InvalidOperationException>(main.Dispose);
        Assert.Same(failure, observed); Assert.Equal(new[] { "workspace", "profile", "appearance" }, order);
        Assert.Equal(1, transport.DisposeCalls); Assert.Equal(1, accessibility.RemoveCalls); Assert.Equal(1, environment.RemoveCalls);
        Assert.False(workspace.Grove.IsPresentationAlive); Assert.False(session.IsContextReady); Assert.False(auth.SignedOut);
        profile.Notify(nameof(profile.IsReady)); profile.Notify(nameof(profile.BodyFontSize));
        Assert.Empty(mainChanges); Assert.Equal(0, homeChanges); Assert.Equal(0, welcomeChanges);
        main.Dispose(); Assert.Equal(3, order.Count); Assert.Equal(1, transport.DisposeCalls);
    }

    [AvaloniaFact] public async Task BaseAttemptsAppearanceRemovalAndCancellationAfterRealAssistantCancellationFailureWithoutRetryOrLatePublication()
    {
        var assistantFailure = new InvalidOperationException("Local action cancellation failed");
        var removalFailure = new InvalidOperationException("Environment removal failed");
        var preferenceFailure = new InvalidOperationException("Preference cancellation failed");
        var order = new List<string>(); var preferences = new ShellLifetimePreferences { HoldLoad = true, CancellationFailure = preferenceFailure };
        var environment = new ShellLifetimeEnvironment { RemovalFailure = removalFailure };
        var appearance = new AppearanceViewModel(preferences, environment);
        var started = PresentationSignal(); var release = new TaskCompletionSource<CapabilityResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationTokenRegistration registration = default; ShellLifetimeHost? shell = null;
        var handler = new DelegateCapabilityHandler(new("lifetime.block", "Local lifetime fixture", "Explicit local fixture only"),
            () => CapabilityAvailability.Ready, ct =>
            {
                registration = ct.Register(() => { order.Add("assistant"); shell!.Dispose(); throw assistantFailure; });
                started.TrySetResult(); return release.Task;
            });
        shell = new ShellLifetimeHost(appearance, handler);
        environment.OnRemove = () => { order.Add("environment"); shell.Dispose(); };
        preferences.OnCancel = () => { order.Add("preferences"); shell.Dispose(); };
        var initialize = appearance.InitializeAsync(); await preferences.LoadStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var pending = Assert.Single(shell.Assistant.Actions).ExecuteCommand.ExecuteAsync(null);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var changes = 0; appearance.PropertyChanged += (_, _) => changes++;
        var observed = Assert.Throws<AggregateException>(shell.Dispose);
        Assert.Equal(2, observed.InnerExceptions.Count);
        Assert.Same(assistantFailure, Assert.Single(Assert.IsType<AggregateException>(observed.InnerExceptions[0]).InnerExceptions));
        var appearanceErrors = Assert.IsType<AggregateException>(observed.InnerExceptions[1]);
        Assert.Same(removalFailure, appearanceErrors.InnerExceptions[0]);
        Assert.Same(preferenceFailure, Assert.Single(Assert.IsType<AggregateException>(appearanceErrors.InnerExceptions[1]).InnerExceptions));
        Assert.Equal(new[] { "assistant", "environment", "preferences" }, order);
        Assert.Equal(1, environment.RemoveCalls); Assert.Equal(1, preferences.Cancellations);
        shell.Dispose(); Assert.Equal(3, order.Count); Assert.False(shell.Runtime.GetAvailability("lifetime.block").IsAvailable);
        preferences.LoadRelease.SetResult(new(AppearanceMode.Dark, MaterialMode.Solid, true, false));
        release.SetResult(CapabilityResult.Succeeded("The real fixture handler finished later"));
        await initialize; await pending; registration.Dispose(); preferences.Registration.Dispose(); Dispatcher.UIThread.RunJobs();
        environment.Emit(); Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, changes); Assert.True(appearance.IsLoading); Assert.Equal(AppearanceMode.System, appearance.Appearance);
        Assert.False(shell.Navigate("home")); shell.OpenAssistantCommand.Execute(null); Assert.False(shell.IsAssistantOpen);
    }

    [AvaloniaFact] public async Task LocalProfileAttemptsBothCancellationOwnersAndFontRemovalThenRejectsLateResultsAndCapturedFontCallbacks()
    {
        var initializationFailure = new InvalidOperationException("Profile initialization cancellation failed");
        var saveFailure = new InvalidOperationException("Profile save cancellation failed");
        var removalFailure = new InvalidOperationException("Font observer removal failed");
        var services = new ShellLifetimeProfileServices { InitializationCancellationFailure = initializationFailure, SaveCancellationFailure = saveFailure };
        var accessibility = new ShellLifetimeAccessibility { RemovalFailure = removalFailure };
        var profile = new ShellLifetimeProfile(services, accessibility);
        await profile.InitializeCommand.ExecuteAsync(null); Assert.True(profile.IsReady);
        profile.DisplayName = "Retained unsaved local name"; services.HoldSave = true;
        var save = profile.SaveCommand.ExecuteAsync(null); await services.SaveStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        services.HoldInitialization = true;
        var initialize = profile.InitializeCommand.ExecuteAsync(null); await services.InitializationStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var before = (profile.DisplayName, profile.SavedDisplayName, profile.PreferredCurrency, profile.StatusMessage,
            profile.SaveMessage, profile.IsReady, profile.IsInitializing, profile.IsSaving);
        var changes = new List<string?>(); profile.PropertyChanged += (_, change) => changes.Add(change.PropertyName);
        accessibility.Emit(); // Real dispatcher work captured before disposal must still reject the closed owner later.
        var observed = Assert.Throws<AggregateException>(profile.Dispose);
        Assert.Equal(3, observed.InnerExceptions.Count);
        Assert.Same(initializationFailure, Assert.Single(Assert.IsType<AggregateException>(observed.InnerExceptions[0]).InnerExceptions));
        Assert.Same(saveFailure, Assert.Single(Assert.IsType<AggregateException>(observed.InnerExceptions[1]).InnerExceptions));
        Assert.Same(removalFailure, observed.InnerExceptions[2]);
        Assert.Equal(1, services.InitializationCancellations); Assert.Equal(1, services.SaveCancellations); Assert.Equal(1, accessibility.RemoveCalls);
        profile.Dispose(); services.InitializationRelease.SetResult();
        services.SaveRelease.SetResult(services.Saved with { DisplayName = "Late persisted result", PreferredCurrency = Currency.EUR });
        await initialize; await save; Dispatcher.UIThread.RunJobs(); accessibility.Emit(); Dispatcher.UIThread.RunJobs();
        Assert.Equal(before, (profile.DisplayName, profile.SavedDisplayName, profile.PreferredCurrency, profile.StatusMessage,
            profile.SaveMessage, profile.IsReady, profile.IsInitializing, profile.IsSaving));
        Assert.Empty(changes); Assert.Equal(1, services.Reads); Assert.Equal(1, services.SaveRequests);
        Assert.False(profile.SaveCommand.CanExecute(null)); Assert.False(profile.DiscardCommand.CanExecute(null));
        await profile.InitializeCommand.ExecuteAsync(null); await profile.SaveCommand.ExecuteAsync(null);
        Assert.Equal(2, services.InitializationRequests); Assert.Equal(1, services.SaveRequests);
        services.InitializationRegistration.Dispose(); services.SaveRegistration.Dispose();
    }

    [AvaloniaFact] public async Task ReentrantDisposalDuringSavedProfilePublicationStopsRemainingEditorPublicationWithoutChangingSavedIdentity()
    {
        var services = new ShellLifetimeProfileServices(); var accessibility = new ShellLifetimeAccessibility();
        var profile = new ShellLifetimeProfile(services, accessibility); var changed = new List<string?>();
        profile.PropertyChanged += (_, change) =>
        {
            changed.Add(change.PropertyName);
            if (change.PropertyName == nameof(profile.SavedDisplayName)) profile.Dispose();
        };
        await profile.InitializeCommand.ExecuteAsync(null);
        Assert.Equal(services.Saved.DisplayName, profile.SavedDisplayName); Assert.Equal("", profile.DisplayName);
        Assert.False(profile.IsReady); Assert.DoesNotContain(nameof(profile.DisplayName), changed);
        Assert.DoesNotContain(nameof(profile.PreferredCurrency), changed); Assert.Equal(1, accessibility.RemoveCalls);
        Assert.Equal(1, services.Reads); Assert.Equal(0, services.SaveRequests);
        profile.Dispose(); Assert.Equal(1, accessibility.RemoveCalls);
    }

    [AvaloniaFact] public async Task ReentrantAppearanceDisposalDuringLoadedSelectionStopsLaterPreferencesAndEffects()
    {
        var preferences = new ShellLifetimePreferences { Initial = new(AppearanceMode.Dark, MaterialMode.Solid, true, false) };
        var environment = new ShellLifetimeEnvironment(); var appearance = new AppearanceViewModel(preferences, environment);
        var changes = new List<string?>(); appearance.PropertyChanged += (_, change) =>
        {
            changes.Add(change.PropertyName);
            if (change.PropertyName == nameof(appearance.Appearance)) appearance.Dispose();
        };
        var application = Avalonia.Application.Current!; var previousTheme = application.RequestedThemeVariant;
        try
        {
            await appearance.InitializeAsync();
            Assert.Equal(AppearanceMode.Dark, appearance.Appearance); Assert.Equal(MaterialMode.Glass, appearance.Material);
            Assert.False(appearance.ReduceMotion); Assert.True(appearance.ShowCompanion); Assert.True(appearance.IsLoading);
            Assert.DoesNotContain(nameof(appearance.Material), changes); Assert.DoesNotContain(nameof(appearance.ShowCompanion), changes);
            Assert.Equal(1, environment.RemoveCalls); Assert.Equal(0, preferences.SaveRequests);
            var count = changes.Count; environment.Emit(); appearance.RefreshEnvironment(); appearance.SetActive(false);
            Assert.Equal(count, changes.Count); Assert.Equal(0, environment.RefreshCalls); Assert.Equal(0, environment.ActiveCalls);
            appearance.Dispose(); Assert.Equal(1, environment.RemoveCalls);
        }
        finally { application.RequestedThemeVariant = previousTheme; }
    }

    [AvaloniaFact] public void ReentrantBaseClosureStopsLaterArrangeLayoutSelectionAndLabelPublications()
    {
        static ShellLifetimeHost Host() => new(new AppearanceViewModel(new ShellLifetimePreferences(), new ShellLifetimeEnvironment()),
            new DelegateCapabilityHandler(new("lifetime.ready", "Local fixture", "No external effects"),
                () => CapabilityAvailability.Ready, _ => Task.FromResult(CapabilityResult.Succeeded("Ready"))));
        using var arrange = Host(); var arrangedChanges = new List<string?>();
        arrange.PropertyChanged += (_, change) =>
        {
            arrangedChanges.Add(change.PropertyName);
            if (change.PropertyName == nameof(arrange.HeadingFontSize)) arrange.Dispose();
        };
        arrange.Arrange(390);
        // An already-entered Toolkit setter may finish its intrinsic notification; no later owned publication starts.
        Assert.True(arrange.IsCompact); Assert.True(arrange.IsExpanded); Assert.False(arrange.CanDockAssistant);
        Assert.DoesNotContain(nameof(arrange.ShowDockCompanion), arrangedChanges); Assert.DoesNotContain(nameof(arrange.ShowCompactCompanion), arrangedChanges);
        using var frame = Host(); var frameChanges = new List<string?>();
        frame.PropertyChanged += (_, change) =>
        {
            frameChanges.Add(change.PropertyName);
            if (change.PropertyName == nameof(frame.IsLayoutCurrent)) frame.Dispose();
        };
        frame.PublishLayoutState(true, Innvt.Framework.Core.Layout.NavigationLayout.BottomBar, false, 390, 1);
        Assert.True(frame.IsLayoutCurrent); Assert.False(frame.IsCompact); Assert.True(frame.IsExpanded);
        Assert.DoesNotContain(nameof(frame.HeadingFontSize), frameChanges); Assert.False(frame.Navigate("home"));
        using var navigation = Host(); navigation.InstallFixtureDestination(); navigation.OpenAssistantCommand.Execute(null); var navigationChanges = new List<string?>(); var moduleEvents = 0;
        navigation.ModuleChanged += (_, _) => moduleEvents++;
        navigation.PropertyChanged += (_, change) =>
        {
            navigationChanges.Add(change.PropertyName);
            if (change.PropertyName == nameof(navigation.CurrentModule)) navigation.Dispose();
        };
        Assert.True(navigation.NavigateFromAssistant("profile")); Assert.Equal(0, moduleEvents); Assert.True(navigation.IsAssistantOpen);
        Assert.DoesNotContain(nameof(navigation.CurrentTitle), navigationChanges); Assert.DoesNotContain(nameof(navigation.CurrentDescription), navigationChanges);
        Assert.False(navigation.Navigate("home"));
        using var labels = Host(); var labelChanges = new List<string?>();
        labels.PropertyChanged += (_, change) => { labelChanges.Add(change.PropertyName); labels.Dispose(); };
        labels.PublishFixtureLabels(); Assert.Equal(new[] { nameof(labels.Modules) }, labelChanges);
    }

    [AvaloniaFact] public async Task SynchronousProfileStartupDisposalDoesNotStartLaterAppearanceOrLocalInitializationOwners()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var gateway = new Gateway();
        var transport = new LifecycleTransport(gateway); var session = await CreateLifecycleSessionAsync(auth, clock, transport);
        var workspace = new PlatformWorkspace(new AppLocaleService(Path.Combine(_directory, "closed-startup-locale.json")),
            session, new LifecycleLocal(), new LifecycleArchives(), new LifecycleArchiveFiles(), new NoFiles(),
            new LifecyclePlayback(ValueTask.CompletedTask), new ConnectedDraftStore(new SecureStorage(), Path.Combine(_directory, "closed-startup-drafts")));
        var services = new ShellLifetimeProfileServices(); var accessibility = new ShellLifetimeAccessibility();
        var profile = new ShellLifetimeProfile(services, accessibility); var preferences = new ShellLifetimePreferences();
        var main = new MainViewModel(profile, new AppearanceViewModel(preferences, new ShellLifetimeEnvironment()), workspace);
        profile.PropertyChanged += (_, change) => { if (change.PropertyName == nameof(profile.IsInitializing)) main.Dispose(); };
        await main.InitializeAsync();
        Assert.Equal(0, preferences.LoadRequests); Assert.Equal(0, services.InitializationRequests); Assert.Equal(0, services.Reads);
        Assert.False(session.IsContextReady); Assert.Equal(1, gateway.AccountRequests); Assert.Equal(1, transport.DisposeCalls);
        Assert.Equal(1, accessibility.RemoveCalls); main.Dispose(); Assert.Equal(1, transport.DisposeCalls);
    }

    private sealed class ShellLifetimeHost : WorkspaceShellViewModel
    {
        public override string ProductLabel => "Owned lifetime fixture";
        public override string ContextLabel => "Pure local action";
        public AquavelleAssistant Runtime { get; }
        public void InstallFixtureDestination() => Modules = [Modules[0], new("profile", "Profile", "Local fixture", new object(), "profile")];
        public void PublishFixtureLabels() => RefreshNavigationLabels();
        public ShellLifetimeHost(AppearanceViewModel appearance, ICapabilityHandler handler) : base(appearance)
        {
            Modules = [new("home", "Home", "Local fixture", new object(), "home")]; SelectedModule = Modules[0];
            Runtime = new(new CapabilityRegistry([handler])); Assistant = new AssistantPanelViewModel(Runtime);
        }
    }
    private sealed class ShellLifetimeProfile : LocalProfileViewModel
    {
        public ShellLifetimeProfile(ShellLifetimeProfileServices services, ShellLifetimeAccessibility accessibility)
            : base(new ShellLifetimeAppInfo(), services, services, accessibility, NullLogger<LocalProfileViewModel>.Instance) { }
        public void Notify(string property) => OnPropertyChanged(property);
    }
    private sealed class ShellLifetimeAppInfo : IAppInfoService
    {
        public AppStatusDto GetStatus() => new("Aquavelle", "0.1.0", "/synthetic/lifetime.db");
    }
    private sealed class ShellLifetimeProfileServices : IDatabaseInitializationService, ILocalProfileService
    {
        public AppProfileDto Saved { get; } = new(Guid.NewGuid(), "Original local name", Currency.INR, DateTime.UtcNow);
        public bool HoldInitialization { get; set; }
        public bool HoldSave { get; set; }
        public Exception? InitializationCancellationFailure { get; init; }
        public Exception? SaveCancellationFailure { get; init; }
        public int InitializationRequests { get; private set; }
        public int Reads { get; private set; }
        public int SaveRequests { get; private set; }
        public int InitializationCancellations { get; private set; }
        public int SaveCancellations { get; private set; }
        public TaskCompletionSource InitializationStarted { get; } = PresentationSignal();
        public TaskCompletionSource InitializationRelease { get; } = PresentationSignal();
        public TaskCompletionSource SaveStarted { get; } = PresentationSignal();
        public TaskCompletionSource<AppProfileDto> SaveRelease { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationTokenRegistration InitializationRegistration { get; private set; }
        public CancellationTokenRegistration SaveRegistration { get; private set; }
        public Task InitializeAsync(CancellationToken ct = default)
        {
            InitializationRequests++; if (!HoldInitialization) return Task.CompletedTask;
            InitializationRegistration = ct.Register(() => { InitializationCancellations++; if (InitializationCancellationFailure is not null) throw InitializationCancellationFailure; });
            InitializationStarted.TrySetResult(); return InitializationRelease.Task;
        }
        public Task<AppProfileDto> GetAsync(CancellationToken ct = default) { Reads++; return Task.FromResult(Saved); }
        public Task<AppProfileDto> SaveAsync(string displayName, Currency currency, CancellationToken ct = default)
        {
            SaveRequests++; if (!HoldSave) return Task.FromResult(Saved with { DisplayName = displayName, PreferredCurrency = currency });
            SaveRegistration = ct.Register(() => { SaveCancellations++; if (SaveCancellationFailure is not null) throw SaveCancellationFailure; });
            SaveStarted.TrySetResult(); return SaveRelease.Task;
        }
    }
    private sealed class ShellLifetimePreferences : IPresentationPreferenceStore
    {
        public bool HoldLoad { get; init; }
        public PresentationPreferences Initial { get; init; } = new();
        public Exception? CancellationFailure { get; init; }
        public Action? OnCancel { get; set; }
        public int Cancellations { get; private set; }
        public int LoadRequests { get; private set; }
        public int SaveRequests { get; private set; }
        public TaskCompletionSource LoadStarted { get; } = PresentationSignal();
        public TaskCompletionSource<PresentationPreferences> LoadRelease { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationTokenRegistration Registration { get; private set; }
        public Task<PresentationPreferences> LoadAsync(CancellationToken ct = default)
        {
            LoadRequests++;
            if (!HoldLoad) return Task.FromResult(Initial);
            Registration = ct.Register(() => { Cancellations++; OnCancel?.Invoke(); if (CancellationFailure is not null) throw CancellationFailure; });
            LoadStarted.TrySetResult(); return LoadRelease.Task;
        }
        public Task SaveAsync(PresentationPreferences preferences, CancellationToken ct = default) { SaveRequests++; return Task.CompletedTask; }
    }
    private sealed class ShellLifetimeEnvironment : IVisualEnvironment
    {
        private EventHandler? handlers;
        public VisualEnvironmentSnapshot Snapshot { get; } = new();
        public Exception? RemovalFailure { get; init; }
        public Action? OnRemove { get; set; }
        public int RemoveCalls { get; private set; }
        public int RefreshCalls { get; private set; }
        public int ActiveCalls { get; private set; }
        public event EventHandler? Changed
        {
            add => handlers += value;
            remove { RemoveCalls++; OnRemove?.Invoke(); if (RemovalFailure is not null) throw RemovalFailure; handlers -= value; }
        }
        public void Emit() => handlers?.Invoke(this, EventArgs.Empty);
        public void Refresh() { RefreshCalls++; Emit(); }
        public void SetActive(bool active) { ActiveCalls++; Emit(); }
    }
    private sealed class ShellLifetimeAccessibility : IAccessibilityService
    {
        private EventHandler? handlers;
        public double FontScale => 1;
        public Exception? RemovalFailure { get; init; }
        public Action? OnRemove { get; set; }
        public int RemoveCalls { get; private set; }
        public event EventHandler? FontScaleChanged
        {
            add => handlers += value;
            remove { RemoveCalls++; OnRemove?.Invoke(); if (RemovalFailure is not null) throw RemovalFailure; handlers -= value; }
        }
        public void Emit() => handlers?.Invoke(this, EventArgs.Empty);
    }
}
