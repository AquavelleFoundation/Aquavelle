// SPDX-License-Identifier: MPL-2.0
using System.Text.Json.Serialization;

namespace Aquavelle.Platform.Contracts;

public sealed record GuardianChildPasswordInput(string Password);

public sealed record FamilyPolicyDto
{
    public bool IsMinor { get; init; } = true;
    public bool CanPublish { get; init; }
    public bool CanProposeKnowledgeCorrection { get; init; }
    public bool CanMessage { get; init; }
    public bool CanTrade { get; init; }
    public bool CanControlEquipment { get; init; }
    public bool HostedAiEligible { get; init; }
}

public sealed record ProfileDto
{
    public bool CanProposeKnowledgeCorrection { get; init; }
    public Guid Id { get; init; }
    public string Kind { get; init; } = "personal";
    public string DisplayName { get; init; } = "";
    public string Bio { get; init; } = "";
    public string CountryCode { get; init; } = "";
    public string Locale { get; init; } = "en";
    public bool IsPublic { get; init; }
    public string? Role { get; init; }
    public long Revision { get; init; }
}

public sealed record AccountDto
{
    public Guid AccountId { get; init; }
    public string? Email { get; init; }
    public string DisplayName { get; init; } = "";
    public bool EmailVerified { get; init; }
    public string AgeBand { get; init; } = "unknown";
    public bool GuardianManaged { get; init; }
    public ProfileDto[] Profiles { get; init; } = [];
    public string[] Permissions { get; init; } = [];
    public FamilyPolicyDto FamilyPolicy { get; init; } = new();
}

public sealed record ProfileInput(string Kind, string DisplayName, string Bio,
    string CountryCode, string Locale, bool IsPublic, long? ExpectedRevision = null);
public sealed record MembershipInput(Guid AccountId, string Role);
public sealed record MemberDto(Guid AccountId, string DisplayName, string Role);
public sealed record ProfileInvitationInput(Guid RecipientProfileId, string Role);
public sealed record ProfileInvitationDto(Guid Id, Guid ProfileId, Guid RecipientProfileId,
    string Role, string Status, DateTimeOffset ExpiresAtUtc)
{
    public string ProfileDisplayName { get; init; } = "";
    public string InviterDisplayName { get; init; } = "";
}
public sealed record RegistrationInput(string Email, string Password, string DisplayName,
    DateOnly BirthDate, string CountryCode, string Locale);
public sealed record RegistrationResult(Guid AccountId, bool EmailConfirmationRequired);

/// <summary>Public routing configuration only; never a message, health or delivery receipt.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EmailDeliveryAvailabilityDto
{
    [JsonRequired] public int SchemaVersion { get; init; } = 1;
    [JsonRequired] public bool Configured { get; init; }
    [JsonRequired] public string Transport { get; init; } = "smtp-starttls";
    [JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] public string? RelayHost { get; init; }
    [JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] public int? RelayPort { get; init; }
}
public sealed record ChildInput(string LoginName, string Password, string DisplayName,
    DateOnly BirthDate, string CountryCode, string Locale);
public sealed record ConsentInput(string Purpose, bool Granted, long ExpectedRevision);
public sealed record ConsentDto(string Purpose, bool Granted, long Revision,
    DateTimeOffset RecordedAtUtc);
public sealed record FamilyChildDto(Guid AccountId, string DisplayName,
    string AgeBand, ConsentDto[] Consents);
public sealed record FamilyDto(FamilyChildDto[] Children);
public sealed record GuardianVerificationInput(Guid EvidenceMediaId, string Method);
public sealed record GuardianVerificationDto(Guid Id, string State, string Method,
    DateTimeOffset SubmittedAtUtc, DateTimeOffset? ReviewedAtUtc, string? Reason);
public sealed record GuardianVerificationReviewInput(string Decision, string Reason);
/// <summary>Restricted reviewer detail; never returned by own/public verification routes.</summary>
public sealed record GuardianVerificationDetailDto(GuardianVerificationDto Verification,
    Guid AccountId, string DisplayName, DateOnly? BirthDate, string CountryCode, Guid EvidenceMediaId);
