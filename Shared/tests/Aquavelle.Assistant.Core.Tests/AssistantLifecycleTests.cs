// SPDX-License-Identifier: MPL-2.0
namespace Aquavelle.Assistant.Core.Tests;

public sealed class AssistantLifecycleTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CallerAndSessionCancellationWaitForTheCooperativeHandler(bool cancelCaller)
    {
        var entered = TestSignals.Create();
        var finish = TestSignals.Create();
        var handler = new RecordingHandler(new("refresh", "Refresh", "Refresh local workspace paths."), async ct =>
        {
            entered.SetResult();
            await finish.Task.WaitAsync(ct);
            return CapabilityResult.Succeeded("Paths refreshed.");
        });
        using var caller = new CancellationTokenSource();
        using var assistant = new AquavelleAssistant(new([handler]));
        var execution = assistant.ExecuteAsync("refresh", caller.Token);

        await TestSignals.AwaitAsync(entered.Task);
        if (cancelCaller) caller.Cancel();
        else assistant.Cancel();

        var result = await TestSignals.AwaitAsync(execution);
        Assert.Equal(AssistantResultStatus.Cancelled, result.Status);
        Assert.Equal(AssistantState.Cancelled, assistant.Snapshot.State);
        Assert.False(assistant.Snapshot.IsRunning);
        Assert.Equal(1, handler.Executions);
    }

    [Fact]
    public async Task AlreadyCancelledRequestDoesNotStartAvailabilityOrWork()
    {
        var handler = new RecordingHandler(new("status", "Local status", "Read saved local status."));
        using var caller = new CancellationTokenSource();
        caller.Cancel();
        using var assistant = new AquavelleAssistant(new([handler]));

        var result = await assistant.ExecuteAsync("status", caller.Token);

        Assert.Equal(AssistantResultStatus.Cancelled, result.Status);
        Assert.Equal(0, handler.AvailabilityChecks);
        Assert.Equal(0, handler.Executions);
    }

    [Fact]
    public async Task LateCancellationDoesNotInventRollbackOfACompletedEffect()
    {
        var committed = TestSignals.Create();
        var report = TestSignals.Create();
        var clipboardContainsPath = false;
        var handler = new RecordingHandler(new("copy", "Copy path", "Copy the selected local path."), async ct =>
        {
            ct.ThrowIfCancellationRequested();
            clipboardContainsPath = true;
            committed.SetResult();
            await report.Task;
            return CapabilityResult.Succeeded("The selected path was copied.");
        });
        using var caller = new CancellationTokenSource();
        using var assistant = new AquavelleAssistant(new([handler]));
        var execution = assistant.ExecuteAsync("copy", caller.Token);
        try
        {
            await TestSignals.AwaitAsync(committed.Task);
            caller.Cancel();
            Assert.True(assistant.Snapshot.IsRunning);
            report.SetResult();

            Assert.Equal(AssistantResultStatus.Succeeded, (await TestSignals.AwaitAsync(execution)).Status);
            Assert.True(clipboardContainsPath);
            Assert.Equal(AssistantState.Succeeded, assistant.Snapshot.State);
        }
        finally { report.TrySetResult(); }
    }

    [Fact]
    public async Task SnapshotsRemainImmutableAndRevisionsIdentifyNewerResults()
    {
        var entered = TestSignals.Create();
        var finish = TestSignals.Create();
        var firstHandler = new RecordingHandler(new("status", "Local status", "Read saved local status."));
        var secondHandler = new RecordingHandler(new("refresh", "Refresh", "Refresh local workspace paths."), async ct =>
        {
            entered.SetResult();
            await finish.Task.WaitAsync(ct);
            return CapabilityResult.Succeeded("Paths refreshed.");
        });
        using var assistant = new AquavelleAssistant(new([firstHandler, secondHandler]));
        var notifications = new List<AssistantSnapshot>();
        assistant.SnapshotChanged += (_, args) => notifications.Add(args.Snapshot);
        var idle = assistant.Snapshot;
        var firstResult = await assistant.ExecuteAsync("status");
        var previous = assistant.Snapshot;
        var execution = assistant.ExecuteAsync("refresh");
        try
        {
            await TestSignals.AwaitAsync(entered.Task);
            var working = assistant.Snapshot;
            Assert.Same(firstResult, working.LastResult);
            Assert.Equal(AssistantState.Working, working.State);
            Assert.True(working.Revision > previous.Revision);
            finish.SetResult();
            var secondResult = await TestSignals.AwaitAsync(execution);

            Assert.Equal(AssistantState.Idle, idle.State);
            Assert.Equal(AssistantState.Succeeded, previous.State);
            Assert.Same(firstResult, previous.LastResult);
            Assert.Equal(AssistantState.Working, working.State);
            Assert.Same(secondResult, assistant.Snapshot.LastResult);
            Assert.True(assistant.Snapshot.Revision > working.Revision);
            Assert.Equal(notifications.Select(snapshot => snapshot.Revision).Order(),
                notifications.Select(snapshot => snapshot.Revision));
        }
        finally { finish.TrySetResult(); }
    }

    [Fact]
    public async Task DisposeCancelsCooperativeWorkAndDoesNotResurrectTheSession()
    {
        var entered = TestSignals.Create();
        var finish = TestSignals.Create();
        var handler = new RecordingHandler(new("refresh", "Refresh", "Refresh local workspace paths."), async ct =>
        {
            entered.SetResult();
            await finish.Task.WaitAsync(ct);
            return CapabilityResult.Succeeded("Paths refreshed.");
        });
        using var assistant = new AquavelleAssistant(new([handler]));
        var execution = assistant.ExecuteAsync("refresh");
        await TestSignals.AwaitAsync(entered.Task);

        assistant.Dispose();
        var disposed = assistant.Snapshot;
        var result = await TestSignals.AwaitAsync(execution);
        assistant.Dispose();

        Assert.Equal(AssistantResultStatus.Cancelled, result.Status);
        Assert.Equal(AssistantState.Disposed, disposed.State);
        Assert.Same(disposed, assistant.Snapshot);
        Assert.False(assistant.GetAvailability("refresh").IsAvailable);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => assistant.ExecuteAsync("refresh"));
    }

    [Fact]
    public async Task UncooperativeLateSuccessCannotReopenADisposedSessionOrNotifySubscribers()
    {
        var entered = TestSignals.Create();
        var finish = TestSignals.Create();
        var handler = new RecordingHandler(new("copy", "Copy path", "Copy the selected local path."), async _ =>
        {
            entered.SetResult();
            await finish.Task;
            return CapabilityResult.Succeeded("The host completed the copy.");
        });
        using var assistant = new AquavelleAssistant(new([handler]));
        var notifications = 0;
        assistant.SnapshotChanged += (_, _) => notifications++;
        var execution = assistant.ExecuteAsync("copy");
        try
        {
            await TestSignals.AwaitAsync(entered.Task);
            assistant.Dispose();
            var disposed = assistant.Snapshot;
            var beforeCompletion = notifications;
            finish.SetResult();

            Assert.Equal(AssistantResultStatus.Succeeded, (await TestSignals.AwaitAsync(execution)).Status);
            Assert.Same(disposed, assistant.Snapshot);
            Assert.Equal(AssistantState.Disposed, assistant.Snapshot.State);
            Assert.Equal(beforeCompletion, notifications);
        }
        finally { finish.TrySetResult(); }
    }
}
