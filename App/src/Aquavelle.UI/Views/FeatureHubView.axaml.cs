// SPDX-License-Identifier: MPL-2.0
using Avalonia.Controls;
namespace Aquavelle.UI.Views;
public partial class FeatureHubView : UserControl
{
    public FeatureHubView() => InitializeComponent();
    internal StackPanel ShortcutRowsHost => ShortcutRows;
}
