// SPDX-License-Identifier: MPL-2.0
using System;
using System.Collections.Generic;
using System.Linq;
using Aquavelle.Platform.Contracts;

namespace Aquavelle.UI.Features.Connected;

public sealed record ExternalDependencyStatusRow(
    string Id,
    string DisplayName,
    string Category,
    string State,
    string Reason,
    bool Allowed,
    bool OptionalOptOut,
    bool AlwaysDisabled);

public partial class CloudSessionViewModel
{
    private bool _allowWeatherForecast = true;
    private bool _allowExternalResearchSearch = true;
    private bool _allowEquipmentEdgeBridge;
    private bool _allowCloudAi;
    private bool _externalDependencyHooked;

    public bool AllowWeatherForecast
    {
        get => _allowWeatherForecast;
        set
        {
            if (_disposed || _stopping || _allowWeatherForecast == value) return;
            OnPropertyChanging(nameof(AllowWeatherForecast));
            _allowWeatherForecast = value;
            OnPropertyChanged(nameof(AllowWeatherForecast));
            NotifyExternalDependenciesChanged();
        }
    }

    public bool AllowExternalResearchSearch
    {
        get => _allowExternalResearchSearch;
        set
        {
            if (_disposed || _stopping || _allowExternalResearchSearch == value) return;
            OnPropertyChanging(nameof(AllowExternalResearchSearch));
            _allowExternalResearchSearch = value;
            OnPropertyChanged(nameof(AllowExternalResearchSearch));
            NotifyExternalDependenciesChanged();
        }
    }

    public bool AllowEquipmentEdgeBridge
    {
        get => _allowEquipmentEdgeBridge;
        set
        {
            if (_disposed || _stopping || _allowEquipmentEdgeBridge == value) return;
            OnPropertyChanging(nameof(AllowEquipmentEdgeBridge));
            _allowEquipmentEdgeBridge = value;
            OnPropertyChanged(nameof(AllowEquipmentEdgeBridge));
            NotifyExternalDependenciesChanged();
        }
    }

    public bool AllowCloudAi
    {
        get => _allowCloudAi;
        set
        {
            if (_disposed || _stopping || _allowCloudAi == value) return;
            OnPropertyChanging(nameof(AllowCloudAi));
            _allowCloudAi = value;
            OnPropertyChanged(nameof(AllowCloudAi));
            NotifyExternalDependenciesChanged();
        }
    }

    public bool TelemetryPermanentlyDisabled => true;

    public ExternalDependencyPreferences ExternalDependencyPreferences => new(
        AllowWeatherForecast: _allowWeatherForecast,
        AllowExternalResearchSearch: _allowExternalResearchSearch,
        AllowEquipmentEdgeBridge: _allowEquipmentEdgeBridge,
        AllowCloudAi: _allowCloudAi);

    public HostingControlMode HostingMode
    {
        get
        {
            EnsureExternalDependencyHooked();
            return ExternalDependencyCatalog.ClassifyHostingMode(ConfiguredGateway, IsLocalOnly);
        }
    }

    public string HostingModeSummary
    {
        get
        {
            EnsureExternalDependencyHooked();
            return HostingMode == HostingControlMode.LocalOnly
                ? "Local-only workspace mode: cloud sign-in and remote external services remain disabled until you choose to connect."
                : $"Explicitly connected gateway ({ConfiguredGateway}): self-hosted/operator-hosted routing without federation or automatic local data sync.";
        }
    }

    public IReadOnlyList<ExternalDependencyStatusRow> ExternalDependencies
    {
        get
        {
            EnsureExternalDependencyHooked();
            var isConnected = !IsLocalOnly && IsConfigured && Client is not null;
            var preferences = ExternalDependencyPreferences;
            return Array.AsReadOnly(ExternalDependencyCatalog.All.Select(descriptor =>
            {
                var eval = ExternalDependencyCatalog.Evaluate(descriptor.Id, preferences, isConnected, IsLocalOnly);
                return new ExternalDependencyStatusRow(
                    descriptor.Id,
                    descriptor.DisplayName,
                    descriptor.Category,
                    eval.State,
                    eval.Reason,
                    eval.Allowed,
                    descriptor.OptionalOptOut,
                    descriptor.AlwaysDisabled);
            }).ToArray());
        }
    }

    public ExternalDependencyEvaluation EvaluateExternalDependency(string dependencyId)
    {
        var isConnected = !IsLocalOnly && IsConfigured && Client is not null;
        return ExternalDependencyCatalog.Evaluate(dependencyId, ExternalDependencyPreferences, isConnected, IsLocalOnly);
    }

    public bool IsExternalDependencyAllowed(string dependencyId) =>
        EvaluateExternalDependency(dependencyId).Allowed;

    private void EnsureExternalDependencyHooked()
    {
        if (_externalDependencyHooked || _disposed) return;
        _externalDependencyHooked = true;
        ContextChanged += OnExternalDependencyContextChanged;
        PropertyChanged += OnExternalDependencyPropertyChanged;
    }

    private void OnExternalDependencyContextChanged(object? sender, EventArgs args) =>
        NotifyExternalDependenciesChanged();

    private void OnExternalDependencyPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(IsLocalOnly) or nameof(IsConfigured) or nameof(ConfiguredGateway) or nameof(IsContextReady))
            NotifyExternalDependenciesChanged();
    }

    private void NotifyExternalDependenciesChanged()
    {
        if (_disposed || _stopping) return;
        OnPropertyChanged(nameof(HostingMode));
        OnPropertyChanged(nameof(HostingModeSummary));
        OnPropertyChanged(nameof(ExternalDependencies));
    }
}
