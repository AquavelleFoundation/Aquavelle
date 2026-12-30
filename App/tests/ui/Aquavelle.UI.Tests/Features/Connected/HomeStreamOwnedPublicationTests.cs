// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Net;
using Aquavelle.Platform.Contracts;
using Aquavelle.Presentation.Controls;
using Aquavelle.Presentation.Preferences;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Content;
using Aquavelle.UI.Features.Home;
using Aquavelle.UI.Features.Profile;
using Aquavelle.UI.Shell;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Innvt.Framework.Avalonia.Presentation;
using Microsoft.Extensions.Logging.Abstractions;

namespace Aquavelle.UI.Tests.Features.Connected;

// Actual Home/Main/Workspace/Host/native Buttons and original HTTP Tasks. Four cases, all UNRUN.
public sealed partial class CloudSessionTests
{
    private static HomeView StreamHome(ProjectOwnedHost host) => Assert.Single(host.Window.GetVisualDescendants().OfType<HomeView>());
    private static DocumentsView HomeDocuments(ProjectOwnedHost host) =>
        Assert.Single(host.Window.GetVisualDescendants().OfType<DocumentsView>(), view => ReferenceEquals(view.DataContext, host.Workspace.Stream));
    private static Button HomeDocumentButton(ProjectOwnedHost host, string name) => HomeDocuments(host).FindControl<Button>(name)
        ?? throw new InvalidOperationException("The actual Home document action is absent: " + name);
    private static PresentationCommandSlot HomeDocumentSlot(Button target)
    { Assert.Null(target.CommandParameter); return Assert.IsType<PresentationCommandSlot>(target.Command); }

    [AvaloniaFact]
    public async Task HomeOwnsTheSameOriginalStreamLeafAndNativeBackReopenCannotReenableAnOldAction()
    {
        var clock = new Clock(); using var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        var host = new ProjectOwnedHost(session, _directory); Exception? first = null;
        try
        {
            var source = host.Workspace.Stream; Assert.True(host.Main.Navigate("home")); host.Open();
            var home = StreamHome(host); var original = Assert.IsType<HomeViewModel>(home.DataContext);
            Assert.Same(source, original.Stream); Assert.Same(home.OwnedStreamView, HomeDocuments(host));
            var admission = Assert.Single(home.GetVisualDescendants().OfType<ConnectedContextHost>());
            Assert.Same(home.OwnedStreamHost, admission); Assert.Same(source, admission.Feature);
            Assert.Same(home.OwnedStreamView, admission.View); Assert.Same(admission.View, admission.Child); Assert.True(admission.IsContextAdmitted);
            Assert.Null(BindingOperations.GetBindingExpressionBase(admission, ConnectedContextHost.FeatureProperty));
            Assert.Null(BindingOperations.GetBindingExpressionBase(home.OwnedStreamView, Control.DataContextProperty));
            foreach (var (button, _, _) in home.OwnedStreamView.GetCommandTargetDeclarations())
            { Assert.IsType<PresentationCommandSlot>(button.Command); Assert.Null(BindingOperations.GetBindingExpressionBase(button, Button.CommandProperty)); }
            foreach (var (button, _, _) in home.OwnedStreamView.OwnedReview.GetCommandTargetDeclarations())
                Assert.IsType<PresentationCommandSlot>(button.Command);
            var create = HomeDocumentButton(host, "NewDocumentAction"); var old = HomeDocumentSlot(create);
            Assert.True(create.IsEffectivelyVisible); Assert.True(create.IsEffectivelyEnabled); Assert.True(old.CanExecute(null));
            new ButtonAutomationPeer(create).Invoke(); ProjectOwnedSettle(host.Window); Assert.True(source.IsEditing);
            source.DiscardDraftCommand.Execute(null); ProjectOwnedSettle(host.Window); Assert.False(source.IsEditing);
            var next = HomeDocumentButton(host, "NewDocumentAction"); var captured = HomeDocumentSlot(next); var entered = 0;
            EventHandler<RoutedEventArgs> leave = (_, _) =>
            { entered++; Assert.True(host.Main.Navigate("about")); Assert.True(host.Main.Navigate("home")); };
            next.Click += leave;
            try { new ButtonAutomationPeer(next).Invoke(); } finally { next.Click -= leave; }
            ProjectOwnedSettle(host.Window);
            Assert.Equal(1, entered); Assert.False(source.IsEditing); Assert.False(captured.CanExecute(null));
            captured.Execute(null); old.Execute(null); Assert.False(source.IsEditing);
            Assert.Same(original, StreamHome(host).DataContext); Assert.NotSame(home, StreamHome(host));
            var current = HomeDocumentButton(host, "NewDocumentAction"); Assert.True(HomeDocumentSlot(current).CanExecute(null));
            new ButtonAutomationPeer(current).Invoke(); ProjectOwnedSettle(host.Window); Assert.True(source.IsEditing);
        }
        catch (Exception error) { first = error; }
        finally { var cleanup = new PresentationCleanup(first); await host.Finish(cleanup); cleanup.ThrowIfFailed(); }
    }

    [AvaloniaFact]
    public async Task LocalOnlyHomeKeepsAnHonestEmptyStreamAndItsOriginalParentActions()
    {
        var profile = new LocalProfileViewModel(new ProjectOwnedInfo(), new ProjectOwnedInitialization(), new ProjectOwnedProfiles(),
            new ProjectOwnedAccessibility(), NullLogger<LocalProfileViewModel>.Instance);
        var main = new MainViewModel(profile, new AppearanceViewModel(new ProjectOwnedPreferences(), new ManualVisualEnvironment()));
        var shell = new WorkspaceShell(); shell.PublishSource(main, moduleViewFactory: ViewLocator.CreateOwnedModule);
        var window = new Window { Content = shell, Width = 1100, Height = 780 }; Exception? first = null; Task? initialization = null;
        try
        {
            initialization = main.InitializeAsync(); await initialization; window.Show(); ProjectOwnedSettle(window);
            var home = Assert.Single(window.GetVisualDescendants().OfType<HomeView>());
            var source = Assert.IsType<HomeViewModel>(home.DataContext); Assert.Null(source.Stream); Assert.False(source.HasStream);
            Assert.Empty(home.GetVisualDescendants().OfType<ConnectedContextHost>());
            Assert.Empty(home.GetVisualDescendants().OfType<DocumentsView>());
            var button = home.FindControl<Button>("OpenAppearanceAction")!;
            Assert.True(HomeDocumentSlot(button).CanExecute(null)); new ButtonAutomationPeer(button).Invoke(); ProjectOwnedSettle(window);
            Assert.Same(main.Appearance, main.CurrentModule);
        }
        catch (Exception error) { first = error; }
        finally
        {
            var cleanup = new PresentationCleanup(first); Task? stopping = null;
            cleanup.Attempt(() => stopping = main.PrepareShutdownAsync());
            await ProjectOwnedJoin(initialization, stopping, cleanup, first);
            cleanup.Attempt(window.Close); cleanup.Attempt(main.Dispose); cleanup.ThrowIfFailed();
        }
    }

    [AvaloniaFact]
    public async Task EarlierOriginalSessionPrivacyObserverSeesOldHomeSlotsClosedAndReadyBuildsAFreshStream()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        PresentationCommandSlot? old = null; var armed = false; var observed = 0;
        PropertyChangedEventHandler earlier = (_, args) =>
        {
            if (armed && args.PropertyName == nameof(session.IsContextReady) && !session.IsContextReady)
            { observed++; Assert.NotNull(old); Assert.False(old.CanExecute(null)); old.Execute(null); }
        };
        session.PropertyChanged += earlier; // Actually before Main/Host registration.
        var host = new ProjectOwnedHost(session, _directory); Exception? first = null; Task? switching = null;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var restore = session.RestoreDraftsAsync;
        try
        {
            Assert.True(host.Main.Navigate("home")); host.Open(); var previous = HomeDocuments(host);
            old = HomeDocumentSlot(HomeDocumentButton(host, "NewDocumentAction")); Assert.True(old.CanExecute(null)); armed = true;
            session.RestoreDraftsAsync = async ct => { started.TrySetResult(); await released.Task; if (restore is not null) await restore(ct); };
            session.HasConnectedDrafts = () => true; session.ProfileChoice = session.Profiles[1];
            switching = session.ConfirmSwitchCommand.ExecuteAsync(null);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); ProjectOwnedSettle(host.Window);
            Assert.True(observed > 0); Assert.False(session.IsContextReady); Assert.False(old.CanExecute(null)); Assert.False(switching.IsCompleted);
            Assert.DoesNotContain(host.Window.GetVisualDescendants().OfType<ConnectedContextHost>(), value => value.IsContextAdmitted);
            released.TrySetResult(); await switching; ProjectOwnedSettle(host.Window);
            Assert.True(session.IsContextReady); Assert.NotSame(previous, HomeDocuments(host));
            Assert.Same(host.Workspace.Stream, HomeDocuments(host).DataContext); Assert.False(host.Workspace.Stream.IsEditing);
            var current = HomeDocumentButton(host, "NewDocumentAction"); Assert.True(HomeDocumentSlot(current).CanExecute(null));
            new ButtonAutomationPeer(current).Invoke(); Assert.True(host.Workspace.Stream.IsEditing); Assert.False(old.CanExecute(null));
        }
        catch (Exception error) { first = error; }
        finally
        {
            armed = false; released.TrySetResult(); session.PropertyChanged -= earlier;
            var cleanup = new PresentationCleanup(first);
            await ProjectOwnedJoin(switching, session.ConfirmSwitchCommand.ExecutionTask, cleanup, first);
            await host.Finish(cleanup); cleanup.ThrowIfFailed();
        }
    }

    [AvaloniaFact]
    public async Task LeavingHomeRetainsTheExactOriginalStreamSaveAndItsReturnedDraft()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        var host = new ProjectOwnedHost(session, _directory); var source = host.Workspace.Stream;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var released = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var saved = new ContentDocumentDto { Id = Guid.NewGuid(), OwnerProfileId = session.CurrentProfile!.Id, Kind = "news",
            Title = "An original Stream draft", Body = "Exact private news body", Language = "en", Revision = 1, UpdatedAtUtc = DateTimeOffset.UtcNow };
        using var response = PresentationJson(saved, PlatformJsonContext.Default.ContentDocumentDto);
        DocumentInput? sent = null; Task? full = null; DocumentsViewModel.ContentEditorSubmission? work = null; Exception? first = null;
        async Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken ct)
        {
            sent = System.Text.Json.JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.DocumentInput);
            started.TrySetResult(); return await released.Task;
        }
        http.Route = (request, ct) => request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath == "/api/v1/content/documents"
            ? Send(request, ct) : null;
        try
        {
            Assert.True(host.Main.Navigate("home")); host.Open();
            new ButtonAutomationPeer(HomeDocumentButton(host, "NewDocumentAction")).Invoke(); ProjectOwnedSettle(host.Window);
            source.Title = saved.Title; source.Body = saved.Body; source.Language = saved.Language;
            var save = HomeDocumentButton(host, "SaveDraftAction"); var old = HomeDocumentSlot(save);
            Assert.True(save.IsEffectivelyVisible); Assert.True(old.CanExecute(null)); new ButtonAutomationPeer(save).Invoke();
            full = Assert.IsAssignableFrom<Task>(source.SaveDraftCommand.ExecutionTask);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            work = Assert.IsType<DocumentsViewModel.ContentEditorSubmission>(source.LastEditorSubmission);
            await WaitUntilAssignedAsync(() => work.ActualFullTask is not null && work.Frame is not null && work.Frame.ActualFullTask is not null && work.OriginalSendTask is not null, full);
            Assert.Same(full, work.ActualFullTask); Assert.Same(full, work.Frame!.ActualFullTask); Assert.NotNull(work.OriginalSendTask);
            Assert.Equal(saved.Body, sent!.Body); Assert.False(full.IsCompleted);
            Assert.True(host.Main.Navigate("about")); ProjectOwnedSettle(host.Window); Assert.False(old.CanExecute(null));
            old.Execute(null); Assert.Same(full, source.SaveDraftCommand.ExecutionTask); Assert.False(full.IsCompleted);
            released.TrySetResult(response); await full; ProjectOwnedSettle(host.Window);
            Assert.True(work.SendReturnObserved); Assert.Equal(saved.Id, Assert.IsType<ContentDocumentDto>(work.ActualReturnedDto).Id);
            Assert.True(work.ResponseAccepted); Assert.Equal(saved.Id, source.Selected!.Id); Assert.False(source.HasDraft);
            Assert.True(host.Main.Navigate("home")); ProjectOwnedSettle(host.Window);
            Assert.Same(source, HomeDocuments(host).DataContext); Assert.False(old.CanExecute(null));
        }
        catch (Exception error) { first = error; }
        finally
        {
            released.TrySetResult(response); var cleanup = new PresentationCleanup(first);
            var joined = new HashSet<Task>(ReferenceEqualityComparer.Instance);
            async Task Join(Task? actual)
            { if (actual is null || !joined.Add(actual)) return; try { await actual; } catch (Exception error) { cleanup.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); } }
            work ??= source.LastEditorSubmission;
            foreach (var actual in new Task?[] { full, work?.ActualFullTask, work?.OriginalRequestTask, work?.OriginalSendTask, work?.Frame?.ActualFullTask }) await Join(actual);
            var late = source.LastEditorSubmission;
            foreach (var actual in new Task?[] { source.SaveDraftCommand.ExecutionTask, late?.ActualFullTask, late?.OriginalRequestTask, late?.OriginalSendTask }) await Join(actual);
            await host.Finish(cleanup); cleanup.ThrowIfFailed();
        }
    }
}
