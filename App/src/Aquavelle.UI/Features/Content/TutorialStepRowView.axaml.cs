// SPDX-License-Identifier: MPL-2.0
using System.Collections.ObjectModel;
using System.Windows.Input;
using Aquavelle.Platform.Contracts;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;

namespace Aquavelle.UI.Features.Content;

public partial class TutorialStepRowView : StackPanel
{
    public TutorialStepRowView() => InitializeComponent();
    private BindingExpressionBase?[]? originalBindings;
    internal (Button Target, Func<TutorialStepDto, ICommand?> Command, Func<TutorialStepDto, object?> Parameter)[]
        PrepareOwnedTargets(DocumentsViewModel owner, ObservableCollection<TutorialStepDto> rows, object? cohort, int index)
    {
        if (DataContext is not null || originalBindings is not null)
            throw new InvalidOperationException("The original tutorial row was already exposed or prepared.");
        var buttons = new[] { MoveTutorialStepEarlierAction, MoveTutorialStepLaterAction, RemoveTutorialStepAction };
        AvaloniaProperty[] properties = [Button.CommandProperty, Button.CommandParameterProperty];
        originalBindings = new BindingExpressionBase?[6];
        for (var i = 0; i < buttons.Length; i++)
            for (var p = 0; p < properties.Length; p++)
                originalBindings[i * 2 + p] = BindingOperations.GetBindingExpressionBase(buttons[i], properties[p])
                    ?? throw new InvalidOperationException("The original tutorial row binding was not received.");
        for (var i = 0; i < buttons.Length; i++)
            for (var p = 0; p < properties.Length; p++)
            {
                originalBindings[i * 2 + p]!.Dispose();
                if (BindingOperations.GetBindingExpressionBase(buttons[i], properties[p]) is not null)
                    throw new InvalidOperationException("The original tutorial row binding did not retire.");
            }
        void RequireOriginal(TutorialStepDto row)
        {
            if (!owner.IsCurrentTutorialRow(rows, cohort, index, row))
                throw new InvalidOperationException("The original tutorial row is no longer the current exact member.");
        }
        return
        [
            (buttons[0], row => { RequireOriginal(row); return owner.MoveSelectedStepEarlierCommand; }, row => { RequireOriginal(row); return row; }),
            (buttons[1], row => { RequireOriginal(row); return owner.MoveSelectedStepLaterCommand; }, row => { RequireOriginal(row); return row; }),
            (buttons[2], row => { RequireOriginal(row); return owner.RemoveTutorialStepCommand; }, row => { RequireOriginal(row); return row; })
        ];
    }
}
