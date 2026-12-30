// SPDX-License-Identifier: MPL-2.0
using System.Windows.Input;
using Avalonia.Controls;
namespace Aquavelle.UI.Features.Profile;
public partial class PeopleView : UserControl
{
    public PeopleView() => InitializeComponent();

    private PeoplePickerView? originalPicker;
    private Innvt.Framework.Avalonia.Controls.ExplicitTemplatePresenter? ownedPickerPlaceholder;
    internal PeoplePickerView OwnedPicker => originalPicker
        ?? throw new InvalidOperationException("The original Picker view was not retained.");
    internal Innvt.Framework.Avalonia.Controls.ExplicitTemplatePresenter PickerPlaceholder => ownedPickerPlaceholder
        ?? throw new InvalidOperationException("The original Picker placeholder was not retained.");

    // Actual parent OwnView/materialization precedes preparation; its source is still null.
    // Retain the same native leaf and fresh position before the borrowed structural setter.
    internal (Button Target, Func<PeopleViewModel, ICommand?> ReadCommand,
        Func<PeopleViewModel, object?> ReadParameter)[] PrepareOwnedCommandTargets()
    {
        if (DataContext is not null || originalPicker is not null)
            throw new InvalidOperationException("The original People source was already exposed or prepared.");
        originalPicker = OriginalPicker;
        ownedPickerPlaceholder = new() { DataContext = null };
        ViewLocator.ReplaceSourceClosedLeaf(originalPicker, ownedPickerPlaceholder);
        return GetCommandTargetDeclarations();
    }

    // Fixed parent targets; the same original Picker has its separately retained typed child.
    internal (Button Target, Func<PeopleViewModel, ICommand?> ReadCommand,
        Func<PeopleViewModel, object?> ReadParameter)[] GetCommandTargetDeclarations() =>
    [
        (FindProfileAction, source => source.FindProfileCommand, _ => null),
        (FollowAction, source => source.FollowCommand, _ => null),
        (UnfollowAction, source => source.UnfollowCommand, _ => null),
        (EditCurrentProfileAction, source => source.EditCurrentProfileCommand, _ => null),
        (SaveProfileAction, source => source.SaveProfileCommand, _ => null),
        (DiscardProfileDraftAction, source => source.DiscardProfileDraftCommand, _ => null),
        (LoadMembersAction, source => source.LoadMembersCommand, _ => null),
        (AddMemberAction, source => source.AddMemberCommand, _ => null),
        (RemoveMemberAction, source => source.RemoveMemberCommand, _ => null),
        (LoadTeamInvitationsAction, source => source.LoadTeamInvitationsCommand, _ => null),
        (AcceptTeamInvitationAction, source => source.AcceptTeamInvitationCommand, _ => null),
        (DeclineTeamInvitationAction, source => source.DeclineTeamInvitationCommand, _ => null),
        (LoadFamilyAction, source => source.LoadFamilyCommand, _ => null),
        (ResetChildPasswordAction, source => source.ResetChildPasswordCommand, _ => null),
        (SaveConsentAction, source => source.SaveConsentCommand, _ => null),
        (LoadGuardianActionsAction, source => source.LoadGuardianActionsCommand, _ => null),
        (ApproveChildActionAction, source => source.ApproveChildActionCommand, _ => null),
        (DeclineChildActionAction, source => source.DeclineChildActionCommand, _ => null),
        (CheckUploadRecipientsAction, source => source.RefreshMediaUploadRecipientsCommand, _ => null),
        (ChooseEvidenceAction, source => source.ChooseEvidenceCommand, _ => null),
        (SubmitVerificationAction, source => source.SubmitVerificationCommand, _ => null),
        (LoadVerificationsAction, source => source.LoadVerificationsCommand, _ => null),
        (CreateChildAction, source => source.CreateChildCommand, _ => null)
    ];
}
