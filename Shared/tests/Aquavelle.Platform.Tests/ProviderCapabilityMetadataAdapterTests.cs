// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Platform.Client;
using Aquavelle.Platform.Contracts;
using Innvt.Framework.AI.Abstractions;
using Xunit;

namespace Aquavelle.Platform.Tests;

public sealed class ProviderCapabilityMetadataAdapterTests
{
    [Fact]
    public void OperatorConfiguredModalitiesNeverClaimObservedExecutionOrToolAuthority()
    {
        var wire = new ProviderCapabilities
        {
            Id = "reference", Hosting = "private", Available = true, SupportsImages = true, SupportsTools = true,
            ModelId = "Qwen3-VL-8B-Instruct", ModelRevision = "observed-revision", ServingConfigurationSha256 = "observed-configuration",
            PrivacyStatus = "operator-declared", UnavailableReason = "private diagnostic excluded from shared metadata"
        };

        var metadata = ProviderCapabilityMetadataAdapter.Project(wire);

        Assert.Equal(new[] { "reference:text", "reference:images", "reference:tools" }, metadata.Select(item => item.Id));
        Assert.All(metadata, item =>
        {
            Assert.Equal(ProviderCapabilityState.NotVerified, item.State);
            Assert.Equal(ProviderExecutionLocation.PrivateServer, item.ExecutionLocation);
            Assert.Equal(new ProviderModelProvenance(wire.ModelId, wire.ModelRevision, wire.ServingConfigurationSha256), item.Model);
        });
        Assert.True(wire.Available); // Projection never changes the separate Server wire execution prerequisite.
    }

    [Fact]
    public void UnavailableProvidersAndUnsupportedModalitiesRemainDistinct()
    {
        var wire = new ProviderCapabilities { Id = "hosted", Hosting = "hosted", Available = false, SupportsImages = true, SupportsTools = false };

        var metadata = ProviderCapabilityMetadataAdapter.Project(wire);

        Assert.Equal(ProviderCapabilityState.Unavailable, metadata[0].State);
        Assert.Equal(ProviderCapabilityState.Unavailable, metadata[1].State);
        Assert.Equal(ProviderCapabilityState.Unsupported, metadata[2].State);
        Assert.All(metadata, item => Assert.Equal(ProviderExecutionLocation.RemoteProvider, item.ExecutionLocation));
        Assert.Equal(ProviderCapabilityState.Unsupported, ProviderCapabilityMetadataAdapter.Project(wire with { Available = true, SupportsImages = false })[1].State);
    }

    [Fact]
    public void MissingProvenanceAndUnknownHostingNeverBecomeDefaultProviderClaims()
    {
        var wire = new ProviderCapabilities { Id = "future", Hosting = "future-runtime", Available = true, ModelId = " ", ModelRevision = null!, ServingConfigurationSha256 = "" };

        var metadata = ProviderCapabilityMetadataAdapter.Project(wire);

        Assert.All(metadata, item =>
        {
            Assert.Equal(ProviderExecutionLocation.Unknown, item.ExecutionLocation);
            Assert.Equal(new ProviderModelProvenance(null, null, null), item.Model);
            Assert.NotEqual(ProviderCapabilityState.Available, item.State);
        });
        Assert.Equal("  observed model  ", ProviderCapabilityMetadataAdapter.ModelProvenance("  observed model  ", null, "").ModelId);
    }
}
