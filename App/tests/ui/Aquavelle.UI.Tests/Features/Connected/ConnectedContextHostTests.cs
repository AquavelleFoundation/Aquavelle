// SPDX-License-Identifier: MPL-2.0
using Aquavelle.UI.Features.Connected;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Aquavelle.UI.Tests.Features.Connected;

public sealed partial class CloudSessionTests
{
    [AvaloniaFact] public async Task InterruptedPropertyMulticastStillClosesTheActualBorrowedChildAndLeavesLocalControlsAvailable()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var feature = new HostedFeature(session) { Text = "Original private editor" };
        var failBegin = true;
        // Register before the host: the property multicast cannot deliver its ordinary close notification to the host.
        session.PropertyChanged += (_, change) =>
        {
            if (failBegin && change.PropertyName == nameof(CloudSessionViewModel.IsContextReady) && !session.IsContextReady)
                throw new InvalidOperationException("Owned pre-host readiness notification failure");
        };
        var editor = new TextBox { DataContext = feature }; editor.Bind(TextBox.TextProperty, new Binding(nameof(HostedFeature.Text)));
        var local = new TextBox { Text = "Independent local workspace", Name = "local" };
        var host = new ConnectedContextHost { Feature = feature, View = editor };
        var window = new Window { Content = new StackPanel { Children = { local, host } }, Width = 600, Height = 500 };
        try
        {
            window.Show(); SettleAdmission(window); Assert.True(host.IsContextAdmitted); Assert.Contains(editor, host.GetVisualDescendants());
            session.HasConnectedDrafts = () => true; session.ProfileChoice = session.Profiles[1]; await session.ConfirmSwitchCommand.ExecuteAsync(null);
            SettleAdmission(window);
            Assert.False(session.IsContextReady); Assert.False(host.IsContextAdmitted); Assert.False(host.IsVisible); Assert.False(host.IsEnabled);
            Assert.Contains(editor, host.GetVisualDescendants()); Assert.False(editor.IsEffectivelyVisible); Assert.Equal(1, feature.Clears);
            Assert.True(local.IsEffectivelyVisible); Assert.True(local.IsEffectivelyEnabled); Assert.Equal("Independent local workspace", local.Text);
            failBegin = false; session.RestoreDraftsAsync = _ => { feature.Text = "Fresh recovered private draft"; return Task.CompletedTask; };
            await session.RefreshAccountCommand.ExecuteAsync(null); SettleAdmission(window);
            Assert.True(session.IsContextReady); Assert.True(host.IsContextAdmitted); Assert.Same(editor, host.View);
            Assert.Contains(editor, host.GetVisualDescendants()); Assert.Equal("Fresh recovered private draft", editor.Text);
            Assert.True(session.IsSignedIn); Assert.False(feature.Disposed);
        }
        finally { failBegin = false; window.Close(); }
    }

    [AvaloniaFact] public async Task BlockedRestoreHidesOneCachedViewUntilTheOwnedCompletionAndPreservesItsIdentity()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var feature = new HostedFeature(session) { Text = "Old partition editor" };
        var target = session.Profiles[1]; var editor = new TextBox { DataContext = feature };
        editor.Bind(TextBox.TextProperty, new Binding(nameof(HostedFeature.Text)));
        var host = new ConnectedContextHost { Feature = feature, View = editor };
        var window = new Window { Content = host, Width = 500, Height = 400 };
        var started = PresentationSignal(); var release = PresentationSignal();
        try
        {
            window.Show(); SettleAdmission(window); Assert.True(host.IsContextAdmitted);
            session.RestoreDraftsAsync = async _ => { started.TrySetResult(); await release.Task; feature.Text = "Target partition editor"; };
            session.HasConnectedDrafts = () => true; session.ProfileChoice = target;
            var switching = session.ConfirmSwitchCommand.ExecuteAsync(null); await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            SettleAdmission(window); Assert.False(host.IsContextAdmitted); Assert.False(host.IsVisible); Assert.Same(editor, host.View);
            Assert.True(session.IsChangingContext); Assert.Equal(target.Id, session.CurrentProfile!.Id); Assert.False(switching.IsCompleted);
            release.TrySetResult(); await switching; SettleAdmission(window);
            Assert.True(host.IsContextAdmitted); Assert.Contains(editor, host.GetVisualDescendants());
            Assert.Same(editor, host.View); Assert.Equal("Target partition editor", editor.Text); Assert.False(feature.Disposed);
        }
        finally { release.TrySetResult(); window.Close(); }
    }

    [AvaloniaFact] public async Task ReplacingTheBorrowedSourceRejectsOldSessionCallbacksWithoutDisposingEitherFeature()
    {
        var clock = new Clock(); var firstHttp = new Gateway(); var secondHttp = new Gateway();
        using var first = await CreateAsync(new Authorization(clock), clock, firstHttp);
        using var second = await CreateAsync(new Authorization(clock), clock, secondHttp);
        using var firstFeature = new HostedFeature(first); using var secondFeature = new HostedFeature(second);
        var firstChild = new TextBox { Text = "First actor child", DataContext = firstFeature }; var secondChild = new TextBox { Text = "Second actor child", DataContext = secondFeature };
        var host = new ConnectedContextHost { Feature = firstFeature, View = firstChild };
        var window = new Window { Content = host, Width = 500, Height = 400 };
        try
        {
            window.Show(); SettleAdmission(window); Assert.True(host.IsContextAdmitted);
            host.Feature = secondFeature; host.View = secondChild; SettleAdmission(window);
            Assert.True(host.IsContextAdmitted); Assert.Contains(secondChild, host.GetVisualDescendants()); Assert.DoesNotContain(firstChild, host.GetVisualDescendants());
            first.RestoreDraftsAsync = _ => Task.FromException(new InvalidOperationException("Old owner restoration failure"));
            first.HasConnectedDrafts = () => true; first.ProfileChoice = first.Profiles[1]; await first.ConfirmSwitchCommand.ExecuteAsync(null);
            SettleAdmission(window); Assert.False(first.IsContextReady); Assert.True(second.IsContextReady); Assert.True(host.IsContextAdmitted);
            Assert.Contains(secondChild, host.GetVisualDescendants()); Assert.False(firstFeature.Disposed); Assert.False(secondFeature.Disposed);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact] public async Task DetachedHostRemainsClosedForLateCompletionAndReusesItsChildOnlyAfterARealReattachment()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var feature = new HostedFeature(session);
        var child = new TextBox { Text = "Persistent borrowed child", DataContext = feature }; var host = new ConnectedContextHost { Feature = feature, View = child };
        var window = new Window { Content = host, Width = 500, Height = 400 };
        var started = PresentationSignal(); var release = PresentationSignal();
        try
        {
            window.Show(); SettleAdmission(window);
            session.RestoreDraftsAsync = async _ => { started.TrySetResult(); await release.Task; };
            session.HasConnectedDrafts = () => true; session.ProfileChoice = session.Profiles[1];
            var switching = session.ConfirmSwitchCommand.ExecuteAsync(null); await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            window.Content = null; SettleAdmission(window); Assert.False(host.IsContextAdmitted);
            release.TrySetResult(); await switching; Assert.True(session.IsContextReady); Assert.False(host.IsContextAdmitted);
            Assert.False(feature.Disposed); Assert.True(session.IsSignedIn);
            window.Content = host; SettleAdmission(window); Assert.True(host.IsContextAdmitted); Assert.Same(child, host.View);
            Assert.Contains(child, host.GetVisualDescendants());
        }
        finally { release.TrySetResult(); window.Close(); }
    }

    [AvaloniaFact] public async Task APartiallyPublishedAccountCannotShowTheRetainedEditorWhenPrivateClearAlsoFails()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var feature = new HostedFeature(session) { Text = "Retained old-account text", FailClear = true };
        var replacement = session.Account! with { AccountId = Guid.NewGuid(), DisplayName = "Synthetic next account" };
        var failPublication = true;
        session.PropertyChanged += (_, change) =>
        {
            if (failPublication && change.PropertyName == nameof(CloudSessionViewModel.IsSignedIn))
                throw new InvalidOperationException("Owned partial account notification failure");
        };
        var editor = new TextBox { DataContext = feature }; editor.Bind(TextBox.TextProperty, new Binding(nameof(HostedFeature.Text)));
        var host = new ConnectedContextHost { Feature = feature, View = editor };
        var window = new Window { Content = host, Width = 500, Height = 400 };
        try
        {
            window.Show(); SettleAdmission(window); Assert.True(host.IsContextAdmitted);
            http.Route = (request, _) => request.RequestUri!.AbsolutePath == "/api/v1/identity/me"
                ? Task.FromResult(PresentationJson(replacement, Aquavelle.Platform.Contracts.PlatformJsonContext.Default.AccountDto)) : null;
            await session.RefreshAccountCommand.ExecuteAsync(null); SettleAdmission(window);
            Assert.Equal(replacement.AccountId, session.Account!.AccountId); Assert.False(session.IsContextReady);
            Assert.False(host.IsContextAdmitted); Assert.False(editor.IsEffectivelyVisible); Assert.False(editor.IsEffectivelyEnabled);
            Assert.Equal("Retained old-account text", feature.Text); Assert.Same(editor, host.View);
            failPublication = false; feature.FailClear = false;
            session.RestoreDraftsAsync = _ => { feature.Text = "Restored next-account text"; return Task.CompletedTask; };
            await session.RefreshAccountCommand.ExecuteAsync(null); SettleAdmission(window);
            Assert.True(host.IsContextAdmitted); Assert.Same(editor, host.View); Assert.Equal("Restored next-account text", editor.Text);
        }
        finally { failPublication = false; feature.FailClear = false; window.Close(); }
    }

    [AvaloniaFact] public async Task CapturedOldContextCallbackCannotCloseAReplacementAdmittedDuringTheSamePublication()
    {
        var clock = new Clock(); var firstHttp = new Gateway(); var secondHttp = new Gateway();
        using var first = await CreateAsync(new Authorization(clock), clock, firstHttp);
        using var second = await CreateAsync(new Authorization(clock), clock, secondHttp);
        using var firstFeature = new HostedFeature(first); using var secondFeature = new HostedFeature(second);
        var firstChild = new TextBox { Text = "Previous actor editor", DataContext = firstFeature };
        var secondChild = new TextBox { Text = "Replacement actor editor", DataContext = secondFeature };
        var host = new ConnectedContextHost { Feature = firstFeature, View = firstChild };
        var replacementCalls = 0;
        // Session's real finite invocation snapshot captures the old host callback before this callback replaces its source.
        EventHandler replaceContext = (_, _) =>
        {
            replacementCalls++; host.Feature = secondFeature; host.View = secondChild;
            Assert.True(host.IsContextAdmitted); Assert.True(host.IsVisible);
        };
        first.ContextChanged += replaceContext;
        var window = new Window { Content = host, Width = 500, Height = 400 };
        try
        {
            window.Show(); SettleAdmission(window); Assert.True(host.IsContextAdmitted);
            first.HasConnectedDrafts = () => true; first.ProfileChoice = first.Profiles[1];
            await first.ConfirmSwitchCommand.ExecuteAsync(null); SettleAdmission(window);
            Assert.Equal(1, replacementCalls); Assert.True(second.IsContextReady); Assert.True(host.IsContextAdmitted);
            Assert.True(host.IsVisible); Assert.True(host.IsEnabled); Assert.Same(secondChild, host.Child);
            Assert.DoesNotContain(firstChild, host.GetVisualDescendants()); Assert.False(firstFeature.Disposed); Assert.False(secondFeature.Disposed);
        }
        finally { first.ContextChanged -= replaceContext; window.Close(); }
    }

    [AvaloniaFact] public async Task ActualChildAttachmentReplacementAcquiresOnlyTheLatestCohortAndKeepsItsNotifications()
    {
        var clock = new Clock(); var firstHttp = new Gateway(); var secondHttp = new Gateway();
        using var first = await CreateAsync(new Authorization(clock), clock, firstHttp);
        using var second = await CreateAsync(new Authorization(clock), clock, secondHttp);
        using var firstFeature = new HostedFeature(first); using var secondFeature = new HostedFeature(second);
        var firstChild = new TextBox { Text = "Obsolete attaching editor", DataContext = firstFeature };
        var secondChild = new TextBox { Text = "Latest attaching editor", DataContext = secondFeature };
        var host = new ConnectedContextHost { Feature = firstFeature, View = firstChild };
        var firstAttachments = 0; var secondAttachments = 0;
        firstChild.AttachedToVisualTree += (_, _) =>
        {
            firstAttachments++; host.Feature = secondFeature; host.View = secondChild;
            Assert.False(host.IsContextAdmitted);
        };
        secondChild.AttachedToVisualTree += (_, _) => secondAttachments++;
        var window = new Window { Content = host, Width = 500, Height = 400 };
        var started = PresentationSignal(); var release = PresentationSignal();
        try
        {
            window.Show(); SettleAdmission(window);
            Assert.Equal(1, firstAttachments); Assert.Equal(1, secondAttachments); Assert.True(host.IsContextAdmitted);
            Assert.Same(secondChild, host.Child); Assert.True(secondChild.IsEffectivelyVisible);
            first.HasConnectedDrafts = () => true; first.ProfileChoice = first.Profiles[1];
            await first.ConfirmSwitchCommand.ExecuteAsync(null); Assert.True(host.IsContextAdmitted);
            second.RestoreDraftsAsync = async _ => { started.TrySetResult(); await release.Task; };
            second.HasConnectedDrafts = () => true; second.ProfileChoice = second.Profiles[1];
            var pending = second.ConfirmSwitchCommand.ExecuteAsync(null);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10)); SettleAdmission(window);
            Assert.False(host.IsContextAdmitted); Assert.False(secondChild.IsEffectivelyVisible);
            release.TrySetResult(); await pending; SettleAdmission(window);
            Assert.True(host.IsContextAdmitted); Assert.Same(secondChild, host.Child);
            Assert.Equal(1, secondAttachments); Assert.False(firstFeature.Disposed); Assert.False(secondFeature.Disposed);
        }
        finally { release.TrySetResult(); window.Close(); }
    }

    private static void SettleAdmission(Window window)
    { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); }

    private sealed class HostedFeature(CloudSessionViewModel session) : ConnectedFeatureViewModel(session)
    {
        private string text = "";
        public string Text { get => text; set { text = value; OnPropertyChanged(nameof(Text)); } }
        public int Clears { get; private set; }
        public bool FailClear { get; set; }
        public bool Disposed { get; private set; }
        public override void ClearPrivateContext()
        { Clears++; if (FailClear) throw new InvalidOperationException("Owned host-feature clear failure"); Text = ""; }
        public override void Dispose() { Disposed = true; base.Dispose(); }
    }
}
