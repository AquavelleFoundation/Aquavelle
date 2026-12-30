// SPDX-License-Identifier: MPL-2.0
using Avalonia.Controls;
namespace Aquavelle.UI.Features.Welcome;
public partial class WelcomeActionsBar : UserControl
{
    public WelcomeActionsBar() => InitializeComponent();
    internal Button MemberButton => SelectMemberModeAction;
    internal Button VendorButton => SelectVendorModeAction;
    internal Button EnterButton => EnterStreamAction;
}
