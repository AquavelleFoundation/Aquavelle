// SPDX-License-Identifier: MPL-2.0
namespace Aquavelle.Assistant.Core.Tests;

public sealed class CapabilityRegistryTests
{
    [Fact]
    public void DescriptorTrimsDisplayMetadataAndRetainsStableIdentity()
    {
        var descriptor = new CapabilityDescriptor("app.profile", "  Profile  ", "  Open the local profile.  ", "profile");

        Assert.Equal("app.profile", descriptor.Id);
        Assert.Equal("Profile", descriptor.Label);
        Assert.Equal("Open the local profile.", descriptor.Description);
        Assert.Equal("profile", descriptor.Destination);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("app/profile")]
    [InlineData("profile.")]
    [InlineData(".profile")]
    [InlineData("prøfile")]
    public void InvalidIdentifiersAreRejected(string? id) =>
        Assert.ThrowsAny<ArgumentException>(() => new CapabilityDescriptor(id!, "Profile", "Open profile."));

    [Fact]
    public void UnboundedOrEmptyMetadataAndInvalidTargetsAreRejected()
    {
        Assert.Throws<ArgumentException>(() => new CapabilityDescriptor(new string('a', 97), "Profile", "Open profile."));
        Assert.Throws<ArgumentException>(() => new CapabilityDescriptor("profile", " ", "Open profile."));
        Assert.Throws<ArgumentException>(() => new CapabilityDescriptor("profile", new string('a', 101), "Open profile."));
        Assert.Throws<ArgumentException>(() => new CapabilityDescriptor("profile", "Profile", new string('a', 513)));
        Assert.Throws<ArgumentException>(() => new CapabilityDescriptor("profile", "Profile", "Open profile.", "/profile"));
    }

    [Fact]
    public void NullAndDuplicateRegistrationFailBeforeAnyHandlerExecutes()
    {
        var first = new RecordingHandler(new("profile", "Profile", "Open profile."));
        var duplicate = new RecordingHandler(new("profile", "Other", "Different implementation."));
        var missingMetadata = new RecordingHandler(null!);

        Assert.Throws<ArgumentNullException>(() => new CapabilityRegistry(null!));
        Assert.Throws<ArgumentException>(() => new CapabilityRegistry([null!]));
        Assert.Throws<ArgumentException>(() => new CapabilityRegistry([missingMetadata]));
        Assert.Throws<ArgumentException>(() => new CapabilityRegistry([first, duplicate]));
        Assert.Equal(0, first.Executions);
        Assert.Equal(0, duplicate.Executions);
        Assert.Equal(0, first.AvailabilityChecks);
    }

    [Fact]
    public void RegisteredCollectionCannotBeRewrittenByItsCaller()
    {
        var handler = new RecordingHandler(new("profile", "Profile", "Open profile."));
        var registry = new CapabilityRegistry([handler]);
        var collection = Assert.IsAssignableFrom<IList<CapabilityDescriptor>>(registry.Capabilities);

        Assert.Throws<NotSupportedException>(() => collection.Clear());
        Assert.Single(registry.Capabilities);
    }

    [Fact]
    public void CapturedMetadataSurvivesHandlerMetadataReplacement()
    {
        var original = new CapabilityDescriptor("profile", "Profile", "Open profile.", "profile");
        var handler = new RecordingHandler(original);
        var registry = new CapabilityRegistry([handler]);
        handler.Descriptor = new("appearance", "Appearance", "Change display preferences.", "appearance");

        Assert.Same(original, Assert.Single(registry.Capabilities));
        Assert.Single(registry.Search("profile"));
        Assert.Empty(registry.Search("appearance"));
        Assert.False(registry.GetAvailability("appearance").IsAvailable);
        Assert.True(registry.GetAvailability("profile").IsAvailable);
    }

    [Fact]
    public void SearchUsesAllMetadataTermsWithoutCallingAvailabilityOrExecution()
    {
        var profile = new RecordingHandler(new("app.profile", "Your profile", "Open saved local details.", "profile"));
        var appearance = new RecordingHandler(new("app.appearance", "Appearance", "Choose colour and motion.", "appearance"));
        var registry = new CapabilityRegistry([profile, appearance]);

        Assert.Equal("app.profile", Assert.Single(registry.Search("SAVED PROFILE")).Id);
        Assert.Equal("app.appearance", Assert.Single(registry.Search("motion")).Id);
        Assert.Empty(registry.Search("saved motion"));
        Assert.Equal(2, registry.Search("   ").Count);
        Assert.Equal(Innvt.Framework.Core.Capabilities.CapabilitySearchStatus.InvalidOrOverLimit,
            registry.TrySearch(new string('a', 257), out var rejected));
        Assert.Empty(rejected);
        Assert.Equal("query", Assert.Throws<ArgumentException>(() => registry.Search(new string('a', 257))).ParamName);
        Assert.Equal(0, profile.Executions + appearance.Executions);
        Assert.Equal(0, profile.AvailabilityChecks + appearance.AvailabilityChecks);
    }

    [Fact]
    public void AvailabilityIsCurrentAndUnknownValidIdsRemainUnavailable()
    {
        var handler = new RecordingHandler(new("profile", "Profile", "Open profile."));
        var registry = new CapabilityRegistry([handler]);
        Assert.True(registry.GetAvailability("profile").IsAvailable);

        handler.Availability = CapabilityAvailability.Unavailable("The local workspace is opening.");
        Assert.Equal("The local workspace is opening.", registry.GetAvailability("profile").Reason);
        Assert.False(registry.GetAvailability("unknown").IsAvailable);
        Assert.Equal(0, handler.Executions);
    }
}
