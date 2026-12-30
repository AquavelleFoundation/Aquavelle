// SPDX-License-Identifier: MPL-2.0
namespace Aquavelle.Assistant.Core;

public sealed record AssistantSnapshot
{
    internal AssistantSnapshot(long revision, AssistantState state, string? activeCapabilityId, AssistantResult? lastResult)
    {
        Revision = revision;
        State = state;
        ActiveCapabilityId = activeCapabilityId;
        LastResult = lastResult;
    }

    /// <summary>Monotonic session version for adapters that dispatch notifications asynchronously.</summary>
    public long Revision { get; }
    public AssistantState State { get; }
    public string? ActiveCapabilityId { get; }
    public AssistantResult? LastResult { get; }
    public bool IsRunning => State is AssistantState.Working or AssistantState.Navigating;
}
