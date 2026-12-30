// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Reflection;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Domain.Enums;
using Aquavelle.Platform.Contracts.Media;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Shell;

namespace Aquavelle.UI.Tests.Features.Connected;

/// <summary>Actual owned session/workspace lifetimes; no native playback or physical cleanup success is implied.</summary>
public sealed partial class CloudSessionTests
{
    [Fact] public async Task SessionDisposalClosesBeforeObserversAndAttemptsCancellationAndTransportAfterFailures()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var gateway = new Gateway();
        var transportFailure = new InvalidOperationException("Transport disposal failed");
        var transport = new LifecycleTransport(gateway, transportFailure);
        var session = await CreateLifecycleSessionAsync(auth, clock, transport);
        var account = session.Account; var version = session.ContextVersion;
        var readyFailure = new InvalidOperationException("Readiness closure observer failed");
        var transitionFailure = new InvalidOperationException("Transition closure observer failed");
        var contextFailure = new InvalidOperationException("Context closure observer failed");
        var cancellationFailure = new InvalidOperationException("Session cancellation callback failed");
        var notices = new List<string>(); var started = PresentationSignal();
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationTokenRegistration registration = default;
        gateway.Route = (_, ct) =>
        {
            registration = ct.Register(() => { Assert.False(session.IsContextReady); throw cancellationFailure; });
            started.TrySetResult(); return response.Task;
        };
        var pending = session.RefreshAccountCommand.ExecuteAsync(null);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        session.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(CloudSessionViewModel.IsContextReady))
            { Assert.False(session.IsContextReady); Assert.True(session.IsChangingContext); notices.Add("ready"); throw readyFailure; }
            if (change.PropertyName == nameof(CloudSessionViewModel.IsChangingContext))
            { notices.Add("transition"); throw transitionFailure; }
        };
        session.ContextChanged += (_, _) => { notices.Add("context-failed"); throw contextFailure; };
        session.ContextChanged += (_, _) => { Assert.False(session.IsContextReady); notices.Add("context-later"); };
        var error = Assert.Throws<AggregateException>(session.Dispose);
        Assert.Equal(5, error.InnerExceptions.Count);
        Assert.Same(readyFailure, error.InnerExceptions[0]); Assert.Same(transitionFailure, error.InnerExceptions[1]);
        Assert.Same(contextFailure, error.InnerExceptions[2]);
        Assert.Same(cancellationFailure, Assert.Single(Assert.IsType<AggregateException>(error.InnerExceptions[3]).Flatten().InnerExceptions));
        Assert.Same(transportFailure, error.InnerExceptions[4]);
        Assert.Equal(new[] { "ready", "transition", "context-failed", "context-later" }, notices);
        Assert.Equal(1, transport.DisposeCalls); Assert.False(session.IsContextReady); Assert.True(session.IsChangingContext);
        Assert.True(session.ContextVersion > version); Assert.Same(account, session.Account); Assert.False(auth.SignedOut);
        session.Dispose(); Assert.Equal(1, transport.DisposeCalls); Assert.Equal(4, notices.Count);
        response.SetResult(new HttpResponseMessage(HttpStatusCode.NoContent)); await pending; registration.Dispose();
        await session.RefreshAccountCommand.ExecuteAsync(null); Assert.Equal(1, gateway.AccountRequests);
    }

    [Fact] public async Task SessionDisposedDuringOwnedRestorationNeverPublishesReadyOrFinishedTransitionAfterRelease()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var gateway = new Gateway();
        var transport = new LifecycleTransport(gateway); var session = await CreateLifecycleSessionAsync(auth, clock, transport);
        var started = PresentationSignal(); var release = PresentationSignal(); var ready = new List<bool>(); var transition = new List<bool>();
        session.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(CloudSessionViewModel.IsContextReady)) ready.Add(session.IsContextReady);
            if (change.PropertyName == nameof(CloudSessionViewModel.IsChangingContext)) transition.Add(session.IsChangingContext);
        };
        session.RestoreDraftsAsync = _ => { started.TrySetResult(); return release.Task; };
        session.HasConnectedDrafts = () => true; session.ProfileChoice = session.Profiles[1];
        var pending = session.ConfirmSwitchCommand.ExecuteAsync(null);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); session.Dispose();
        Assert.False(session.IsContextReady); Assert.True(session.IsChangingContext); Assert.False(pending.IsCompleted);
        release.SetResult(); await pending;
        Assert.Equal(new[] { false }, ready); Assert.Equal(new[] { true }, transition);
        Assert.False(session.IsContextReady); Assert.True(session.IsChangingContext); Assert.Equal(1, transport.DisposeCalls);
        await session.RefreshAccountCommand.ExecuteAsync(null); Assert.Equal(1, gateway.AccountRequests);
        session.Dispose(); Assert.Equal(1, transport.DisposeCalls);
    }

    [AvaloniaFact] public async Task WorkspaceAttemptsLaterOwnersAndClosesAdmissionBeforeAnyFailingOwnedCleanup()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var gateway = new Gateway();
        var transportFailure = new InvalidOperationException("Owned transport cleanup failed");
        var transport = new LifecycleTransport(gateway, transportFailure);
        var session = await CreateLifecycleSessionAsync(auth, clock, transport);
        var playback = new LifecyclePlayback(ValueTask.CompletedTask);
        var localFailure = new InvalidOperationException("Owned local request cancellation failed");
        var local = new LifecycleLocal(localFailure); var archives = new LifecycleArchives();
        var workspace = new PlatformWorkspace(new AppLocaleService(Path.Combine(_directory, "workspace-lifetime-locale.json")),
            session, local, archives, new LifecycleArchiveFiles(), new NoFiles(), playback,
            new ConnectedDraftStore(new SecureStorage(), Path.Combine(_directory, "workspace-lifetime-drafts")));
        var pendingLocal = workspace.Local.RefreshCommand.ExecuteAsync(null);
        await local.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var physicalOrder = new List<string>();
        var closureFailure = new InvalidOperationException("Early feature invalidation failed");
        var groveFailure = new InvalidOperationException("Later Grove lifetime observer failed");
        var recoveryFailure = new InvalidOperationException("Recovery password observer failed");
        workspace.Stream.PropertyChanged += (_, change) =>
        { if (change.PropertyName == "Status") { Assert.False(session.IsContextReady); throw closureFailure; } };
        workspace.Grove.PropertyChanged += (_, change) =>
        { if (change.PropertyName == nameof(workspace.Grove.IsPresentationAlive)) { Assert.False(session.IsContextReady); Assert.Null(session.PreserveDraftsAsync); physicalOrder.Add("grove"); throw groveFailure; } };
        workspace.Recovery.Password = "Unsubmitted local recovery secret";
        workspace.Recovery.PropertyChanged += (_, change) =>
        { if (change.PropertyName == nameof(workspace.Recovery.Password)) { Assert.Equal("", workspace.Recovery.Password); physicalOrder.Add("recovery"); throw recoveryFailure; } };
        local.OnCancel = () => { Assert.False(session.IsContextReady); Assert.False(workspace.Grove.IsPresentationAlive); physicalOrder.Add("local"); };
        transport.OnDispose = () => physicalOrder.Add("http"); playback.OnDispose = () => physicalOrder.Add("playback");
        var error = Assert.Throws<AggregateException>(workspace.Dispose);
        var failures = new Exception[] { closureFailure, groveFailure, localFailure, recoveryFailure, transportFailure };
        Assert.Equal(failures, error.Flatten().InnerExceptions.OrderBy(item => Array.IndexOf(failures, item)));
        Assert.Equal(new[] { "grove", "local", "recovery", "http" }, physicalOrder);
        Assert.False(session.IsContextReady); Assert.True(session.IsChangingContext); Assert.False(workspace.Grove.IsPresentationAlive);
        Assert.Equal(1, local.Cancellations); Assert.Equal(1, transport.DisposeCalls); Assert.Equal(0, playback.DisposeCalls);
        Assert.Equal("", workspace.Recovery.Password); Assert.False(auth.SignedOut);
        workspace.Dispose(); Assert.Equal(1, transport.DisposeCalls); Assert.Equal(0, playback.DisposeCalls);
        local.Release.SetResult([]); await pendingLocal;
        var localCalls = local.Requests; await workspace.Local.RefreshCommand.ExecuteAsync(null);
        await workspace.Recovery.ExportCommand.ExecuteAsync(null); await workspace.Weather.CheckAvailabilityCommand.ExecuteAsync(null);
        Assert.Equal(localCalls, local.Requests); Assert.Equal(0, archives.Exports); Assert.Equal(1, gateway.AccountRequests);
        local.Registration.Dispose();
    }

    [AvaloniaFact] public async Task WorkspaceDisposalDoesNotWaitForOrReplayPendingAsynchronousPlayerCleanup()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var gateway = new Gateway();
        var transport = new LifecycleTransport(gateway); var session = await CreateLifecycleSessionAsync(auth, clock, transport);
        var release = PresentationSignal(); var playback = new LifecyclePlayback(new ValueTask(release.Task));
        var workspace = new PlatformWorkspace(new AppLocaleService(Path.Combine(_directory, "pending-playback-locale.json")),
            session, new LifecycleLocal(), new LifecycleArchives(), new LifecycleArchiveFiles(), new NoFiles(), playback,
            new ConnectedDraftStore(new SecureStorage(), Path.Combine(_directory, "pending-playback-drafts")));
        workspace.Dispose(); Assert.False(release.Task.IsCompleted); Assert.Equal(0, playback.DisposeCalls);
        Assert.False(session.IsContextReady); Assert.True(session.IsChangingContext); Assert.Equal(1, transport.DisposeCalls);
        workspace.Dispose(); Assert.Equal(0, playback.DisposeCalls); release.SetResult(); await release.Task;
    }

    [AvaloniaFact] public async Task ApplicationRootRetainsOneAsyncProviderDisposalAfterPartialCompositionFailure()
    {
        // Exercise the real root and DI container without activating native exit or local app-data startup.
        const BindingFlags privateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        var appType = typeof(Aquavelle.UI.App);
        var servicesField = appType.GetField("_services", privateInstance)!;
        var shutdownField = appType.GetField("_shutdown", privateInstance)!;
        var disposalField = appType.GetField("_providerDisposal", privateInstance)!;
        var failureField = appType.GetField("_shutdownFailure", privateInstance)!;
        var exitField = appType.GetField("_exitAllowed", privateInstance)!;
        var request = appType.GetMethod("RequestShutdown", privateInstance)!;
        var compositionFailure = new InvalidOperationException("Composition failed after async media acquisition");
        var disposalFailure = new InvalidOperationException("The first provider disposal could not finish cleanup");
        var entered = PresentationSignal(); var release = PresentationSignal();
        var playback = new LifecyclePlayback(new ValueTask(release.Task));
        playback.OnDispose = () => entered.TrySetResult();
        var services = new ServiceCollection();
        services.AddSingleton<IMediaPlayback>(_ => playback);
        services.AddSingleton<MainViewModel>(resolver =>
        {
            _ = resolver.GetRequiredService<IMediaPlayback>();
            throw compositionFailure;
        });
        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        Assert.Same(compositionFailure, Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<MainViewModel>()));
        using var desktop = new ClassicDesktopStyleApplicationLifetime();
        var exits = 0; desktop.Exit += (_, _) => exits++;
        var app = new Aquavelle.UI.App { ApplicationLifetime = desktop };
        // This is the actual partial-composition ownership state: provider acquired, Main never published.
        servicesField.SetValue(app, provider);
        Task? shutdown = null;
        try
        {
            request.Invoke(app, [desktop]);
            shutdown = Assert.IsAssignableFrom<Task>(shutdownField.GetValue(app));
            Assert.False(shutdown.IsCompleted); Assert.Equal(0, playback.DisposeCalls);
            Assert.Null(disposalField.GetValue(app));
            request.Invoke(app, [desktop]); Assert.Same(shutdown, shutdownField.GetValue(app));
            Dispatcher.UIThread.RunJobs();
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var actualDisposal = Assert.IsAssignableFrom<Task>(disposalField.GetValue(app));
            Assert.False(release.Task.IsCompleted); Assert.False(actualDisposal.IsCompleted); Assert.False(shutdown.IsCompleted);
            Assert.Equal(1, playback.DisposeCalls); Assert.Equal(0, exits);
            request.Invoke(app, [desktop]);
            Assert.Same(shutdown, shutdownField.GetValue(app)); Assert.Same(actualDisposal, disposalField.GetValue(app));
            Assert.Equal(1, playback.DisposeCalls);
            release.SetException(disposalFailure);
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => shutdown.WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.Same(disposalFailure, error); Assert.Same(disposalFailure, failureField.GetValue(app));
            Assert.True(actualDisposal.IsFaulted); Assert.False(Assert.IsType<bool>(exitField.GetValue(app))); Assert.Equal(0, exits);
            request.Invoke(app, [desktop]);
            Assert.Same(shutdown, shutdownField.GetValue(app)); Assert.Same(actualDisposal, disposalField.GetValue(app));
            Assert.Equal(1, playback.DisposeCalls);
            Assert.Same(disposalFailure, await Assert.ThrowsAsync<InvalidOperationException>(() => shutdown.WaitAsync(TimeSpan.FromSeconds(10))));
        }
        finally
        {
            // Always settle the first owned flight; a second provider disposal is never used as cleanup evidence.
            release.TrySetException(disposalFailure);
            Dispatcher.UIThread.RunJobs();
            var owned = shutdown ?? shutdownField.GetValue(app) as Task;
            if (owned is not null)
            {
                try { await owned.WaitAsync(TimeSpan.FromSeconds(10)); }
                catch (InvalidOperationException error) when (ReferenceEquals(error, disposalFailure)) { }
            }
            else
            {
                try { await provider.DisposeAsync(); }
                catch (InvalidOperationException error) when (ReferenceEquals(error, disposalFailure)) { }
            }
        }
    }

    // R859 SOURCE ONLY: UNRUN_NOT_PARSED_NOT_COMPILED. Public lifecycle commands,
    // actual synthetic HTTP/delegates and actual existing authority setters only.
    [Theory]
    [InlineData("equal")] [InlineData("changed")] [InlineData("empty")]
    public async Task AccountLoadCurrentAdoptionPreservesEqualitySuppressedSettersAndNormalOwnedWrites(string shape)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var gateway = new Gateway();
        using var session = await CreateLifecycleSessionAsync(auth, clock, new LifecycleTransport(gateway));
        var oldAccount = session.Account!; var oldProfile = session.CurrentProfile; var oldChoice = session.ProfileChoice;
        var context = session.ContextVersion; var preserve = 0; var restore = 0; var currentChanging = 0; var choiceChanging = 0;
        ProfileDto[] rows = shape == "empty" ? [] : oldAccount.Profiles.Select(profile => shape == "equal" ? profile : profile with { Revision = profile.Revision + 1 }).ToArray();
        var returned = oldAccount with { DisplayName = "Returned account", Profiles = rows };
        session.PreserveDraftsAsync = _ => { preserve++; Assert.Same(oldAccount, session.Account); Assert.Same(oldProfile, session.CurrentProfile); return Task.CompletedTask; };
        session.RestoreDraftsAsync = _ => { restore++; Assert.False(session.IsContextReady); return Task.CompletedTask; };
        PropertyChangingEventHandler changing = (_, args) =>
        { if (args.PropertyName == nameof(session.CurrentProfile)) currentChanging++; if (args.PropertyName == nameof(session.ProfileChoice)) choiceChanging++; };
        NotifyCollectionChangedEventHandler roster = (_, _) => Assert.False(session.IsContextReady);
        session.PropertyChanging += changing; session.Profiles.CollectionChanged += roster;
        gateway.Route = (_, _) => Task.FromResult(PresentationJson(returned, PlatformJsonContext.Default.AccountDto));
        try { var original = session.RefreshAccountCommand.ExecuteAsync(null); await original; }
        finally { session.PropertyChanging -= changing; session.Profiles.CollectionChanged -= roster; }
        Assert.Equal(1, preserve); Assert.Equal(shape == "changed" ? 1 : 0, restore); Assert.Equal("Returned account", session.Account!.DisplayName);
        Assert.Equal(rows.Select(profile => profile.Id), session.Profiles.Select(profile => profile.Id)); Assert.True(session.IsContextReady); Assert.False(session.IsChangingContext);
        if (shape == "equal")
        { Assert.Same(oldProfile, session.CurrentProfile); Assert.Equal(oldChoice, session.ProfileChoice); Assert.Same(session.Profiles[0], session.ProfileChoice); Assert.Equal(0, currentChanging); Assert.Equal(2, choiceChanging); Assert.Equal(context, session.ContextVersion); }
        else
        {
            Assert.Equal(context + 1, session.ContextVersion); Assert.Equal(1, currentChanging); Assert.Equal(shape == "empty" ? 1 : 2, choiceChanging);
            if (shape == "empty") { Assert.Null(session.CurrentProfile); Assert.Null(session.ProfileChoice); }
            else { Assert.Same(session.Profiles[0], session.CurrentProfile); Assert.Same(session.CurrentProfile, session.ProfileChoice); }
        }
    }

    [Fact]
    public async Task AccountLoadOwnsChoiceNullBeforeResetBindingAndRestoresTheCurrentSelection()
    {
        var clock = new Clock(); var gateway = new Gateway();
        using var session = await CreateLifecycleSessionAsync(new Authorization(clock), clock, new LifecycleTransport(gateway));
        var oldProfile = session.CurrentProfile; var context = session.ContextVersion; var resets = 0;
        var returned = session.Account! with { DisplayName = "Current reset binding result" };
        NotifyCollectionChangedEventHandler binding = (_, args) =>
        {
            if (args.Action != NotifyCollectionChangedAction.Reset) return;
            resets++; Assert.Null(session.ProfileChoice);
            session.ProfileChoice = null; // Actual ItemsSource Reset -> SelectedItem binding; an owned equality-suppressed write.
        };
        session.Profiles.CollectionChanged += binding;
        gateway.Route = (_, _) => Task.FromResult(PresentationJson(returned, PlatformJsonContext.Default.AccountDto));
        try { var original = session.RefreshAccountCommand.ExecuteAsync(null); await original; }
        finally { session.Profiles.CollectionChanged -= binding; }
        Assert.Equal(1, resets); Assert.Equal(2, session.Profiles.Count); Assert.Same(oldProfile, session.CurrentProfile);
        Assert.Same(session.Profiles[0], session.ProfileChoice); Assert.Equal(context, session.ContextVersion);
        Assert.Equal("Current reset binding result", session.Account!.DisplayName); Assert.True(session.IsContextReady); Assert.False(session.IsChangingContext);
    }

    [Theory]
    [InlineData("ready-closing")] [InlineData("transition-starting")]
    [InlineData("account-changing")] [InlineData("account-changed")]
    [InlineData("signed-in")] [InlineData("policy")]
    [InlineData("profiles-reset")] [InlineData("profiles-add")]
    [InlineData("current-changing")] [InlineData("current-changed")]
    [InlineData("choice-changing")] [InlineData("choice-changed")]
    [InlineData("choice-restoring-changing")] [InlineData("choice-restoring-changed")]
    [InlineData("context")] [InlineData("transition-finished")] [InlineData("ready-offered")]
    public async Task AccountLoadDisposalAtPublicationBoundaryNeverResumesTheStoppedRoster(string boundary)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var gateway = new Gateway(); var transport = new LifecycleTransport(gateway);
        var session = await CreateLifecycleSessionAsync(auth, clock, transport);
        var returned = session.Account! with { DisplayName = "Returned before callback", Profiles = session.Profiles.Select(profile => profile with { Revision = profile.Revision + 1 }).ToArray() };
        var fired = false; AccountDto? stoppedAccount = null; ProfileDto? stoppedCurrent = null; ProfileDto? stoppedChoice = null; ProfileDto[]? stoppedRows = null;
        void Stop()
        {
            if (fired) return; fired = true; session.Dispose();
            stoppedAccount = session.Account; stoppedCurrent = session.CurrentProfile; stoppedChoice = session.ProfileChoice; stoppedRows = session.Profiles.ToArray();
        }
        PropertyChangingEventHandler changing = (_, args) =>
        {
            if (boundary == "account-changing" && args.PropertyName == nameof(session.Account)
                || boundary == "current-changing" && args.PropertyName == nameof(session.CurrentProfile)
                || boundary == "choice-changing" && args.PropertyName == nameof(session.ProfileChoice)
                || boundary == "choice-restoring-changing" && args.PropertyName == nameof(session.ProfileChoice) && session.ProfileChoice is null) Stop();
        };
        PropertyChangedEventHandler changed = (_, args) =>
        {
            if (boundary == "ready-closing" && args.PropertyName == nameof(session.IsContextReady) && !session.IsContextReady
                || boundary == "ready-offered" && args.PropertyName == nameof(session.IsContextReady) && session.IsContextReady
                || boundary == "transition-starting" && args.PropertyName == nameof(session.IsChangingContext) && session.IsChangingContext
                || boundary == "transition-finished" && args.PropertyName == nameof(session.IsChangingContext) && !session.IsChangingContext
                || boundary == "account-changed" && args.PropertyName == nameof(session.Account)
                || boundary == "signed-in" && args.PropertyName == nameof(session.IsSignedIn)
                || boundary == "policy" && args.PropertyName == nameof(session.Policy)
                || boundary == "current-changed" && args.PropertyName == nameof(session.CurrentProfile)
                || boundary == "choice-changed" && args.PropertyName == nameof(session.ProfileChoice)
                || boundary == "choice-restoring-changed" && args.PropertyName == nameof(session.ProfileChoice) && session.ProfileChoice is not null) Stop();
        };
        NotifyCollectionChangedEventHandler roster = (_, args) =>
        { if (boundary == "profiles-reset" && args.Action == NotifyCollectionChangedAction.Reset || boundary == "profiles-add" && args.Action == NotifyCollectionChangedAction.Add) Stop(); };
        EventHandler context = (_, _) => { if (boundary == "context") Stop(); };
        session.PropertyChanging += changing; session.PropertyChanged += changed; session.Profiles.CollectionChanged += roster; session.ContextChanged += context;
        gateway.Route = (_, _) => Task.FromResult(PresentationJson(returned, PlatformJsonContext.Default.AccountDto));
        try
        {
            var original = session.RefreshAccountCommand.ExecuteAsync(null); await original;
            Assert.True(fired); Assert.Same(stoppedAccount, session.Account); Assert.Same(stoppedCurrent, session.CurrentProfile); Assert.Same(stoppedChoice, session.ProfileChoice);
            Assert.Equal(stoppedRows!.Length, session.Profiles.Count); for (var i = 0; i < stoppedRows.Length; i++) Assert.Same(stoppedRows[i], session.Profiles[i]);
            Assert.False(session.IsContextReady); Assert.True(session.IsChangingContext); Assert.Equal(1, transport.DisposeCalls); Assert.False(auth.SignedOut);
            await session.RefreshAccountCommand.ExecuteAsync(null); Assert.Equal(1, transport.DisposeCalls);
        }
        finally
        { session.PropertyChanging -= changing; session.PropertyChanged -= changed; session.Profiles.CollectionChanged -= roster; session.ContextChanged -= context; session.Dispose(); }
    }

    [Theory]
    [InlineData("account")] [InlineData("account-aba")]
    [InlineData("current-exact-returned-dto")] [InlineData("choice-exact-returned-dto")]
    [InlineData("profiles-reset")] [InlineData("profiles-reset-choice-aba")] [InlineData("profiles-add-aba")]
    public async Task AccountLoadNeverAcknowledgesANestedPublicAuthorityWriteAsItsOwn(string boundary)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateLifecycleSessionAsync(new Authorization(clock), clock, new LifecycleTransport(gateway));
        var oldAccount = session.Account!; var contextVersion = session.ContextVersion;
        var returned = oldAccount with { DisplayName = "Original result", Profiles = oldAccount.Profiles.Select(profile => profile with { Revision = profile.Revision + 1 }).ToArray() };
        var fired = false; var restores = 0; AccountDto? ownedAccount = null; ProfileDto? ownedCurrent = null; ProfileDto? ownedChoice = null; ProfileDto[]? ownedRows = null;
        session.RestoreDraftsAsync = _ => { restores++; return Task.CompletedTask; };
        void Replace()
        {
            if (fired) return; fired = true;
            if (boundary is "account" or "account-aba")
            { session.Account = oldAccount with { DisplayName = "Callback account" }; if (boundary == "account-aba") session.Account = oldAccount; }
            else if (boundary == "current-exact-returned-dto") session.CurrentProfile = session.Profiles[0];
            else if (boundary == "choice-exact-returned-dto") session.ProfileChoice = session.Profiles[0];
            else if (boundary == "profiles-reset") session.CurrentProfile = new() { Id = Guid.NewGuid(), DisplayName = "Callback profile" };
            else if (boundary == "profiles-reset-choice-aba") { session.ProfileChoice = session.Account!.Profiles[1]; session.ProfileChoice = null; }
            else { var account = session.Account!; session.Account = account with { DisplayName = "Temporary callback account" }; session.Account = account; }
            session.NewProfileName = "Newer callback-owned draft";
            ownedAccount = session.Account; ownedCurrent = session.CurrentProfile; ownedChoice = session.ProfileChoice; ownedRows = session.Profiles.ToArray();
        }
        PropertyChangingEventHandler changing = (_, args) =>
        {
            if ((boundary is "account" or "account-aba") && args.PropertyName == nameof(session.Account)
                || boundary == "current-exact-returned-dto" && args.PropertyName == nameof(session.CurrentProfile)
                || boundary == "choice-exact-returned-dto" && args.PropertyName == nameof(session.ProfileChoice) && session.ProfileChoice is null) Replace();
        };
        NotifyCollectionChangedEventHandler roster = (_, args) =>
        { if ((boundary is "profiles-reset" or "profiles-reset-choice-aba") && args.Action == NotifyCollectionChangedAction.Reset || boundary == "profiles-add-aba" && args.Action == NotifyCollectionChangedAction.Add) Replace(); };
        session.PropertyChanging += changing; session.Profiles.CollectionChanged += roster;
        gateway.Route = (_, _) => Task.FromResult(PresentationJson(returned, PlatformJsonContext.Default.AccountDto));
        try { var original = session.RefreshAccountCommand.ExecuteAsync(null); await original; }
        finally { session.PropertyChanging -= changing; session.Profiles.CollectionChanged -= roster; }
        Assert.True(fired); Assert.Same(ownedAccount, session.Account); Assert.Same(ownedCurrent, session.CurrentProfile); Assert.Same(ownedChoice, session.ProfileChoice);
        Assert.Equal(ownedRows!.Length, session.Profiles.Count); for (var i = 0; i < ownedRows.Length; i++) Assert.Same(ownedRows[i], session.Profiles[i]);
        Assert.Equal("Newer callback-owned draft", session.NewProfileName); Assert.False(session.IsContextReady); Assert.True(session.IsChangingContext);
        Assert.Equal(contextVersion, session.ContextVersion); Assert.Equal(0, restores);
        if (boundary == "current-exact-returned-dto") { Assert.Same(session.Profiles[0], session.CurrentProfile); Assert.Null(session.ProfileChoice); }
        if (boundary == "profiles-add-aba") Assert.Single(session.Profiles);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task AccountLoadPendingHttpKeepsOriginalAuthorityInsteadOfResamplingItsReturn(bool accountChange)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateLifecycleSessionAsync(new Authorization(clock), clock, new LifecycleTransport(gateway));
        var oldAccount = session.Account!; var originalRows = session.Profiles.ToArray(); var returned = oldAccount with { DisplayName = "Stale HTTP result" };
        var entered = PresentationSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reply = PresentationJson(returned, PlatformJsonContext.Default.AccountDto); var preserve = 0;
        session.PreserveDraftsAsync = _ => { preserve++; return Task.CompletedTask; }; gateway.Route = (_, _) => { entered.TrySetResult(); return response.Task; };
        var original = session.RefreshAccountCommand.ExecuteAsync(null); Exception? first = null; AccountDto? laterAccount = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            if (accountChange) session.Account = oldAccount with { DisplayName = "Newer actual actor" };
            else { var profile = session.CurrentProfile; session.CurrentProfile = session.Profiles[1]; session.CurrentProfile = profile; }
            laterAccount = session.Account;
        }
        catch (Exception error) { first = error; }
        finally { response.TrySetResult(reply); await SettleReadTasks(first, () => { }, original); }
        Assert.Same(laterAccount, session.Account); Assert.Equal(0, preserve); Assert.Equal(originalRows.Length, session.Profiles.Count);
        for (var i = 0; i < originalRows.Length; i++) Assert.Same(originalRows[i], session.Profiles[i]);
        Assert.True(session.IsContextReady); Assert.False(session.IsChangingContext); // No account transition was entered.
    }

    [Fact]
    public async Task AccountLoadRetainsOriginalPreserveAndRestoreTasksThroughTheirActualReturns()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateLifecycleSessionAsync(new Authorization(clock), clock, new LifecycleTransport(gateway));
        var oldAccount = session.Account!; var oldProfile = session.CurrentProfile;
        var returned = oldAccount with { DisplayName = "Returned", Profiles = oldAccount.Profiles.Select(profile => profile with { Revision = profile.Revision + 1 }).ToArray() };
        var httpEntered = PresentationSignal(); var preserveEntered = PresentationSignal(); var restoreEntered = PresentationSignal();
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously); var preserveRelease = PresentationSignal(); var restoreRelease = PresentationSignal();
        var reply = PresentationJson(returned, PlatformJsonContext.Default.AccountDto); var preserved = 0; var restored = 0; var laterCalls = 0;
        session.PreserveDraftsAsync = _ => { preserved++; Assert.Same(oldAccount, session.Account); Assert.Same(oldProfile, session.CurrentProfile); preserveEntered.TrySetResult(); return preserveRelease.Task; };
        session.RestoreDraftsAsync = _ => { restored++; Assert.False(session.IsContextReady); restoreEntered.TrySetResult(); return restoreRelease.Task; };
        gateway.Route = (_, _) => { httpEntered.TrySetResult(); return response.Task; };
        var original = session.RefreshAccountCommand.ExecuteAsync(null); Exception? first = null;
        try
        {
            await httpEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            session.PreserveDraftsAsync = session.RestoreDraftsAsync = _ => { laterCalls++; return Task.CompletedTask; };
            response.TrySetResult(reply); await preserveEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); Assert.False(original.IsCompleted);
            preserveRelease.TrySetResult(); await restoreEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); Assert.False(original.IsCompleted);
        }
        catch (Exception error) { first = error; }
        finally { response.TrySetResult(reply); preserveRelease.TrySetResult(); restoreRelease.TrySetResult(); await SettleReadTasks(first, () => { }, original); }
        Assert.Equal(1, preserved); Assert.Equal(1, restored); Assert.Equal(0, laterCalls); Assert.Equal("Returned", session.Account!.DisplayName);
        Assert.True(session.IsContextReady); Assert.False(session.IsChangingContext);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task AccountLoadCallbackFailureKeepsReadinessClosedAndAttemptsTheOriginalContextCleanup(bool contextFails)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateLifecycleSessionAsync(new Authorization(clock), clock, new LifecycleTransport(gateway));
        var returned = session.Account! with { DisplayName = "Normally returned account" };
        var first = new InvalidOperationException("Original account publication failed"); var later = new IOException("Original context cleanup failed"); var notices = new List<string>();
        PropertyChangedEventHandler changed = (_, args) => { if (args.PropertyName == nameof(session.Account)) { notices.Add("account-first"); throw first; } };
        EventHandler failed = (_, _) => { notices.Add("context-first"); Assert.False(session.IsContextReady); if (contextFails) throw later; };
        EventHandler final = (_, _) => { notices.Add("context-later"); Assert.False(session.IsContextReady); };
        session.PropertyChanged += changed; session.ContextChanged += failed; session.ContextChanged += final;
        gateway.Route = (_, _) => Task.FromResult(PresentationJson(returned, PlatformJsonContext.Default.AccountDto));
        try { var original = session.RefreshAccountCommand.ExecuteAsync(null); await original; }
        finally { session.PropertyChanged -= changed; session.ContextChanged -= failed; session.ContextChanged -= final; }
        Assert.Equal(new[] { "account-first", "context-first", "context-later" }, notices); Assert.False(session.IsContextReady);
        Assert.Equal(contextFails ? AppText.Get("ui.the.connected.service.is.unavailable.local.work.remains.available.try") : first.Message, session.Message);
        // The public Run policy still handles operation errors. Ordered FIRST is the
        // unchanged actual PresentationCleanup chain, not a new diagnostic/test seam.
    }

    private async Task<CloudSessionViewModel> CreateLifecycleSessionAsync(Authorization authorization, Clock clock, LifecycleTransport transport)
    {
        var session = new CloudSessionViewModel(authorization, Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".json"),
            uri => new HttpClient(transport) { BaseAddress = uri }, clock)
        { Gateway = "https://gateway.example/", Issuer = "https://gateway.example", ClientId = "native", RedirectUri = "http://127.0.0.1:54123/oauth/callback" };
        await session.ConfigureCommand.ExecuteAsync(null); await session.SignInCommand.ExecuteAsync(null);
        Assert.True(session.IsSignedIn); return session;
    }
    private sealed class LifecycleTransport(HttpMessageHandler inner, Exception? failure = null) : HttpMessageHandler
    {
        private readonly HttpMessageInvoker _transport = new(inner);
        public int DisposeCalls { get; private set; }
        public Action? OnDispose { get; set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => _transport.SendAsync(request, ct);
        protected override void Dispose(bool disposing)
        {
            if (disposing) { DisposeCalls++; OnDispose?.Invoke(); _transport.Dispose(); if (failure is not null) throw failure; }
            base.Dispose(disposing);
        }
    }
    private sealed class LifecyclePlayback(ValueTask completion) : IMediaPlayback
    {
        public int DisposeCalls { get; private set; }
        public Action? OnDispose { get; set; }
        public MediaPlaybackAvailability Availability => new(false, "Owned lifetime fixture only");
        public Task OpenAsync(MediaPlaybackRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task PauseAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task CloseAsync(CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() { DisposeCalls++; OnDispose?.Invoke(); return completion; }
    }
    private sealed class LifecycleLocal(Exception? cancellationFailure = null) : ILocalWorkspaceService
    {
        public TaskCompletionSource Started { get; } = PresentationSignal();
        public TaskCompletionSource<IReadOnlyList<LocalProjectDto>> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationTokenRegistration Registration { get; private set; }
        public Action? OnCancel { get; set; }
        public int Requests { get; private set; }
        public int Cancellations { get; private set; }
        public Task<IReadOnlyList<LocalProjectDto>> GetProjectsAsync(CancellationToken ct = default)
        {
            Requests++; Registration = ct.Register(() => { Cancellations++; OnCancel?.Invoke(); if (cancellationFailure is not null) throw cancellationFailure; });
            Started.TrySetResult(); return Release.Task;
        }
        public Task<LocalProjectDto> SaveProjectAsync(Guid? id, string title, string description, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<WorkspaceEntryDto>> GetEntriesAsync(Guid projectId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkspaceEntryDto> SaveEntryAsync(Guid? id, Guid projectId, WorkspaceEntryKind kind, string title, string body, bool isCompleted, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteEntryAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteProjectAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<LocalAttachmentDto>> GetAttachmentsAsync(Guid entryId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<LocalAttachmentDto> AddAttachmentAsync(Guid entryId, string fileName, string contentType, Stream source, CancellationToken ct = default) => throw new NotSupportedException();
        public Task CopyAttachmentAsync(Guid attachmentId, Stream destination, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteAttachmentAsync(Guid attachmentId, CancellationToken ct = default) => throw new NotSupportedException();
    }
    private sealed class LifecycleArchives : IWorkspaceArchiveService
    {
        public int Exports { get; private set; }
        public Task ExportAsync(Stream destination, string password, CancellationToken ct = default) { Exports++; return Task.CompletedTask; }
        public Task<WorkspaceRestorePreview> PreviewRestoreAsync(Stream source, string password, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkspaceRestoreResult> RestoreAsync(WorkspaceRestorePreview preview, bool restorePreferences, CancellationToken ct = default) => throw new NotSupportedException();
    }
    private sealed class LifecycleArchiveFiles : IWorkspaceArchiveFiles
    {
        public Task<WorkspaceArchiveExportResult> SaveExportAsync(Stream encryptedArchive, CancellationToken ct = default) => Task.FromResult(new WorkspaceArchiveExportResult(false));
        public Task<Stream?> ChooseRestoreAsync(CancellationToken ct = default) => Task.FromResult<Stream?>(null);
    }
}
