// SPDX-License-Identifier: MPL-2.0
using System.Collections.ObjectModel;
using System.Windows.Input;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using CommunityToolkit.Mvvm.Input;
using Innvt.Framework.Avalonia.Controls;

namespace Aquavelle.UI.Features.Connected;

public partial class ListingProofRowView : StackPanel
{
    public ListingProofRowView() => InitializeComponent();
    private BindingExpressionBase? originalAcceptedBinding;
    private IDisposable? ownedAcceptedBinding;
    internal (Button Target, Func<ListingProofReviewChoice, ICommand?> Command,
        Func<ListingProofReviewChoice, object?> Parameter) PrepareOwnedTarget(ModerationViewModel owner,
        ObservableCollection<ListingProofReviewChoice> rows, object? cohort, int index)
    {
        if (DataContext is not null || originalAcceptedBinding is not null)
            throw new InvalidOperationException("The original proof row was already exposed or prepared.");
        originalAcceptedBinding = BindingOperations.GetBindingExpressionBase(AcceptProofAction,
            Avalonia.Controls.Primitives.ToggleButton.IsCheckedProperty)
            ?? throw new InvalidOperationException("The original Accepted binding was not received.");
        originalAcceptedBinding.Dispose();
        if (BindingOperations.GetBindingExpressionBase(AcceptProofAction,
            Avalonia.Controls.Primitives.ToggleButton.IsCheckedProperty) is not null)
            throw new InvalidOperationException("The original Accepted binding did not retire.");
        AcceptProofAction.UseOwnedCommand();
        // Display remains bound to the original bool. Only the owned input transport changes:
        // native Toggle must not write it before Button's actual command/currentness check.
        ownedAcceptedBinding = AcceptProofAction.Bind(Avalonia.Controls.Primitives.ToggleButton.IsCheckedProperty,
            new Binding(nameof(ListingProofReviewChoice.Accepted)) { Mode = BindingMode.OneWay });
        var command = new RelayCommand<ListingProofReviewChoice>(choice =>
        {
            if (choice is not null) owner.ToggleOriginalProof(rows, cohort, index, choice);
        }, choice => choice is not null && owner.IsCurrentProofRow(rows, cohort, index, choice));
        void RequireOriginal(ListingProofReviewChoice choice)
        {
            if (!owner.IsCurrentProofRow(rows, cohort, index, choice))
                throw new InvalidOperationException("The original proof row is no longer the current exact member.");
        }
        return (AcceptProofAction, choice => { RequireOriginal(choice); return command; },
            choice => { RequireOriginal(choice); return choice; });
    }
}

// The raw shared path keeps native TwoWay Toggle behavior. Only the fresh owned instance
// routes the same pointer/keyboard/automation click through its genuine common Button slot.
public sealed class ListingProofAcceptedCheckBox : CheckBox
{
    private bool ownedCommand;
    private bool evaluatingCanExecute;
    private bool commandCanExecute = true;
    private System.Windows.Input.ICommand? subscribedCommand;
    protected override Type StyleKeyOverride => typeof(CheckBox);
    protected override bool IsEnabledCore => ownedCommand
        ? IsEnabled && (evaluatingCanExecute || commandCanExecute)
        : base.IsEnabledCore;
    internal void UseOwnedCommand()
    {
        ownedCommand = true;
        RefreshOwnedCommandEnablement();
    }
    protected override void Toggle() { if (!ownedCommand) base.Toggle(); }

    protected override void OnPropertyChanged(Avalonia.AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == CommandProperty)
        {
            if (subscribedCommand is not null)
                subscribedCommand.CanExecuteChanged -= OnOwnedCommandCanExecuteChanged;
            subscribedCommand = Command;
            if (subscribedCommand is not null)
                subscribedCommand.CanExecuteChanged += OnOwnedCommandCanExecuteChanged;
            RefreshOwnedCommandEnablement();
        }
        else if (ownedCommand && (change.Property == CommandParameterProperty
            || change.Property == IsEnabledProperty || change.Property == IsVisibleProperty))
        {
            RefreshOwnedCommandEnablement();
        }
    }

    private void OnOwnedCommandCanExecuteChanged(object? sender, EventArgs args) =>
        RefreshOwnedCommandEnablement();

    private void RefreshOwnedCommandEnablement()
    {
        if (!ownedCommand || evaluatingCanExecute) return;
        if (Command is not { } command)
        {
            if (!commandCanExecute) { commandCanExecute = true; UpdateIsEffectivelyEnabled(); }
            return;
        }
        evaluatingCanExecute = true;
        UpdateIsEffectivelyEnabled();
        bool next;
        try { next = command.CanExecute(CommandParameter); }
        finally { evaluatingCanExecute = false; }
        commandCanExecute = next;
        UpdateIsEffectivelyEnabled();
    }
}

public sealed class ListingProofListBox : ListBox
{
    protected override Type StyleKeyOverride => typeof(ListBox);
    private BindingExpressionBase? originalItemsBinding;
    private Avalonia.Controls.Templates.IDataTemplate? originalItemTemplate;
    private ListBoxItem[]? ownedContainers;
    private ListingProofReviewChoice[]? ownedChoices;
    private bool completed;
    internal void PrepareOwned()
    {
        if (DataContext is not null || originalItemsBinding is not null)
            throw new InvalidOperationException("The original proof ListBox was already exposed or prepared.");
        originalItemsBinding = BindingOperations.GetBindingExpressionBase(this, ItemsSourceProperty)
            ?? throw new InvalidOperationException("The original proof ItemsSource binding was not received.");
        originalItemTemplate = ItemTemplate; // Retain original template; raw instances never enter this method.
        BeginInit(); // Keep the original SelectedItem binding pending until the same choices are installed.
        originalItemsBinding.Dispose();
        if (BindingOperations.GetBindingExpressionBase(this, ItemsSourceProperty) is not null)
            throw new InvalidOperationException("The original proof ItemsSource binding did not retire.");
        ItemTemplate = null; // Already-built Control content must not call the raw DataTemplate later.
        ItemsPanel = new FuncTemplate<Panel?>(() => new StackPanel());
    }
    internal ExplicitTemplatePresenter AddOwnedPosition(int index, int count)
    {
        if (originalItemsBinding is null || completed || index < 0 || index >= count)
            throw new InvalidOperationException("The original proof ListBox is not constructing this position.");
        ownedContainers ??= new ListBoxItem[count]; ownedChoices ??= new ListingProofReviewChoice[count];
        if (ownedContainers.Length != count || ownedContainers[index] is not null)
            throw new InvalidOperationException("The original proof position was already retained.");
        var placeholder = new ExplicitTemplatePresenter { DataContext = null };
        var container = new ListBoxItem { DataContext = null, ContentTemplate = null, Content = placeholder };
        ownedContainers[index] = container; // Retain before the actual logical collection publisher.
        LogicalChildren.Add(container); // Real native parent; visual realization remains pending.
        return placeholder;
    }
    internal void ReceiveOwnedChoice(int index, ListingProofReviewChoice choice) => ownedChoices![index] = choice;
    internal void CompleteOwnedPositions()
    {
        if (originalItemsBinding is null || completed)
            throw new InvalidOperationException("The original proof ListBox is not constructing.");
        completed = true;
        // A fixed cohort of the exact DTO/choice references. Later mutable-roster notifications
        // retire the whole original owner; they never drive factories on an old virtualized view.
        ItemsSource = Array.AsReadOnly(ownedChoices ?? []);
        EndInit(); // Native selection still names the original choice, never its container/placeholder.
    }
    protected override Control CreateContainerForItemOverride(object? item, int index, object? recycleKey)
    {
        if (originalItemsBinding is null) return base.CreateContainerForItemOverride(item, index, recycleKey);
        if (!completed || ownedContainers is null || ownedChoices is null || index < 0
            || index >= ownedChoices.Length || !ReferenceEquals(item, ownedChoices[index]))
            throw new InvalidOperationException("No original built proof container exists for this item.");
        var original = ownedContainers[index];
        if (original.Content is not ExplicitTemplatePresenter)
            throw new InvalidOperationException("The native proof container was already cleared; its child is not rebuilt or recycled.");
        return original;
    }
}
