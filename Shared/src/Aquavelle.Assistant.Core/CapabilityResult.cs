// SPDX-License-Identifier: MPL-2.0
using Framework = Innvt.Framework.Core.Capabilities;

namespace Aquavelle.Assistant.Core;

/// <summary>Maps the actual host outcome without changing its wording or meaning.</summary>
public sealed record CapabilityResult
{
    private CapabilityResult(Framework.CapabilityResult runtime) => Runtime = runtime;

    internal Framework.CapabilityResult Runtime { get; }
    public AssistantResultStatus Status => FrameworkValues.Map(Runtime.Status);
    public string Message => Runtime.Message;
    public string? Destination => Runtime.Destination;

    public static CapabilityResult Succeeded(string message, string? destination = null) =>
        new(Framework.CapabilityResult.Succeeded(message, destination));
    public static CapabilityResult Failed(string message) => new(Framework.CapabilityResult.Failed(message));
    public static CapabilityResult Cancelled(string message) => new(Framework.CapabilityResult.Cancelled(message));
    public static CapabilityResult Unavailable(string message) => new(Framework.CapabilityResult.Unavailable(message));

    internal static CapabilityResult FromFramework(Framework.CapabilityResult value) => value is null ? null! : new(value);
}
