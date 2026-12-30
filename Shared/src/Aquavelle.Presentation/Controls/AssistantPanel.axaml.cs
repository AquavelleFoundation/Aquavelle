// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Presentation.Assistant;
using Avalonia.Controls;
using Avalonia.Threading;
using Innvt.Framework.Avalonia.Controls;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.Presentation.Controls;
public partial class AssistantPanel : UserControl
{
    public AssistantPanel() => InitializeComponent();
    internal Button CancelTarget => CancelLocalAction;
    private AssistantPanelViewModel? _rowsSource;
    private AssistantPanelViewModel.ActionRowsPublisher? _rowsPublisher;
    private PresentationTemplatePublication<AssistantPanelViewModel.ActionRows>? _rowsPublication;
    private object? _rowsTurn;
    internal bool ActionRowsCleanupHeld => ActionRowsHost.IsCleanupHeld || _rowsPublication?.IsCleanupHeld == true;

    // The actual Shell calls this BEFORE its original Assistant source getter.
    internal PresentationTemplatePublication<AssistantPanelViewModel.ActionRows> BeginActionRows(
        PresentationTemplateParent parent)
    {
        var received = ActionRowsHost.BeginOwnedTemplate<AssistantPanelViewModel.ActionRows>(parent);
        _rowsPublication = received;
        _rowsTurn = null;
        return received;
    }

    internal bool ConnectActionRows(AssistantPanelViewModel source, PresentationTemplateParent parent,
        PresentationTemplatePublication<AssistantPanelViewModel.ActionRows> first, Func<bool> originalCurrent,
        Action? onRowsPublished = null)
    {
        AssistantPanelViewModel.ActionRowsPublisher? publisher = null;
        publisher = new AssistantPanelViewModel.ActionRowsPublisher(
            stamp =>
            {
                if (!originalCurrent() || !ReferenceEquals(_rowsSource, source)
                    || !ReferenceEquals(_rowsPublisher, publisher)) return;
                BeginActionRows(parent); // Same captured Shell parent; never adopt a latest token.
                _rowsTurn = stamp;
            },
            stamp =>
            {
                if (PublishActionRows(source, publisher!, stamp, originalCurrent)
                    && ReferenceEquals(_rowsPublisher, publisher) && ReferenceEquals(_rowsTurn, stamp))
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (originalCurrent() && ReferenceEquals(_rowsPublisher, publisher)
                            && ReferenceEquals(_rowsTurn, stamp))
                            onRowsPublished?.Invoke();
                    }, DispatcherPriority.Loaded);
            },
            (turn, failures) =>
            {
                if (ReferenceEquals(_rowsPublisher, publisher)
                    && (turn is null || ReferenceEquals(_rowsTurn, turn))) CloseActionRows(failures);
            },
            () => ReferenceEquals(_rowsPublisher, publisher) && ActionRowsCleanupHeld);
        _rowsSource = source;
        _rowsPublisher = publisher;
        var turn = source.SelectActionRowsPublisher(publisher);
        if (turn is null || !originalCurrent() || !ReferenceEquals(_rowsPublication, first)
            || !ReferenceEquals(_rowsSource, source) || !ReferenceEquals(_rowsPublisher, publisher)) return false;
        _rowsTurn = turn;
        return PublishActionRows(source, publisher, turn, originalCurrent);
    }

    private bool PublishActionRows(AssistantPanelViewModel source,
        AssistantPanelViewModel.ActionRowsPublisher publisher, object turn, Func<bool> originalCurrent)
    {
        var publication = _rowsPublication;
        if (!originalCurrent() || publication is null || !ReferenceEquals(_rowsTurn, turn)
            || !ReferenceEquals(_rowsSource, source) || !ReferenceEquals(_rowsPublisher, publisher)
            || !source.OwnsActionRowsPublisher(publisher, turn)) return false;
        var rows = source.ReadActionRows(publisher, turn); // Receiver was retained before this source getter.
        if (rows is null || !originalCurrent() || !ReferenceEquals(publication, _rowsPublication)
            || !source.OwnsActionRowsPublisher(publisher, turn)) return false;
        return publication.Build(rows, BuildRows);
    }

    private static void BuildRows(PresentationTemplatePublication<AssistantPanelViewModel.ActionRows> publication)
    {
        var view = new AssistantActionsView();
        if (!publication.OwnView(view)) return;
        view.ApplyTemplate();
        (view.Presenter ?? throw new InvalidOperationException("The closed action rows have no presenter."))
            .UpdateChild();
        if (!publication.PublishDataContext()) return;
        var rows = publication.OriginalSource;
        for (var index = 0; index < rows.Items.Count; index++)
        {
            var placeholder = new ExplicitTemplatePresenter { DataContext = null };
            view.RowsHost.Children.Add(placeholder);
            var child = publication.BeginChild<AssistantActionViewModel>(placeholder, PresentationCommandRole.AssistantContent);
            var original = rows.Items[index]; // Exact immutable member, only after child custody.
            if (!child.Build(original, actual =>
            {
                var row = new AssistantActionRowView();
                if (!actual.OwnView(row)) return;
                row.ApplyTemplate();
                (row.Presenter ?? throw new InvalidOperationException("The closed action row has no presenter."))
                    .UpdateChild();
                if (!actual.BindButton(row.ExecuteTarget, item => item.ExecuteCommand, _ => null)) return;
                actual.PublishDataContext();
            })) return;
        }
    }

    internal void CompleteActionRows() => _rowsPublication?.TryComplete();

    private void CloseActionRows(PresentationCleanup failures)
    {
        var publication = _rowsPublication;
        if (publication is not null) failures.Attempt(() => publication.Close(failures));
    }
    internal void RetireActionRows(PresentationCleanup failures)
    {
        var source = _rowsSource; var publisher = _rowsPublisher; var publication = _rowsPublication;
        if (source is not null && publisher is not null)
            failures.Attempt(() => source.ReleaseActionRowsPublisher(publisher, failures));
        else CloseActionRows(failures);
        if (!ActionRowsCleanupHeld && ReferenceEquals(_rowsSource, source)
            && ReferenceEquals(_rowsPublisher, publisher) && ReferenceEquals(_rowsPublication, publication))
        { _rowsSource = null; _rowsPublisher = null; _rowsPublication = null; _rowsTurn = null; }
    }
}
