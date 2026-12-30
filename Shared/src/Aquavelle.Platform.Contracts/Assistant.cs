// SPDX-License-Identifier: MPL-2.0
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Aquavelle.Platform.Contracts;

public sealed record ProviderCapabilities
{
    public string Id { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string Hosting { get; init; } = "private";
    public bool Available { get; init; }
    public string? UnavailableReason { get; init; }
    public bool SupportsImages { get; init; }
    public bool SupportsTools { get; init; }
    public string[] Languages { get; init; } = [];
    public long? MaximumInputTokens { get; init; }
    public string PrivacyStatus { get; init; } = "unverified";
    public string ModelId { get; init; } = "";
    public string ModelRevision { get; init; } = "";
    public string ServingConfigurationSha256 { get; init; } = "";
    public AssistantRecipientDisclosure? Recipients { get; init; }
}
/// <summary>Descriptive destinations and current family classification, not permission or a retention guarantee.</summary>
public sealed record AssistantRecipientDisclosure([property: JsonRequired] int SchemaVersion,
    [property: JsonRequired] string ConfigurationSha256, [property: JsonRequired] string InferenceOrigin,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? SafetyOrigin,
    [property: JsonRequired] bool IsMinor, [property: JsonRequired] bool SubjectIsMinor);
public sealed record AssistantRunInput(string ProviderId, string Prompt,
    Guid? ConversationId, Guid[] Attachments, string Language)
{
    // Omitted by legacy clients: the original unbound request behavior is retained.
    public AssistantRecipientDisclosure? ReviewedRecipients { get; init; }
    // Omitted/null legacy selection means no external MCP tools, independently of inference compatibility.
    public ExternalSearchRecipient[]? ReviewedExternalSearches { get; init; }
}
public sealed record AssistantRunDto(Guid Id, string Status, Guid ConversationId)
{
    public string ModelId { get; init; } = "";
    public string ModelRevision { get; init; } = "";
    public string ServingConfigurationSha256 { get; init; } = "";
}
public sealed record AssistantConversationDto(Guid Id, string Title,
    DateTimeOffset CreatedAtUtc, DateTimeOffset? UpdatedAtUtc);
public sealed record AssistantRunHistoryDto(Guid Id, string ProviderId, string Prompt,
    string Language, string Status, DateTimeOffset CreatedAtUtc,
    DateTimeOffset? CompletedAtUtc, AssistantEventDto[] Events)
{
    public string ModelId { get; init; } = "";
    public string ModelRevision { get; init; } = "";
    public string ServingConfigurationSha256 { get; init; } = "";
}
public sealed record AssistantEventDto(string Type, string? Text, string? Status,
    PreparedActionDto? Proposal, EvidenceReference[]? Evidence, string? Code);
public sealed record ToolDescriptor(string Id, string Version, string Name,
    string Description, string Effect, JsonElement InputSchema, bool Available,
    string? UnavailableReason)
{
    public ExternalSearchRecipient? ExternalSearch { get; init; }
}
public sealed record ConnectorInstance(Guid Id, Guid OwnerProfileId, string Kind,
    string DisplayName, string Status, string[] Capabilities)
{
    public long Revision { get; init; }
    public bool IsReference { get; init; }
}
public sealed record IntegrationInput(string Kind, string DisplayName,
    string[] AllowedEntities, string[] AllowedCapabilities)
{
    public bool IsReference { get; init; }
}
public sealed record EdgeEnrollmentDto(Guid IntegrationId, string EnrollmentToken,
    DateTimeOffset ExpiresAtUtc);
public sealed record ObservationDto(Guid Id, Guid ConnectorId, string EntityId,
    string Metric, double Value, string Unit, DateTimeOffset ObservedAtUtc,
    DateTimeOffset ReceivedAtUtc, string Quality, string Calibration, long Version);
public sealed record EquipmentCommandInput(string CapabilityId, JsonElement Arguments,
    long ExpectedObservationVersion);
