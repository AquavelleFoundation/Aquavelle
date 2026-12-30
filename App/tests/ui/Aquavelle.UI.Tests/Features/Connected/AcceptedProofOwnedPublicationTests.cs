// SPDX-License-Identifier: MPL-2.0
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Net;
using System.Reflection;
using System.Text.Json;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Connected;
using Aquavelle.Presentation.Controls;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Features.Connected;

// SOURCE ONLY, all cases UNRUN. Actual original choice/roster, native ListBox/Toggle
// peer, original WorkspaceShell/Main owner and retained full HTTP Tasks; no native grant.
public sealed partial class CloudSessionTests
{
    [AvaloniaFact]
    public async Task NativeProofToggleAndSelectionKeepTheOriginalChoicesAndLegacyTwoWayPath()
    {
        var clock = new Clock(); using var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        var host = new ProjectOwnedHost(session, _directory); var a = ProofChoice(); var b = ProofChoice();
        using var legacy = new ModerationViewModel(session, new NoPlayback()); var raw = ProofChoice();
        ProofSetup(legacy, raw); var window = new Window { Content = new ViewLocator().Build(legacy), Width = 1440, Height = 1000 };
        Exception? first = null;
        try
        {
            var vm = host.Workspace.Moderation; ProofSetup(vm, a, b); vm.SelectedListingProof = b;
            Assert.True(host.Main.Navigate("moderation")); host.Open(); window.Show(); ProjectOwnedSettle(window);
            var list = ProofList(host); Assert.Same(b, list.SelectedItem); Assert.Same(b, vm.SelectedListingProof);
            Assert.IsType<StackPanel>(list.ItemsPanelRoot); Assert.Same(a, list.ItemsView[0]); Assert.Same(b, list.ItemsView[1]);
            var container = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(0)); container.IsSelected = true;
            Assert.Same(a, list.SelectedItem); Assert.Same(a, vm.SelectedListingProof);
            var checkbox = ProofCheckBox(host, a); var old = Assert.IsType<PresentationCommandSlot>(checkbox.Command);
            Assert.Same(a, checkbox.CommandParameter); Assert.True(old.CanExecute(a));
            Assert.Null(BindingOperations.GetBindingExpressionBase(checkbox, Button.CommandProperty));
            var clicks = 0;
            EventHandler<RoutedEventArgs> replace = (_, _) => { clicks++; vm.ListingProof.Add(ProofChoice()); };
            checkbox.Click += replace;
            try { ((IToggleProvider)new ToggleButtonAutomationPeer(checkbox)).Toggle(); } finally { checkbox.Click -= replace; }
            Assert.Equal(1, clicks); Assert.False(a.Accepted); Assert.False(old.CanExecute(a));
            ProjectOwnedSettle(host.Window);
            ((IToggleProvider)new ToggleButtonAutomationPeer(ProofCheckBox(host, a))).Toggle(); ProjectOwnedSettle(host.Window);
            Assert.True(a.Accepted); Assert.False(old.CanExecute(a)); old.Execute(a); Assert.True(a.Accepted);
            Assert.True(host.Main.Navigate("about")); Assert.True(host.Main.Navigate("moderation")); ProjectOwnedSettle(host.Window);
            old.Execute(a); Assert.True(a.Accepted); ((IToggleProvider)new ToggleButtonAutomationPeer(ProofCheckBox(host, a))).Toggle();
            Assert.False(a.Accepted);
            var rawList = Assert.Single(window.GetVisualDescendants().OfType<ListingProofListBox>());
            Assert.NotNull(BindingOperations.GetBindingExpressionBase(rawList, ItemsControl.ItemsSourceProperty));
            var rawCheck = Assert.Single(window.GetVisualDescendants().OfType<ListingProofAcceptedCheckBox>());
            Assert.Null(rawCheck.Command); ((IToggleProvider)new ToggleButtonAutomationPeer(rawCheck)).Toggle();
            Assert.True(raw.Accepted); Assert.True(rawCheck.IsChecked);
        }
        catch (Exception error) { first = error; }
        finally { var cleanup = new PresentationCleanup(first); cleanup.Attempt(window.Close); await host.Finish(cleanup); cleanup.ThrowIfFailed(); }
    }

    [AvaloniaFact]
    public async Task APreSubscribedRawObserverCannotInvokeEitherCurrentOwnersOldSlotsOrCaptureAnIncompleteReview()
    {
        var clock = new Clock(); using var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        using var secondSession = await CreateAsync(new Authorization(clock), clock, new Gateway());
        var one = new ProjectOwnedHost(session, Path.Combine(_directory, "one")); var two = new ProjectOwnedHost(secondSession, Path.Combine(_directory, "two"));
        var choice = ProofChoice(); PresentationCommandSlot? oldOne = null; PresentationCommandSlot? oldTwo = null;
        Task? capture = null; var observed = 0; Exception? first = null;
        PropertyChangingEventHandler before = (_, args) =>
        {
            if (args.PropertyName != nameof(choice.Accepted)) return;
            observed++; Assert.False(choice.Accepted); Assert.False(oldOne!.CanExecute(choice)); Assert.False(oldTwo!.CanExecute(choice));
            oldOne.Execute(choice); oldTwo.Execute(choice); Assert.False(choice.Accepted);
            capture = one.Workspace.Moderation.SubmitReviewCommand.ExecuteAsync(null);
            Assert.Null(one.Workspace.Moderation.LastReviewWork); Assert.NotNull(one.Workspace.Moderation.LatestReviewCaptureFailure);
        };
        choice.PropertyChanging += before; // Intentionally before either collection registers this same choice.
        try
        {
            ProofSetup(one.Workspace.Moderation, choice, choice); ProofSetup(two.Workspace.Moderation, choice);
            Assert.True(one.Main.Navigate("moderation")); Assert.True(two.Main.Navigate("moderation")); one.Open(); two.Open();
            oldOne = Assert.IsType<PresentationCommandSlot>(ProofCheckBox(one, choice).Command);
            oldTwo = Assert.IsType<PresentationCommandSlot>(ProofCheckBox(two, choice).Command);
            choice.Accepted = true; if (capture is not null) await capture;
            Assert.Equal(1, observed); Assert.True(choice.Accepted); Assert.False(oldOne.CanExecute(choice)); Assert.False(oldTwo.CanExecute(choice));
            ProjectOwnedSettle(one.Window); ProjectOwnedSettle(two.Window);
            Assert.True(Assert.IsType<PresentationCommandSlot>(ProofCheckBox(one, choice).Command).CanExecute(choice));
            Assert.True(Assert.IsType<PresentationCommandSlot>(ProofCheckBox(two, choice).Command).CanExecute(choice));
            choice.PropertyChanging -= before;
            one.Workspace.Moderation.ListingProof.Clear(); var removedInput = one.Workspace.Moderation.ReviewInputVersion;
            var retainedInput = two.Workspace.Moderation.ReviewInputVersion;
            var retained = Assert.IsType<PresentationCommandSlot>(ProofCheckBox(two, choice).Command);
            choice.Accepted = false; Assert.Equal(removedInput, one.Workspace.Moderation.ReviewInputVersion);
            Assert.Equal(retainedInput + 1, two.Workspace.Moderation.ReviewInputVersion); Assert.False(retained.CanExecute(choice));
        }
        catch (Exception error) { first = error; }
        finally
        {
            choice.PropertyChanging -= before; var cleanup = new PresentationCleanup(first);
            await ProjectOwnedJoin(capture, one.Workspace.Moderation.SubmitReviewCommand.ExecutionTask, cleanup, first);
            await one.Finish(cleanup); await two.Finish(cleanup); cleanup.ThrowIfFailed();
        }
    }

    [AvaloniaFact]
    public async Task AChoiceAddedToANewOwnerDuringItsRawSetterCannotPublishOrCaptureThatPendingBacking()
    {
        var clock = new Clock(); using var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        using var first = new ModerationViewModel(session, new NoPlayback()); using var late = new ModerationViewModel(session, new NoPlayback());
        var choice = ProofChoice(); ProofSetup(first, choice); ProofSetup(late); var entered = false; Task? actual = null;
        PropertyChangingEventHandler observer = (_, args) =>
        {
            if (args.PropertyName != nameof(choice.Accepted) || entered) return; entered = true;
            late.ListingProof.Add(choice);
            Assert.Throws<InvalidOperationException>(() => late.CaptureProofRows());
            actual = late.SubmitReviewCommand.ExecuteAsync(null); Assert.Null(late.LastReviewWork); Assert.NotNull(late.LatestReviewCaptureFailure);
        };
        choice.PropertyChanging += observer;
        try
        {
            choice.Accepted = true; if (actual is not null) await actual;
            Assert.True(entered); Assert.True(choice.Accepted); Assert.False(choice.IsAcceptedInputEntered);
            var current = late.CaptureProofRows(); Assert.True(late.IsCurrentProofRow(current.Rows, current.Cohort, 0, choice));
        }
        finally { choice.PropertyChanging -= observer; if (actual is not null) await actual; }
    }

    [AvaloniaTheory] [InlineData("aba")] [InlineData("changing-error")] [InlineData("changed-error")]
    public async Task RawAcceptedKeepsNewerABAAndRawFirstWhileItsEnteredMarkerAlwaysUnwinds(string phase)
    {
        var clock = new Clock(); using var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        using var vm = new ModerationViewModel(session, new NoPlayback()); var choice = ProofChoice(); ProofSetup(vm, choice);
        var original = vm.CaptureProofRows(); var raw = new InvalidOperationException("Original Accepted observer"); var entered = false;
        PropertyChangingEventHandler changing = (_, args) =>
        {
            if (args.PropertyName != nameof(choice.Accepted) || entered) return; entered = true;
            if (phase == "aba") { choice.Accepted = true; choice.Accepted = false; } else if (phase == "changing-error") throw raw;
        };
        PropertyChangedEventHandler changed = (_, args) => { if (phase == "changed-error" && args.PropertyName == nameof(choice.Accepted)) throw raw; };
        choice.PropertyChanging += changing; choice.PropertyChanged += changed;
        try
        {
            var returned = Record.Exception(() => choice.Accepted = true);
            if (phase == "aba") Assert.Null(returned); else Assert.Same(raw, returned);
            Assert.Equal(phase == "changed-error", choice.Accepted); Assert.False(choice.IsAcceptedInputEntered);
            Assert.False(vm.IsCurrentProofRows(original.Rows, original.Cohort));
            var current = vm.CaptureProofRows(); Assert.True(vm.IsCurrentProofRows(current.Rows, current.Cohort));
        }
        finally { choice.PropertyChanging -= changing; choice.PropertyChanged -= changed; }
    }

    [AvaloniaTheory] [InlineData("add")] [InlineData("remove")] [InlineData("replace")] [InlineData("move")] [InlineData("clear")]
    public async Task EveryActualCurrentRosterMutationRetiresTheOldRowBeforeNativeCollectionPropertyCallbacks(string mutation)
    {
        var clock = new Clock(); using var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        var host = new ProjectOwnedHost(session, _directory); var a = ProofChoice(); var b = ProofChoice(); Exception? first = null;
        INotifyPropertyChanged? notifications = null; PropertyChangedEventHandler? observer = null;
        try
        {
            var vm = host.Workspace.Moderation; ProofSetup(vm, a, b); Assert.True(host.Main.Navigate("moderation")); host.Open();
            var old = Assert.IsType<PresentationCommandSlot>(ProofCheckBox(host, a).Command); var rows = vm.ListingProof; var input = vm.ReviewInputVersion; var callbacks = 0;
            observer = (_, _) => { callbacks++; Assert.False(old.CanExecute(a)); old.Execute(a); Assert.False(a.Accepted); };
            notifications = rows; notifications.PropertyChanged += observer;
            if (mutation == "add") rows.Add(ProofChoice()); else if (mutation == "remove") rows.Remove(a);
            else if (mutation == "replace") rows[0] = ProofChoice(); else if (mutation == "move") rows.Move(0, 1); else rows.Clear();
            Assert.True(callbacks > 0); Assert.Equal(input + 1, vm.ReviewInputVersion); Assert.Same(rows, vm.ListingProof);
            ProjectOwnedSettle(host.Window); Assert.Equal(rows.Count, ProofList(host).ItemCount);
            Assert.False(old.CanExecute(a)); Assert.False(a.Accepted);
        }
        catch (Exception error) { first = error; }
        finally { if (notifications is not null && observer is not null) notifications.PropertyChanged -= observer; var cleanup = new PresentationCleanup(first); await host.Finish(cleanup); cleanup.ThrowIfFailed(); }
    }

    [AvaloniaFact]
    public async Task NotificationFailurePartialMoveAndDetachedAliasesKeepTheOriginalBclAndRawInputOutcomes()
    {
        var clock = new Clock(); using var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        using var vm = new ModerationViewModel(session, new NoPlayback()); var a = ProofChoice(); var b = ProofChoice(); ProofSetup(vm, a, b);
        var rows = vm.ListingProof; var stamp = vm.CaptureProofRows(); var raw = new InvalidOperationException("Original roster observer");
        NotifyCollectionChangedEventHandler observer = (_, _) => throw raw; rows.CollectionChanged += observer;
        var c = ProofChoice(); try { Assert.Same(raw, Record.Exception(() => rows.Add(c))); } finally { rows.CollectionChanged -= observer; }
        Assert.Same(c, rows[2]); Assert.False(vm.IsCurrentProofRows(stamp.Rows, stamp.Cohort));
        var before = vm.ReviewInputVersion; var partial = vm.CaptureProofRows();
        Assert.Throws<ArgumentOutOfRangeException>(() => rows.Move(0, 99)); Assert.Equal(new[] { b, c }, rows);
        Assert.Equal(before, vm.ReviewInputVersion); Assert.False(vm.IsCurrentProofRows(partial.Rows, partial.Cohort));
        vm.ClearPrivateContext(); var current = vm.ListingProof; var input = vm.ReviewInputVersion;
        rows.Add(a); b.Accepted = true; rows.Remove(c); Assert.NotSame(rows, current); Assert.Empty(current);
        Assert.Equal(input, vm.ReviewInputVersion); Assert.True(b.Accepted);
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task OriginalActorChangeOrStopDuringRawAcceptedRefusesOnlyTheOlderPendingWrite(bool stop)
    {
        var clock = new Clock(); using var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        using var vm = new ModerationViewModel(session, new NoPlayback()); var choice = ProofChoice(); ProofSetup(vm, choice);
        var entered = false; Task? actualStop = null; var cleanup = new PresentationCleanup();
        PropertyChangingEventHandler observer = (_, args) =>
        {
            if (args.PropertyName != nameof(choice.Accepted) || entered) return; entered = true;
            if (stop) actualStop = vm.BeginStop(cleanup); else session.ProfileChoice = session.Profiles[1];
        };
        choice.PropertyChanging += observer;
        try
        {
            choice.Accepted = true; if (actualStop is not null) await actualStop; cleanup.ThrowIfFailed();
            Assert.True(entered); Assert.False(choice.Accepted); Assert.False(choice.IsAcceptedInputEntered);
        }
        finally { choice.PropertyChanging -= observer; if (actualStop is not null) await actualStop; }
        choice.Accepted = true; Assert.True(choice.Accepted); // Already-retired raw aliases remain ordinary public input.
    }

    [AvaloniaFact]
    public async Task TheFirstInsertedMembersRawInputCannotBeAbsorbedByTheOriginalEligibilityReadNotice()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        var host = new ProjectOwnedHost(session, _directory); var vm = host.Workspace.Moderation; var row = ProofSetup(vm);
        var a = ProofChoice(); var b = ProofChoice(); var policy = ProofPolicy(row, [a.Evidence, b.Evidence]);
        gateway.Route = (request, _) => request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath.EndsWith("/eligibility", StringComparison.Ordinal)
            ? Task.FromResult(PresentationJson(policy, PlatformJsonContext.Default.ListingEligibilityDto)) : null;
        var entered = false; Exception? nested = null; Exception? first = null; Task? actual = null;
        var rows = vm.ListingProof; ListingProofReviewChoice? received = null;
        PropertyChangedEventHandler notice = (_, _) =>
        {
            if (entered || rows.Count != 1) return; entered = true; var choice = rows[0]; received = choice;
            var input = vm.ReviewInputVersion;
            PropertyChangingEventHandler changing = (_, args) =>
            {
                if (args.PropertyName == nameof(choice.Accepted))
                    Assert.Equal(input + 1, vm.ReviewInputVersion); // Before CollectionChanged can register/ack anything.
            };
            choice.PropertyChanging += changing;
            try { nested = Record.Exception(() => choice.Accepted = true); }
            finally { choice.PropertyChanging -= changing; }
        };
        try
        {
            Assert.True(host.Main.Navigate("moderation")); host.Open(); ((INotifyPropertyChanged)rows).PropertyChanged += notice;
            new ButtonAutomationPeer(ModerationOwnedView(host).FindControl<Button>("LoadListingEligibilityAction")!).Invoke();
            actual = Assert.IsAssignableFrom<Task>(vm.LoadListingEligibilityCommand.ExecutionTask); await actual;
            Assert.True(entered); Assert.NotNull(nested);
            Assert.IsType<InvalidOperationException>(ProjectOwnedErrors(nested!).First()); // Actual entered same-Main publisher outcome, not silently swallowed.
            var current = Assert.Single(rows); Assert.Same(received, current); Assert.True(current.Accepted); Assert.False(current.IsAcceptedInputEntered);
            Assert.Equal(a.Evidence.Id, current.Evidence.Id); Assert.Same(rows, vm.ListingProof); // Later response rows did not erase/absorb the newer input.
            var original = Assert.IsType<PresentationCommandScope>(typeof(WorkspaceShell)
                .GetField("_commands", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(host.Shell));
            var recovery = new PresentationCleanup(); original.RetryCleanup(recovery); recovery.ThrowIfFailed();
        }
        catch (Exception error) { first = error; }
        finally
        {
            ((INotifyPropertyChanged)rows).PropertyChanged -= notice; var cleanup = new PresentationCleanup(first);
            await ProjectOwnedJoin(actual, vm.LoadListingEligibilityCommand.ExecutionTask, cleanup, first); await host.Finish(cleanup); cleanup.ThrowIfFailed();
        }
    }

    [AvaloniaFact]
    public async Task OriginalEligibilityLoadAndNativeReviewRetainTheirExactTasksAndAcceptedEvidenceRequest()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        var host = new ProjectOwnedHost(session, _directory); var vm = host.Workspace.Moderation; var row = ProofSetup(vm);
        var a = ProofChoice(); var b = ProofChoice(); var policy = ProofPolicy(row, [a.Evidence, b.Evidence]);
        var entered = PresentationSignal(); var returned = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var response = new HttpResponseMessage(HttpStatusCode.NoContent); Task? load = null; Task? submit = null; Exception? first = null; var sends = 0;
        gateway.Route = (request, ct) =>
        {
            if (request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath.EndsWith("/eligibility", StringComparison.Ordinal))
                return Task.FromResult(PresentationJson(policy, PlatformJsonContext.Default.ListingEligibilityDto));
            if (request.Method != HttpMethod.Post || !request.RequestUri!.AbsolutePath.EndsWith("/review", StringComparison.Ordinal)) return null;
            return Send(request, ct);
        };
        async Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken ct)
        {
            sends++; using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            Assert.Equal(row.Revision, body.RootElement.GetProperty("expectedRevision").GetInt64());
            Assert.Equal(new[] { a.Evidence.Id }, body.RootElement.GetProperty("acceptedEvidenceIds").EnumerateArray().Select(id => id.GetGuid()));
            entered.TrySetResult(); return await returned.Task;
        }
        try
        {
            Assert.True(host.Main.Navigate("moderation")); host.Open(); var view = ModerationOwnedView(host);
            new ButtonAutomationPeer(view.FindControl<Button>("LoadListingEligibilityAction")!).Invoke();
            load = Assert.IsAssignableFrom<Task>(vm.LoadListingEligibilityCommand.ExecutionTask); await load; ProjectOwnedSettle(host.Window);
            Assert.Equal(policy.ListingId, vm.ListingEligibility!.ListingId); Assert.Equal(policy.PolicyId, vm.ListingEligibility.PolicyId);
            Assert.Equal(policy.Evidence.Select(proof => proof.Id), vm.ListingEligibility.Evidence.Select(proof => proof.Id)); Assert.Equal(2, vm.ListingProof.Count); Assert.All(vm.ListingProof, choice => Assert.False(choice.Accepted));
            var accepted = vm.ListingProof[0]; ((IToggleProvider)new ToggleButtonAutomationPeer(ProofCheckBox(host, accepted))).Toggle();
            ProjectOwnedSettle(host.Window); Assert.True(accepted.Accepted);
            new ButtonAutomationPeer(ModerationOwnedView(host).FindControl<Button>("SubmitReviewAction")!).Invoke();
            submit = Assert.IsAssignableFrom<Task>(vm.SubmitReviewCommand.ExecutionTask);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var work = Assert.IsType<ModerationViewModel.ReviewWork>(vm.LastReviewWork);
            await WaitUntilAssignedAsync(() => work.ProducerTask is not null && work.SendTask is not null, submit);
            Assert.Same(submit, work.ProducerTask); Assert.NotNull(work.SendTask);
            Assert.Equal(new[] { a.Evidence.Id }, Assert.IsType<ListingEligibilityReviewInput>(work.Request).AcceptedEvidenceIds);
            var originalScope = Assert.IsType<PresentationCommandScope>(typeof(WorkspaceShell)
                .GetField("_commands", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(host.Shell));
            var originalInput = vm.ReviewInputVersion; var raw = new InvalidOperationException("Original native property notice failed");
            PropertyChangedEventHandler notice = (_, _) => throw raw;
            ((INotifyPropertyChanged)vm.ListingProof).PropertyChanged += notice;
            try { Assert.Same(raw, Record.Exception(() => vm.ListingProof.Add(ProofChoice()))); }
            finally { ((INotifyPropertyChanged)vm.ListingProof).PropertyChanged -= notice; }
            Assert.Equal(originalInput, vm.ReviewInputVersion); Assert.Equal(3, vm.ListingProof.Count);
            Assert.False(submit.IsCompleted); Assert.Equal(1, sends); Assert.True(originalScope.IsCleanupHeld);
            var recovery = new PresentationCleanup(); originalScope.RetryCleanup(recovery); recovery.ThrowIfFailed();
            Assert.False(originalScope.IsCleanupHeld); // Exact quiescent cleanup, never source/body replay or admission from Task flags.
            Assert.Same(submit, vm.SubmitReviewCommand.ExecutionTask); returned.TrySetResult(response); await submit;
            Assert.True(work.ReturnObserved); Assert.Equal(1, sends); Assert.Same(row, vm.Selected); Assert.Contains(row, vm.Rows);
        }
        catch (Exception error) { first = error; }
        finally
        {
            returned.TrySetResult(response); var cleanup = new PresentationCleanup(first);
            await ProjectOwnedJoin(load, vm.LoadListingEligibilityCommand.ExecutionTask, cleanup, first);
            await ProjectOwnedJoin(submit, vm.SubmitReviewCommand.ExecutionTask, cleanup, first); await host.Finish(cleanup); cleanup.ThrowIfFailed();
        }
    }

    private static ListingProofReviewChoice ProofChoice() => new(new(Guid.NewGuid(), "licence", Guid.NewGuid(), "Original private proof",
        new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero), null));
    private static ListingEligibilityDto ProofPolicy(ModerationRow row, ListingEvidenceDto[] evidence) =>
        new(row.Id, row.Revision, "review-required", "Original saved policy", "policy", "v1", ["licence"], evidence, []);
    private static ModerationRow ProofSetup(ModerationViewModel vm, params ListingProofReviewChoice[] choices)
    {
        var row = new ModerationRow(Guid.NewGuid(), "listings", 3, "Original listing", "Original body", "pending", ["accepted", "rejected"]);
        vm.Rows.Add(row); vm.Selected = row; vm.Decision = "accepted"; vm.Reason = "Inspected original proof";
        vm.ListingEligibility = ProofPolicy(row, choices.Select(choice => choice.Evidence).ToArray());
        foreach (var choice in choices) vm.ListingProof.Add(choice); return row;
    }
    private static ListingProofListBox ProofList(ProjectOwnedHost host) => ModerationOwnedView(host).OwnedProofRows;
    private static ListingProofAcceptedCheckBox ProofCheckBox(ProjectOwnedHost host, ListingProofReviewChoice choice) =>
        host.Window.GetVisualDescendants().OfType<ListingProofRowView>().First(view => ReferenceEquals(view.DataContext, choice))
            .FindControl<ListingProofAcceptedCheckBox>("AcceptProofAction")!;
}
