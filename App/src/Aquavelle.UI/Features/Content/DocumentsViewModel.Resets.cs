// SPDX-License-Identifier: MPL-2.0
namespace Aquavelle.UI.Features.Content;

public partial class DocumentsViewModel
{
    // Exact original reset-vs-retained field policies. No current list is cleared in place.
    private EditorPresentation PrepareNewEditor(EditorPresentation entry)
    {
        var language = _locale.Preferences.ContentLanguage;
        var value = entry with
        {
            EditorGeneration = checked(entry.EditorGeneration + 1), IsSecondaryDetailsExpanded = false, IsCorrection = false,
            EditingId = null, Revision = null, EditingSnapshot = null, SourceRetrieved = DateTimeOffset.UtcNow,
            LinkedProjectId = null, LinkedProject = null, TaxonMappings = new Aquavelle.UI.Platform.ReentrantObservableCollection<Aquavelle.Platform.Contracts.TaxonMappingDto>(),
            SourceAuthor = "", SourceIdentifier = "", SourceVersion = "", SourceExternalVersion = "",
            SourceRightsUrl = "", SourcePublicationDate = "", Season = "", Environment = "", Scale = "", Setting = "",
            SourceCorrectionStatus = "current", Title = "", Summary = "", Body = "", Tags = "",
            SourceUrl = "", SourceTitle = "", SourceLicense = "", ResearchMethod = "", EvidenceKind = "",
            Applicability = "", Doi = "", KnowledgeTopic = "", ScientificName = "", Synonyms = "", Region = "",
            ChangeNote = "", ResearchRetracted = false, StepMedia = null, StepTitle = "", StepInstructions = "",
            MappingSource = "", MappingDataset = "", MappingVersion = "", MappingTaxonId = "", MappingUrl = "",
            UploadedMedia = new Aquavelle.UI.Platform.ReentrantObservableCollection<Aquavelle.Platform.Contracts.MediaDto>(), TutorialSteps = new TutorialStepCollection(), Visibility = "private",
            Language = language, SourceLanguage = language,
            IsEditing = true
        };
        return value with { SavedEditor = EditorFingerprint(value) };
    }
    private static EditorPresentation PrepareDiscardedEditor(EditorPresentation entry) => entry with
    {
        EditorGeneration = checked(entry.EditorGeneration + 1), IsSecondaryDetailsExpanded = false, IsCorrection = false, IsEditing = false, EditingId = null,
        Title = "", Summary = "", Body = "", StepTitle = "", StepInstructions = "", MappingSource = "", MappingDataset = "",
        MappingVersion = "", MappingTaxonId = "", MappingUrl = "", StepMedia = null, SelectedStep = null,
        UploadedMedia = new Aquavelle.UI.Platform.ReentrantObservableCollection<Aquavelle.Platform.Contracts.MediaDto>(), TutorialSteps = new TutorialStepCollection(), TaxonMappings = new Aquavelle.UI.Platform.ReentrantObservableCollection<Aquavelle.Platform.Contracts.TaxonMappingDto>()
    };
    // DraftCollections is the single complete Changed handover. Changed field names
    // preserve the original setter order for precommit notifications after that sentinel.
    private static readonly string[] NewEditorResetProperties =
    [
        nameof(DraftCollections), nameof(IsCorrection), nameof(LinkedProject), nameof(TaxonMappings),
        nameof(Setting), nameof(Scale), nameof(Environment), nameof(Season), nameof(SourcePublicationDate),
        nameof(SourceRightsUrl), nameof(SourceExternalVersion), nameof(SourceVersion), nameof(SourceIdentifier), nameof(SourceAuthor),
        nameof(SourceCorrectionStatus), nameof(SourceLicense), nameof(SourceTitle), nameof(SourceUrl), nameof(Tags),
        nameof(Body), nameof(Summary), nameof(Title), nameof(ChangeNote), nameof(Region), nameof(Synonyms), nameof(ScientificName),
        nameof(KnowledgeTopic), nameof(Doi), nameof(Applicability), nameof(EvidenceKind), nameof(ResearchMethod),
        nameof(ResearchRetracted), nameof(StepMedia), nameof(MappingUrl), nameof(MappingTaxonId), nameof(MappingVersion),
        nameof(MappingDataset), nameof(MappingSource), nameof(StepInstructions), nameof(StepTitle),
        nameof(UploadedMedia), nameof(TutorialSteps), nameof(Visibility), nameof(SourceLanguage), nameof(Language), nameof(IsEditing), nameof(IsSecondaryDetailsExpanded)
    ];
    private static readonly string[] DiscardEditorResetProperties =
    [
        nameof(DraftCollections), nameof(IsCorrection), nameof(IsEditing), nameof(StepInstructions), nameof(StepTitle),
        nameof(Body), nameof(Summary), nameof(Title), nameof(MappingUrl), nameof(MappingTaxonId), nameof(MappingVersion),
        nameof(MappingDataset), nameof(MappingSource), nameof(StepMedia), nameof(SelectedStep),
        nameof(UploadedMedia), nameof(TutorialSteps), nameof(TaxonMappings), nameof(IsSecondaryDetailsExpanded)
    ];
}
