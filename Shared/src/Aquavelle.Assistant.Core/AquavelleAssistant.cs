// SPDX-License-Identifier: MPL-2.0
using System.Runtime.CompilerServices;
using Framework = Innvt.Framework.Core.Capabilities;

namespace Aquavelle.Assistant.Core;

/// <summary>Compatibility adapter over the single shared local capability session.</summary>
public sealed class AquavelleAssistant : IDisposable
{
    private readonly Framework.CapabilitySession _session;
    private readonly CapabilityRegistry _registry;
    private readonly ConditionalWeakTable<Framework.AssistantResult, AssistantResult> _results = new();
    private readonly ConditionalWeakTable<Framework.AssistantSnapshot, AssistantSnapshot> _snapshots = new();

    public AquavelleAssistant(CapabilityRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        _registry = registry;
        _session = new Framework.CapabilitySession(registry.Runtime);
        _session.SnapshotChanged += OnSnapshotChanged;
    }

    /// <summary>The host UI owns dispatch and discards stale or disposed observations.</summary>
    public event EventHandler<AssistantSnapshotChangedEventArgs>? SnapshotChanged;

    public AssistantSnapshot Snapshot => Map(_session.Snapshot);
    public IReadOnlyList<CapabilityDescriptor> Capabilities => _registry.Capabilities;
    public IReadOnlyList<CapabilityDescriptor> Search(string? query) => _registry.Search(query);
    public Framework.CapabilitySearchStatus TrySearch(string? query, out IReadOnlyList<CapabilityDescriptor> matches) =>
        _registry.TrySearch(query, out matches);
    public CapabilityAvailability GetAvailability(string capabilityId) =>
        CapabilityAvailability.FromFramework(_session.GetAvailability(capabilityId));

    public async Task<AssistantResult> ExecuteAsync(string capabilityId, CancellationToken ct = default) =>
        Map(await _session.ExecuteAsync(capabilityId, ct).ConfigureAwait(false));

    public void Cancel() => _session.Cancel();

    public void Dispose()
    {
        SnapshotChanged = null;
        _session.SnapshotChanged -= OnSnapshotChanged;
        _session.Dispose();
    }

    private void OnSnapshotChanged(object? sender, Framework.AssistantSnapshotChangedEventArgs args) =>
        SnapshotChanged?.Invoke(this, new AssistantSnapshotChangedEventArgs(Map(args.Snapshot)));

    // Metadata identity is preserved without retaining a second current snapshot or execution state.
    private AssistantResult Map(Framework.AssistantResult result) => _results.GetValue(result, value =>
        new(value.CapabilityId, FrameworkValues.Map(value.Status), value.Message, value.Destination));

    private AssistantSnapshot Map(Framework.AssistantSnapshot snapshot) => _snapshots.GetValue(snapshot, value =>
        new(value.Revision, FrameworkValues.Map(value.State), value.ActiveCapabilityId,
            value.LastResult is { } result ? Map(result) : null));
}
