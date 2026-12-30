// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Platform.Contracts;

namespace Aquavelle.UI.Recovery;

/// <summary>Memory-only Ask input before validation, persistence or a consequential request.
/// Provider/media facts are descriptive copies; no credential or authority is captured.</summary>
public sealed class ConnectedAssistantRawForm
{
    public const string Schema = "aquavelle.raw.connected-assistant/1";
    public const int MaximumCollectionItems = 1024;

    public ConnectedAssistantRawForm(string? prompt, string? integrationKind, string? integrationName,
        string? allowedEntities, string? language, ProviderCapabilities? provider, IEnumerable<MediaDto> media,
        Guid? conversationId, Guid? runId, bool needsRecovery)
    {
        ArgumentNullException.ThrowIfNull(media);
        Prompt = prompt; IntegrationKind = integrationKind; IntegrationName = integrationName;
        AllowedEntities = allowedEntities; Language = language;
        ConversationId = conversationId; RunId = runId; NeedsRecovery = needsRecovery;
        Provider = provider is null ? null : new AssistantProviderRaw(provider);
        var copy = new List<AssistantMediaRaw>(); var remaining = 4096;
        foreach (var item in media)
        {
            if (item is null || copy.Count == MaximumCollectionItems)
                throw new ArgumentException("Assistant media is incomplete or exceeds the raw collection limit.");
            remaining -= 1 + item.Renditions.Length + item.Captions.Length;
            if (remaining < 0) throw new ArgumentException("Assistant media exceeds the total raw metadata limit.");
            copy.Add(new(item));
        }
        Media = Array.AsReadOnly(copy.ToArray());
        RawFormSnapshotLimits.Check(new[] { prompt, integrationKind, integrationName, allowedEntities, language }
            .Concat(Provider?.Text ?? []).Concat(Media.SelectMany(item => item.Text)).ToArray());
    }
    public string? Prompt { get; }
    public string? IntegrationKind { get; }
    public string? IntegrationName { get; }
    public string? AllowedEntities { get; }
    public string? Language { get; }
    public AssistantProviderRaw? Provider { get; }
    public IReadOnlyList<AssistantMediaRaw> Media { get; }
    public Guid? ConversationId { get; }
    public Guid? RunId { get; }
    public bool NeedsRecovery { get; }
}

public sealed class AssistantProviderRaw
{
    internal AssistantProviderRaw(ProviderCapabilities value)
    {
        if (value.Languages.Length > ConnectedAssistantRawForm.MaximumCollectionItems)
            throw new ArgumentException("Assistant provider languages exceed the raw collection limit.");
        Id = value.Id; DisplayName = value.DisplayName; Hosting = value.Hosting; Available = value.Available;
        UnavailableReason = value.UnavailableReason; SupportsImages = value.SupportsImages; SupportsTools = value.SupportsTools;
        Languages = Array.AsReadOnly(value.Languages.ToArray()); MaximumInputTokens = value.MaximumInputTokens;
        PrivacyStatus = value.PrivacyStatus; ModelId = value.ModelId; ModelRevision = value.ModelRevision;
        ServingConfigurationSha256 = value.ServingConfigurationSha256;
        Recipients = value.Recipients is null ? null : value.Recipients with { };
    }
    public string? Id { get; }
    public string? DisplayName { get; }
    public string? Hosting { get; }
    public bool Available { get; }
    public string? UnavailableReason { get; }
    public bool SupportsImages { get; }
    public bool SupportsTools { get; }
    public IReadOnlyList<string> Languages { get; }
    public long? MaximumInputTokens { get; }
    public string? PrivacyStatus { get; }
    public string? ModelId { get; }
    public string? ModelRevision { get; }
    public string? ServingConfigurationSha256 { get; }
    public AssistantRecipientDisclosure? Recipients { get; }
    internal IEnumerable<string?> Text => new[] { Id, DisplayName, Hosting, UnavailableReason, PrivacyStatus,
        ModelId, ModelRevision, ServingConfigurationSha256, Recipients?.ConfigurationSha256, Recipients?.InferenceOrigin, Recipients?.SafetyOrigin }.Concat(Languages);
}

public sealed class AssistantMediaRaw
{
    internal AssistantMediaRaw(MediaDto value)
    {
        if (value.Renditions.Length > ConnectedAssistantRawForm.MaximumCollectionItems
            || value.Captions.Length > ConnectedAssistantRawForm.MaximumCollectionItems
            || value.Renditions.Any(item => item is null) || value.Captions.Any(item => item is null))
            throw new ArgumentException("Assistant media metadata is incomplete or exceeds the raw collection limit.");
        Id = value.Id; Revision = value.Revision; FileName = value.FileName; ContentType = value.ContentType;
        SizeBytes = value.SizeBytes; Url = value.Url; Status = value.Status; PosterUrl = value.PosterUrl;
        Renditions = Array.AsReadOnly(value.Renditions.Select(item => item with { }).ToArray());
        Captions = Array.AsReadOnly(value.Captions.Select(item => item with { }).ToArray());
    }
    public Guid Id { get; }
    public long Revision { get; }
    public string? FileName { get; }
    public string? ContentType { get; }
    public long SizeBytes { get; }
    public string? Url { get; }
    public string? Status { get; }
    public string? PosterUrl { get; }
    public IReadOnlyList<MediaRenditionDto> Renditions { get; }
    public IReadOnlyList<CaptionDto> Captions { get; }
    internal IEnumerable<string?> Text => new[] { FileName, ContentType, Url, Status, PosterUrl }
        .Concat(Renditions.SelectMany(item => new[] { item.Kind, item.Url, item.ContentType }))
        .Concat(Captions.SelectMany(item => new[] { item.Language, item.Quality, item.Url, item.TranscriptUrl, item.Status }));
}
