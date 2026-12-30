// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.Http.Json;
using System.Text;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Localization;

namespace Aquavelle.UI.Tests.Features.Connected;

// Existing Session/Gateway/generated command. All new rows authored UNRUN; no Server commit proof.
public sealed partial class CloudSessionTests
{
    [Theory]
    [InlineData("empty-id")] [InlineData("current-id")] [InlineData("account-id")]
    [InlineData("zero-revision")] [InlineData("negative-revision")] [InlineData("later-revision")]
    [InlineData("missing-role")] [InlineData("viewer-role")] [InlineData("kind")]
    [InlineData("name")] [InlineData("bio")] [InlineData("country")] [InlineData("locale")] [InlineData("public")]
    public async Task ProfileCreationRejectsMismatchedPostBeforePreservationRosterSelectionResetAndCreatedNotice(string mismatch)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        FillCreation(session); var raw = CreationFields(session); var epoch = session.ProfileCreationRecovery;
        var account = session.Account; var current = session.CurrentProfile; var choice = session.ProfileChoice;
        var profiles = session.Profiles.ToArray(); var context = session.ContextVersion; var posts = 0; var preserves = 0; var restores = 0;
        session.PreserveDraftsAsync = _ => { preserves++; return Task.CompletedTask; };
        session.RestoreDraftsAsync = _ => { restores++; return Task.CompletedTask; };
        var reply = CreationHonestReply(session);
        reply = mismatch switch
        {
            "empty-id" => reply with { Id = Guid.Empty }, "current-id" => reply with { Id = current!.Id },
            "account-id" => reply with { Id = account!.Profiles.Last().Id },
            "zero-revision" => reply with { Revision = 0 }, "negative-revision" => reply with { Revision = -1 },
            "later-revision" => reply with { Revision = 2 }, "missing-role" => reply with { Role = null },
            "viewer-role" => reply with { Role = "viewer" }, "kind" => reply with { Kind = "personal" },
            "name" => reply with { DisplayName = "Another returned name" }, "bio" => reply with { Bio = "Another returned biography" },
            "country" => reply with { CountryCode = "GB" }, "locale" => reply with { Locale = "ta" },
            "public" => reply with { IsPublic = !reply.IsPublic }, _ => throw new InvalidOperationException()
        };
        http.Route = (request, _) =>
        {
            if (!MemoryIsProfilePost(request)) return null;
            posts++; return Task.FromResult(PresentationJson(reply, PlatformJsonContext.Default.ProfileDto));
        };
        var command = session.CreateProfileCommand.ExecuteAsync(null); await command;
        var work = Assert.Single(session.ProfileCreationSubmissions); var actual = (Task<ProfileDto>)work.RequestTask!;
        Assert.True(actual.IsCompletedSuccessfully); Assert.True(work.ReturnObserved); Assert.Same(await actual, work.ReturnedValue);
        Assert.Same(work.ReturnedValue, work.Action.ActualReturnedValue); Assert.Same(command, work.ProducerTask); Assert.Same(command, work.CommandTask);
        Assert.IsType<InvalidDataException>(work.FirstFailure); Assert.Same(session, work.FirstFailureReceiver);
        Assert.Null(work.DomainAcknowledgement); Assert.Null(work.RetirementReceipt); Assert.False(work.Action.IsExplicitlyRetired);
        Assert.Equal(1, posts); Assert.Equal(0, preserves); Assert.Equal(0, restores); Assert.Equal(raw, CreationFields(session));
        Assert.Same(epoch, session.ProfileCreationRecovery); Assert.True(session.HasProfileCreationDraft);
        Assert.Same(account, session.Account); Assert.Same(current, session.CurrentProfile); Assert.Same(choice, session.ProfileChoice);
        Assert.Equal(context, session.ContextVersion); Assert.Equal(profiles.Length, session.Profiles.Count);
        for (var index = 0; index < profiles.Length; index++) Assert.Same(profiles[index], session.Profiles[index]);
        Assert.Equal(AppText.Get("ui.the.service.could.not.finish.this.operation.keep.your.draft"), session.Message);
        Assert.Equal(1, session.ProfileCreationRetentionScope.ChargedCustodyFrames);
    }

    [Theory]
    [InlineData("empty-name")] [InlineData("whitespace-name")] [InlineData("name-graphemes")] [InlineData("name-bytes")] [InlineData("name-nul")]
    [InlineData("bio-graphemes")] [InlineData("bio-bytes")] [InlineData("bio-nul")] [InlineData("unsupported-kind")]
    [InlineData("empty-country")] [InlineData("punct-country")] [InlineData("long-country")] [InlineData("space-country")]
    [InlineData("empty-locale")] [InlineData("bad-locale")] [InlineData("long-locale")]
    public async Task ProfileCreationRejectsMatchingMalformed201WhenOriginalSubmittedPrimitivesCannotFormASuccessfulProfile(string invalid)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        FillCreation(session);
        switch (invalid)
        {
            case "empty-name": session.NewProfileName = ""; break;
            case "whitespace-name": session.NewProfileName = " \t "; break;
            case "name-graphemes": session.NewProfileName = new string('n', 101); break;
            case "name-bytes": session.NewProfileName = string.Concat(Enumerable.Repeat("a\u0338\u0338\u0338", 90)); break;
            case "name-nul": session.NewProfileName = "Leaf\0Farm"; break;
            case "bio-graphemes": session.NewProfileBio = new string('b', 2001); break;
            case "bio-bytes": session.NewProfileBio = string.Concat(Enumerable.Repeat("a\u0338\u0338\u0338", 1200)); break;
            case "bio-nul": session.NewProfileBio = "Soil\0Water"; break;
            case "unsupported-kind": session.NewProfileKind = "unknown"; break;
            case "empty-country": session.NewProfileCountry = ""; break;
            case "punct-country": session.NewProfileCountry = "1N"; break;
            case "long-country": session.NewProfileCountry = "IND"; break;
            case "space-country": session.NewProfileCountry = " US "; break;
            case "empty-locale": session.NewProfileLocale = ""; break;
            case "bad-locale": session.NewProfileLocale = "en_XX"; break;
            case "long-locale": session.NewProfileLocale = new string('e', 256); break;
        }
        var raw = CreationFields(session); var current = session.CurrentProfile; var account = session.Account;
        var epoch = session.ProfileCreationRecovery; var context = session.ContextVersion; var count = session.Profiles.Count;
        var posts = 0; var preserves = 0; session.PreserveDraftsAsync = _ => { preserves++; return Task.CompletedTask; };
        // Deliberately malformed success, matching invalid submitted values. This is not the honest fixture factory.
        var reply = new ProfileDto { Id = Guid.NewGuid(), Revision = 1, Role = "owner", Kind = session.NewProfileKind,
            DisplayName = session.NewProfileName.Trim().Normalize(NormalizationForm.FormC), Bio = session.NewProfileBio.Trim().Normalize(NormalizationForm.FormC),
            CountryCode = session.NewProfileCountry.ToUpperInvariant(), Locale = session.NewProfileLocale.Trim(), IsPublic = session.NewProfilePublic };
        http.Route = (request, _) =>
        {
            if (!MemoryIsProfilePost(request)) return null;
            posts++; var response = PresentationJson(reply, PlatformJsonContext.Default.ProfileDto);
            response.StatusCode = HttpStatusCode.Created; return Task.FromResult(response);
        };
        await session.CreateProfileCommand.ExecuteAsync(null); var work = Assert.Single(session.ProfileCreationSubmissions);
        Assert.Equal(1, posts); Assert.True(work.RequestTask!.IsCompletedSuccessfully); Assert.True(work.ReturnObserved);
        Assert.Same(await (Task<ProfileDto>)work.RequestTask!, work.ReturnedValue); Assert.IsType<InvalidDataException>(work.FirstFailure);
        Assert.Null(work.DomainAcknowledgement); Assert.Equal(0, preserves); Assert.Equal(raw, CreationFields(session));
        Assert.Same(current, session.CurrentProfile); Assert.Same(account, session.Account); Assert.Same(epoch, session.ProfileCreationRecovery);
        Assert.Equal(count, session.Profiles.Count); Assert.Equal(context, session.ContextVersion); Assert.True(session.HasProfileCreationDraft);
        Assert.False(work.Action.IsExplicitlyRetired); Assert.Equal(AppText.Get("ui.the.service.could.not.finish.this.operation.keep.your.draft"), session.Message);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ProfileCreationAcceptsActualPostNormalizationBeforeItsOriginalSelectionAndRawReset(bool nullBio)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        FillCreation(session); session.NewProfileKind = "farm"; session.NewProfileName = "  Cafe\u0301 🌱  ";
        session.NewProfileBio = nullBio ? null! : "  soil\nmoisture  "; session.NewProfileCountry = "in"; session.NewProfileLocale = "  EN-in  ";
        var posts = 0; var preserves = 0; var restores = 0;
        session.PreserveDraftsAsync = _ => { preserves++; return Task.CompletedTask; };
        session.RestoreDraftsAsync = _ => { restores++; return Task.CompletedTask; };
        http.Route = (request, _) => MemoryIsProfilePost(request) ? Reply(request) : null;
        async Task<HttpResponseMessage> Reply(HttpRequestMessage request)
        {
            posts++; var input = (await request.Content!.ReadFromJsonAsync(PlatformJsonContext.Default.ProfileInput))!;
            Assert.Equal("  Cafe\u0301 🌱  ", input.DisplayName); Assert.Equal("in".ToUpperInvariant(), input.CountryCode);
            return PresentationJson(CreationHonestReply(input), PlatformJsonContext.Default.ProfileDto);
        }
        await session.CreateProfileCommand.ExecuteAsync(null); var work = Assert.Single(session.ProfileCreationSubmissions);
        var returned = Assert.IsType<ProfileDto>(work.ReturnedValue);
        Assert.Equal(1, posts); Assert.Equal(1, preserves); Assert.Equal(1, restores); Assert.Null(work.FirstFailure);
        Assert.Equal("Café 🌱", returned.DisplayName); Assert.Equal(nullBio ? "" : "soil\nmoisture", returned.Bio);
        Assert.Equal("IN", returned.CountryCode); Assert.Equal("en-in", returned.Locale); Assert.Equal(1, returned.Revision); Assert.Equal("owner", returned.Role);
        Assert.Same(returned, work.DomainAcknowledgement); Assert.Same(returned, session.CurrentProfile); Assert.Same(returned, session.ProfileChoice);
        Assert.Contains(session.Profiles, profile => ReferenceEquals(profile, returned)); AssertCreationDefaults(session);
        Assert.Equal("  Cafe\u0301 🌱  ", work.ProfileValues!.Name);
        if (nullBio) Assert.Null(work.ProfileValues!.Bio); else Assert.Equal("  soil\nmoisture  ", work.ProfileValues!.Bio);
        Assert.False(work.Action.IsExplicitlyRetired);
        Assert.Equal(AppText.Get("ui.profile.created"), session.Message); Assert.Equal(1, session.ProfileCreationRetentionScope.ChargedCustodyFrames);
    }

    [Fact]
    public async Task ProfileCreationValidReturnWithActualPreservationFailureKeepsRawAndOriginalPostWithoutSelectionAcknowledgement()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        FillCreation(session); var raw = CreationFields(session); var current = session.CurrentProfile; var count = session.Profiles.Count;
        var reply = CreationHonestReply(session); var posts = 0; var preserves = 0;
        var original = new IOException("Actual original draft preservation failed after valid POST");
        session.PreserveDraftsAsync = _ => { preserves++; return Task.FromException(original); };
        http.Route = (request, _) =>
        {
            if (!MemoryIsProfilePost(request)) return null;
            posts++; return Task.FromResult(PresentationJson(reply, PlatformJsonContext.Default.ProfileDto));
        };
        await session.CreateProfileCommand.ExecuteAsync(null); var work = Assert.Single(session.ProfileCreationSubmissions);
        Assert.True(work.ReturnObserved); Assert.True(work.RequestTask!.IsCompletedSuccessfully); Assert.Same(original, work.FirstFailure);
        Assert.Null(work.DomainAcknowledgement); Assert.Equal(raw, CreationFields(session)); Assert.True(session.HasProfileCreationDraft);
        Assert.Same(current, session.CurrentProfile); Assert.Equal(count, session.Profiles.Count); Assert.False(work.ProfileSelectionEntered);
        Assert.Equal(1, posts); Assert.Equal(1, preserves); Assert.False(work.Action.IsExplicitlyRetired);
        Assert.Equal(1, session.ProfileCreationRetentionScope.ChargedCustodyFrames);
    }

    // Local intended-success fixture only. No validation/policy engine, global Gateway or Server result.
    private static ProfileDto CreationHonestReply(ProfileInput input, Guid? id = null) => new()
    {
        Id = id ?? Guid.NewGuid(), Revision = 1, Role = "owner", Kind = input.Kind,
        DisplayName = input.DisplayName.Trim().Normalize(NormalizationForm.FormC),
        Bio = (input.Bio ?? "").Trim().Normalize(NormalizationForm.FormC), CountryCode = input.CountryCode.ToUpperInvariant(),
        Locale = LocaleRules.NormalizeLanguageTag(input.Locale.Trim().Normalize(NormalizationForm.FormC)), IsPublic = input.IsPublic
    };
    private static ProfileDto CreationHonestReply(CloudSessionViewModel session, Guid? id = null) => CreationHonestReply(new ProfileInput(
        session.NewProfileKind, session.NewProfileName, session.NewProfileBio, session.NewProfileCountry.ToUpperInvariant(),
        session.NewProfileLocale, session.NewProfilePublic), id);
}
