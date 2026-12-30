// SPDX-License-Identifier: MPL-2.0
namespace Aquavelle.Assistant.Core.Tests;

internal sealed class RecordingHandler : ICapabilityHandler
{
    private readonly Func<CancellationToken, Task<CapabilityResult>> _execute;

    public RecordingHandler(CapabilityDescriptor descriptor,
        Func<CancellationToken, Task<CapabilityResult>>? execute = null)
    {
        Descriptor = descriptor;
        _execute = execute ?? (_ => Task.FromResult(CapabilityResult.Succeeded("Completed.")));
    }

    public CapabilityDescriptor Descriptor { get; set; }
    public CapabilityAvailability Availability { get; set; } = CapabilityAvailability.Ready;
    public int AvailabilityChecks { get; private set; }
    public int Executions { get; private set; }

    public CapabilityAvailability GetAvailability()
    {
        AvailabilityChecks++;
        return Availability;
    }

    public Task<CapabilityResult> ExecuteAsync(CancellationToken ct = default)
    {
        Executions++;
        return _execute(ct);
    }
}

internal static class TestSignals
{
    public static TaskCompletionSource Create() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    // A timeout bounds a broken test; all ordering comes from explicit signals, never elapsed time.
    public static Task AwaitAsync(Task task) => task.WaitAsync(TimeSpan.FromSeconds(10));
    public static Task<T> AwaitAsync<T>(Task<T> task) => task.WaitAsync(TimeSpan.FromSeconds(10));
}
