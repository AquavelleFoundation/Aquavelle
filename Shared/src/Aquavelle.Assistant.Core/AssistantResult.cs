// SPDX-License-Identifier: MPL-2.0
namespace Aquavelle.Assistant.Core;

public sealed record AssistantResult
{
    internal AssistantResult(string capabilityId, AssistantResultStatus status, string message, string? destination = null)
    {
        CapabilityId = capabilityId;
        Status = status;
        Message = message;
        Destination = destination;
    }

    public string CapabilityId { get; }
    public AssistantResultStatus Status { get; }
    public string Message { get; }
    public string? Destination { get; }
}
