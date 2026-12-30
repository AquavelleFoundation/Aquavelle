// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Domain.Enums;
using Aquavelle.Platform.Contracts;
using Aquavelle.Presentation.Controls;
using Aquavelle.Presentation.Preferences;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Profile;
using Aquavelle.UI.Features.Projects;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Shell;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Innvt.Framework.Avalonia.Presentation;
using Microsoft.Extensions.Logging.Abstractions;

namespace Aquavelle.UI.Tests.Features.Connected;

public sealed partial class CloudSessionTests
{
    [AvaloniaFact]
    public async Task OwnedProjectControlsRetainTheirOriginalSaveTaskAcrossARealDetachAndSameModelReopen()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        var host = new ProjectOwnedHost(session, _directory); Task? actual = null; Exception? first = null;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var returned = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var project = new ProjectDto(Guid.NewGuid(), session.CurrentProfile!.Id, "Owned project", "", "", "", "en", 1, DateTimeOffset.UtcNow, [], [], []);
        using var response = PresentationJson(project, PlatformJsonContext.Default.ProjectDto);
        http.Route = (request, _) =>
        {
            if (request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath == "/api/v1/app-services/projects")
            { entered.TrySetResult(); return returned.Task; }
            return null;
        };
        try
        {
            host.Open(); var view = host.CurrentView(); var admission = host.CurrentHost();
            Assert.True(admission.IsContextAdmitted); Assert.Same(view, admission.View); Assert.Same(view, admission.Child);
            Assert.Same(host.Projects, view.DataContext);
            foreach (var (target, _, _) in view.GetCommandTargetDeclarations())
            { Assert.IsType<PresentationCommandSlot>(target.Command); Assert.Null(target.CommandParameter); }
            var add = view.FindControl<Button>("NewProjectAction")!;
            var old = Assert.IsType<PresentationCommandSlot>(add.Command); Assert.True(old.CanExecute(null));
            new ButtonAutomationPeer(add).Invoke(); ProjectOwnedSettle(host.Window);
            Assert.True(host.Projects.IsEditing); host.Projects.Name = project.Name;
            var save = view.FindControl<Button>("SaveProjectAction")!;
            Assert.True(Assert.IsType<PresentationCommandSlot>(save.Command).CanExecute(null));
            new ButtonAutomationPeer(save).Invoke();
            actual = Assert.IsAssignableFrom<Task>(host.Projects.SaveCommand.ExecutionTask);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.False(actual.IsCompleted); Assert.Same(actual, host.Projects.SaveCommand.ExecutionTask);
            var work = Assert.Single(host.Projects.Submissions);
            await WaitUntilAssignedAsync(() => work.SendTask is not null && work.ProducerTask is not null, actual);
            Assert.NotNull(work.SendTask); Assert.Same(actual, work.ProducerTask);
            host.Window.Content = null; ProjectOwnedSettle(host.Window);
            Assert.False(old.CanExecute(null)); Assert.False(actual.IsCompleted);
            host.Window.Content = host.Shell; ProjectOwnedSettle(host.Window);
            Assert.NotSame(view, host.CurrentView()); Assert.Same(host.Projects, host.CurrentView().DataContext);
            old.Execute(null); Assert.Equal(project.Name, host.Projects.Name); Assert.False(actual.IsCompleted);
            returned.TrySetResult(response); await actual; ProjectOwnedSettle(host.Window);
            Assert.True(work.ReturnObserved); Assert.Equal(project.Id, work.ReturnedValue!.Id); Assert.Same(actual, work.ProducerTask);
            Assert.False(old.CanExecute(null)); Assert.Equal(project.Name, host.Projects.Name);
            Assert.True(host.Projects.HasSavedProject); Assert.True(host.CurrentHost().IsContextAdmitted);
        }
        catch (Exception error) { first = error; }
        finally
        {
            returned.TrySetResult(response);
            var failures = new PresentationCleanup(first);
            await ProjectOwnedJoin(actual, host.Projects.SaveCommand.ExecutionTask, failures, first);
            await host.Finish(failures); failures.ThrowIfFailed();
        }
    }

    [AvaloniaFact]
    public async Task OriginalSessionPublisherClosesBeforeAnEarlierPrivacyObserverAndReadyReopensAFreshGraph()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        PresentationCommandSlot? old = null; var observed = 0; var armed = false;
        System.ComponentModel.PropertyChangedEventHandler earlier = (_, change) =>
        {
            if (armed && change.PropertyName == nameof(session.IsContextReady) && !session.IsContextReady)
            { observed++; Assert.NotNull(old); Assert.False(old.CanExecute(null)); old.Execute(null); }
        };
        session.PropertyChanged += earlier; // Actually precedes Main/Host registration, not a favorable subscription order.
        var host = new ProjectOwnedHost(session, _directory); var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var returned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task? switching = null; Exception? first = null; var restore = session.RestoreDraftsAsync;
        try
        {
            host.Open(); var previous = host.CurrentView(); old = Assert.IsType<PresentationCommandSlot>(previous.FindControl<Button>("NewProjectAction")!.Command);
            Assert.True(old.CanExecute(null)); armed = true;
            session.RestoreDraftsAsync = async ct => { entered.TrySetResult(); await returned.Task; if (restore is not null) await restore(ct); };
            session.HasConnectedDrafts = () => true; session.ProfileChoice = session.Profiles[1];
            switching = session.ConfirmSwitchCommand.ExecuteAsync(null);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); ProjectOwnedSettle(host.Window);
            Assert.True(observed > 0); Assert.False(session.IsContextReady); Assert.True(session.IsChangingContext);
            Assert.False(old.CanExecute(null)); Assert.False(switching.IsCompleted);
            Assert.DoesNotContain(host.Window.GetVisualDescendants().OfType<ConnectedContextHost>(), current => current.IsContextAdmitted);
            returned.TrySetResult(); await switching; ProjectOwnedSettle(host.Window);
            Assert.True(session.IsContextReady); Assert.True(host.CurrentHost().IsContextAdmitted);
            Assert.NotSame(previous, host.CurrentView()); Assert.Same(host.Projects, host.CurrentView().DataContext);
            old.Execute(null); Assert.False(host.Projects.IsEditing);
            var current = host.CurrentView().FindControl<Button>("NewProjectAction")!;
            Assert.True(Assert.IsType<PresentationCommandSlot>(current.Command).CanExecute(null));
            new ButtonAutomationPeer(current).Invoke(); Assert.True(host.Projects.IsEditing);
        }
        catch (Exception error) { first = error; }
        finally
        {
            armed = false; returned.TrySetResult(); session.PropertyChanged -= earlier;
            var failures = new PresentationCleanup(first);
            await ProjectOwnedJoin(switching, session.ConfirmSwitchCommand.ExecutionTask, failures, first);
            await host.Finish(failures); failures.ThrowIfFailed();
        }
    }

    [AvaloniaTheory]
    [InlineData("feature")] [InlineData("view")] [InlineData("child")] [InlineData("context")]
    public async Task ActualStyledHostInputABACannotReviveTheOldSlotBeforeItsBorrowedNotification(string input)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        var host = new ProjectOwnedHost(session, _directory); Exception? first = null;
        try
        {
            host.Open(); var admission = host.CurrentHost(); var view = host.CurrentView();
            var old = Assert.IsType<PresentationCommandSlot>(view.FindControl<Button>("NewProjectAction")!.Command);
            Assert.True(old.CanExecute(null)); var observed = 0;
            AvaloniaProperty property = input switch { "feature" => ConnectedContextHost.FeatureProperty, "view" => ConnectedContextHost.ViewProperty,
                "child" => Decorator.ChildProperty, _ => StyledElement.DataContextProperty };
            void Restore()
            {
                if (input == "feature") admission.SetValue(ConnectedContextHost.FeatureProperty, host.Projects);
                else if (input == "view") admission.SetValue(ConnectedContextHost.ViewProperty, view);
                else if (input == "child") admission.Child = view;
                else admission.DataContext = host.Projects;
            }
            EventHandler<AvaloniaPropertyChangedEventArgs> callback = (_, change) =>
            {
                if (change.Property != property || observed != 0) return;
                observed++; Assert.False(old.CanExecute(null)); old.Execute(null); Restore();
            };
            admission.PropertyChanged += callback;
            try
            {
                if (input == "feature") admission.SetValue(ConnectedContextHost.FeatureProperty, host.Workspace.Market);
                else if (input == "view") admission.SetValue(ConnectedContextHost.ViewProperty, new TextBlock());
                else if (input == "child") admission.Child = new TextBlock();
                else admission.DataContext = new object();
            }
            finally { admission.PropertyChanged -= callback; }
            ProjectOwnedSettle(host.Window); Assert.Equal(1, observed); Assert.False(old.CanExecute(null));
            Assert.False(host.Projects.IsEditing); Assert.False(admission.IsContextAdmitted);
            if (host.CurrentParent is { IsCleanupHeld: true } debt)
            { var cleanup = new PresentationCleanup(); debt.RetryCleanup(cleanup); cleanup.ThrowIfFailed(); Assert.False(debt.IsCleanupHeld); }
            Assert.True(host.Main.Navigate("about")); Assert.True(host.Main.Navigate("projects")); ProjectOwnedSettle(host.Window);
            Assert.True(host.CurrentHost().IsContextAdmitted); Assert.NotSame(view, host.CurrentView());
            old.Execute(null); Assert.False(host.Projects.IsEditing);
            var current = host.CurrentView().FindControl<Button>("NewProjectAction")!;
            new ButtonAutomationPeer(current).Invoke(); Assert.True(host.Projects.IsEditing);
        }
        catch (Exception error) { first = error; }
        finally { var failures = new PresentationCleanup(first); await host.Finish(failures); failures.ThrowIfFailed(); }
    }

    [AvaloniaFact]
    public async Task RealTargetCleanupFailureHoldsTheOldReceiverButCannotKeepItsPrivateHostVisibleForTheNewActor()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        var host = new ProjectOwnedHost(session, _directory); Exception? first = null;
        try
        {
            host.Open(); var admission = host.CurrentHost(); var view = host.CurrentView(); var original = host.CurrentParent!;
            var button = view.FindControl<Button>("NewProjectAction")!; var old = Assert.IsType<PresentationCommandSlot>(button.Command);
            var failure = new InvalidOperationException("Original target-clear observer failure"); var entered = 0;
            EventHandler<AvaloniaPropertyChangedEventArgs> observer = (_, change) =>
            { if (change.Property == Button.CommandProperty && change.NewValue is null) { entered++; throw failure; } };
            button.PropertyChanged += observer;
            try
            {
                var error = Record.Exception(() => session.CurrentProfile = session.Profiles[1]);
                Assert.NotNull(error); Assert.Contains(failure, ProjectOwnedErrors(error)); Assert.Equal(1, entered);
                Assert.Same(failure, original.Failure); Assert.True(original.IsCleanupHeld);
                Assert.False(old.CanExecute(null)); Assert.False(admission.IsContextAdmitted);
                Assert.False(admission.IsVisible); Assert.False(admission.IsEnabled);
                Assert.Same(view, admission.View); Assert.Same(view, admission.Child); // No invented borrowed-view unparent policy.
                Assert.Equal(session.Profiles[1].Id, session.CurrentProfile!.Id); // UI debt did not skip the original actor body.
            }
            finally { button.PropertyChanged -= observer; }
            var retry = new PresentationCleanup(); original.RetryCleanup(retry); retry.ThrowIfFailed();
            Assert.False(original.IsCleanupHeld); Assert.False(old.CanExecute(null));
            Assert.True(host.Main.Navigate("about")); Assert.True(host.Main.Navigate("projects")); ProjectOwnedSettle(host.Window);
            Assert.True(host.CurrentHost().IsContextAdmitted); Assert.NotSame(view, host.CurrentView());
            var current = host.CurrentView().FindControl<Button>("NewProjectAction")!;
            new ButtonAutomationPeer(current).Invoke(); Assert.True(host.Projects.IsEditing); Assert.Equal(1, entered);
        }
        catch (Exception error) { first = error; }
        finally { var failures = new PresentationCleanup(first); await host.Finish(failures); failures.ThrowIfFailed(); }
    }

    [AvaloniaFact]
    public async Task ARealEarlierSessionNoticeCannotHideANewerSameHostViewABARegistration()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        var host = new ProjectOwnedHost(session, _directory); Exception? first = null;
        var view = new TextBox { Text = "Retained private editor", DataContext = host.Projects };
        var replacement = new TextBox { Text = "Intervening editor", DataContext = host.Projects };
        var raw = new ConnectedContextHost { Feature = host.Projects, View = view };
        var rawWindow = new Window { Content = raw, Width = 500, Height = 400 }; var notices = 0;
        EventHandler earlier = (_, _) =>
        {
            if (++notices != 1) return;
            raw.View = replacement; raw.View = view; // Actual registration B then A while the old callback remains in Session's snapshot.
            Assert.True(raw.IsContextAdmitted); Assert.Same(view, raw.Child);
        };
        session.PresentationInputChanging += earlier; // Before the raw Host acquires its real event subscription.
        try
        {
            host.Open(); rawWindow.Show(); ProjectOwnedSettle(rawWindow); Assert.True(raw.IsContextAdmitted);
            var previous = session.Account!; var next = previous with { DisplayName = "Refreshed account label" };
            session.Account = next;
            Assert.Equal(1, notices); Assert.Same(next, session.Account);
            Assert.True(raw.IsContextAdmitted); Assert.True(raw.IsVisible); Assert.True(raw.IsEnabled);
            Assert.Same(view, raw.View); Assert.Same(view, raw.Child); Assert.Equal("Retained private editor", view.Text);
        }
        catch (Exception error) { first = error; }
        finally
        {
            session.PresentationInputChanging -= earlier; var failures = new PresentationCleanup(first);
            failures.Attempt(rawWindow.Close); await host.Finish(failures); failures.ThrowIfFailed();
        }
    }

    [AvaloniaFact]
    public async Task ANewerSessionInputEnteredByRealTargetRetirementSupersedesTheOlderUnenteredBody()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        var host = new ProjectOwnedHost(session, _directory); Exception? first = null;
        try
        {
            host.Open(); var originalAccount = session.Account!; var newerProfile = session.Profiles[1];
            var button = host.CurrentView().FindControl<Button>("NewProjectAction")!;
            var old = Assert.IsType<PresentationCommandSlot>(button.Command); var entered = 0;
            EventHandler<AvaloniaPropertyChangedEventArgs> observer = (_, change) =>
            {
                if (change.Property != Button.CommandProperty || change.NewValue is not null || entered != 0) return;
                entered++; session.CurrentProfile = newerProfile;
            };
            button.PropertyChanged += observer;
            try
            {
                var error = Record.Exception(() => session.Account = originalAccount with { DisplayName = "Superseded old publication" });
                Assert.NotNull(error); Assert.Equal(1, entered);
                Assert.Same(originalAccount, session.Account); Assert.Same(newerProfile, session.CurrentProfile);
                Assert.False(old.CanExecute(null)); old.Execute(null); Assert.False(host.Projects.IsEditing);
            }
            finally { button.PropertyChanged -= observer; }
        }
        catch (Exception error) { first = error; }
        finally { var failures = new PresentationCleanup(first); await host.Finish(failures); failures.ThrowIfFailed(); }
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task TerminalSessionDisposeClosesAfterNewerInputAndStillCancelsAndDisposesOriginalResources(bool failObserver)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway(); using var session = await CreateAsync(auth, clock, http);
        var host = new ProjectOwnedHost(session, _directory); Task<string?>? token = null; Exception? first = null;
        var client = Assert.IsType<HttpClient>(typeof(CloudSessionViewModel).GetField("_http", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(session));
        try
        {
            host.Open(); clock.Advance(); token = session.GetAccessTokenAsync(TestContext.Current.CancellationToken);
            await auth.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var original = host.CurrentParent!; var button = host.CurrentView().FindControl<Button>("NewProjectAction")!;
            var old = Assert.IsType<PresentationCommandSlot>(button.Command); var entered = 0; Exception? nestedOutcome = null;
            var raw = new InvalidOperationException("Original target retirement failed during terminal Session closure");
            var later = new InvalidOperationException("Later terminal readiness observer failed");
            System.ComponentModel.PropertyChangedEventHandler readiness = (_, change) =>
            { if (failObserver && change.PropertyName == nameof(session.IsContextReady)) throw later; };
            EventHandler<AvaloniaPropertyChangedEventArgs> observer = (_, change) =>
            {
                if (change.Property != Button.CommandProperty || change.NewValue is not null || entered != 0) return;
                entered++; nestedOutcome = Record.Exception(() => session.CurrentProfile = session.Profiles[1]);
                Assert.NotNull(nestedOutcome); // Genuine Shell module-retirement refusal follows the newer backing commit.
                Assert.Same(session.Profiles[1], session.CurrentProfile);
                if (failObserver) throw raw;
            };
            button.PropertyChanged += observer; session.PropertyChanged += readiness;
            Exception? returned;
            try { returned = Record.Exception(session.Dispose); }
            finally { button.PropertyChanged -= observer; session.PropertyChanged -= readiness; }
            Assert.Equal(1, entered); Assert.NotNull(nestedOutcome); Assert.False(session.IsContextReady); Assert.True(session.IsChangingContext);
            Assert.False(old.CanExecute(null)); old.Execute(null); Assert.False(host.Projects.IsEditing);
            if (failObserver)
            {
                Assert.NotNull(returned); var errors = ProjectOwnedErrors(returned).ToArray();
                Assert.Contains(raw, errors); Assert.Contains(later, errors);
                Assert.True(Array.IndexOf(errors, raw) < Array.IndexOf(errors, later)); // Earlier actual retirement A precedes body observer B.
            }
            // A genuine nested UI publisher refusal may remain held; terminal domain/resource closure must still complete.
            if (original.IsCleanupHeld)
            { var recovery = new PresentationCleanup(); original.RetryCleanup(recovery); recovery.ThrowIfFailed(); }
            session.Dispose(); Assert.Equal(1, entered); // The real once boundary never retries target retirement.
            await Assert.ThrowsAsync<ObjectDisposedException>(() => client.GetAsync("/no-request-after-dispose"));
            auth.Complete(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => token);
        }
        catch (Exception error) { first = error; }
        finally
        {
            auth.Complete(); var failures = new PresentationCleanup(first);
            if (token is not null)
                try { await token; } catch (OperationCanceledException) { } catch (Exception error) { failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
            await host.Finish(failures); failures.ThrowIfFailed();
        }
    }

    private static IEnumerable<Exception> ProjectOwnedErrors(Exception error) => error is AggregateException aggregate
        ? aggregate.InnerExceptions.SelectMany(ProjectOwnedErrors) : [error];
    private static void ProjectOwnedSettle(Window window)
    { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); }
    private static async Task ProjectOwnedJoin(Task? captured, Task? late, PresentationCleanup failures, Exception? first)
    {
        var tasks = new HashSet<Task>(ReferenceEqualityComparer.Instance); var errors = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
        if (first is not null) errors.Add(first);
        foreach (var task in new[] { captured, late })
        {
            if (task is null || !tasks.Add(task)) continue;
            try { await task; }
            catch (Exception error) { if (errors.Add(error)) failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
        }
    }
    private sealed class ProjectOwnedHost
    {
        internal PlatformWorkspace Workspace { get; }
        internal CloudProjectsViewModel Projects => Workspace.Projects;
        internal MainViewModel Main { get; }
        internal WorkspaceShell Shell { get; } = new();
        internal Window Window { get; }
        internal PresentationTemplatePublication<object>? CurrentParent { get; private set; }
        internal ProjectOwnedHost(CloudSessionViewModel session, string directory)
        {
            var locale = new AppLocaleService(Path.Combine(directory, "owned-project-language.json")); var files = new ProjectOwnedArchive();
            Workspace = new(locale, session, new ProjectOwnedLocal(), files, files, new NoFiles(), new NoPlayback(),
                new ConnectedDraftStore(new SecureStorage(), Path.Combine(directory, "owned-project-drafts")));
            var profile = new LocalProfileViewModel(new ProjectOwnedInfo(), new ProjectOwnedInitialization(), new ProjectOwnedProfiles(),
                new ProjectOwnedAccessibility(), NullLogger<LocalProfileViewModel>.Instance);
            Main = new(profile, new AppearanceViewModel(new ProjectOwnedPreferences(), new ManualVisualEnvironment()), Workspace);
            Shell.PublishSource(Main, moduleViewFactory: source =>
            {
                var builder = ViewLocator.CreateOwnedModule(source);
                return builder is null ? null : publication => { if (ReferenceEquals(source, Projects)) CurrentParent = publication; builder(publication); };
            });
            Assert.True(Main.Navigate("projects")); Window = new() { Content = Shell, Width = 1440, Height = 1000 };
        }
        internal void Open() { Window.Show(); ProjectOwnedSettle(Window); }
        internal CloudProjectsView CurrentView() => Assert.Single(Window.GetVisualDescendants().OfType<CloudProjectsView>());
        internal ConnectedContextHost CurrentHost() => Assert.Single(Window.GetVisualDescendants().OfType<ConnectedContextHost>(), host => ReferenceEquals(host.Feature, Projects));
        internal async Task Finish(PresentationCleanup failures)
        {
            Task? original = null; failures.Attempt(() => original = Main.PrepareShutdownAsync());
            if (original is not null) try { await original; } catch (Exception error) { failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
            failures.Attempt(Window.Close); failures.Attempt(Main.Dispose);
        }
    }
    private sealed class ProjectOwnedInitialization : IDatabaseInitializationService
    { public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask; }
    private sealed class ProjectOwnedInfo : IAppInfoService
    { public AppStatusDto GetStatus() => new("Aquavelle", "0.2.0", "/synthetic/owned-project.db"); }
    private sealed class ProjectOwnedProfiles : ILocalProfileService
    {
        private readonly AppProfileDto value = new(Guid.NewGuid(), "Independent local profile", Currency.INR, DateTime.UtcNow);
        public Task<AppProfileDto> GetAsync(CancellationToken ct = default) => Task.FromResult(value);
        public Task<AppProfileDto> SaveAsync(string name, Currency currency, CancellationToken ct = default) => Task.FromResult(value with { DisplayName = name, PreferredCurrency = currency });
    }
    private sealed class ProjectOwnedAccessibility : IAccessibilityService
    { public double FontScale => 1; public event EventHandler? FontScaleChanged { add { } remove { } } }
    private sealed class ProjectOwnedPreferences : IPresentationPreferenceStore
    {
        public Task<PresentationPreferences> LoadAsync(CancellationToken ct = default) => Task.FromResult(new PresentationPreferences());
        public Task SaveAsync(PresentationPreferences preferences, CancellationToken ct = default) => Task.CompletedTask;
    }
    private sealed class ProjectOwnedArchive : IWorkspaceArchiveService, IWorkspaceArchiveFiles
    {
        public Task ExportAsync(Stream destination, string password, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkspaceRestorePreview> PreviewRestoreAsync(Stream source, string password, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkspaceRestoreResult> RestoreAsync(WorkspaceRestorePreview preview, bool restorePreferences, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkspaceArchiveExportResult> SaveExportAsync(Stream archive, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Stream?> ChooseRestoreAsync(CancellationToken ct = default) => throw new NotSupportedException();
    }
    private sealed class ProjectOwnedLocal : ILocalWorkspaceService
    {
        public Task<IReadOnlyList<LocalProjectDto>> GetProjectsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<LocalProjectDto>>([]);
        public Task<LocalProjectDto> SaveProjectAsync(Guid? id, string title, string description, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<WorkspaceEntryDto>> GetEntriesAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkspaceEntryDto> SaveEntryAsync(Guid? id, Guid project, WorkspaceEntryKind kind, string title, string body, bool completed, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteEntryAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteProjectAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<LocalAttachmentDto>> GetAttachmentsAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<LocalAttachmentDto> AddAttachmentAsync(Guid id, string name, string contentType, Stream source, CancellationToken ct = default) => throw new NotSupportedException();
        public Task CopyAttachmentAsync(Guid id, Stream destination, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteAttachmentAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
