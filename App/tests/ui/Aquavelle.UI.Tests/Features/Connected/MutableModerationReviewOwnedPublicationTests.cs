// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Net;
using System.Reflection;
using Aquavelle.Platform.Contracts;
using Aquavelle.Presentation.Controls;
using Aquavelle.UI.Features.Connected;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Features.Connected;

// Actual original setter/WorkspaceShell/ViewLocator/stock peer and original approval Task.
// ALL SOURCE CASES UNRUN; no native, Server or common-provider execution is claimed.
public sealed partial class CloudSessionTests
{
    [AvaloniaFact]
    public async Task ForeignReviewWithTheSameAccountAndProfileIdsCannotEnterOwnedOrLegacyModeration()
    {
        var clock = new Clock(); using var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        var foreignGateway = new Gateway
        {
            Route = (request, _) => request.RequestUri!.AbsolutePath.EndsWith("/identity/me", StringComparison.Ordinal)
                ? Task.FromResult(PresentationJson(session.Account!, PlatformJsonContext.Default.AccountDto)) : null
        };
        using var foreignSession = await CreateAsync(new Authorization(clock), clock, foreignGateway);
        Assert.NotSame(session, foreignSession); Assert.Equal(session.Account!.AccountId, foreignSession.Account!.AccountId);
        Assert.Equal(session.CurrentProfile!.Id, foreignSession.CurrentProfile!.Id);
        using var foreign = new ActionReviewViewModel(foreignSession) { Summary = "Private second-session content", IsOpen = true };
        using var rawReview = new ActionReviewViewModel(session) { IsOpen = true };
        using var raw = new ModerationViewModel(session, new NoPlayback()) { Review = rawReview };
        var rawWindow = new Window { Width = 1440, Height = 1000, Content = new ViewLocator().Build(raw) };
        var host = new ProjectOwnedHost(session, _directory); Exception? first = null;
        try
        {
            host.Workspace.Review.IsOpen = true; Assert.True(host.Main.Navigate("moderation")); host.Open();
            var source = host.Workspace.Moderation; var view = ModerationOwnedView(host);
            var leaf = Assert.Single(view.GetLogicalDescendants().OfType<ActionReviewView>());
            var close = leaf.FindControl<Button>("CloseAction")!; var slot = Assert.IsType<PresentationCommandSlot>(close.Command);
            var input = source.ReviewInputVersion;
            Assert.True(slot.CanExecute(null)); Assert.Throws<ArgumentException>(() => source.Review = foreign);
            Assert.Equal(input, source.ReviewInputVersion); Assert.Same(host.Workspace.Review, source.Review);
            Assert.Same(view, ModerationOwnedView(host)); Assert.Same(slot, close.Command); Assert.True(slot.CanExecute(null));
            rawWindow.Show(); ProjectOwnedSettle(rawWindow);
            var rawLeaf = Assert.Single(rawWindow.GetVisualDescendants().OfType<ActionReviewView>()); var rawInput = raw.ReviewInputVersion;
            Assert.Same(rawReview, rawLeaf.DataContext); Assert.Throws<ArgumentException>(() => raw.Review = foreign);
            Assert.Equal(rawInput, raw.ReviewInputVersion); Assert.Same(rawReview, raw.Review); Assert.Same(rawReview, rawLeaf.DataContext);
            Assert.Same(rawReview.CloseCommand, rawLeaf.FindControl<Button>("CloseAction")!.Command);
            Assert.True(foreign.IsOpen); Assert.Equal("Private second-session content", foreign.Summary);
            Assert.DoesNotContain(host.Window.GetVisualDescendants().OfType<TextBlock>(), block => block.Text?.Contains(foreign.Summary, StringComparison.Ordinal) == true);
            new ButtonAutomationPeer(close).Invoke(); Assert.False(host.Workspace.Review.IsOpen); Assert.True(foreign.IsOpen);
        }
        catch (Exception error) { first = error; }
        finally { var cleanup = new PresentationCleanup(first); cleanup.Attempt(rawWindow.Close); await host.Finish(cleanup); cleanup.ThrowIfFailed(); }
    }

    [AvaloniaFact]
    public async Task NullableReviewPublishesOnlyTheSameOriginalLeafAndOldSameModelVisitsNeverRegainAuthority()
    {
        var clock = new Clock(); using var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        var host = new ProjectOwnedHost(session, _directory); using var replacement = new ActionReviewViewModel(session) { IsOpen = true };
        Exception? first = null;
        try
        {
            var source = host.Workspace.Moderation; source.Review = null;
            Assert.True(host.Main.Navigate("moderation")); host.Open(); var empty = ModerationOwnedView(host);
            Assert.Empty(empty.GetLogicalDescendants().OfType<ActionReviewView>());
            Assert.Null(empty.OwnedReview.DataContext); Assert.Null(empty.OwnedReview.Parent);
            source.Review = replacement; ProjectOwnedSettle(host.Window); var view = ModerationOwnedView(host);
            var leaf = Assert.Single(view.GetLogicalDescendants().OfType<ActionReviewView>());
            Assert.Same(view.OwnedReview, leaf); Assert.Same(replacement, leaf.DataContext);
            Assert.Null(BindingOperations.GetBindingExpressionBase(leaf, Control.DataContextProperty));
            foreach (var (target, _, _) in leaf.GetCommandTargetDeclarations())
            { Assert.IsType<PresentationCommandSlot>(target.Command); Assert.Null(target.CommandParameter); Assert.Null(BindingOperations.GetBindingExpressionBase(target, Button.CommandProperty)); }
            var close = leaf.FindControl<Button>("CloseAction")!; var old = Assert.IsType<PresentationCommandSlot>(close.Command);
            var input = source.ReviewInputVersion; source.Review = replacement;
            Assert.Equal(input, source.ReviewInputVersion); Assert.Same(view, ModerationOwnedView(host)); Assert.Same(old, close.Command);
            source.Review = null; ProjectOwnedSettle(host.Window); Assert.False(old.CanExecute(null)); old.Execute(null); Assert.True(replacement.IsOpen);
            Assert.Empty(ModerationOwnedView(host).GetLogicalDescendants().OfType<ActionReviewView>());
            source.Review = replacement; ProjectOwnedSettle(host.Window); Assert.False(old.CanExecute(null));
            var current = ModerationOwnedView(host); Assert.NotSame(view, current);
            Assert.True(host.Main.Navigate("about")); Assert.True(host.Main.Navigate("moderation")); ProjectOwnedSettle(host.Window);
            old.Execute(null); Assert.True(replacement.IsOpen); Assert.Same(source, host.Main.CurrentModule);
            var currentClose = ModerationOwnedView(host).OwnedReview.FindControl<Button>("CloseAction")!;
            Assert.True(Assert.IsType<PresentationCommandSlot>(currentClose.Command).CanExecute(null));
            new ButtonAutomationPeer(currentClose).Invoke(); Assert.False(replacement.IsOpen);
        }
        catch (Exception error) { first = error; }
        finally { var cleanup = new PresentationCleanup(first); await host.Finish(cleanup); cleanup.ThrowIfFailed(); }
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task StandaloneReviewChangingRetainsTheLaterOriginalReferenceAndRawBindingAcrossABA(bool aba)
    {
        var clock = new Clock(); using var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        using var a = new ActionReviewViewModel(session); using var b = new ActionReviewViewModel(session); using var c = new ActionReviewViewModel(session);
        using var source = new ModerationViewModel(session, new NoPlayback()) { Review = a };
        var window = new Window { Width = 1440, Height = 1000, Content = new ViewLocator().Build(source) }; Exception? first = null;
        var entered = 0; var changed = new List<ActionReviewViewModel?>();
        PropertyChangingEventHandler changing = (_, args) =>
        {
            if (args.PropertyName != nameof(source.Review) || entered != 0) return;
            entered++; source.Review = c; if (aba) source.Review = a;
        };
        PropertyChangedEventHandler notice = (_, args) => { if (args.PropertyName == nameof(source.Review)) changed.Add(source.Review); };
        try
        {
            window.Show(); ProjectOwnedSettle(window); source.PropertyChanging += changing; source.PropertyChanged += notice;
            source.Review = b; ProjectOwnedSettle(window);
            Assert.Equal(1, entered); Assert.Same(aba ? a : c, source.Review); Assert.DoesNotContain(b, changed);
            var leaf = Assert.Single(window.GetVisualDescendants().OfType<ActionReviewView>());
            Assert.Same(source.Review, leaf.DataContext); Assert.NotNull(BindingOperations.GetBindingExpressionBase(leaf, Control.DataContextProperty));
            source.Review = null; ProjectOwnedSettle(window); Assert.Null(leaf.DataContext);
        }
        catch (Exception error) { first = error; }
        finally
        {
            source.PropertyChanging -= changing; source.PropertyChanged -= notice;
            var cleanup = new PresentationCleanup(first); cleanup.Attempt(window.Close); cleanup.ThrowIfFailed();
        }
    }

    [AvaloniaTheory] [InlineData("replace")] [InlineData("aba")] [InlineData("throw")]
    public async Task OriginalTargetRetirementCannotCommitAnOlderReviewAndRetainsItsActualNestedPublisherOutcome(string change)
    {
        var clock = new Clock(); using var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        var host = new ProjectOwnedHost(session, _directory); using var b = new ActionReviewViewModel(session); using var c = new ActionReviewViewModel(session);
        Exception? first = null; PresentationTemplatePublication<object>? original = null;
        try
        {
            var source = host.Workspace.Moderation; var a = host.Workspace.Review; a.IsOpen = true;
            Assert.True(host.Main.Navigate("moderation")); host.Open(); var view = ModerationOwnedView(host);
            original = ModerationOwnedPublication(host); var close = view.OwnedReview.FindControl<Button>("CloseAction")!;
            var old = Assert.IsType<PresentationCommandSlot>(close.Command); var entered = 0; var nested = new List<Exception?>();
            var raw = new InvalidOperationException("Original Review target-clear observer failed");
            EventHandler<AvaloniaPropertyChangedEventArgs> observer = (_, args) =>
            {
                if (args.Property != Button.CommandProperty || args.NewValue is not null || entered != 0) return;
                entered++; nested.Add(Record.Exception(() => source.Review = c));
                if (change == "aba") nested.Add(Record.Exception(() => source.Review = a));
                if (change == "throw") throw raw;
            };
            close.PropertyChanged += observer; Exception? returned;
            try { returned = Record.Exception(() => source.Review = b); }
            finally { close.PropertyChanged -= observer; }
            Assert.Equal(1, entered); Assert.All(nested, error => Assert.NotNull(error)); // Actual _moduleRetiring refusal follows each nested original backing commit.
            Assert.Same(change == "aba" ? a : c, source.Review); Assert.NotSame(b, source.Review);
            Assert.False(old.CanExecute(null)); old.Execute(null); Assert.True(a.IsOpen);
            if (change == "throw") { Assert.NotNull(returned); Assert.Same(raw, ProjectOwnedErrors(returned).First()); }
            // Retain the exact original receiver; explicit cleanup recovery never rebuilds/replays its source.
            if (original.IsCleanupHeld) { var recovery = new PresentationCleanup(); original.RetryCleanup(recovery); recovery.ThrowIfFailed(); }
        }
        catch (Exception error) { first = error; }
        finally
        {
            var cleanup = new PresentationCleanup(first);
            if (original?.IsCleanupHeld == true) cleanup.Attempt(() => original.RetryCleanup(cleanup));
            await host.Finish(cleanup); cleanup.ThrowIfFailed();
        }
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task ReviewReplacementDoesNotCancelItsOriginalEnteredApprovalAndUnknownCloseRemainsTracked(bool unknown)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        var host = new ProjectOwnedHost(session, _directory); using var replacement = new ActionReviewViewModel(session);
        var preparation = ReadablePreparation(session, "market.enquiry.send"); var entered = PresentationSignal();
        var returned = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var response = PresentationJson(new ActionReceiptDto { ActionId = preparation.Id, Status = "succeeded", Message = "Original review returned" }, PlatformJsonContext.Default.ActionReceiptDto);
        var sends = 0; var journals = 0; CancellationToken originalToken = default; Task? actual = null; Exception? first = null;
        gateway.Route = (request, ct) =>
        {
            if (request.Method != HttpMethod.Post || request.RequestUri!.AbsolutePath != $"/api/v1/app-services/actions/{preparation.Id:D}/execute") return null;
            sends++; originalToken = ct; entered.TrySetResult(); return returned.Task;
        };
        var review = host.Workspace.Review;
        review.PersistBeforeEffectAsync = _ => { journals++; return Task.CompletedTask; };
        try
        {
            review.Present("app-services", preparation); Assert.True(host.Main.Navigate("moderation")); host.Open();
            var view = ModerationOwnedView(host); var approve = view.OwnedReview.FindControl<Button>("ApproveAction")!;
            var old = Assert.IsType<PresentationCommandSlot>(approve.Command); Assert.True(old.CanExecute(null));
            new ButtonAutomationPeer(approve).Invoke(); actual = Assert.IsAssignableFrom<Task>(review.ApproveCommand.ExecutionTask);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var work = Assert.IsType<ActionReviewViewModel.ApprovalOperation>(review.LastApprovalOperation);
            await WaitUntilAssignedAsync(() => work.ActualFullTask is not null && work.SendTask is not null, actual);
            var key = work.Key; Assert.Same(actual, work.ActualFullTask); Assert.NotNull(work.SendTask);
            host.Workspace.Moderation.Review = replacement; ProjectOwnedSettle(host.Window);
            Assert.False(old.CanExecute(null)); old.Execute(null); Assert.False(actual.IsCompleted); Assert.False(originalToken.IsCancellationRequested);
            Assert.Same(actual, review.ApproveCommand.ExecutionTask); Assert.Equal(1, sends); Assert.Equal(1, journals);
            if (unknown) returned.TrySetException(new HttpRequestException("Original response was lost")); else returned.TrySetResult(response);
            await actual; Assert.Same(actual, work.ActualFullTask); Assert.Equal(key, work.Key);
            host.Workspace.Moderation.Review = review; ProjectOwnedSettle(host.Window);
            var close = ModerationOwnedView(host).OwnedReview.FindControl<Button>("CloseAction")!;
            Assert.True(Assert.IsType<PresentationCommandSlot>(close.Command).CanExecute(null)); new ButtonAutomationPeer(close).Invoke();
            Assert.Equal(unknown, review.IsOpen); Assert.Equal(1, sends); Assert.Equal(1, journals); Assert.Same(actual, review.ApproveCommand.ExecutionTask);
            if (unknown) { Assert.Equal("unknown", review.Receipt!.Status); Assert.True(review.CaptureDraft()["attempted"]!.GetValue<bool>()); }
            else { Assert.True(work.ResponseReturned); Assert.True(work.ReceiptValidated); }
        }
        catch (Exception error) { first = error; }
        finally
        {
            returned.TrySetResult(response); var cleanup = new PresentationCleanup(first);
            await ProjectOwnedJoin(actual, review.ApproveCommand.ExecutionTask, cleanup, first); await host.Finish(cleanup); cleanup.ThrowIfFailed();
        }
    }

    [AvaloniaFact]
    public async Task NativeReviewClickReplacingItsOriginalReceiverCannotCloseEitherReviewThroughTheOldButton()
    {
        var clock = new Clock(); using var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        var host = new ProjectOwnedHost(session, _directory); using var replacement = new ActionReviewViewModel(session) { IsOpen = true };
        Exception? first = null;
        try
        {
            var original = host.Workspace.Review; original.IsOpen = true; Assert.True(host.Main.Navigate("moderation")); host.Open();
            var close = ModerationOwnedView(host).OwnedReview.FindControl<Button>("CloseAction")!;
            var old = Assert.IsType<PresentationCommandSlot>(close.Command); Assert.True(old.CanExecute(null)); var entered = 0;
            EventHandler<RoutedEventArgs> observer = (_, _) => { entered++; host.Workspace.Moderation.Review = replacement; };
            close.Click += observer;
            try { new ButtonAutomationPeer(close).Invoke(); } finally { close.Click -= observer; }
            ProjectOwnedSettle(host.Window); Assert.Equal(1, entered); Assert.True(original.IsOpen); Assert.True(replacement.IsOpen);
            Assert.False(old.CanExecute(null)); old.Execute(null); Assert.True(original.IsOpen); Assert.True(replacement.IsOpen);
            new ButtonAutomationPeer(ModerationOwnedView(host).OwnedReview.FindControl<Button>("CloseAction")!).Invoke();
            Assert.False(replacement.IsOpen); Assert.True(original.IsOpen);
        }
        catch (Exception error) { first = error; }
        finally { var cleanup = new PresentationCleanup(first); await host.Finish(cleanup); cleanup.ThrowIfFailed(); }
    }

    private static ModerationView ModerationOwnedView(ProjectOwnedHost host) =>
        Assert.Single(host.Window.GetVisualDescendants().OfType<ModerationView>());
    private static PresentationTemplatePublication<object> ModerationOwnedPublication(ProjectOwnedHost host) =>
        Assert.IsType<PresentationTemplatePublication<object>>(typeof(WorkspaceShell)
            .GetField("_modulePublication", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(host.Shell));
}
