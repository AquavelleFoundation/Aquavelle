// SPDX-License-Identifier: MPL-2.0
using System.Windows.Input;
using Avalonia.Controls;
namespace Aquavelle.UI.Features.Connected;
public partial class CloudSessionView : UserControl
{
    public CloudSessionView() => InitializeComponent();
    // The original visibility/enablement branches stay in AXAML. In particular,
    // CancelPending remains outside !IsBusy; Primary does not introduce a domain-busy gate.
    internal (Button Target, Func<CloudSessionViewModel, ICommand?> ReadCommand,
        Func<CloudSessionViewModel, object?> ReadParameter)[] GetCommandTargetDeclarations() =>
    [
        (CancelPendingAction, source => source.CancelPendingCommand, _ => null),
        (DisconnectAction, source => source.DisconnectCommand, _ => null),
        (ConnectAction, source => source.ConnectCommand, _ => null),
        (ForgetSavedSignInAction, source => source.SignOutCommand, _ => null),
        (DiscardConnectionAction, source => source.DiscardConnectionCommand, _ => null),
        (ConfigureConnectionAction, source => source.ConfigureCommand, _ => null),
        (CheckServerDeclarationsAction, source => source.CheckServerDeclarationsCommand, _ => null),
        (SignInAction, source => source.SignInCommand, _ => null),
        (ConfirmProfileSwitchAction, source => source.ConfirmSwitchCommand, _ => null),
        (CancelProfileSwitchAction, source => source.CancelSwitchCommand, _ => null),
        (RefreshAccountAction, source => source.RefreshAccountCommand, _ => null),
        (SignOutAction, source => source.SignOutCommand, _ => null),
        (DiscardProfileCreationAction, source => source.DiscardProfileCreationCommand, _ => null),
        (CreateProfileAction, source => source.CreateProfileCommand, _ => null)
    ];
}
