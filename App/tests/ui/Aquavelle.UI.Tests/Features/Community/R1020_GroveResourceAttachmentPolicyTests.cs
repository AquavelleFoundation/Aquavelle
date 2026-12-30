// SPDX-License-Identifier: MPL-2.0
using System;
using System.Net;
using System.Text.Json;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Community;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Localization;
using Avalonia.Headless.XUnit;

namespace Aquavelle.UI.Tests.Features.Community;

public sealed class R1020_GroveResourceAttachmentPolicyTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "Aquavelle-r1020-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    [AvaloniaFact]
    public async Task AllSixUnavailableAndRestrictedStatesAreAdmittedWithoutLeakingCachedTitles()
    {
        var clock = new TestClock();
        var gateway = new TestGateway();
        using var session = await CreateSignedInSessionAsync(clock, gateway);
        using var review = new ActionReviewViewModel(session);
        var locale = new AppLocaleService(Path.Combine(_directory, "locale.json"));
        using var grove = new CommunityViewModel(session, review, locale);

        var peer = new ConversationDto(Guid.NewGuid(), "Peer", "granted", null);
        grove.Conversation = peer;

        foreach (var state in GroveResourceAvailabilityStates.UnavailableStates)
        {
            var docRef = new DiscussionContextReference(DiscussionContextKinds.BloomTutorial, Guid.NewGuid(), 4);
            var clean = new MessageDto(Guid.NewGuid(), peer.ProfileId, session.CurrentProfile!.Id, "Discussing prior revision", "en", "available", DateTimeOffset.UtcNow)
            {
                Context = new MessageDiscussionContextDto(docRef, state, null, null),
            };
            gateway.Route = (_, _) => Task.FromResult(JsonResponse(new Page<MessageDto>([clean], null, null), PlatformJsonContext.Default.MessagePage));
            await grove.LoadMessagesCommand.ExecuteAsync(null);
            Assert.Single(grove.Messages);

            var leaking = clean with { Id = Guid.NewGuid(), Context = new MessageDiscussionContextDto(docRef, state, "Leaked private title", null) };
            gateway.Route = (_, _) => Task.FromResult(JsonResponse(new Page<MessageDto>([leaking], null, null), PlatformJsonContext.Default.MessagePage));
            await grove.LoadMessagesCommand.ExecuteAsync(null);
            Assert.DoesNotContain(grove.Messages, m => m.Id == leaking.Id || m.Context?.Title is not null);
            Assert.Equal(AppText.Get("ui.community.invalid.page"), grove.Status);
        }
    }

    [AvaloniaFact]
    public async Task ProjectAttachmentPolicyFailsClosedForSensitiveOrUnsupportedAttachmentsAndAllowsReadyProjectMedia()
    {
        var clock = new TestClock();
        var gateway = new TestGateway();
        using var session = await CreateSignedInSessionAsync(clock, gateway);
        using var review = new ActionReviewViewModel(session);
        var locale = new AppLocaleService(Path.Combine(_directory, "locale.json"));
        using var grove = new CommunityViewModel(session, review, locale);

        var validMedia = new ProjectDiscussionMediaDto(
            Guid.NewGuid(),
            2,
            1,
            "pond.png",
            "image/png",
            2048,
            new('a', 64),
            [],
            [new ProjectDiscussionRenditionDto("image", "image/png", 640, 480, null)]);
        var expiry = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddHours(2).ToUnixTimeSeconds());

        Assert.True(grove.EvaluateProjectAttachmentShare(validMedia, expiry).Allowed);
        Assert.Equal("identity-evidence-forbidden", grove.EvaluateProjectAttachmentShare(validMedia, expiry, GroveAttachmentCategory.IdentityEvidence).RejectionCode);
        Assert.Equal("listing-proof-forbidden", grove.EvaluateProjectAttachmentShare(validMedia, expiry, GroveAttachmentCategory.ListingProof).RejectionCode);
        Assert.Equal("private-draft-forbidden", grove.EvaluateProjectAttachmentShare(validMedia, expiry, GroveAttachmentCategory.PrivateDraft).RejectionCode);
        Assert.Equal("media-not-ready", grove.EvaluateProjectAttachmentShare(validMedia, expiry, mediaStatus: "pending-scan").RejectionCode);
        Assert.Equal("sensitive-location-metadata-present", grove.EvaluateProjectAttachmentShare(validMedia, expiry, sensitiveLocationStripped: false).RejectionCode);

        // TryPublishProjectDiscussion refuses unsupported SVG media at boundary before entering composer.
        var badSource = new ProjectDiscussionSourceDto(Guid.NewGuid(), session.CurrentProfile!.Id, 3, "Project", "Desc", "en",
            [validMedia with { ContentType = "image/svg+xml" }]);
        Assert.False(grove.TryPublishProjectDiscussion(badSource, true));

        // Even with a valid project source, an out-of-range share expiry blocks PrepareMessageCommand before HTTP /prepare.
        var validSource = new ProjectDiscussionSourceDto(Guid.NewGuid(), session.CurrentProfile!.Id, 3, "Project", "Desc", "en", [validMedia]);
        Assert.True(grove.TryPublishProjectDiscussion(validSource, true));
        grove.ProjectAttachmentChoices[0].IsSelected = true;
        grove.ProjectShareExpiry = DateTimeOffset.UtcNow.AddDays(10).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
        grove.People.Selected = new ProfileDto { Id = Guid.NewGuid(), DisplayName = "Recipient" };
        grove.MessageBody = "Attempt out-of-window share";

        var prepareCalls = 0;
        gateway.Route = (req, _) =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/prepare", StringComparison.Ordinal)) prepareCalls++;
            throw new InvalidOperationException("Policy refusal must happen before transport.");
        };

        await grove.PrepareMessageCommand.ExecuteAsync(null);
        Assert.Equal(0, prepareCalls);
        Assert.Equal(AppText.Get("ui.project.discussion.expiry.invalid"), grove.Status);
    }

    private async Task<CloudSessionViewModel> CreateSignedInSessionAsync(TestClock clock, TestGateway gateway)
    {
        var session = new CloudSessionViewModel(new TestAuth(clock), Path.Combine(_directory, "gw.json"), uri => new HttpClient(gateway) { BaseAddress = uri }, clock)
        {
            Gateway = "https://gateway.example/",
            Issuer = "https://gateway.example",
            ClientId = "native",
            RedirectUri = "http://127.0.0.1:54123/oauth/callback"
        };
        await session.ConfigureCommand.ExecuteAsync(null);
        await session.SignInCommand.ExecuteAsync(null);
        return session;
    }

    private static HttpResponseMessage JsonResponse<T>(T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info) =>
        new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value, info), System.Text.Encoding.UTF8, "application/json") };

    private sealed class TestClock : TimeProvider { public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow; }

    private sealed class TestAuth(TestClock clock) : ICloudAuthorizationService
    {
        public Task<CloudSessionTokens?> RestoreAsync(CloudConnectionOptions options, CancellationToken ct = default) => Task.FromResult<CloudSessionTokens?>(null);
        public Task<CloudSessionTokens> SignInAsync(CloudConnectionOptions options, CancellationToken ct = default) => Task.FromResult(new CloudSessionTokens("tok", "ref", clock.GetUtcNow().AddMinutes(10)));
        public Task<CloudSessionTokens> RefreshAsync(CloudConnectionOptions options, CloudSessionTokens tokens, CancellationToken ct = default) => Task.FromResult(tokens);
        public Task SignOutAsync(CloudConnectionOptions options, CloudSessionTokens? tokens, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class TestGateway : HttpMessageHandler
    {
        public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>?>? Route { get; set; }
        private readonly AccountDto _account = new()
        {
            AccountId = Guid.NewGuid(),
            DisplayName = "Adult",
            AgeBand = "adult",
            Permissions = [],
            FamilyPolicy = new() { IsMinor = false, CanPublish = true, CanMessage = true },
            Profiles = [new() { Id = Guid.NewGuid(), DisplayName = "Personal" }],
        };
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (Route?.Invoke(request, ct) is { } r) return r;
            return Task.FromResult(JsonResponse(_account, PlatformJsonContext.Default.AccountDto));
        }
    }
}
