// SPDX-License-Identifier: MPL-2.0
using Avalonia.Controls;
namespace Aquavelle.Presentation.Controls;
public partial class AssistantActionRowView : UserControl
{
    public AssistantActionRowView() => InitializeComponent();
    internal Button ExecuteTarget => ExecuteAction;
}
