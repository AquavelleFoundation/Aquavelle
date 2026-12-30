// SPDX-License-Identifier: MPL-2.0
using System.Collections.Immutable;
using Aquavelle.Platform.Contracts;
using Innvt.Framework.AI.Abstractions;

namespace Aquavelle.Platform.Client;

/// <summary>
/// Pure projection of Server-reported configuration into shared observed metadata.
/// It performs no discovery, model work or authorization. A configured modality is
/// not proof of model execution; Server wire guards and domain policies remain authoritative.
/// </summary>
public static class ProviderCapabilityMetadataAdapter
{
    public static ImmutableArray<ProviderCapability> Project(ProviderCapabilities provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        var location = provider.Hosting switch
        {
            "hosted" => ProviderExecutionLocation.RemoteProvider,
            "private" => ProviderExecutionLocation.PrivateServer,
            _ => ProviderExecutionLocation.Unknown
        };
        var configured = provider.Available ? ProviderCapabilityState.NotVerified : ProviderCapabilityState.Unavailable;
        var model = ModelProvenance(provider.ModelId, provider.ModelRevision, provider.ServingConfigurationSha256);
        return [
            new(provider.Id + ":text", configured, location, model),
            new(provider.Id + ":images", provider.SupportsImages ? configured : ProviderCapabilityState.Unsupported, location, model),
            // This describes model tool proposals, never authority to execute a platform/equipment action.
            new(provider.Id + ":tools", provider.SupportsTools ? configured : ProviderCapabilityState.Unsupported, location, model)
        ];
    }

    /// <summary>Missing claims stay unknown; nonblank values remain verbatim, unverified observations.</summary>
    public static ProviderModelProvenance ModelProvenance(string? modelId, string? modelRevision,
        string? servingConfigurationSha256) => new(Known(modelId), Known(modelRevision), Known(servingConfigurationSha256));

    private static string? Known(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
