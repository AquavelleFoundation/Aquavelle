// SPDX-License-Identifier: MPL-2.0
using System.Collections.Immutable;
using Innvt.Framework.AI.Abstractions;
using Innvt.Framework.AI.Ava;

namespace Aquavelle.Assistant.Core;

/// <summary>
/// Indexed local Aquavelle document, catalog entry, or workspace note eligible for consented AI processing.
/// </summary>
public sealed record WorkspaceIndexedDocument(
    string DocumentId,
    string Title,
    string Content,
    string? Kind = null);

/// <summary>
/// Ranked semantic match produced from unified local/cloud vector similarity.
/// </summary>
public sealed record WorkspaceSemanticMatch(
    string DocumentId,
    string Title,
    string? Kind,
    float Score);

/// <summary>
/// Outcome of an Aquavelle semantic search operation routed exclusively through <see cref="ConsentedUnifiedAiClient"/>.
/// </summary>
public sealed record WorkspaceSemanticSearchResult(
    bool Succeeded,
    ImmutableArray<WorkspaceSemanticMatch> Matches,
    int Dimensions,
    AiBackendKind ExecutedBackend,
    AiSafetyDecision? SafetyDecision = null,
    string? ErrorCode = null,
    string? ErrorMessage = null);

/// <summary>
/// Outcome of an Aquavelle document/catalog/workspace drafting or summarization request.
/// </summary>
public sealed record WorkspaceDraftResult(
    bool Succeeded,
    string DraftText,
    AiBackendKind ExecutedBackend,
    ProviderModelProvenance? ModelProvenance = null,
    AiSafetyDecision? SafetyDecision = null,
    string? ErrorCode = null,
    string? ErrorMessage = null);

/// <summary>
/// Aquavelle document, catalog, and workspace intelligence service backed exclusively by
/// <see cref="ConsentedUnifiedAiClient"/> and <c>Innvt.Framework.AI.Ava</c> (local <c>Ava Core</c> + opt-in guarded cloud).
/// Never spawns ad-hoc HTTP clients or unconsented model loaders.
/// </summary>
public sealed class AquavelleWorkspaceIntelligenceService
{
    private readonly ConsentedUnifiedAiClient _client;

    public AquavelleWorkspaceIntelligenceService(ConsentedUnifiedAiClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        _client = client;
    }

    public IMemKernelStore? MemKernelStore => _client.MemKernelStore;

    public Task<AiRuntimeAvailabilitySnapshot> GetAvailabilityAsync(CancellationToken ct = default) =>
        _client.GetAvailabilityAsync(ct);

    public Task<bool> UnloadLocalBrainAsync(CancellationToken ct = default) =>
        _client.UnloadLocalBrainAsync(ct);

    public Task<AiSafetyDecision> EvaluateSafetyAsync(AiSafetyCheckRequest request, CancellationToken ct = default) =>
        _client.EvaluateAsync(request, ct);

    /// <summary>
    /// Configures the active <c>Ava Core</c> Stage 2 language track (<see cref="AiLanguageTrack.Global"/> or <see cref="AiLanguageTrack.Indic"/>)
    /// under consented workspace routing.
    /// </summary>
    public Task<ConsentedAiUnaryResult> ConfigureLanguageTrackAsync(
        AiLanguageTrack languageTrack,
        bool allowOptInCloudEscalation = false,
        AvaHardwareBudgetHint? hardwareBudget = null,
        CancellationToken ct = default)
    {
        var policy = BuildRoutingPolicy(allowOptInCloudEscalation, "gpt-route", explicitCloudProviderId: null, languageTrack: languageTrack);
        return _client.ConfigureLanguageTrackAsync(
            languageTrack: languageTrack,
            routing: policy,
            airGapped: !allowOptInCloudEscalation,
            hardwareBudget: hardwareBudget,
            ct: ct);
    }

    /// <summary>
    /// Computes normalized embeddings and ranks Aquavelle documents by cosine similarity using local <c>Ava Core</c>
    /// by default, or System-1-guarded cloud escalation when explicitly requested under active linked consent.
    /// </summary>
    public async Task<WorkspaceSemanticSearchResult> SearchDocumentsSemanticallyAsync(
        string query,
        IReadOnlyList<WorkspaceIndexedDocument> documents,
        int maxResults = 5,
        bool allowOptInCloudEscalation = false,
        string? explicitCloudModelId = null,
        string? explicitCloudProviderId = null,
        string? workspaceId = null,
        CancellationToken ct = default,
        AiLanguageTrack? languageTrack = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        ArgumentNullException.ThrowIfNull(documents);
        if (maxResults <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxResults), maxResults, "maxResults must be positive.");
        ct.ThrowIfCancellationRequested();

        if (documents.Count == 0)
        {
            return new WorkspaceSemanticSearchResult(
                Succeeded: true,
                Matches: ImmutableArray<WorkspaceSemanticMatch>.Empty,
                Dimensions: 0,
                ExecutedBackend: AiBackendKind.LocalAvaCore);
        }

        var routing = BuildRoutingPolicy(
            allowOptInCloudEscalation,
            explicitCloudModelId ?? "embed-default",
            explicitCloudProviderId,
            languageTrack);

        var inputs = ImmutableArray.CreateBuilder<string>(documents.Count + 1);
        inputs.Add(query.Trim());
        foreach (var doc in documents)
        {
            ArgumentNullException.ThrowIfNull(doc);
            ArgumentException.ThrowIfNullOrWhiteSpace(doc.DocumentId);
            inputs.Add(FormatDocumentForEmbedding(doc));
        }

        var response = await _client.CreateEmbeddingsAsync(
            new AiEmbeddingRequest(
                Inputs: inputs.ToImmutable(),
                Routing: routing,
                Normalize: true,
                WorkspaceId: workspaceId),
            ct).ConfigureAwait(false);

        if (!response.Succeeded)
        {
            return new WorkspaceSemanticSearchResult(
                Succeeded: false,
                Matches: ImmutableArray<WorkspaceSemanticMatch>.Empty,
                Dimensions: response.Dimensions,
                ExecutedBackend: response.ExecutedBackend,
                SafetyDecision: response.SafetyDecision,
                ErrorCode: response.ErrorCode ?? "semantic_search_failed",
                ErrorMessage: response.ErrorMessage ?? "Unified AI embedding request failed.");
        }

        var byIndex = new Dictionary<int, ImmutableArray<float>>(response.Vectors.Length);
        foreach (var vec in response.Vectors)
            byIndex[vec.Index] = vec.Values;

        if (!byIndex.TryGetValue(0, out var queryVector) || queryVector.IsDefaultOrEmpty)
        {
            return new WorkspaceSemanticSearchResult(
                Succeeded: false,
                Matches: ImmutableArray<WorkspaceSemanticMatch>.Empty,
                Dimensions: response.Dimensions,
                ExecutedBackend: response.ExecutedBackend,
                SafetyDecision: response.SafetyDecision,
                ErrorCode: "missing_query_embedding",
                ErrorMessage: "Embedding backend did not return a query vector.");
        }

        var ranked = new List<WorkspaceSemanticMatch>(documents.Count);
        for (var i = 0; i < documents.Count; i++)
        {
            if (!byIndex.TryGetValue(i + 1, out var docVector) || docVector.Length != queryVector.Length)
                continue;

            var score = ComputeCosineSimilarity(queryVector, docVector);
            var doc = documents[i];
            ranked.Add(new WorkspaceSemanticMatch(doc.DocumentId, doc.Title, doc.Kind, score));
        }

        ranked.Sort(static (left, right) =>
        {
            var cmp = right.Score.CompareTo(left.Score);
            return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(left.DocumentId, right.DocumentId);
        });

        var count = Math.Min(maxResults, ranked.Count);
        var top = ImmutableArray.CreateBuilder<WorkspaceSemanticMatch>(count);
        for (var i = 0; i < count; i++)
            top.Add(ranked[i]);

        return new WorkspaceSemanticSearchResult(
            Succeeded: true,
            Matches: top.ToImmutable(),
            Dimensions: response.Dimensions,
            ExecutedBackend: response.ExecutedBackend,
            SafetyDecision: response.SafetyDecision);
    }

    /// <summary>
    /// Drafts or summarizes Aquavelle workspace/catalog/document content using <see cref="ConsentedUnifiedAiClient"/>.
    /// Defaults strictly to offline <c>Ava Core</c>; cloud escalation requires explicit opt-in under linked consent.
    /// </summary>
    public async Task<WorkspaceDraftResult> DraftDocumentSummaryAsync(
        string title,
        string body,
        string? instruction = null,
        bool allowOptInCloudEscalation = false,
        string? explicitCloudModelId = null,
        string? explicitCloudProviderId = null,
        string? workspaceId = null,
        CancellationToken ct = default,
        AiLanguageTrack? languageTrack = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentException.ThrowIfNullOrWhiteSpace(body);
        ct.ThrowIfCancellationRequested();

        var routing = BuildRoutingPolicy(
            allowOptInCloudEscalation,
            explicitCloudModelId ?? "gpt-default",
            explicitCloudProviderId,
            languageTrack);

        var prompt = string.IsNullOrWhiteSpace(instruction)
            ? $"Summarize Aquavelle workspace item '{title.Trim()}':\n{body.Trim()}"
            : $"{instruction.Trim()}\n\nTitle: {title.Trim()}\nContent:\n{body.Trim()}";

        var messages = ImmutableArray.Create(
            new AiChatMessage(
                AiChatRole.System,
                "You assist Aquavelle users with field notes, plant/garden catalog entries, and workspace documents concisely and accurately."),
            new AiChatMessage(AiChatRole.User, prompt));

        var result = await _client.CompleteChatAsync(
            new AiChatRequest(
                Messages: messages,
                Routing: routing,
                WorkspaceId: workspaceId),
            ct).ConfigureAwait(false);

        return new WorkspaceDraftResult(
            Succeeded: result.Succeeded,
            DraftText: result.Content,
            ExecutedBackend: result.ExecutedBackend,
            ModelProvenance: result.ModelProvenance,
            SafetyDecision: result.SafetyDecision,
            ErrorCode: result.ErrorCode,
            ErrorMessage: result.ErrorMessage);
    }

    /// <summary>
    /// Dispatches an <c>Ava Core</c> vision/OCR specialist task (e.g., botanical specimen image or label OCR inspection).
    /// </summary>
    public Task<ConsentedAiUnaryResult> AnalyzeVisionOrOcrAsync(
        string prompt,
        bool allowOptInCloudEscalation = false,
        AvaHardwareBudgetHint? hardwareBudget = null,
        CancellationToken ct = default,
        AiLanguageTrack? languageTrack = null,
        AiHardwareTier? hardwareTier = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prompt);
        var policy = BuildRoutingPolicy(allowOptInCloudEscalation, "gpt-vision", explicitCloudProviderId: null, languageTrack: languageTrack, hardwareTier: hardwareTier);
        return _client.DispatchSpecialistAsync(
            new AvaSpecialistDispatchRequest(
                Category: "vision",
                Prompt: prompt,
                Routing: policy,
                AirGapped: !allowOptInCloudEscalation,
                HardwareBudget: hardwareBudget,
                LanguageTrack: languageTrack,
                HardwareTier: hardwareTier),
            ct);
    }

    /// <summary>
    /// Dispatches an <c>Ava Core</c> tabular/structured-data specialist task (e.g., soil moisture/pH or harvest logs).
    /// </summary>
    public Task<ConsentedAiUnaryResult> AnalyzeTabularDataAsync(
        string prompt,
        bool allowOptInCloudEscalation = false,
        AvaHardwareBudgetHint? hardwareBudget = null,
        CancellationToken ct = default,
        AiLanguageTrack? languageTrack = null,
        AiHardwareTier? hardwareTier = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prompt);
        var policy = BuildRoutingPolicy(allowOptInCloudEscalation, "gpt-tabular", explicitCloudProviderId: null, languageTrack: languageTrack, hardwareTier: hardwareTier);
        return _client.DispatchSpecialistAsync(
            new AvaSpecialistDispatchRequest(
                Category: "tabular",
                Prompt: prompt,
                Routing: policy,
                AirGapped: !allowOptInCloudEscalation,
                HardwareBudget: hardwareBudget,
                LanguageTrack: languageTrack,
                HardwareTier: hardwareTier),
            ct);
    }

    /// <summary>
    /// Dispatches a Layer-27 composite multi-step pipeline inside the active <c>Ava Core</c> runtime.
    /// </summary>
    public Task<ConsentedAiUnaryResult> RunWorkspaceCompositeAsync(
        string compositeId,
        string input,
        bool allowOptInCloudEscalation = false,
        AvaHardwareBudgetHint? hardwareBudget = null,
        CancellationToken ct = default,
        AiLanguageTrack? languageTrack = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(compositeId);
        ArgumentException.ThrowIfNullOrWhiteSpace(input);
        var policy = BuildRoutingPolicy(allowOptInCloudEscalation, "gpt-composite", explicitCloudProviderId: null, languageTrack: languageTrack);
        return _client.DispatchCompositeAsync(
            new AvaCompositeDispatchRequest(
                CompositeId: compositeId,
                Input: input,
                Routing: policy,
                AirGapped: !allowOptInCloudEscalation,
                HardwareBudget: hardwareBudget,
                LanguageTrack: languageTrack),
            ct);
    }

    private static AiRoutingPolicy BuildRoutingPolicy(
        bool allowOptInCloudEscalation,
        string defaultExplicitCloudModelId,
        string? explicitCloudProviderId,
        AiLanguageTrack? languageTrack = null,
        AiHardwareTier? hardwareTier = null)
    {
        AiRoutingPolicy.ValidateOptionalLanguageTrack(languageTrack, nameof(languageTrack));
        AiRoutingPolicy.ValidateOptionalHardwareTier(hardwareTier, nameof(hardwareTier));

        AiRoutingPolicy basePolicy;
        if (!allowOptInCloudEscalation)
            basePolicy = AiRoutingPolicy.OfflineOnlyDefault;
        else if (!string.IsNullOrWhiteSpace(explicitCloudProviderId))
        {
            basePolicy = AiRoutingPolicy.ForExplicitModel(
                defaultExplicitCloudModelId,
                explicitCloudProviderId,
                allowCloudEgress: true,
                requireSystem1PiiGuard: true);
        }
        else
        {
            basePolicy = AiRoutingPolicy.HybridWithPiiGuardDefault(allowCloudEgress: true);
        }

        if (languageTrack is null && hardwareTier is null)
            return basePolicy;

        return basePolicy with
        {
            LanguageTrack = languageTrack ?? basePolicy.LanguageTrack,
            HardwareTier = hardwareTier ?? basePolicy.HardwareTier,
        };
    }

    private static string FormatDocumentForEmbedding(WorkspaceIndexedDocument doc)
    {
        var kindPrefix = string.IsNullOrWhiteSpace(doc.Kind) ? string.Empty : $"[{doc.Kind.Trim()}] ";
        return $"{kindPrefix}{doc.Title.Trim()}\n{doc.Content.Trim()}";
    }

    private static float ComputeCosineSimilarity(ImmutableArray<float> a, ImmutableArray<float> b)
    {
        double dot = 0;
        double normA = 0;
        double normB = 0;

        for (var i = 0; i < a.Length; i++)
        {
            double av = a[i];
            double bv = b[i];
            dot += av * bv;
            normA += av * av;
            normB += bv * bv;
        }

        if (normA <= 0 || normB <= 0)
            return 0f;

        return (float)(dot / (Math.Sqrt(normA) * Math.Sqrt(normB)));
    }
}
