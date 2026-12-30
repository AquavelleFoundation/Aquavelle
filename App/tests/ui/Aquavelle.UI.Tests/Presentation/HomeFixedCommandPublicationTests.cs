// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Domain.Enums;
using Aquavelle.Presentation.Controls;
using Aquavelle.Presentation.Preferences;
using Aquavelle.UI.Features.Home;
using Aquavelle.UI.Features.Profile;
using Aquavelle.UI.Shell;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Innvt.Framework.Avalonia.Presentation;
using Microsoft.Extensions.Logging.Abstractions;

namespace Aquavelle.UI.Tests.Presentation;

// Real Home/Shell/stock Buttons and original commands. No connected child, SQL or native service is supplied.
public sealed class HomeFixedCommandPublicationTests
{
    [AvaloniaFact]
    public async Task CurrentHomeActionsNavigateAndOpenTheOriginalAssistantWhileRetiredSlotsCannotActAfterHomeReturns()
    {
        var h = new HomeHost(); Exception? first = null;
        try
        {
            await h.InitializeAsync(); h.Open();
            var originalHome = CurrentHome(h); var originalSource = Assert.IsType<HomeViewModel>(originalHome.DataContext);
            var oldProfile = Slot(originalHome, "OpenProfileAction");
            var oldAppearance = Slot(originalHome, "OpenAppearanceAction");
            var oldAssistant = Slot(originalHome, "OpenAssistantAction");
            Assert.False(Slot(originalHome, "RetryInitializationAction").CanExecute(null)); // Hidden without an opening error.
            Invoke(originalHome, "OpenProfileAction"); Settle(h.Window);
            Assert.Equal("profile", h.Main.SelectedModule!.Id); Assert.False(oldProfile.CanExecute(null));
            oldAppearance.Execute(null); oldAssistant.Execute(null);
            Assert.Equal("profile", h.Main.SelectedModule.Id); Assert.False(h.Main.IsAssistantOpen);

            Assert.True(h.Main.Navigate("home")); Settle(h.Window);
            var returnedHome = CurrentHome(h);
            Assert.NotSame(originalHome, returnedHome); Assert.Same(originalSource, returnedHome.DataContext);
            Assert.Null(originalHome.DataContext); Assert.False(oldAppearance.CanExecute(null));
            oldAppearance.Execute(null); Assert.Equal("home", h.Main.SelectedModule!.Id);
            Invoke(returnedHome, "OpenAppearanceAction"); Settle(h.Window);
            Assert.Same(h.Main.Appearance, h.Main.CurrentModule);

            Assert.True(h.Main.Navigate("home")); Settle(h.Window);
            Invoke(CurrentHome(h), "OpenAssistantAction"); Settle(h.Window);
            Assert.True(h.Main.IsAssistantOpen);
            h.Main.CloseAssistantCommand.Execute(null); Settle(h.Window);
            Assert.False(h.Main.IsAssistantOpen);
            // The original non-UI command is unchanged; retiring a UI wrapper does not revoke its domain owner.
            originalSource.OpenProfileCommand.Execute(null); Settle(h.Window);
            Assert.Equal("profile", h.Main.SelectedModule!.Id); Assert.False(oldProfile.CanExecute(null));
        }
        catch (Exception error) { first = error; }
        await Finish(first, h);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExplicitSameOrDifferentParentPublicationCreatesNewHomeSlotsWithoutRevivingTheOldSource(bool sameOwner)
    {
        var a = new HomeHost(); var b = new HomeHost(); Exception? first = null;
        try
        {
            await a.InitializeAsync(); await b.InitializeAsync(); a.Open();
            var oldView = CurrentHome(a); var oldSlot = Slot(oldView, "OpenAppearanceAction");
            var target = sameOwner ? a : b;
            a.Shell.PublishSource(target.Main, moduleViewFactory: Aquavelle.UI.ViewLocator.CreateOwnedModule);
            Settle(a.Window);
            var current = CurrentHome(a);
            Assert.NotSame(oldView, current); Assert.Same(target.Main.CurrentModule, current.DataContext);
            Assert.Null(oldView.DataContext); Assert.False(oldSlot.CanExecute(null));
            oldSlot.Execute(null);
            Assert.Equal("home", a.Main.SelectedModule!.Id); Assert.Equal("home", b.Main.SelectedModule!.Id);
            Invoke(current, "OpenAppearanceAction"); Settle(a.Window);
            Assert.Equal("appearance", target.Main.SelectedModule!.Id);
            if (!sameOwner) Assert.Equal("home", a.Main.SelectedModule.Id);
            Assert.False(oldSlot.CanExecute(null));
        }
        catch (Exception error) { first = error; }
        await Finish(first, a, b);
    }

    [AvaloniaFact]
    public async Task RetiringTheHomeRetryDoesNotCancelOrReplaceItsAlreadyAdmittedOriginalInitializationTask()
    {
        var h = new HomeHost(failFirstInitialization: true, holdProfile: true); Exception? first = null;
        Task? retry = null;
        try
        {
            await h.InitializeAsync(); Assert.True(h.Main.Profile.HasError); h.Open();
            var home = CurrentHome(h); var button = Find(home, "RetryInitializationAction");
            var old = Slot(home, "RetryInitializationAction");
            Assert.True(button.IsEffectivelyVisible); Assert.True(old.CanExecute(null));
            new ButtonAutomationPeer(button).Invoke();
            retry = Assert.IsAssignableFrom<Task>(h.Main.Profile.InitializeCommand.ExecutionTask);
            // A timeout here never retires the real worker: Finish releases the original gate and joins its Task.
            await h.Profiles.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.False(retry.IsCompleted); Assert.True(h.Main.Profile.IsInitializing);
            Assert.Equal(2, h.Database.Calls); Assert.Equal(1, h.Profiles.Calls);
            Assert.True(h.Main.Navigate("appearance")); Settle(h.Window);
            Assert.False(old.CanExecute(null)); old.Execute(null);
            Assert.Same(retry, h.Main.Profile.InitializeCommand.ExecutionTask);
            Assert.False(retry.IsCompleted); Assert.Equal(2, h.Database.Calls);
            h.Profiles.Release.TrySetResult(h.Profiles.Saved); await retry; Settle(h.Window);
            Assert.True(h.Main.Profile.IsReady); Assert.Equal(h.Profiles.Saved.DisplayName, h.Main.Profile.SavedDisplayName);
            Assert.Same(retry, h.Main.Profile.InitializeCommand.ExecutionTask); Assert.Equal(1, h.Profiles.Calls);
            Assert.False(old.CanExecute(null)); Assert.Same(h.Main.Appearance, h.Main.CurrentModule);
        }
        catch (Exception error) { first = error; }
        await Finish(first, h);
    }

    private static HomeView CurrentHome(HomeHost h) => Assert.Single(h.Shell.GetVisualDescendants().OfType<HomeView>());
    private static Button Find(HomeView view, string name) => view.FindControl<Button>(name)
        ?? throw new InvalidOperationException("The actual Home target is absent: " + name);
    private static PresentationCommandSlot Slot(HomeView view, string name)
    {
        var button = Find(view, name); Assert.Null(button.CommandParameter);
        return Assert.IsType<PresentationCommandSlot>(button.Command);
    }
    private static void Invoke(HomeView view, string name)
    {
        var button = Find(view, name); Assert.True(button.IsEffectivelyVisible); Assert.True(button.IsEffectivelyEnabled);
        Assert.True(Slot(view, name).CanExecute(null)); new ButtonAutomationPeer(button).Invoke();
    }
    private static void Settle(Window window)
    { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); }
    private static async Task Finish(Exception? first, params HomeHost[] hosts)
    {
        var failures = new PresentationCleanup(first);
        var received = hosts.SelectMany(h => new[] { h.Startup, h.Main.Profile.InitializeCommand.ExecutionTask }).ToArray();
        foreach (var h in hosts) failures.Attempt(h.Main.SealInteractiveAdmission);
        foreach (var h in hosts) h.Profiles.Release.TrySetResult(h.Profiles.Saved);
        var joined = new HashSet<Task>(ReferenceEqualityComparer.Instance);
        var observed = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
        if (first is not null) observed.Add(first);
        async Task Join(Task? actual)
        {
            if (actual is null || !joined.Add(actual)) return;
            try { await actual; }
            catch (Exception error)
            { if (observed.Add(error)) failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
        }
        foreach (var actual in received) await Join(actual);
        foreach (var h in hosts)
        {
            // The original worker may receive its service Task after the first read. Its full command remains joined.
            await Join(h.Main.Profile.InitializeCommand.ExecutionTask);
            var shutdown = h.Main.PrepareShutdownAsync(); await Join(shutdown);
            failures.Attempt(h.Window.Close); failures.Attempt(h.Main.Dispose);
        }
        failures.ThrowIfFailed();
    }

    private sealed class HomeHost
    {
        internal Initialization Database { get; }
        internal Profiles Profiles { get; }
        internal MainViewModel Main { get; }
        internal WorkspaceShell Shell { get; } = new();
        internal Window Window { get; }
        internal Task? Startup { get; private set; }
        internal HomeHost(bool failFirstInitialization = false, bool holdProfile = false)
        {
            Database = new(failFirstInitialization); Profiles = new(holdProfile);
            var profile = new LocalProfileViewModel(new AppInfo(), Database, Profiles, new Accessibility(),
                NullLogger<LocalProfileViewModel>.Instance);
            Main = new(profile, new AppearanceViewModel(new Preferences(), new ManualVisualEnvironment()));
            Shell.PublishSource(Main, moduleViewFactory: Aquavelle.UI.ViewLocator.CreateOwnedModule);
            Window = new() { Content = Shell, Width = 1100, Height = 780 };
        }
        internal Task InitializeAsync() => Startup = Main.InitializeAsync();
        internal void Open() { Window.Show(); Settle(Window); }
    }
    private sealed class AppInfo : IAppInfoService
    { public AppStatusDto GetStatus() => new("Aquavelle", "source-fixture", "/fixture/not-opened/aquavelle.db"); }
    private sealed class Accessibility : IAccessibilityService
    {
        public double FontScale => 1;
        public event EventHandler? FontScaleChanged { add { } remove { } }
    }
    private sealed class Preferences : IPresentationPreferenceStore
    {
        public Task<PresentationPreferences> LoadAsync(CancellationToken ct = default) => Task.FromResult(new PresentationPreferences());
        public Task SaveAsync(PresentationPreferences preferences, CancellationToken ct = default) => Task.CompletedTask;
    }
    private sealed class Initialization(bool failFirst) : IDatabaseInitializationService
    {
        private int calls;
        internal int Calls => Volatile.Read(ref calls);
        public Task InitializeAsync(CancellationToken ct = default) => Interlocked.Increment(ref calls) == 1 && failFirst
            ? Task.FromException(new IOException("Original local opening failure retained by the Profile command.")) : Task.CompletedTask;
    }
    private sealed class Profiles(bool hold) : ILocalProfileService
    {
        private int calls;
        internal int Calls => Volatile.Read(ref calls);
        internal AppProfileDto Saved { get; } = new(Guid.NewGuid(), "Original local profile", Currency.INR, DateTime.UtcNow);
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<AppProfileDto> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<AppProfileDto> GetAsync(CancellationToken ct = default)
        { Interlocked.Increment(ref calls); Entered.TrySetResult(); return hold ? Release.Task.WaitAsync(ct) : Task.FromResult(Saved); }
        public Task<AppProfileDto> SaveAsync(string displayName, Currency preferredCurrency, CancellationToken ct = default) =>
            Task.FromResult(Saved with { DisplayName = displayName, PreferredCurrency = preferredCurrency });
    }
}
