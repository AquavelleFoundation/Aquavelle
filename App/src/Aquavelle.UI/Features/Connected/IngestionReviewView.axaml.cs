// SPDX-License-Identifier: MPL-2.0
using System.Windows.Input;
using Avalonia.Controls;
using Avalonia.Data;
namespace Aquavelle.UI.Features.Connected;
public partial class IngestionReviewView : UserControl
{
    public IngestionReviewView() => InitializeComponent();
    // Called only after actual OwnView/materialization and before this owned instance exposes its source.
    // Raw legacy consumers keep their bindings. Retain every exact receiver before any remover; no retry.
    private BindingExpressionBase?[]? originalCommandBindings;
    internal (Button Target, Func<IngestionReviewViewModel, ICommand?> ReadCommand,
        Func<IngestionReviewViewModel, object?> ReadParameter)[] PrepareOwnedCommandTargets()
    {
        if (DataContext is not null || originalCommandBindings is not null)
            throw new InvalidOperationException("The fixed source has already been exposed or prepared.");
        var targets = GetCommandTargetDeclarations();
        originalCommandBindings = new BindingExpressionBase?[targets.Length + 1];
        originalCommandBindings[0] = BindingOperations.GetBindingExpressionBase(this, DataContextProperty)
            ?? throw new InvalidOperationException("The original nested source binding was not received.");
        for (var i = 0; i < targets.Length; i++)
            originalCommandBindings[i + 1] = BindingOperations.GetBindingExpressionBase(targets[i].Target, Button.CommandProperty)
                ?? throw new InvalidOperationException("The original command binding was not received.");
        originalCommandBindings[0]!.Dispose();
        if (BindingOperations.GetBindingExpressionBase(this, DataContextProperty) is not null)
            throw new InvalidOperationException("The original nested source binding did not retire.");
        for (var i = 0; i < targets.Length; i++)
        {
            originalCommandBindings[i + 1]!.Dispose();
            if (BindingOperations.GetBindingExpressionBase(targets[i].Target, Button.CommandProperty) is not null)
                throw new InvalidOperationException("The original command binding did not retire.");
        }
        return targets;
    }

    internal (Button Target, Func<IngestionReviewViewModel, ICommand?> ReadCommand,
        Func<IngestionReviewViewModel, object?> ReadParameter)[] GetCommandTargetDeclarations() =>
    [
        (LoadSourcesAction, source => source.LoadSourcesCommand, _ => null),
        (FetchAction, source => source.FetchCommand, _ => null),
        (RefreshAction, source => source.RefreshCommand, _ => null),
        (MoreAction, source => source.MoreCommand, _ => null),
        (InspectAction, source => source.InspectCommand, _ => null),
        (AcceptAction, source => source.AcceptCommand, _ => null),
        (OpenAdoptedAction, source => source.OpenAdoptedCommand, _ => null),
        (RejectAction, source => source.RejectCommand, _ => null),
    ];
}
