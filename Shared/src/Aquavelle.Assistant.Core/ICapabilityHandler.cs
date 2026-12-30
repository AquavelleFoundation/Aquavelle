// SPDX-License-Identifier: MPL-2.0
namespace Aquavelle.Assistant.Core;

public interface ICapabilityHandler
{
    CapabilityDescriptor Descriptor { get; }
    /// <summary>Read current availability quickly from host state, without starting work.</summary>
    CapabilityAvailability GetAvailability();

    /// <summary>
    /// Complete the actual host action before reporting success. Navigation must be
    /// acknowledged by the host navigator; a requested destination alone is not success.
    /// Check cancellation before effects and report completed effects truthfully if a
    /// cancellation request arrives afterward. The host owns UI dispatch and diagnostics.
    /// </summary>
    Task<CapabilityResult> ExecuteAsync(CancellationToken ct = default);
}
