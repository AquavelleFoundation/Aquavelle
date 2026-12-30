// SPDX-License-Identifier: MPL-2.0
using Framework = Innvt.Framework.Core.Capabilities;

namespace Aquavelle.Assistant.Core;

/// <summary>Adapts host arguments and outcomes to the canonical delegate handler.</summary>
public sealed class DelegateCapabilityHandler : ICapabilityHandler
{
    private readonly Framework.DelegateCapabilityHandler _handler;

    public DelegateCapabilityHandler(CapabilityDescriptor descriptor,
        Func<CapabilityAvailability> getAvailability,
        Func<CancellationToken, Task<CapabilityResult>> executeAsync)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(getAvailability);
        ArgumentNullException.ThrowIfNull(executeAsync);
        Descriptor = descriptor;
        _handler = new Framework.DelegateCapabilityHandler(descriptor.Runtime,
            () => getAvailability()?.Runtime!,
            async ct => (await executeAsync(ct).ConfigureAwait(false))?.Runtime!);
    }

    public CapabilityDescriptor Descriptor { get; }
    public CapabilityAvailability GetAvailability() =>
        CapabilityAvailability.FromFramework(_handler.GetAvailability());
    public async Task<CapabilityResult> ExecuteAsync(CancellationToken ct = default) =>
        CapabilityResult.FromFramework(await _handler.ExecuteAsync(ct).ConfigureAwait(false));
}
