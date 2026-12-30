// SPDX-License-Identifier: MPL-2.0
using System.Windows.Input;
using Aquavelle.Presentation.Shell;
using Innvt.Framework.Avalonia.Controls;

namespace Aquavelle.Presentation.Controls;

/// <summary>Product icon aliases are data; the shared renderer owns their presentation.</summary>
public sealed record WorkspaceNavigationIcon(string IconId)
{
    public bool UsesCompanionMark { get; init; }
}

/// <summary>UI-owned route/label projection. The plain workspace model never constructs visual objects.</summary>
internal sealed class WorkspaceNavigationAdapter : IDisposable
{
    private readonly NavigationBar _bar;
    private readonly WorkspaceShellViewModel _workspace;
    private readonly Func<bool> _isCurrent;
    private readonly Dictionary<string, NavigationItem> _items = new(StringComparer.Ordinal);
    private readonly ActivationCommand _activate;
    private string[] _visibleIds = [];
    private bool _disposed;
    private bool _attached;

    public WorkspaceNavigationAdapter(NavigationBar bar, WorkspaceShellViewModel workspace, Func<bool> isCurrent)
    {
        _bar = bar;
        _workspace = workspace;
        _isCurrent = isCurrent;
        _activate = new ActivationCommand(this);
    }

    internal ICommand OriginalCommand => _activate;

    public void Attach()
    {
        if (_disposed || _attached) throw new InvalidOperationException("Navigation observation cannot be acquired twice.");
        _attached = true; // The view already owns this closed adapter before the external property callback.
        // The exact shell navigation scope publishes this original command through its slot.
    }

    public void Refresh(bool compact)
    {
        if (!IsCurrent()) return;
        var modules = compact ? _workspace.CompactDestinations : _workspace.Modules;
        var ids = modules.Select(module => module.Id).ToArray();
        foreach (var module in modules)
        {
            if (!_items.TryGetValue(module.Id, out var item))
                _items.Add(module.Id, item = new NavigationItem(module.Id, module.Label));
            item.Label = module.Label;
            if (!IsCurrent()) return;
            if (item.Icon is not WorkspaceNavigationIcon icon || icon.IconId != module.IconId
                || icon.UsesCompanionMark != module.UsesCompanionMark)
                item.Icon = new WorkspaceNavigationIcon(module.IconId) { UsesCompanionMark = module.UsesCompanionMark };
            if (!IsCurrent()) return;
        }
        if (!_visibleIds.SequenceEqual(ids, StringComparer.Ordinal))
        {
            _visibleIds = ids;
            _bar.ItemsSource = ids.Select(id => _items[id]).ToArray();
            if (!IsCurrent()) return;
        }
        _bar.AccessibleLabel = _workspace.DestinationsLabel;
        if (!IsCurrent()) return;
        _bar.CurrentItemText = _workspace.CurrentDestinationLabel;
        if (!IsCurrent()) return;
        _bar.SelectedId = compact
            ? _workspace.SelectedModule?.CompactDestinationId ?? _workspace.SelectedModule?.Id
            : _workspace.SelectedModule?.Id;
        if (!IsCurrent()) return;
        _activate.NotifyAvailability();
    }

    private bool IsCurrent() => !_disposed && _attached && _isCurrent();
    private bool CanActivate(object? parameter) => IsCurrent()
        && parameter is string id && _visibleIds.Contains(id, StringComparer.Ordinal)
        && _workspace.Modules.Any(module => module.Id == id);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true; _attached = false;
        if (ReferenceEquals(_bar.ActivateCommand, _activate)) _bar.ActivateCommand = null;
        _bar.ItemsSource = null;
        _items.Clear();
        _visibleIds = [];
    }

    private sealed class ActivationCommand(WorkspaceNavigationAdapter owner) : ICommand
    {
        public event EventHandler? CanExecuteChanged;
        public bool CanExecute(object? parameter) => owner.CanActivate(parameter);
        public void Execute(object? parameter)
        {
            // Navigation is local presentation. It never grants Server/account/profile authority.
            if (owner.CanActivate(parameter) && parameter is string id) owner._workspace.Navigate(id);
        }
        public void NotifyAvailability() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }
}
