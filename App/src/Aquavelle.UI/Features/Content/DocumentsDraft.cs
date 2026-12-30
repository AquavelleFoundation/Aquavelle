// SPDX-License-Identifier: MPL-2.0
using System.Text.Json;
using System.Text.Json.Nodes;
using Aquavelle.UI.Features.Connected;

namespace Aquavelle.UI.Features.Content;

public partial class DocumentsViewModel
{
    public override JsonObject CaptureDraft()
    {
        var draft = new JsonObject { ["version"] = 1 };
        draft["Kind"] = Kind;
        draft["Title"] = Title;
        draft["Summary"] = Summary;
        draft["Body"] = Body;
        draft["Language"] = Language;
        draft["Tags"] = Tags;
        draft["Visibility"] = Visibility;
        draft["SourceUrl"] = SourceUrl;
        draft["SourceTitle"] = SourceTitle;
        draft["SourceLicense"] = SourceLicense;
        draft["ResearchMethod"] = ResearchMethod;
        draft["ResearchRetracted"] = ResearchRetracted; draft["KnowledgeTopic"] = KnowledgeTopic;
        draft["EvidenceKind"] = EvidenceKind;
        draft["Applicability"] = Applicability;
        draft["Doi"] = Doi;
        draft["InventionStage"] = InventionStage;
        draft["ScientificName"] = ScientificName;
        draft["Synonyms"] = Synonyms;
        draft["Region"] = Region;
        draft["ChangeNote"] = ChangeNote;
        draft["StepTitle"] = StepTitle;
        draft["StepInstructions"] = StepInstructions;
        draft["TranslationLanguage"] = TranslationLanguage;
        draft["TranslationBody"] = TranslationBody;
        draft["SourceAuthor"] = SourceAuthor;
        draft["SourceIdentifier"] = SourceIdentifier;
        draft["SourceVersion"] = SourceVersion;
        draft["SourceExternalVersion"] = SourceExternalVersion;
        draft["SourceLanguage"] = SourceLanguage;
        draft["SourceRightsUrl"] = SourceRightsUrl;
        draft["SourcePublicationDate"] = SourcePublicationDate;
        draft["SourceCorrectionStatus"] = SourceCorrectionStatus;
        draft["Season"] = Season;
        draft["Environment"] = Environment;
        draft["Scale"] = Scale;
        draft["Setting"] = Setting;
        draft["TranslationTitle"] = TranslationTitle;
        draft["TranslationSummary"] = TranslationSummary;
        draft["MappingSource"] = MappingSource;
        draft["MappingDataset"] = MappingDataset;
        draft["MappingVersion"] = MappingVersion;
        draft["MappingTaxonId"] = MappingTaxonId;
        draft["MappingUrl"] = MappingUrl;
        draft["linkedProjectId"] = _linkedProjectId?.ToString();
        draft["mappings"] = JsonSerializer.SerializeToNode(TaxonMappings.ToArray(), DraftJsonContext.Default.TaxonMappingDtoArray);
        draft["editorId"] = _editingId?.ToString();
        draft["revision"] = _revision?.ToString();
        draft["isCorrection"] = IsCorrection;
        draft["isEditing"] = IsEditing; draft["saved"] = _savedEditor;
        draft["snapshot"] = JsonSerializer.SerializeToNode(_editingSnapshot, DraftJsonContext.Default.ContentDocumentDto);
        draft["media"] = JsonSerializer.SerializeToNode(UploadedMedia.ToArray(), DraftJsonContext.Default.MediaDtoArray);
        draft["steps"] = JsonSerializer.SerializeToNode(TutorialSteps.ToArray(), DraftJsonContext.Default.TutorialStepDtoArray);
        draft["stepMediaId"] = StepMedia?.Id.ToString();
        draft["sourceRetrieved"] = _sourceRetrieved.ToString("O");
        return draft;
    }
    public override void RestoreDraft(JsonObject draft)
    {
        var prior = _contentEditorBorrow; _contentEditorBorrow = new object();
        try { RestoreContentDraftCore(draft); }
        finally { _contentEditorBorrow = prior; }
    }
    private void RestoreContentDraftCore(JsonObject draft)
    {
        if (draft["version"]?.GetValue<int>() != 1) throw new InvalidDataException(Aquavelle.UI.Localization.AppText.Get("ui.this.private.draft.needs.a.newer.app.version"));
        // A valid same-owner restore replaces the editor, even when its ID and text return to old values.
        _editorGeneration++;
        Kind = draft["Kind"]?.GetValue<string>() ?? "";
        Title = draft["Title"]?.GetValue<string>() ?? "";
        Summary = draft["Summary"]?.GetValue<string>() ?? "";
        Body = draft["Body"]?.GetValue<string>() ?? "";
        Language = draft["Language"]?.GetValue<string>() ?? "";
        Tags = draft["Tags"]?.GetValue<string>() ?? "";
        Visibility = draft["Visibility"]?.GetValue<string>() ?? "";
        SourceUrl = draft["SourceUrl"]?.GetValue<string>() ?? "";
        SourceTitle = draft["SourceTitle"]?.GetValue<string>() ?? "";
        SourceLicense = draft["SourceLicense"]?.GetValue<string>() ?? "";
        ResearchMethod = draft["ResearchMethod"]?.GetValue<string>() ?? "";
        ResearchRetracted = draft["ResearchRetracted"]?.GetValue<bool>() ?? false; KnowledgeTopic = draft["KnowledgeTopic"]?.GetValue<string>() ?? "";
        EvidenceKind = draft["EvidenceKind"]?.GetValue<string>() ?? "";
        Applicability = draft["Applicability"]?.GetValue<string>() ?? "";
        Doi = draft["Doi"]?.GetValue<string>() ?? "";
        InventionStage = draft["InventionStage"]?.GetValue<string>() ?? "";
        ScientificName = draft["ScientificName"]?.GetValue<string>() ?? "";
        Synonyms = draft["Synonyms"]?.GetValue<string>() ?? "";
        Region = draft["Region"]?.GetValue<string>() ?? "";
        ChangeNote = draft["ChangeNote"]?.GetValue<string>() ?? "";
        StepTitle = draft["StepTitle"]?.GetValue<string>() ?? "";
        StepInstructions = draft["StepInstructions"]?.GetValue<string>() ?? "";
        TranslationLanguage = draft["TranslationLanguage"]?.GetValue<string>() ?? "";
        TranslationBody = draft["TranslationBody"]?.GetValue<string>() ?? "";
        SourceAuthor = draft["SourceAuthor"]?.GetValue<string>() ?? "";
        SourceIdentifier = draft["SourceIdentifier"]?.GetValue<string>() ?? "";
        SourceVersion = draft["SourceVersion"]?.GetValue<string>() ?? "";
        SourceExternalVersion = draft["SourceExternalVersion"]?.GetValue<string>() ?? "";
        SourceLanguage = draft["SourceLanguage"]?.GetValue<string>() ?? Language;
        SourceRightsUrl = draft["SourceRightsUrl"]?.GetValue<string>() ?? "";
        SourcePublicationDate = draft["SourcePublicationDate"]?.GetValue<string>() ?? "";
        SourceCorrectionStatus = draft["SourceCorrectionStatus"]?.GetValue<string>() ?? "current";
        Season = draft["Season"]?.GetValue<string>() ?? "";
        Environment = draft["Environment"]?.GetValue<string>() ?? "";
        Scale = draft["Scale"]?.GetValue<string>() ?? "";
        Setting = draft["Setting"]?.GetValue<string>() ?? "";
        TranslationTitle = draft["TranslationTitle"]?.GetValue<string>() ?? "";
        TranslationSummary = draft["TranslationSummary"]?.GetValue<string>() ?? "";
        MappingSource = draft["MappingSource"]?.GetValue<string>() ?? "";
        MappingDataset = draft["MappingDataset"]?.GetValue<string>() ?? "";
        MappingVersion = draft["MappingVersion"]?.GetValue<string>() ?? "";
        MappingTaxonId = draft["MappingTaxonId"]?.GetValue<string>() ?? "";
        MappingUrl = draft["MappingUrl"]?.GetValue<string>() ?? "";
        _linkedProjectId = Guid.TryParse(draft["linkedProjectId"]?.GetValue<string>(), out var projectId) ? projectId : null;
        TaxonMappings.Clear(); foreach (var item in draft["mappings"]?.Deserialize(DraftJsonContext.Default.TaxonMappingDtoArray) ?? []) TaxonMappings.Add(item);
        _editingId = Guid.TryParse(draft["editorId"]?.GetValue<string>(), out var editorId) ? editorId : null;
        _revision = long.TryParse(draft["revision"]?.GetValue<string>(), out var revision) ? revision : null;
        IsCorrection = draft["isCorrection"]?.GetValue<bool>() ?? false;
        IsEditing = draft["isEditing"]?.GetValue<bool>() ?? false; _savedEditor = draft["saved"]?.GetValue<string>() ?? "";
        _editingSnapshot = draft["snapshot"]?.Deserialize(DraftJsonContext.Default.ContentDocumentDto);
        UploadedMedia.Clear(); foreach (var item in draft["media"]?.Deserialize(DraftJsonContext.Default.MediaDtoArray) ?? []) UploadedMedia.Add(item);
        TutorialSteps.Clear(); foreach (var item in draft["steps"]?.Deserialize(DraftJsonContext.Default.TutorialStepDtoArray) ?? []) TutorialSteps.Add(item);
        StepMedia = Guid.TryParse(draft["stepMediaId"]?.GetValue<string>(), out var stepMediaId) ? UploadedMedia.FirstOrDefault(item => item.Id == stepMediaId) : null;
        if (DateTimeOffset.TryParse(draft["sourceRetrieved"]?.GetValue<string>(), out var retrieved)) _sourceRetrieved = retrieved;
        CaptureRawInput();
        NotifyEditorDerived(nameof(IsSecondaryDetailsExpanded));
    }
}
