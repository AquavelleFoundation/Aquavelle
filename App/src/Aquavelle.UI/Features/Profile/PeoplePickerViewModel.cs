// SPDX-License-Identifier: MPL-2.0
using System.Collections.ObjectModel;
using System.ComponentModel;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Connected;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Innvt.Framework.Avalonia.Presentation;

#pragma warning disable MVVMTK0034 // Explicit original-context publications commit guarded backing fields.
namespace Aquavelle.UI.Features.Profile;

public partial class PeoplePickerViewModel(CloudSessionViewModel session) : ConnectedFeatureViewModel(session)
{
    private ObservableCollection<ProfileDto> _readPeople = [];
    public ObservableCollection<ProfileDto> People => _readPeople;
    [ObservableProperty] private string _query = "";
    private ProfileDto? _selected;
    private object _selectedInput = new(), _queryInput = new();
    private object? _privatePresentationClear;
    private readonly object _selectionSetupBorrowGate = new();
    private SelectionSetupBorrow? _selectionSetupBorrows;
    internal bool HasSelectionSetupBorrow { get { lock (_selectionSetupBorrowGate) return _selectionSetupBorrows is not null; } }
    private sealed class SelectionSetupBorrow(PeoplePickerViewModel owner, Action? original)
    {
        internal SelectionSetupBorrow? Previous;
        internal Action? Original = original;
        internal bool CallerReturned, CallbackEntered, CallbackReturned = original is null;
        internal void Invoke()
        {
            Action? call;
            lock (owner._selectionSetupBorrowGate)
            {
                if (CallbackEntered) return;
                CallbackEntered = true; call = Original;
            }
            try { call!(); }
            finally
            {
                lock (owner._selectionSetupBorrowGate)
                { CallbackReturned = true; owner.ReleaseSelectionSetupBorrow(this); }
            }
        }
    }
    private SelectionSetupBorrow BeginSelectionSetupBorrow()
    {
        var borrow = new SelectionSetupBorrow(this, null);
        lock (_selectionSetupBorrowGate) { borrow.Previous = _selectionSetupBorrows; _selectionSetupBorrows = borrow; }
        return borrow;
    }
    private SelectionSetupBorrow BeginSelectionSetupBorrowCallback(Action original, out Action callback)
    {
        var borrow = new SelectionSetupBorrow(this, original);
        callback = borrow.Invoke; // Delegate targets the cell, so a consumed callback cannot retain/replay original DTOs.
        lock (_selectionSetupBorrowGate) { borrow.Previous = _selectionSetupBorrows; _selectionSetupBorrows = borrow; }
        return borrow;
    }
    private void EndSelectionSetupBorrow(SelectionSetupBorrow borrow)
    {
        lock (_selectionSetupBorrowGate) { borrow.CallerReturned = true; ReleaseSelectionSetupBorrow(borrow); }
    }
    // Only exact returned call/callback prefixes are unlinked; an uncalled custom publisher remains held.
    private void ReleaseSelectionSetupBorrow(SelectionSetupBorrow borrow)
    {
        if (!borrow.CallerReturned || !borrow.CallbackReturned) return;
        SelectionSetupBorrow? previous = null, current = _selectionSetupBorrows;
        while (current is not null && !ReferenceEquals(current, borrow)) { previous = current; current = current.Previous; }
        if (current is null) return;
        if (previous is null) _selectionSetupBorrows = borrow.Previous; else previous.Previous = borrow.Previous;
        borrow.Previous = null; borrow.Original = null;
    }

    internal object? SelectedPresentationInput => !IsDisposed && _privatePresentationClear is null ? _selectedInput : null;
    public ProfileDto? Selected
    {
        get => _selected;
        set
        {
            if (EqualityComparer<ProfileDto?>.Default.Equals(_selected, value)) return;
            var setupBorrow = BeginSelectionSetupBorrow();
            try
            {
                var original = _selected; var input = new object(); _selectedInput = input;
                var query = _queryInput; var publication = IsDisposed ? null : CapturePublication();
                var publisher = Session.OriginalPresentationPublisher; var entered = false;
                bool Current() => ReferenceEquals(input, _selectedInput) && ReferenceEquals(query, _queryInput)
                    && ReferenceEquals(original, _selected) && ReferenceEquals(publisher, Session.OriginalPresentationPublisher)
                    && (publication is null || IsCurrentPublication(publication));
                void Original()
                {
                    if (entered) return;
                    entered = true;
                    if (!Current()) return;
                    OnPropertyChanging(nameof(Selected));
                    if (!Current()) return;
                    _selected = value;
                    OnPropertyChanged(nameof(Selected));
                }
                var publicationBorrow = BeginSelectionSetupBorrowCallback(Original, out var callback);
                try { if (publisher is null) callback(); else publisher(callback); }
                finally { EndSelectionSetupBorrow(publicationBorrow); }
            }
            finally { EndSelectionSetupBorrow(setupBorrow); }
        }
    }
    protected override void OnPropertyChanging(PropertyChangingEventArgs args)
    {
        // A changed query cannot become the origin of an older pending selection, including ABA.
        if (args.PropertyName == nameof(Query)) _queryInput = new();
        base.OnPropertyChanging(args);
    }
    [RelayCommand] private Task SearchAsync()
    {
        var query = Query; var read = CaptureRead(nameof(Query));
        read.WatchRows(People, () => People);
        return StartRead(read, async (current, client, ct) =>
        {
            var page = await client.GetAsync<Page<ProfileDto>>("api/v1/identity/people?q=" + Uri.EscapeDataString(query) + "&limit=20", ct);
            current.Check(); current.Rows(People, page.Items, true);
            current.Status(People.Count == 0 ? Aquavelle.UI.Localization.AppText.Get("ui.no.public.profiles.match.this.name") : Aquavelle.UI.Localization.AppText.Get("ui.choose.the.intended.person.or.organization.names.can.be.shared"));
        });
    }
    public Guid RequireSelection() => Selected?.Id ?? throw new ArgumentException(Aquavelle.UI.Localization.AppText.Get("ui.search.for.and.select.the.intended.profile.first"));
    public override void ClearPrivateContext()
    {
        var setupBorrow = BeginSelectionSetupBorrow();
        try
        {
            var parent = _privatePresentationClear;
            _selectedInput = new(); // Original mandatory retirement supersedes any in-flight raw setter.
            var input = _selectedInput; _privatePresentationClear = input;
            var failures = new PresentationCleanup();
            try { failures.Attempt(ClearPrivateContextCore); }
            finally
            {
                if (ReferenceEquals(_privatePresentationClear, input))
                {
                    _privatePresentationClear = parent;
                    if (parent is null) failures.Attempt(() => OnPropertyChanged(nameof(SelectedPresentationInput)));
                }
            }
            failures.ThrowIfFailed();
        }
        finally { EndSelectionSetupBorrow(setupBorrow); }
    }
    private void ClearPrivateContextCore()
    {
        var clear = BeginReadRetirement();
        clear.Property(nameof(People), () => _readPeople = []);
        clear.Value(nameof(Selected), _selected, (ProfileDto?)null, () => _selected = null);
        clear.Value(nameof(Query), _query, "", () => _query = "");
        clear.ThrowIfFailed();
    }
}

#pragma warning restore MVVMTK0034
