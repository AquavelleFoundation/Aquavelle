// SPDX-License-Identifier: MPL-2.0
using System.Reflection;
using System.Runtime.ExceptionServices;
using Aquavelle.Platform.Contracts.Media;
using Aquavelle.UI.Shell;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Innvt.Framework.Avalonia.Presentation;
using Microsoft.Extensions.DependencyInjection;

namespace Aquavelle.UI.Tests.Features.Connected;

public sealed partial class CloudSessionTests
{
    [AvaloniaFact]
    public async Task OriginalAppearanceSealFailureRetainsPartialClosureWithoutDispatchOrProviderCleanup()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var clock = new Clock(); var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        using var main = await DepartureMainAsync(session, new DeparturePreferences());
        using var desktop = new ClassicDesktopStyleApplicationLifetime { MainWindow = new Window() };
        var app = DepartureRoot(main, desktop);
        var playback = new LifecyclePlayback(ValueTask.CompletedTask);
        var services = new ServiceCollection(); services.AddSingleton<IMediaPlayback>(_ => playback);
        var provider = services.BuildServiceProvider(); _ = provider.GetRequiredService<IMediaPlayback>();
        typeof(Aquavelle.UI.App).GetField("_services", hidden)!.SetValue(app, provider);
        var failure = new InvalidOperationException("Original public appearance seal listener failed");
        var calls = 0; Exception? first = null;
        EventHandler listener = (_, _) =>
        {
            calls++;
            var reserved = Assert.IsAssignableFrom<Task>(DepartureField(app, "_shutdown"));
            Assert.False(reserved.IsCompleted);
            Assert.True(Assert.IsType<bool>(typeof(MainViewModel).GetField("_stopping", hidden)!.GetValue(main)));
            Assert.False(Assert.IsType<bool>(typeof(PlatformWorkspace).GetField("_stopping", hidden)!.GetValue(main.Workspace)));
            InvokeDeparture(app, desktop); Assert.Same(reserved, DepartureField(app, "_shutdown"));
            throw failure;
        };
        main.Appearance.InteractiveAdmissionSealed += listener;
        try
        {
            Assert.True(main.TryResolveDeparture()); InvokeDeparture(app, desktop);
            var reserved = Assert.IsAssignableFrom<Task>(DepartureField(app, "_shutdown"));
            Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => reserved));
            Assert.Same(failure, DepartureField(app, "_shutdownPrefixFailure"));
            Assert.Same(failure, DepartureField(app, "_shutdownFailure"));
            Assert.Same(failure, await Assert.IsType<Task<Exception?>>(DepartureField(app, "_shutdownPrefix")));
            Assert.Equal("Sealing", DepartureField(app, "_shutdownPrefixStage")!.ToString());
            Assert.False(Assert.IsType<bool>(DepartureField(app, "_shutdownDispatchAttempted")));
            Assert.False(Assert.IsType<bool>(DepartureField(app, "_shutdownDispatchReturned")));
            Assert.False(Assert.IsType<bool>(DepartureField(app, "_shutdownCallbackEntered")));
            Dispatcher.UIThread.RunJobs(); InvokeDeparture(app, desktop);
            Assert.Same(reserved, DepartureField(app, "_shutdown")); Assert.Equal(1, calls);
            Assert.Null(DepartureField(app, "_shutdownWork")); Assert.Null(DepartureField(app, "_preparation"));
            Assert.Null(DepartureField(app, "_providerDisposal")); Assert.Equal(0, playback.DisposeCalls);
            Assert.True(desktop.MainWindow!.IsEnabled);
            Assert.False(Assert.IsType<bool>(DepartureField(app, "_exitAllowed")));
            Assert.False(Assert.IsType<bool>(typeof(PlatformWorkspace).GetField("_stopping", hidden)!.GetValue(main.Workspace)));
        }
        catch (Exception error) { first = error; }
        finally
        {
            main.Appearance.InteractiveAdmissionSealed -= listener;
            var cleanup = new PresentationCleanup(first);
            try { await provider.DisposeAsync(); }
            catch (Exception error) { cleanup.Attempt(() => ExceptionDispatchInfo.Capture(error).Throw()); }
            cleanup.ThrowIfFailed();
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OriginalWindowListenerFailureWaitsForActualQueuedCallbackWithoutStartingCleanup(bool enterDuringListener)
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var clock = new Clock(); var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        using var main = await DepartureMainAsync(session, new DeparturePreferences());
        var window = new Window(); using var desktop = new ClassicDesktopStyleApplicationLifetime { MainWindow = window };
        var app = DepartureRoot(main, desktop); var held = PresentationSignal();
        var cleanupFailure = new InvalidOperationException("Fixture-owned provider disposal must never reach native exit");
        var playback = new LifecyclePlayback(new ValueTask(held.Task));
        var services = new ServiceCollection(); services.AddSingleton<IMediaPlayback>(_ => playback);
        var provider = services.BuildServiceProvider(); _ = provider.GetRequiredService<IMediaPlayback>();
        typeof(Aquavelle.UI.App).GetField("_services", hidden)!.SetValue(app, provider);
        var failure = new InvalidOperationException("Original window disabled listener failed");
        var calls = 0; Task? enteredWork = null; Exception? first = null;
        EventHandler<AvaloniaPropertyChangedEventArgs> listener = (_, change) =>
        {
            if (change.Property != Control.IsEnabledProperty || window.IsEnabled) return;
            calls++;
            var reserved = Assert.IsAssignableFrom<Task>(DepartureField(app, "_shutdown"));
            var prefix = Assert.IsType<Task<Exception?>>(DepartureField(app, "_shutdownPrefix"));
            Assert.True(Assert.IsType<bool>(DepartureField(app, "_shutdownDispatchAttempted")));
            Assert.True(Assert.IsType<bool>(DepartureField(app, "_shutdownDispatchReturned")));
            Assert.False(prefix.IsCompleted); Assert.False(reserved.IsCompleted);
            if (enterDuringListener)
            {
                Dispatcher.UIThread.RunJobs();
                Assert.True(Assert.IsType<bool>(DepartureField(app, "_shutdownCallbackEntered")));
                enteredWork = Assert.IsAssignableFrom<Task>(DepartureField(app, "_shutdownWork"));
                Assert.False(enteredWork.IsCompleted); Assert.False(reserved.IsCompleted);
            }
            else Assert.False(Assert.IsType<bool>(DepartureField(app, "_shutdownCallbackEntered")));
            Assert.Null(DepartureField(app, "_preparation")); Assert.Null(DepartureField(app, "_providerDisposal"));
            Assert.Equal(0, playback.DisposeCalls);
            InvokeDeparture(app, desktop); Assert.Same(reserved, DepartureField(app, "_shutdown"));
            throw failure;
        };
        window.PropertyChanged += listener;
        try
        {
            Assert.True(main.TryResolveDeparture()); InvokeDeparture(app, desktop);
            var reserved = Assert.IsAssignableFrom<Task>(DepartureField(app, "_shutdown"));
            Assert.Same(failure, DepartureField(app, "_shutdownPrefixFailure"));
            Assert.Same(failure, await Assert.IsType<Task<Exception?>>(DepartureField(app, "_shutdownPrefix")));
            Assert.Equal("DisablingWindow", DepartureField(app, "_shutdownPrefixStage")!.ToString());
            if (!enterDuringListener)
            {
                Assert.False(reserved.IsCompleted); Assert.Null(DepartureField(app, "_shutdownWork"));
            }
            Dispatcher.UIThread.RunJobs();
            var actual = Assert.IsAssignableFrom<Task>(DepartureField(app, "_shutdownWork"));
            if (enteredWork is not null) Assert.Same(enteredWork, actual);
            Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => reserved));
            await actual; // The same actual callback Task has returned from its caught refusal.
            Assert.True(actual.IsCompletedSuccessfully);
            Assert.True(Assert.IsType<bool>(DepartureField(app, "_shutdownCallbackEntered")));
            Assert.Same(failure, DepartureField(app, "_shutdownFailure"));
            Assert.Null(DepartureField(app, "_preparation")); Assert.Null(DepartureField(app, "_providerDisposal"));
            Assert.Equal(0, playback.DisposeCalls); Assert.False(window.IsEnabled); Assert.Equal(1, calls);
            Assert.False(Assert.IsType<bool>(DepartureField(app, "_exitAllowed")));
            InvokeDeparture(app, desktop); Dispatcher.UIThread.RunJobs();
            Assert.Same(reserved, DepartureField(app, "_shutdown")); Assert.Same(actual, DepartureField(app, "_shutdownWork"));
            Assert.Equal(1, calls); Assert.Equal(0, playback.DisposeCalls);
        }
        catch (Exception error) { first = error; }
        finally
        {
            window.PropertyChanged -= listener;
            var cleanup = new PresentationCleanup(first);
            held.TrySetException(cleanupFailure); cleanup.Attempt(() => Dispatcher.UIThread.RunJobs());
            if (DepartureField(app, "_shutdownWork") is Task actual)
            {
                try { await actual; }
                catch (Exception error) { cleanup.Attempt(() => ExceptionDispatchInfo.Capture(error).Throw()); }
            }
            if (DepartureField(app, "_shutdown") is Task reserved && reserved.IsCompleted)
            {
                try { await reserved; }
                catch (Exception error) when (ReferenceEquals(error, failure) || ReferenceEquals(error, cleanupFailure)) { }
                catch (Exception error) { cleanup.Attempt(() => ExceptionDispatchInfo.Capture(error).Throw()); }
            }
            // Join an actual App disposal if it entered on the old regression; otherwise this fixture
            // still owns its provider and disposes it exactly once, after the actual callback returned.
            var disposal = DepartureField(app, "_providerDisposal") as Task ?? provider.DisposeAsync().AsTask();
            try { await disposal; }
            catch (Exception error) when (ReferenceEquals(error, cleanupFailure)) { }
            catch (Exception error) { cleanup.Attempt(() => ExceptionDispatchInfo.Capture(error).Throw()); }
            cleanup.ThrowIfFailed();
        }
    }
}
