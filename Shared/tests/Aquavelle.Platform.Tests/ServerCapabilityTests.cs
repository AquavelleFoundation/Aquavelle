// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aquavelle.Platform.Client;
using Aquavelle.Platform.Contracts;
using Xunit;
namespace Aquavelle.Platform.Tests;

// ALL UNRUN. The loopback fixture is used only when the final coding gate releases execution.
// It exercises the actual fresh HttpClientHandler, not a substitute tokenless transport flag.
public sealed class ServerCapabilityTests
{
    private static ServerCapabilitiesDto Value() => new() { SchemaVersion = 1, ApiVersion = "v1", FederationSupported = false,
        Areas = ServerCapabilitiesDto.AreaIds.Select(id => new ServerAreaDeclarationDto { AreaId = id, Declaration = "configured" }).ToArray() };
    [Fact] public async Task PublicReadHasNoAccessToSignedClientHeadersCallbacksOrCookies()
    {
        var tokenReads = 0; var profileReads = 0;
        using var signedHttp = new HttpClient { BaseAddress = new Uri("https://unrelated-signed.invalid/") };
        signedHttp.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", "Bearer synthetic-private-token");
        signedHttp.DefaultRequestHeaders.TryAddWithoutValidation("Cookie", "synthetic-private-cookie");
        signedHttp.DefaultRequestHeaders.TryAddWithoutValidation("X-Aquavelle-Profile", "synthetic-private-profile");
        var signed = new PlatformClient(signedHttp, _ => { tokenReads++; return Task.FromResult<string?>("synthetic-private-token"); },
            () => { profileReads++; return Guid.NewGuid(); });
        var result = await ProbeAsync(JsonSerializer.Serialize(Value(), PlatformJsonContext.Default.ServerCapabilitiesDto));
        Assert.Null(result.Error); Assert.True(ServerCapabilitiesDto.IsSupported(result.Value));
        Assert.StartsWith("GET /api/v1/capabilities HTTP/1.1", result.RequestHeaders);
        Assert.Contains("Accept: application/json", result.RequestHeaders, StringComparison.OrdinalIgnoreCase);
        var caching = Assert.Single(result.RequestHeaders.Split("\r\n"), line => line.StartsWith("Cache-Control:", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("no-cache", caching, StringComparison.OrdinalIgnoreCase); Assert.Contains("no-store", caching, StringComparison.OrdinalIgnoreCase);
        foreach (var field in new[] { "Authorization:", "Cookie:", "X-Aquavelle-Profile:", "X-Aquavelle-Expected-Account:", "X-Aquavelle-Recipient-Version:", "synthetic-private" })
            Assert.DoesNotContain(field, result.RequestHeaders, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, tokenReads); Assert.Equal(0, profileReads); GC.KeepAlive(signed);
    }
    [Theory]
    [InlineData("oversize")]
    [InlineData("redirect")]
    [InlineData("format")]
    [InlineData("schema")]
    [InlineData("missing")]
    [InlineData("duplicate")]
    [InlineData("extra")]
    [InlineData("federation")]
    public async Task ActualAnonymousWireRefusesRedirectFormatSizeAndUnsupportedDeclarations(string damage)
    {
        var body = JsonNode.Parse(JsonSerializer.Serialize(Value(), PlatformJsonContext.Default.ServerCapabilitiesDto))!.AsObject();
        if (damage == "schema") body["schemaVersion"] = 2;
        if (damage == "missing") body.Remove("federationSupported");
        if (damage == "duplicate") body["areas"]![1]!["areaId"] = "stream";
        if (damage == "extra") body["backendUrl"] = "https://private.invalid/";
        if (damage == "federation") body["federationSupported"] = true;
        var result = await ProbeAsync(body.ToJsonString(), damage == "format" ? "text/plain" : "application/json",
            damage == "redirect" ? 302 : 200, damage == "oversize" ? ServerCapabilitiesDto.MaximumResponseBytes + 1 : null);
        Assert.NotNull(result.Error); Assert.Null(result.Value);
        if (damage == "redirect") Assert.Equal(HttpStatusCode.Found, Assert.IsType<PlatformApiException>(result.Error).StatusCode);
        if (damage is "oversize" or "format") Assert.IsType<InvalidDataException>(result.Error);
        Assert.StartsWith("GET /api/v1/capabilities HTTP/1.1", result.RequestHeaders); // No second redirected request.
    }
    [Theory]
    [InlineData("http://public-server.invalid/")]
    [InlineData("https://user:secret@server.invalid/")]
    [InlineData("https://server.invalid/?secret=value")]
    public async Task InvalidPublicDiscoveryDestinationsRefuseBeforeTransport(string uri) =>
        await Assert.ThrowsAsync<ArgumentException>(() => PlatformClient.ReadServerCapabilitiesAsync(new Uri(uri), CancellationToken.None));
    [Fact] public async Task PreCancelledReadDoesNotCreateAnAnonymousRequest()
    {
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PlatformClient.ReadServerCapabilitiesAsync(new Uri("https://server.invalid/"), cancellation.Token));
    }
    private sealed record Probe(string RequestHeaders, ServerCapabilitiesDto? Value, Exception? Error);
    private static async Task<Probe> ProbeAsync(string body, string contentType = "application/json", int status = 200, int? declaredLength = null)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var endpoint = (IPEndPoint)listener.LocalEndpoint; var gateway = new Uri($"http://127.0.0.1:{endpoint.Port}/");
        async Task<string> ReceiveAsync()
        {
            using var connection = await listener.AcceptTcpClientAsync(deadline.Token);
            await using var stream = connection.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, leaveOpen: true);
            var lines = new List<string>();
            while (await reader.ReadLineAsync(deadline.Token) is { Length: > 0 } line) lines.Add(line);
            var payload = declaredLength is null ? Encoding.UTF8.GetBytes(body) : [];
            var headers = $"HTTP/1.1 {status} Fixture\r\nContent-Type: {contentType}\r\nContent-Length: {declaredLength ?? payload.Length}\r\nConnection: close\r\n"
                + (status == 302 ? "Location: https://redirect-must-not-be-followed.invalid/\r\n" : "") + "\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(headers), deadline.Token);
            if (payload.Length != 0) await stream.WriteAsync(payload, deadline.Token);
            await stream.FlushAsync(deadline.Token); return string.Join("\r\n", lines);
        }
        var originalServer = ReceiveAsync(); ServerCapabilitiesDto? value = null; Exception? first = null; string received = "";
        try { value = await PlatformClient.ReadServerCapabilitiesAsync(gateway, deadline.Token); }
        catch (Exception error) { first = error; }
        finally
        {
            try { received = await originalServer; }
            catch (Exception cleanup) { first = first is null ? cleanup : new AggregateException(first, cleanup); }
            listener.Stop();
        }
        return new(received, value, first);
    }
}
