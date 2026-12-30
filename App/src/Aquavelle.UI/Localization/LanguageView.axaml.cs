// SPDX-License-Identifier: MPL-2.0
using System.Windows.Input;
using Avalonia.Controls;

namespace Aquavelle.UI.Localization;

public partial class LanguageView : UserControl
{
    public LanguageView() => InitializeComponent();

    // Exact declarations only; the original common publication owns source, slots and lifetime.
    internal (Button Target, Func<LanguageViewModel, ICommand?> ReadCommand,
        Func<LanguageViewModel, object?> ReadParameter)[] GetCommandTargetDeclarations() =>
    [
        (ImportPackAction, source => source.ImportPackCommand, _ => null),
        (RemovePackAction, source => source.RemovePackCommand, _ => null),
        (DiscardAction, source => source.DiscardCommand, _ => null),
        (SaveAction, source => source.SaveCommand, _ => null)
    ];
}
