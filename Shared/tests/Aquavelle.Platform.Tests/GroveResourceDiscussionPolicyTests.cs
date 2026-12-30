// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Platform.Contracts;
using Xunit;

namespace Aquavelle.Platform.Tests;

public sealed class GroveResourceDiscussionPolicyTests
{
    [Fact]
    public void SupportedResourceContextKindsIncludeDocumentsAndMarketHavenEnquiries()
    {
        Assert.Equal(4, GroveResourceContextKinds.All.Count);
        foreach (var kind in new[] { "bloom-tutorial", "atlas-entry", "market-enquiry", "haven-enquiry" })
        {
            Assert.True(GroveResourceContextKinds.IsSupportedResourceKind(kind));
            Assert.True(GroveResourceContextKinds.IsValidReference(new(kind, Guid.NewGuid(), 3)));
        }

        Assert.False(GroveResourceContextKinds.IsSupportedResourceKind("unknown-kind"));
        Assert.False(GroveResourceContextKinds.IsValidReference(new("market-enquiry", Guid.Empty, 1)));
        Assert.False(GroveResourceContextKinds.IsValidReference(new("haven-enquiry", Guid.NewGuid(), 0)));
    }

    [Fact]
    public void DocumentContextCompatibilityPreservedAndAllSixUnavailableStatesStripCachedTitles()
    {
        var id = Guid.NewGuid();
        Assert.True(DiscussionContextKinds.IsSupported(new(DiscussionContextKinds.BloomTutorial, id, 1)));
        Assert.True(DiscussionContextKinds.IsSupported(new(DiscussionContextKinds.AtlasEntry, id, 2)));
        Assert.False(DiscussionContextKinds.IsSupported(new(GroveResourceContextKinds.MarketEnquiry, id, 1)));

        foreach (var state in new[] { "unavailable", "deleted", "revision-changed", "blocked", "revoked", "child-restricted" })
        {
            Assert.True(GroveResourceAvailabilityStates.IsUnavailableOrRestricted(state));
            var clean = new MessageDiscussionContextDto(new(GroveResourceContextKinds.MarketEnquiry, id, 4), state, null, null);
            var leakingTitle = new MessageDiscussionContextDto(new(GroveResourceContextKinds.MarketEnquiry, id, 4), state, "Cached secret title", null);
            var leakingLanguage = new MessageDiscussionContextDto(new(GroveResourceContextKinds.HavenEnquiry, id, 4), state, null, "en");
            Assert.True(GroveResourceAvailabilityStates.IsValidMessageContext(clean));
            Assert.False(GroveResourceAvailabilityStates.IsValidMessageContext(leakingTitle));
            Assert.False(GroveResourceAvailabilityStates.IsValidMessageContext(leakingLanguage));
        }
    }

    [Fact]
    public void AttachmentSharingPolicyPermitsOnlyReadyLocationStrippedProjectMediaWithinSevenDayUtcWindow()
    {
        var now = DateTimeOffset.Parse("2026-12-17T10:00:00Z");
        var valid = new GroveAttachmentShareCandidate(Guid.NewGuid(), "pond.webp", "image/webp", 4096, "ready", GroveAttachmentCategory.ProjectMedia, true);

        Assert.True(GroveAttachmentSharingPolicy.Evaluate(valid, now.AddDays(3), now).Allowed);

        Assert.Equal("identity-evidence-forbidden", GroveAttachmentSharingPolicy.Evaluate(valid with { Category = GroveAttachmentCategory.IdentityEvidence }, now.AddDays(1), now).RejectionCode);
        Assert.Equal("listing-proof-forbidden", GroveAttachmentSharingPolicy.Evaluate(valid with { Category = GroveAttachmentCategory.ListingProof }, now.AddDays(1), now).RejectionCode);
        Assert.Equal("private-draft-forbidden", GroveAttachmentSharingPolicy.Evaluate(valid with { Category = GroveAttachmentCategory.PrivateDraft }, now.AddDays(1), now).RejectionCode);
        Assert.Equal("media-not-ready", GroveAttachmentSharingPolicy.Evaluate(valid with { MediaStatus = "quarantined" }, now.AddDays(1), now).RejectionCode);
        Assert.Equal("sensitive-location-metadata-present", GroveAttachmentSharingPolicy.Evaluate(valid with { SensitiveLocationStripped = false }, now.AddDays(1), now).RejectionCode);
        Assert.Equal("unsupported-content-type", GroveAttachmentSharingPolicy.Evaluate(valid with { ContentType = "image/svg+xml" }, now.AddDays(1), now).RejectionCode);
        Assert.Equal("invalid-size", GroveAttachmentSharingPolicy.Evaluate(valid with { SizeBytes = 0 }, now.AddDays(1), now).RejectionCode);
        Assert.Equal("expiry-required-or-out-of-range", GroveAttachmentSharingPolicy.Evaluate(valid, now.AddDays(8), now).RejectionCode);
        Assert.Equal("expiry-required-or-out-of-range", GroveAttachmentSharingPolicy.Evaluate(valid, now.AddMinutes(-1), now).RejectionCode);
    }
}
