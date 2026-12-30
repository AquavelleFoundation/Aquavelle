// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Platform.Client;
using Aquavelle.Platform.Contracts;
using Aquavelle.Platform.Contracts.Media;
using Aquavelle.UI.Shell;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Localization;
using Avalonia.Headless.XUnit;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Aquavelle.UI.Tests.Features.Connected;

// Authored source scenarios; no test, transport or provider has been run by this proposal.
public sealed partial class CloudSessionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task VersionOneAbsentModeStillConnectsButPersistedLocalOnlyDoesNotRestoreIdentity(bool localOnly)
    {
        var path = Path.Combine(_directory, "gateway.json"); Directory.CreateDirectory(_directory);
        var options = ModeOptions() with { LocalOnly = localOnly };
        var json = JsonNode.Parse(JsonSerializer.Serialize(options, CloudConnectionJsonContext.Default.CloudConnectionOptions))!.AsObject();
        if (!localOnly) json.Remove("localOnly"); // Genuine old version-one document, not a renamed storage leaf.
        await File.WriteAllTextAsync(path, json.ToJsonString(), TestContext.Current.CancellationToken);
        var auth = new ModeAuthorization(); var created = 0; var gateway = new Gateway();
        using var session = new CloudSessionViewModel(auth, path, uri => { created++; return new ModeTransport(gateway, uri); });
        await session.InitializeAsync(TestContext.Current.CancellationToken);
        Assert.Equal(localOnly ? 0 : 1, created); Assert.Equal(localOnly ? 0 : 1, auth.Restores);
        Assert.Equal(localOnly, session.IsLocalOnly); Assert.Equal(!localOnly, session.IsConfigured);
        Assert.Equal(localOnly, session.CanConnect); Assert.True(session.HasSavedGateway);
        Assert.Equal("https://gateway.example/", session.Gateway); Assert.False(session.HasConnectionDraft);
        if (localOnly)
        {
            await session.InitializeAsync(TestContext.Current.CancellationToken); Assert.Equal(0, created); Assert.Equal(0, auth.Restores);
            Assert.True(session.LastConnectionMode!.Complete); Assert.True(session.LastConnectionMode.WorkJoined);
        }
    }

    [Theory]
    [InlineData("\"localOnly\":null")]
    [InlineData("\"localOnly\":\"true\"")]
    [InlineData("\"LocalOnly\":true")]
    [InlineData("\"localOnly\":true,\"localOnly\":false")]
    public async Task UnreceivedOrAmbiguousModeNeverBecomesAutomaticConnect(string property)
    {
        Directory.CreateDirectory(_directory); var path = Path.Combine(_directory, "gateway.json");
        var raw = JsonSerializer.Serialize(ModeOptions(), CloudConnectionJsonContext.Default.CloudConnectionOptions);
        var json = JsonNode.Parse(raw)!.AsObject(); json.Remove("localOnly");
        raw = json.ToJsonString(); raw = raw[..^1] + "," + property + "}";
        await File.WriteAllTextAsync(path, raw, TestContext.Current.CancellationToken);
        var auth = new ModeAuthorization(); var factories = 0;
        using var session = new CloudSessionViewModel(auth, path, uri => { factories++; return new ModeTransport(new Gateway(), uri); });
        await session.InitializeAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, factories); Assert.Equal(0, auth.Restores); Assert.Null(session.Client);
        Assert.Equal(raw, await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
    }

    [AvaloniaFact]
    public async Task LocalOnlyJoinsAndPersistsThenExplicitConnectRevalidatesTheSameTupleAndRestoresItsDraft()
    {
        var setup = await ModeSessionAsync(); using var session = setup.Session;
        using var feature = new ModeFeature(session) { Raw = "Original connected draft" };
        using var drafts = new DraftPersistenceCoordinator(session,
            new ConnectedDraftStore(new SecureStorage(), Path.Combine(_directory, "drafts")),
            new Dictionary<string, ConnectedFeatureViewModel> { ["mode"] = feature });
        session.HasConnectedDrafts = () => feature.HasDraft;
        var account = session.Account!.AccountId; var profile = session.CurrentProfile!.Id;
        var rawGateway = session.Gateway; var rawIssuer = session.Issuer;
        await session.DisconnectCommand.ExecuteAsync(null);
        var disconnected = session.LastConnectionMode!;
        Assert.True(disconnected.Complete); Assert.True(disconnected.WorkJoined); Assert.True(disconnected.Detached);
        Assert.True(disconnected.SettingsMoveReturned); Assert.True(disconnected.DisposeReturned);
        Assert.Equal(1, setup.Transports[0].Disposals); Assert.Equal(0, setup.Authorization.SignOuts);
        Assert.True(session.IsLocalOnly); Assert.False(session.AcceptsConnectedWork); Assert.Null(session.Client);
        Assert.False(session.IsSignedIn); Assert.True(session.CanForgetSavedSignIn); Assert.Equal("", feature.Raw);
        Assert.Equal(rawGateway, session.Gateway); Assert.Equal(rawIssuer, session.Issuer);
        var json = JsonNode.Parse(await File.ReadAllTextAsync(setup.Path, TestContext.Current.CancellationToken))!;
        Assert.True(json["localOnly"]!.GetValue<bool>()); Assert.Equal(1, json["version"]!.GetValue<int>());
        Assert.NotNull(setup.Authorization.Saved); // Local-only was not an OS sign-out or credential removal.
        await session.ConnectCommand.ExecuteAsync(null);
        Assert.True(session.LastConnectionMode!.Complete); Assert.True(session.AcceptsConnectedWork); Assert.False(session.IsLocalOnly);
        Assert.Equal(1, setup.Authorization.Restores); Assert.Equal(2, setup.Gateway.AccountRequests);
        Assert.Equal(account, session.Account!.AccountId); Assert.Equal(profile, session.CurrentProfile!.Id);
        Assert.Equal("Original connected draft", feature.Raw); Assert.True(feature.HasDraft);
        Assert.Equal(rawGateway, session.Gateway); Assert.Equal(rawIssuer, session.Issuer); Assert.False(session.HasConnectionDraft);
        Assert.Equal("https://gateway.example/", setup.Authorization.LastRestore!.Issuer);
        Assert.Equal("native", setup.Authorization.LastRestore.ClientId); Assert.Equal(ModeOptions().RedirectUri, setup.Authorization.LastRestore.RedirectUri);
        Assert.False(JsonNode.Parse(await File.ReadAllTextAsync(setup.Path, TestContext.Current.CancellationToken))!["localOnly"]!.GetValue<bool>());
        var entered = 0; await feature.Run(_ => { entered++; return Task.CompletedTask; }); Assert.Equal(1, entered);
    }

    [AvaloniaFact]
    public async Task DisconnectWaitsForTheOriginalFeatureBodyAndItsFinallyBeforeDisposingItsTransport()
    {
        var setup = await ModeSessionAsync(); using var session = setup.Session; using var feature = new ModeFeature(session);
        var started = ModeSignal(); var body = ModeSignal(); var cleanupEntered = ModeSignal(); var cleanup = ModeSignal();
        CancellationToken originalToken = default;
        var actual = feature.Run(async ct =>
        {
            originalToken = ct; started.TrySetResult();
            try { await body.Task; } finally { cleanupEntered.TrySetResult(); await cleanup.Task; }
        });
        Task? disconnect = null;
        try
        {
            await started.Task; disconnect = session.DisconnectCommand.ExecuteAsync(null);
            Assert.True(originalToken.IsCancellationRequested); Assert.False(disconnect.IsCompleted);
            Assert.Equal(0, setup.Transports[0].Disposals); Assert.False(session.AcceptsConnectedWork);
            var refused = 0; await feature.Run(_ => { refused++; return Task.CompletedTask; }); Assert.Equal(0, refused);
            body.TrySetResult(); await cleanupEntered.Task; Assert.False(actual.IsCompleted); Assert.False(disconnect.IsCompleted);
            Assert.Equal(0, setup.Transports[0].Disposals);
            cleanup.TrySetResult(); await actual; await disconnect;
            Assert.True(session.LastConnectionMode!.Complete);
            Assert.Contains(session.LastConnectionMode.Children, child => ReferenceEquals(child.Actual, actual) && child.Joined && child.Returned);
            Assert.Equal(1, setup.Transports[0].Disposals);
        }
        finally { body.TrySetResult(); cleanup.TrySetResult(); await actual; if (disconnect is not null) await disconnect; }
    }

    [AvaloniaFact]
    public async Task PendingTokenRefreshIsJoinedAndItsDiagnosticTaskReferenceIsReleasedBeforeOldDisposal()
    {
        var clock = new Clock(); var setup = await ModeSessionAsync(clock); using var session = setup.Session;
        setup.Authorization.RefreshRelease = new(TaskCreationOptions.RunContinuationsAsynchronously); clock.Advance();
        var token = session.GetAccessTokenAsync(TestContext.Current.CancellationToken);
        await setup.Authorization.RefreshEntered.Task;
        var disconnect = session.DisconnectCommand.ExecuteAsync(null);
        try
        {
            Assert.False(disconnect.IsCompleted); Assert.Equal(0, setup.Transports[0].Disposals);
            setup.Authorization.RefreshRelease.TrySetResult(new("refreshed", "rotated", clock.GetUtcNow().AddHours(1)));
            await token; await disconnect;
            Assert.True(session.LastConnectionMode!.Complete); Assert.Equal(1, setup.Transports[0].Disposals);
            Assert.Contains(session.LastConnectionMode.Children, child => child.CredentialBearing && child.Joined && child.ReferenceReleased && child.Actual is null);
        }
        finally { setup.Authorization.RefreshRelease.TrySetCanceled(); try { await token; } catch (OperationCanceledException) { } await disconnect; }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedOriginalPreservationKeepsTheActualOldActorAndNeverCommitsLocalOnly(bool final)
    {
        var setup = await ModeSessionAsync(); using var session = setup.Session; var client = session.Client; var account = session.Account;
        var failure = new InvalidOperationException(final ? "Final preservation failed" : "Initial preservation failed"); var calls = 0;
        session.PreserveDraftsAsync = _ => ++calls == (final ? 2 : 1) ? Task.FromException(failure) : Task.CompletedTask;
        await session.DisconnectCommand.ExecuteAsync(null);
        var receipt = session.LastConnectionMode!;
        Assert.Same(failure, receipt.FirstFailure); Assert.False(receipt.Complete); Assert.False(receipt.Detached);
        Assert.False(receipt.SettingsMoveEntered); Assert.Same(client, session.Client); Assert.Same(account, session.Account);
        Assert.Equal(0, setup.Transports[0].Disposals); Assert.Equal(!final, session.AcceptsConnectedWork);
        Assert.Equal("  https://gateway.example/  ", session.Gateway); Assert.Equal(0, setup.Authorization.SignOuts);
    }

    [AvaloniaFact]
    public async Task ThrowingCancellationAndLaterProducerFailureStillJoinAllActualTasksAndRetainFirstOrder()
    {
        var setup = await ModeSessionAsync(); using var session = setup.Session; using var feature = new ModeFeature(session);
        var started = ModeSignal(); var release = ModeSignal(); var cancellationFailure = new InvalidOperationException("Cancellation callback");
        var later = new InvalidOperationException("Original producer finally");
        var original = feature.Original(async () =>
        {
            using var registration = feature.Token.Register(() => throw cancellationFailure);
            started.TrySetResult(); await release.Task; throw later;
        });
        await started.Task; var disconnect = session.DisconnectCommand.ExecuteAsync(null);
        try
        {
            Assert.False(disconnect.IsCompleted); Assert.Equal(0, setup.Transports[0].Disposals);
            release.TrySetResult(); Assert.Same(later, await Record.ExceptionAsync(() => original)); await disconnect;
            var receipt = session.LastConnectionMode!;
            var first = Assert.IsType<AggregateException>(receipt.FirstFailure); Assert.Same(cancellationFailure, Assert.Single(first.InnerExceptions));
            Assert.Contains(receipt.Failures, item => ReferenceEquals(later, item.Error)); Assert.True(receipt.WorkJoined);
            Assert.All(receipt.Children, child => Assert.True(child.Joined)); Assert.False(receipt.Detached); Assert.False(receipt.Complete);
        }
        finally { release.TrySetResult(); try { await original; } catch (InvalidOperationException) { } await disconnect; }
    }

    [AvaloniaFact]
    public async Task SettingsMoveFailureLeavesTheOriginalActorAndOneTemporaryCleanupWithoutClaimingSuccess()
    {
        var setup = await ModeSessionAsync(); using var session = setup.Session;
        File.Delete(setup.Path); Directory.CreateDirectory(setup.Path); var original = session.Client;
        await session.DisconnectCommand.ExecuteAsync(null); var receipt = session.LastConnectionMode!;
        Assert.NotNull(receipt.FirstFailure); Assert.True(receipt.SettingsMoveEntered); Assert.False(receipt.SettingsMoveReturned);
        Assert.True(receipt.TemporaryCleanupEntered); Assert.True(receipt.TemporaryCleanupReturned); Assert.False(File.Exists(receipt.TemporaryPath));
        Assert.Same(original, session.Client); Assert.False(receipt.Detached); Assert.False(receipt.Complete); Assert.Equal(0, setup.Transports[0].Disposals);
        Assert.True(Directory.Exists(setup.Path)); Assert.False(session.IsLocalOnly); Assert.True(session.ConnectionNeedsAttention);
    }

    [AvaloniaFact]
    public async Task AnEnteredDisposeFailureCannotBeReportedAsLocalOnlySuccessOrReplayedByConnect()
    {
        var setup = await ModeSessionAsync(); using var session = setup.Session;
        var failure = new InvalidOperationException("Original transport disposal failed"); setup.Transports[0].DisposeFailure = failure;
        await session.DisconnectCommand.ExecuteAsync(null); var receipt = session.LastConnectionMode!;
        Assert.Same(failure, receipt.FirstFailure); Assert.True(receipt.Detached); Assert.True(receipt.DisposeEntered);
        Assert.False(receipt.DisposeReturned); Assert.False(receipt.Complete); Assert.True(receipt.RequiresProcessExit);
        Assert.True(session.IsLocalOnly); Assert.Null(session.Client); var factories = setup.Transports.Count;
        await session.ConnectCommand.ExecuteAsync(null);
        Assert.Equal(factories, setup.Transports.Count); Assert.Equal(1, setup.Transports[0].Disposals);
        Assert.NotNull(session.LastConnectionMode!.FirstFailure); Assert.False(session.LastConnectionMode.Complete);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublisherFailureAfterActualDetachCannotSkipTheOriginalTransportCleanup(bool disposalAlsoFails)
    {
        var setup = await ModeSessionAsync(); using var session = setup.Session;
        var first = new InvalidOperationException("Original publisher after detach");
        var later = new InvalidOperationException("Original transport cleanup");
        if (disposalAlsoFails) setup.Transports[0].DisposeFailure = later;
        session.OriginalPresentationPublisher = original =>
        {
            original();
            if (session.LastConnectionMode is { Detached: true }) throw first;
        };
        await session.DisconnectCommand.ExecuteAsync(null); var receipt = session.LastConnectionMode!;
        Assert.True(receipt.Detached); Assert.Null(session.Client); Assert.Same(first, receipt.FirstFailure);
        Assert.True(receipt.DisposeEntered); Assert.Equal(!disposalAlsoFails, receipt.DisposeReturned); Assert.False(receipt.Complete);
        Assert.Equal(1, setup.Transports[0].Disposals);
        if (disposalAlsoFails) Assert.Contains(receipt.Failures, item => ReferenceEquals(later, item.Error));
        session.OriginalPresentationPublisher = null;
    }

    [AvaloniaFact]
    public async Task RawTupleABADuringPreservationPermanentlyRetiresTheOriginalDisconnect()
    {
        var setup = await ModeSessionAsync(); using var session = setup.Session; var entered = ModeSignal(); var release = ModeSignal();
        session.PreserveDraftsAsync = _ => { entered.TrySetResult(); return release.Task; };
        var original = session.Client; var raw = session.ClientId; var pending = session.DisconnectCommand.ExecuteAsync(null);
        try
        {
            await entered.Task; session.ClientId = "Newer raw attempt"; session.ClientId = raw; release.TrySetResult(); await pending;
            Assert.Same(original, session.Client); Assert.False(session.LastConnectionMode!.Complete);
            Assert.False(session.LastConnectionMode.SettingsMoveEntered); Assert.Equal(0, setup.Transports[0].Disposals);
            Assert.True(session.AcceptsConnectedWork); Assert.Equal(raw, session.ClientId);
        }
        finally { release.TrySetResult(); await pending; }
    }

    [AvaloniaFact]
    public async Task AConnectionAttemptInsideItsOriginalProducerRefusesInsteadOfAwaitingItself()
    {
        var setup = await ModeSessionAsync(); using var session = setup.Session; using var feature = new ModeFeature(session);
        var entered = 0;
        await feature.Run(async _ => { entered++; await session.DisconnectCommand.ExecuteAsync(null); });
        Assert.Equal(1, entered); Assert.Same(session.Client, session.LastConnectionMode!.OriginalClient);
        Assert.NotNull(session.LastConnectionMode.FirstFailure); Assert.False(session.LastConnectionMode.BlockCommitted);
        Assert.False(session.LastConnectionMode.Detached); Assert.Equal(0, setup.Transports[0].Disposals); Assert.True(session.AcceptsConnectedWork);
    }

    [AvaloniaFact]
    public async Task AnUnownedConnectedDraftCannotBeSilentlyAttachedDiscardedOrSavedUnderAnotherActor()
    {
        var setup = await ModeSessionAsync(signedIn: false); using var session = setup.Session;
        using var feature = new ModeFeature(session) { Raw = "Never owned by a remote profile" };
        session.HasConnectedDrafts = () => feature.HasDraft;
        await session.DisconnectCommand.ExecuteAsync(null);
        Assert.Equal("Never owned by a remote profile", feature.Raw); Assert.False(session.LastConnectionMode!.BlockCommitted);
        Assert.Null(session.Account); Assert.False(session.LastConnectionMode.Detached); Assert.Equal(0, setup.Transports[0].Disposals);
    }

    [AvaloniaFact]
    public async Task ARefusedConfigureFactoryDoesNotCancelOrDisposeTheOriginalWorkingFeature()
    {
        var clock = new Clock(); var auth = new ModeAuthorization(clock); var gateway = new Gateway(); var transports = new List<ModeTransport>(); var fail = false;
        using var session = new CloudSessionViewModel(auth, Path.Combine(_directory, "gateway.json"), uri =>
        { if (fail) throw new InvalidOperationException("Factory refused"); var value = new ModeTransport(gateway, uri); transports.Add(value); return value; }, clock)
        { Gateway = "https://gateway.example/", Issuer = "https://gateway.example", ClientId = "native", RedirectUri = ModeOptions().RedirectUri };
        await session.ConfigureCommand.ExecuteAsync(null); await session.SignInCommand.ExecuteAsync(null); using var feature = new ModeFeature(session);
        var started = ModeSignal(); var release = ModeSignal(); CancellationToken token = default;
        var original = feature.Run(async ct => { token = ct; started.TrySetResult(); await release.Task; }); await started.Task;
        try
        {
            fail = true; session.ClientId = "Prepared replacement"; await session.ConfigureCommand.ExecuteAsync(null);
            Assert.False(token.IsCancellationRequested); Assert.False(original.IsCompleted); Assert.True(session.AcceptsConnectedWork);
            Assert.Equal(0, transports[0].Disposals); Assert.False(session.LastConnectionMode!.BlockCommitted);
            Assert.True(session.HasConnectionDraft); Assert.Equal(0, auth.SignOuts);
        }
        finally { release.TrySetResult(); await original; }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReconfigurationAndLaterInitializationJoinTheOriginalFeatureBeforeReplacingItsTransport(bool initialize)
    {
        var setup = await ModeSessionAsync(); using var session = setup.Session; using var feature = new ModeFeature(session);
        var started = ModeSignal(); var release = ModeSignal(); var old = session.Client;
        var original = feature.Run(async _ => { started.TrySetResult(); await release.Task; }); await started.Task;
        Task? replacement = null;
        try
        {
            if (initialize) replacement = session.InitializeAsync();
            else { session.ClientId = "Explicit replacement"; replacement = session.ConfigureCommand.ExecuteAsync(null); }
            Assert.False(replacement.IsCompleted); Assert.Same(old, session.Client); Assert.Equal(0, setup.Transports[0].Disposals);
            release.TrySetResult(); await original; await replacement;
            Assert.NotSame(old, session.Client); Assert.Equal(1, setup.Transports[0].Disposals); Assert.True(session.AcceptsConnectedWork);
            Assert.True(session.LastConnectionMode!.WorkJoined); Assert.True(session.LastConnectionMode.Complete);
            var fresh = 0; await feature.Run(_ => { fresh++; return Task.CompletedTask; }); Assert.Equal(1, fresh);
        }
        finally { release.TrySetResult(); await original; if (replacement is not null) await replacement; }
    }

    [AvaloniaFact]
    public async Task ExplicitForgetWhileLocalOnlyUsesTheOriginalSignOutAndDoesNotConnectOrEraseTheSavedTuple()
    {
        var setup = await ModeSessionAsync(); using var session = setup.Session; await session.DisconnectCommand.ExecuteAsync(null);
        var factories = setup.Transports.Count; var raw = session.Gateway;
        await session.SignOutCommand.ExecuteAsync(null);
        Assert.Equal(1, setup.Authorization.SignOuts); Assert.Null(setup.Authorization.Saved); Assert.Equal(0, setup.Authorization.Restores);
        Assert.Equal(factories, setup.Transports.Count); Assert.True(session.IsLocalOnly); Assert.Null(session.Client);
        Assert.Equal(raw, session.Gateway); Assert.True(session.HasSavedGateway);
    }

    [AvaloniaFact]
    public async Task TerminalWorkspaceShutdownStillJoinsAndPerformsItsOriginalFinalDraftPreservationAfterLocalOnly()
    {
        var setup = await ModeSessionAsync(); var session = setup.Session;
        using var main = await DepartureMainAsync(session, new DeparturePreferences());
        await session.DisconnectCommand.ExecuteAsync(null); Assert.True(session.LastConnectionMode!.Complete);
        await main.PrepareShutdownAsync(); Assert.Null(session.Client); Assert.Equal(1, setup.Transports[0].Disposals);
        Assert.True(session.IsLocalOnly); Assert.Equal(0, setup.Authorization.SignOuts);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OriginalPlaybackCloseCannotAwaitItsOwnDisconnectJoin(bool afterAwait)
    {
        var setup = await ModeSessionAsync(); using var session = setup.Session;
        var player = new ModePlayback();
        using var workspace = ModeWorkspace(session, player);
        var entered = ModeSignal(); var cleanupEscape = ModeSignal(); Task? nested = null;
        var client = session.Client; var account = session.Account;
        player.OnClose = async () =>
        {
            if (afterAwait) await Task.Yield(); // The original player callback keeps its actual async context.
            entered.TrySetResult();
            nested = session.DisconnectCommand.ExecuteAsync(null);
            // The escape is only fixture cleanup if the old self-join never settles.
            await Task.WhenAny(nested, cleanupEscape.Task);
            if (!cleanupEscape.Task.IsCompleted) await nested;
        };
        Task? stop = null;
        try
        {
            stop = workspace.StopPlaybackAsync();
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            await stop.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.NotNull(nested); Assert.True(nested.IsCompletedSuccessfully);
            var refused = session.LastConnectionMode!;
            Assert.NotNull(refused.FirstFailure); Assert.False(refused.BlockCommitted);
            Assert.False(refused.Detached); Assert.False(refused.Complete);
            Assert.Same(client, session.Client); Assert.Same(account, session.Account);
            Assert.True(session.AcceptsConnectedWork); Assert.Equal(0, setup.Transports[0].Disposals);
            Assert.Equal(1, player.CloseCalls); Assert.True(player.ActualClose!.IsCompletedSuccessfully);
            player.OnClose = null;
            await session.DisconnectCommand.ExecuteAsync(null);
            Assert.True(session.LastConnectionMode!.Complete); Assert.True(session.LastConnectionMode.WorkJoined);
            Assert.Equal(1, setup.Transports[0].Disposals); Assert.True(player.CloseCalls >= 2); // Actual context-clear callbacks may request another legitimate close.
        }
        finally
        {
            player.OnClose = null; cleanupEscape.TrySetResult();
            if (stop is not null) await stop.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            if (nested is not null) await nested.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        }
    }

    [AvaloniaFact]
    public async Task CompletedPlaybackCloseDoesNotPoisonItsInheritedLaterConnectionContext()
    {
        var setup = await ModeSessionAsync(); using var session = setup.Session;
        var player = new ModePlayback(); using var workspace = ModeWorkspace(session, player);
        var release = ModeSignal(); Task? inherited = null;
        async Task LaterDisconnect()
        {
            await release.Task;
            await session.DisconnectCommand.ExecuteAsync(null);
        }
        player.OnClose = () => { inherited = LaterDisconnect(); return Task.CompletedTask; };
        try
        {
            await workspace.StopPlaybackAsync();
            Assert.NotNull(inherited); Assert.False(inherited.IsCompleted);
            Assert.True(player.ActualClose!.IsCompletedSuccessfully); Assert.Equal(0, setup.Transports[0].Disposals);
            player.OnClose = null; release.TrySetResult();
            await inherited.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.True(session.LastConnectionMode!.Complete); Assert.True(session.LastConnectionMode.WorkJoined);
            Assert.True(session.IsLocalOnly); Assert.Equal(1, setup.Transports[0].Disposals);
            Assert.True(player.CloseCalls >= 2); // Actual context-clear callbacks may request another legitimate close.
        }
        finally
        {
            player.OnClose = null; release.TrySetResult();
            if (inherited is not null) await inherited.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        }
    }

    [AvaloniaTheory]
    [InlineData("disconnect", "success")]
    [InlineData("disconnect", "failure")]
    [InlineData("disconnect", "aba")]
    [InlineData("configure", "success")]
    [InlineData("initialize", "success")]
    public async Task MainOwnedPostClearCloseIsJoinedBeforeOldTransportRetirement(string action, string outcome)
    {
        var setup = await ModeSessionAsync(); using var session = setup.Session;
        var player = new ModePlayback();
        using var main = await DepartureMainAsync(session, new DeparturePreferences(), playback: player);
        var entered = ModeSignal(); var release = ModeSignal();
        var failure = new InvalidOperationException("Original post-clear player close");
        player.OnClose = () =>
        {
            var mode = session.LastConnectionMode;
            if (mode?.AccountClearEntered == true || mode?.Preparation?.AccountClearEntered == true)
            { entered.TrySetResult(); return release.Task; }
            return Task.CompletedTask;
        };
        if (action == "configure") session.ClientId = "Explicit replacement";
        Task? pending = null;
        try
        {
            pending = action == "disconnect" ? session.DisconnectCommand.ExecuteAsync(null)
                : action == "configure" ? session.ConfigureCommand.ExecuteAsync(null) : session.InitializeAsync();
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var originalMode = session.LastConnectionMode!;
            Assert.False(pending.IsCompleted); Assert.False(originalMode.WorkJoined);
            Assert.False(originalMode.Complete); Assert.False(originalMode.Detached);
            Assert.Equal(0, setup.Transports[0].Disposals);
            Assert.Contains(originalMode.Children, child => child.Receiver is PlatformWorkspace && !child.Joined);
            if (outcome == "aba")
            {
                var raw = session.ClientId; session.ClientId = "Newer source attempt"; session.ClientId = raw;
            }
            if (outcome == "failure") release.TrySetException(failure); else release.TrySetResult();
            await pending.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.True(player.ActualClose!.IsCompleted); Assert.True(originalMode.WorkJoined);
            Assert.All(originalMode.Children, child => Assert.True(child.Joined));
            if (outcome == "success")
            {
                Assert.True(originalMode.Complete); Assert.Equal(1, setup.Transports[0].Disposals);
            }
            else
            {
                Assert.False(originalMode.Complete); Assert.False(originalMode.Detached);
                Assert.Equal(0, setup.Transports[0].Disposals);
                Assert.NotNull(originalMode.FirstFailure);
                if (outcome == "failure") Assert.Same(failure, originalMode.FirstFailure);
            }
        }
        finally
        {
            player.OnClose = null; release.TrySetResult();
            if (pending is not null) await pending.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        }
    }

    [AvaloniaFact]
    public async Task MountedLegacyFirstStartRefreshesSignInAfterTheActualNullRestorePublishesItsTuple()
    {
        Directory.CreateDirectory(_directory); var path = Path.Combine(_directory, "gateway.json");
        var json = JsonNode.Parse(JsonSerializer.Serialize(ModeOptions(), CloudConnectionJsonContext.Default.CloudConnectionOptions))!.AsObject();
        json.Remove("localOnly");
        await File.WriteAllTextAsync(path, json.ToJsonString(), TestContext.Current.CancellationToken);
        var release = new TaskCompletionSource<CloudSessionTokens?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var auth = new ModeAuthorization { RestoreRelease = release };
        using var session = new CloudSessionViewModel(auth, path, uri => new ModeTransport(new Gateway(), uri));
        var view = new CloudSessionView { DataContext = session };
        var window = new Window { Content = view, Width = 640, Height = 800 };
        Task? initialize = null;
        try
        {
            window.Show(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            initialize = session.InitializeAsync(); await auth.RestoreEntered.Task;
            Assert.False(initialize.IsCompleted); Assert.False(session.HasSavedGateway);
            Assert.False(view.FindControl<Button>("SignInAction")!.IsVisible);
            Assert.False(view.FindControl<Button>("ForgetSavedSignInAction")!.IsVisible);
            release.TrySetResult(null); await initialize;
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            Assert.True(session.IsConfigured); Assert.True(session.HasSavedGateway); Assert.False(session.IsSignedIn);
            Assert.True(view.FindControl<Button>("SignInAction")!.IsVisible);
            Assert.True(view.FindControl<Button>("ForgetSavedSignInAction")!.IsVisible);
            Assert.Equal(1, auth.Restores); Assert.Null(auth.Saved); Assert.Equal(0, auth.SignOuts);
        }
        finally
        {
            release.TrySetResult(null); if (initialize is not null) await initialize;
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task LaterInitializeReleasesTheTokenGateBeforeJoiningANewContextPlaybackClose()
    {
        var setup = await ModeSessionAsync(); using var session = setup.Session;
        var player = new ModePlayback(); using var main = await DepartureMainAsync(session, new DeparturePreferences(), playback: player);
        using var tokenCancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var entered = ModeSignal(); var armed = true; Task<string?>? actualToken = null; string? received = null;
        PropertyChangedEventHandler ready = (_, args) =>
        {
            if (!armed || args.PropertyName != nameof(session.AcceptsConnectedWork) || !session.AcceptsConnectedWork
                || session.LastConnectionMode?.Preparation is not { Published: true }) return;
            armed = false;
            player.OnClose = async () =>
            {
                entered.TrySetResult();
                actualToken = session.GetAccessTokenAsync(tokenCancellation.Token);
                received = await actualToken;
            };
            _ = main.Workspace!.StopPlaybackAsync(); // Original Main-owned borrowed close, not a replacement producer.
        };
        session.PropertyChanged += ready; Task? initialize = null;
        try
        {
            initialize = session.InitializeAsync();
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            await initialize.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.False(armed); Assert.NotNull(actualToken); Assert.True(actualToken.IsCompletedSuccessfully);
            Assert.Equal("original", received); Assert.True(session.LastConnectionMode!.Complete);
            Assert.True(session.LastConnectionMode.WorkJoined); Assert.All(session.LastConnectionMode.Children, child => Assert.True(child.Joined));
            Assert.Equal(1, setup.Transports[0].Disposals);
        }
        finally
        {
            session.PropertyChanged -= ready; player.OnClose = null; tokenCancellation.Cancel();
            if (initialize is not null) await initialize.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        }
    }

    private static TaskCompletionSource ModeSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static CloudConnectionOptions ModeOptions() => new(1, "https://gateway.example/", "https://gateway.example/", "native", "http://127.0.0.1:54123/oauth/callback");
    private sealed record ModeSetup(CloudSessionViewModel Session, ModeAuthorization Authorization, Gateway Gateway, List<ModeTransport> Transports, string Path);
    private async Task<ModeSetup> ModeSessionAsync(Clock? clock = null, bool signedIn = true)
    {
        clock ??= new Clock(); var auth = new ModeAuthorization(clock); var gateway = new Gateway(); var transports = new List<ModeTransport>();
        var path = Path.Combine(_directory, "gateway.json");
        var session = new CloudSessionViewModel(auth, path, uri => { var value = new ModeTransport(gateway, uri); transports.Add(value); return value; }, clock)
        { Gateway = "  https://gateway.example/  ", Issuer = "https://gateway.example", ClientId = "native", RedirectUri = ModeOptions().RedirectUri };
        await session.ConfigureCommand.ExecuteAsync(null); Assert.True(session.IsConfigured);
        if (signedIn) { await session.SignInCommand.ExecuteAsync(null); Assert.True(session.IsSignedIn); }
        return new(session, auth, gateway, transports, path);
    }
    private sealed class ModeAuthorization(Clock? originalClock = null) : ICloudAuthorizationService
    {
        private readonly Clock clock = originalClock ?? new();
        internal CloudSessionTokens? Saved;
        internal int Restores, SignOuts;
        internal CloudConnectionOptions? LastRestore;
        internal TaskCompletionSource RestoreEntered { get; } = ModeSignal();
        internal TaskCompletionSource<CloudSessionTokens?>? RestoreRelease;
        internal TaskCompletionSource RefreshEntered { get; } = ModeSignal();
        internal TaskCompletionSource<CloudSessionTokens>? RefreshRelease;
        public Task<CloudSessionTokens?> RestoreAsync(CloudConnectionOptions options, CancellationToken ct = default)
        { Restores++; LastRestore = options; RestoreEntered.TrySetResult(); return RestoreRelease?.Task ?? Task.FromResult(Saved); }
        public Task<CloudSessionTokens> SignInAsync(CloudConnectionOptions options, CancellationToken ct = default)
        { var actual = new CloudSessionTokens("original", "retained-refresh", clock.GetUtcNow().AddMinutes(1)); Saved = actual; return Task.FromResult(actual); }
        public Task<CloudSessionTokens> RefreshAsync(CloudConnectionOptions options, CloudSessionTokens tokens, CancellationToken ct = default)
        { RefreshEntered.TrySetResult(); return RefreshRelease?.Task ?? Task.FromResult(Saved = tokens with { ExpiresAtUtc = clock.GetUtcNow().AddHours(1) }); }
        public Task SignOutAsync(CloudConnectionOptions options, CloudSessionTokens? tokens, CancellationToken ct = default)
        { SignOuts++; Saved = null; return Task.CompletedTask; }
    }
    private sealed class ModeTransport : HttpClient
    {
        internal int Disposals;
        internal Exception? DisposeFailure;
        public ModeTransport(Gateway handler, Uri uri) : base(handler, disposeHandler: false) { BaseAddress = uri; }
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Disposals++; if (DisposeFailure is { } error) throw error;
            }
            base.Dispose(disposing);
        }
    }
    private PlatformWorkspace ModeWorkspace(CloudSessionViewModel session, IMediaPlayback playback)
        => new(new AppLocaleService(Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".language.json")),
            session, new LifecycleLocal(), new LifecycleArchives(), new LifecycleArchiveFiles(), new NoFiles(), playback,
            new ConnectedDraftStore(new SecureStorage(), Path.Combine(_directory, Guid.NewGuid().ToString("N") + "-drafts")));
    private sealed class ModePlayback : IMediaPlayback
    {
        internal Func<Task>? OnClose;
        internal int CloseCalls;
        internal Task? ActualClose;
        public MediaPlaybackAvailability Availability => new(false, "Original close ownership fixture only.");
        public Task OpenAsync(MediaPlaybackRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task PauseAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task CloseAsync(CancellationToken ct = default)
        { CloseCalls++; return ActualClose = OnClose?.Invoke() ?? Task.CompletedTask; }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
    private sealed class ModeFeature(CloudSessionViewModel session) : ConnectedFeatureViewModel(session)
    {
        internal string Raw = "";
        internal CancellationToken Token => ContextToken;
        public override bool HasDraft => Raw.Length != 0;
        public override JsonObject CaptureDraft() => new() { ["raw"] = Raw };
        public override void RestoreDraft(JsonObject draft) => Raw = draft["raw"]?.GetValue<string>() ?? "";
        public override void ClearPrivateContext() => Raw = "";
        internal Task Run(Func<CancellationToken, Task> body) => RequestAsync((_, ct) => body(ct));
        internal Task Original(Func<Task> body) => AdmitOperation(body);
    }
}
