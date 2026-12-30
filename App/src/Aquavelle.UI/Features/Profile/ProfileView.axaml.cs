// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Windows.Input;
using Avalonia.Controls;
using Avalonia.Threading;
namespace Aquavelle.UI.Features.Profile;
public partial class ProfileView : UserControl
{
    private LocalProfileViewModel? _viewModel;
    private int _attachmentVersion;
    public ProfileView()
    {
        InitializeComponent();
        AttachedToVisualTree += (_, _) =>
        {
            _attachmentVersion++;
            _viewModel = DataContext as LocalProfileViewModel;
            if (_viewModel is not null) _viewModel.PropertyChanged += OnChanged;
            UpdateValidation(false);
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _attachmentVersion++;
            if (_viewModel is not null) _viewModel.PropertyChanged -= OnChanged;
            _viewModel = null;
        };
    }
    private void OnChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(LocalProfileViewModel.ValidationTarget)) return;
        UpdateValidation(true);
    }
    private void UpdateValidation(bool moveFocus)
    {
        NameField.Classes.Set("invalid", _viewModel?.ValidationTarget == "displayName");
        CurrencyField.Classes.Set("invalid", _viewModel?.ValidationTarget == "preferredCurrency");
        if (!moveFocus) return;
        var viewModel = _viewModel;
        var version = _attachmentVersion;
        Dispatcher.UIThread.Post(() =>
        {
            if (version != _attachmentVersion || viewModel is null || !ReferenceEquals(_viewModel, viewModel) || viewModel.IsSaving) return;
            if (viewModel.ValidationTarget == "displayName") NameField.Focus();
            else if (viewModel.ValidationTarget == "preferredCurrency") CurrencyField.Focus();
        });
    }
    // The same exact declarations serve the owned direct route and the parent's owned local child.
    internal (Button Target, Func<LocalProfileViewModel, ICommand?> ReadCommand,
        Func<LocalProfileViewModel, object?> ReadParameter)[] GetCommandTargetDeclarations() =>
    [
        (InitializeAction, source => source.InitializeCommand, _ => null),
        (SaveProfile, source => source.SaveCommand, _ => null),
        (DiscardAction, source => source.DiscardCommand, _ => null),
        (SaveCancelAction, source => source.SaveCancelCommand, _ => null)
    ];
}
