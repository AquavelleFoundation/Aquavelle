// SPDX-License-Identifier: MPL-2.0
using System.Text.Json;
using System.Text.Json.Nodes;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Localization;

namespace Aquavelle.UI.Features.Assistant;

public partial class ConnectedAssistantViewModel
{
    public override JsonObject CaptureDraft()
    {
        var draft = new JsonObject { ["version"] = 1 };
        draft["Prompt"] = Prompt;
        draft["IntegrationName"] = IntegrationName;
        draft["AllowedEntities"] = AllowedEntities;
        draft["IntegrationKind"] = IntegrationKind;
        draft["conversation"] = _conversationId?.ToString();
        draft["run"] = _runId?.ToString(); draft["needsRecovery"] = NeedsRecovery;
        draft["media"] = JsonSerializer.SerializeToNode(Attachments.ToArray(), DraftJsonContext.Default.MediaDtoArray);
        return draft;
    }
    public override void RestoreDraft(JsonObject draft)
    {
        if (draft["version"]?.GetValue<int>() != 1) throw new InvalidDataException(Aquavelle.UI.Localization.AppText.Get("ui.this.private.draft.needs.a.newer.app.version"));
        _editorGeneration++;
        Prompt = draft["Prompt"]?.GetValue<string>() ?? "";
        IntegrationName = draft["IntegrationName"]?.GetValue<string>() ?? "";
        AllowedEntities = draft["AllowedEntities"]?.GetValue<string>() ?? "";
        IntegrationKind = draft["IntegrationKind"]?.GetValue<string>() ?? "home-assistant";
        _conversationId = Guid.TryParse(draft["conversation"]?.GetValue<string>(), out var id) ? id : null;
        _runId = Guid.TryParse(draft["run"]?.GetValue<string>(), out var runId) ? runId : null;
        NeedsRecovery = draft["needsRecovery"]?.GetValue<bool>() ?? false;
        if (NeedsRecovery) Status = AppText.Get("ui.assistant.recovery.required");
        Attachments.Clear(); foreach (var item in draft["media"]?.Deserialize(DraftJsonContext.Default.MediaDtoArray) ?? []) Attachments.Add(item);
        CaptureRawInput();
    }
}
