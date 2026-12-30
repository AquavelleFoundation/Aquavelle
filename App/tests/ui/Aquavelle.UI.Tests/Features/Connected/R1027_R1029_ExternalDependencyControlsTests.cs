// SPDX-License-Identifier: MPL-2.0
using System;
using System.Net;
using System.Text.Json;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Assistant;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Localization;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;

namespace Aquavelle.UI.Tests.Features.Connected;

public sealed class R1027_R1029_ExternalDependencyControlsTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "Aquavelle-r1027-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    [AvaloniaFact]
    public async Task DisablingWeatherOrSearchOrEnteringLocalOnlyFailsClosedWithZeroNetworkRequests()
    {
        var clock = new TestClock();
        var gateway = new TestGateway();
        using var session = await CreateSignedInSessionAsync(clock, gateway);
        using var review = new ActionReviewViewModel(session);
        var locale = new AppLocaleService(Path.Combine(_directory, "locale.json"));

        Assert.Equal(8, session.ExternalDependencies.Count);
        Assert.True(session.TelemetryPermanentlyDisabled);
        Assert.False(session.IsExternalDependencyAllowed(ExternalDependencyCatalog.TelemetryAndUpdatesId));
        Assert.Contains("gateway.example", session.HostingModeSummary, StringComparison.OrdinalIgnoreCase);

        using var weather = new WeatherViewModel(session)
        {
            Latitude = "12.971",
            Longitude = "77.594",
            Days = 3,
            DisclosureAccepted = true,
            Availability = new WeatherAvailabilityDto(true, "configured", "Ready",
                new WeatherRecipientDto("https://weather.fixture.invalid", "self-hosted", new('a', 64))),
        };
        using var assistant = new ConnectedAssistantViewModel(session, review, locale, new NoFiles());

        var externalCalls = 0;
        gateway.Route = (req, _) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path.Contains("/weather/forecast", StringComparison.Ordinal) || path.EndsWith("/mcp", StringComparison.Ordinal))
            {
                externalCalls++;
                throw new InvalidOperationException("Disabled external dependency must not invoke HTTP.");
            }
            return null;
        };

        session.AllowWeatherForecast = false;
        await weather.RequestForecastCommand.ExecuteAsync(null);
        Assert.Equal(0, externalCalls);
        Assert.Equal(AppText.Get("ui.external.dependency.weather.disabled"), weather.Status);

        session.AllowExternalResearchSearch = false;
        await assistant.RefreshExternalSearchesCommand.ExecuteAsync(null);
        Assert.Equal(0, externalCalls);
        Assert.Equal(AppText.Get("ui.external.dependency.search.disabled"), assistant.Status);

        await session.DisconnectCommand.ExecuteAsync(null);
        Assert.True(session.IsLocalOnly);
        Assert.Equal(HostingControlMode.LocalOnly, session.HostingMode);
        Assert.True(session.IsExternalDependencyAllowed(ExternalDependencyCatalog.LocalAiId));
        Assert.False(session.IsExternalDependencyAllowed(ExternalDependencyCatalog.WeatherForecastId));
    }

    [AvaloniaFact]
    public async Task CloudSessionViewRendersExternalDependenciesExpanderAndBindsOptOutToggles()
    {
        var clock = new TestClock();
        var gateway = new TestGateway();
        using var session = await CreateSignedInSessionAsync(clock, gateway);

        var view = new CloudSessionView { DataContext = session };
        var window = new Window { Width = 700, Height = 900, Content = view };
        try
        {
            window.Show();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var heading = AppText.Get("ui.external.dependencies.heading");
            var expander = Assert.Single(view.GetLogicalDescendants().OfType<Expander>(), e => Equals(e.Header, heading));
            expander.IsExpanded = true;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();

            var boxes = expander.GetLogicalDescendants().OfType<CheckBox>().ToArray();
            Assert.Equal(3, boxes.Length);
            Assert.True(boxes[0].IsChecked);
            boxes[0].IsChecked = false;
            Assert.False(session.AllowWeatherForecast);

            Assert.True(boxes[1].IsChecked);
            boxes[1].IsChecked = false;
            Assert.False(session.AllowExternalResearchSearch);

            Assert.False(boxes[2].IsChecked);
            boxes[2].IsChecked = true;
            Assert.True(session.AllowEquipmentEdgeBridge);
        }
        finally
        {
            window.Close();
        }
    }

    private async Task<CloudSessionViewModel> CreateSignedInSessionAsync(TestClock clock, TestGateway gateway)
    {
        var session = new CloudSessionViewModel(new TestAuth(clock), Path.Combine(_directory, "gw.json"), uri => new HttpClient(gateway) { BaseAddress = uri }, clock)
        {
            Gateway = "https://gateway.example/",
            Issuer = "https://gateway.example",
            ClientId = "native",
            RedirectUri = "http://127.0.0.1:54123/oauth/callback"
        };
        await session.ConfigureCommand.ExecuteAsync(null);
        await session.SignInCommand.ExecuteAsync(null);
        return session;
    }

    private sealed class TestClock : TimeProvider { public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow; }

    private sealed class NoFiles : Aquavelle.Application.Interfaces.Platform.ILocalAttachmentFiles
    {
        public Task<Aquavelle.Application.Interfaces.Platform.ChosenAttachment?> ChooseAttachmentAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Aquavelle.Application.Interfaces.Platform.LocalAttachmentExportResult> SaveAttachmentAsync(string fileName, Stream completedContent, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class TestAuth(TestClock clock) : ICloudAuthorizationService
    {
        public Task<CloudSessionTokens?> RestoreAsync(CloudConnectionOptions options, CancellationToken ct = default) => Task.FromResult<CloudSessionTokens?>(null);
        public Task<CloudSessionTokens> SignInAsync(CloudConnectionOptions options, CancellationToken ct = default) => Task.FromResult(new CloudSessionTokens("tok", "ref", clock.GetUtcNow().AddMinutes(10)));
        public Task<CloudSessionTokens> RefreshAsync(CloudConnectionOptions options, CloudSessionTokens tokens, CancellationToken ct = default) => Task.FromResult(tokens);
        public Task SignOutAsync(CloudConnectionOptions options, CloudSessionTokens? tokens, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class TestGateway : HttpMessageHandler
    {
        public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>?>? Route { get; set; }
        private readonly AccountDto _account = new()
        {
            AccountId = Guid.NewGuid(),
            DisplayName = "Adult",
            AgeBand = "adult",
            Permissions = [],
            FamilyPolicy = new() { IsMinor = false, CanPublish = true, HostedAiEligible = true },
            Profiles = [new() { Id = Guid.NewGuid(), DisplayName = "Personal" }],
        };
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (Route?.Invoke(request, ct) is { } r) return r;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(_account, PlatformJsonContext.Default.AccountDto), System.Text.Encoding.UTF8, "application/json")
            });
        }
    }
}
