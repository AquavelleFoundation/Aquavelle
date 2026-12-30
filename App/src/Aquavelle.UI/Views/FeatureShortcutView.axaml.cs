// SPDX-License-Identifier: MPL-2.0
using System.Windows.Input;
using Avalonia.Controls;
using Aquavelle.UI.Shell;

namespace Aquavelle.UI.Views;

public partial class FeatureShortcutView : UserControl
{
    public FeatureShortcutView() => InitializeComponent();

    // One typed declaration consumed by the same original common child publication.
    internal (Button Target, Func<FeatureShortcut, ICommand?> ReadCommand,
        Func<FeatureShortcut, object?> ReadParameter)[] GetCommandTargetDeclarations() =>
    [
        (OpenShortcutAction, source => source.OpenCommand, _ => null)
    ];
}
