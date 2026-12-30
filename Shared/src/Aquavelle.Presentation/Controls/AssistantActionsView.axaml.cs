// SPDX-License-Identifier: MPL-2.0
using Avalonia.Controls;
namespace Aquavelle.Presentation.Controls;
public partial class AssistantActionsView : UserControl
{
    public AssistantActionsView() => InitializeComponent();
    internal StackPanel RowsHost => Rows;
}
