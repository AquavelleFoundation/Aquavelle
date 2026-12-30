// SPDX-License-Identifier: MPL-2.0
using Framework = Innvt.Framework.Core.Capabilities;

namespace Aquavelle.Assistant.Core;

/// <summary>Aquavelle metadata facade; canonical Core owns identifier and display bounds.</summary>
public sealed record CapabilityDescriptor
{
    public CapabilityDescriptor(string id, string label, string description, string? destination = null) =>
        Runtime = new Framework.CapabilityDescriptor(id, label, description, destination);

    internal Framework.CapabilityDescriptor Runtime { get; }
    public string Id => Runtime.Id;
    public string Label => Runtime.Label;
    public string Description => Runtime.Description;
    public string? Destination => Runtime.Destination;
}
