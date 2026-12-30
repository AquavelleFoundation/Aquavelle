// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Text.Json;
using Aquavelle.Assistant.Core;
using Aquavelle.Platform.Contracts;
using Aquavelle.Presentation.Assistant;
using Aquavelle.Presentation.Controls;
using Aquavelle.Presentation.Design;
using Aquavelle.Presentation.Preferences;
using Aquavelle.Presentation.Shell;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Content;
using Aquavelle.UI.Localization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Features.Connected;

public sealed partial class CloudSessionTests
{
    [AvaloniaFact]
    public async Task R984_DocumentsView_SecondaryDetailsStartsCollapsed_ExpandsOnValidation_KeepsSaveOutside_AndResets()
    {
        var clock = new Clock();
        var gateway = new Gateway();
        using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session);
        using var editor = ContentMemoryEditor(session, review, "showcase");

        editor.NewDocument();
        Assert.False(editor.IsSecondaryDetailsExpanded);

        var view = new DocumentsView { DataContext = editor };
        var window = new Window { Width = 1000, Height = 900, Content = new ScrollViewer { Content = view } };
        Exception? first = null;
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var secondaryExpander = view.FindControl<Expander>("SecondaryDetails");
            var saveButton = view.FindControl<Button>("SaveDraftAction");
            Assert.NotNull(secondaryExpander);
            Assert.NotNull(saveButton);
            Assert.False(secondaryExpander!.IsExpanded);
            // Primary Save action must stay outside the SecondaryDetails Expander.
            Assert.Null(saveButton!.FindAncestorOfType<Expander>());

            // Invalid secondary field (`InventionStage`) throws ArgumentException in BuildInput,
            // auto-expanding SecondaryDetails while preserving all raw edits.
            editor.Title = "Original primary title";
            editor.Summary = "Original primary summary";
            editor.Body = "Original primary body";
            editor.InventionStage = "unsupported-legacy";
            Assert.Equal("unsupported-legacy", editor.InventionStage);
            var saves = 0;
            gateway.Route = (_, _) => { saves++; return null; };

            await editor.SaveDraftCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(0, saves);
            Assert.True(editor.IsSecondaryDetailsExpanded);
            Assert.True(secondaryExpander.IsExpanded);
            Assert.Equal("Original primary title", editor.Title);
            Assert.Equal("unsupported-legacy", editor.InventionStage);

            // DiscardDraft and NewDocument reset SecondaryDetails back to collapsed.
            editor.DiscardDraftCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            Assert.False(editor.IsSecondaryDetailsExpanded);
            Assert.False(secondaryExpander.IsExpanded);

            editor.NewDocumentCommand.Execute(null);
            editor.IsSecondaryDetailsExpanded = true;
            Dispatcher.UIThread.RunJobs();
            Assert.True(secondaryExpander.IsExpanded);

            editor.NewDocumentCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            Assert.False(editor.IsSecondaryDetailsExpanded);
            Assert.False(secondaryExpander.IsExpanded);
        }
        catch (Exception error)
        {
            first = error;
        }
        finally
        {
            var cleanup = first is null ? new PresentationCleanup() : new PresentationCleanup(first);
            cleanup.Attempt(window.Close);
            cleanup.ThrowIfFailed();
        }
    }

    [AvaloniaTheory]
    [InlineData(390, 1)]
    [InlineData(390, 3)]
    [InlineData(520, 1)]
    [InlineData(640, 1)]
    [InlineData(1000, 1)]
    public async Task R984_DocumentsView_WorkspaceShell_SecondaryDetails_InvalidRequest_And_TryEditDraftReset(double width, double fontScale)
    {
        var clock = new Clock();
        var gateway = new Gateway();
        using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session);
        using var editor = ContentMemoryEditor(session, review, "showcase");

        editor.NewDocument();
        Assert.False(editor.IsSecondaryDetailsExpanded);

        var model = new DocumentsShellModel(editor, fontScale);
        var shell = new WorkspaceShell();
        var window = new Window { Width = width, Height = 900, Content = shell };
        Exception? first = null;
        try
        {
            shell.PublishSource(model, moduleViewFactory: Aquavelle.UI.ViewLocator.CreateOwnedModule);
            window.Show();
            SettleDocumentsLayout(window);

            var scroller = shell.FindControl<ScrollViewer>("ContentScroller")!;
            var view = shell.GetVisualDescendants().OfType<DocumentsView>().Single();
            Assert.Same(editor, view.DataContext);

            var secondaryExpander = view.FindControl<Expander>("SecondaryDetails")!;
            var saveButton = view.FindControl<Button>("SaveDraftAction")!;
            var reportButton = view.FindControl<Button>("ReportAction")!;
            Assert.Contains("primary", reportButton.Classes);
            Assert.False(secondaryExpander.IsExpanded);
            Assert.Null(saveButton.FindAncestorOfType<Expander>());
            Assert.True(view.Bounds.Width <= scroller.Viewport.Width + 1);
            AssertWithinHorizontalViewport(secondaryExpander, scroller);

            saveButton.BringIntoView();
            SettleDocumentsLayout(window);
            AssertWithinViewport(saveButton, scroller);

            // Server invalid_request PlatformApiException triggers RevealSecondaryDetailsForValidation
            // while preserving all primary and secondary raw edits.
            editor.Title = "Server validation primary title";
            editor.Summary = "Server validation primary summary";
            editor.Body = "Server validation primary body";
            editor.SourceTitle = "Server validation secondary source";
            gateway.Route = (request, _) =>
            {
                if (!request.RequestUri!.AbsolutePath.EndsWith("/documents", StringComparison.Ordinal)) return null;
                var problem = new PlatformProblem
                {
                    Status = 400,
                    Code = "invalid_request",
                    Title = "Invalid request",
                    Detail = "Secondary detail rejected by server"
                };
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    Content = new StringContent(
                        JsonSerializer.Serialize(problem, PlatformJsonContext.Default.PlatformProblem),
                        System.Text.Encoding.UTF8,
                        "application/problem+json")
                });
            };

            await editor.SaveDraftCommand.ExecuteAsync(null);
            SettleDocumentsLayout(window);

            Assert.True(editor.IsSecondaryDetailsExpanded);
            Assert.True(secondaryExpander.IsExpanded);
            Assert.Equal("Secondary detail rejected by server", editor.Status);
            Assert.Equal("Server validation primary title", editor.Title);
            Assert.Equal("Server validation primary summary", editor.Summary);
            Assert.Equal("Server validation primary body", editor.Body);
            Assert.Equal("Server validation secondary source", editor.SourceTitle);

            AssertWithinHorizontalViewport(secondaryExpander, scroller);
            var refreshProjects = view.FindControl<Button>("ProjectsRefreshAction")!;
            var clearProjectLink = view.FindControl<Button>("ClearProjectLinkAction")!;
            var addStep = view.FindControl<Button>("AddStepAction")!;
            AssertWithinHorizontalViewport(refreshProjects, scroller);
            AssertWithinHorizontalViewport(clearProjectLink, scroller);
            AssertWithinHorizontalViewport(addStep, scroller);
            AssertWithinHorizontalViewport(saveButton, scroller);

            addStep.BringIntoView();
            SettleDocumentsLayout(window);
            AssertWithinViewport(addStep, scroller);

            saveButton.BringIntoView();
            SettleDocumentsLayout(window);
            AssertWithinViewport(saveButton, scroller);

            // TryEditDraft -> LoadEditorCore resets IsSecondaryDetailsExpanded = false.
            editor.DiscardDraftCommand.Execute(null);
            SettleDocumentsLayout(window);
            Assert.False(editor.HasDraft);

            editor.IsSecondaryDetailsExpanded = true;
            SettleDocumentsLayout(window);
            Assert.True(editor.IsSecondaryDetailsExpanded);
            Assert.True(secondaryExpander.IsExpanded);

            var ownedDoc = new ContentDocumentDto
            {
                Id = Guid.NewGuid(),
                Revision = 3,
                OwnerProfileId = session.CurrentProfile!.Id,
                Kind = "showcase",
                Title = "Loaded showcase draft",
                Summary = "Loaded showcase summary",
                Body = "Loaded showcase body",
                Language = "en",
                Tags = [],
                Visibility = "private",
                Status = "draft",
                Sources = [],
                Showcase = new("article", "prototype", null, null, [])
            };
            Assert.True(editor.TryEditDraft(ownedDoc));
            SettleDocumentsLayout(window);
            Assert.False(editor.IsSecondaryDetailsExpanded);
            Assert.False(secondaryExpander.IsExpanded);
            Assert.Equal("Loaded showcase draft", editor.Title);
        }
        catch (Exception error)
        {
            first = error;
        }
        finally
        {
            var cleanup = first is null ? new PresentationCleanup() : new PresentationCleanup(first);
            cleanup.Attempt(window.Close);
            cleanup.Attempt(model.Dispose);
            cleanup.ThrowIfFailed();
        }
    }

    private static void SettleDocumentsLayout(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static void AssertWithinHorizontalViewport(Control control, Control viewport)
    {
        var point = control.TranslatePoint(default, viewport)
            ?? throw new InvalidOperationException("The control is detached.");
        Assert.InRange(point.X, -1, viewport.Bounds.Width);
        Assert.InRange(point.X + control.Bounds.Width, 0, viewport.Bounds.Width + 1);
    }

    private static void AssertWithinViewport(Control control, Control viewport)
    {
        var point = control.TranslatePoint(default, viewport)
            ?? throw new InvalidOperationException("The control is detached.");
        Assert.InRange(point.Y, -1, viewport.Bounds.Height);
        Assert.InRange(point.Y + control.Bounds.Height, 0, viewport.Bounds.Height + 1);
        Assert.InRange(point.X, -1, viewport.Bounds.Width);
        Assert.InRange(point.X + control.Bounds.Width, 0, viewport.Bounds.Width + 1);
    }

    private sealed class DocumentsShellModel : WorkspaceShellViewModel
    {
        internal DocumentsShellModel(DocumentsViewModel documents, double fontScale)
            : base(new AppearanceViewModel(new DocumentsNullPreferences(), new ManualVisualEnvironment()))
        {
            BodyFontSize = DesignMetrics.FontBody * fontScale;
            Modules =
            [
                new("bloom", "Showcase", "Memory only", documents, "folder"),
                new("other", "Other", "Other original", new TextBlock { Text = "Other" }, "home")
            ];
            Assistant = new AssistantPanelViewModel(new AquavelleAssistant(new CapabilityRegistry([])));
            SelectedModule = Modules[0];
        }

        public override string ProductLabel => "Documents secondary details test";
        public override string ContextLabel => "Memory only";
    }

    [AvaloniaTheory]
    [InlineData(520)]
    [InlineData(640)]
    public async Task R984_DocumentsView_ReducedWidthDesktop_KeyboardToggle_PreservesAutomationNameAndFocus_AndExpandsOnValidation(double width)
    {
        var clock = new Clock();
        var gateway = new Gateway();
        using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session);
        using var editor = ContentMemoryEditor(session, review, "showcase");

        gateway.Route = (request, _) =>
        {
            if (request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath == "/api/v1/content/documents")
            {
                var body = JsonSerializer.Serialize(
                    new PlatformProblem { Status = 400, Code = "invalid_request", Title = "Invalid request", Detail = "Secondary metadata validation failure." },
                    PlatformJsonContext.Default.PlatformProblem);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json")
                });
            }
            return null;
        };

        editor.NewDocument();
        var model = new DocumentsShellModel(editor, 1);
        var shell = new WorkspaceShell();
        var window = new Window { Width = width, Height = 900, Content = shell };
        try
        {
            shell.PublishSource(model, moduleViewFactory: ViewLocator.CreateOwnedModule);
            window.Show();
            SettleDocumentsLayout(window);

            var view = Assert.Single(window.GetVisualDescendants().OfType<DocumentsView>());
            var scroller = shell.FindControl<ScrollViewer>("ContentScroller")!;
            var secondaryExpander = view.FindControl<Expander>("SecondaryDetails")!;
            var saveButton = view.FindControl<Button>("SaveDraftAction")!;
            Assert.False(secondaryExpander.IsExpanded);
            Assert.Equal(AppText.Get("ui.editor.secondary.details"), AutomationProperties.GetName(secondaryExpander));

            var headerToggle = Assert.IsAssignableFrom<ToggleButton>(secondaryExpander.GetVisualDescendants().OfType<ToggleButton>().First());
            headerToggle.Focus();
            SettleDocumentsLayout(window);
            var focusedBefore = TopLevel.GetTopLevel(view)!.FocusManager?.GetFocusedElement();
            Assert.Same(headerToggle, focusedBefore);

            headerToggle.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Space, Source = headerToggle });
            headerToggle.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.Space, Source = headerToggle });
            SettleDocumentsLayout(window);
            if (!secondaryExpander.IsExpanded)
            {
                ((IToggleProvider)new ToggleButtonAutomationPeer(headerToggle)).Toggle();
                SettleDocumentsLayout(window);
            }
            Assert.True(secondaryExpander.IsExpanded);
            Assert.True(editor.IsSecondaryDetailsExpanded);
            Assert.Same(headerToggle, TopLevel.GetTopLevel(view)!.FocusManager?.GetFocusedElement());
            AssertWithinHorizontalViewport(secondaryExpander, scroller);
            AssertWithinHorizontalViewport(saveButton, scroller);

            secondaryExpander.IsExpanded = false;
            SettleDocumentsLayout(window);
            Assert.False(editor.IsSecondaryDetailsExpanded);

            editor.Title = "Reduced-width desktop draft";
            editor.Summary = "Summary kept intact";
            editor.Body = "Body kept intact";
            await editor.SaveDraftCommand.ExecuteAsync(null);
            SettleDocumentsLayout(window);

            Assert.True(editor.IsSecondaryDetailsExpanded);
            Assert.True(secondaryExpander.IsExpanded);
            Assert.Equal("Reduced-width desktop draft", editor.Title);
            AssertWithinHorizontalViewport(saveButton, scroller);
        }
        finally
        {
            window.Close();
            model.Dispose();
        }
    }

    private sealed class DocumentsNullPreferences : IPresentationPreferenceStore
    {
        public Task<PresentationPreferences> LoadAsync(CancellationToken ct = default) => Task.FromResult(new PresentationPreferences());
        public Task SaveAsync(PresentationPreferences value, CancellationToken ct = default) => Task.CompletedTask;
    }
}
