// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Reflection;
using Aquavelle.Platform.Contracts.Media;
using Aquavelle.UI.Shell;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;

namespace Aquavelle.UI.Tests.Features.Connected;

public sealed partial class CloudSessionTests
{
    private const BindingFlags EscapeHatchHidden = BindingFlags.Instance | BindingFlags.NonPublic;

    private sealed class EscapeHatchFixture(
        MainViewModel main,
        Window window,
        ClassicDesktopStyleApplicationLifetime desktop,
        Aquavelle.UI.App app,
        ServiceProvider provider,
        LifecyclePlayback playback)
    {
        public MainViewModel Main => main;
        public Window Window => window;
        public ClassicDesktopStyleApplicationLifetime Desktop => desktop;
        public Aquavelle.UI.App App => app;
        public ServiceProvider Provider => provider;
        public LifecyclePlayback Playback => playback;
        public int Exits { get; set; }
        public int Closed { get; set; }

        public void TriggerExplicitDeparture(bool useShutdownRequested)
        {
            if (useShutdownRequested) Desktop.TryShutdown();
            else Window.Close();
        }

        public void AssertCleanEscapeWithinBudget(bool useShutdownRequested, Exception expectedFailure, int expectedDisposeCalls)
        {
            var sw = Stopwatch.StartNew();
            TriggerExplicitDeparture(useShutdownRequested);
            sw.Stop();

            Assert.True(sw.ElapsedMilliseconds < 200, $"Expected clean exit in < 200 ms, took {sw.ElapsedMilliseconds} ms.");
            Assert.True(Assert.IsType<bool>(DepartureField(App, "_exitAllowed")));
            Assert.Equal(1, Exits);
            if (!useShutdownRequested)
            {
                Assert.Equal(1, Closed);
                Assert.False(Window.IsVisible);
            }
            Assert.Same(expectedFailure, DepartureField(App, "_shutdownFailure"));
            Assert.Equal(expectedDisposeCalls, Playback.DisposeCalls);
        }
    }

    private async Task<EscapeHatchFixture> CreateEscapeHatchFixtureAsync(ValueTask disposalResult)
    {
        var clock = new Clock();
        var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        var main = await DepartureMainAsync(session, new DeparturePreferences());
        var window = new Window();
        var desktop = new ClassicDesktopStyleApplicationLifetime { MainWindow = window };
        var app = DepartureRoot(main, desktop);
        app.AttachDesktopShutdownHandlers(desktop);
        app.AttachMainWindowClosingHandler(window, desktop);

        var playback = new LifecyclePlayback(disposalResult);
        var services = new ServiceCollection();
        services.AddSingleton<IMediaPlayback>(_ => playback);
        var provider = services.BuildServiceProvider();
        _ = provider.GetRequiredService<IMediaPlayback>();
        typeof(Aquavelle.UI.App).GetField("_services", EscapeHatchHidden)!.SetValue(app, provider);

        var fixture = new EscapeHatchFixture(main, window, desktop, app, provider, playback);
        desktop.Exit += (_, _) => fixture.Exits++;
        window.Closed += (_, _) => fixture.Closed++;

        window.Show();
        Dispatcher.UIThread.RunJobs();
        return fixture;
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TerminalShutdownDisposalFailureRetainsFirstFailureThenAllowsExplicitCloseOrQuitWithoutForceQuit(bool useShutdownRequested)
    {
        var failure = new InvalidOperationException("Terminal provider disposal failure");
        var f = await CreateEscapeHatchFixtureAsync(ValueTask.FromException(failure));
        using var main = f.Main;
        using var desktop = f.Desktop;

        Task? shutdown = null;
        try
        {
            f.TriggerExplicitDeparture(useShutdownRequested);

            shutdown = Assert.IsAssignableFrom<Task>(DepartureField(f.App, "_shutdown"));
            Dispatcher.UIThread.RunJobs();
            Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(
                () => shutdown.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)));
            Assert.Same(failure, DepartureField(f.App, "_shutdownFailure"));
            Assert.False(Assert.IsType<bool>(DepartureField(f.App, "_exitAllowed")));
            Assert.Equal(1, f.Playback.DisposeCalls);
            Assert.Equal(0, f.Exits);
            Assert.Equal(0, f.Closed);
            Assert.True(f.Window.IsVisible);

            InvokeDeparture(f.App, desktop);
            Dispatcher.UIThread.RunJobs();
            Assert.Same(shutdown, DepartureField(f.App, "_shutdown"));
            Assert.False(Assert.IsType<bool>(DepartureField(f.App, "_exitAllowed")));
            Assert.Equal(1, f.Playback.DisposeCalls);

            f.AssertCleanEscapeWithinBudget(useShutdownRequested, failure, expectedDisposeCalls: 1);
            Assert.Same(shutdown, DepartureField(f.App, "_shutdown"));
        }
        finally
        {
            if (f.Window.IsVisible) f.Window.Hide();
            if (shutdown is not null)
            {
                try { await shutdown.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); }
                catch (InvalidOperationException error) when (ReferenceEquals(error, failure)) { }
            }
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TerminalStartupOrOperationFailureRetainsFirstFailureThenAllowsExplicitCloseOrQuitWithoutForceQuit(bool useShutdownRequested)
    {
        var f = await CreateEscapeHatchFixtureAsync(ValueTask.CompletedTask);
        using var main = f.Main;
        using var desktop = f.Desktop;

        var startupFailure = new InvalidOperationException("Terminal startup initialization failure");
        var failedStartup = Task.FromException(startupFailure);
        _ = failedStartup.Exception;
        typeof(Aquavelle.UI.App).GetField("_startup", EscapeHatchHidden)!.SetValue(f.App, failedStartup);
        typeof(Aquavelle.UI.App).GetMethod("ReportOperationFailure", EscapeHatchHidden)!.Invoke(f.App, [startupFailure]);

        Task? shutdown = null;
        try
        {
            f.TriggerExplicitDeparture(useShutdownRequested);

            shutdown = Assert.IsAssignableFrom<Task>(DepartureField(f.App, "_shutdown"));
            Dispatcher.UIThread.RunJobs();
            Assert.Same(startupFailure, await Assert.ThrowsAsync<InvalidOperationException>(
                () => shutdown.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)));
            Assert.Same(startupFailure, DepartureField(f.App, "_shutdownFailure"));
            Assert.False(Assert.IsType<bool>(DepartureField(f.App, "_exitAllowed")));
            Assert.Equal(0, f.Playback.DisposeCalls);
            Assert.Null(DepartureField(f.App, "_providerDisposal"));
            Assert.Equal(0, f.Exits);
            Assert.Equal(0, f.Closed);
            Assert.True(f.Window.IsVisible);

            f.AssertCleanEscapeWithinBudget(useShutdownRequested, startupFailure, expectedDisposeCalls: 0);
        }
        finally
        {
            if (f.Window.IsVisible) f.Window.Hide();
            if (shutdown is not null)
            {
                try { await shutdown.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); }
                catch (InvalidOperationException error) when (ReferenceEquals(error, startupFailure)) { }
            }
            await f.Provider.DisposeAsync();
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TerminalShutdownPrefixFailureRetainsFirstFailureThenAllowsExplicitCloseOrQuitWithoutForceQuit(bool useShutdownRequested)
    {
        var f = await CreateEscapeHatchFixtureAsync(ValueTask.CompletedTask);
        using var main = f.Main;
        using var desktop = f.Desktop;

        var prefixFailure = new InvalidOperationException("Terminal shutdown prefix failure");
        EventHandler listener = (_, _) => throw prefixFailure;
        main.Appearance.InteractiveAdmissionSealed += listener;

        try
        {
            f.TriggerExplicitDeparture(useShutdownRequested);

            var shutdown = Assert.IsAssignableFrom<Task>(DepartureField(f.App, "_shutdown"));
            Assert.Same(prefixFailure, await Assert.ThrowsAsync<InvalidOperationException>(
                () => shutdown.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)));
            Assert.Same(prefixFailure, DepartureField(f.App, "_shutdownFailure"));
            Assert.Null(DepartureField(f.App, "_shutdownWork"));
            Assert.False(Assert.IsType<bool>(DepartureField(f.App, "_exitAllowed")));
            Assert.Equal(0, f.Playback.DisposeCalls);
            Assert.Equal(0, f.Exits);
            Assert.Equal(0, f.Closed);
            Assert.True(f.Window.IsVisible);

            InvokeDeparture(f.App, desktop);
            Dispatcher.UIThread.RunJobs();
            Assert.False(Assert.IsType<bool>(DepartureField(f.App, "_exitAllowed")));

            f.AssertCleanEscapeWithinBudget(useShutdownRequested, prefixFailure, expectedDisposeCalls: 0);
        }
        finally
        {
            main.Appearance.InteractiveAdmissionSealed -= listener;
            if (f.Window.IsVisible) f.Window.Hide();
            await f.Provider.DisposeAsync();
        }
    }
}
