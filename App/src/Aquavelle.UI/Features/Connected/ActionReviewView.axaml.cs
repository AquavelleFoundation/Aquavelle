// SPDX-License-Identifier: MPL-2.0
using System.Windows.Input;
using Avalonia.Controls;
using Avalonia.Data;
namespace Aquavelle.UI.Features.Connected;
public partial class ActionReviewView : UserControl
{
    public ActionReviewView() => InitializeComponent();
    // Sole converted factory calls this after actual OwnView/materialization while DC is still null.
    // Keep raw bindings for other existing consumers. Retain every exact receiver before its Dispose
    // so an entered/failed remover remains rooted by the original publication's owned view; no retry.
    private BindingExpressionBase?[]? originalCommandBindings;
    private BindingExpressionBase? originalDataContextBinding;
    internal (Button Target, Func<ActionReviewViewModel, ICommand?> ReadCommand,
        Func<ActionReviewViewModel, object?> ReadParameter)[] PrepareOwnedCommandTargets(bool retireOriginalDataContextBinding = false)
    {
        if (DataContext is not null || originalCommandBindings is not null)
            throw new InvalidOperationException("The Review command source has already been exposed or prepared.");
        var targets = GetCommandTargetDeclarations();
        originalCommandBindings = new BindingExpressionBase?[targets.Length];
        if (retireOriginalDataContextBinding)
            originalDataContextBinding = BindingOperations.GetBindingExpressionBase(this, DataContextProperty)
                ?? throw new InvalidOperationException("The original nested Review source binding was not received.");
        for (var i = 0; i < targets.Length; i++)
            originalCommandBindings[i] = BindingOperations.GetBindingExpressionBase(targets[i].Target, Button.CommandProperty)
                ?? throw new InvalidOperationException("The original Review command binding was not received.");
        if (retireOriginalDataContextBinding)
        {
            originalDataContextBinding!.Dispose();
            if (BindingOperations.GetBindingExpressionBase(this, DataContextProperty) is not null)
                throw new InvalidOperationException("The original nested Review source binding did not retire.");
        }
        for (var i = 0; i < targets.Length; i++)
        {
            originalCommandBindings[i]!.Dispose();
            if (BindingOperations.GetBindingExpressionBase(targets[i].Target, Button.CommandProperty) is not null)
                throw new InvalidOperationException("The original Review command binding did not retire.");
        }
        return targets;
    }

    internal (Button Target, Func<ActionReviewViewModel, ICommand?> ReadCommand,
        Func<ActionReviewViewModel, object?> ReadParameter)[] GetCommandTargetDeclarations() =>
    [
        (ApproveAction, source => source.ApproveCommand, _ => null),
        (CheckReceiptAction, source => source.CheckReceiptCommand, _ => null),
        (CloseAction, source => source.CloseCommand, _ => null),
        (LoadHistoryAction, source => source.LoadHistoryCommand, _ => null),
        (MoreHistoryAction, source => source.MoreHistoryCommand, _ => null),
        (CheckHistoryReceiptAction, source => source.CheckHistoryReceiptCommand, _ => null),
    ];
}
