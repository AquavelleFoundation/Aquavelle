// SPDX-License-Identifier: MPL-2.0
using System.Windows.Input;
using Avalonia.Controls;
using Avalonia.Data;
namespace Aquavelle.UI.Features.Connected;
public partial class ModerationView : UserControl
{
    public ModerationView() => InitializeComponent();
    private IngestionReviewView? originalIngestion;
    private Innvt.Framework.Avalonia.Controls.ExplicitTemplatePresenter? ownedIngestionPlaceholder;
    internal IngestionReviewView OwnedIngestion => originalIngestion ?? throw new InvalidOperationException("The original Ingestion view was not retained.");
    internal Innvt.Framework.Avalonia.Controls.ExplicitTemplatePresenter IngestionPlaceholder => ownedIngestionPlaceholder
        ?? throw new InvalidOperationException("The original Ingestion placeholder was not retained.");

    private ActionReviewView? originalReview;
    private Innvt.Framework.Avalonia.Controls.ExplicitTemplatePresenter? ownedReviewPlaceholder;
    internal ActionReviewView OwnedReview => originalReview ?? throw new InvalidOperationException("The original Review view was not retained.");
    internal Innvt.Framework.Avalonia.Controls.ExplicitTemplatePresenter ReviewPlaceholder => ownedReviewPlaceholder
        ?? throw new InvalidOperationException("The original Review placeholder was not retained.");

    // Called only after actual OwnView/materialization and before this owned instance exposes its source.
    // Raw legacy consumers keep their bindings. Retain every exact receiver before any remover; no retry.
    private BindingExpressionBase?[]? originalCommandBindings;
    internal ListingProofListBox OwnedProofRows => ProofRows;

    internal (Button Target, Func<ModerationViewModel, ICommand?> ReadCommand,
        Func<ModerationViewModel, object?> ReadParameter)[] PrepareOwnedCommandTargets()
    {
        if (DataContext is not null || originalCommandBindings is not null)
            throw new InvalidOperationException("The fixed source has already been exposed or prepared.");
        var targets = GetCommandTargetDeclarations();
        originalCommandBindings = new BindingExpressionBase?[targets.Length];
        for (var i = 0; i < targets.Length; i++)
            originalCommandBindings[i] = BindingOperations.GetBindingExpressionBase(targets[i].Target, Button.CommandProperty)
                ?? throw new InvalidOperationException("The original command binding was not received.");
        originalIngestion = this.FindControl<IngestionReviewView>("OriginalIngestion")
            ?? throw new InvalidOperationException("The original Ingestion view was not received.");
        ownedIngestionPlaceholder = new() { DataContext = null };
        originalReview = this.FindControl<ActionReviewView>("OriginalReview")
            ?? throw new InvalidOperationException("The original Review view was not received.");
        ownedReviewPlaceholder = new() { DataContext = null };
        ViewLocator.ReplaceSourceClosedLeaf(originalIngestion, ownedIngestionPlaceholder);
        ViewLocator.ReplaceSourceClosedLeaf(originalReview, ownedReviewPlaceholder);
        ProofRows.PrepareOwned();
        for (var i = 0; i < targets.Length; i++)
        {
            originalCommandBindings[i]!.Dispose();
            if (BindingOperations.GetBindingExpressionBase(targets[i].Target, Button.CommandProperty) is not null)
                throw new InvalidOperationException("The original command binding did not retire.");
        }
        return targets;
    }

    internal (Button Target, Func<ModerationViewModel, ICommand?> ReadCommand,
        Func<ModerationViewModel, object?> ReadParameter)[] GetCommandTargetDeclarations() =>
    [
        (RefreshAction, source => source.RefreshCommand, _ => null),
        (MoreAction, source => source.MoreCommand, _ => null),
        (MoreContributionsAction, source => source.MoreContributionsCommand, _ => null),
        (SelectDiscoveryAction, source => source.SelectDiscoveryCommand, _ => null),
        (RemoveDiscoveryAction, source => source.RemoveDiscoveryCommand, _ => null),
        (LoadOriginalSourceAction, source => source.LoadOriginalSourceCommand, _ => null),
        (PreviewCaptionAction, source => source.PreviewCaptionCommand, _ => null),
        (LoadGuardianDetailAction, source => source.LoadGuardianDetailCommand, _ => null),
        (OpenGuardianEvidenceAction, source => source.OpenGuardianEvidenceCommand, _ => null),
        (LoadListingEligibilityAction, source => source.LoadListingEligibilityCommand, _ => null),
        (OpenListingProofAction, source => source.OpenListingProofCommand, _ => null),
        (SubmitReviewAction, source => source.SubmitReviewCommand, _ => null),
        (PrepareCorrectionReviewAction, source => source.PrepareCorrectionReviewCommand, _ => null),
    ];
}
