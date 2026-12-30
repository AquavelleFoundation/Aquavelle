// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Infrastructure.Identity;

namespace Aquavelle.Infrastructure.Tests.Services;

/// <summary>Real local restore reader with synthetic storage; no OAuth transport or native provider.</summary>
public sealed class CloudStoredSessionTests
{
    private const string Access = "synthetic-access-credential-DO-NOT-REPORT";
    private const string Refresh = "synthetic-refresh-credential-DO-NOT-REPORT";
    private const string Expiry = "2020-01-02T03:04:05+05:30";
    private static readonly CloudConnectionOptions Options = new(1, "https://gateway.example/",
        "https://gateway.example/", "aquavelle-fixture", "com.innvt.aquavelle:/oauth/callback");
    private static readonly JsonSerializerOptions LocalWriterOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task SupportedLegacySessionsRestoreWithoutMutatingStorage(bool expired, bool nullRefresh)
    {
        var expiry = DateTimeOffset.Parse(expired ? Expiry : "2100-01-02T03:04:05Z", CultureInfo.InvariantCulture);
        var expected = new CloudSessionTokens(Access, nullRefresh ? null : Refresh, expiry);
        var raw = JsonSerializer.Serialize(expected, LocalWriterOptions);
        var storage = new RecordingStorage(raw); var browser = new NoBrowser();

        var actual = await new CloudAuthorizationService(storage, browser).RestoreAsync(Options);

        Assert.Equal(expected, actual);
        AssertUnchanged(storage, raw, browser, 1);
        Assert.Equal(ExpectedStorageKey(), storage.LastKey);
    }

    [Fact]
    public async Task EmptyRefreshStringAndEscapedTokenContentRetainTheExistingWriterFormat()
    {
        var expected = new CloudSessionTokens("synthetic-quoted-\"-and-\\-token", "",
            DateTimeOffset.Parse(Expiry, CultureInfo.InvariantCulture));
        var raw = JsonSerializer.Serialize(expected, LocalWriterOptions);
        var storage = new RecordingStorage(raw); var browser = new NoBrowser();

        var actual = await new CloudAuthorizationService(storage, browser).RestoreAsync(Options);

        Assert.Equal(expected, actual);
        AssertUnchanged(storage, raw, browser, 1);
    }

    [Fact]
    public async Task AbsentStoredSessionRemainsAbsent()
    {
        var storage = new RecordingStorage(null); var browser = new NoBrowser();

        Assert.Null(await new CloudAuthorizationService(storage, browser).RestoreAsync(Options));

        AssertUnchanged(storage, null, browser, 1);
    }

    [Theory]
    [MemberData(nameof(InvalidStoredSessions))]
    public async Task MalformedOrUnsupportedStoredSessionsAreRefusedWithoutProviderMutation(string scenario, string raw)
    {
        Assert.False(string.IsNullOrWhiteSpace(scenario));
        var storage = new RecordingStorage(raw); var browser = new NoBrowser();

        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            new CloudAuthorizationService(storage, browser).RestoreAsync(Options));

        Assert.Equal("The saved cloud session is invalid.", error.Message);
        Assert.Null(error.InnerException);
        Assert.DoesNotContain(Access, error.ToString());
        Assert.DoesNotContain(Refresh, error.ToString());
        AssertUnchanged(storage, raw, browser, 1);
    }

    public static IEnumerable<object[]> InvalidStoredSessions()
    {
        var access = JsonSerializer.Serialize(Access);
        var refresh = JsonSerializer.Serialize(Refresh);
        var fields = $"\"accessToken\":{access},\"refreshToken\":{refresh},\"expiresAtUtc\":\"{Expiry}\"";
        string Object(string body) => "{" + body + "}";
        yield return ["future-version", Object(fields + ",\"version\":2")];
        yield return ["unknown-account-metadata", Object(fields + ",\"accountId\":\"synthetic-account\"")];
        yield return ["unknown-custody-metadata", Object(fields + ",\"custody\":{\"revision\":2}")];
        yield return ["duplicate-access", Object(fields + ",\"accessToken\":" + access)];
        yield return ["duplicate-refresh", Object(fields + ",\"refreshToken\":null")];
        yield return ["duplicate-expiry", Object(fields + ",\"expiresAtUtc\":\"2100-01-01T00:00:00Z\"")];
        yield return ["escaped-duplicate-access", Object(fields + ",\"\\u0061ccessToken\":" + access)];
        yield return ["missing-access", Object($"\"refreshToken\":{refresh},\"expiresAtUtc\":\"{Expiry}\"")];
        yield return ["missing-refresh", Object($"\"accessToken\":{access},\"expiresAtUtc\":\"{Expiry}\"")];
        yield return ["missing-expiry", Object($"\"accessToken\":{access},\"refreshToken\":{refresh}")];
        yield return ["null-access", Object($"\"accessToken\":null,\"refreshToken\":{refresh},\"expiresAtUtc\":\"{Expiry}\"")];
        yield return ["empty-access", Object($"\"accessToken\":\"\",\"refreshToken\":{refresh},\"expiresAtUtc\":\"{Expiry}\"")];
        yield return ["whitespace-access", Object($"\"accessToken\":\" \",\"refreshToken\":{refresh},\"expiresAtUtc\":\"{Expiry}\"")];
        yield return ["number-access", Object($"\"accessToken\":7,\"refreshToken\":{refresh},\"expiresAtUtc\":\"{Expiry}\"")];
        yield return ["number-refresh", Object($"\"accessToken\":{access},\"refreshToken\":7,\"expiresAtUtc\":\"{Expiry}\"")];
        yield return ["null-expiry", Object($"\"accessToken\":{access},\"refreshToken\":{refresh},\"expiresAtUtc\":null")];
        yield return ["number-expiry", Object($"\"accessToken\":{access},\"refreshToken\":{refresh},\"expiresAtUtc\":7")];
        yield return ["invalid-expiry", Object($"\"accessToken\":{access},\"refreshToken\":{refresh},\"expiresAtUtc\":\"not-a-date\"")];
        yield return ["case-mismatched-access", Object($"\"AccessToken\":{access},\"refreshToken\":{refresh},\"expiresAtUtc\":\"{Expiry}\"")];
        yield return ["array-root", "[" + Object(fields) + "]"];
        yield return ["null-root", "null"];
        yield return ["truncated-object", "{" + fields];
        yield return ["two-roots", Object(fields) + Object(fields)];
        yield return ["trailing-comma", Object(fields + ",")];
        yield return ["excess-depth", Object(fields + ",\"future\":{\"nested\":{\"version\":2}}")];
    }

    [Fact]
    public async Task OversizedStoredSessionIsRefusedWithoutChangingItsOriginalValue()
    {
        var raw = new string('x', 65537) + Access;
        var storage = new RecordingStorage(raw); var browser = new NoBrowser();

        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            new CloudAuthorizationService(storage, browser).RestoreAsync(Options));

        Assert.DoesNotContain(Access, error.ToString());
        AssertUnchanged(storage, raw, browser, 1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationDuringSecureReadRefusesBothPresentAndAbsentResults(bool absent)
    {
        var raw = absent ? null : JsonSerializer.Serialize(new CloudSessionTokens(Access, Refresh,
            DateTimeOffset.Parse(Expiry, CultureInfo.InvariantCulture)), LocalWriterOptions);
        var storage = new PausedStorage(raw); var browser = new NoBrowser();
        using var cancellation = new CancellationTokenSource();
        var restore = new CloudAuthorizationService(storage, browser).RestoreAsync(Options, cancellation.Token);
        await storage.Started.Task;
        cancellation.Cancel(); storage.Release.TrySetResult();

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => restore);

        Assert.Equal(cancellation.Token, error.CancellationToken);
        AssertUnchanged(storage, raw, browser, 1);
    }

    [Fact]
    public async Task CancellationBeforeReadDoesNotContactSecureStorage()
    {
        var raw = JsonSerializer.Serialize(new CloudSessionTokens(Access, null,
            DateTimeOffset.Parse(Expiry, CultureInfo.InvariantCulture)), LocalWriterOptions);
        var storage = new RecordingStorage(raw); var browser = new NoBrowser();
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new CloudAuthorizationService(storage, browser).RestoreAsync(Options, cancellation.Token));

        AssertUnchanged(storage, raw, browser, 0);
    }

    private static void AssertUnchanged(RecordingStorage storage, string? original, NoBrowser browser, int reads)
    {
        Assert.Equal(original, storage.Value);
        Assert.Equal(reads, storage.GetCalls);
        Assert.Equal(0, storage.SetCalls);
        Assert.Equal(0, storage.RemoveCalls);
        Assert.Equal(0, browser.Calls);
    }

    private static string ExpectedStorageKey() => "cloud-session.v1." + Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(Options.Issuer + "\n" + Options.ClientId + "\n" + Options.RedirectUri)));

    private class RecordingStorage(string? value) : ISecureStorageService
    {
        public string? Value { get; private set; } = value;
        public string? LastKey { get; private set; }
        public int GetCalls { get; private set; }
        public int SetCalls { get; private set; }
        public int RemoveCalls { get; private set; }
        public virtual Task<string?> GetAsync(string key)
        { GetCalls++; LastKey = key; return Task.FromResult(Value); }
        public Task SetAsync(string key, string next)
        { SetCalls++; Value = next; return Task.CompletedTask; }
        public Task<bool> RemoveAsync(string key)
        { RemoveCalls++; var existed = Value is not null; Value = null; return Task.FromResult(existed); }
    }

    private sealed class PausedStorage(string? value) : RecordingStorage(value)
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async Task<string?> GetAsync(string key)
        {
            var original = await base.GetAsync(key);
            Started.TrySetResult(); await Release.Task;
            return original;
        }
    }

    private sealed class NoBrowser : IAuthorizationBrowser
    {
        public int Calls { get; private set; }
        public Task<Uri> AuthorizeAsync(Uri authorizationUri, Uri redirectUri, CancellationToken ct = default)
        { Calls++; throw new InvalidOperationException("Local restore must not open an authorization browser."); }
    }
}
