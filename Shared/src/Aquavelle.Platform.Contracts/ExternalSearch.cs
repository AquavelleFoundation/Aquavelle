// SPDX-License-Identifier: MPL-2.0
namespace Aquavelle.Platform.Contracts;

/// <summary>Descriptive selected network recipient; not a privacy, ownership or retention guarantee.</summary>
public sealed record ExternalSearchRecipient(
    [property: System.Text.Json.Serialization.JsonRequired] int SchemaVersion,
    [property: System.Text.Json.Serialization.JsonRequired] string ConnectorId,
    [property: System.Text.Json.Serialization.JsonRequired] string DisplayName,
    [property: System.Text.Json.Serialization.JsonRequired] string Origin,
    [property: System.Text.Json.Serialization.JsonRequired] string ServerName,
    [property: System.Text.Json.Serialization.JsonRequired] string ServerVersion,
    [property: System.Text.Json.Serialization.JsonRequired] string ToolName,
    [property: System.Text.Json.Serialization.JsonRequired] string SchemaSha256,
    [property: System.Text.Json.Serialization.JsonRequired] string ConfigurationSha256,
    [property: System.Text.Json.Serialization.JsonRequired] bool CredentialPresent);
public sealed record ExternalSearchInput(string Query)
{
    // Old direct callers do not gain unreviewed egress: omission requires refresh/review.
    public ExternalSearchRecipient? ReviewedRecipient { get; init; }
}
public sealed record ExternalSearchResultDto(string Connector, string Tool,
    string[] Passages, DateTimeOffset RetrievedAtUtc, string Quality);
