// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Features.Connected;

/// <summary>App-only private presentation admission. Borrows one feature and cached child; never grants server permission.</summary>
public sealed class ConnectedContextHost : Decorator
{
    public static readonly StyledProperty<ConnectedFeatureViewModel?> FeatureProperty =
        AvaloniaProperty.Register<ConnectedContextHost, ConnectedFeatureViewModel?>(nameof(Feature));
    public static readonly StyledProperty<Control?> ViewProperty =
        AvaloniaProperty.Register<ConnectedContextHost, Control?>(nameof(View));
    public static readonly DirectProperty<ConnectedContextHost, bool> IsContextAdmittedProperty =
        AvaloniaProperty.RegisterDirect<ConnectedContextHost, bool>(nameof(IsContextAdmitted), host => host.IsContextAdmitted);

    private readonly PresentationSubscriptions subscriptions = new();
    private ConnectedFeatureViewModel? owner;
    private Control? borrowedView;
    private object revision = new();
    private object? registration, cleanupRegistration;
    private bool attached;
    private bool bound;
    private bool admitted;
    private bool closeNoticePending;
    private bool cleanupHeld;
    private bool replacing;
    private bool replacementPending;

    // These are the exact common receiver callbacks, not a second presentation/domain owner.
    private Action<PresentationCleanup>? ownedClose, ownedRetry;
    private Func<bool>? ownedComplete, ownedCleanupHeld;
    private bool ownedRetired;
    private AvaloniaProperty? originalOwnedProperty;
    private object? originalOwnedValue;

    internal void RetainOwnedPublication<T>(PresentationTemplatePublication<T> publication) where T : class
    {
        if (ownedClose is not null) throw new InvalidOperationException("This fresh Host already received its original publication.");
        ownedClose = publication.Close; ownedRetry = publication.RetryCleanup;
        ownedComplete = publication.TryComplete; ownedCleanupHeld = () => publication.IsCleanupHeld;
    }
    // Each initial owned setter is consumed before its first borrowed notification, so a nested foreign
    // Feature/View/Child/DC write cannot inherit its allowance, including an equal-looking A/B/A.
    private void OriginalOwnedInput(AvaloniaProperty property, object? value, Action original)
    {
        if (originalOwnedProperty is not null || ownedRetired)
            throw new InvalidOperationException("The original Host source publication is no longer current.");
        originalOwnedProperty = property; originalOwnedValue = value;
        try { original(); }
        finally { originalOwnedProperty = null; originalOwnedValue = null; }
    }
    internal void InstallOwnedView(Control view)
    {
        OriginalOwnedInput(ViewProperty, view, () => SetValue(ViewProperty, view));
        if (ownedRetired) return;
        OriginalOwnedInput(ChildProperty, view, () => Child = view);
    }
    internal bool PublishOwnedSource<T>(PresentationTemplatePublication<T> publication,
        ConnectedFeatureViewModel feature, Control view) where T : class
    {
        if (ownedRetired || !ReferenceEquals(View, view) || !ReferenceEquals(Child, view)) return false;
        OriginalOwnedInput(FeatureProperty, feature, () => SetValue(FeatureProperty, feature));
        if (ownedRetired) return false;
        var published = false;
        OriginalOwnedInput(DataContextProperty, feature, () => published = publication.PublishDataContext());
        return published && !ownedRetired && ReferenceEquals(Feature, feature)
            && ReferenceEquals(View, view) && ReferenceEquals(Child, view) && ReferenceEquals(view.DataContext, feature);
    }
    private void RetireOwned(PresentationCleanup cleanup)
    {
        if (ownedClose is null || ownedRetired) return;
        ownedRetired = true; // Pure permanent closure before the common receiver's borrowed cleanup.
        Aquavelle.Presentation.Controls.WorkspaceShell.MarkScopeRetired(this);
        cleanup.Attempt(() => ownedClose(cleanup));
    }
    private void BeforeOriginalInput()
    {
        var cleanup = new PresentationCleanup(); RetireOwned(cleanup); CompleteCleanup(cleanup);
    }
    public ConnectedFeatureViewModel? Feature
    {
        get => GetValue(FeatureProperty);
        set { if (!ReferenceEquals(Feature, value)) BeforeOriginalInput(); SetValue(FeatureProperty, value); }
    }
    public Control? View
    {
        get => GetValue(ViewProperty);
        set { if (!ReferenceEquals(View, value)) BeforeOriginalInput(); SetValue(ViewProperty, value); }
    }
    public bool IsContextAdmitted => admitted && Current(revision, owner, borrowedView);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        var source = change.Property == FeatureProperty || change.Property == ViewProperty;
        var ownedSource = source || change.Property == ChildProperty || change.Property == DataContextProperty;
        if (!source && (ownedClose is null || !ownedSource)) { base.OnPropertyChanged(change); return; }
        var original = ownedSource && ReferenceEquals(originalOwnedProperty, change.Property)
            && ReferenceEquals(originalOwnedValue, change.NewValue);
        if (ownedSource) { originalOwnedProperty = null; originalOwnedValue = null; }
        var cleanup = new PresentationCleanup();
        if (ownedSource && !original) RetireOwned(cleanup); // Also covers actual styled/binding input paths.
        // The old input is closed before base/styled observers. Existing raw Host rebind policy remains local.
        if (source) cleanup.Attempt(ReplaceSource);
        if (ownedRetired) Close(cleanup, revision);
        cleanup.Attempt(() => base.OnPropertyChanged(change));
        CompleteCleanup(cleanup);
    }
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e); attached = true; ReplaceSource();
    }
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        attached = false; revision = new();
        var cleanup = new PresentationCleanup();
        RetireOwned(cleanup); Close(cleanup, revision); ReleaseSource(cleanup);
        cleanup.Attempt(() => base.OnDetachedFromVisualTree(e));
        CompleteCleanup(cleanup);
    }

    private bool Current(object expected, ConnectedFeatureViewModel? feature, Control? view) =>
        attached && bound && !ownedRetired && ownedCleanupHeld?.Invoke() != true
        && registration is not null && !cleanupHeld && !subscriptions.IsCleanupHeld
        && ReferenceEquals(expected, revision) && feature is not null && view is not null
        && ReferenceEquals(feature, owner) && ReferenceEquals(feature, Feature)
        && ReferenceEquals(view, borrowedView) && ReferenceEquals(view, View) && ReferenceEquals(view, Child)
        && ReferenceEquals(view.DataContext, feature)
        && feature.Session.IsContextReady && !feature.Session.IsChangingContext && feature.Session.AcceptsConnectedWork
        && (feature is not Aquavelle.UI.Features.Community.CommunityViewModel grove || grove.IsPresentationAlive);

    private bool RegistrationCurrent(object expected, ConnectedFeatureViewModel feature, Control view) =>
        attached && bound && !ownedRetired && ReferenceEquals(expected, registration)
        && ReferenceEquals(feature, owner) && ReferenceEquals(feature, Feature)
        && ReferenceEquals(view, borrowedView) && ReferenceEquals(view, View) && ReferenceEquals(view, Child);

    private void ReplaceSource()
    {
        revision = new(); replacementPending = true;
        closeNoticePending |= admitted; admitted = false;
        if (replacing) return; // Nested visual callbacks request a later pass; they never acquire into this cohort.
        replacing = true; var cleanup = new PresentationCleanup();
        try
        {
            do
            {
                replacementPending = false; var expected = revision;
                Close(cleanup, expected); ReleaseSource(cleanup);
                if (cleanup.FailureCount != 0) break;
                if (!ReferenceEquals(expected, revision)) continue;
                if (!attached || ownedRetired || ownedCleanupHeld?.Invoke() == true
                    || cleanupHeld || subscriptions.IsCleanupHeld
                    || Feature is not { } feature || View is not { } view) continue;
                owner = feature; borrowedView = view; var cohort = new object(); registration = cohort;
                bool AcquiringCurrent() => ReferenceEquals(expected, revision) && attached
                    && ReferenceEquals(cohort, registration) && ReferenceEquals(feature, Feature) && ReferenceEquals(view, View);
                try
                {
                    subscriptions.Begin(); var session = feature.Session;
                    // Ordinary Decorator custody; no renderer, freshness or layout policy is duplicated.
                    Child = view;
                    // Child attachment may synchronously replace either input before any handler is acquired.
                    EventHandler beforeInput = (sender, args) => OnPresentationInputChanging(cohort, feature, view, sender, args);
                    EventHandler context = (sender, args) => OnContextChanged(cohort, feature, view, sender, args);
                    PropertyChangedEventHandler sessionChanged = (sender, args) => OnSessionChanged(cohort, feature, view, sender, args);
                    PropertyChangedEventHandler featureChanged = (sender, args) => OnFeatureChanged(cohort, feature, view, sender, args);
                    EventHandler viewChanged = (sender, args) => OnViewContextChanged(cohort, feature, view, sender, args);
                    if (AcquiringCurrent() && subscriptions.TryAdd(() => session.PresentationInputChanging += beforeInput, () => session.PresentationInputChanging -= beforeInput)
                        && AcquiringCurrent() && subscriptions.TryAdd(() => session.ContextChanged += context, () => session.ContextChanged -= context)
                        && AcquiringCurrent() && subscriptions.TryAdd(() => session.PropertyChanged += sessionChanged, () => session.PropertyChanged -= sessionChanged)
                        && AcquiringCurrent() && subscriptions.TryAdd(() => feature.PropertyChanged += featureChanged, () => feature.PropertyChanged -= featureChanged)
                        && AcquiringCurrent() && subscriptions.TryAdd(() => view.DataContextChanged += viewChanged, () => view.DataContextChanged -= viewChanged)
                        && AcquiringCurrent())
                    { bound = true; Publish(cleanup, expected, feature, view); }
                    else ReleaseSource(cleanup);
                }
                catch (Exception error)
                {
                    cleanup.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw());
                    ReleaseSource(cleanup);
                }
            } while (replacementPending && cleanup.FailureCount == 0);
            if (cleanup.FailureCount != 0) { Close(cleanup, revision); ReleaseSource(cleanup); }
        }
        finally { replacing = false; }
        CompleteCleanup(cleanup);
    }

    private void OnPresentationInputChanging(object cohort, ConnectedFeatureViewModel feature, Control view, object? sender, EventArgs args)
    {
        if (!ReferenceEquals(sender, feature.Session)
            || !ReferenceEquals(feature, owner) || !ReferenceEquals(feature, Feature)
            || !ReferenceEquals(view, borrowedView) || !ReferenceEquals(view, View) || !ReferenceEquals(view, Child)
            || !(ReferenceEquals(registration, cohort)
                || registration is null && ReferenceEquals(cleanupRegistration, cohort))) return;
        // A held old remover can still hide its exact retained old frame after logical unbind.
        // A genuinely newer same-Host A/B/A registration has a different cohort and refuses this old notice.
        revision = new(); var expected = revision; var cleanup = new PresentationCleanup();
        // Common retirement may hold; the original private mask is still independently attempted before Session input.
        RetireOwned(cleanup); Close(cleanup, expected); CompleteCleanup(cleanup, expected);
    }

    private void OnContextChanged(object cohort, ConnectedFeatureViewModel feature, Control view, object? sender, EventArgs args)
    {
        if (!ReferenceEquals(sender, feature.Session) || !RegistrationCurrent(cohort, feature, view)) return;
        // A captured old callback cannot close a replacement registration, even for the same owner/view.
        revision = new(); var expected = revision; var cleanup = new PresentationCleanup();
        RetireOwned(cleanup); Close(cleanup, expected); CompleteCleanup(cleanup, expected);
    }
    private void OnSessionChanged(object cohort, ConnectedFeatureViewModel feature, Control view, object? sender, PropertyChangedEventArgs args)
    {
        if (!ReferenceEquals(sender, feature.Session) || !RegistrationCurrent(cohort, feature, view)
            || args.PropertyName is not (nameof(CloudSessionViewModel.IsContextReady) or nameof(CloudSessionViewModel.IsChangingContext)
                or nameof(CloudSessionViewModel.AcceptsConnectedWork))) return;
        revision = new(); var expected = revision; var cleanup = new PresentationCleanup(); RetireOwned(cleanup); Close(cleanup, expected);
        // Transient completion never reopens private content; only the completed readiness outcome may do so.
        if ((args.PropertyName is nameof(CloudSessionViewModel.IsContextReady) or nameof(CloudSessionViewModel.AcceptsConnectedWork))
            && cleanup.FailureCount == 0
            && RegistrationCurrent(cohort, feature, view)) Publish(cleanup, expected, feature, view);
        CompleteCleanup(cleanup, expected);
    }
    private void OnFeatureChanged(object cohort, ConnectedFeatureViewModel feature, Control view, object? sender, PropertyChangedEventArgs args)
    {
        if (!ReferenceEquals(sender, feature) || !RegistrationCurrent(cohort, feature, view)
            || args.PropertyName != nameof(Aquavelle.UI.Features.Community.CommunityViewModel.IsPresentationAlive)) return;
        revision = new(); var expected = revision; var cleanup = new PresentationCleanup();
        RetireOwned(cleanup); Close(cleanup, expected); CompleteCleanup(cleanup, expected);
    }
    private void OnViewContextChanged(object cohort, ConnectedFeatureViewModel feature, Control view, object? sender, EventArgs args)
    {
        if (!ReferenceEquals(sender, view) || !RegistrationCurrent(cohort, feature, view)) return;
        // Unexpected view rebinding closes presentation; identity alone never reopens it.
        revision = new(); var expected = revision; var cleanup = new PresentationCleanup();
        RetireOwned(cleanup); Close(cleanup, expected); CompleteCleanup(cleanup, expected);
    }

    private void Publish(PresentationCleanup cleanup, object expected, ConnectedFeatureViewModel? feature, Control? view)
    {
        void AttemptCurrent(Action action)
        { if (cleanup.FailureCount == 0 && Current(expected, feature, view)) cleanup.Attempt(action); }
        AttemptCurrent(() => IsVisible = true); AttemptCurrent(() => IsEnabled = true);
        if (cleanup.FailureCount == 0 && Current(expected, feature, view))
        {
            admitted = true; cleanup.Attempt(() => RaisePropertyChanged(IsContextAdmittedProperty, false, true));
            // Service only the same received receiver at this actual readiness edge; never rebuild/register here.
            if (cleanup.FailureCount == 0 && Current(expected, feature, view) && ownedComplete is not null)
                cleanup.Attempt(() => ownedComplete());
        }
        if (cleanup.FailureCount != 0 || !Current(expected, feature, view)) Close(cleanup, expected);
    }
    private void Close(PresentationCleanup cleanup, object expected)
    {
        if (!ReferenceEquals(expected, revision)) return;
        closeNoticePending |= admitted; admitted = false; // Logical closure precedes external visual callbacks.
        if (ReferenceEquals(expected, revision)) cleanup.Attempt(() => IsEnabled = false);
        if (ReferenceEquals(expected, revision)) cleanup.Attempt(() => IsVisible = false);
        if (closeNoticePending && ReferenceEquals(expected, revision))
        { closeNoticePending = false; cleanup.Attempt(() => RaisePropertyChanged(IsContextAdmittedProperty, true, false)); }
    }
    private void ReleaseSource(PresentationCleanup cleanup)
    {
        var retiring = registration ?? cleanupRegistration;
        var retiringOwner = owner; var retiringView = borrowedView;
        bound = false; registration = null; cleanupRegistration = retiring;
        subscriptions.Clear(cleanup);
        // Held removers retain their exact old cohort as well as owner/view. An old completion cannot drop a newer one.
        if (!subscriptions.IsCleanupHeld && registration is null && ReferenceEquals(cleanupRegistration, retiring)
            && ReferenceEquals(owner, retiringOwner) && ReferenceEquals(borrowedView, retiringView))
        { owner = null; borrowedView = null; cleanupRegistration = null; }
    }
    private void CompleteCleanup(PresentationCleanup cleanup, object? expected = null)
    {
        // A stale callback reports its own errors without changing a later cohort's admission or custody.
        if (expected is null || ReferenceEquals(expected, revision)) cleanupHeld |= cleanup.FailureCount != 0 || subscriptions.IsCleanupHeld;
        cleanup.ThrowIfFailed();
    }

    /// <summary>Explicit quiescent borrowed-view recovery only; never retries a platform action.</summary>
    public void RefreshPresentation()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (replacing) throw new InvalidOperationException("Private view cleanup recovery requires a quiescent host.");
        replacing = true; revision = new(); var cleanup = new PresentationCleanup();
        try
        {
            Close(cleanup, revision);
            if (ownedCleanupHeld?.Invoke() == true && ownedRetry is not null)
                cleanup.Attempt(() => ownedRetry(cleanup));
            if (subscriptions.IsCleanupHeld) cleanup.Attempt(() => subscriptions.RetryCleanup(cleanup));
            if (cleanup.FailureCount == 0 && !subscriptions.IsCleanupHeld) cleanupHeld = false;
        }
        finally { replacing = false; }
        if (cleanup.FailureCount == 0 && !subscriptions.IsCleanupHeld && !ownedRetired) ReplaceSource();
        CompleteCleanup(cleanup);
    }
}
