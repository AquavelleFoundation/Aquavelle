// SPDX-License-Identifier: MPL-2.0
using System.Text.Json.Serialization;

namespace Aquavelle.Platform.Contracts;

public sealed record KnowledgeSourceDto(string Id, string Name, string Availability,
    string Capability, string Rights, string? Dataset)
{ public KnowledgeQueryRecipient? QueryRecipient { get; init; } }

// The deployed data recipient is distinct from source attribution, copyright or metadata validity.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record KnowledgeQueryRecipient(
    [property: JsonRequired] int SchemaVersion,
    [property: JsonRequired] string Source,
    [property: JsonRequired] string Origin,
    [property: JsonRequired] string Transport,
    [property: JsonRequired] bool OperatorContactSent,
    [property: JsonRequired] string ConfigurationSha256)
{
    public static bool IsComplete(KnowledgeQueryRecipient? value) => value is not null && value.SchemaVersion == 1
        && value.Source is "crossref" or "gbif" or "worms"
        && value.ConfigurationSha256 is { Length: 64 }
        && value.ConfigurationSha256.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f')
        && value.Origin is { Length: > 0 and <= 2048 }
        && Uri.TryCreate(value.Origin, UriKind.Absolute, out var origin)
        && origin.UserInfo.Length == 0 && origin.Query.Length == 0 && origin.Fragment.Length == 0
        && value.Origin == origin.GetLeftPart(UriPartial.Authority)
        && (origin.Scheme == "https" && value.Transport == "https"
            || origin.Scheme == "http" && origin.IsLoopback && value.Transport == "development-loopback-http");
}
public sealed record KnowledgeFetchInput(string Source, string Query)
{ public KnowledgeQueryRecipient? ReviewedRecipient { get; init; } }
public sealed record CuratedReferenceInput(string Publisher, SourceDto Source, string[] Topics);
/// <summary>Restricted editorial candidate; acceptance creates a private draft, never publication.</summary>
public sealed record IngestionProposalDto(Guid Id, string Source, string Identifier,
    string SourceVersion, string MetadataSha256, string Status, long Revision,
    DateTimeOffset RetrievedAtUtc, DocumentInput Candidate, Guid? AdoptedDocumentId,
    string[] AffectedIdentifiers);
