// SPDX-License-Identifier: MPL-2.0
using System.Windows.Input;
using Avalonia.Controls;
using Innvt.Framework.Avalonia.Controls;
namespace Aquavelle.UI.Features.Discovery;
public partial class DiscoveryView : UserControl
{
    public DiscoveryView() => InitializeComponent();
    internal ExplicitTemplatePresenter ReviewPlaceholder => ReviewPresenter;
    internal (Button Target, Func<DiscoveryViewModel, ICommand?> ReadCommand,
        Func<DiscoveryViewModel, object?> ReadParameter)[] GetCommandTargetDeclarations() =>
    [
        (LoadDraftsAction, source => source.LoadDraftsCommand, _ => null),
        (RefreshAction, source => source.RefreshCommand, _ => null),
        (ClearMarketBrowseCategoryAction, source => source.ClearMarketBrowseCategoryCommand, _ => null),
        (MoreAction, source => source.MoreCommand, _ => null),
        (NewDraftAction, source => source.NewDraftCommand, _ => null),
        (OpenSellerAction, source => source.OpenSellerCommand, _ => null),
        (OpenHostAction, source => source.OpenHostCommand, _ => null),
        (ReportPlaceAction, source => source.ReportPlaceCommand, _ => null),
        (EditSelectedAction, source => source.EditSelectedCommand, _ => null),
        (PrepareEnquiryAction, source => source.PrepareEnquiryCommand, _ => null),
        (AddEvidenceAction, source => source.AddEvidenceCommand, _ => null),
        (LoadEligibilityAction, source => source.LoadEligibilityCommand, _ => null),
        (CheckUploadRecipientsAction, source => source.RefreshMediaUploadRecipientsCommand, _ => null),
        (UploadProofAction, source => source.UploadProofCommand, _ => null),
        (RefreshProofAction, source => source.RefreshProofCommand, _ => null),
        (AddListingProofAction, source => source.AddListingProofCommand, _ => null),
        (RemoveListingProofAction, source => source.RemoveListingProofCommand, _ => null),
        (SaveDraftAction, source => source.SaveDraftCommand, _ => null),
        (PreparePublicationAction, source => source.PreparePublicationCommand, _ => null),
        (DiscardDraftAction, source => source.DiscardDraftCommand, _ => null),
        (LoadEnquiriesAction, source => source.LoadEnquiriesCommand, _ => null),
        (MoreEnquiriesAction, source => source.MoreEnquiriesCommand, _ => null),
        (PrepareReplyAction, source => source.PrepareReplyCommand, _ => null),
        (OpenEnquiryOriginAction, source => source.OpenEnquiryOriginCommand, _ => null),
        (CloseEnquiryOriginAction, source => source.CloseEnquiryOriginCommand, _ => null),
    ];
}
