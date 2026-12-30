// SPDX-License-Identifier: MPL-2.0
using System.Windows.Input;
using Avalonia.Controls;
using Innvt.Framework.Avalonia.Controls;
namespace Aquavelle.UI.Features.Assistant;
public partial class ConnectedAssistantView : UserControl
{
    public ConnectedAssistantView() => InitializeComponent();
    internal ExplicitTemplatePresenter ReviewPlaceholder => ReviewPresenter;
    internal (Button Target, Func<ConnectedAssistantViewModel, ICommand?> ReadCommand,
        Func<ConnectedAssistantViewModel, object?> ReadParameter)[] GetCommandTargetDeclarations() =>
    [
        (RefreshAction, source => source.RefreshCommand, _ => null),
        (RefreshExternalSearchesAction, source => source.RefreshExternalSearchesCommand, _ => null),
        (CheckUploadRecipientsAction, source => source.RefreshMediaUploadRecipientsCommand, _ => null),
        (AddImageAction, source => source.AddImageCommand, _ => null),
        (RunAssistantAction, source => source.RunAssistantCommand, _ => null),
        (ClearDraftAction, source => source.ClearDraftCommand, _ => null),
        (RecoveryLoadHistoryAction, source => source.LoadHistoryCommand, _ => null),
        (StartSeparateRequestAction, source => source.StartSeparateRequestCommand, _ => null),
        (CancelRunAction, source => source.CancelRunCommand, _ => null),
        (ReviewProposalAction, source => source.ReviewProposalCommand, _ => null),
        (LoadHistoryAction, source => source.LoadHistoryCommand, _ => null),
        (LoadConversationAction, source => source.LoadConversationCommand, _ => null),
        (ContinueConversationAction, source => source.ContinueConversationCommand, _ => null),
        (CreateIntegrationAction, source => source.CreateIntegrationCommand, _ => null),
        (PrepareEnrollmentAction, source => source.PrepareEnrollmentCommand, _ => null),
        (AllowSessionConsentAction, source => source.LocalSessionConsent.AllowForSessionCommand, _ => null),
        (DenySessionConsentAction, source => source.LocalSessionConsent.DenyNotNowCommand, _ => null),
        (RevokeSessionConsentAction, source => source.LocalSessionConsent.RevokeAccessCommand, _ => null),
        (RefreshNativeCapabilitiesAction, source => source.LocalSessionConsent.RefreshNativeCapabilitiesCommand, _ => null),
        (LoadConnectorsAction, source => source.LoadConnectorsCommand, _ => null),
        (LoadObservationsAction, source => source.LoadObservationsCommand, _ => null),
        (LoadEquipmentCapabilitiesAction, source => source.LoadEquipmentCapabilitiesCommand, _ => null),
        (PrepareEquipmentCommandAction, source => source.PrepareEquipmentCommandCommand, _ => null),
    ];
}
