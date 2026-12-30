// SPDX-License-Identifier: MPL-2.0
using System.Text.Json;
using System.Text.Json.Nodes;
using Aquavelle.UI.Features.Connected;

namespace Aquavelle.UI.Features.Discovery;

public partial class DiscoveryViewModel
{
    public override JsonObject CaptureDraft()
    {
        var draft = new JsonObject { ["version"] = 1 };
        draft["ProductName"] = ProductName; draft["ScientificName"] = ScientificName; draft["RegulatoryIdentifier"] = RegulatoryIdentifier;
        draft["ProofKind"] = ProofKind; draft["ProofDescription"] = ProofDescription; draft["ProofObservedUtc"] = ProofObservedUtc; draft["ProofExpiresUtc"] = ProofExpiresUtc;
        draft["proofRevision"] = _proofRevision;
        draft["listingProof"] = JsonSerializer.SerializeToNode(ListingProof.ToArray(), DraftJsonContext.Default.ListingEvidenceInputArray);
        draft["eligibility"] = JsonSerializer.SerializeToNode(Eligibility, DraftJsonContext.Default.ListingEligibilityDto);
        draft["uploadedProof"] = JsonSerializer.SerializeToNode(UploadedProof, DraftJsonContext.Default.MediaDto);
        draft["Name"] = Name;
        draft["Description"] = Description;
        draft["PriceText"] = PriceText;
        draft["CountryCode"] = CountryCode;
        draft["Currency"] = Currency;
        draft["Tags"] = Tags;
        draft["Availability"] = Availability;
        draft["Region"] = Region;
        draft["Category"] = Category;
        draft["ExperienceType"] = ExperienceType;
        draft["WildlifePolicy"] = WildlifePolicy;
        draft["NoZooOrCaptiveEntertainment"] = NoZooOrCaptiveEntertainment;
        draft["Accessibility"] = Accessibility;
        draft["VisitorGuidance"] = VisitorGuidance;
        draft["EvidenceCriterion"] = EvidenceCriterion;
        draft["EvidenceDescription"] = EvidenceDescription;
        draft["EvidenceUrl"] = EvidenceUrl;
        draft["EvidenceLicense"] = EvidenceLicense;
        draft["EnquiryBody"] = EnquiryBody;
        draft["ReplyBody"] = ReplyBody;
        draft["editorId"] = _editingId?.ToString();
        draft["revision"] = _revision?.ToString();
        draft["isEditing"] = IsEditing; draft["saved"] = _saved;
        draft["snapshot"] = JsonSerializer.SerializeToNode(_editingPlace, DraftJsonContext.Default.PlaceDto);
        draft["evidence"] = JsonSerializer.SerializeToNode(DraftEvidence.ToArray(), DraftJsonContext.Default.PlaceEvidenceDtoArray);
        return draft;
    }
    public override void RestoreDraft(JsonObject draft)
    {
        var previousBorrow = _discoveryEditorBorrow; _discoveryEditorBorrow = new object();
        try
        {
            if (draft["version"]?.GetValue<int>() != 1) throw new InvalidDataException(Aquavelle.UI.Localization.AppText.Get("ui.this.private.draft.needs.a.newer.app.version"));
            // A valid restore replaces the active editor even when its original IDs and raw values match.
            ResetMarketEditorMemory(); ResetHavenEditorMemory();
            ProductName = draft["ProductName"]?.GetValue<string>() ?? ""; ScientificName = draft["ScientificName"]?.GetValue<string>() ?? ""; RegulatoryIdentifier = draft["RegulatoryIdentifier"]?.GetValue<string>() ?? "";
            ProofKind = draft["ProofKind"]?.GetValue<string>() ?? ""; ProofDescription = draft["ProofDescription"]?.GetValue<string>() ?? "";
            ProofObservedUtc = draft["ProofObservedUtc"]?.GetValue<string>() ?? ""; ProofExpiresUtc = draft["ProofExpiresUtc"]?.GetValue<string>() ?? "";
            _proofRevision = draft["proofRevision"]?.GetValue<long>();
            Eligibility = draft["eligibility"]?.Deserialize(DraftJsonContext.Default.ListingEligibilityDto);
            UploadedProof = draft["uploadedProof"]?.Deserialize(DraftJsonContext.Default.MediaDto);
            ListingProof.Clear(); foreach (var proof in draft["listingProof"]?.Deserialize(DraftJsonContext.Default.ListingEvidenceInputArray) ?? []) ListingProof.Add(proof);
            Name = draft["Name"]?.GetValue<string>() ?? "";
            Description = draft["Description"]?.GetValue<string>() ?? "";
            PriceText = draft["PriceText"]?.GetValue<string>() ?? "";
            CountryCode = draft["CountryCode"]?.GetValue<string>() ?? "";
            Currency = draft["Currency"]?.GetValue<string>() ?? "";
            Tags = draft["Tags"]?.GetValue<string>() ?? "";
            Availability = draft["Availability"]?.GetValue<string>() ?? "";
            Region = draft["Region"]?.GetValue<string>() ?? "";
            Category = draft["Category"]?.GetValue<string>() ?? "";
            ExperienceType = draft["ExperienceType"]?.GetValue<string>() ?? "";
            WildlifePolicy = draft["WildlifePolicy"]?.GetValue<string>() ?? "";
            NoZooOrCaptiveEntertainment = draft["NoZooOrCaptiveEntertainment"]?.GetValue<bool>() ?? false;
            Accessibility = draft["Accessibility"]?.GetValue<string>() ?? "";
            VisitorGuidance = draft["VisitorGuidance"]?.GetValue<string>() ?? "";
            EvidenceCriterion = draft["EvidenceCriterion"]?.GetValue<string>() ?? "";
            EvidenceDescription = draft["EvidenceDescription"]?.GetValue<string>() ?? "";
            EvidenceUrl = draft["EvidenceUrl"]?.GetValue<string>() ?? "";
            EvidenceLicense = draft["EvidenceLicense"]?.GetValue<string>() ?? "";
            EnquiryBody = draft["EnquiryBody"]?.GetValue<string>() ?? "";
            ReplyBody = draft["ReplyBody"]?.GetValue<string>() ?? "";
            _editingId = Guid.TryParse(draft["editorId"]?.GetValue<string>(), out var editorId) ? editorId : null;
            _revision = long.TryParse(draft["revision"]?.GetValue<string>(), out var revision) ? revision : null;
            IsEditing = draft["isEditing"]?.GetValue<bool>() ?? false; _saved = draft["saved"]?.GetValue<string>() ?? "";
            _editingPlace = draft["snapshot"]?.Deserialize(DraftJsonContext.Default.PlaceDto);
            DraftEvidence.Clear(); foreach (var item in draft["evidence"]?.Deserialize(DraftJsonContext.Default.PlaceEvidenceDtoArray) ?? []) DraftEvidence.Add(item);
            CaptureDiscoveryInput();
        }
        finally { _discoveryEditorBorrow = previousBorrow; }
    }
}
