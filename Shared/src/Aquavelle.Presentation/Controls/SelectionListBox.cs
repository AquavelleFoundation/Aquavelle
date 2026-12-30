// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;

namespace Aquavelle.Presentation.Controls;

/// <summary>A ListBox whose bound selection survives synchronized ItemsSource/selection transitions in Avalonia 12 without spurious null writebacks.</summary>
public sealed class SelectionListBox : ListBox
{
    public static readonly StyledProperty<object?> BoundSelectedItemProperty =
        AvaloniaProperty.Register<SelectionListBox, object?>(
            nameof(BoundSelectedItem),
            defaultValue: null,
            defaultBindingMode: BindingMode.TwoWay);

    private bool _syncingSelection;

    protected override Type StyleKeyOverride => typeof(ListBox);

    public object? BoundSelectedItem
    {
        get => GetValue(BoundSelectedItemProperty);
        set => SetValue(BoundSelectedItemProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property == ItemsSourceProperty)
        {
            var wasSyncing = _syncingSelection;
            _syncingSelection = true;
            try
            {
                base.OnPropertyChanged(change);
            }
            finally
            {
                _syncingSelection = wasSyncing;
            }
            SyncSelectionToControl();
            return;
        }

        base.OnPropertyChanged(change);
        if (change.Property == BoundSelectedItemProperty)
        {
            SyncSelectionToControl();
        }
        else if (change.Property == SelectedItemProperty && !_syncingSelection)
        {
            SetCurrentValue(BoundSelectedItemProperty, change.NewValue);
        }
    }

    private void SyncSelectionToControl()
    {
        if (_syncingSelection) return;
        _syncingSelection = true;
        try
        {
            var target = BoundSelectedItem;
            if (target is null)
            {
                SelectedItem = null;
                return;
            }

            var found = false;
            foreach (var item in ItemsView)
            {
                if (Equals(item, target))
                {
                    found = true;
                    break;
                }
            }

            SelectedItem = found ? target : null;
        }
        finally
        {
            _syncingSelection = false;
        }
    }
}
