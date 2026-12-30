// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Aquavelle.Presentation.Preferences;
using Innvt.Framework.Avalonia.Presentation;
namespace Aquavelle.Presentation.Controls;
public partial class AppearanceView : UserControl
{
    private readonly PresentationSubscriptions _recoverySubscriptions = new();
    private AppearanceViewModel? _subscribedAppearance;
    private bool _attached;

    public AppearanceView() => InitializeComponent();

    // One product renderer shared by the actual App and Tools shell factories; the receiver owns lifetime.
    public static void BuildOwned(PresentationTemplatePublication<object> publication)
    {
        ArgumentNullException.ThrowIfNull(publication);
        var view = new AppearanceView(); // Fresh and source-closed; receive it before materialization/readers.
        if (!publication.OwnView(view)) return;
        view.ApplyTemplate();
        (view.Presenter ?? throw new InvalidOperationException("The closed appearance view has no content presenter."))
            .UpdateChild();
        if (!publication.BindButton(view.KeepSessionOnlyAction,
            original => ((AppearanceViewModel)original).AcceptSessionOnlyCommand, _ => null)) return;
        publication.PublishDataContext();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        SyncRecoverySubscription();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        ClearRecoverySubscription();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_attached) SyncRecoverySubscription();
    }

    private void SyncRecoverySubscription()
    {
        ClearRecoverySubscription();
        if (!_attached || DataContext is not AppearanceViewModel vm) return;
        _subscribedAppearance = vm;
        _recoverySubscriptions.Begin();
        _recoverySubscriptions.TryAdd(() => vm.PropertyChanged += OnAppearancePropertyChanged,
            () => vm.PropertyChanged -= OnAppearancePropertyChanged);
        AppearanceRecoveryBanner.ApplyProjection(vm.RecoveryBannerProjection);
    }

    private void ClearRecoverySubscription()
    {
        _subscribedAppearance = null;
        var cleanup = new PresentationCleanup();
        _recoverySubscriptions.Clear(cleanup);
        cleanup.ThrowIfFailed();
    }

    private void OnAppearancePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_attached && ReferenceEquals(sender, _subscribedAppearance) && DataContext is AppearanceViewModel vm)
            AppearanceRecoveryBanner.ApplyProjection(vm.RecoveryBannerProjection);
    }
}
