// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Text.Json;
using Aquavelle.Platform.Client;
using Aquavelle.Platform.Contracts;
namespace Aquavelle.UI.Tests.Features.Connected;

// Original native session/command source with only the deliberate public read controlled; ALL UNRUN.
public sealed partial class CloudSessionTests
{
    private static ServerCapabilitiesDto DeclarationFixture() => new() { SchemaVersion = 1, ApiVersion = "v1", FederationSupported = false,
        Areas = ServerCapabilitiesDto.AreaIds.Select(id => new ServerAreaDeclarationDto { AreaId = id, Declaration = "configured" }).ToArray() };
    [Fact] public async Task DeclarationCheckUsesPublishedGatewayRatherThanUncommittedEditorAndCopiesEightRows()
    {
        var clock = new Clock(); var auth = new Authorization(clock); using var session = await CreateAsync(auth, clock, new Gateway());
        var calls = new List<Uri>(); var received = DeclarationFixture();
        session.ReadServerDeclarations = (uri, _) => { calls.Add(uri); return Task.FromResult(received); };
        session.Gateway = "https://uncommitted-other.invalid/";
        await session.CheckServerDeclarationsCommand.ExecuteAsync(null);
        Assert.Equal("https://gateway.example/", Assert.Single(calls).AbsoluteUri); Assert.Equal("received", session.ServerDeclarationState);
        Assert.Equal("https://gateway.example/", session.ServerDeclarationGateway); Assert.Equal(8, session.ServerDeclarations.Count);
        received.Areas[0] = new() { AreaId = "stream", Declaration = "disabled" };
        Assert.All(session.ServerDeclarations, row => Assert.Equal("configured", row.Declaration));
        Assert.False(auth.Started.Task.IsCompleted); Assert.True(session.IsSignedIn);
    }
    [Fact] public async Task ExplicitLocalOnlyNeverStartsThePublicReaderOrChangesLocalIntent()
    {
        var clock = new Clock(); using var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        await session.DisconnectCommand.ExecuteAsync(null); var reads = 0;
        session.ReadServerDeclarations = (_, _) => { reads++; return Task.FromResult(DeclarationFixture()); };
        await session.CheckServerDeclarationsCommand.ExecuteAsync(null);
        Assert.True(session.IsLocalOnly); Assert.Equal(0, reads); Assert.Equal("not-connected", session.ServerDeclarationState);
        Assert.All(session.ServerDeclarations, row => Assert.Equal("unknown", row.Declaration));
    }
    [Theory]
    [InlineData("older", "unknown")]
    [InlineData("format", "unsupported")]
    [InlineData("schema", "unsupported")]
    [InlineData("offline", "unavailable")]
    [InlineData("timeout", "unavailable")]
    public async Task FailedOrUnsupportedDeclarationsKeepEveryAreaUnknownWithoutRetiringSignIn(string failure, string expected)
    {
        var clock = new Clock(); using var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        var original = session.CurrentProfile;
        Exception error = failure switch { "older" => new PlatformApiException(HttpStatusCode.NotFound, new()),
            "format" => new JsonException("Synthetic malformed metadata"), "schema" => new NotSupportedException("Synthetic schema"),
            "timeout" => new OperationCanceledException("Synthetic SDK body deadline, without user cancellation"),
            _ => new HttpRequestException("Synthetic offline") };
        session.ReadServerDeclarations = (_, _) => Task.FromException<ServerCapabilitiesDto>(error);
        await session.CheckServerDeclarationsCommand.ExecuteAsync(null);
        Assert.Equal(expected, session.ServerDeclarationState); Assert.Same(error, session.FirstServerDeclarationFailure);
        Assert.Same(original, session.CurrentProfile); Assert.True(session.IsSignedIn);
        Assert.All(session.ServerDeclarations, row => Assert.Equal("unknown", row.Declaration));
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LateDeclarationResultNeverPublishesForAnotherActorOrAnAbaReturn(bool aba)
    {
        var clock = new Clock(); using var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        var first = session.CurrentProfile; var gate = new TaskCompletionSource<ServerCapabilitiesDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.ReadServerDeclarations = (_, _) => gate.Task; Task? original = null;
        try
        {
            original = session.CheckServerDeclarationsCommand.ExecuteAsync(null); Assert.Equal("checking", session.ServerDeclarationState);
            session.CurrentProfile = session.Profiles[1]; if (aba) session.CurrentProfile = first;
            Assert.False(original.IsCompleted); gate.TrySetResult(DeclarationFixture()); await original;
            Assert.All(session.ServerDeclarations, row => Assert.Equal("unknown", row.Declaration)); Assert.Equal("idle", session.ServerDeclarationState);
        }
        finally { gate.TrySetResult(DeclarationFixture()); if (original is not null) await original; }
    }
    [Fact] public async Task OriginalCancelReturnsBeforeRetryAndDoesNotReportUnsupportedOrAvailable()
    {
        var clock = new Clock(); using var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        session.ReadServerDeclarations = async (_, ct) => { await Task.Delay(Timeout.InfiniteTimeSpan, ct); return DeclarationFixture(); };
        var original = session.CheckServerDeclarationsCommand.ExecuteAsync(null);
        try
        {
            Assert.Equal("checking", session.ServerDeclarationState); session.CancelPendingCommand.Execute(null); await original;
            Assert.False(session.IsBusy); Assert.Equal("cancelled", session.ServerDeclarationState);
            Assert.All(session.ServerDeclarations, row => Assert.Equal("unknown", row.Declaration));
            session.ReadServerDeclarations = (_, _) => Task.FromResult(DeclarationFixture()); await session.CheckServerDeclarationsCommand.ExecuteAsync(null);
            Assert.Equal("received", session.ServerDeclarationState);
        }
        finally { session.CancelPendingCommand.Execute(null); await original; }
    }
    [Fact] public async Task TerminalDisposalRetiresPendingDeclarationPresentationButJoinsTheOriginalTask()
    {
        var clock = new Clock(); var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        var gate = new TaskCompletionSource<ServerCapabilitiesDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.ReadServerDeclarations = (_, _) => gate.Task; Task? original = null;
        try { original = session.CheckServerDeclarationsCommand.ExecuteAsync(null); session.Dispose();
            Assert.False(original.IsCompleted); gate.TrySetResult(DeclarationFixture()); await original;
            Assert.All(session.ServerDeclarations, row => Assert.Equal("unknown", row.Declaration)); Assert.Equal("idle", session.ServerDeclarationState);
        } finally { gate.TrySetResult(DeclarationFixture()); if (original is not null) await original; session.Dispose(); }
    }
    [Fact] public async Task ActualActorPropertyPublicationRetiresAnAlreadyAcceptedDeclaration()
    {
        var clock = new Clock(); using var session = await CreateAsync(new Authorization(clock), clock, new Gateway());
        session.ReadServerDeclarations = (_, _) => Task.FromResult(DeclarationFixture()); await session.CheckServerDeclarationsCommand.ExecuteAsync(null);
        Assert.Equal("received", session.ServerDeclarationState); session.CurrentProfile = session.Profiles[1];
        Assert.All(session.ServerDeclarations, row => Assert.Equal("unknown", row.Declaration)); Assert.Equal("idle", session.ServerDeclarationState);
    }
}
