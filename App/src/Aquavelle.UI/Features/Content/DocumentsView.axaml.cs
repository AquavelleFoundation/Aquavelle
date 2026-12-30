// SPDX-License-Identifier: MPL-2.0
using System.Collections.Specialized;
using System.Windows.Input;
using Aquavelle.Presentation.Controls;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Data;
using Avalonia.VisualTree;
namespace Aquavelle.UI.Features.Content;
public partial class DocumentsView : UserControl
{
    static DocumentsView() => WorkspaceShell.EnsureExpanderContentRealization();

    private INotifyCollectionChanged? _observedTutorialItems;

    public DocumentsView()
    {
        InitializeComponent();
        AttachedToVisualTree += OnViewAttachedToVisualTree;
        DetachedFromVisualTree += OnViewDetachedFromVisualTree;
        DataContextChanged += OnViewDataContextChanged;
        TutorialStepsList.PropertyChanged += OnTutorialStepsListPropertyChanged;
    }

    private void OnViewAttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        AttachTutorialItemsSubscription(TutorialStepsList.ItemsSource as INotifyCollectionChanged);
        RealizeTutorialStepContainers();
    }

    private void OnViewDetachedFromVisualTree(object? sender, VisualTreeAttachmentEventArgs e) =>
        AttachTutorialItemsSubscription(null);

    private void OnViewDataContextChanged(object? sender, EventArgs e)
    {
        AttachTutorialItemsSubscription(this.IsAttachedToVisualTree() ? TutorialStepsList.ItemsSource as INotifyCollectionChanged : null);
        RealizeTutorialStepContainers();
    }

    private void OnTutorialStepsListPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != ItemsControl.ItemsSourceProperty) return;
        AttachTutorialItemsSubscription(this.IsAttachedToVisualTree() ? e.NewValue as INotifyCollectionChanged : null);
        RealizeTutorialStepContainers();
    }

    private void AttachTutorialItemsSubscription(INotifyCollectionChanged? items)
    {
        if (ReferenceEquals(_observedTutorialItems, items)) return;
        if (_observedTutorialItems is not null)
            _observedTutorialItems.CollectionChanged -= OnTutorialItemsCollectionChanged;
        _observedTutorialItems = items;
        if (_observedTutorialItems is not null)
            _observedTutorialItems.CollectionChanged += OnTutorialItemsCollectionChanged;
    }

    private void OnTutorialItemsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        RealizeTutorialStepContainers();

    private void RealizeTutorialStepContainers()
    {
        if (originalTutorialSteps is not null || !this.IsAttachedToVisualTree() || TutorialStepsList.Parent is null) return;
        if (SecondaryDetails.Presenter is null)
        {
            SecondaryDetails.ApplyStyling();
            SecondaryDetails.ApplyTemplate();
        }
        SecondaryDetails.Presenter?.UpdateChild();
        TutorialStepsList.ApplyTemplate();
        if (TutorialStepsList.Presenter is not ItemsPresenter presenter) return;
        presenter.ApplyTemplate();
        if (TutorialStepsList.ItemsPanelRoot is null)
            presenter.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        if (TutorialStepsList.ItemsPanelRoot is not { } panel) return;
        foreach (var child in panel.Children)
        {
            if (child is ContentPresenter cp)
            {
                cp.ApplyTemplate();
                cp.UpdateChild();
            }
        }
    }
    private Aquavelle.UI.Features.Connected.ActionReviewView? originalReview;
    private Innvt.Framework.Avalonia.Controls.ExplicitTemplatePresenter? ownedReviewPlaceholder;
    internal Aquavelle.UI.Features.Connected.ActionReviewView OwnedReview => originalReview ?? throw new InvalidOperationException("The original Review view was not retained.");
    internal Innvt.Framework.Avalonia.Controls.ExplicitTemplatePresenter ReviewPlaceholder => ownedReviewPlaceholder
        ?? throw new InvalidOperationException("The original Review placeholder was not retained.");

    private ItemsControl? originalTutorialSteps;
    private BindingExpressionBase? originalTutorialItemsBinding;
    internal Innvt.Framework.Avalonia.Controls.ExplicitTemplatePresenter TutorialRowsPlaceholder => OwnedTutorialRows;
    private void PrepareOwnedTutorialRows()
    {
        originalTutorialSteps = TutorialStepsList;
        originalTutorialItemsBinding = BindingOperations.GetBindingExpressionBase(originalTutorialSteps, ItemsControl.ItemsSourceProperty)
            ?? throw new InvalidOperationException("The original tutorial ItemsSource binding was not received.");
        if (originalTutorialSteps.DataContext is not null || OwnedTutorialRows.DataContext is not null
            || originalTutorialSteps.Parent is not Panel panel || !ReferenceEquals(OwnedTutorialRows.Parent, panel))
            throw new InvalidOperationException("The original tutorial positions are not source-closed descendants.");
        var index = panel.Children.IndexOf(originalTutorialSteps);
        if (index < 0 || panel.Children.IndexOf(OwnedTutorialRows) != index + 1)
            throw new InvalidOperationException("The original tutorial row position changed.");
        // Retain actual leaf/receiver before removal; the raw shared instance never enters this method.
        originalTutorialItemsBinding.Dispose();
        if (BindingOperations.GetBindingExpressionBase(originalTutorialSteps, ItemsControl.ItemsSourceProperty) is not null)
            throw new InvalidOperationException("The original tutorial ItemsSource binding did not retire.");
        panel.Children.RemoveAt(index); OwnedTutorialRows.IsVisible = true;
    }

    // Called only after actual OwnView/materialization and before this owned instance exposes its source.
    // Raw legacy consumers keep their bindings. Retain every exact receiver before any remover; no retry.
    private BindingExpressionBase?[]? originalCommandBindings;
    internal (Button Target, Func<DocumentsViewModel, ICommand?> ReadCommand,
        Func<DocumentsViewModel, object?> ReadParameter)[] PrepareOwnedCommandTargets()
    {
        if (DataContext is not null || originalCommandBindings is not null)
            throw new InvalidOperationException("The fixed source has already been exposed or prepared.");
        var targets = GetCommandTargetDeclarations();
        originalCommandBindings = new BindingExpressionBase?[targets.Length];
        for (var i = 0; i < targets.Length; i++)
            originalCommandBindings[i] = BindingOperations.GetBindingExpressionBase(targets[i].Target, Button.CommandProperty)
                ?? throw new InvalidOperationException("The original command binding was not received.");
        originalReview = this.FindControl<Aquavelle.UI.Features.Connected.ActionReviewView>("OriginalReview")
            ?? throw new InvalidOperationException("The original Review view was not received.");
        ownedReviewPlaceholder = new() { DataContext = null };
        ViewLocator.ReplaceSourceClosedLeaf(originalReview, ownedReviewPlaceholder);
        PrepareOwnedTutorialRows();
        for (var i = 0; i < targets.Length; i++)
        {
            originalCommandBindings[i]!.Dispose();
            if (BindingOperations.GetBindingExpressionBase(targets[i].Target, Button.CommandProperty) is not null)
                throw new InvalidOperationException("The original command binding did not retire.");
        }
        return targets;
    }

    internal (Button Target, Func<DocumentsViewModel, ICommand?> ReadCommand,
        Func<DocumentsViewModel, object?> ReadParameter)[] GetCommandTargetDeclarations() =>
    [
        (RefreshAction, source => source.RefreshCommand, _ => null),
        (MoreAction, source => source.MoreCommand, _ => null),
        (MyDraftsAction, source => source.MyDraftsCommand, _ => null),
        (NewDocumentAction, source => source.NewDocumentCommand, _ => null),
        (OpenCreatorAction, source => source.OpenCreatorCommand, _ => null),
        (DiscussSelectedAction, source => source.DiscussSelectedCommand, _ => null),
        (PlayStepMediaAction, source => source.PlayStepMediaCommand, _ => null),
        (OpenProjectAction, source => source.OpenProjectCommand, _ => null),
        (OpenProjectSourceAction, source => source.OpenProjectSourceCommand, _ => null),
        (MoreContributionsAction, source => source.MoreContributionsCommand, _ => null),
        (OpenSourceAction, source => source.OpenSourceCommand, _ => null),
        (MoreTranslationMetadataAction, source => source.MoreTranslationMetadataCommand, _ => null),
        (PlayAction, source => source.PlayCommand, _ => null),
        (OpenTranscriptAction, source => source.OpenTranscriptCommand, _ => null),
        (BookmarkAction, source => source.BookmarkCommand, _ => null),
        (RemoveBookmarkAction, source => source.RemoveBookmarkCommand, _ => null),
        (EditSelectedAction, source => source.EditSelectedCommand, _ => null),
        (ProposeCorrectionAction, source => source.ProposeCorrectionCommand, _ => null),
        (LoadRevisionsAction, source => source.LoadRevisionsCommand, _ => null),
        (LoadTranslationsAction, source => source.LoadTranslationsCommand, _ => null),
        (SubmitTranslationAction, source => source.SubmitTranslationCommand, _ => null),
        (ClearTranslationAction, source => source.ClearTranslationCommand, _ => null),
        (ReportAction, source => source.ReportCommand, _ => null),
        (MyCorrectionsAction, source => source.MyCorrectionsCommand, _ => null),
        (MoreCorrectionsAction, source => source.MoreCorrectionsCommand, _ => null),
        (CancelCorrectionAction, source => source.CancelCorrectionCommand, _ => null),
        (ProjectsRefreshAction, source => source.Projects?.RefreshCommand, _ => null),
        (ClearProjectLinkAction, source => source.ClearProjectLinkCommand, _ => null),
        (AddStepAction, source => source.AddStepCommand, _ => null),
        (AddTaxonMappingAction, source => source.AddTaxonMappingCommand, _ => null),
        (RemoveTaxonMappingAction, source => source.RemoveTaxonMappingCommand, _ => null),
        (UploadCaptionAction, source => source.UploadCaptionCommand, _ => null),
        (CheckUploadRecipientsAction, source => source.RefreshMediaUploadRecipientsCommand, _ => null),
        (UploadMediaAction, source => source.UploadMediaCommand, _ => null),
        (SaveDraftAction, source => source.SaveDraftCommand, _ => null),
        (PreparePublicationAction, source => source.PreparePublicationCommand, _ => null),
        (SubmitCorrectionAction, source => source.SubmitCorrectionCommand, _ => null),
        (DiscardDraftAction, source => source.DiscardDraftCommand, _ => null),
    ];
}
