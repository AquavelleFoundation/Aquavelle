// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Platform.Contracts;
using Xunit;

namespace Aquavelle.Platform.Tests;

public sealed class ExternalDependencyCatalogTests
{
    [Fact]
    public void CatalogInventoriesAllEightClassesAndBlocksTelemetryPermanently()
    {
        Assert.Equal(8, ExternalDependencyCatalog.All.Count);
        foreach (var id in new[]
        {
            ExternalDependencyCatalog.LocalAiId,
            ExternalDependencyCatalog.CloudAiId,
            ExternalDependencyCatalog.WeatherForecastId,
            ExternalDependencyCatalog.ResearchExternalSearchId,
            ExternalDependencyCatalog.EquipmentEdgeBridgeId,
            ExternalDependencyCatalog.MediaStorageAndScannerId,
            ExternalDependencyCatalog.EmailRelayId,
            ExternalDependencyCatalog.TelemetryAndUpdatesId,
        })
        {
            Assert.NotNull(ExternalDependencyCatalog.Find(id));
        }

        var prefs = new ExternalDependencyPreferences();
        Assert.False(prefs.AllowTelemetry);
        Assert.Throws<InvalidOperationException>(() => prefs.WithTelemetry(true));

        var telemetry = ExternalDependencyCatalog.Evaluate(ExternalDependencyCatalog.TelemetryAndUpdatesId, prefs, isConnected: true, isLocalOnly: false);
        Assert.False(telemetry.Allowed);
        Assert.Equal("permanently-disabled", telemetry.State);
    }

    [Fact]
    public void EvaluationFailsClosedWhenLocalOnlyDisconnectedOptedOutOrUnknown()
    {
        var allOptedIn = new ExternalDependencyPreferences(AllowWeatherForecast: true, AllowExternalResearchSearch: true, AllowEquipmentEdgeBridge: true, AllowCloudAi: true);

        Assert.True(ExternalDependencyCatalog.Evaluate(ExternalDependencyCatalog.LocalAiId, allOptedIn, isConnected: false, isLocalOnly: true).Allowed);
        Assert.Equal("blocked-local-only", ExternalDependencyCatalog.Evaluate(ExternalDependencyCatalog.WeatherForecastId, allOptedIn, isConnected: true, isLocalOnly: true).State);
        Assert.Equal("requires-connection", ExternalDependencyCatalog.Evaluate(ExternalDependencyCatalog.ResearchExternalSearchId, allOptedIn, isConnected: false, isLocalOnly: false).State);

        var optedOut = allOptedIn with { AllowWeatherForecast = false, AllowExternalResearchSearch = false };
        var weather = ExternalDependencyCatalog.Evaluate(ExternalDependencyCatalog.WeatherForecastId, optedOut, isConnected: true, isLocalOnly: false);
        var search = ExternalDependencyCatalog.Evaluate(ExternalDependencyCatalog.ResearchExternalSearchId, optedOut, isConnected: true, isLocalOnly: false);
        Assert.False(weather.Allowed);
        Assert.Equal("opted-out", weather.State);
        Assert.False(search.Allowed);
        Assert.Equal("opted-out", search.State);

        var unknown = ExternalDependencyCatalog.Evaluate("undisclosed-service", allOptedIn, isConnected: true, isLocalOnly: false);
        Assert.False(unknown.Allowed);
        Assert.Equal("unknown", unknown.State);
    }
}
