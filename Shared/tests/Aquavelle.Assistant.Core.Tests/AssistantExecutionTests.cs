// SPDX-License-Identifier: MPL-2.0
namespace Aquavelle.Assistant.Core.Tests;

public sealed class AssistantExecutionTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("../private")]
    public async Task MalformedRequestsCannotChangeStateOrReachHostCallbacks(string? id)
    {
        var handler = new RecordingHandler(new("status", "Local status", "Read saved local status."));
        using var assistant = new AquavelleAssistant(new([handler]));
        var idle = assistant.Snapshot;

        await Assert.ThrowsAnyAsync<ArgumentException>(() => assistant.ExecuteAsync(id!));

        Assert.Same(idle, assistant.Snapshot);
        Assert.Equal(0, handler.AvailabilityChecks);
        Assert.Equal(0, handler.Executions);
    }

    [Fact]
    public async Task UnknownActionCannotInvokeAnotherRegisteredHandler()
    {
        var handler = new RecordingHandler(new("status", "Local status", "Read saved local status."));
        using var assistant = new AquavelleAssistant(new([handler]));

        var result = await assistant.ExecuteAsync("unknown");

        Assert.Equal(AssistantResultStatus.Unavailable, result.Status);
        Assert.Equal("unknown", result.CapabilityId);
        Assert.Equal(AssistantState.Unavailable, assistant.Snapshot.State);
        Assert.Equal(0, handler.Executions);
        Assert.Equal(0, handler.AvailabilityChecks);
    }

    [Fact]
    public async Task UnavailableActionReportsItsCurrentReasonWithoutExecution()
    {
        var handler = new RecordingHandler(new("status", "Local status", "Read saved local status."));
        using var assistant = new AquavelleAssistant(new([handler]));
        handler.Availability = CapabilityAvailability.Unavailable("Local storage is not ready.");

        var result = await assistant.ExecuteAsync("status");

        Assert.Equal(AssistantResultStatus.Unavailable, result.Status);
        Assert.Equal("Local storage is not ready.", result.Message);
        Assert.Equal(AssistantState.Unavailable, assistant.Snapshot.State);
        Assert.Equal(0, handler.Executions);
    }

    [Theory]
    [InlineData(AssistantResultStatus.Succeeded, AssistantState.Succeeded)]
    [InlineData(AssistantResultStatus.Failed, AssistantState.Failed)]
    [InlineData(AssistantResultStatus.Cancelled, AssistantState.Cancelled)]
    [InlineData(AssistantResultStatus.Unavailable, AssistantState.Unavailable)]
    public async Task ActualHandlerOutcomeIsPreserved(AssistantResultStatus status, AssistantState state)
    {
        var outcome = status switch
        {
            AssistantResultStatus.Succeeded => CapabilityResult.Succeeded("Saved local status was read."),
            AssistantResultStatus.Failed => CapabilityResult.Failed("The saved status could not be read."),
            AssistantResultStatus.Cancelled => CapabilityResult.Cancelled("The host cancelled this read."),
            _ => CapabilityResult.Unavailable("The host found storage unavailable."),
        };
        var handler = new RecordingHandler(new("status", "Local status", "Read saved local status."),
            _ => Task.FromResult(outcome));
        using var assistant = new AquavelleAssistant(new([handler]));

        var result = await assistant.ExecuteAsync("status");

        Assert.Equal(status, result.Status);
        Assert.Equal(outcome.Message, result.Message);
        Assert.Null(result.Destination);
        Assert.Equal(state, assistant.Snapshot.State);
        Assert.Same(result, assistant.Snapshot.LastResult);
        Assert.Equal(1, handler.Executions);
    }

    [Fact]
    public async Task NavigationWaitsForTheHostAcknowledgment()
    {
        var entered = TestSignals.Create();
        var acknowledged = TestSignals.Create();
        string currentModule = "home";
        var handler = new RecordingHandler(new("open.profile", "Profile", "Open the profile.", "profile"), async ct =>
        {
            entered.SetResult();
            await acknowledged.Task.WaitAsync(ct);
            currentModule = "profile";
            return CapabilityResult.Succeeded("Profile opened.", currentModule);
        });
        using var assistant = new AquavelleAssistant(new([handler]));
        var execution = assistant.ExecuteAsync("open.profile");
        try
        {
            await TestSignals.AwaitAsync(entered.Task);
            Assert.False(execution.IsCompleted);
            Assert.Equal("home", currentModule);
            Assert.Equal(AssistantState.Navigating, assistant.Snapshot.State);
            Assert.Equal("open.profile", assistant.Snapshot.ActiveCapabilityId);
            acknowledged.SetResult();

            var result = await TestSignals.AwaitAsync(execution);
            Assert.Equal(AssistantResultStatus.Succeeded, result.Status);
            Assert.Equal("profile", result.Destination);
            Assert.Equal("profile", currentModule);
        }
        finally { acknowledged.TrySetResult(); }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("appearance")]
    public async Task MissingOrWrongNavigationAcknowledgmentCannotClaimSuccess(string? destination)
    {
        var handler = new RecordingHandler(new("open.profile", "Profile", "Open the profile.", "profile"),
            _ => Task.FromResult(CapabilityResult.Succeeded("Requested navigation.", destination)));
        using var assistant = new AquavelleAssistant(new([handler]));

        var result = await assistant.ExecuteAsync("open.profile");

        Assert.Equal(AssistantResultStatus.Failed, result.Status);
        Assert.Null(result.Destination);
        Assert.Equal(AssistantState.Failed, assistant.Snapshot.State);
    }

    [Fact]
    public async Task NonNavigationActionCannotClaimAnUnregisteredDestination()
    {
        var handler = new RecordingHandler(new("status", "Local status", "Read saved local status."),
            _ => Task.FromResult(CapabilityResult.Succeeded("Read status.", "profile")));
        using var assistant = new AquavelleAssistant(new([handler]));

        Assert.Equal(AssistantResultStatus.Failed, (await assistant.ExecuteAsync("status")).Status);
    }

    [Fact]
    public async Task ConcurrentRequestIsBusyWithoutReplacingTheActiveOperation()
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
        var active = assistant.ExecuteAsync("refresh");
        try
        {
            await TestSignals.AwaitAsync(entered.Task);
            var snapshot = assistant.Snapshot;

            var rejected = await assistant.ExecuteAsync("refresh");

            Assert.Equal(AssistantResultStatus.Busy, rejected.Status);
            Assert.Same(snapshot, assistant.Snapshot);
            Assert.True(assistant.Snapshot.IsRunning);
            Assert.Equal(1, handler.Executions);
            finish.SetResult();
            Assert.Equal(AssistantResultStatus.Succeeded, (await TestSignals.AwaitAsync(active)).Status);
        }
        finally { finish.TrySetResult(); }
    }

    [Fact]
    public async Task UnexpectedFailureIsPrivateAndTheNextActionCanRecover()
    {
        var fail = true;
        var handler = new RecordingHandler(new("status", "Local status", "Read saved local status."), _ => fail
            ? Task.FromException<CapabilityResult>(new InvalidOperationException("private key or filesystem diagnostic"))
            : Task.FromResult(CapabilityResult.Succeeded("Saved local status was read.")));
        using var assistant = new AquavelleAssistant(new([handler]));

        var failed = await assistant.ExecuteAsync("status");
        Assert.Equal(AssistantResultStatus.Failed, failed.Status);
        Assert.DoesNotContain("private", failed.Message);
        Assert.False(assistant.Snapshot.IsRunning);
        fail = false;

        var recovered = await assistant.ExecuteAsync("status");
        Assert.Equal(AssistantResultStatus.Succeeded, recovered.Status);
        Assert.Equal(2, handler.Executions);
        Assert.Same(recovered, assistant.Snapshot.LastResult);
    }

    [Fact]
    public async Task SyntheticMessagesUseTheCurrentHostCatalogueWithoutChangingActualHostText()
    {
        var language = "en";
        var kinds = new List<Innvt.Framework.Core.Capabilities.CapabilityMessageKind>();
        var actualText = "நீர்த் தோட்டம் சேமிக்கப்பட்டது.";
        var handler = new RecordingHandler(new("status", "Local status", "Read saved local status."),
            _ => Task.FromResult(CapabilityResult.Succeeded(actualText)));
        var registry = new CapabilityRegistry([handler], kind =>
        {
            kinds.Add(kind);
            return Volatile.Read(ref language) + ":" + kind;
        });
        using var assistant = new AquavelleAssistant(registry);

        Assert.Equal("en:Unregistered", (await assistant.ExecuteAsync("unknown")).Message);
        Volatile.Write(ref language, "ta");
        Assert.Equal("ta:Unregistered", registry.GetAvailability("unknown").Reason);
        handler.Availability = CapabilityAvailability.Unavailable("உள்ளூர் கோப்பு திறக்கப்படவில்லை.");
        Assert.Equal(handler.Availability.Reason, (await assistant.ExecuteAsync("status")).Message);
        handler.Availability = CapabilityAvailability.Ready;
        var completed = await assistant.ExecuteAsync("status");
        Assert.Equal(actualText, completed.Message);
        Assert.Same(completed, assistant.Snapshot.LastResult);

        Volatile.Write(ref language, "ar");
        assistant.Dispose();
        Assert.Equal("ar:ClosedSession", assistant.GetAvailability("status").Reason);
        Assert.Equal(new[]
        {
            Innvt.Framework.Core.Capabilities.CapabilityMessageKind.Unregistered,
            Innvt.Framework.Core.Capabilities.CapabilityMessageKind.Unregistered,
            Innvt.Framework.Core.Capabilities.CapabilityMessageKind.ClosedSession
        }, kinds);
        Assert.Equal(1, handler.Executions);
    }

    [Fact]
    public async Task BusyMessageUsesTheNewLocaleWhileTheActualOperationKeepsItsOutcome()
    {
        var language = "en";
        var entered = TestSignals.Create();
        var finish = TestSignals.Create();
        var handler = new RecordingHandler(new("status", "Local status", "Read saved local status."), async ct =>
        {
            entered.SetResult();
            await finish.Task.WaitAsync(ct);
            return CapabilityResult.Succeeded("Saved by the real local handler.");
        });
        using var assistant = new AquavelleAssistant(new CapabilityRegistry([handler],
            kind => Volatile.Read(ref language) + ":" + kind));
        var execution = assistant.ExecuteAsync("status");
        try
        {
            await TestSignals.AwaitAsync(entered.Task);
            var working = assistant.Snapshot;
            Volatile.Write(ref language, "ta");
            var busy = await assistant.ExecuteAsync("status");
            Assert.Equal(AssistantResultStatus.Busy, busy.Status);
            Assert.Equal("ta:Busy", busy.Message);
            Assert.Same(working, assistant.Snapshot);
            finish.SetResult();
            var result = await TestSignals.AwaitAsync(execution);
            Assert.Equal("Saved by the real local handler.", result.Message);
            Assert.Same(result, assistant.Snapshot.LastResult);
            Assert.Equal(1, handler.Executions);
        }
        finally { finish.TrySetResult(); }
    }
}
