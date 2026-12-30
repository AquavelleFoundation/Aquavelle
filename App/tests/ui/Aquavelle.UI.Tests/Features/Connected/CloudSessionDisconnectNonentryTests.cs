// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using Aquavelle.UI.Features.Connected;
using Avalonia.Headless.XUnit;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Features.Connected;

// Source scenarios only: no test, provider, transport or native operation was run for this proposal.
public sealed partial class CloudSessionTests
{
    [AvaloniaFact]
    public async Task PendingDisconnectDuplicateDoesNotReplaceItsModeInputOrOriginalTasks()
    {
        var setup = await ModeSessionAsync(); using var session = setup.Session;
        var entered = ModeSignal(); var release = ModeSignal(); var calls = 0;
        session.PreserveDraftsAsync = _ => ++calls == 1 ? Hold() : Task.CompletedTask;
        Task Hold() { entered.TrySetResult(); return release.Task; }
        var originalClient = session.Client; var modes = session.ConnectionModes.Count;
        var original = session.DisconnectCommand.ExecuteAsync(null);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var entry = session.LastDisconnectEntry!; var mode = session.LastConnectionMode!;
            var message = session.Message; var raw = session.ClientId;
            Assert.True(entry.Active); Assert.False(original.IsCompleted);
            Assert.Same(mode, entry.Mode); Assert.Same(original, entry.CommandTask); Assert.Same(original, entry.FullTask);
            Assert.Same(mode.ProducerTask, entry.ProducerTask);
            Assert.NotNull(entry.BodyTask); Assert.NotNull(entry.DisconnectTask);
            Assert.Same(release.Task, mode.InitialPreservationTask);
            var duplicate = session.DisconnectCommand.ExecuteAsync(null);
            Assert.True(duplicate.IsCompletedSuccessfully); Assert.NotSame(original, duplicate);
            Assert.Same(entry, session.LastDisconnectEntry); Assert.Same(mode, session.LastConnectionMode);
            Assert.Equal(modes + 1, session.ConnectionModes.Count); Assert.Equal(message, session.Message);
            Assert.Equal(raw, session.ClientId); Assert.Same(originalClient, session.Client);
            Assert.Equal(1, calls); Assert.Equal(0, setup.Transports[0].Disposals);
            release.TrySetResult(); await original;
            Assert.False(entry.Active); Assert.True(entry.SetupFinallyReached); Assert.True(entry.FullFinallyReached);
            Assert.True(mode.Complete); Assert.True(mode.DisposeReturned); Assert.Equal(2, calls);
            Assert.True(entry.FullTask!.IsCompletedSuccessfully); Assert.True(entry.ProducerTask!.IsCompletedSuccessfully);
            Assert.True(entry.BodyTask!.IsCompletedSuccessfully); Assert.True(entry.DisconnectTask!.IsCompletedSuccessfully);
            // A later ordinary intent is admissible after genuine settlement, not a replay of the old command.
            session.PreserveDraftsAsync = null;
            await session.ConnectCommand.ExecuteAsync(null); Assert.True(session.LastConnectionMode!.Complete);
            await session.DisconnectCommand.ExecuteAsync(null);
            Assert.NotSame(entry, session.LastDisconnectEntry); Assert.True(session.LastConnectionMode!.Complete);
            Assert.Equal(1, setup.Transports[0].Disposals); Assert.Equal(1, setup.Transports[1].Disposals);
        }
        finally { release.TrySetResult(); await original; }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OriginalPreservationCanAwaitANonentryDisconnectWithoutAwaitingItself(bool afterYield)
    {
        var setup = await ModeSessionAsync(); using var session = setup.Session;
        var cleanupEscape = ModeSignal(); Task? nested = null; var calls = 0;
        CloudSessionViewModel.ConnectionModeOperation? captured = null;
        session.PreserveDraftsAsync = async _ =>
        {
            if (++calls != 1) return;
            captured = session.LastConnectionMode;
            if (afterYield) await Task.Yield();
            nested = session.DisconnectCommand.ExecuteAsync(null);
            // This signal only breaks a defective self-await during fixture cleanup; it cannot satisfy the assertions.
            await Task.WhenAny(nested, cleanupEscape.Task);
            if (!cleanupEscape.Task.IsCompleted) await nested;
        };
        var modes = session.ConnectionModes.Count; Task? original = null;
        try
        {
            original = session.DisconnectCommand.ExecuteAsync(null);
            await original.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.False(cleanupEscape.Task.IsCompleted); Assert.NotNull(nested);
            Assert.True(nested.IsCompletedSuccessfully); Assert.NotSame(original, nested);
            Assert.Equal(modes + 1, session.ConnectionModes.Count); Assert.Same(captured, session.LastConnectionMode);
            Assert.True(captured!.Complete); Assert.Equal(2, calls); Assert.Equal(1, setup.Transports[0].Disposals);
            Assert.False(session.LastDisconnectEntry!.Active);
        }
        finally
        {
            cleanupEscape.TrySetResult();
            if (original is not null) await original.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            if (nested is not null) await nested.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        }
    }

    [AvaloniaFact]
    public async Task CapturePublisherDuplicateRefusesBeforeTheOriginalFullTaskReturnIsReceived()
    {
        var setup = await ModeSessionAsync(); using var session = setup.Session;
        Task? nested = null; CloudSessionViewModel.DisconnectEntry? captured = null; var callback = false;
        var modes = session.ConnectionModes.Count;
        session.OriginalPresentationPublisher = original =>
        {
            if (!callback && session.LastDisconnectEntry is { Active: true, FullTaskReceived: false, Mode: not null } entry)
            {
                callback = true; captured = entry;
                Assert.Null(entry.CommandTask); Assert.Null(entry.FullTask); Assert.False(entry.SetupFinallyReached);
                var mode = session.LastConnectionMode; var message = session.Message;
                nested = session.DisconnectCommand.ExecuteAsync(null);
                Assert.True(nested.IsCompletedSuccessfully); Assert.Same(entry, session.LastDisconnectEntry);
                Assert.Same(mode, session.LastConnectionMode); Assert.Equal(message, session.Message);
                Assert.Equal(modes + 1, session.ConnectionModes.Count); Assert.True(entry.Active);
            }
            original();
        };
        try
        {
            var actual = session.DisconnectCommand.ExecuteAsync(null); await actual;
            Assert.True(callback); Assert.NotNull(nested); Assert.Same(captured, session.LastDisconnectEntry);
            Assert.Same(actual, captured!.CommandTask); Assert.True(captured.FullTaskReceived);
            Assert.True(captured.SetupFinallyReached); Assert.True(captured.FullFinallyReached); Assert.False(captured.Active);
            Assert.True(session.LastConnectionMode!.Complete); Assert.Equal(1, setup.Transports[0].Disposals);
        }
        finally { session.OriginalPresentationPublisher = null; }
    }

    [AvaloniaFact]
    public async Task PreexistingPublicBusyRefusesDisconnectWithoutCreatingAPrefixOrChangingFeedback()
    {
        var setup = await ModeSessionAsync(); using var session = setup.Session;
        var mode = session.LastConnectionMode; var modes = session.ConnectionModes.Count;
        var client = session.Client; session.Message = "Newer feedback"; var raw = session.ClientId;
        session.IsBusy = true;
        try
        {
            var refused = session.DisconnectCommand.ExecuteAsync(null); await refused;
            Assert.True(refused.IsCompletedSuccessfully); Assert.Null(session.LastDisconnectEntry);
            Assert.Same(mode, session.LastConnectionMode); Assert.Equal(modes, session.ConnectionModes.Count);
            Assert.Equal("Newer feedback", session.Message); Assert.Equal(raw, session.ClientId);
            Assert.Same(client, session.Client); Assert.Equal(0, setup.Transports[0].Disposals);
        }
        finally { session.IsBusy = false; }
    }

    [AvaloniaFact]
    public async Task AnotherActionsReservedBusyRefusesDisconnectBeforeItsIsBusyNotificationCommits()
    {
        var setup = await ModeSessionAsync(signedIn: false); using var session = setup.Session;
        var mode = session.LastConnectionMode; var modes = session.ConnectionModes.Count; Task? nested = null;
        var entered = false;
        PropertyChangingEventHandler changing = (_, args) =>
        {
            if (entered || args.PropertyName != nameof(session.IsBusy)) return;
            entered = true; Assert.False(session.IsBusy); // TryEnterBusy has already reserved its private owner.
            var message = session.Message;
            nested = session.DisconnectCommand.ExecuteAsync(null);
            Assert.True(nested.IsCompletedSuccessfully); Assert.Null(session.LastDisconnectEntry);
            Assert.Same(mode, session.LastConnectionMode); Assert.Equal(modes, session.ConnectionModes.Count);
            Assert.Equal(message, session.Message);
        };
        session.PropertyChanging += changing;
        try
        {
            await session.SignInCommand.ExecuteAsync(null);
            Assert.True(entered); Assert.NotNull(nested); Assert.True(session.IsSignedIn);
            Assert.Null(session.LastDisconnectEntry); Assert.Equal(0, setup.Transports[0].Disposals);
        }
        finally { session.PropertyChanging -= changing; }
    }

    [AvaloniaTheory]
    [InlineData("raw-ABA")]
    [InlineData("actor-ABA")]
    [InlineData("busy-ABA")]
    [InlineData("newer-raw")]
    public async Task DuplicateCannotRebindAnOriginalRetiredByRawActorOrBusyChanges(string change)
    {
        var setup = await ModeSessionAsync(); using var session = setup.Session;
        var entered = ModeSignal(); var release = ModeSignal();
        session.PreserveDraftsAsync = _ => { entered.TrySetResult(); return release.Task; };
        var client = session.Client; var profile = session.CurrentProfile; var raw = session.ClientId;
        var original = session.DisconnectCommand.ExecuteAsync(null);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var entry = session.LastDisconnectEntry!; var mode = session.LastConnectionMode!; var modes = session.ConnectionModes.Count;
            switch (change)
            {
                case "raw-ABA": session.ClientId = "Intermediate tuple"; session.ClientId = raw; break;
                case "actor-ABA": session.CurrentProfile = null; session.CurrentProfile = profile; break;
                case "busy-ABA": session.IsBusy = false; session.IsBusy = true; break;
                case "newer-raw": session.ClientId = "Newer editable tuple"; break;
            }
            session.Message = "Newer feedback";
            var refused = session.DisconnectCommand.ExecuteAsync(null); await refused;
            Assert.NotSame(original, refused); Assert.Same(entry, session.LastDisconnectEntry);
            Assert.Same(mode, session.LastConnectionMode); Assert.Equal(modes, session.ConnectionModes.Count);
            Assert.False(original.IsCompleted); Assert.Equal("Newer feedback", session.Message);
            release.TrySetResult(); await original;
            Assert.NotNull(mode.FirstFailure); Assert.False(mode.Complete); Assert.False(mode.SettingsMoveEntered);
            Assert.False(mode.Detached); Assert.Same(client, session.Client); Assert.Equal(0, setup.Transports[0].Disposals);
            Assert.Equal(change == "newer-raw" ? "Newer editable tuple" : raw, session.ClientId);
            Assert.Equal("Newer feedback", session.Message); Assert.False(entry.Active);
            if (change == "actor-ABA") Assert.Same(profile, session.CurrentProfile);
            if (change == "busy-ABA") Assert.True(session.IsBusy); // The old finally must not release the replacement Busy.
        }
        finally { release.TrySetResult(); await original; }
    }

    [AvaloniaTheory]
    [InlineData("capture")]
    [InlineData("preserve")]
    [InlineData("dispose")]
    public async Task OriginalFailureReleasesOnlyItsInteractiveGuardAndRetainsItsActualOutcome(string phase)
    {
        var setup = await ModeSessionAsync(); using var session = setup.Session;
        var failure = new InvalidOperationException("Original " + phase + " failure");
        if (phase == "capture") session.OriginalPresentationPublisher = _ => throw failure;
        if (phase == "preserve") session.PreserveDraftsAsync = _ => Task.FromException(failure);
        if (phase == "dispose") setup.Transports[0].DisposeFailure = failure;
        try
        {
            var actual = session.DisconnectCommand.ExecuteAsync(null); await actual;
            var entry = session.LastDisconnectEntry!; var mode = session.LastConnectionMode!;
            Assert.Same(failure, mode.FirstFailure); Assert.False(mode.Complete); Assert.False(entry.Active);
            Assert.Same(actual, entry.CommandTask); Assert.True(entry.FullTaskReceived);
            Assert.True(entry.SetupFinallyReached); Assert.True(entry.FullFinallyReached);
            if (phase == "capture")
            {
                Assert.Same(failure, entry.CaptureFailure); Assert.Null(entry.ProducerTask);
                Assert.Null(entry.BodyTask); Assert.Null(entry.DisconnectTask);
            }
            else
            {
                Assert.NotNull(entry.ProducerTask); Assert.NotNull(entry.BodyTask); Assert.NotNull(entry.DisconnectTask);
                if (phase == "preserve")
                    Assert.Same(failure, await Record.ExceptionAsync(() => mode.InitialPreservationTask!));
            }
            session.OriginalPresentationPublisher = null; session.PreserveDraftsAsync = null;
            await session.DisconnectCommand.ExecuteAsync(null);
            Assert.NotSame(entry, session.LastDisconnectEntry); Assert.Same(failure, mode.FirstFailure);
            if (phase == "dispose")
            {
                Assert.True(mode.Detached); Assert.True(mode.RequiresProcessExit); Assert.False(mode.DisposeReturned);
                Assert.NotNull(session.LastConnectionMode!.FirstFailure); Assert.False(session.LastConnectionMode.Complete);
                Assert.False(session.LastConnectionMode.DisposeEntered); Assert.Equal(1, setup.Transports[0].Disposals);
            }
            else
            { Assert.True(session.LastConnectionMode!.Complete); Assert.Equal(1, setup.Transports[0].Disposals); }
        }
        finally { session.OriginalPresentationPublisher = null; session.PreserveDraftsAsync = null; }
    }

    [AvaloniaFact]
    public async Task TerminalStopStillJoinsTheOriginalDisconnectAndItsActualFeatureFinally()
    {
        var setup = await ModeSessionAsync(); using var session = setup.Session; using var feature = new ModeFeature(session);
        var entered = ModeSignal(); var bodyRelease = ModeSignal(); var cleanupEntered = ModeSignal(); var cleanupRelease = ModeSignal();
        var actual = feature.Run(async _ =>
        {
            entered.TrySetResult();
            try { await bodyRelease.Task; } finally { cleanupEntered.TrySetResult(); await cleanupRelease.Task; }
        });
        Task? disconnect = null; Task? stop = null;
        try
        {
            await entered.Task; disconnect = session.DisconnectCommand.ExecuteAsync(null);
            var entry = session.LastDisconnectEntry!; var mode = session.LastConnectionMode!;
            stop = session.BeginStop(new PresentationCleanup());
            Assert.False(stop.IsCompleted); Assert.False(disconnect.IsCompleted); Assert.True(entry.Active);
            await session.DisconnectCommand.ExecuteAsync(null); Assert.Same(entry, session.LastDisconnectEntry);
            bodyRelease.TrySetResult(); await cleanupEntered.Task;
            Assert.False(actual.IsCompleted); Assert.False(stop.IsCompleted); Assert.Equal(0, setup.Transports[0].Disposals);
            cleanupRelease.TrySetResult(); await actual; await disconnect; await stop;
            Assert.False(entry.Active); Assert.True(entry.FullFinallyReached);
            Assert.True(mode.WorkJoined); Assert.NotNull(mode.FirstFailure); Assert.False(mode.Complete);
            Assert.False(mode.Detached); Assert.Equal(0, setup.Transports[0].Disposals);
            Assert.Contains(mode.Children, child => ReferenceEquals(child.Actual, actual) && child.Joined && child.Returned);
        }
        finally
        {
            bodyRelease.TrySetResult(); cleanupRelease.TrySetResult(); await actual;
            if (disconnect is not null) await disconnect;
            if (stop is not null) await stop;
        }
    }

    [AvaloniaFact]
    public async Task StopDuringCaptureWaitsForTheOriginalReservedFullReturnWithoutEnteringAnotherBody()
    {
        var setup = await ModeSessionAsync(); using var session = setup.Session;
        Task? stop = null; var callback = false; CloudSessionViewModel.DisconnectEntry? captured = null;
        session.OriginalPresentationPublisher = original =>
        {
            if (!callback && session.LastDisconnectEntry is { Active: true, FullTaskReceived: false, Mode: not null } entry)
            {
                callback = true; captured = entry;
                stop = session.BeginStop(new PresentationCleanup());
                Assert.False(stop.IsCompleted); Assert.Null(entry.FullTask); Assert.False(entry.SetupFinallyReached);
            }
            original();
        };
        try
        {
            var actual = session.DisconnectCommand.ExecuteAsync(null); await actual;
            Assert.True(callback); Assert.NotNull(stop); await stop;
            Assert.Same(actual, captured!.CommandTask); Assert.True(captured.FullTaskReceived);
            Assert.True(captured.RunRefused); Assert.True(captured.Mode!.AdmissionRefused);
            Assert.Null(captured.ProducerTask); Assert.Null(captured.BodyTask); Assert.Null(captured.DisconnectTask);
            Assert.True(captured.SetupFinallyReached); Assert.True(captured.FullFinallyReached); Assert.False(captured.Active);
            Assert.False(captured.Mode.Complete); Assert.False(captured.Mode.Detached);
            Assert.Equal(0, setup.Transports[0].Disposals);
        }
        finally { session.OriginalPresentationPublisher = null; if (stop is not null) await stop; }
    }
}
