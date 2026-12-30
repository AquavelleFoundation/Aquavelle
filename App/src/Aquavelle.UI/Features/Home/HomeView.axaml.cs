// SPDX-License-Identifier: MPL-2.0
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
namespace Aquavelle.UI.Features.Home;
public partial class HomeView : UserControl
{
    private bool _isSingleColumn;

    public HomeView()
    {
        InitializeComponent();
        SizeChanged += (_, args) => UpdateBentoLayout(args.NewSize.Width);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        UpdateBentoLayout(availableSize.Width);
        return base.MeasureOverride(availableSize);
    }

    private void UpdateBentoLayout(double width)
    {
        if (!double.IsFinite(width) || width <= 0) return;
        var singleColumn = width < 640;
        if (_isSingleColumn == singleColumn) return;
        _isSingleColumn = singleColumn;
        if (singleColumn)
        {
            HeaderGrid.ColumnDefinitions = new ColumnDefinitions("*");
            HeaderGrid.RowDefinitions = new RowDefinitions("Auto,Auto");
            Grid.SetRow(HeaderTitleGroup, 0); Grid.SetColumn(HeaderTitleGroup, 0);
            Grid.SetRow(HeaderScopeMeta, 1); Grid.SetColumn(HeaderScopeMeta, 0);
            HeaderScopeMeta.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
            BentoGrid.ColumnDefinitions = new ColumnDefinitions("*");
            BentoGrid.RowDefinitions = new RowDefinitions("Auto,Auto,Auto");
            Grid.SetRow(BloomCard, 0); Grid.SetColumn(BloomCard, 0);
            Grid.SetRow(HavenCard, 1); Grid.SetColumn(HavenCard, 0);
            Grid.SetRow(GroveCard, 2); Grid.SetColumn(GroveCard, 0);
        }
        else
        {
            HeaderGrid.ColumnDefinitions = new ColumnDefinitions("*,Auto");
            HeaderGrid.RowDefinitions = new RowDefinitions("Auto");
            Grid.SetRow(HeaderTitleGroup, 0); Grid.SetColumn(HeaderTitleGroup, 0);
            Grid.SetRow(HeaderScopeMeta, 0); Grid.SetColumn(HeaderScopeMeta, 1);
            HeaderScopeMeta.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Bottom;
            BentoGrid.ColumnDefinitions = new ColumnDefinitions("*,*,*");
            BentoGrid.RowDefinitions = new RowDefinitions("Auto");
            Grid.SetRow(BloomCard, 0); Grid.SetColumn(BloomCard, 0);
            Grid.SetRow(HavenCard, 0); Grid.SetColumn(HavenCard, 1);
            Grid.SetRow(GroveCard, 0); Grid.SetColumn(GroveCard, 2);
        }
    }

    private Aquavelle.UI.Features.Connected.ConnectedContextHost? originalStreamHost;
    private Aquavelle.UI.Features.Content.DocumentsView? originalStreamView;
    private Innvt.Framework.Avalonia.Controls.ExplicitTemplatePresenter? ownedStreamPlaceholder;
    private Avalonia.Data.BindingExpressionBase? originalStreamFeatureBinding, originalStreamContextBinding;
    private bool streamInputsRetirementEntered;
    internal Innvt.Framework.Avalonia.Controls.ExplicitTemplatePresenter StreamPlaceholder => ownedStreamPlaceholder
        ?? throw new InvalidOperationException("The original Stream placeholder was not retained.");
    internal Aquavelle.UI.Features.Connected.ConnectedContextHost OwnedStreamHost => originalStreamHost
        ?? throw new InvalidOperationException("The original Stream Host was not retained.");
    internal Aquavelle.UI.Features.Content.DocumentsView OwnedStreamView => originalStreamView
        ?? throw new InvalidOperationException("The original Stream view was not retained.");

    // Actual parent OwnView/materialization precedes this preparation; Home source is still null.
    // Keep the same original Host/leaf and receivers before any borrowed structural setter.
    internal void PrepareOwnedStreamPosition()
    {
        if (DataContext is not null || originalStreamHost is not null)
            throw new InvalidOperationException("The original Home source was already exposed or prepared.");
        originalStreamHost = OriginalStreamHost;
        originalStreamView = OriginalStreamView;
        if (originalStreamHost.DataContext is not null || originalStreamHost.Feature is not null
            || originalStreamView.DataContext is not null || !ReferenceEquals(originalStreamHost.View, originalStreamView))
            throw new InvalidOperationException("The original Stream inputs are not source-closed.");
        originalStreamFeatureBinding = Avalonia.Data.BindingOperations.GetBindingExpressionBase(originalStreamHost,
            Aquavelle.UI.Features.Connected.ConnectedContextHost.FeatureProperty)
            ?? throw new InvalidOperationException("The original Stream feature binding was not received.");
        originalStreamContextBinding = Avalonia.Data.BindingOperations.GetBindingExpressionBase(originalStreamView, DataContextProperty)
            ?? throw new InvalidOperationException("The original Stream DataContext binding was not received.");
        ownedStreamPlaceholder = new() { DataContext = null };
        ViewLocator.ReplaceSourceClosedLeaf(originalStreamHost, ownedStreamPlaceholder);
    }

    // Called only inside the retained typed child, after OwnView/Host receiver retention and before
    // original source exposure. The legacy raw Home path never removes either original binding.
    internal void RetireOwnedStreamInputBindings()
    {
        if (streamInputsRetirementEntered || originalStreamFeatureBinding is null || originalStreamContextBinding is null)
            throw new InvalidOperationException("The original Stream inputs cannot be retired again.");
        streamInputsRetirementEntered = true; // An entered remover/unknown failure is never retried.
        originalStreamFeatureBinding.Dispose();
        originalStreamContextBinding.Dispose();
        if (Avalonia.Data.BindingOperations.GetBindingExpressionBase(OwnedStreamHost,
                Aquavelle.UI.Features.Connected.ConnectedContextHost.FeatureProperty) is not null
            || Avalonia.Data.BindingOperations.GetBindingExpressionBase(OwnedStreamView, DataContextProperty) is not null
            || OwnedStreamHost.DataContext is not null || OwnedStreamHost.Feature is not null
            || OwnedStreamView.DataContext is not null || !ReferenceEquals(OwnedStreamHost.View, OwnedStreamView))
            throw new InvalidOperationException("The original Stream input retirement did not remain source-closed.");
    }

    // Four fixed parent actions; the separate typed Stream child shares their actual parent publication.
    internal (Button Target, Func<HomeViewModel, ICommand?> ReadCommand,
        Func<HomeViewModel, object?> ReadParameter)[] GetFixedCommandTargetDeclarations() =>
    [
        (RetryInitializationAction, source => source.Profile.InitializeCommand, _ => null),
        (OpenProfileAction, source => source.OpenProfileCommand, _ => null),
        (OpenAppearanceAction, source => source.OpenAppearanceCommand, _ => null),
        (OpenAssistantAction, source => source.OpenAssistantCommand, _ => null),
        (ReadGuideAction, source => source.OpenGuideCommand, _ => null),
        (SaveToAtlasAction, source => source.OpenAtlasCommand, _ => null),
        (BloomCard, source => source.OpenBloomCommand, _ => null),
        (HavenCard, source => source.OpenHavenCommand, _ => null),
        (GroveCard, source => source.OpenGroveCommand, _ => null)
    ];
}
