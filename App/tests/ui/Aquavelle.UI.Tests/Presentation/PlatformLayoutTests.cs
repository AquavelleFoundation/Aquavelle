// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Domain.Enums;
using Aquavelle.Platform.Contracts;
using LocalePreferences = Aquavelle.UI.Localization.LocalePreferences;
using Aquavelle.Platform.Contracts.Media;
using Aquavelle.UI.Features.Content;
using Aquavelle.UI.Features.Home;
using Aquavelle.UI.Features.Discovery;
using Aquavelle.Presentation.Controls;
using Aquavelle.Presentation.Assistant;
using CommunityToolkit.Mvvm.Input;
using Aquavelle.Presentation.Preferences;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Projects;
using Aquavelle.UI.Features.Welcome;
using Aquavelle.UI.Features.Profile;
using Avalonia.LogicalTree;
using Innvt.Framework.Avalonia.Presentation;
using Aquavelle.UI.Features.Workspace;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Recovery;
using Innvt.Framework.Core.Recovery;
using Aquavelle.UI.Platform;
using Aquavelle.UI.Shell;
using Aquavelle.UI.Views;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.Interactivity;
using NavigationBar = Innvt.Framework.Avalonia.Controls.NavigationBar;
using Avalonia.VisualTree;
using Microsoft.Extensions.Logging.Abstractions;
using System.Collections.Specialized;

namespace Aquavelle.UI.Tests.Presentation;

public sealed class PlatformLayoutTests
{
    [AvaloniaFact]
    public async Task OriginalSessionDiscardUsesTheCurrentChildAndAnOldVisitCannotEraseNewerConnectionInput()
    {
        using var host = new Host(); host.Initialization.Complete(); await host.Main.InitializeAsync();
        Assert.True(host.Main.Navigate("profile")); host.Open();
        var hub = Assert.IsType<ProfileHubViewModel>(host.Main.CurrentModule); var session = host.Workspace.Session;
        var view = Assert.Single(host.Window.GetVisualDescendants().OfType<CloudSessionView>());
        Assert.Same(session, view.DataContext); Assert.Same(session, hub.Session);
        var button = view.FindControl<Button>("DiscardConnectionAction")!;
        button.FindAncestorOfType<Expander>()!.IsExpanded = true; Settle(host.Window);
        var oldSlot = Assert.IsType<PresentationCommandSlot>(button.Command);
        Assert.True(button.IsEffectivelyEnabled); Assert.Null(button.CommandParameter); Assert.True(oldSlot.CanExecute(null));
        session.Gateway = "https://uncommitted.example/"; session.ClientId = "uncommitted client";
        new ButtonAutomationPeer(button).Invoke(); Settle(host.Window);
        Assert.Equal("", session.Gateway); Assert.Equal("", session.ClientId); Assert.False(session.HasConnectionDraft);
        Assert.True(host.Main.Navigate("home")); Settle(host.Window);
        session.Gateway = "https://newer.example/"; session.ClientId = "newer client";
        Assert.True(host.Main.Navigate("profile")); Settle(host.Window);
        var current = Assert.Single(host.Window.GetVisualDescendants().OfType<CloudSessionView>());
        Assert.NotSame(view, current); Assert.Same(hub, host.Main.CurrentModule); Assert.Same(session, current.DataContext);
        Assert.Null(view.DataContext); Assert.False(oldSlot.CanExecute(null)); oldSlot.Execute(null);
        Assert.Equal("https://newer.example/", session.Gateway); Assert.Equal("newer client", session.ClientId);
        var currentButton = current.FindControl<Button>("DiscardConnectionAction")!;
        currentButton.FindAncestorOfType<Expander>()!.IsExpanded = true; Settle(host.Window);
        Assert.True(Assert.IsType<PresentationCommandSlot>(currentButton.Command).CanExecute(null));
        new ButtonAutomationPeer(currentButton).Invoke(); Settle(host.Window);
        Assert.Equal("", session.Gateway); Assert.False(session.HasConnectionDraft); Assert.Equal(0, host.Authorization.Calls);
    }

    [AvaloniaFact]
    public async Task OriginalSessionNativeClickRetiresTheChildBeforeTheDiscardCommandCanClearItsInput()
    {
        using var host = new Host(); host.Initialization.Complete(); await host.Main.InitializeAsync();
        Assert.True(host.Main.Navigate("profile")); host.Open(); var session = host.Workspace.Session;
        var view = Assert.Single(host.Window.GetVisualDescendants().OfType<CloudSessionView>());
        var button = view.FindControl<Button>("DiscardConnectionAction")!;
        button.FindAncestorOfType<Expander>()!.IsExpanded = true; Settle(host.Window);
        var oldSlot = Assert.IsType<PresentationCommandSlot>(button.Command); Assert.True(oldSlot.CanExecute(null));
        session.Gateway = "https://keep-after-entered-click.example/"; var entered = 0;
        EventHandler<RoutedEventArgs> retire = (_, _) => { entered++; Assert.True(host.Main.Navigate("home")); };
        button.Click += retire;
        try { new ButtonAutomationPeer(button).Invoke(); }
        finally { button.Click -= retire; }
        Settle(host.Window); Assert.Equal(1, entered); Assert.Equal("home", host.Main.SelectedModule!.Id);
        Assert.Equal("https://keep-after-entered-click.example/", session.Gateway); Assert.False(oldSlot.CanExecute(null));
        Assert.True(host.Main.Navigate("profile")); Settle(host.Window); oldSlot.Execute(null);
        Assert.Equal("https://keep-after-entered-click.example/", session.Gateway); Assert.Equal(0, host.Authorization.Calls);
    }

    [AvaloniaFact]
    public async Task OriginalSessionBusyCancelRemainsAvailableAndRetiringTheChildDoesNotCompleteOrCancelItsSignInTask()
    {
        using var host = new Host(); host.Initialization.Complete(); await host.Main.InitializeAsync();
        var session = host.Workspace.Session;
        session.Gateway = "https://gateway.example/"; session.Issuer = "https://gateway.example";
        session.ClientId = "native"; session.RedirectUri = "http://127.0.0.1:54123/oauth/callback";
        await session.ConfigureCommand.ExecuteAsync(null); Assert.True(session.IsConfigured);
        host.Authorization.SignInRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.True(host.Main.Navigate("profile")); host.Open();
        Task? actual = null; Exception? first = null;
        try
        {
            var view = Assert.Single(host.Window.GetVisualDescendants().OfType<CloudSessionView>());
            var signIn = view.FindControl<Button>("SignInAction")!;
            var configure = view.FindControl<Button>("ConfigureConnectionAction")!;
            configure.FindAncestorOfType<Expander>()!.IsExpanded = true; Settle(host.Window);
            Assert.True(Assert.IsType<PresentationCommandSlot>(signIn.Command).CanExecute(null));
            Assert.Null(signIn.CommandParameter); Assert.Null(session.SignInCommand.ExecutionTask);
            new ButtonAutomationPeer(signIn).Invoke();
            actual = session.SignInCommand.ExecutionTask; Assert.NotNull(actual);
            await host.Authorization.SignInEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Settle(host.Window); Assert.True(session.IsBusy); Assert.False(actual!.IsCompleted);
            Assert.False(host.Authorization.SignInToken.IsCancellationRequested);
            var cancel = view.FindControl<Button>("CancelPendingAction")!;
            var oldCancel = Assert.IsType<PresentationCommandSlot>(cancel.Command);
            Assert.True(cancel.IsEffectivelyVisible); Assert.True(cancel.IsEffectivelyEnabled); Assert.True(oldCancel.CanExecute(null));
            Assert.False(configure.IsEffectivelyEnabled); Assert.False(Assert.IsType<PresentationCommandSlot>(configure.Command).CanExecute(null));
            Assert.True(host.Main.Navigate("home")); Settle(host.Window);
            Assert.False(oldCancel.CanExecute(null)); oldCancel.Execute(null);
            Assert.False(host.Authorization.SignInToken.IsCancellationRequested); Assert.False(actual.IsCompleted); Assert.True(session.IsBusy);
            Assert.True(host.Main.Navigate("profile")); Settle(host.Window);
            var current = Assert.Single(host.Window.GetVisualDescendants().OfType<CloudSessionView>());
            Assert.Same(session, current.DataContext); Assert.NotSame(view, current);
            var currentCancel = current.FindControl<Button>("CancelPendingAction")!;
            Assert.True(currentCancel.IsEffectivelyVisible); Assert.True(currentCancel.IsEffectivelyEnabled);
            Assert.True(Assert.IsType<PresentationCommandSlot>(currentCancel.Command).CanExecute(null));
            Assert.Same(actual, session.SignInCommand.ExecutionTask);
            new ButtonAutomationPeer(currentCancel).Invoke(); Settle(host.Window);
            Assert.True(host.Authorization.SignInToken.IsCancellationRequested);
            Assert.True(session.IsBusy); Assert.False(actual.IsCompleted); Assert.False(host.Authorization.SignInRelease.Task.IsCompleted);
            host.Authorization.SignInRelease.TrySetResult(new("synthetic", "synthetic-refresh", DateTimeOffset.UtcNow.AddHours(1)));
            await actual; Settle(host.Window);
            Assert.Same(actual, session.SignInCommand.ExecutionTask); Assert.False(session.IsBusy); Assert.False(session.IsSignedIn);
            Assert.Equal(1, host.Authorization.Calls);
        }
        catch (Exception error) { first = error; }
        finally
        {
            host.Authorization.SignInRelease.TrySetCanceled();
            actual ??= session.SignInCommand.ExecutionTask; // Also retain an actually entered task if the native invocation failed afterward.
            var cleanup = new PresentationCleanup(first); await JoinInitialLayoutTask(actual, cleanup, first: first); cleanup.ThrowIfFailed();
        }
    }

    [AvaloniaFact]
    public async Task FeatureHubCurrentCreateRowPreparesTheOriginalEditorAndOldVisitCannotActWhenTheSameHubReturns()
    {
        using var host = new Host(); host.Initialization.Complete(); await host.Main.InitializeAsync();
        host.Main.Navigate("create"); host.Open();
        var source = Assert.IsType<FeatureHubViewModel>(host.Main.CurrentModule);
        var hub = Assert.Single(host.Window.GetVisualDescendants().OfType<FeatureHubView>());
        var shortcut = source.Shortcuts[2]; // Original Create roster's Bloom action, not a new command.
        Assert.Equal(6, source.Shortcuts.Count);
        Assert.Equal(source.Shortcuts, hub.GetVisualDescendants().OfType<FeatureShortcutView>()
            .Select(row => Assert.IsType<FeatureShortcut>(row.DataContext)));
        var row = Assert.Single(hub.GetVisualDescendants().OfType<FeatureShortcutView>(),
            candidate => ReferenceEquals(candidate.DataContext, shortcut));
        var button = row.FindControl<Button>("OpenShortcutAction")!;
        var originalSlot = Assert.IsType<PresentationCommandSlot>(button.Command);
        Assert.Null(button.CommandParameter); Assert.True(originalSlot.CanExecute(null));
        host.Workspace.Bloom.NewDocument(); host.Workspace.Bloom.Title = "Draft before the current Create action"; host.Workspace.Bloom.IsEditing = false;
        new ButtonAutomationPeer(button).Invoke(); Settle(host.Window);
        Assert.Same(host.Workspace.Bloom, host.Main.CurrentModule);
        Assert.True(host.Workspace.Bloom.IsEditing); Assert.Equal("", host.Workspace.Bloom.Title);
        Assert.False(originalSlot.CanExecute(null));

        host.Workspace.Bloom.Title = "Newer draft survives the old visit";
        Assert.True(host.Main.Navigate("create")); Settle(host.Window);
        var returned = Assert.Single(host.Window.GetVisualDescendants().OfType<FeatureHubView>());
        Assert.NotSame(hub, returned); Assert.Same(source, returned.DataContext);
        Assert.Null(row.DataContext); Assert.False(originalSlot.CanExecute(null));
        originalSlot.Execute(null);
        Assert.Same(source, host.Main.CurrentModule); Assert.Equal("Newer draft survives the old visit", host.Workspace.Bloom.Title);
        var currentRow = Assert.Single(returned.GetVisualDescendants().OfType<FeatureShortcutView>(),
            candidate => ReferenceEquals(candidate.DataContext, shortcut));
        var currentButton = currentRow.FindControl<Button>("OpenShortcutAction")!;
        Assert.True(Assert.IsType<PresentationCommandSlot>(currentButton.Command).CanExecute(null));
        host.Workspace.Bloom.IsEditing = false;
        new ButtonAutomationPeer(currentButton).Invoke(); Settle(host.Window);
        Assert.Same(host.Workspace.Bloom, host.Main.CurrentModule); Assert.Equal("", host.Workspace.Bloom.Title);
        Assert.Equal(0, host.Authorization.Calls);
    }

    [AvaloniaFact]
    public async Task FeatureHubNativeClickListenerRetiresTheRowBeforeItsOriginalPrepareCanEraseInput()
    {
        using var host = new Host(); host.Initialization.Complete(); await host.Main.InitializeAsync();
        host.Main.Navigate("create"); host.Open();
        var source = Assert.IsType<FeatureHubViewModel>(host.Main.CurrentModule);
        var hub = Assert.Single(host.Window.GetVisualDescendants().OfType<FeatureHubView>());
        var shortcut = source.Shortcuts[2];
        var row = Assert.Single(hub.GetVisualDescendants().OfType<FeatureShortcutView>(),
            candidate => ReferenceEquals(candidate.DataContext, shortcut));
        var button = row.FindControl<Button>("OpenShortcutAction")!;
        var slot = Assert.IsType<PresentationCommandSlot>(button.Command);
        Assert.True(slot.CanExecute(null)); Assert.Null(button.CommandParameter);
        host.Workspace.Bloom.NewDocument(); host.Workspace.Bloom.Title = "Keep the input from before the entered click";
        var clicked = 0;
        EventHandler<RoutedEventArgs> retire = (_, _) => { clicked++; Assert.True(host.Main.Navigate("home")); };
        button.Click += retire;
        try { new ButtonAutomationPeer(button).Invoke(); }
        finally { button.Click -= retire; }
        Settle(host.Window);
        Assert.Equal(1, clicked); Assert.Equal("home", host.Main.SelectedModule!.Id);
        Assert.Equal("Keep the input from before the entered click", host.Workspace.Bloom.Title);
        Assert.False(slot.CanExecute(null)); slot.Execute(null);
        Assert.Equal("home", host.Main.SelectedModule.Id);
        Assert.True(host.Main.Navigate("create")); Settle(host.Window);
        Assert.Same(source, host.Main.CurrentModule); Assert.False(slot.CanExecute(null));
        slot.Execute(null); Assert.Equal("Keep the input from before the entered click", host.Workspace.Bloom.Title);
        Assert.Equal(0, host.Authorization.Calls);
    }

    [Fact]
    public void FeatureHubCopiesMembershipWithoutReplacingTheOriginalShortcutOrCommand()
    {
        var originalCalls = 0; var replacementCalls = 0;
        var original = new FeatureShortcut("Original label", "Original description", "folder",
            new CommunityToolkit.Mvvm.Input.RelayCommand(() => originalCalls++)) { UsesCompanionMark = true };
        var replacement = new FeatureShortcut("Replacement", "Other description", "search",
            new CommunityToolkit.Mvvm.Input.RelayCommand(() => replacementCalls++));
        FeatureShortcut[] supplied = [original];
        var hub = new FeatureHubViewModel("Guidance", supplied);
        supplied[0] = replacement;
        Assert.Same(original, Assert.Single(hub.Shortcuts)); Assert.Same(original.OpenCommand, hub.Shortcuts[0].OpenCommand);
        Assert.True(hub.Shortcuts[0].UsesCompanionMark);
        var readOnly = Assert.IsAssignableFrom<IList<FeatureShortcut>>(hub.Shortcuts);
        Assert.True(readOnly.IsReadOnly);
        Assert.Throws<NotSupportedException>(() => readOnly[0] = replacement);
        Assert.Same(original, Assert.Single(hub.Shortcuts));
        hub.Shortcuts[0].OpenCommand.Execute(null); // Legitimate original non-UI command remains its owner's command.
        Assert.Equal(1, originalCalls); Assert.Equal(0, replacementCalls);
    }

    [AvaloniaFact]
    public async Task NormalProfileHubOwnsCollapsedLocalCommandsAndExpandsTheSameChildForItsOriginalSave()
    {
        var host = new Host(); Task? opening = null; Task? command = null; Exception? first = null;
        try
        {
            host.Initialization.Complete(); opening = host.Main.InitializeAsync(); await opening;
            Assert.True(host.Main.Navigate("profile")); host.Window.Width = 1100; host.Open();
            var shell = Assert.Single(host.Window.GetVisualDescendants().OfType<WorkspaceShell>());
            var hub = Assert.Single(shell.GetVisualDescendants().OfType<ProfileHubView>());
            var source = Assert.IsType<ProfileHubViewModel>(host.Main.CurrentModule);
            Assert.Same(source, hub.DataContext); Assert.Same(host.Main.Profile, source.Local);
            var placeholder = hub.LocalProfilePlaceholder;
            var expander = Assert.Single(placeholder.GetLogicalAncestors().OfType<Expander>());
            Assert.False(expander.IsExpanded);
            var local = Assert.Single(placeholder.GetLogicalDescendants().OfType<ProfileView>());
            Assert.Same(host.Main.Profile, local.DataContext);
            var save = local.FindControl<Button>("SaveProfile")!;
            var original = Assert.IsType<PresentationCommandSlot>(save.Command);
            Assert.False(original.CanExecute(null)); // Parent readiness never fabricates collapsed-child attachment.
            var parentAction = hub.FindControl<Button>("OpenWorkspaceAction")!;
            Assert.True(Assert.IsType<PresentationCommandSlot>(parentAction.Command).CanExecute(null));
            expander.IsExpanded = true; Settle(host.Window);
            Assert.Same(local, Assert.Single(placeholder.GetLogicalDescendants().OfType<ProfileView>()));
            Assert.Same(original, save.Command); Assert.True(save.IsEffectivelyVisible);
            var name = local.FindControl<TextBox>("NameField")!;
            name.Text = "Nested local profile change"; Settle(host.Window);
            Assert.Equal(name.Text, host.Main.Profile.DisplayName);
            Assert.True(save.IsEffectivelyEnabled); Assert.True(original.CanExecute(null));
            Assert.False(original.CanExecute(new object())); original.Execute(new object());
            Assert.Null(host.Main.Profile.LastSaveOperation);
            new ButtonAutomationPeer(save).Invoke(); Settle(host.Window);
            command = Assert.IsAssignableFrom<Task>(host.Main.Profile.SaveCommand.ExecutionTask); await command;
            var work = Assert.IsType<LocalProfileViewModel.ProfileSaveOperation>(host.Main.Profile.LastSaveOperation);
            Assert.True(work.ReturnObserved); Assert.True(work.ActualFullTask!.IsCompletedSuccessfully);
            Assert.Same(work.ActualReturnedValue, await work.ActualServiceTask!);
            Assert.Same(work.ActualReturnedValue, await work.OriginalServiceTask!);
            Assert.Equal("Nested local profile change", host.Main.Profile.SavedDisplayName);
            Assert.Same(command, host.Main.Profile.SaveCommand.ExecutionTask); Assert.False(host.Main.Profile.IsDirty);
            Assert.True(host.Main.Navigate("home")); Settle(host.Window);
            Assert.False(original.CanExecute(null));
            Assert.True(host.Main.Navigate("profile")); Settle(host.Window);
            var later = Assert.Single(shell.GetVisualDescendants().OfType<ProfileHubView>());
            Assert.NotSame(hub, later); host.Main.Profile.DisplayName = "Later retained local draft";
            original.Execute(null); Assert.Equal("Later retained local draft", host.Main.Profile.DisplayName);
            Assert.Same(work, host.Main.Profile.LastSaveOperation); Assert.Equal(0, host.Authorization.Calls);
        }
        catch (Exception error) { first = error; }
        finally
        {
            var failures = first is null ? new PresentationCleanup() : new PresentationCleanup(first);
            // Capture actual work even if Invoke/settlement asserted before the local task copy.
            var work = host.Main.Profile.LastSaveOperation;
            Task?[] tasks = [opening, command, host.Main.Profile.InitializeCommand.ExecutionTask,
                host.Main.Profile.SaveCommand.ExecutionTask, work?.ActualFullTask,
                work?.ActualServiceTask, work?.OriginalServiceTask];
            host.Initialization.Complete(); // Release the actual startup gate before every original join.
            var joined = new HashSet<Task>(ReferenceEqualityComparer.Instance);
            var observed = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
            if (first is not null) observed.Add(first);
            async Task Join(Task? task)
            {
                if (task is null || !joined.Add(task)) return;
                try { await task; }
                catch (Exception error)
                { if (observed.Add(error)) failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
            }
            foreach (var task in tasks) await Join(task);
            work ??= host.Main.Profile.LastSaveOperation;
            // The original worker can receive its service Task after the first capture.
            foreach (var task in new[] { work?.ActualFullTask, work?.ActualServiceTask, work?.OriginalServiceTask })
                await Join(task);
            host.CloseProfilePublication(failures); failures.ThrowIfFailed();
        }
    }

    [AvaloniaFact]
    public async Task AtlasReaderDisplaysSynonymsAndTheWholeStoredTaxonomyAttributionWithoutEditing()
    {
        using var host = new Host(); host.Initialization.Complete(); await host.Main.InitializeAsync();
        var mapping = new TaxonMappingDto("GBIF", "Catalogue of Life eXtended", "2026-09", "taxon-123", "https://example.org/taxa/123");
        host.Workspace.Atlas.Selected = new() { Id = Guid.NewGuid(), Kind = "knowledge", Title = "Water mint",
            Knowledge = new("species", "Mentha aquatica", ["water mint", "marsh mint"], "India", "monsoon", "freshwater", "household", "wild", "Reviewed names", [mapping]) };
        var view = new DocumentsView { DataContext = host.Workspace.Atlas };
        host.Window.Content = view; host.Open();
        var synonyms = view.FindControl<ItemsControl>("PublishedSynonyms")!;
        Assert.Equal(new[] { "water mint", "marsh mint" }, synonyms.Items.Cast<string>());
        var mappings = view.FindControl<ItemsControl>("PublishedTaxonomyMappings")!;
        Assert.Equal(mapping, Assert.Single(mappings.Items.Cast<TaxonMappingDto>()));
        var rendered = mappings.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text).ToArray();
        foreach (var value in new[] { mapping.Source, mapping.Dataset, mapping.Version, mapping.TaxonId, mapping.Url }) Assert.Contains(value, rendered);
        Assert.False(host.Workspace.Atlas.IsEditing);
        host.Workspace.Atlas.Selected = null; Settle(host.Window);
        Assert.Empty(synonyms.Items); Assert.Empty(mappings.Items); Assert.Equal(0, host.Authorization.Calls);
    }

    [AvaloniaFact]
    public async Task BloomReaderOrdersInstructionsShowsMaturityAndKeepsPrivateProjectIdsOutOfRenderedText()
    {
        using var host = new Host(); host.Initialization.Complete(); await host.Main.InitializeAsync();
        var project = Guid.NewGuid(); var media = new MediaDto { Id = Guid.NewGuid(), FileName = "Planting demonstration.mp4", ContentType = "video/mp4" };
        var first = new TutorialStepDto(1, "Prepare", "Prepare the water garden.", null);
        var second = new TutorialStepDto(2, "Plant", "Place the rooted plant gently.", media.Id);
        var document = new ContentDocumentDto { Id = Guid.NewGuid(), Kind = "showcase", Title = "Water garden tutorial", Media = [media],
            Showcase = new("video", "replicated", "https://example.org/project-source", project, [second, first]) };
        host.Workspace.Bloom.Documents.Add(document); host.Workspace.Bloom.Selected = document;
        Guid? opened = null; host.Workspace.Bloom.OpenLinkedProject = id => { opened = id; return Task.CompletedTask; };
        var view = new DocumentsView { DataContext = host.Workspace.Bloom };
        host.Window.Content = view; host.Window.Height = 1200; host.Open();
        var steps = view.FindControl<ListBox>("PublishedTutorialSteps")!;
        Assert.Equal(new[] { 1, 2 }, steps.Items.Cast<TutorialStepDto>().Select(step => step.Order));
        var rendered = view.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text).ToArray();
        Assert.Contains(first.Instructions, rendered); Assert.Contains(second.Instructions, rendered); Assert.Contains("Replicated", rendered);
        Assert.DoesNotContain(project.ToString("D"), rendered); Assert.False(host.Workspace.Bloom.IsEditing);
        steps.SelectedItem = second; Settle(host.Window); Assert.True(host.Workspace.Bloom.HasSelectedTutorialMedia);
        var mediaButton = Assert.Single(view.GetVisualDescendants().OfType<Button>(), button => ReferenceEquals(button.Command, host.Workspace.Bloom.PlayStepMediaCommand));
        Assert.Equal("Open selected step media", ControlAutomationPeer.CreatePeerForElement(mediaButton)!.GetName());
        var projectButton = Assert.Single(view.GetVisualDescendants().OfType<Button>(), button => ReferenceEquals(button.Command, host.Workspace.Bloom.OpenProjectCommand));
        var documentRows = Assert.Single(view.GetVisualDescendants().OfType<ListBox>(),
            rows => ReferenceEquals(rows.ItemsSource, host.Workspace.Bloom.Documents));
        Assert.Same(document, documentRows.SelectedItem); Assert.Same(document, host.Workspace.Bloom.Selected);
        Assert.True(host.Workspace.Bloom.HasSelectedConnectedProject); Assert.Null(projectButton.CommandParameter);
        Assert.True(projectButton.IsEffectivelyVisible); Assert.True(projectButton.IsEffectivelyEnabled);
        Assert.True(projectButton.Command!.CanExecute(projectButton.CommandParameter));
        Assert.Null(host.Workspace.Bloom.OpenProjectCommand.ExecutionTask);
        new ButtonAutomationPeer(projectButton).Invoke();
        var originalProject = Assert.IsAssignableFrom<Task>(host.Workspace.Bloom.OpenProjectCommand.ExecutionTask);
        await originalProject; Assert.True(originalProject.IsCompletedSuccessfully);
        Assert.Same(originalProject, host.Workspace.Bloom.OpenProjectCommand.ExecutionTask);
        Assert.Equal(project, opened);
        host.Workspace.Bloom.Selected = new() { Id = Guid.NewGuid(), Kind = "showcase", Title = "Another tutorial" }; Settle(host.Window);
        Assert.Empty(steps.Items); Assert.Null(host.Workspace.Bloom.SelectedTutorialStep); Assert.False(mediaButton.IsVisible);
        Assert.Equal(0, host.Authorization.Calls);
    }

    [AvaloniaFact]
    public async Task AtlasAndEditorialReadersBindSafeCorrectionCreditsAndAccessibleContinuation()
    {
        using var host = new Host(); host.Initialization.Complete(); await host.Main.InitializeAsync();
        var credit = new PublicationContributionDto(new("Community contributor", true, null), "Restricted quotation", 7, 8, false);
        host.Workspace.Atlas.Selected = new() { Id = Guid.NewGuid(), Kind = "knowledge", Revision = 9, Contributions = [credit], ContributionsNextCursor = "next" };
        var reader = new DocumentsView { DataContext = host.Workspace.Atlas };
        host.Window.Content = reader; host.Open();
        var readerCredits = reader.FindControl<ItemsControl>("PublishedContributions")!;
        Assert.Equal("", Assert.Single(readerCredits.Items.Cast<PublicationContributionDto>()).ChangeNote);
        Assert.DoesNotContain("Restricted quotation", readerCredits.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text));
        Assert.Contains(LocaleRules.IsolateDisplaySegment("Community contributor"), readerCredits.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text));
        var readerMore = Assert.Single(reader.GetVisualDescendants().OfType<Button>(), button => ReferenceEquals(button.Command, host.Workspace.Atlas.MoreContributionsCommand));
        Assert.True(readerMore.IsVisible); Assert.Equal("Load more correction credits", ControlAutomationPeer.CreatePeerForElement(readerMore)!.GetName());

        host.Workspace.Moderation.Selected = new ModerationRow(Guid.NewGuid(), "documents", 9, "Draft", "Body", "draft", ["approved", "rejected"])
        { Contributions = [credit], ContributionsNextCursor = "next" };
        var editorial = new ModerationView { DataContext = host.Workspace.Moderation };
        host.Window.Content = editorial; Settle(host.Window);
        var editorialCredits = editorial.FindControl<ItemsControl>("EditorialContributions")!;
        Assert.Equal("", Assert.Single(editorialCredits.Items.Cast<PublicationContributionDto>()).ChangeNote);
        Assert.DoesNotContain("Restricted quotation", editorialCredits.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text));
        Assert.Contains(LocaleRules.IsolateDisplaySegment("Community contributor"), editorialCredits.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text));
        var editorialMore = Assert.Single(editorial.GetVisualDescendants().OfType<Button>(), button => ReferenceEquals(button.Command, host.Workspace.Moderation.MoreContributionsCommand));
        Assert.True(editorialMore.IsVisible); Assert.Equal("Load more correction credits", ControlAutomationPeer.CreatePeerForElement(editorialMore)!.GetName());
        host.Workspace.Moderation.Selected = null; Settle(host.Window); Assert.Empty(editorialCredits.Items); Assert.False(editorialMore.IsVisible);
        Assert.Equal(0, host.Authorization.Calls);
    }

    [AvaloniaFact]
    public async Task WithheldAtlasProposalNeverBindsHeldTextButKeepsItsCancelControlAndMetadata()
    {
        using var host = new Host(); host.Initialization.Complete(); await host.Main.InitializeAsync();
        var input = new KnowledgeCorrectionInput(7, "Withheld title", "Withheld summary", "Withheld body", "en", [], [], new("species", "Mentha", [], "India", "", "", "", "", "Evidence", []));
        var proposal = new KnowledgeCorrectionProposalDto(Guid.NewGuid(), Guid.NewGuid(), 7, input, true,
            new("Community contributor", true, null), "proposed", 2, new('b', 64), DateTimeOffset.UtcNow, null, "Withheld review quote", null);
        host.Workspace.Atlas.Corrections.Add(proposal); host.Workspace.Atlas.SelectedCorrection = proposal;
        var view = new DocumentsView { DataContext = host.Workspace.Atlas };
        host.Window.Content = view; host.Open();
        var statuses = view.FindControl<ListBox>("MyKnowledgeCorrections")!;
        statuses.FindLogicalAncestorOfType<Expander>()!.IsExpanded = true; Settle(host.Window);
        var payload = view.FindControl<StackPanel>("SelectedCorrectionPayload")!;
        Assert.True(payload.IsVisible);
        var cancel = Assert.Single(view.GetVisualDescendants().OfType<Button>(), button => ReferenceEquals(button.Command, host.Workspace.Atlas.CancelCorrectionCommand));
        foreach (var value in new[] { proposal with { ContentAvailable = false }, proposal with { Content = null }, proposal with { Content = null, ContentAvailable = false } })
        {
            host.Workspace.Atlas.Corrections[0] = value; host.Workspace.Atlas.SelectedCorrection = value; Settle(host.Window);
            Assert.False(payload.IsVisible); Assert.True(cancel.IsVisible);
            Assert.Equal("Cancel this proposal", ControlAutomationPeer.CreatePeerForElement(cancel)!.GetName());
            var rendered = view.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text).ToArray();
            Assert.DoesNotContain("Withheld title", rendered); Assert.DoesNotContain("Withheld summary", rendered); Assert.DoesNotContain("Withheld body", rendered);
            Assert.DoesNotContain("Withheld review quote", rendered);
            Assert.Contains(value.PayloadSha256, rendered); Assert.False(host.Workspace.Atlas.IsEditing);
        }
        Assert.Equal(0, host.Authorization.Calls);
    }

    [AvaloniaFact]
    public async Task ProjectActionsExposeMeaningfulPeerNamesAndFollowResourceChangesWithoutChangingDrafts()
    {
        using var host = new Host();
        host.Initialization.Complete();
        await host.Main.InitializeAsync();
        host.Workspace.Local.ProjectTitle = "Accessible local project";
        await host.Workspace.Local.SaveProjectCommand.ExecuteAsync(null);
        host.Workspace.Local.ProjectDescription = "Retained local draft";
        host.Workspace.Local.EntryTitle = "Retained entry draft";
        host.Workspace.Projects.NewProjectCommand.Execute(null);
        host.Workspace.Projects.Name = "Retained connected draft";

        var local = new LocalWorkspaceView { DataContext = host.Workspace.Local };
        var connected = new CloudProjectsView { DataContext = host.Workspace.Projects };
        host.Window.Content = new StackPanel { Children = { local, connected } };
        host.Open();

        (Control View, System.Windows.Input.ICommand Command, string Resource, string Name)[] actions =
        [
            (local, host.Workspace.Local.OpenProjectCommand, "Text.ui.open.project", "Open project"),
            (local, host.Workspace.Local.NewProjectCommand, "Text.ui.new.project", "New project"),
            (local, host.Workspace.Local.SaveProjectCommand, "Text.ui.save.project", "Save project"),
            (local, host.Workspace.Local.DiscardProjectCommand, "Text.ui.discard.project.draft", "Discard project draft"),
            (local, host.Workspace.Local.EditEntryCommand, "Text.ui.edit.selected.entry", "Edit selected entry"),
            (local, host.Workspace.Local.NewEntryCommand, "Text.ui.new.entry", "New entry"),
            (local, host.Workspace.Local.SaveEntryCommand, "Text.ui.save.entry", "Save entry"),
            (local, host.Workspace.Local.DiscardEntryCommand, "Text.ui.discard.entry.draft", "Discard entry draft"),
            (connected, host.Workspace.Projects.RefreshCommand, "Text.ui.refresh.projects", "Refresh projects"),
            (connected, host.Workspace.Projects.NewProjectCommand, "Text.ui.new.connected.project", "New connected project"),
            (connected, host.Workspace.Projects.SaveCommand, "Text.ui.save.connected.project", "Save connected project"),
            (connected, host.Workspace.Projects.DiscardDraftCommand, "Text.ui.discard.editor.drafts", "Discard editor drafts")
        ];
        Assert.Equal(8, local.GetVisualDescendants().OfType<Button>().Count(button => button.Content is ActionLabel));
        Assert.Equal(4, connected.GetVisualDescendants().OfType<Button>().Count(button => button.Content is ActionLabel));
        foreach (var action in actions)
        {
            var button = action.View switch
            {
                LocalWorkspaceView localView => Assert.Single(localView.GetCommandTargetDeclarations(),
                    candidate => ReferenceEquals(candidate.ReadCommand(host.Workspace.Local), action.Command)).Target,
                CloudProjectsView cloudView => Assert.Single(cloudView.GetCommandTargetDeclarations(),
                    candidate => ReferenceEquals(candidate.ReadCommand(host.Workspace.Projects), action.Command)).Target,
                _ => Assert.Single(action.View.GetVisualDescendants().OfType<Button>(),
                    candidate => ReferenceEquals(candidate.Command, action.Command))
            };
            var label = Assert.IsType<ActionLabel>(button.Content);
            var peer = ControlAutomationPeer.CreatePeerForElement(button)!;
            Assert.Equal(action.Name, peer.GetName());
            Assert.Equal(action.Name, label.Label);

            var revisedName = "Updated " + action.Name;
            host.Window.Resources[action.Resource] = revisedName;
            Settle(host.Window);
            Assert.Equal(revisedName, peer.GetName());
            Assert.Equal(revisedName, label.Label);
        }
        Assert.Equal("Retained local draft", host.Workspace.Local.ProjectDescription);
        Assert.Equal("Retained entry draft", host.Workspace.Local.EntryTitle);
        Assert.Equal("Retained connected draft", host.Workspace.Projects.Name);
        Assert.Equal(0, host.Authorization.Calls);
    }

    [AvaloniaFact]
    public async Task ConnectedPhoneNavigationKeepsIndependentLocalDraftAndWorksWithoutAccountOrGateway()
    {
        using var host = new Host();
        host.Initialization.Complete(); await host.Main.InitializeAsync(); host.Open();
        var shell = host.Window.GetVisualDescendants().OfType<WorkspaceShell>().Single();
        var spatialShell = host.Window.GetVisualDescendants().OfType<Innvt.Framework.Avalonia.Controls.InnvtSpatialShell>().Single();
        Assert.Equal(new[] { "home", "community", "create", "explore", "profile" }, host.Main.CompactModules!.Select(item => item.Id));
        Assert.Equal(new[] { "stream", "grove", "bloom", "haven" }, spatialShell.PrimaryNavItems.Select(item => item.Id).ToArray());
        Assert.False(host.Workspace.Session.IsConfigured); Assert.False(host.Workspace.Session.IsSignedIn);
        host.Main.Navigate("workspace"); Settle(host.Window);
        host.Workspace.Local.ProjectTitle = "Account-free garden";
        host.Workspace.Local.ProjectDescription = "A private observation plan";
        foreach (var spatialId in new[] { "stream", "grove", "bloom", "haven" })
        {
            Assert.True(host.Main.OpenSpatialDestination(spatialId));
            Settle(host.Window);
            Assert.Equal("Account-free garden", host.Workspace.Local.ProjectTitle);
            Assert.Equal(spatialId, spatialShell.ActiveNavId);
        }
        host.Main.Navigate("workspace"); Settle(host.Window);
        await host.Workspace.Local.SaveProjectCommand.ExecuteAsync(null);
        Assert.Equal("Account-free garden", host.Workspace.Local.CurrentProject!.Title);
        Assert.False(host.Workspace.Local.HasProjectDraft); Assert.Equal(1, host.Local.Saves);
        Assert.Equal(0, host.Authorization.Calls);
        Assert.Same(host.Workspace.Grove, host.Main.Modules.Single(item => item.Id == "community").ViewModel);
        Assert.All(new[] { "bloom", "market", "haven", "atlas", "ask", "profile" }, id => Assert.Contains(host.Main.Modules, item => item.Id == id));

        // Follow the actual Explore shortcut to the same Ask owner.
        static void OriginalAskMark(Control action)
        {
            var mark = Assert.Single(action.GetVisualDescendants().OfType<Aquavelle.Presentation.Companion.CompanionView>(),
                candidate => candidate.IsEffectivelyVisible);
            Assert.False(mark.IsActive); Assert.True(mark.ReduceMotion);
            Assert.Single(mark.GetVisualDescendants().OfType<Aquavelle.Presentation.Companion.BrandMarkView>());
            Assert.DoesNotContain(action.GetVisualDescendants().OfType<Innvt.Framework.Avalonia.Controls.IconView>(),
                candidate => candidate.IsEffectivelyVisible);
        }
        host.Main.Navigate("explore"); Settle(host.Window);
        var hub = shell.GetVisualDescendants().OfType<FeatureHubView>().Single();
        var shortcuts = Assert.IsType<FeatureHubViewModel>(host.Main.CurrentModule).Shortcuts;
        var askShortcut = Assert.Single(shortcuts, shortcut => shortcut.UsesCompanionMark);
        var shortcutRow = Assert.Single(hub.GetVisualDescendants().OfType<FeatureShortcutView>(),
            candidate => ReferenceEquals(candidate.DataContext, askShortcut));
        var shortcutButton = shortcutRow.FindControl<Button>("OpenShortcutAction")!;
        Assert.IsType<PresentationCommandSlot>(shortcutButton.Command); Assert.Null(shortcutButton.CommandParameter);
        OriginalAskMark(shortcutButton);
        Assert.IsType<ButtonAutomationPeer>(ControlAutomationPeer.CreatePeerForElement(shortcutButton)).Invoke(); Settle(host.Window);
        Assert.Same(host.Workspace.Ask, host.Main.CurrentModule);

        host.Window.Width = 1440; Settle(host.Window);
        Assert.False(spatialShell.IsCompactLayout);
        spatialShell.AskAvaCommand!.Execute(null); Settle(host.Window);
        Assert.Same(host.Workspace.Ask, host.Main.CurrentModule);

        host.Main.OpenAssistantCommand.Execute(null); Settle(host.Window);
        var panel = shell.GetVisualDescendants().OfType<AssistantPanel>().Single();
        var askAction = Assert.Single(host.Main.Assistant.Actions, action => action.UsesCompanionMark);
        var ownedActionRow = Assert.Single(panel.GetVisualDescendants().OfType<AssistantActionRowView>(),
            candidate => ReferenceEquals(candidate.DataContext, askAction));
        var actionButton = ownedActionRow.FindControl<Button>("ExecuteAction")!;
        Assert.IsType<PresentationCommandSlot>(actionButton.Command);
        actionButton.BringIntoView(); Settle(host.Window); OriginalAskMark(actionButton);
        await askAction.ExecuteCommand.ExecuteAsync(null); Settle(host.Window);
        Assert.Same(host.Workspace.Ask, host.Main.CurrentModule);
        Assert.Equal("Account-free garden", host.Workspace.Local.CurrentProject!.Title);
        Assert.Equal(0, host.Authorization.Calls);
    }

    [AvaloniaFact]
    public async Task WelcomeIsStableAndOnlyWaitsForRealLocalInitializationThenRtlReflowsWithoutLosingDraft()
    {
        using var host = new Host(scale: 3);
        var opening = host.Main.InitializeAsync(); host.Open();
        Assert.True(host.Main.ShowWelcome); Assert.False(opening.IsCompleted);
        var welcome = host.Window.GetVisualDescendants().OfType<WelcomeView>().Single();
        var art = welcome.GetVisualDescendants().OfType<Image>().Single();
        var scene = host.Main.Welcome!.SceneUri;
        Assert.False(art.IsHitTestVisible); Assert.False(art.Focusable);
        Assert.InRange(art.MaxHeight, 106, 107); Assert.Equal(scene, host.Main.Welcome.SceneUri);
        host.Initialization.Complete(); await opening; Settle(host.Window);
        Assert.False(host.Main.ShowWelcome); Assert.False(welcome.IsEffectivelyVisible);
        host.Workspace.Local.ProjectTitle = "حديقة محلية";
        await host.Workspace.Locale.SaveAsync(new LocalePreferences(UiLanguage: "ar", ContentLanguage: "hi"));
        Settle(host.Window);
        var shell = host.Window.GetVisualDescendants().OfType<WorkspaceShell>().Single();
        Assert.Equal(Avalonia.Media.FlowDirection.LeftToRight, shell.FlowDirection);
        Assert.Equal("hi", host.Workspace.Locale.Preferences.ContentLanguage);
        Assert.Contains("fallback", host.Workspace.Locale.Quality, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("حديقة محلية", host.Workspace.Local.ProjectTitle);
        var rtlPack = new Aquavelle.Platform.Contracts.LocalePack
        {
            Manifest = new() { PackId = "fixture-ar", Target = "app", LanguageTag = "ar", ReferenceCatalogSha256 = host.Workspace.Locale.OriginalCatalogSha256,
                Publisher = "Test fixture", Quality = "machine-preview", LicenseSpdx = "MPL-2.0", LicenseText = "Test fixture licence", PluralRules = [] },
            Messages = new() { ["home"] = "الرئيسية" }
        };
        using var packInput = new MemoryStream(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(rtlPack, Aquavelle.Platform.Contracts.PlatformJsonContext.Default.LocalePack));
        await host.Workspace.Locale.ImportPackAsync(packInput, TestContext.Current.CancellationToken);
        Settle(host.Window);
        Assert.Equal(Avalonia.Media.FlowDirection.RightToLeft, shell.FlowDirection);
        Assert.Equal("حديقة محلية", host.Workspace.Local.ProjectTitle);
        Assert.Equal(scene, host.Main.Welcome.SceneUri);
        Assert.Equal(0, host.Authorization.Calls);
    }

    [AvaloniaFact]
    public async Task OldViewDetachCannotClearANewerHostOrStopItsSharedWorkspacePlayback()
    {
        using var host = new Host();
        host.Initialization.Complete();
        await host.Main.InitializeAsync();
        host.Open();
        host.Workspace.Local.ProjectTitle = "Retained through activity recreation";
        Assert.Same(host.Window, NativeHost.TopLevel);
        var successor = new Window
        {
            Content = new MainView(host.Main), Width = 390, Height = 780
        };
        try
        {
            successor.Show(); Settle(successor);
            Assert.Same(successor, NativeHost.TopLevel);
            var closes = host.Player.CloseCalls;

            // A predecessor activity can detach after its replacement has already attached.
            host.Window.Content = null; Settle(host.Window);
            Assert.Same(successor, NativeHost.TopLevel);
            Assert.Equal(closes, host.Player.CloseCalls);
            Assert.Equal("Retained through activity recreation", host.Workspace.Local.ProjectTitle);

            // Detaching the actual current view still releases its host and playback.
            successor.Content = null; Settle(successor);
            Assert.Null(NativeHost.TopLevel);
            Assert.Equal(closes + 1, host.Player.CloseCalls);
            Assert.Equal("Retained through activity recreation", host.Workspace.Local.ProjectTitle);
            Assert.Equal(0, host.Authorization.Calls);
        }
        finally { successor.Close(); }
    }

    [AvaloniaFact]
    public async Task RealBusyStatusSurvivesLoadingReducedMotionAndInactiveHostUntilLocalInitializationCompletes()
    {
        using var host = new Host();
        var preferenceLoad = new TaskCompletionSource<PresentationPreferences>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Preferences.Load = preferenceLoad.Task;
        var appearance = host.Main.Appearance.InitializeAsync();
        var local = host.Main.Profile.InitializeCommand.ExecuteAsync(null);
        try
        {
            host.Open();
            var welcome = host.Window.GetVisualDescendants().OfType<WelcomeView>().Single();
            var progress = Assert.Single(welcome.GetVisualDescendants().OfType<ProgressBar>());
            var busy = Assert.IsType<Border>(progress.Parent);
            var status = Assert.Single(welcome.GetVisualDescendants().OfType<Innvt.Framework.Avalonia.Controls.LiveTextBlock>());
            Assert.True(host.Main.Appearance.IsLoading); Assert.False(local.IsCompleted);
            Assert.True(busy.IsVisible); Assert.True(status.IsEffectivelyVisible);
            Assert.Equal(host.Main.Profile.StatusMessage, status.Text);
            Assert.DoesNotContain("innvt-motion-enabled", host.Window.Classes);
            Assert.False(progress.IsVisible); Assert.False(progress.IsIndeterminate);

            preferenceLoad.SetResult(new PresentationPreferences());
            await appearance; Settle(host.Window);
            Assert.False(host.Main.Appearance.IsLoading); Assert.False(local.IsCompleted);
            Assert.Contains("innvt-motion-enabled", host.Window.Classes);
            Assert.True(progress.IsEffectivelyVisible); Assert.True(progress.IsIndeterminate);

            host.Main.Appearance.ReduceMotion = true; Settle(host.Window);
            Assert.DoesNotContain("innvt-motion-enabled", host.Window.Classes);
            Assert.False(progress.IsVisible); Assert.False(progress.IsIndeterminate);
            Assert.True(busy.IsVisible); Assert.True(status.IsEffectivelyVisible);
            Assert.Equal(host.Main.Profile.StatusMessage, status.Text);

            host.Main.Appearance.ReduceMotion = false; Settle(host.Window);
            Assert.Contains("innvt-motion-enabled", host.Window.Classes);
            host.Environment.SetActive(false); Settle(host.Window);
            Assert.DoesNotContain("innvt-motion-enabled", host.Window.Classes);
            Assert.False(progress.IsVisible); Assert.False(progress.IsIndeterminate);
            Assert.True(status.IsEffectivelyVisible);
            host.Environment.SetActive(true); Settle(host.Window);
            Assert.Contains("innvt-motion-enabled", host.Window.Classes);
            Assert.True(progress.IsEffectivelyVisible); Assert.True(progress.IsIndeterminate);

            host.Initialization.Complete(); await local; Settle(host.Window);
            Assert.False(busy.IsVisible); Assert.False(progress.IsEffectivelyVisible);
            Assert.Equal(0, host.Authorization.Calls);
        }
        finally
        {
            preferenceLoad.TrySetResult(new PresentationPreferences());
            host.Initialization.Complete();
            await Task.WhenAll(appearance, local);
        }
    }

    [AvaloniaFact]
    public async Task ForeignPositiveMotionClassAndOtherHostClassesRemainOwnedOutsideTheShell()
    {
        using var host = new Host();
        host.Window.Classes.Add("innvt-motion-enabled");
        host.Window.Classes.Add("external-host-marker");
        host.Initialization.Complete(); await host.Main.InitializeAsync(); host.Open();
        host.Main.Navigate("home"); Settle(host.Window);
        var home = host.Window.GetVisualDescendants().OfType<Aquavelle.UI.Features.Home.HomeView>().Single();
        var status = Assert.Single(home.GetVisualDescendants().OfType<Innvt.Framework.Avalonia.Controls.LiveTextBlock>(), candidate => ReferenceEquals(candidate.DataContext, home.DataContext));
        Assert.True(status.IsEffectivelyVisible); Assert.Equal(host.Main.Profile.StatusMessage, status.Text);

        // This shell refuses the existing class lease; it does not reinterpret another publisher's permission.
        host.Main.Appearance.ReduceMotion = true; host.Environment.SetActive(false); Settle(host.Window);
        Assert.Contains("innvt-motion-enabled", host.Window.Classes);
        Assert.Contains("external-host-marker", host.Window.Classes);
        Assert.True(status.IsEffectivelyVisible); Assert.Equal(host.Main.Profile.StatusMessage, status.Text);
        host.Window.Content = null; Settle(host.Window);
        Assert.Contains("innvt-motion-enabled", host.Window.Classes);
        Assert.Contains("external-host-marker", host.Window.Classes);
        host.Main.Appearance.ReduceMotion = false; host.Environment.SetActive(true); Settle(host.Window);
        Assert.Contains("innvt-motion-enabled", host.Window.Classes);
        Assert.Contains("external-host-marker", host.Window.Classes);
        Assert.Equal(0, host.Authorization.Calls);
    }

    [AvaloniaFact]
    public async Task ReentrantRegrantDuringMotionClassRemovalRemainsOwnedUntilDetach()
    {
        using var host = new Host();
        host.Initialization.Complete(); await host.Main.InitializeAsync(); host.Open();
        host.Window.Classes.Add("external-host-marker");
        Assert.Contains("innvt-motion-enabled", host.Window.Classes);
        var regranted = false;
        NotifyCollectionChangedEventHandler regrant = (_, change) =>
        {
            if (regranted || change.Action != NotifyCollectionChangedAction.Remove
                || change.OldItems is null || !change.OldItems.Cast<string>().Contains("innvt-motion-enabled")) return;
            regranted = true;
            host.Main.Appearance.ReduceMotion = false;
        };
        host.Window.Classes.CollectionChanged += regrant;
        try
        {
            host.Main.Appearance.ReduceMotion = true; Settle(host.Window);
            Assert.True(regranted); Assert.False(host.Main.Appearance.ReduceMotion);
            Assert.Contains("innvt-motion-enabled", host.Window.Classes);
            Assert.Contains("external-host-marker", host.Window.Classes);
            host.Window.Content = null; Settle(host.Window);
            Assert.DoesNotContain("innvt-motion-enabled", host.Window.Classes);
            Assert.Contains("external-host-marker", host.Window.Classes);
            Assert.Equal(0, host.Authorization.Calls);
        }
        finally { host.Window.Classes.CollectionChanged -= regrant; }
    }

    [AvaloniaFact]
    public async Task DetachedPredecessorCannotRevokeOrRepublishTheSuccessorLoadingClass()
    {
        using var host = new Host();
        host.Initialization.Complete(); await host.Main.InitializeAsync(); host.Open();
        var successor = new Window
        {
            Content = new MainView(host.Main), Width = 390, Height = 780
        };
        successor.Classes.Add("external-host-marker");
        try
        {
            successor.Show(); Settle(successor);
            Assert.Contains("innvt-motion-enabled", successor.Classes);
            host.Window.Content = null; Settle(host.Window); Settle(successor);
            Assert.DoesNotContain("innvt-motion-enabled", host.Window.Classes);
            Assert.Contains("innvt-motion-enabled", successor.Classes);

            host.Main.Appearance.ReduceMotion = true; Settle(successor); Settle(host.Window);
            Assert.DoesNotContain("innvt-motion-enabled", successor.Classes);
            Assert.DoesNotContain("innvt-motion-enabled", host.Window.Classes);
            host.Main.Appearance.ReduceMotion = false; Settle(successor); Settle(host.Window);
            Assert.Contains("innvt-motion-enabled", successor.Classes);
            Assert.DoesNotContain("innvt-motion-enabled", host.Window.Classes);
            successor.Content = null; Settle(successor);
            Assert.DoesNotContain("innvt-motion-enabled", successor.Classes);
            Assert.Contains("external-host-marker", successor.Classes);
            Assert.Equal(0, host.Authorization.Calls);
        }
        finally { successor.Close(); }
    }

    private static FormRecoverySession<LanguageRawForm>.OwnedInputStamp LanguageLayoutStamp(LanguageViewModel editor)
    {
        Assert.True(editor.FormRecovery.TryGetOwnedInputStamp(out var stamp)); return stamp!;
    }
    private static void AssertLanguageLayoutRaw(LanguageViewModel editor, Action<LanguageRawForm> assertion)
    {
        var reader = new object(); var recovery = editor.FormRecovery;
        Assert.True(recovery.TryBorrowCurrentSnapshot(editor, reader, out var borrow));
        try { assertion(borrow!.Snapshot.ImmutablePayload.ImmutableRawInput); }
        catch (Exception error)
        {
            try { recovery.RecordSnapshotBorrowFailure(borrow!, reader, error); }
            catch (Exception bookkeeping) { throw new AggregateException(error, bookkeeping); }
            throw;
        }
        Assert.True(recovery.TryReturnSnapshotBorrow(borrow!, editor, reader));
    }

    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task InitialLocaleRefreshCommitsTheWholeSavedTupleBeforeAnyEditorObserver(bool saved, bool laterEdit)
    {
        var a = new LocalePreferences(UiLanguage: "fr", ContentLanguage: "ta", FormattingCulture: "en-GB",
            CountryCode: "GB", Currency: "GBP", TimeZone: "UTC", UnitSystem: "imperial");
        using var host = new Host(localeFactory: path =>
        {
            if (saved) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllBytes(path,
                System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(a, LocaleJsonContext.Default.LocalePreferences)); }
            return new AppLocaleService(path);
        });
        var editor = host.Workspace.Language; var expected = saved ? a : new LocalePreferences(); var notifications = 0;
        editor.PropertyChanging += (_, args) =>
        {
            if (args.PropertyName != nameof(LanguageViewModel.UiLanguage)) return;
            notifications++;
            Assert.Equal(expected.UiLanguage, editor.UiLanguage); Assert.Equal(expected.ContentLanguage, editor.ContentLanguage);
            Assert.Equal(expected.FormattingCulture, editor.FormattingCulture); Assert.Equal(expected.CountryCode, editor.CountryCode);
            Assert.Equal(expected.Currency, editor.Currency); Assert.Equal(expected.TimeZone, editor.TimeZone); Assert.Equal(expected.UnitSystem, editor.UnitSystem);
            if (laterEdit) editor.Currency = "USD";
        };
        host.Initialization.Complete(); var actual = host.Main.InitializeAsync(); await actual;
        var operation = host.Workspace.Locale.LastInitialization!;
        Assert.True(operation.ApplicationCompleted); Assert.Equal(1, notifications);
        Assert.Equal(laterEdit ? "USD" : expected.Currency, editor.Currency); Assert.Equal(laterEdit, editor.IsDirty);
        Assert.False(host.Main.ShowWelcome); Assert.Equal(0, host.Authorization.Calls);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProfileInitializationCallbackRawInputAndABAAreNotOldLocaleCompletionAuthority(bool aba)
    {
        var ct = TestContext.Current.CancellationToken; var a = new LocalePreferences(UiLanguage: "fr", Currency: "EUR");
        var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(a, LocaleJsonContext.Default.LocalePreferences);
        var stream = new InitialLayoutRead(bytes); using var host = new Host(localeFactory: path =>
        { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllBytes(path, bytes); return new AppLocaleService(path, _ => stream); });
        var editor = host.Workspace.Language; var originalFrame = LanguageLayoutStamp(editor);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var changed = false;
        host.Main.Profile.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(host.Main.Profile.IsInitializing) && host.Main.Profile.IsInitializing && !changed)
            { changed = true; editor.Currency = "USD"; if (aba) editor.Currency = "INR"; }
            if (args.PropertyName == nameof(host.Main.Profile.IsReady) && host.Main.Profile.IsReady) ready.TrySetResult();
        };
        host.Initialization.Complete(); var actual = host.Main.InitializeAsync(); Exception? first = null;
        try
        {
            await stream.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), ct); await ready.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
            var raw = LanguageLayoutStamp(editor); Assert.NotSame(originalFrame, raw); Assert.False(host.Main.ShowWelcome);
            stream.Release(); await actual;
            Assert.True(changed); Assert.True(host.Workspace.Locale.LastInitialization!.ApplicationCompleted);
            Assert.Equal("fr", host.Workspace.Locale.Preferences.UiLanguage); Assert.Equal("en", editor.UiLanguage);
            Assert.Equal(aba ? "INR" : "USD", editor.Currency); Assert.Same(raw, LanguageLayoutStamp(editor));
            AssertLanguageLayoutRaw(editor, value => { Assert.Equal("en", value.UiLanguage); Assert.Equal(aba ? "INR" : "USD", value.Currency); });
            Assert.Equal(0, host.Authorization.Calls);
        }
        catch (Exception error) { first = error; }
        finally { stream.Release(); var failures = new Innvt.Framework.Avalonia.Presentation.PresentationCleanup(first); await JoinInitialLayoutTask(actual, failures, first: first); failures.ThrowIfFailed(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OldInitialResultOrFaultCannotReplaceNewSavedBOrItsLaterRawC(bool readFails)
    {
        var ct = TestContext.Current.CancellationToken; var a = new LocalePreferences(UiLanguage: "fr");
        var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(a, LocaleJsonContext.Default.LocalePreferences);
        var original = readFails ? new IOException("old Main locale producer") : null; var stream = new InitialLayoutRead(bytes, original);
        using var host = new Host(localeFactory: path =>
        { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllBytes(path, bytes); return new AppLocaleService(path, _ => stream); });
        host.Initialization.Complete(); var actual = host.Main.InitializeAsync(); Task? command = null; Exception? first = null;
        var editor = host.Workspace.Language; LocaleInitializationOperation? operation = null;
        try
        {
            await stream.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), ct); operation = host.Workspace.Locale.LastInitialization!;
            editor.UiLanguage = "de"; command = editor.SaveCommand.ExecuteAsync(null); await command;
            var receipt = editor.LastPreferenceSave!; var message = editor.Message; editor.Currency = "USD"; var raw = LanguageLayoutStamp(editor);
            stream.Release(); await actual;
            Assert.Same(command, receipt.CommandTask); Assert.True(receipt.FileCommitted); Assert.True(receipt.ApplicationCompleted);
            Assert.Equal("de", host.Workspace.Locale.Preferences.UiLanguage); Assert.Equal("de", editor.UiLanguage); Assert.Equal("USD", editor.Currency);
            Assert.Equal(message, editor.Message); Assert.Same(raw, LanguageLayoutStamp(editor)); Assert.Same(original, operation.FirstFailure);
            AssertLanguageLayoutRaw(editor, value => { Assert.Equal("de", value.UiLanguage); Assert.Equal("USD", value.Currency); });
            Assert.Equal(readFails, operation.ServiceTask!.IsFaulted); Assert.False(operation.ApplicationCompleted);
            Assert.Null(host.Workspace.Locale.PendingApplication); Assert.Equal(0, host.Authorization.Calls);
        }
        catch (Exception error) { first = error; }
        finally
        {
            stream.Release(); var failures = new Innvt.Framework.Avalonia.Presentation.PresentationCleanup(first);
            await JoinInitialLayoutTask(actual, failures, first: first); await JoinInitialLayoutTask(command, failures, first: first);
            // Main intentionally handles its local startup warning; the exact producer fault was observed there.
            await JoinInitialLayoutTask(operation?.ServiceTask, failures, original, first); failures.ThrowIfFailed();
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InitialWarningChangingCannotCommitOverItsOwnNewerRawOrSave(bool save)
    {
        var ct = TestContext.Current.CancellationToken; var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
            new LocalePreferences(), LocaleJsonContext.Default.LocalePreferences);
        var original = new IOException("original startup read"); var stream = new InitialLayoutRead(bytes, original);
        using var host = new Host(localeFactory: path =>
        { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllBytes(path, bytes); return new AppLocaleService(path, _ => stream); });
        var editor = host.Workspace.Language; var message = editor.Message; var entered = false; Task? command = null;
        editor.PropertyChanging += (_, args) =>
        {
            if (args.PropertyName != nameof(LanguageViewModel.Message) || entered) return;
            entered = true; editor.Currency = "USD";
            if (save) command = editor.SaveCommand.ExecuteAsync(null);
        };
        host.Initialization.Complete(); var actual = host.Main.InitializeAsync(); Exception? first = null;
        try
        {
            await stream.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), ct); stream.Release(); await actual; if (command is not null) await command;
            Assert.True(entered); Assert.Equal("USD", editor.Currency); Assert.Same(original, host.Workspace.Locale.LastInitialization!.FirstFailure);
            if (save) { Assert.True(editor.LastPreferenceSave!.FileCommitted); Assert.Same(command, editor.LastPreferenceSave.CommandTask); }
            else Assert.Equal(message, editor.Message);
            Assert.Equal(0, host.Authorization.Calls);
        }
        catch (Exception error) { first = error; }
        finally { stream.Release(); var failures = new Innvt.Framework.Avalonia.Presentation.PresentationCleanup(first); await JoinInitialLayoutTask(actual, failures, first: first); await JoinInitialLayoutTask(command, failures, first: first); failures.ThrowIfFailed(); }
    }

    [AvaloniaFact]
    public async Task EqualRepeatedStartupWarningPreservesGeneratedMessageSuppression()
    {
        var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new LocalePreferences(), LocaleJsonContext.Default.LocalePreferences);
        using var host = new Host(localeFactory: path =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllBytes(path, bytes);
            return new AppLocaleService(path, _ => { var stream = new InitialLayoutRead(bytes, new IOException("repeated initial read")); stream.Release(); return stream; });
        });
        host.Initialization.Complete(); await host.Main.InitializeAsync(); var editor = host.Workspace.Language;
        var message = editor.Message; var changing = 0; var changed = 0;
        editor.PropertyChanging += (_, args) => { if (args.PropertyName == nameof(LanguageViewModel.Message)) changing++; };
        editor.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(LanguageViewModel.Message)) changed++; };
        await host.Main.InitializeAsync(); Assert.Equal(message, editor.Message); Assert.Equal(0, changing); Assert.Equal(0, changed);
        Assert.Null(editor.LastPreferenceSave); Assert.Equal(0, host.Authorization.Calls);
    }

    [AvaloniaFact]
    public async Task ShutdownRetainsTheOriginalPendingLocaleTaskWithoutReloadingClosedInput()
    {
        var ct = TestContext.Current.CancellationToken; var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
            new LocalePreferences(UiLanguage: "fr"), LocaleJsonContext.Default.LocalePreferences);
        var stream = new InitialLayoutRead(bytes); using var host = new Host(localeFactory: path =>
        { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllBytes(path, bytes); return new AppLocaleService(path, _ => stream); });
        host.Initialization.Complete(); var actual = host.Main.InitializeAsync(); Task? stop = null; Exception? first = null;
        try
        {
            await stream.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), ct); var editor = host.Workspace.Language; editor.Currency = "USD";
            var raw = LanguageLayoutStamp(editor); var operation = host.Workspace.Locale.LastInitialization!;
            stop = host.Main.PrepareShutdownAsync(); Assert.False(stop.IsCompleted);
            stream.Release(); await actual; await stop;
            Assert.Same(operation, host.Workspace.Locale.LastInitialization); Assert.True(operation.ServiceTask!.IsCompletedSuccessfully);
            Assert.Equal("USD", editor.Currency); Assert.Same(raw, LanguageLayoutStamp(editor)); Assert.Equal(0, host.Authorization.Calls);
            AssertLanguageLayoutRaw(editor, value => Assert.Equal("USD", value.Currency));
        }
        catch (Exception error) { first = error; }
        finally { stream.Release(); var failures = new Innvt.Framework.Avalonia.Presentation.PresentationCleanup(first); await JoinInitialLayoutTask(actual, failures, first: first); await JoinInitialLayoutTask(stop, failures, first: first); failures.ThrowIfFailed(); }
    }

    [AvaloniaFact]
    public async Task StartupWarningObserverFailureStillJoinsTheOriginalLocalProfileProducer()
    {
        var ct = TestContext.Current.CancellationToken; var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
            new LocalePreferences(), LocaleJsonContext.Default.LocalePreferences);
        var readError = new IOException("original initial read"); var warningError = new IOException("original warning observer");
        var stream = new InitialLayoutRead(bytes, readError); using var host = new Host(localeFactory: path =>
        { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllBytes(path, bytes); return new AppLocaleService(path, _ => stream); });
        var warningEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Workspace.Language.PropertyChanging += (_, args) =>
        { if (args.PropertyName == nameof(LanguageViewModel.Message)) { warningEntered.TrySetResult(); throw warningError; } };
        var actual = host.Main.InitializeAsync(); Exception? first = null; Exception? observed = null;
        try
        {
            await stream.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), ct); stream.Release();
            await warningEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
            Assert.False(actual.IsCompleted); // The actual local producer is deliberately still pending.
            Assert.False(host.Main.Profile.IsReady); host.Initialization.Complete();
            observed = await Assert.ThrowsAsync<IOException>(() => actual); Assert.Same(warningError, observed);
            Assert.True(host.Main.Profile.IsReady); Assert.Same(readError, host.Workspace.Locale.LastInitialization!.FirstFailure);
            Assert.Equal(0, host.Authorization.Calls);
        }
        catch (Exception error) { first = error; }
        finally
        {
            stream.Release(); host.Initialization.Complete();
            var failures = new Innvt.Framework.Avalonia.Presentation.PresentationCleanup(first);
            await JoinInitialLayoutTask(actual, failures, observed, first);
            await JoinInitialLayoutTask(host.Main.Profile.InitializeCommand.ExecutionTask, failures, first: first);
            failures.ThrowIfFailed();
        }
    }

    private sealed class InitialLayoutRead(byte[] bytes, Exception? failure = null) : MemoryStream(bytes)
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal void Release() => _release.TrySetResult();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            Entered.TrySetResult(); await _release.Task.WaitAsync(ct);
            if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            return await base.ReadAsync(buffer, ct);
        }
    }
    private static async Task JoinInitialLayoutTask(Task? task, Innvt.Framework.Avalonia.Presentation.PresentationCleanup failures, Exception? observed = null, Exception? first = null)
    {
        if (task is null) return;
        try { await task; }
        catch (Exception error) { if (!ReferenceEquals(error, observed) && !ReferenceEquals(error, first)) failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
    }

    [AvaloniaFact]
    public async Task LocalActionRowsRetireBeforeSearchWithoutReplacingThePanelSearchOrCurrentModule()
    {
        using var host = new Host(); host.Initialization.Complete(); await host.Main.InitializeAsync(); host.Open();
        host.Main.OpenAssistantCommand.Execute(null); Settle(host.Window);
        var panel = Assert.Single(host.Window.GetVisualDescendants().OfType<AssistantPanel>());
        var source = host.Main.Assistant; var search = panel.FindControl<TextBox>("ActionSearch")!; var cancel = panel.FindControl<Button>("CancelLocalAction")!;
        var cancelSlot = Assert.IsType<PresentationCommandSlot>(cancel.Command);
        var home = Assert.Single(host.Window.GetVisualDescendants().OfType<HomeView>());
        var oldRow = panel.GetVisualDescendants().OfType<AssistantActionRowView>()
            .First(row => ((AssistantActionViewModel)row.DataContext!).IsAvailable);
        var oldSlot = Assert.IsType<PresentationCommandSlot>(oldRow.FindControl<Button>("ExecuteAction")!.Command);
        Assert.True(oldSlot.CanExecute(null)); search.Focus();
        var raw = "e\u0301 🇮🇳";
        search.Text = raw; Settle(host.Window);
        Assert.Equal(raw, source.SearchText); Assert.Equal(raw, search.Text);
        Assert.Same(panel, Assert.Single(host.Window.GetVisualDescendants().OfType<AssistantPanel>()));
        Assert.Same(search, panel.FindControl<TextBox>("ActionSearch")!); Assert.Same(cancel, panel.FindControl<Button>("CancelLocalAction")!);
        Assert.Same(cancelSlot, cancel.Command);
        Assert.Same(home, Assert.Single(host.Window.GetVisualDescendants().OfType<HomeView>()));
        Assert.False(oldSlot.CanExecute(null)); Assert.Null(oldRow.DataContext);
        source.SearchText = string.Empty; Settle(host.Window);
        Assert.NotEmpty(panel.GetVisualDescendants().OfType<AssistantActionRowView>());
        Assert.All(panel.GetVisualDescendants().OfType<AssistantActionRowView>(), row =>
        { Assert.IsType<PresentationCommandSlot>(row.FindControl<Button>("ExecuteAction")!.Command); Assert.Null(row.FindControl<Button>("ExecuteAction")!.CommandParameter); });
        source.SealInteractiveAdmission(); Assert.False(oldSlot.CanExecute(null));
        Assert.Equal(0, host.Authorization.Calls);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OriginalSearchEntryClosesRowsBeforeAnEarlierObserverCanPublishBOrABA(bool aba)
    {
        using var host = new Host(); host.Initialization.Complete(); await host.Main.InitializeAsync();
        var source = host.Main.Assistant;
        PresentationCommandSlot? retained = null; var armed = false;
        IReadOnlyList<AssistantActionViewModel>? latest = null;
        System.ComponentModel.PropertyChangingEventHandler earlier = (_, args) =>
        {
            if (!armed || args.PropertyName != nameof(source.SearchText)) return;
            armed = false;
            Assert.NotNull(retained); Assert.False(retained.CanExecute(null)); retained.Execute(null);
            source.SearchText = "newer exact query";
            if (aba) source.SearchText = string.Empty;
            latest = source.Actions;
        };
        source.PropertyChanging += earlier; // Registered before the visual publisher; no multicast-order ownership.
        try
        {
            host.Open(); host.Main.OpenAssistantCommand.Execute(null); Settle(host.Window);
            var panel = Assert.Single(host.Window.GetVisualDescendants().OfType<AssistantPanel>());
            var row = panel.GetVisualDescendants().OfType<AssistantActionRowView>()
                .First(current => ((AssistantActionViewModel)current.DataContext!).IsAvailable);
            retained = Assert.IsType<PresentationCommandSlot>(row.FindControl<Button>("ExecuteAction")!.Command);
            Assert.True(retained.CanExecute(null)); armed = true;
            source.SearchText = "older candidate"; Settle(host.Window);
            Assert.False(armed); Assert.Equal(aba ? string.Empty : "newer exact query", source.SearchText);
            Assert.Same(latest, source.Actions); Assert.False(retained.CanExecute(null));
            Assert.Same(panel, Assert.Single(host.Window.GetVisualDescendants().OfType<AssistantPanel>()));
        }
        finally { source.PropertyChanging -= earlier; }
    }

    [AvaloniaFact]
    public async Task RemovingAnOwnedActionRowKeepsTheSameOriginalTaskUntilItsActualServiceReturns()
    {
        using var host = new Host(); host.Initialization.Complete(); await host.Main.InitializeAsync(); host.Open();
        host.Main.OpenAssistantCommand.Execute(null); Settle(host.Window);
        var service = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var original = new AsyncRelayCommand(() => { calls++; return service.Task; });
        var source = host.Main.Assistant;
        Task? received = null;
        var failures = new PresentationCleanup();
        try
        {
            source.Actions = [new AssistantActionViewModel("Original held action", "Owned row", "Available", true, original, "check")];
            Settle(host.Window);
            var panel = Assert.Single(host.Window.GetVisualDescendants().OfType<AssistantPanel>());
            var row = Assert.Single(panel.GetVisualDescendants().OfType<AssistantActionRowView>());
            Assert.Same(original, Assert.IsType<AssistantActionViewModel>(row.DataContext).ExecuteCommand);
            var slot = Assert.IsType<PresentationCommandSlot>(row.FindControl<Button>("ExecuteAction")!.Command);
            Assert.True(slot.CanExecute(null)); new ButtonAutomationPeer(row.FindControl<Button>("ExecuteAction")!).Invoke();
            received = original.ExecutionTask;
            Assert.Equal(1, calls); Assert.Same(service.Task, received); Assert.False(received!.IsCompleted);
            source.Actions = Array.Empty<AssistantActionViewModel>(); Settle(host.Window);
            Assert.False(slot.CanExecute(null)); slot.Execute(null);
            Assert.Equal(1, calls); Assert.Same(received, original.ExecutionTask); Assert.False(received!.IsCompleted);
            Assert.Empty(panel.GetVisualDescendants().OfType<AssistantActionRowView>());
        }
        catch (Exception error) { failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
        finally
        {
            service.TrySetResult(); received ??= original.ExecutionTask;
            await JoinInitialLayoutTask(received, failures);
        }
        failures.ThrowIfFailed();
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnActionNoticeFaultRetiresItsRowsWithoutClosingANewerPublication(bool newer)
    {
        using var host = new Host(); host.Initialization.Complete(); await host.Main.InitializeAsync(); host.Open();
        host.Main.OpenAssistantCommand.Execute(null); Settle(host.Window);
        var source = host.Main.Assistant;
        var panel = Assert.Single(host.Window.GetVisualDescendants().OfType<AssistantPanel>());
        var original = new InvalidOperationException("original action notification fault");
        var command = new AsyncRelayCommand(() => Task.CompletedTask);
        PresentationCommandSlot? entered = null; PresentationCommandSlot? later = null;
        var armed = true;
        System.ComponentModel.PropertyChangedEventHandler changed = (_, args) =>
        {
            if (!armed || args.PropertyName != nameof(source.Actions)) return;
            armed = false;
            var row = Assert.Single(panel.GetVisualDescendants().OfType<AssistantActionRowView>());
            entered = Assert.IsType<PresentationCommandSlot>(row.FindControl<Button>("ExecuteAction")!.Command);
            if (newer)
            {
                source.Actions = [new AssistantActionViewModel("Newer exact action", "Newer row", "Available", true, command, "check")];
                row = Assert.Single(panel.GetVisualDescendants().OfType<AssistantActionRowView>());
                later = Assert.IsType<PresentationCommandSlot>(row.FindControl<Button>("ExecuteAction")!.Command);
            }
            throw original;
        };
        source.PropertyChanged += changed;
        try
        {
            Assert.Same(original, Assert.Throws<InvalidOperationException>(() =>
                source.Actions = [new AssistantActionViewModel("Original action", "Original row", "Available", true, command, "check")]));
            Assert.False(armed); Assert.NotNull(entered); Assert.False(entered.CanExecute(null));
            if (newer)
            {
                Assert.NotNull(later); Assert.Equal("Newer exact action", Assert.Single(source.Actions).Label);
                Assert.False(later.CanExecute(null)); // Build returned; actual layout has not completed this child yet.
                Settle(host.Window);
                Assert.True(later.CanExecute(null));
            }
            else Assert.Empty(panel.GetVisualDescendants().OfType<AssistantActionRowView>());
        }
        finally { source.PropertyChanged -= changed; }
    }

    [AvaloniaFact]
    public async Task NormalProfilePeopleFixedTargetsWaitForExpansionAndRetainTheOriginalReadCommand()
    {
        using var host = new Host(); host.Initialization.Complete(); await host.Main.InitializeAsync(); host.Open();
        Assert.True(host.Main.Navigate("profile")); Settle(host.Window);
        var hub = Assert.Single(host.Window.GetVisualDescendants().OfType<ProfileHubView>());
        var view = Assert.Single(hub.GetLogicalDescendants().OfType<PeopleView>());
        var source = host.Workspace.People;
        Assert.Same(source, view.DataContext);
        var target = view.FindControl<Button>("FindProfileAction")!;
        var slot = Assert.IsType<PresentationCommandSlot>(target.Command);
        Assert.Null(target.CommandParameter); Assert.False(slot.CanExecute(null));
        var section = target.GetLogicalAncestors().OfType<Expander>().First();
        section.IsExpanded = true; Settle(host.Window);
        Assert.True(slot.CanExecute(null));
        var original = source.FindProfileCommand; Task? actual = null; Exception? first = null;
        var failures = new PresentationCleanup();
        try
        {
            new ButtonAutomationPeer(target).Invoke(); actual = original.ExecutionTask;
            Assert.NotNull(actual); await actual;
            Assert.Same(actual, original.ExecutionTask); Assert.Equal(0, host.Authorization.Calls);
            // This offline fixture exercises the real request refusal; it grants no connected authority.
            Assert.False(string.IsNullOrWhiteSpace(source.Status));
            section.IsExpanded = false; Settle(host.Window); Assert.False(slot.CanExecute(null));
            Assert.True(host.Main.Navigate("home")); Settle(host.Window); slot.Execute(null);
            Assert.False(slot.CanExecute(null)); Assert.Null(view.DataContext); Assert.Equal(0, host.Authorization.Calls);
        }
        catch (Exception error) { first = error; failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
        finally { await JoinInitialLayoutTask(actual ?? original.ExecutionTask, failures, first: first); }
        failures.ThrowIfFailed();
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OriginalPeopleHostContextReplacementRetiresFixedTargetsWithoutReplayingTheModel(bool aba)
    {
        using var host = new Host(); host.Initialization.Complete(); await host.Main.InitializeAsync(); host.Open();
        Assert.True(host.Main.Navigate("profile")); Settle(host.Window);
        var hub = Assert.Single(host.Window.GetVisualDescendants().OfType<ProfileHubView>());
        var view = Assert.Single(hub.GetLogicalDescendants().OfType<PeopleView>());
        var source = host.Workspace.People;
        var privacy = Assert.Single(hub.GetLogicalDescendants().OfType<ConnectedContextHost>(),
            current => ReferenceEquals(current.Feature, source));
        var target = view.FindControl<Button>("DiscardProfileDraftAction")!;
        target.GetLogicalAncestors().OfType<Expander>().First().IsExpanded = true;
        source.IsEditingProfile = true; source.Bio = "Synthetic raw profile draft"; Settle(host.Window);
        var retained = Assert.IsType<PresentationCommandSlot>(target.Command);
        Assert.True(retained.CanExecute(null));
        privacy.DataContext = new object();
        if (aba) privacy.DataContext = source;
        Assert.False(retained.CanExecute(null)); retained.Execute(null);
        Assert.Equal("Synthetic raw profile draft", source.Bio);
        Assert.False(privacy.IsContextAdmitted); Assert.Equal(0, host.Authorization.Calls);
        // Foreign DC belongs to its actual setter; retirement neither clears it nor readmits on ABA.
        // Visual retirement does not discard the original live editor or acquire request authority.
        source.DiscardProfileDraftCommand.Execute(null);
        Assert.Equal(string.Empty, source.Bio);
        Assert.True(host.Main.Navigate("home")); Settle(host.Window);
        Assert.True(host.Main.Navigate("profile")); Settle(host.Window);
        var replacement = Assert.Single(host.Window.GetVisualDescendants().OfType<ProfileHubView>())
            .GetLogicalDescendants().OfType<PeopleView>().Single();
        Assert.NotSame(view, replacement); Assert.Same(source, replacement.DataContext);
        Assert.False(retained.CanExecute(null)); Assert.Equal(0, host.Authorization.Calls);
    }

    // R1020: actual original Main/ViewLocator fixed-target composition, not service authority. UNRUN.
    [AvaloniaFact]
    public async Task ContextHandoffRetiresOriginalMainTargetsAndUsesExistingReaderWithoutReplacingLocalOrPublicationDrafts()
    {
        using var host = new Host(); host.Initialization.Complete(); await host.Main.InitializeAsync();
        host.Workspace.Local.ProjectTitle = "Independent original local draft";
        var reference = new DiscussionContextReference(DiscussionContextKinds.BloomTutorial, Guid.NewGuid(), 7);
        var context = new PublishedDiscussionContextDto(reference, "Synthetic published tutorial", "en");
        var snapshot = new ContentDocumentDto { Id = reference.ResourceId, Revision = 7, Kind = "showcase", Title = context.Title,
            Language = "en", Visibility = "public", Status = "published", Showcase = new("tutorial", "idea", null, null, []) };
        host.Workspace.Bloom.Documents.Add(snapshot); host.Workspace.Bloom.Selected = snapshot;
        Assert.True(host.Main.Navigate("bloom")); host.Open();
        var reader = Assert.Single(host.Window.GetVisualDescendants().OfType<DocumentsView>());
        var original = Assert.IsType<PresentationCommandSlot>(reader.FindControl<Button>("DiscussSelectedAction")!.Command);
        // A synthetic already-validated snapshot enters the same real handoff; no API eligibility is asserted here.
        Assert.True(host.Workspace.Bloom.OfferDiscussionContext!(context, () => true)); Settle(host.Window);
        Assert.Same(host.Workspace.Grove, host.Main.CurrentModule); Assert.False(original.CanExecute(null));
        Assert.Equal(context, host.Workspace.Grove.DiscussionContext);
        var grove = Assert.Single(host.Window.GetVisualDescendants().OfType<Aquavelle.UI.Features.Community.CommunityView>());
        Assert.IsType<PresentationCommandSlot>(grove.FindControl<Button>("RemoveDiscussionContextAction")!.Command);
        Assert.IsType<PresentationCommandSlot>(grove.FindControl<Button>("OpenMessageContextAction")!.Command);
        var opened = snapshot with { Id = Guid.NewGuid(), Title = "Previously absent published tutorial", Body = "Exact received reader text" };
        Assert.DoesNotContain(host.Workspace.Bloom.Documents, row => row.Id == opened.Id);
        Assert.False(host.Workspace.Grove.OpenDiscussionDocument!(opened, () => false));
        Assert.Same(host.Workspace.Grove, host.Main.CurrentModule);
        Assert.True(host.Workspace.Grove.OpenDiscussionDocument!(opened, () => true)); Settle(host.Window);
        Assert.Same(host.Workspace.Bloom, host.Main.CurrentModule); Assert.Same(opened, host.Workspace.Bloom.Selected);
        var currentReader = Assert.Single(host.Window.GetVisualDescendants().OfType<DocumentsView>());
        var results = currentReader.GetVisualDescendants().OfType<ListBox>().Single(list => ReferenceEquals(list.ItemsSource, host.Workspace.Bloom.Documents));
        Assert.Same(opened, results.SelectedItem); Assert.Same(opened, Assert.Single(host.Workspace.Bloom.Documents, row => row.Id == opened.Id));
        Assert.Contains(currentReader.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == opened.Body);
        var refreshed = opened with { Title = "Same identity freshly received revision", Revision = opened.Revision + 1 };
        Assert.True(host.Workspace.Grove.OpenDiscussionDocument!(refreshed, () => true)); Settle(host.Window);
        currentReader = Assert.Single(host.Window.GetVisualDescendants().OfType<DocumentsView>());
        results = currentReader.GetVisualDescendants().OfType<ListBox>().Single(list => ReferenceEquals(list.ItemsSource, host.Workspace.Bloom.Documents));
        Assert.Same(refreshed, results.SelectedItem); Assert.Same(refreshed, host.Workspace.Bloom.Selected);
        Assert.Same(refreshed, Assert.Single(host.Workspace.Bloom.Documents, row => row.Id == opened.Id));
        host.Workspace.Bloom.NewDocument(); host.Workspace.Bloom.Title = "Retained original publication draft";
        Assert.False(host.Workspace.Grove.OpenDiscussionDocument!(refreshed, () => true));
        Assert.Equal("Retained original publication draft", host.Workspace.Bloom.Title);
        Assert.Equal("Independent original local draft", host.Workspace.Local.ProjectTitle); Assert.Equal(0, host.Authorization.Calls);
    }

    [AvaloniaFact]
    public async Task ContextReaderCollectionCallbackKeepsItsActualPrefixAndCannotReplaceANewerDraft()
    {
        using var host = new Host(); host.Initialization.Complete(); await host.Main.InitializeAsync();
        Assert.True(host.Main.Navigate("community")); host.Open();
        var editor = host.Workspace.Bloom; var rows = editor.Documents;
        var snapshot = new ContentDocumentDto { Id = Guid.NewGuid(), Revision = 7, Kind = "showcase", Title = "Admitted received tutorial",
            Language = "en", Visibility = "public", Status = "published", Showcase = new("tutorial", "idea", null, null, []) };
        var fired = false;
        NotifyCollectionChangedEventHandler changed = (_, _) =>
        {
            if (fired || !rows.Any(row => ReferenceEquals(row, snapshot))) return; fired = true;
            editor.NewDocument(); editor.Title = "Newer raw publication draft";
        };
        rows.CollectionChanged += changed;
        try
        {
            Assert.ThrowsAny<Exception>(() => host.Workspace.Grove.OpenDiscussionDocument!(snapshot, () => true));
            Settle(host.Window); Assert.True(fired); Assert.Same(rows, editor.Documents);
            Assert.Same(snapshot, Assert.Single(rows)); // Actual read-only collection prefix is not rolled back.
            Assert.Null(editor.Selected); Assert.True(editor.HasDraft); Assert.Equal("Newer raw publication draft", editor.Title);
            Assert.Same(host.Workspace.Grove, host.Main.CurrentModule); Assert.Equal(0, host.Authorization.Calls);
        }
        finally { rows.CollectionChanged -= changed; }
    }

    [AvaloniaFact]
    public async Task OriginalMountedModeControlsRetireTheOldVisitAndExposeDeliberateResumeWithoutIdentityActivation()
    {
        using var host = new Host(); host.Initialization.Complete(); await host.Main.InitializeAsync();
        var session = host.Workspace.Session;
        session.Gateway = "https://gateway.example/"; session.Issuer = "https://gateway.example";
        session.ClientId = "native"; session.RedirectUri = "http://127.0.0.1:54123/oauth/callback";
        await session.ConfigureCommand.ExecuteAsync(null); Assert.True(session.IsConfigured);
        Assert.True(host.Main.Navigate("profile")); host.Open();
        var originalView = Assert.Single(host.Window.GetVisualDescendants().OfType<CloudSessionView>());
        var local = originalView.FindControl<Button>("DisconnectAction")!;
        var oldSlot = Assert.IsType<PresentationCommandSlot>(local.Command);
        Assert.True(local.IsEffectivelyVisible); Assert.True(oldSlot.CanExecute(null));
        new ButtonAutomationPeer(local).Invoke(); await session.DisconnectCommand.ExecutionTask!; Settle(host.Window);
        Assert.True(session.IsLocalOnly); Assert.Null(session.Client); Assert.Equal(0, host.Authorization.Calls);
        var current = Assert.Single(host.Window.GetVisualDescendants().OfType<CloudSessionView>());
        Assert.NotSame(originalView, current); Assert.Null(originalView.DataContext); Assert.False(oldSlot.CanExecute(null));
        var receipt = session.LastConnectionMode; oldSlot.Execute(null); Assert.Same(receipt, session.LastConnectionMode);
        var connect = current.FindControl<Button>("ConnectAction")!; var forget = current.FindControl<Button>("ForgetSavedSignInAction")!;
        Assert.True(connect.IsEffectivelyVisible); Assert.True(forget.IsEffectivelyVisible);
        Assert.True(Assert.IsType<PresentationCommandSlot>(connect.Command).CanExecute(null));
        Assert.True(Assert.IsType<PresentationCommandSlot>(forget.Command).CanExecute(null));
        Assert.False(current.FindControl<Button>("SignInAction")!.IsEffectivelyVisible);
        session.ClientId = "Keep this newer connection draft";
        new ButtonAutomationPeer(connect).Invoke(); await session.ConnectCommand.ExecutionTask!; Settle(host.Window);
        Assert.Equal(0, host.Authorization.Calls); Assert.True(session.IsLocalOnly); Assert.Null(session.Client);
        Assert.Equal("Keep this newer connection draft", session.ClientId); Assert.True(session.HasConnectionDraft);
        Assert.NotNull(session.LastConnectionMode!.FirstFailure); Assert.False(session.LastConnectionMode.BlockCommitted);
    }

    [AvaloniaFact]
    public async Task LocalOnlyCreateHubKeepsIndependentLocalCreationButDoesNotCreateAnUnownedRemoteDraft()
    {
        using var host = new Host(); host.Initialization.Complete(); await host.Main.InitializeAsync();
        await host.Workspace.Session.DisconnectCommand.ExecuteAsync(null);
        Assert.True(host.Main.Navigate("create")); host.Open();
        var hub = Assert.IsType<FeatureHubViewModel>(host.Main.CurrentModule);
        hub.Shortcuts[2].OpenCommand.Execute(null); Settle(host.Window);
        Assert.Equal("profile", host.Main.SelectedModule!.Id); Assert.False(host.Workspace.Bloom.HasDraft);
        Assert.True(host.Main.Navigate("create")); Settle(host.Window);
        hub = Assert.IsType<FeatureHubViewModel>(host.Main.CurrentModule);
        hub.Shortcuts[1].OpenCommand.Execute(null); Settle(host.Window);
        Assert.Equal("workspace", host.Main.SelectedModule!.Id); Assert.Equal(0, host.Authorization.Calls);
        Assert.True(host.Workspace.Session.IsLocalOnly); Assert.False(host.Workspace.Bloom.HasDraft);
    }

    private static void Settle(Window window)
    { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); }
    private sealed class Host : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "Aquavelle-platform-layout-" + Guid.NewGuid().ToString("N"));
        public Initialization Initialization { get; } = new();
        public Authorization Authorization { get; } = new();
        public Local Local { get; } = new();
        public Playback Player { get; } = new();
        public ManualVisualEnvironment Environment { get; } = new();
        public Preferences Preferences { get; } = new();
        public PlatformWorkspace Workspace { get; }
        public MainViewModel Main { get; }
        public Window Window { get; }
        public Host(double scale = 1, Func<string, AppLocaleService>? localeFactory = null)
        {
            var localePath = Path.Combine(_directory, "language.json");
            var locale = localeFactory?.Invoke(localePath) ?? new AppLocaleService(localePath);
            var session = new CloudSessionViewModel(Authorization, Path.Combine(_directory, "gateway.json"));
            var files = new Files();
            Workspace = new(locale, session, Local, files, files, files, Player, new ConnectedDraftStore(new Secure(), Path.Combine(_directory, "drafts")));
            var profile = new Aquavelle.UI.Features.Profile.LocalProfileViewModel(new AppInfo(), Initialization, new Profiles(), new Accessibility(scale), NullLogger<Aquavelle.UI.Features.Profile.LocalProfileViewModel>.Instance);
            Main = new(profile, new AppearanceViewModel(Preferences, Environment), Workspace);
            Window = new() { Content = new MainView(Main), Width = 390, Height = 780 };
        }
        public void Open() { Window.Show(); Settle(Window); }
        internal void CloseProfilePublication(PresentationCleanup failures)
        {
            failures.Attempt(Window.Close); failures.Attempt(Main.Dispose);
            if (Directory.Exists(_directory)) failures.Attempt(() => Directory.Delete(_directory, true));
        }
        public void Dispose() { Window.Close(); Main.Dispose(); if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }
    }
    private sealed class Initialization : IDatabaseInitializationService
    { private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously); public void Complete() => _ready.TrySetResult(); public Task InitializeAsync(CancellationToken ct = default) => _ready.Task.WaitAsync(ct); }
    private sealed class Authorization : ICloudAuthorizationService
    {
        public int Calls { get; private set; }
        public Task<CloudSessionTokens?> RestoreAsync(CloudConnectionOptions options, CancellationToken ct = default) { Calls++; throw new InvalidOperationException("Offline layout must not invoke identity."); }
        public TaskCompletionSource<CloudSessionTokens>? SignInRelease { get; set; }
        public TaskCompletionSource SignInEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationToken SignInToken { get; private set; }
        public Task<CloudSessionTokens> SignInAsync(CloudConnectionOptions options, CancellationToken ct = default)
        {
            Calls++;
            if (SignInRelease is not { } original) throw new InvalidOperationException("Offline layout must not invoke identity.");
            SignInToken = ct; SignInEntered.TrySetResult(); return original.Task;
        }
        public Task<CloudSessionTokens> RefreshAsync(CloudConnectionOptions options, CloudSessionTokens tokens, CancellationToken ct = default) { Calls++; throw new InvalidOperationException("Offline layout must not invoke identity."); }
        public Task SignOutAsync(CloudConnectionOptions options, CloudSessionTokens? tokens, CancellationToken ct = default) { Calls++; throw new InvalidOperationException("Offline layout must not invoke identity."); }
    }
    private sealed class Local : ILocalWorkspaceService
    {
        public int Saves { get; private set; }
        public Task<IReadOnlyList<LocalProjectDto>> GetProjectsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<LocalProjectDto>>([]);
        public Task<LocalProjectDto> SaveProjectAsync(Guid? id, string title, string description, CancellationToken ct = default) { Saves++; return Task.FromResult(new LocalProjectDto(id ?? Guid.NewGuid(), title, description, DateTime.UtcNow, DateTime.UtcNow)); }
        public Task<IReadOnlyList<WorkspaceEntryDto>> GetEntriesAsync(Guid projectId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<WorkspaceEntryDto>>([]);
        public Task<WorkspaceEntryDto> SaveEntryAsync(Guid? id, Guid projectId, WorkspaceEntryKind kind, string title, string body, bool isCompleted, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteEntryAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteProjectAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<LocalAttachmentDto>> GetAttachmentsAsync(Guid entryId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<LocalAttachmentDto> AddAttachmentAsync(Guid entryId, string fileName, string contentType, Stream source, CancellationToken ct = default) => throw new NotSupportedException();
        public Task CopyAttachmentAsync(Guid attachmentId, Stream destination, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteAttachmentAsync(Guid attachmentId, CancellationToken ct = default) => throw new NotSupportedException();
    }
    private sealed class Files : ILocalAttachmentFiles, IWorkspaceArchiveFiles, IWorkspaceArchiveService
    {
        public Task<ChosenAttachment?> ChooseAttachmentAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<LocalAttachmentExportResult> SaveAttachmentAsync(string fileName, Stream completedContent, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkspaceArchiveExportResult> SaveExportAsync(Stream encryptedArchive, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Stream?> ChooseRestoreAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task ExportAsync(Stream destination, string password, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkspaceRestorePreview> PreviewRestoreAsync(Stream source, string password, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkspaceRestoreResult> RestoreAsync(WorkspaceRestorePreview preview, bool restorePreferences, CancellationToken ct = default) => throw new NotSupportedException();
    }
    private sealed class Secure : ISecureStorageService
    { public Task<string?> GetAsync(string key) => Task.FromResult<string?>(null); public Task SetAsync(string key, string value) => Task.CompletedTask; public Task<bool> RemoveAsync(string key) => Task.FromResult(true); }
    private sealed class Playback : IMediaPlayback
    {
        public int CloseCalls { get; private set; }
        public MediaPlaybackAvailability Availability => new(false, "Offline test");
        public Task OpenAsync(MediaPlaybackRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task PauseAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task CloseAsync(CancellationToken cancellationToken = default) { CloseCalls++; return Task.CompletedTask; }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
    private sealed class AppInfo : IAppInfoService { public AppStatusDto GetStatus() => new("Aquavelle", "0.2.0", "/temporary/aquavelle.db"); }
    private sealed class Accessibility(double scale) : IAccessibilityService { public double FontScale => scale; public event EventHandler? FontScaleChanged { add { } remove { } } }
    private sealed class Preferences : IPresentationPreferenceStore
    {
        public Task<PresentationPreferences>? Load { get; set; }
        public Task<PresentationPreferences> LoadAsync(CancellationToken ct = default) => Load ?? Task.FromResult(new PresentationPreferences());
        public Task SaveAsync(PresentationPreferences preferences, CancellationToken ct = default) => Task.CompletedTask;
    }
    private sealed class Profiles : ILocalProfileService
    { private readonly AppProfileDto _profile = new(Guid.NewGuid(), "Local user", Currency.INR, DateTime.UtcNow); public Task<AppProfileDto> GetAsync(CancellationToken ct = default) => Task.FromResult(_profile); public Task<AppProfileDto> SaveAsync(string displayName, Currency preferredCurrency, CancellationToken ct = default) => Task.FromResult(_profile with { DisplayName = displayName, PreferredCurrency = preferredCurrency }); }
}
