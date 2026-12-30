// SPDX-License-Identifier: MPL-2.0
using Framework = Innvt.Framework.Core.Capabilities;

namespace Aquavelle.Assistant.Core;

public sealed record CapabilityAvailability
{
    private CapabilityAvailability(Framework.CapabilityAvailability runtime) => Runtime = runtime;

    internal Framework.CapabilityAvailability Runtime { get; }
    public bool IsAvailable => Runtime.IsAvailable;
    public string? Reason => Runtime.Reason;
    public static CapabilityAvailability Ready { get; } = new(Framework.CapabilityAvailability.Ready);
    public static CapabilityAvailability Unavailable(string reason) =>
        new(Framework.CapabilityAvailability.Unavailable(reason));

    internal static CapabilityAvailability FromFramework(Framework.CapabilityAvailability value) =>
        value is null ? null! : ReferenceEquals(value, Framework.CapabilityAvailability.Ready) ? Ready : new(value);
}
