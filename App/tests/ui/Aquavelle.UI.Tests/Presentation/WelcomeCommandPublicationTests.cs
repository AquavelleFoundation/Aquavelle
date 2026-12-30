// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Exceptions;
using Aquavelle.Application.Interfaces;
using Aquavelle.Domain.Enums;
using Aquavelle.UI.Features.Profile;
using Aquavelle.Presentation.Preferences;
using Aquavelle.Platform.Contracts.Media;
using Aquavelle.UI.Platform;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Welcome;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Shell;
using Aquavelle.UI.Views;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Features.Connected;

// Real MainView/WelcomeView/stock Button and original Profile command; shared fixtures supply only services.
public sealed partial class CloudSessionTests
{
    [AvaloniaTheory]
    [InlineData(390)]
    [InlineData(1100)]
    public async Task WelcomeRetryInvokesOnlyTheOriginalInitializationAndReadyHidesItsCurrentView(double width)
    {
        var h = WelcomeHost.Create(_directory, width); Exception? first = null;
        try
        {
            h.Main.Profile.HasError = true; h.Open(); h.View.PublishSource(h.Main); WelcomeSettle(h.Window);
            var welcome = WelcomeChild(h); var retry = WelcomeRetry(welcome);
            var slot = Assert.IsType<PresentationCommandSlot>(retry.Command);
            Assert.Same(h.Main.Welcome, welcome.DataContext); Assert.True(retry.IsEffectivelyVisible);
            Assert.True(retry.IsEffectivelyEnabled); Assert.NotSame(h.Main.Profile.InitializeCommand, slot);
            var scene = h.Main.Welcome!.SceneUri;
            new ButtonAutomationPeer(retry).Invoke();
            var original = Assert.IsAssignableFrom<Task>(h.Main.Profile.InitializeCommand.ExecutionTask);
            await WelcomeWait(h.Services.InitializationStarted.Task);
            Assert.False(original.IsCompleted); Assert.True(h.Main.Profile.IsInitializing); Assert.True(h.Main.ShowWelcome);
            Assert.Equal(1, h.Services.InitializationRequests); Assert.False(slot.CanExecute(null));
            h.Services.InitializationRelease.TrySetResult(); await original; WelcomeSettle(h.Window);
            Assert.True(h.Main.Profile.IsReady); Assert.False(h.Main.ShowWelcome); Assert.False(welcome.IsEffectivelyVisible);
            Assert.Equal(scene, h.Main.Welcome.SceneUri); Assert.False(slot.CanExecute(null));
            slot.Execute(null); Assert.Equal(1, h.Services.InitializationRequests);
        }
        catch (Exception error) { first = error; }
        await FinishWelcome(first, h);
    }

    [AvaloniaFact]
    public async Task WelcomePublishesItsPendingRetryBeforeActualSourceWithoutStartingInitialization()
    {
        var h = WelcomeHost.Create(_directory, 390); Exception? first = null; var sources = 0;
        PresentationCommandSlot? old = null;
        try
        {
            h.Main.Profile.HasError = true; h.Open();
            using var observer = StyledElement.DataContextProperty.Changed.Subscribe(new WelcomePropertyObserver(args =>
            {
                if (args.Sender is not WelcomeView view || !ReferenceEquals(view.DataContext, h.Main.Welcome)) return;
                sources++;
                var retry = WelcomeRetry(view);
                var pending = Assert.IsType<PresentationCommandSlot>(retry.Command);
                Assert.Null(retry.CommandParameter); Assert.False(pending.CanExecute(null));
                if (old is not null) Assert.False(old.CanExecute(null));
                Assert.Equal(0, h.Services.InitializationRequests);
            }));
            h.View.PublishSource(h.Main); WelcomeSettle(h.Window);
            Assert.Equal(1, sources); Assert.True(WelcomeRetry(WelcomeChild(h)).IsEffectivelyEnabled);
            var originalView = WelcomeChild(h); old = Assert.IsType<PresentationCommandSlot>(WelcomeRetry(originalView).Command);
            h.View.PublishSource(h.Main); WelcomeSettle(h.Window);
            Assert.Equal(2, sources); Assert.NotSame(originalView, WelcomeChild(h));
            Assert.Null(originalView.DataContext); Assert.False(old.CanExecute(null));
            Assert.True(WelcomeRetry(WelcomeChild(h)).IsEffectivelyEnabled); Assert.Equal(0, h.Services.InitializationRequests);
        }
        catch (Exception error) { first = error; }
        await FinishWelcome(first, h);
    }

    [AvaloniaFact]
    public async Task WelcomeDetachAndBareReattachNeverRenewAnOldRetryOrGateTheOriginalNonUiCommand()
    {
        var h = WelcomeHost.Create(_directory, 390); Exception? first = null;
        try
        {
            h.Main.Profile.HasError = true; h.Open(); h.View.PublishSource(h.Main); WelcomeSettle(h.Window);
            var welcome = WelcomeChild(h); var slot = Assert.IsType<PresentationCommandSlot>(WelcomeRetry(welcome).Command);
            h.Window.Content = null; WelcomeSettle(h.Window);
            Assert.False(slot.CanExecute(null)); Assert.Null(welcome.DataContext);
            h.Window.Content = h.View; WelcomeSettle(h.Window);
            Assert.False(slot.CanExecute(null)); slot.Execute(null); Assert.Equal(0, h.Services.InitializationRequests);
            Assert.Empty(h.View.GetVisualDescendants().OfType<WelcomeView>());
            // Real non-UI ownership remains legitimate after this UI receiver has permanently retired.
            var original = h.Main.Profile.InitializeCommand.ExecuteAsync(null);
            await WelcomeWait(h.Services.InitializationStarted.Task); Assert.False(original.IsCompleted);
            h.Services.InitializationRelease.TrySetResult(); await original;
            Assert.True(h.Main.Profile.IsReady); Assert.Equal(1, h.Services.InitializationRequests);
            Assert.False(slot.CanExecute(null));
        }
        catch (Exception error) { first = error; }
        await FinishWelcome(first, h);
    }

    [AvaloniaFact]
    public async Task WelcomeTargetObserverFailureKeepsRawFirstAndLayoutCannotReplayTheFactory()
    {
        var h = WelcomeHost.Create(_directory, 390); Exception? first = null; PresentationCommandSlot? partial = null;
        try
        {
            h.Main.Profile.HasError = true; h.Open();
            var expected = new InvalidOperationException("actual Welcome retry target observer"); var entered = 0;
            using var observer = Button.CommandProperty.Changed.Subscribe(new WelcomePropertyObserver(args =>
            {
                if (args.Sender is not Button actual || actual.Name != "RetryInitialization"
                    || actual.Command is null || actual.FindAncestorOfType<WelcomeView>() is null) return;
                partial = Assert.IsType<PresentationCommandSlot>(actual.Command); entered++; throw expected;
            }));
            Assert.Same(expected, Assert.Throws<InvalidOperationException>(() => h.View.PublishSource(h.Main)));
            Assert.Equal(1, entered); Assert.NotNull(partial); Assert.False(partial.CanExecute(null));
            observer.Dispose(); h.Window.Height += 1; WelcomeSettle(h.Window);
            Assert.Equal(1, entered); partial.Execute(null); Assert.Equal(0, h.Services.InitializationRequests);
            Assert.Same(h.Main, h.View.DataContext); // The original root setter was not erased by presentation failure.
            h.View.RetryWelcomeCleanup(); h.View.PublishSource(h.Main); WelcomeSettle(h.Window);
            Assert.True(WelcomeRetry(WelcomeChild(h)).IsEffectivelyEnabled); Assert.False(partial.CanExecute(null));
        }
        catch (Exception error) { first = error; }
        await FinishWelcome(first, h);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WelcomeReentrantRootPublicationRetainsOriginalAssignmentButCannotAdoptInsideTheEnteredOldSetter(bool sameSource)
    {
        var a = WelcomeHost.Create(_directory, 390); var b = WelcomeHost.Create(_directory, 390);
        Exception? first = null;
        try
        {
            a.Main.Profile.HasError = b.Main.Profile.HasError = true; a.Open(); var entered = 0;
            var target = sameSource ? a : b; Exception? nestedFailure = null;
            using var observer = StyledElement.DataContextProperty.Changed.Subscribe(new WelcomePropertyObserver(args =>
            {
                if (!ReferenceEquals(args.Sender, a.View) || !ReferenceEquals(a.View.DataContext, a.Main) || entered != 0) return;
                entered++;
                try { a.View.PublishSource(target.Main); }
                catch (Exception error) { nestedFailure = error; throw; }
            }));
            var refused = Record.Exception(() => a.View.PublishSource(a.Main));
            Assert.NotNull(nestedFailure); Assert.Same(nestedFailure, refused); // Preserve the actual nested raw FIRST/aggregate.
            Assert.Equal(1, entered); Assert.Same(target.Main, a.View.DataContext);
            WelcomeSettle(a.Window); Assert.Empty(a.View.GetVisualDescendants().OfType<WelcomeView>());
            Assert.Equal(0, a.Services.InitializationRequests); Assert.Equal(0, b.Services.InitializationRequests);
            observer.Dispose();
            // The entered parent/shell refusal is not an automatic-recovery promise. Its original non-UI command remains valid.
            var original = target.Main.Profile.InitializeCommand.ExecuteAsync(null);
            await WelcomeWait(target.Services.InitializationStarted.Task);
            Assert.Equal(sameSource ? 1 : 0, a.Services.InitializationRequests);
            Assert.Equal(sameSource ? 0 : 1, b.Services.InitializationRequests);
            Assert.False(original.IsCompleted); // The original service is held; fatal parent UI feedback is not promised to recover.
        }
        catch (Exception error) { first = error; }
        await FinishWelcome(first, a, b);
    }

    [AvaloniaFact]
    public async Task WelcomeEnteredCommandCleanupCannotStopANewerSameWindowAttachment()
    {
        var h = WelcomeHost.Create(_directory, 390); Exception? first = null;
        var panel = new Panel(); h.Window.Content = panel; panel.Children.Add(h.View);
        var entered = 0; var attachments = 0;
        EventHandler<VisualTreeAttachmentEventArgs> attached = (_, _) => attachments++;
        h.View.AttachedToVisualTree += attached;
        try
        {
            h.Main.Profile.HasError = true; h.Open(); h.View.PublishSource(h.Main); WelcomeSettle(h.Window);
            var retry = WelcomeRetry(WelcomeChild(h)); var slot = Assert.IsType<PresentationCommandSlot>(retry.Command);
            var closes = h.Playback.CloseCalls; var originalAttachments = attachments;
            using var observer = Button.CommandProperty.Changed.Subscribe(new WelcomePropertyObserver(args =>
            {
                if (!ReferenceEquals(args.Sender, retry) || retry.Command is not null || entered != 0) return;
                entered++;
                // Real Panel removal has released logical/visual parent ownership before Main's detached callback.
                panel.Children.Add(h.View);
                Assert.True(attachments > originalAttachments); // Actual newer Attached event, inside the old cleanup.
                Assert.Same(h.Window, TopLevel.GetTopLevel(h.View)); Assert.Same(h.Window, NativeHost.TopLevel);
                Assert.False(slot.CanExecute(null));
            }));
            Assert.True(panel.Children.Remove(h.View)); WelcomeSettle(h.Window);
            Assert.Equal(1, entered); Assert.Contains(h.View, panel.Children);
            Assert.Same(h.Window, NativeHost.TopLevel); Assert.Equal(closes, h.Playback.CloseCalls);
            Assert.False(slot.CanExecute(null)); Assert.Equal(0, h.Services.InitializationRequests);
        }
        catch (Exception error) { first = error; }
        finally { h.View.AttachedToVisualTree -= attached; }
        await FinishWelcome(first, h);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StartupFailureKeepsFactualPrimaryAndOnlyOriginalSafeRecoveryText(bool storageFailure)
    {
        var attempt = new WelcomeRecoveryAttempt(); var services = new WelcomeRecoveryServices(attempt);
        var profile = WelcomeRecoveryProfile(services); Task? original = null; Exception? first = null;
        Exception failure = storageFailure
            ? new LocalStorageException("Restore the original device key before trying again. Your data has been kept.")
            : new InvalidOperationException("Private startup path /synthetic/private-store", new LocalStorageException("Do not unwrap this nested message."));
        try
        {
            original = profile.InitializeCommand.ExecuteAsync(null);
            await WelcomeWait(attempt.Entered.Task); Assert.Same(original, profile.InitializeCommand.ExecutionTask);
            Assert.True(profile.IsInitializing); Assert.False(original.IsCompleted);
            attempt.Returned.TrySetException(failure); await original;
            Assert.True(profile.HasError); Assert.False(profile.IsInitializing); Assert.False(profile.IsReady);
            Assert.Equal(AppText.Get("ui.could.not.open.your.local.workspace"), profile.StatusMessage);
            Assert.Equal(storageFailure ? failure.Message : string.Empty, profile.StartupRecoveryDetails);
            Assert.Same(failure, Assert.Single(attempt.Returned.Task.Exception!.InnerExceptions));
            Assert.True(original.IsCompletedSuccessfully); // The original handled failure is not a ready/store success.
            Assert.Equal(1, services.InitializationRequests); Assert.Equal(0, services.Reads); Assert.Equal(0, services.Saves);
        }
        catch (Exception error) { first = error; }
        await FinishWelcomeRecovery(first, profile, services, [original]);
    }

    [AvaloniaFact]
    public async Task StartupRetryClearsOldSafeDetailsBeforeTheNextOriginalServiceAndReady()
    {
        var a = new WelcomeRecoveryAttempt(); var b = new WelcomeRecoveryAttempt();
        var services = new WelcomeRecoveryServices(a, b); var profile = WelcomeRecoveryProfile(services);
        Task? firstTask = null, retry = null; Exception? first = null;
        const string details = "The original device key is unavailable. Keep the existing workspace.";
        try
        {
            firstTask = profile.InitializeCommand.ExecuteAsync(null); await WelcomeWait(a.Entered.Task);
            a.Returned.TrySetException(new LocalStorageException(details)); await firstTask;
            Assert.Equal(details, profile.StartupRecoveryDetails); Assert.True(profile.HasError);
            retry = profile.InitializeCommand.ExecuteAsync(null); await WelcomeWait(b.Entered.Task);
            Assert.NotSame(firstTask, retry); Assert.Same(retry, profile.InitializeCommand.ExecutionTask);
            Assert.False(retry.IsCompleted); Assert.True(profile.IsInitializing); Assert.False(profile.HasError);
            Assert.Equal(string.Empty, profile.StartupRecoveryDetails);
            Assert.Equal(AppText.Get("ui.opening.your.local.workspace"), profile.StatusMessage);
            b.Returned.TrySetResult(); await retry;
            Assert.True(profile.IsReady); Assert.False(profile.IsInitializing); Assert.False(profile.HasError);
            Assert.Equal(string.Empty, profile.StartupRecoveryDetails);
            Assert.Equal(services.Saved.DisplayName, profile.SavedDisplayName);
            Assert.Equal(2, services.InitializationRequests); Assert.Equal(1, services.Reads); Assert.Equal(0, services.Saves);
        }
        catch (Exception error) { first = error; }
        await FinishWelcomeRecovery(first, profile, services, [firstTask, retry]);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StartupCancellationRequiresTheOriginalCommandTokenAndNeverShowsRawException(bool requested)
    {
        var attempt = new WelcomeRecoveryAttempt(); var services = new WelcomeRecoveryServices(attempt);
        var profile = WelcomeRecoveryProfile(services); Task? original = null; Exception? first = null;
        profile.StartupRecoveryDetails = "Earlier safe details"; profile.HasError = true;
        try
        {
            original = profile.InitializeCommand.ExecuteAsync(null); await WelcomeWait(attempt.Entered.Task);
            Assert.Equal(string.Empty, profile.StartupRecoveryDetails); Assert.False(profile.HasError);
            if (requested) profile.InitializeCommand.Cancel();
            var failure = new OperationCanceledException("Private cancelled startup details", attempt.Token);
            attempt.Returned.TrySetException(failure); await original;
            Assert.Equal(requested, attempt.Token.IsCancellationRequested);
            Assert.Equal(AppText.Get(requested ? "ui.opening.was.cancelled.you.can.try.again" : "ui.could.not.open.your.local.workspace"), profile.StatusMessage);
            Assert.Equal(string.Empty, profile.StartupRecoveryDetails);
            Assert.True(profile.HasError); Assert.False(profile.IsReady); Assert.False(profile.IsInitializing);
            Assert.Same(failure, Assert.Single(attempt.Returned.Task.Exception!.InnerExceptions));
            Assert.True(original.IsCompletedSuccessfully); Assert.Equal(0, services.Reads);
        }
        catch (Exception error) { first = error; }
        await FinishWelcomeRecovery(first, profile, services, [original]);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StartupRecoveryObserverFailureKeepsOriginalTaskAndDoesNotPublishHasError(bool changedPhase)
    {
        var attempt = new WelcomeRecoveryAttempt(); var services = new WelcomeRecoveryServices(attempt);
        var profile = WelcomeRecoveryProfile(services); Task? original = null; Exception? first = null;
        var expected = new InvalidOperationException("Original recovery-details observer failed.");
        var storage = new LocalStorageException("Safe original key recovery guidance.");
        var observed = new List<Exception>(); var entered = 0;
        void Fail(string? property)
        { if (property == nameof(profile.StartupRecoveryDetails)) { entered++; throw expected; } }
        PropertyChangingEventHandler changing = (_, e) => { if (!changedPhase) Fail(e.PropertyName); };
        PropertyChangedEventHandler changed = (_, e) => { if (changedPhase) Fail(e.PropertyName); };
        profile.PropertyChanging += changing; profile.PropertyChanged += changed;
        try
        {
            original = profile.InitializeCommand.ExecuteAsync(null); await WelcomeWait(attempt.Entered.Task);
            attempt.Returned.TrySetException(storage);
            var actual = await Assert.ThrowsAsync<InvalidOperationException>(() => original!);
            Assert.Same(expected, actual); observed.Add(actual);
            Assert.Same(original, profile.InitializeCommand.ExecutionTask); Assert.Same(expected, profile.OperationFailure);
            Assert.Equal(1, entered); Assert.False(profile.HasError); Assert.False(profile.IsInitializing); Assert.False(profile.IsReady);
            Assert.Equal(changedPhase ? storage.Message : string.Empty, profile.StartupRecoveryDetails);
            Assert.Same(storage, Assert.Single(attempt.Returned.Task.Exception!.InnerExceptions));
            Assert.Equal(1, services.InitializationRequests); Assert.Equal(0, services.Reads);
        }
        catch (Exception error) { first = error; }
        finally { profile.PropertyChanging -= changing; profile.PropertyChanged -= changed; }
        await FinishWelcomeRecovery(first, profile, services, [original], observed.ToArray());
    }

    [AvaloniaFact]
    public async Task StartupRecoveryClearCannotCommitAfterItsChangingObserverSealsTheOriginalOwner()
    {
        var a = new WelcomeRecoveryAttempt(); var b = new WelcomeRecoveryAttempt();
        var services = new WelcomeRecoveryServices(a, b); var profile = WelcomeRecoveryProfile(services);
        Task? firstTask = null, retry = null; Exception? first = null; var sealedAtClear = false;
        const string details = "Original safe recovery details retained by the earlier failure.";
        PropertyChangingEventHandler changing = (_, e) =>
        {
            if (e.PropertyName != nameof(profile.StartupRecoveryDetails)) return;
            sealedAtClear = true; profile.SealInteractiveAdmission();
        };
        try
        {
            firstTask = profile.InitializeCommand.ExecuteAsync(null); await WelcomeWait(a.Entered.Task);
            a.Returned.TrySetException(new LocalStorageException(details)); await firstTask;
            profile.PropertyChanging += changing;
            retry = profile.InitializeCommand.ExecuteAsync(null); await retry;
            Assert.True(sealedAtClear); Assert.Same(retry, profile.InitializeCommand.ExecutionTask);
            Assert.Equal(details, profile.StartupRecoveryDetails); // Retained value is not a new failure/ready claim.
            Assert.False(profile.HasError); Assert.False(profile.IsInitializing); Assert.False(profile.IsReady);
            Assert.False(b.Entered.Task.IsCompleted); Assert.Equal(1, services.InitializationRequests); Assert.Equal(0, services.Reads);
        }
        catch (Exception error) { first = error; }
        finally { profile.PropertyChanging -= changing; }
        await FinishWelcomeRecovery(first, profile, services, [firstTask, retry]);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WelcomeRecoveryDisclosureRetainsSameSafeBodyAndCannotStartInitialization(bool storageFailure)
    {
        var h = WelcomeHost.Create(_directory, 1100); Exception? first = null;
        Exception failure = storageFailure ? new LocalStorageException("Restore the original device key before trying again.")
            : new InvalidOperationException("Private startup diagnostics must not be shown.");
        try
        {
            h.Main.Profile.HasError = true; h.Open(); h.View.PublishSource(h.Main); WelcomeSettle(h.Window);
            var welcome = WelcomeChild(h); var retry = WelcomeRetry(welcome);
            var disclosure = welcome.FindControl<Expander>("StartupRecovery")!;
            var body = welcome.FindControl<TextBlock>("StartupRecoveryText")!;
            Assert.False(disclosure.IsExpanded); Assert.False(disclosure.IsEffectivelyVisible);
            new ButtonAutomationPeer(retry).Invoke();
            var original = Assert.IsAssignableFrom<Task>(h.Main.Profile.InitializeCommand.ExecutionTask);
            await WelcomeWait(h.Services.InitializationStarted.Task);
            h.Services.InitializationRelease.TrySetException(failure); await original; WelcomeSettle(h.Window);
            Assert.Equal(AppText.Get("ui.could.not.open.your.local.workspace"), h.Main.Profile.StatusMessage);
            Assert.Equal(storageFailure, disclosure.IsEffectivelyVisible);
            Assert.Equal(storageFailure ? failure.Message : string.Empty, body.Text);
            Assert.Equal(AppText.Get("ui.startup.recovery.details"), disclosure.Header);
            Assert.Equal(disclosure.Header, disclosure.GetValue(Avalonia.Automation.AutomationProperties.NameProperty));
            Assert.True(retry.IsEffectivelyVisible); Assert.Equal(1, h.Services.InitializationRequests);
            if (storageFailure)
            {
                Assert.False(body.IsEffectivelyVisible); disclosure.IsExpanded = true; WelcomeSettle(h.Window);
                Assert.True(body.IsEffectivelyVisible); Assert.Equal(failure.Message, body.Text);
                disclosure.IsExpanded = false; WelcomeSettle(h.Window);
                Assert.Same(body, welcome.FindControl<TextBlock>("StartupRecoveryText")); Assert.False(body.IsEffectivelyVisible);
                Assert.Equal(1, h.Services.InitializationRequests); // Only disclosure state changed; no command/Task effect.
            }
        }
        catch (Exception error) { first = error; }
        await FinishWelcome(first, h);
    }

    private sealed class WelcomeRecoveryAttempt
    {
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Returned { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal CancellationToken Token { get; set; }
    }
    private sealed class WelcomeRecoveryServices(params WelcomeRecoveryAttempt[] attempts) : IDatabaseInitializationService, ILocalProfileService
    {
        internal AppProfileDto Saved { get; } = new(Guid.NewGuid(), "Original startup profile", Currency.INR, DateTime.UtcNow);
        internal int InitializationRequests { get; private set; }
        internal int Reads { get; private set; }
        internal int Saves { get; private set; }
        internal IReadOnlyList<WelcomeRecoveryAttempt> Attempts { get; } = attempts;
        public Task InitializeAsync(CancellationToken ct = default)
        {
            var attempt = Attempts[InitializationRequests++]; attempt.Token = ct;
            attempt.Entered.TrySetResult(); return attempt.Returned.Task;
        }
        public Task<AppProfileDto> GetAsync(CancellationToken ct = default)
        { Reads++; return Task.FromResult(Saved); }
        public Task<AppProfileDto> SaveAsync(string name, Currency currency, CancellationToken ct = default)
        { Saves++; return Task.FromResult(Saved with { DisplayName = name, PreferredCurrency = currency }); }
    }
    private static LocalProfileViewModel WelcomeRecoveryProfile(WelcomeRecoveryServices services) =>
        new(new ShellLifetimeAppInfo(), services, services, new ShellLifetimeAccessibility(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<LocalProfileViewModel>.Instance);
    private static async Task FinishWelcomeRecovery(Exception? first, LocalProfileViewModel profile,
        WelcomeRecoveryServices services, IReadOnlyList<Task?> originals, params Exception[] alreadyObserved)
    {
        var failures = new PresentationCleanup(first);
        var observed = new HashSet<Exception>(alreadyObserved, ReferenceEqualityComparer.Instance);
        if (first is not null) observed.Add(first);
        var retained = originals.Append(profile.InitializeCommand.ExecutionTask).ToArray();
        failures.Attempt(profile.SealInteractiveAdmission);
        foreach (var attempt in services.Attempts) attempt.Returned.TrySetResult();
        var joined = new HashSet<Task>(ReferenceEqualityComparer.Instance);
        foreach (var task in retained)
        {
            if (task is null || !joined.Add(task)) continue;
            try { await task; }
            catch (Exception error)
            { if (observed.Add(error)) failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
        }
        failures.Attempt(profile.Dispose); failures.ThrowIfFailed();
    }

    private sealed class WelcomePropertyObserver(Action<AvaloniaPropertyChangedEventArgs> next)
        : IObserver<AvaloniaPropertyChangedEventArgs>
    {
        public void OnNext(AvaloniaPropertyChangedEventArgs value) => next(value);
        public void OnError(Exception error) => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
        public void OnCompleted() { }
    }
    private static WelcomeView WelcomeChild(WelcomeHost host) => Assert.Single(host.View.GetVisualDescendants().OfType<WelcomeView>());
    private static Button WelcomeRetry(WelcomeView view) => view.FindControl<Button>("RetryInitialization")
        ?? throw new InvalidOperationException("The original Welcome retry target is absent.");
    private static void WelcomeSettle(Window window)
    { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); }
    private static Task WelcomeWait(Task original) => original.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    private static async Task FinishWelcome(Exception? first, params WelcomeHost[] hosts)
    {
        var failures = new PresentationCleanup(first);
        // Capture actual command returns before releasing all original service gates; never fabricate a replacement Task.
        var retained = hosts.Select(h => h.Main.Profile.InitializeCommand.ExecutionTask).ToArray();
        foreach (var h in hosts) failures.Attempt(h.Main.SealInteractiveAdmission);
        foreach (var h in hosts)
        {
            h.Services.InitializationRelease.TrySetResult(); h.Services.SaveRelease.TrySetResult(h.Services.Saved);
            h.Local.Release.TrySetResult([]);
        }
        var observed = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
        if (first is not null) observed.Add(first);
        var joined = new HashSet<Task>(ReferenceEqualityComparer.Instance);
        async Task Join(Task? original)
        {
            if (original is null || !joined.Add(original)) return;
            try { await original; }
            catch (Exception error)
            { if (observed.Add(error)) failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
        }
        foreach (var original in retained) await Join(original);
        foreach (var h in hosts)
        {
            await Join(h.Main.Profile.InitializeCommand.ExecutionTask);
            failures.Attempt(h.View.RetryWelcomeCleanup); failures.Attempt(h.Window.Close);
        }
        // Actual parent shutdown joins playback/draft/feature children before model/service registration retirement.
        foreach (var h in hosts) await Join(h.Main.PrepareShutdownAsync());
        foreach (var h in hosts)
        {
            failures.Attempt(h.Main.Dispose);
            failures.Attempt(h.Services.InitializationRegistration.Dispose); failures.Attempt(h.Services.SaveRegistration.Dispose);
            failures.Attempt(h.Local.Registration.Dispose);
        }
        failures.ThrowIfFailed();
    }
    private sealed class WelcomePlayback : IMediaPlayback
    {
        internal int CloseCalls { get; private set; }
        public MediaPlaybackAvailability Availability => new(false, "Welcome source fixture");
        public Task OpenAsync(MediaPlaybackRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task PauseAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task CloseAsync(CancellationToken ct = default) { CloseCalls++; return Task.CompletedTask; }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
    private sealed class WelcomeHost
    {
        internal ShellLifetimeProfileServices Services { get; } = new() { HoldInitialization = true };
        internal LifecycleLocal Local { get; } = new();
        internal WelcomePlayback Playback { get; } = new();
        internal MainViewModel Main { get; }
        internal MainView View { get; } = new();
        internal Window Window { get; }
        private WelcomeHost(string directory, double width)
        {
            var suffix = Guid.NewGuid().ToString("N");
            var session = new CloudSessionViewModel(new Authorization(new Clock()), Path.Combine(directory, suffix + ".gateway.json"));
            var workspace = new PlatformWorkspace(new AppLocaleService(Path.Combine(directory, suffix + ".language.json")),
                session, Local, new LifecycleArchives(), new LifecycleArchiveFiles(), new NoFiles(),
                Playback, new ConnectedDraftStore(new SecureStorage(), Path.Combine(directory, suffix + ".drafts")));
            var profile = new ShellLifetimeProfile(Services, new ShellLifetimeAccessibility());
            Main = new(profile, new AppearanceViewModel(new ShellLifetimePreferences(), new ShellLifetimeEnvironment()), workspace);
            Window = new() { Content = View, Width = width, Height = 780 };
        }
        internal static WelcomeHost Create(string directory, double width) => new(directory, width);
        internal void Open() { Window.Show(); WelcomeSettle(Window); }
    }
}
