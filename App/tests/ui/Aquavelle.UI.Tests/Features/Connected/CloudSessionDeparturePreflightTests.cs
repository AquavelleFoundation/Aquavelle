// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Reflection;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Domain.Enums;
using Aquavelle.Platform.Contracts.Media;
using Aquavelle.Presentation.Preferences;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Shell;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;

namespace Aquavelle.UI.Tests.Features.Connected;

/// <summary>Real managed departure decisions and original tasks, not native termination or update authority.</summary>
public sealed partial class CloudSessionTests
{
    [AvaloniaFact] public async Task DirtyLocalProfileBlocksRealRootBeforeShutdownReservationAndKeepsSaveDiscardAdmissionOpen()
    {
        var clock = new Clock(); var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        using var main = await DepartureMainAsync(session, new DeparturePreferences());
        using var desktop = new ClassicDesktopStyleApplicationLifetime { MainWindow = new Window() };
        var app = DepartureRoot(main, desktop); var profile = main.Profile;
        profile.DisplayName = "Unfinished local name";
        InvokeDeparture(app, desktop);
        Assert.Null(DepartureField(app, "_shutdown")); Assert.True(desktop.MainWindow!.IsEnabled);
        Assert.Equal("profile", main.SelectedModule!.Id); Assert.Equal("Unfinished local name", profile.DisplayName);
        Assert.True(profile.SaveCommand.CanExecute(null)); Assert.True(profile.DiscardCommand.CanExecute(null));
        profile.DiscardCommand.Execute(null); Assert.True(main.TryResolveDeparture());
        profile.DisplayName = "Explicitly saved local name"; await profile.SaveCommand.ExecuteAsync(null);
        Assert.False(profile.IsDirty); Assert.True(main.Navigate("home")); Assert.True(main.TryResolveDeparture());
        Assert.Null(DepartureField(app, "_shutdown")); // No passing decision itself invokes exit or seals owners.
    }

    [AvaloniaFact] public async Task BorrowedNavigationFailureFailsClosedAtRealRootAndRetainsOriginalFailure()
    {
        var clock = new Clock(); var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        using var main = await DepartureMainAsync(session, new DeparturePreferences());
        using var desktop = new ClassicDesktopStyleApplicationLifetime { MainWindow = new Window() };
        var app = DepartureRoot(main, desktop); var failure = new InvalidOperationException("Departure navigation observer failed");
        main.Profile.DisplayName = "Keep this unresolved name";
        PropertyChangedEventHandler observer = (_, change) =>
        { if (change.PropertyName == nameof(MainViewModel.CurrentModule)) throw failure; };
        main.PropertyChanged += observer;
        try { InvokeDeparture(app, desktop); }
        finally { main.PropertyChanged -= observer; }
        Assert.Same(failure, DepartureField(app, "_departureFailure")); Assert.Null(DepartureField(app, "_shutdown"));
        Assert.True(desktop.MainWindow!.IsEnabled); Assert.True(main.Profile.DiscardCommand.CanExecute(null));
        Assert.True(main.Navigate("home")); Assert.Equal("Keep this unresolved name", main.Profile.DisplayName);
        main.Profile.DiscardCommand.Execute(null); Assert.True(main.TryResolveDeparture());
    }

    [AvaloniaFact] public async Task ManagedEditorsRequireExplicitResolutionWithoutConfigurePublishExportOrRestore()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        var session = await CreateAsync(auth, clock, http); var archives = new DepartureArchives();
        using var main = await DepartureMainAsync(session, new DeparturePreferences(), archives, archives);
        var workspace = main.Workspace!; var client = session.Client; var account = session.Account; var accountRequests = http.AccountRequests;
        session.Gateway = "https://unfinished.example/";
        Assert.False(main.TryResolveDeparture()); Assert.Equal("profile", main.SelectedModule!.Id);
        session.DiscardConnectionCommand.Execute(null); Assert.Same(client, session.Client); Assert.Same(account, session.Account);
        Assert.False(auth.SignedOut); Assert.False(session.HasConnectionDraft);
        FillCreation(session); Assert.False(main.TryResolveDeparture()); session.DiscardProfileCreationCommand.Execute(null);
        AssertCreationDefaults(session); Assert.Null(session.ProfileCreationRequest);
        workspace.Language.ContentLanguage = "hi";
        Assert.False(main.TryResolveDeparture()); Assert.Equal("language", main.SelectedModule!.Id);
        workspace.Language.DiscardCommand.Execute(null); Assert.False(workspace.Language.IsDirty);
        workspace.Recovery.Password = "Sensitive unfinished input is never persisted by preflight";
        Assert.False(main.TryResolveDeparture()); Assert.Equal("recovery", main.SelectedModule!.Id);
        Assert.Equal(0, archives.Exports); Assert.Equal(0, archives.Previews); Assert.Equal(0, archives.Restores);
        workspace.Recovery.CancelRestoreCommand.Execute(null); Assert.Equal("", workspace.Recovery.Password);
        workspace.Recovery.Password = "Synthetic preview password"; await workspace.Recovery.PreviewCommand.ExecuteAsync(null);
        Assert.True(workspace.Recovery.HasPreview); Assert.Equal("", workspace.Recovery.Password);
        Assert.False(main.TryResolveDeparture()); workspace.Recovery.CancelRestoreCommand.Execute(null);
        Assert.False(workspace.Recovery.HasPreview); Assert.Equal(0, archives.Restores);
        Assert.True(main.TryResolveDeparture()); Assert.Equal(accountRequests, http.AccountRequests);
        Assert.Same(account, session.Account); Assert.Same(client, session.Client);
    }

    [Fact] public async Task SuccessfulNormalizedConfigurationIsCleanButLaterEditAndFailedDiskCommitRemainUnresolved()
    {
        var clock = new Clock(); var auth = new Authorization(clock);
        using var session = await CreateAsync(auth, clock, new Gateway());
        Assert.False(session.HasConnectionDraft); Assert.Equal("https://gateway.example", session.Issuer);
        session.Gateway = "  https://gateway.example  "; session.Issuer = " https://gateway.example ";
        var originalGateway = session.Gateway; var originalIssuer = session.Issuer;
        await session.ConfigureCommand.ExecuteAsync(null);
        Assert.False(session.HasConnectionDraft); Assert.Equal("https://gateway.example/", session.ConfiguredGateway);
        session.ClientId = "Later edit"; Assert.True(session.HasConnectionDraft);
        session.DiscardConnectionCommand.Execute(null); Assert.Equal(originalGateway, session.Gateway); Assert.Equal(originalIssuer, session.Issuer);
        Assert.False(session.HasConnectionDraft);
        var blocked = Path.Combine(_directory, "directory-instead-of-settings.json"); Directory.CreateDirectory(blocked);
        using var failed = new CloudSessionViewModel(new Authorization(clock), blocked, uri => new HttpClient(new Gateway()) { BaseAddress = uri }, clock)
        { Gateway = "https://gateway.example/", Issuer = "https://gateway.example", ClientId = "native", RedirectUri = "http://127.0.0.1:54123/oauth/callback" };
        await failed.ConfigureCommand.ExecuteAsync(null);
        Assert.True(failed.HasConnectionDraft); Assert.True(Directory.Exists(blocked)); Assert.True(failed.IsConfigured);
        failed.DiscardConnectionCommand.Execute(null); Assert.False(failed.HasConnectionDraft);
        Assert.Equal("", failed.Gateway); Assert.Equal("https://gateway.example/", failed.ConfiguredGateway);
    }

    [AvaloniaFact] public async Task LaterConnectionEditDuringPreservationIsNotMarkedSavedByTheOriginalCommit()
    {
        var clock = new Clock(); using var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        var entered = PresentationSignal(); var release = PresentationSignal();
        session.PreserveDraftsAsync = _ => { entered.TrySetResult(); return release.Task; };
        session.ClientId = "original committed client"; var pending = session.ConfigureCommand.ExecuteAsync(null);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            session.ClientId = "later unsaved client"; release.TrySetResult(); await pending;
            Assert.True(session.HasConnectionDraft); Assert.Equal("later unsaved client", session.ClientId);
            Assert.False(session.LastConnectionMode!.Complete); Assert.False(session.LastConnectionMode.BlockCommitted);
            Assert.False(session.ConnectionSubmissions.Last().ReturnObserved); // The original source attempt retired before preparation/file commit.
            session.DiscardConnectionCommand.Execute(null); Assert.Equal("native", session.ClientId);
            Assert.False(session.HasConnectionDraft);
        }
        finally { release.TrySetResult(); await pending; }
    }

    [AvaloniaFact] public async Task LateLanguageEditRemainsDirtyAfterOriginalSaveAndDiscardUsesActualSavedPreferences()
    {
        var clock = new Clock(); var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        using var main = await DepartureMainAsync(session, new DeparturePreferences()); var language = main.Workspace!.Language;
        language.ContentLanguage = "hi";
        EventHandler edit = (_, _) => language.ContentLanguage = "ta";
        language.Locale.Changed += edit;
        try { await language.SaveCommand.ExecuteAsync(null); }
        finally { language.Locale.Changed -= edit; }
        Assert.Equal("hi", language.Locale.Preferences.ContentLanguage); Assert.Equal("ta", language.ContentLanguage);
        Assert.True(language.IsDirty); Assert.False(main.TryResolveDeparture());
        language.DiscardCommand.Execute(null); Assert.Equal("hi", language.ContentLanguage);
        Assert.False(language.IsDirty); Assert.True(main.TryResolveDeparture());
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedAppearancePersistenceNeedsExactCurrentSessionOnlyResolutionAndLaterEditInvalidatesIt(bool readRefused)
    {
        var failure = new IOException(readRefused ? "Original appearance file cannot be read" : "Original appearance write failed");
        var preferences = new DeparturePreferences
        { ReadFailure = readRefused ? failure : null, Write = _ => Task.FromException(failure) };
        var clock = new Clock(); var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        using var main = await DepartureMainAsync(session, preferences);
        main.Appearance.Appearance = AppearanceMode.Dark; await AppearanceSaveAsync(main.Appearance);
        Assert.Same(failure, main.Appearance.PersistenceFailure); Assert.True(main.Appearance.HasUnresolvedPreferences);
        Assert.False(main.TryResolveDeparture()); Assert.Equal("appearance", main.SelectedModule!.Id);
        main.Appearance.AcceptSessionOnlyCommand.Execute(null);
        Assert.False(main.Appearance.HasUnresolvedPreferences); Assert.True(main.TryResolveDeparture());
        Assert.Equal(readRefused ? 0 : 1, preferences.SaveRequests);
        main.Appearance.ReduceMotion = true; await AppearanceSaveAsync(main.Appearance);
        Assert.True(main.Appearance.HasUnresolvedPreferences); Assert.False(main.TryResolveDeparture());
        main.Appearance.AcceptSessionOnlyCommand.Execute(null); Assert.True(main.TryResolveDeparture());
        Assert.Same(failure, main.Appearance.PersistenceFailure); Assert.Null(main.Appearance.OperationFailure);
    }

    [AvaloniaFact] public async Task PendingAppearanceWriteCannotBeAcknowledgedAndCoalescesTheActualLatestSelectionBeforeDeparture()
    {
        var entered = PresentationSignal(); var release = PresentationSignal(); var saved = new List<PresentationPreferences>();
        var preferences = new DeparturePreferences { Write = value => { saved.Add(value); entered.TrySetResult(); return release.Task; } };
        var clock = new Clock(); var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        using var main = await DepartureMainAsync(session, preferences); main.Appearance.Appearance = AppearanceMode.Dark;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            main.Appearance.AcceptSessionOnlyCommand.Execute(null); Assert.True(main.Appearance.HasUnresolvedPreferences);
            Assert.False(main.TryResolveDeparture()); main.Appearance.ShowCompanion = false;
            release.TrySetResult(); await AppearanceSaveAsync(main.Appearance);
            Assert.Equal(2, saved.Count); Assert.True(saved[0].ShowCompanion); Assert.False(saved[1].ShowCompanion);
            Assert.Equal(AppearanceMode.Dark, saved[1].Appearance); Assert.False(main.Appearance.HasUnresolvedPreferences);
            Assert.True(main.TryResolveDeparture()); Assert.Null(main.Appearance.PersistenceFailure);
        }
        finally { release.TrySetResult(); await AppearanceSaveAsync(main.Appearance); }
    }

    [AvaloniaFact] public async Task OriginalBusySignInHasExplicitCancellationWithoutSealingDepartureOwnersOrEndingTheTaskEarly()
    {
        var clock = new Clock(); var auth = new DepartureAuthorization(); var session = new CloudSessionViewModel(auth,
            Path.Combine(_directory, "pending-sign-in.json"), uri => new HttpClient(new Gateway()) { BaseAddress = uri }, clock)
        { Gateway = "https://gateway.example/", Issuer = "https://gateway.example", ClientId = "native", RedirectUri = "http://127.0.0.1:54123/oauth/callback" };
        await session.ConfigureCommand.ExecuteAsync(null);
        using var main = await DepartureMainAsync(session, new DeparturePreferences()); var pending = session.SignInCommand.ExecuteAsync(null);
        try
        {
            await auth.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.False(main.TryResolveDeparture()); Assert.Equal("profile", main.SelectedModule!.Id);
            session.CancelPendingCommand.Execute(null); Assert.True(auth.OriginalToken.IsCancellationRequested);
            Assert.True(session.IsBusy); Assert.False(pending.IsCompleted); Assert.False(auth.Returned.Task.IsCompleted);
            auth.Returned.TrySetResult(new("synthetic", "synthetic-refresh", clock.GetUtcNow().AddHours(1))); await pending;
            Assert.False(session.IsBusy); Assert.False(session.IsSignedIn); Assert.Equal(1, auth.Requests);
            Assert.True(main.TryResolveDeparture()); Assert.True(main.Navigate("home"));
        }
        finally { auth.Returned.TrySetCanceled(); await pending; }
    }

    [AvaloniaFact] public async Task FatalAssignedButUninitializedMainUsesOriginalOnceOnlyProviderCleanupWithoutDepartureTrap()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var appType = typeof(Aquavelle.UI.App); var held = PresentationSignal(); var entered = PresentationSignal();
        var failure = new InvalidOperationException("Original provider cleanup failed after partial composition");
        var playback = new LifecyclePlayback(new ValueTask(held.Task)) { OnDispose = () => entered.TrySetResult() };
        var profile = new ShellLifetimeProfile(new ShellLifetimeProfileServices(), new ShellLifetimeAccessibility());
        var main = new MainViewModel(profile, new AppearanceViewModel(new ShellLifetimePreferences(), new ShellLifetimeEnvironment()));
        Assert.True(main.Appearance.IsLoading); // InitializeAsync was never called after Main was assigned.
        var services = new ServiceCollection(); services.AddSingleton<IMediaPlayback>(_ => playback); services.AddSingleton(_ => main);
        var provider = services.BuildServiceProvider(); _ = provider.GetRequiredService<IMediaPlayback>(); _ = provider.GetRequiredService<MainViewModel>();
        using var desktop = new ClassicDesktopStyleApplicationLifetime(); var app = DepartureRoot(main, desktop);
        appType.GetField("_services", hidden)!.SetValue(app, provider);
        appType.GetField("_compositionFailed", hidden)!.SetValue(app, true); // Exact fatal catch state, not ordinary user departure.
        Task? shutdown = null;
        try
        {
            InvokeDeparture(app, desktop); shutdown = Assert.IsAssignableFrom<Task>(DepartureField(app, "_shutdown"));
            Assert.False(shutdown.IsCompleted); Dispatcher.UIThread.RunJobs();
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var originalDisposal = Assert.IsAssignableFrom<Task>(DepartureField(app, "_providerDisposal"));
            Assert.False(originalDisposal.IsCompleted); Assert.Equal(1, playback.DisposeCalls);
            InvokeDeparture(app, desktop); Assert.Same(shutdown, DepartureField(app, "_shutdown"));
            Assert.Same(originalDisposal, DepartureField(app, "_providerDisposal")); Assert.Equal(1, playback.DisposeCalls);
            held.TrySetException(failure);
            Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => shutdown.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)));
            Assert.Same(failure, DepartureField(app, "_shutdownFailure")); Assert.False(Assert.IsType<bool>(DepartureField(app, "_exitAllowed")));
        }
        finally
        {
            held.TrySetException(failure); Dispatcher.UIThread.RunJobs();
            if (shutdown is not null) { try { await shutdown.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); } catch (InvalidOperationException error) when (ReferenceEquals(error, failure)) { } }
            else { try { await provider.DisposeAsync(); } catch (InvalidOperationException error) when (ReferenceEquals(error, failure)) { } }
        }
    }

    [AvaloniaFact] public async Task LoadedLowercaseRegionalIdentifiersAreCleanAndDiscardKeepsExactSavedFields()
    {
        var path = Path.Combine(_directory, "lowercase-loaded-language.json"); Directory.CreateDirectory(_directory);
        const string original = "{\"version\":1,\"uiLanguage\":\"en\",\"contentLanguage\":\"en\",\"formattingCulture\":\"en-IN\",\"countryCode\":\"in\",\"currency\":\"inr\",\"timeZone\":\"UTC\",\"unitSystem\":\"metric\"}";
        await File.WriteAllTextAsync(path, original, TestContext.Current.CancellationToken);
        var locale = new AppLocaleService(path); await locale.InitializeAsync(TestContext.Current.CancellationToken);
        var language = new LanguageViewModel(locale, new NoFiles());
        Assert.Equal("in", language.CountryCode); Assert.Equal("inr", language.Currency); Assert.False(language.IsDirty);
        language.CountryCode = "IN"; language.Currency = "INR"; Assert.False(language.IsDirty);
        language.ContentLanguage = "hi"; Assert.True(language.IsDirty); language.DiscardCommand.Execute(null);
        Assert.Equal("in", language.CountryCode); Assert.Equal("inr", language.Currency); Assert.False(language.IsDirty);
        Assert.Equal(original, await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
    }

    [Fact] public async Task LoadedConfigurationCallbackEditIsNotMislabeledSavedAndDiscardUsesOriginalFileTuple()
    {
        var path = Path.Combine(_directory, "loaded-gateway.json"); Directory.CreateDirectory(_directory);
        const string original = "{\"version\":1,\"gateway\":\"https://gateway.example/\",\"issuer\":\"https://gateway.example/\",\"clientId\":\"original-native\",\"redirectUri\":\"http://127.0.0.1:54123/oauth/callback\"}";
        await File.WriteAllTextAsync(path, original, TestContext.Current.CancellationToken);
        var clock = new Clock(); using var session = new CloudSessionViewModel(new Authorization(clock), path,
            uri => new HttpClient(new Gateway()) { BaseAddress = uri }, clock);
        PropertyChangedEventHandler edit = (_, change) =>
        {
            if (change.PropertyName != nameof(CloudSessionViewModel.IsConfigured)) return;
            session.Gateway = "https://later-editor.example/"; session.ClientId = "later unsaved client";
        };
        session.PropertyChanged += edit;
        try { await session.InitializeAsync(TestContext.Current.CancellationToken); }
        finally { session.PropertyChanged -= edit; }
        Assert.True(session.IsConfigured); Assert.True(session.HasConnectionDraft);
        Assert.Equal("https://later-editor.example/", session.Gateway); Assert.Equal("later unsaved client", session.ClientId);
        var actualClient = session.Client; session.DiscardConnectionCommand.Execute(null);
        Assert.Same(actualClient, session.Client); Assert.False(session.HasConnectionDraft);
        Assert.Equal("https://gateway.example/", session.Gateway); Assert.Equal("https://gateway.example/", session.Issuer);
        Assert.Equal("original-native", session.ClientId); Assert.Equal("http://127.0.0.1:54123/oauth/callback", session.RedirectUri);
        Assert.Equal(original, await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LocalProjectDraftBlocksRealRootAndKeepsOriginalFieldsAndExplicitDiscardUsable(bool description)
    {
        var clock = new Clock(); var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        using var main = await DepartureMainAsync(session, new DeparturePreferences());
        using var desktop = new ClassicDesktopStyleApplicationLifetime { MainWindow = new Window() };
        var app = DepartureRoot(main, desktop); var local = main.Workspace!.Local;
        if (description) local.ProjectDescription = "Unfinished local project details";
        else local.ProjectTitle = "Unfinished local project title";
        var original = (local.ProjectTitle, local.ProjectDescription);
        InvokeDeparture(app, desktop);
        Assert.Null(DepartureField(app, "_shutdown")); Assert.True(desktop.MainWindow!.IsEnabled);
        Assert.Equal("workspace", main.SelectedModule!.Id); Assert.True(local.HasProjectDraft);
        Assert.Equal(original, (local.ProjectTitle, local.ProjectDescription));
        Assert.Equal(AppText.Get("ui.save.or.discard.your.current.draft.first"), local.Message);
        Assert.True(local.SaveProjectCommand.CanExecute(null)); Assert.True(local.DiscardProjectCommand.CanExecute(null));
        local.DiscardProjectCommand.Execute(null); Assert.False(local.HasProjectDraft);
        Assert.True(main.Navigate("home")); Assert.True(main.TryResolveDeparture());
        Assert.Null(DepartureField(app, "_shutdown"));
        local.EntryTitle = "A later local entry still needs explicit resolution";
        InvokeDeparture(app, desktop); Assert.Null(DepartureField(app, "_shutdown"));
        Assert.True(local.HasEntryDraft); local.DiscardEntryCommand.Execute(null);
        await AcceptLocalDepartureAtRealRootAsync(app, main, desktop);
    }

    [AvaloniaTheory]
    [InlineData("note-title")]
    [InlineData("note-body")]
    [InlineData("task-title")]
    [InlineData("task-body")]
    [InlineData("task-completion")]
    [InlineData("kind")]
    public async Task LocalNoteAndTaskFieldsBlockRealRootAndDiscardRestoresTheirOriginalEditor(string field)
    {
        var clock = new Clock(); var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        var service = field.StartsWith("task-", StringComparison.Ordinal) ? new DepartureLocal() : null;
        using var main = await DepartureMainAsync(session, new DeparturePreferences(), local: service);
        using var desktop = new ClassicDesktopStyleApplicationLifetime { MainWindow = new Window() };
        var app = DepartureRoot(main, desktop); var local = main.Workspace!.Local;
        if (service is not null)
        {
            local.ProjectChoice = service.Project; await local.OpenProjectCommand.ExecuteAsync(null);
            local.EntryChoice = service.Entry; await local.EditEntryCommand.ExecuteAsync(null);
            Assert.Equal(WorkspaceEntryKind.Task, local.EntryKind);
        }
        var baseline = (local.EntryTitle, local.EntryBody, local.EntryKind, local.IsCompleted);
        Assert.False(local.HasProjectDraft); Assert.False(local.HasEntryDraft);
        switch (field)
        {
            case "note-title": case "task-title": local.EntryTitle = "Unfinished local title"; break;
            case "note-body": case "task-body": local.EntryBody = "Unfinished local body"; break;
            case "task-completion": local.IsCompleted = true; break;
            case "kind": local.EntryKind = WorkspaceEntryKind.Plan; break;
        }
        var original = (local.EntryTitle, local.EntryBody, local.EntryKind, local.IsCompleted);
        Assert.False(local.HasProjectDraft); Assert.True(local.HasEntryDraft);
        InvokeDeparture(app, desktop);
        Assert.Null(DepartureField(app, "_shutdown")); Assert.True(desktop.MainWindow!.IsEnabled);
        Assert.Equal("workspace", main.SelectedModule!.Id);
        Assert.Equal(original, (local.EntryTitle, local.EntryBody, local.EntryKind, local.IsCompleted));
        Assert.True(local.SaveEntryCommand.CanExecute(null)); Assert.True(local.DiscardEntryCommand.CanExecute(null));
        local.DiscardEntryCommand.Execute(null);
        Assert.Equal(baseline, (local.EntryTitle, local.EntryBody, local.EntryKind, local.IsCompleted));
        Assert.False(local.HasEntryDraft); Assert.True(main.TryResolveDeparture());
        Assert.True(main.Navigate("home")); Assert.Null(DepartureField(app, "_shutdown"));
        local.ProjectDescription = "A later local project still needs explicit resolution";
        InvokeDeparture(app, desktop); Assert.Null(DepartureField(app, "_shutdown"));
        Assert.True(local.HasProjectDraft); local.DiscardProjectCommand.Execute(null);
        await AcceptLocalDepartureAtRealRootAsync(app, main, desktop);
    }

    [AvaloniaTheory]
    [InlineData("refresh")]
    [InlineData("project-save")]
    [InlineData("entry-save")]
    [InlineData("delete-entry")]
    [InlineData("attachment-picker")]
    public async Task PendingLocalWorkBlocksRealRootWithoutCancellingOrReplayingItsOriginalTask(string operation)
    {
        var clock = new Clock(); var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        var service = new DepartureLocal(); var files = new DepartureLocalFiles(service);
        using var main = await DepartureMainAsync(session, new DeparturePreferences(), local: service, attachments: files);
        using var desktop = new ClassicDesktopStyleApplicationLifetime { MainWindow = new Window() };
        var app = DepartureRoot(main, desktop); var local = main.Workspace!.Local;
        local.ProjectChoice = service.Project; await local.OpenProjectCommand.ExecuteAsync(null);
        if (operation is "entry-save" or "attachment-picker")
        { local.EntryChoice = service.Entry; await local.EditEntryCommand.ExecuteAsync(null); }
        if (operation == "project-save") local.ProjectDescription = "Explicit pending project save";
        if (operation == "entry-save") local.EntryBody = "Explicit pending entry save";
        if (operation == "delete-entry")
        { local.EntryChoice = service.Entry; local.RequestDeleteEntryCommand.Execute(null); }
        service.BlockedOperation = operation;
        var pending = operation switch
        {
            "project-save" => local.SaveProjectCommand.ExecuteAsync(null),
            "entry-save" => local.SaveEntryCommand.ExecuteAsync(null),
            "delete-entry" => local.ConfirmDeleteEntryCommand.ExecuteAsync(null),
            "attachment-picker" => local.AttachCommand.ExecuteAsync(null),
            _ => local.RefreshCommand.ExecuteAsync(null)
        };
        try
        {
            await service.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var original = (local.ProjectTitle, local.ProjectDescription, local.EntryTitle, local.EntryBody);
            Assert.True(local.IsBusy);
            InvokeDeparture(app, desktop);
            Assert.Null(DepartureField(app, "_shutdown")); Assert.True(desktop.MainWindow!.IsEnabled);
            Assert.Equal("workspace", main.SelectedModule!.Id);
            Assert.Equal(AppText.Get("ui.departure.wait.workspace"), local.Message);
            Assert.Equal(original, (local.ProjectTitle, local.ProjectDescription, local.EntryTitle, local.EntryBody));
            Assert.False(service.OriginalToken.IsCancellationRequested); Assert.False(pending.IsCompleted);
            Assert.Equal(1, service.BlockedRequests); Assert.False(service.Returned.Task.IsCompleted);
            service.Returned.TrySetResult(); await pending.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.False(local.IsBusy); Assert.False(local.HasProjectDraft); Assert.False(local.HasEntryDraft);
            Assert.Equal(1, service.BlockedRequests); Assert.True(main.TryResolveDeparture());
            local.ProjectDescription = "Interactive admission remains open";
            InvokeDeparture(app, desktop); Assert.Null(DepartureField(app, "_shutdown"));
            Assert.True(local.HasProjectDraft);
            local.DiscardProjectCommand.Execute(null); Assert.False(local.HasProjectDraft);
            Assert.Null(DepartureField(app, "_shutdown")); Assert.True(main.Navigate("home"));
            await AcceptLocalDepartureAtRealRootAsync(app, main, desktop);
        }
        finally
        { service.Returned.TrySetResult(); await pending.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedLocalSaveKeepsTheDraftUntilAnExplicitSuccessfulSaveResolvesDeparture(bool entry)
    {
        var clock = new Clock(); var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        var failure = new IOException("Original local save failed"); var service = new DepartureLocal { SaveFailure = failure };
        using var main = await DepartureMainAsync(session, new DeparturePreferences(), local: service);
        using var desktop = new ClassicDesktopStyleApplicationLifetime { MainWindow = new Window() };
        var app = DepartureRoot(main, desktop); var local = main.Workspace!.Local;
        local.ProjectChoice = service.Project; await local.OpenProjectCommand.ExecuteAsync(null);
        if (entry)
        { local.EntryChoice = service.Entry; await local.EditEntryCommand.ExecuteAsync(null); local.EntryBody = "Keep this unsaved entry"; }
        else local.ProjectDescription = "Keep this unsaved project";
        var original = entry ? local.EntryBody : local.ProjectDescription;
        InvokeDeparture(app, desktop); Assert.Null(DepartureField(app, "_shutdown"));
        await (entry ? local.SaveEntryCommand.ExecuteAsync(null) : local.SaveProjectCommand.ExecuteAsync(null));
        Assert.Equal(1, service.SaveRequests); Assert.True(entry ? local.HasEntryDraft : local.HasProjectDraft);
        Assert.Equal(original, entry ? local.EntryBody : local.ProjectDescription);
        Assert.Equal(AppText.Get("ui.local.save.outcome.unknown"), local.Message);
        InvokeDeparture(app, desktop); Assert.Null(DepartureField(app, "_shutdown"));
        Assert.True(desktop.MainWindow!.IsEnabled); Assert.Equal("workspace", main.SelectedModule!.Id);
        service.SaveFailure = null;
        await (entry ? local.SaveEntryCommand.ExecuteAsync(null) : local.SaveProjectCommand.ExecuteAsync(null));
        Assert.Equal(2, service.SaveRequests); Assert.False(local.HasProjectDraft); Assert.False(local.HasEntryDraft);
        Assert.True(main.TryResolveDeparture()); Assert.Null(DepartureField(app, "_shutdown"));
        Assert.Equal(original, entry ? service.Entry.Body : service.Project.Description);
        await AcceptLocalDepartureAtRealRootAsync(app, main, desktop);
    }

    [AvaloniaFact] public async Task LocalWorkspaceDepartureObserverFailureRetainsOriginalDraftAndOpenAdmission()
    {
        var clock = new Clock(); var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        using var main = await DepartureMainAsync(session, new DeparturePreferences());
        using var desktop = new ClassicDesktopStyleApplicationLifetime { MainWindow = new Window() };
        var app = DepartureRoot(main, desktop); var local = main.Workspace!.Local;
        local.ProjectTitle = "Keep this local project after observer failure";
        var failure = new InvalidOperationException("Original workspace navigation observer failed");
        PropertyChangedEventHandler observer = (_, change) =>
        { if (change.PropertyName == nameof(MainViewModel.CurrentModule)) throw failure; };
        main.PropertyChanged += observer;
        try { InvokeDeparture(app, desktop); }
        finally { main.PropertyChanged -= observer; }
        Assert.Same(failure, DepartureField(app, "_departureFailure")); Assert.Null(DepartureField(app, "_shutdown"));
        Assert.True(desktop.MainWindow!.IsEnabled); Assert.Equal("Keep this local project after observer failure", local.ProjectTitle);
        Assert.True(local.HasProjectDraft); Assert.True(local.SaveProjectCommand.CanExecute(null));
        local.DiscardProjectCommand.Execute(null); Assert.False(local.HasProjectDraft);
        Assert.True(main.Navigate("home")); Assert.True(main.TryResolveDeparture());
        await AcceptLocalDepartureAtRealRootAsync(app, main, desktop);
    }

    // Admission and original managed cleanup only: the deliberate disposal fault prevents native exit.
    private static async Task AcceptLocalDepartureAtRealRootAsync(Aquavelle.UI.App app, MainViewModel main,
        ClassicDesktopStyleApplicationLifetime desktop)
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var held = PresentationSignal(); var entered = PresentationSignal();
        var failure = new InvalidOperationException("Original provider disposal fault after accepted local departure");
        var playback = new LifecyclePlayback(new ValueTask(held.Task)) { OnDispose = () => entered.TrySetResult() };
        var services = new ServiceCollection(); services.AddSingleton<IMediaPlayback>(_ => playback); services.AddSingleton(_ => main);
        var provider = services.BuildServiceProvider(); _ = provider.GetRequiredService<IMediaPlayback>(); _ = provider.GetRequiredService<MainViewModel>();
        typeof(Aquavelle.UI.App).GetField("_services", hidden)!.SetValue(app, provider);
        Task? shutdown = null;
        try
        {
            Assert.True(main.TryResolveDeparture()); InvokeDeparture(app, desktop);
            shutdown = Assert.IsAssignableFrom<Task>(DepartureField(app, "_shutdown"));
            Assert.False(shutdown.IsCompleted); Assert.False(desktop.MainWindow!.IsEnabled);
            Assert.True(Assert.IsType<bool>(typeof(MainViewModel).GetField("_stopping", hidden)!.GetValue(main)));
            Assert.True(Assert.IsType<bool>(main.Workspace!.Local.GetType().GetField("_stopping", hidden)!.GetValue(main.Workspace.Local)));
            Assert.False(main.Navigate("home"));
            Dispatcher.UIThread.RunJobs();
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var originalDisposal = Assert.IsAssignableFrom<Task>(DepartureField(app, "_providerDisposal"));
            Assert.False(originalDisposal.IsCompleted); Assert.Equal(1, playback.DisposeCalls);
            InvokeDeparture(app, desktop); Assert.Same(shutdown, DepartureField(app, "_shutdown"));
            Assert.Same(originalDisposal, DepartureField(app, "_providerDisposal")); Assert.Equal(1, playback.DisposeCalls);
            held.TrySetException(failure);
            Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => shutdown.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)));
            Assert.True(originalDisposal.IsFaulted); Assert.Same(failure, DepartureField(app, "_shutdownFailure"));
            Assert.False(Assert.IsType<bool>(DepartureField(app, "_exitAllowed")));
        }
        finally
        {
            held.TrySetException(failure); Dispatcher.UIThread.RunJobs();
            if (shutdown is not null)
            { try { await shutdown.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); } catch (InvalidOperationException error) when (ReferenceEquals(error, failure)) { } }
            else
            { try { await provider.DisposeAsync(); } catch (InvalidOperationException error) when (ReferenceEquals(error, failure)) { } }
        }
    }

    private async Task<MainViewModel> DepartureMainAsync(CloudSessionViewModel session, IPresentationPreferenceStore preferences,
        IWorkspaceArchiveService? archives = null, IWorkspaceArchiveFiles? archiveFiles = null,
        ILocalWorkspaceService? local = null, ILocalAttachmentFiles? attachments = null, IMediaPlayback? playback = null)
    {
        var profile = new ShellLifetimeProfile(new ShellLifetimeProfileServices(), new ShellLifetimeAccessibility());
        await profile.InitializeCommand.ExecuteAsync(null);
        var appearance = new AppearanceViewModel(preferences, new ShellLifetimeEnvironment()); await appearance.InitializeAsync();
        var workspace = new PlatformWorkspace(new AppLocaleService(Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".language.json")),
            session, local ?? new LifecycleLocal(), archives ?? new LifecycleArchives(), archiveFiles ?? new LifecycleArchiveFiles(), attachments ?? new NoFiles(), playback ?? new NoPlayback(),
            new ConnectedDraftStore(new SecureStorage(), Path.Combine(_directory, Guid.NewGuid().ToString("N") + "-drafts")));
        return new MainViewModel(profile, appearance, workspace);
    }
    private static Aquavelle.UI.App DepartureRoot(MainViewModel main, ClassicDesktopStyleApplicationLifetime desktop)
    {
        var app = new Aquavelle.UI.App { ApplicationLifetime = desktop };
        typeof(Aquavelle.UI.App).GetField("_main", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(app, main); return app;
    }
    private static object? DepartureField(Aquavelle.UI.App app, string name)
        => typeof(Aquavelle.UI.App).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(app);
    private static void InvokeDeparture(Aquavelle.UI.App app, ClassicDesktopStyleApplicationLifetime desktop)
        => typeof(Aquavelle.UI.App).GetMethod("RequestShutdown", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(app, [desktop]);
    private static async Task AppearanceSaveAsync(AppearanceViewModel appearance)
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        await Assert.IsAssignableFrom<Task>(typeof(AppearanceViewModel).GetField("_saveTask", hidden)!.GetValue(appearance));
        await Assert.IsAssignableFrom<Task>(typeof(AppearanceViewModel).GetField("_saveObserver", hidden)!.GetValue(appearance));
    }
    private sealed class DeparturePreferences : IPresentationPreferenceStore
    {
        public Exception? ReadFailure { get; init; }
        public Func<PresentationPreferences, Task> Write { get; init; } = _ => Task.CompletedTask;
        public int SaveRequests { get; private set; }
        public Task<PresentationPreferences> LoadAsync(CancellationToken ct = default) => ReadFailure is { } failure
            ? Task.FromException<PresentationPreferences>(failure) : Task.FromResult(new PresentationPreferences());
        public Task SaveAsync(PresentationPreferences value, CancellationToken ct = default) { SaveRequests++; return Write(value); }
    }
    private sealed class DepartureArchives : IWorkspaceArchiveService, IWorkspaceArchiveFiles
    {
        public int Exports { get; private set; } public int Previews { get; private set; } public int Restores { get; private set; }
        public Task ExportAsync(Stream target, string password, CancellationToken ct = default) { Exports++; return Task.CompletedTask; }
        public Task<WorkspaceRestorePreview> PreviewRestoreAsync(Stream source, string password, CancellationToken ct = default)
        {
            Previews++; return Task.FromResult(new WorkspaceRestorePreview(new WorkspaceArchive(1, DateTime.UtcNow,
                new AppProfileDto(Guid.NewGuid(), "Synthetic", Currency.INR, DateTime.UtcNow), [], []), 0, 0));
        }
        public Task<WorkspaceRestoreResult> RestoreAsync(WorkspaceRestorePreview preview, bool preferences, CancellationToken ct = default)
        { Restores++; return Task.FromResult(new WorkspaceRestoreResult(0, 0, 0, false)); }
        public Task<Stream?> ChooseRestoreAsync(CancellationToken ct = default) => Task.FromResult<Stream?>(new MemoryStream());
        public Task<WorkspaceArchiveExportResult> SaveExportAsync(Stream encrypted, CancellationToken ct = default) => Task.FromResult(new WorkspaceArchiveExportResult(false));
    }
    private sealed class DepartureLocal : ILocalWorkspaceService
    {
        public LocalProjectDto Project { get; private set; } = new(Guid.NewGuid(), "Saved local project", "Saved details", DateTime.UtcNow, DateTime.UtcNow);
        public WorkspaceEntryDto Entry { get; private set; }
        public DepartureLocal() => Entry = new(Guid.NewGuid(), Project.Id, WorkspaceEntryKind.Task, "Saved task", "Saved body", false, DateTime.UtcNow, DateTime.UtcNow);
        public TaskCompletionSource Started { get; } = PresentationSignal();
        public TaskCompletionSource Returned { get; } = PresentationSignal();
        public string? BlockedOperation { get; set; }
        public int BlockedRequests { get; private set; }
        public int SaveRequests { get; private set; }
        public CancellationToken OriginalToken { get; private set; }
        public Exception? SaveFailure { get; set; }
        public async Task WaitAsync(string operation, CancellationToken ct)
        {
            if (BlockedOperation != operation) return;
            BlockedRequests++; OriginalToken = ct; Started.TrySetResult();
            await Returned.Task; ct.ThrowIfCancellationRequested();
        }
        public async Task<IReadOnlyList<LocalProjectDto>> GetProjectsAsync(CancellationToken ct = default)
        { await WaitAsync("refresh", ct); return [Project]; }
        public async Task<LocalProjectDto> SaveProjectAsync(Guid? id, string title, string description, CancellationToken ct = default)
        {
            SaveRequests++; await WaitAsync("project-save", ct); if (SaveFailure is { } failure) throw failure;
            return Project = Project with { Title = title, Description = description };
        }
        public Task<IReadOnlyList<WorkspaceEntryDto>> GetEntriesAsync(Guid projectId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<WorkspaceEntryDto>>([Entry]);
        public async Task<WorkspaceEntryDto> SaveEntryAsync(Guid? id, Guid projectId, WorkspaceEntryKind kind, string title, string body, bool isCompleted, CancellationToken ct = default)
        {
            SaveRequests++; await WaitAsync("entry-save", ct); if (SaveFailure is { } failure) throw failure;
            return Entry = Entry with { Kind = kind, Title = title, Body = body, IsCompleted = isCompleted };
        }
        public Task DeleteEntryAsync(Guid id, CancellationToken ct = default) => WaitAsync("delete-entry", ct);
        public Task DeleteProjectAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<LocalAttachmentDto>> GetAttachmentsAsync(Guid entryId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<LocalAttachmentDto>>([]);
        public Task<LocalAttachmentDto> AddAttachmentAsync(Guid entryId, string fileName, string contentType, Stream source, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task CopyAttachmentAsync(Guid attachmentId, Stream destination, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteAttachmentAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
    }
    private sealed class DepartureLocalFiles(DepartureLocal service) : ILocalAttachmentFiles
    {
        public async Task<ChosenAttachment?> ChooseAttachmentAsync(CancellationToken ct = default)
        { await service.WaitAsync("attachment-picker", ct); return null; }
        public Task<LocalAttachmentExportResult> SaveAttachmentAsync(string fileName, Stream completedContent, CancellationToken ct = default)
            => throw new NotSupportedException();
    }
    private sealed class DepartureAuthorization : ICloudAuthorizationService
    {
        public TaskCompletionSource Started { get; } = PresentationSignal();
        public TaskCompletionSource<CloudSessionTokens> Returned { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationToken OriginalToken { get; private set; } public int Requests { get; private set; }
        public Task<CloudSessionTokens?> RestoreAsync(CloudConnectionOptions options, CancellationToken ct = default) => Task.FromResult<CloudSessionTokens?>(null);
        public Task<CloudSessionTokens> SignInAsync(CloudConnectionOptions options, CancellationToken ct = default)
        { Requests++; OriginalToken = ct; Started.TrySetResult(); return Returned.Task; }
        public Task<CloudSessionTokens> RefreshAsync(CloudConnectionOptions options, CloudSessionTokens tokens, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SignOutAsync(CloudConnectionOptions options, CloudSessionTokens? tokens, CancellationToken ct = default) => Task.CompletedTask;
    }
}
