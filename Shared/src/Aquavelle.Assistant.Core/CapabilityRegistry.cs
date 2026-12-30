// SPDX-License-Identifier: MPL-2.0
using Framework = Innvt.Framework.Core.Capabilities;

namespace Aquavelle.Assistant.Core;

/// <summary>Captures compatibility metadata; the Framework owns registration and search.</summary>
public sealed class CapabilityRegistry
{
    private readonly IReadOnlyDictionary<string, CapabilityDescriptor> _descriptors;

    public CapabilityRegistry(IEnumerable<ICapabilityHandler> handlers) : this(handlers, null) { }

    /// <summary>The resolver is a bounded local lookup for synthetic outcomes, never actual host text.</summary>
    public CapabilityRegistry(IEnumerable<ICapabilityHandler> handlers,
        Func<Framework.CapabilityMessageKind, string>? messageResolver)
    {
        ArgumentNullException.ThrowIfNull(handlers);
        var adapters = handlers.Select(handler => handler is null ? null! : new HandlerAdapter(handler)).ToArray();
        Runtime = new Framework.CapabilityRegistry(adapters, messageResolver ?? LegacyMessage);
        _descriptors = adapters.ToDictionary(adapter => adapter.Descriptor.Id,
            adapter => adapter.CapturedDescriptor, StringComparer.Ordinal);
        Capabilities = Array.AsReadOnly(Runtime.Capabilities.Select(Map).ToArray());
    }

    internal Framework.CapabilityRegistry Runtime { get; }
    public IReadOnlyList<CapabilityDescriptor> Capabilities { get; }
    public IReadOnlyList<CapabilityDescriptor> Search(string? query) =>
        Array.AsReadOnly(Runtime.Search(query).Select(Map).ToArray());
    public Framework.CapabilitySearchStatus TrySearch(string? query, out IReadOnlyList<CapabilityDescriptor> matches)
    {
        var status = Runtime.TrySearch(query, out var registered);
        matches = Array.AsReadOnly(registered.Select(Map).ToArray());
        return status;
    }
    public CapabilityAvailability GetAvailability(string capabilityId) =>
        CapabilityAvailability.FromFramework(Runtime.GetAvailability(capabilityId));

    private CapabilityDescriptor Map(Framework.CapabilityDescriptor descriptor) => _descriptors[descriptor.Id];

    private static string LegacyMessage(Framework.CapabilityMessageKind kind) => kind switch
    {
        Framework.CapabilityMessageKind.Unregistered => "This action is not registered in this Aquavelle workspace.",
        Framework.CapabilityMessageKind.ClosedSession => "This Aquavelle assistant session is closed.",
        Framework.CapabilityMessageKind.Busy => "Aquavelle is already working on an action. Cancel it or wait for it to finish.",
        Framework.CapabilityMessageKind.DestinationMismatch => "This action did not acknowledge its registered destination.",
        Framework.CapabilityMessageKind.Cancelled => "The action was cancelled.",
        Framework.CapabilityMessageKind.HandlerFailed => "Aquavelle could not complete this action. Try again.",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    private sealed class HandlerAdapter(ICapabilityHandler handler) : Framework.ICapabilityHandler
    {
        public CapabilityDescriptor CapturedDescriptor { get; } = handler.Descriptor;
        public Framework.CapabilityDescriptor Descriptor => CapturedDescriptor?.Runtime!;
        public Framework.CapabilityAvailability GetAvailability() => handler.GetAvailability()?.Runtime!;
        public async Task<Framework.CapabilityResult> ExecuteAsync(CancellationToken ct = default) =>
            (await handler.ExecuteAsync(ct).ConfigureAwait(false))?.Runtime!;
    }
}
