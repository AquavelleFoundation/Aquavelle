// SPDX-License-Identifier: MPL-2.0
namespace Aquavelle.Platform.Contracts;

public enum HostingControlMode
{
    LocalOnly = 0,
    SelfHosted = 1,
    OperatorHosted = 2,
}

public sealed record ExternalDependencyDescriptor(
    string Id,
    string DisplayName,
    string Category,
    bool RequiresConnection,
    bool OptionalOptOut,
    bool AlwaysDisabled,
    string DataSentSummary,
    string LocalAlternativeSummary);

public sealed record ExternalDependencyPreferences(
    bool AllowWeatherForecast = true,
    bool AllowExternalResearchSearch = true,
    bool AllowEquipmentEdgeBridge = false,
    bool AllowCloudAi = false)
{
    public bool AllowTelemetry => false;

    public ExternalDependencyPreferences WithTelemetry(bool enabled) => enabled
        ? throw new InvalidOperationException("Analytics, telemetry, ad SDKs, and silent background phone-home updates remain permanently disabled.")
        : this;
}

public sealed record ExternalDependencyEvaluation(
    string DependencyId,
    bool Allowed,
    string State,
    string Reason);

/// <summary>
/// Canonical non-AI & AI external dependency inventory, fail-closed gating rules,
/// and local/self-hosted/operator-hosted control posture (R1027 / R1029).
/// </summary>
public static class ExternalDependencyCatalog
{
    public const string LocalAiId = "local-ai";
    public const string CloudAiId = "cloud-ai";
    public const string WeatherForecastId = "weather-forecast";
    public const string ResearchExternalSearchId = "research-external-search";
    public const string EquipmentEdgeBridgeId = "equipment-edge-bridge";
    public const string MediaStorageAndScannerId = "media-storage-and-scanner";
    public const string EmailRelayId = "email-relay";
    public const string TelemetryAndUpdatesId = "telemetry-and-updates";

    public static IReadOnlyList<ExternalDependencyDescriptor> All { get; } = Array.AsReadOnly(new[]
    {
        new ExternalDependencyDescriptor(
            LocalAiId,
            "On-device local AI workspace assistant",
            "ai",
            RequiresConnection: false,
            OptionalOptOut: true,
            AlwaysDisabled: false,
            DataSentSummary: "Prompts and workspace context stay on this device under explicit workspace consent.",
            LocalAlternativeSummary: "Deterministic local search and offline notes work without any AI model."),
        new ExternalDependencyDescriptor(
            CloudAiId,
            "Configured cloud AI provider (by consent)",
            "ai",
            RequiresConnection: true,
            OptionalOptOut: true,
            AlwaysDisabled: false,
            DataSentSummary: "Only explicitly submitted prompts after reviewing host and credentials.",
            LocalAlternativeSummary: "Use local workspace tools or verified local AI instead."),
        new ExternalDependencyDescriptor(
            WeatherForecastId,
            "Regional model-derived weather forecast",
            "external-service",
            RequiresConnection: true,
            OptionalOptOut: true,
            AlwaysDisabled: false,
            DataSentSummary: "Rounded coordinates (3 decimals), day count, and reviewed disclosure.",
            LocalAlternativeSummary: "Manual local observations and offline notes work without weather requests."),
        new ExternalDependencyDescriptor(
            ResearchExternalSearchId,
            "External scientific research search connector",
            "external-service",
            RequiresConnection: true,
            OptionalOptOut: true,
            AlwaysDisabled: false,
            DataSentSummary: "Explicit user search query sent to reviewed search connector.",
            LocalAlternativeSummary: "Offline local knowledge and saved guides remain available."),
        new ExternalDependencyDescriptor(
            EquipmentEdgeBridgeId,
            "Optional farm/site edge sensor & equipment bridge",
            "edge",
            RequiresConnection: false,
            OptionalOptOut: true,
            AlwaysDisabled: false,
            DataSentSummary: "Explicitly configured local or paired edge readings only.",
            LocalAlternativeSummary: "Manual workspace observations record site readings without hardware pairing."),
        new ExternalDependencyDescriptor(
            MediaStorageAndScannerId,
            "Connected media upload storage and safety scanner",
            "infrastructure",
            RequiresConnection: true,
            OptionalOptOut: false,
            AlwaysDisabled: false,
            DataSentSummary: "Explicitly uploaded images/video for public posts or verification.",
            LocalAlternativeSummary: "Keep attachments inside private local SQLite workspace projects."),
        new ExternalDependencyDescriptor(
            EmailRelayId,
            "Operator email relay (account confirmations & notices)",
            "infrastructure",
            RequiresConnection: true,
            OptionalOptOut: false,
            AlwaysDisabled: false,
            DataSentSummary: "Account email address and transactional verification/recovery notices.",
            LocalAlternativeSummary: "Use local-only workspace without creating a connected account."),
        new ExternalDependencyDescriptor(
            TelemetryAndUpdatesId,
            "Telemetry, crash reporting, ads, and silent updates",
            "prohibited",
            RequiresConnection: false,
            OptionalOptOut: false,
            AlwaysDisabled: true,
            DataSentSummary: "None. No telemetry, analytics, tracking, or silent background updates exist.",
            LocalAlternativeSummary: "Permanent zero-telemetry architecture."),
    });

    public static ExternalDependencyDescriptor? Find(string? dependencyId) =>
        string.IsNullOrWhiteSpace(dependencyId)
            ? null
            : All.FirstOrDefault(item => string.Equals(item.Id, dependencyId, StringComparison.Ordinal));

    public static HostingControlMode ClassifyHostingMode(string? configuredGateway, bool isLocalOnly)
    {
        if (isLocalOnly || string.IsNullOrWhiteSpace(configuredGateway))
            return HostingControlMode.LocalOnly;

        if (Uri.TryCreate(configuredGateway, UriKind.Absolute, out var uri) && uri.IsLoopback)
            return HostingControlMode.SelfHosted;

        return HostingControlMode.SelfHosted; // Any explicit user-chosen gateway is operator/self-hosted, never federated.
    }

    public static ExternalDependencyEvaluation Evaluate(
        string? dependencyId,
        ExternalDependencyPreferences preferences,
        bool isConnected,
        bool isLocalOnly)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        var descriptor = Find(dependencyId);
        if (descriptor is null)
            return new(dependencyId ?? "", false, "unknown", "Unknown external dependency stays blocked fail-closed.");

        if (descriptor.AlwaysDisabled)
            return new(descriptor.Id, false, "permanently-disabled", descriptor.LocalAlternativeSummary);

        if (isLocalOnly && descriptor.RequiresConnection)
            return new(descriptor.Id, false, "blocked-local-only", "Disabled while local-only mode is active. " + descriptor.LocalAlternativeSummary);

        if (!isConnected && descriptor.RequiresConnection)
            return new(descriptor.Id, false, "requires-connection", "Connect explicitly before using this external service. " + descriptor.LocalAlternativeSummary);

        var enabled = descriptor.Id switch
        {
            WeatherForecastId => preferences.AllowWeatherForecast,
            ResearchExternalSearchId => preferences.AllowExternalResearchSearch,
            EquipmentEdgeBridgeId => preferences.AllowEquipmentEdgeBridge,
            CloudAiId => preferences.AllowCloudAi,
            _ => true,
        };

        return enabled
            ? new(descriptor.Id, true, "enabled", descriptor.DataSentSummary)
            : new(descriptor.Id, false, "opted-out", "Disabled by user preference. " + descriptor.LocalAlternativeSummary);
    }
}
