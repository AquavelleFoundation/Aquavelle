// SPDX-License-Identifier: MPL-2.0
using Avalonia.Headless.XUnit;
using System.ComponentModel;
using System.Net;
using System.Text.Json;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Content;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Recovery;
using Innvt.Framework.Abstractions.Recovery;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Features.Connected;

// Synthetic managed inputs/transport only. No native, conditional-store checkpoint,
// persistent raw recovery, full provider retirement or actual Server commit proof.
public sealed partial class CloudSessionTests
{
    private DocumentsViewModel ContentMemoryEditor(CloudSessionViewModel session, ActionReviewViewModel review, string kind) =>
        new(session, review, new AppLocaleService(Path.Combine(_directory, "content-raw-" + Guid.NewGuid().ToString("N") + ".json")),
            new NoFiles(), new NoPlayback(), [kind]);
    private static ContentDocumentDto ContentMemoryResponse(DocumentInput input, Guid owner, Guid? id = null, long revision = 1) => new()
    {
        Id = id ?? Guid.NewGuid(), Revision = revision, OwnerProfileId = owner, Kind = input.Kind,
        Title = input.Title, Summary = input.Summary, Body = input.Body, Language = input.Language,
        Tags = input.Tags, Visibility = input.Visibility, Status = "draft", Sources = input.Sources,
        Research = input.Research, Showcase = input.Showcase, Knowledge = input.Knowledge
    };
    private static ContentDocumentDto ContentMemoryKnowledgeBasis() => new()
    {
        Id = Guid.NewGuid(), Revision = 7, OwnerProfileId = Guid.NewGuid(), Kind = "knowledge", Status = "published",
        Visibility = "public", PublishedAtUtc = DateTimeOffset.UtcNow, Title = "Mint", Summary = "Original",
        Body = "Original evidence", Language = "en",
        Sources = [new() { Url = "https://example.org/original", Title = "Original reference", License = "CC0" }],
        Knowledge = new("species", "Mentha", [], "India", "", "", "", "", "", [])
    };
    private static KnowledgeCorrectionProposalDto ContentMemoryProposal(ContentDocumentDto basis, KnowledgeCorrectionInput input) =>
        new(Guid.NewGuid(), basis.Id, basis.Revision, input, true, new("Contributor", true, null), "proposed", 1,
            new('a', 64), DateTimeOffset.UtcNow, null, "", null);

    private static Innvt.Framework.Core.Recovery.FormRecoverySession<ContentEditorRawForm>.OwnedInputStamp ContentStamp(Innvt.Framework.Core.Recovery.FormRecoverySession<ContentEditorRawForm> recovery)
    { Assert.True(recovery.TryGetOwnedInputStamp(out var stamp)); return stamp!; }
    private static void ReadContentCurrent(DocumentsViewModel editor, Innvt.Framework.Core.Recovery.FormRecoverySession<ContentEditorRawForm> recovery,
        Action<Innvt.Framework.Abstractions.Recovery.FormRecoverySnapshot<ContentEditorRawForm>> assertion)
    {
        var reader = new object(); Assert.True(recovery.TryBorrowCurrentSnapshot(editor, reader, out var borrow));
        try { assertion(borrow!.Snapshot); }
        catch (Exception error)
        {
            try { recovery.RecordSnapshotBorrowFailure(borrow!, reader, error); }
            catch (Exception report) { throw new AggregateException(error, report); }
            throw;
        }
        Assert.True(recovery.TryReturnSnapshotBorrow(borrow!, editor, reader));
    }
    private static DocumentsViewModel.ContentInputValues ContentCurrentValues(DocumentsViewModel editor,
        Innvt.Framework.Core.Recovery.FormRecoverySession<ContentEditorRawForm>? recovery = null)
    {
        DocumentsViewModel.ContentInputValues? values = null;
        ReadContentCurrent(editor, recovery ?? editor.FormRecovery, snapshot => values = new(snapshot.ImmutablePayload.ImmutableRawInput));
        return values!;
    }
    private static void AssertLiveContentMedia(MediaDto expected, DocumentsViewModel.ContentMediaValues actual)
    {
        Assert.Equal(expected.Id, actual.Id); Assert.Equal(expected.Revision, actual.Revision); Assert.Equal(expected.FileName, actual.FileName);
        Assert.Equal(expected.ContentType, actual.ContentType); Assert.Equal(expected.SizeBytes, actual.SizeBytes); Assert.Equal(expected.Url, actual.Url);
        Assert.Equal(expected.Status, actual.Status); Assert.Equal(expected.PosterUrl, actual.PosterUrl);
        Assert.Equal(expected.Renditions, actual.Renditions); Assert.Equal(expected.Captions, actual.Captions);
    }
    private static void AssertContentValues(DocumentsViewModel.ContentInputValues a, DocumentsViewModel.ContentInputValues b)
    {
        Assert.Equal(a.Fields, b.Fields); Assert.Equal(a.Fields.SourceRetrievedAtUtc.Ticks, b.Fields.SourceRetrievedAtUtc.Ticks);
        Assert.Equal(a.Fields.SourceRetrievedAtUtc.Offset, b.Fields.SourceRetrievedAtUtc.Offset);
        Assert.Equal(a.TutorialSteps, b.TutorialSteps); Assert.Equal(a.TaxonMappings, b.TaxonMappings); Assert.Equal(a.ExistingSources.Count, b.ExistingSources.Count);
        for (var i = 0; i < a.ExistingSources.Count; i++)
        {
            Assert.Equal(a.ExistingSources[i], b.ExistingSources[i]);
            Assert.Equal(a.ExistingSources[i].RetrievedAtUtc?.Ticks, b.ExistingSources[i].RetrievedAtUtc?.Ticks);
            Assert.Equal(a.ExistingSources[i].RetrievedAtUtc?.Offset, b.ExistingSources[i].RetrievedAtUtc?.Offset);
        }
        void Media(DocumentsViewModel.ContentMediaValues? x, DocumentsViewModel.ContentMediaValues? y)
        {
            if (x is null) { Assert.Null(y); return; }
            Assert.NotNull(y); Assert.Equal(x.Id, y.Id); Assert.Equal(x.Revision, y.Revision); Assert.Equal(x.FileName, y.FileName);
            Assert.Equal(x.ContentType, y.ContentType); Assert.Equal(x.SizeBytes, y.SizeBytes); Assert.Equal(x.Url, y.Url);
            Assert.Equal(x.Status, y.Status); Assert.Equal(x.PosterUrl, y.PosterUrl); Assert.Equal(x.Renditions, y.Renditions); Assert.Equal(x.Captions, y.Captions);
        }
        Assert.Equal(a.UploadedMedia.Count, b.UploadedMedia.Count);
        for (var i = 0; i < a.UploadedMedia.Count; i++) Media(a.UploadedMedia[i], b.UploadedMedia[i]);
        Media(a.PendingStepMedia, b.PendingStepMedia);
    }
    private static void AssertContentCapturedValues(DocumentsViewModel editor, DocumentsViewModel.ContentEditorSubmission work)
    {
        Assert.True(work.CapturePrefix.InputReadReturned); Assert.Null(work.CapturePrefix.InputReadBorrow);
        var reader = new object(); var recovery = work.OriginalRecovery;
        Assert.True(recovery.TryBorrowCapturedSnapshot(work.Frame!, editor, reader, out var borrow));
        try
        {
            var raw = borrow!.Snapshot.ImmutablePayload.ImmutableRawInput;
            Assert.Equal(work.CapturePrefix.InputStamp!.InputVersion, borrow.Snapshot.InputVersion);
            AssertContentValues(work.SubmittedValues!, new(raw)); Assert.NotSame(raw.Fields, work.SubmittedValues!.Fields);
            Assert.NotSame(raw.UploadedMedia, work.SubmittedValues.UploadedMedia); Assert.NotSame(raw.TutorialSteps, work.SubmittedValues.TutorialSteps);
            Assert.NotSame(raw.TaxonMappings, work.SubmittedValues.TaxonMappings); Assert.NotSame(raw.ExistingSources, work.SubmittedValues.ExistingSources);
            for (var i = 0; i < raw.UploadedMedia.Count; i++)
            {
                var a = raw.UploadedMedia[i]; var b = work.SubmittedValues.UploadedMedia[i];
                Assert.NotSame(a, b); Assert.NotSame(a.Renditions, b.Renditions); Assert.NotSame(a.Captions, b.Captions);
                for (var j = 0; j < a.Renditions.Count; j++) Assert.NotSame(a.Renditions[j], b.Renditions[j]);
                for (var j = 0; j < a.Captions.Count; j++) Assert.NotSame(a.Captions[j], b.Captions[j]);
            }
            if (raw.PendingStepMedia is not null)
            {
                Assert.NotSame(raw.PendingStepMedia, work.SubmittedValues.PendingStepMedia);
                Assert.NotSame(raw.PendingStepMedia.Renditions, work.SubmittedValues.PendingStepMedia!.Renditions); Assert.NotSame(raw.PendingStepMedia.Captions, work.SubmittedValues.PendingStepMedia.Captions);
                for (var i = 0; i < raw.PendingStepMedia.Renditions.Count; i++) Assert.NotSame(raw.PendingStepMedia.Renditions[i], work.SubmittedValues.PendingStepMedia.Renditions[i]);
                for (var i = 0; i < raw.PendingStepMedia.Captions.Count; i++) Assert.NotSame(raw.PendingStepMedia.Captions[i], work.SubmittedValues.PendingStepMedia.Captions[i]);
            }
            for (var i = 0; i < raw.TutorialSteps.Count; i++) Assert.NotSame(raw.TutorialSteps[i], work.SubmittedValues.TutorialSteps[i]);
            for (var i = 0; i < raw.TaxonMappings.Count; i++) Assert.NotSame(raw.TaxonMappings[i], work.SubmittedValues.TaxonMappings[i]);
            for (var i = 0; i < raw.ExistingSources.Count; i++) Assert.NotSame(raw.ExistingSources[i], work.SubmittedValues.ExistingSources[i]);
        }
        catch (Exception error)
        {
            try { recovery.RecordSnapshotBorrowFailure(borrow!, reader, error); }
            catch (Exception report) { throw new AggregateException(error, report); }
            throw;
        }
        Assert.True(recovery.TryReturnSnapshotBorrow(borrow!, editor, reader));
    }

    [Theory]
    [InlineData(null)] [InlineData("")] [InlineData("   ")] [InlineData(" raw\uD800\t ")]
    public void ContentRawModelRetainsUnparsedNullablePendingDetails(string? text)
    {
        var raw = new ContentEditorRawForm(new() { Title = text, Body = text, MappingTaxonId = text,
            StepInstructions = text, TranslationBody = text, InventionStage = "unsupported", IsEditing = true }, [], [], [], [], null);
        Assert.Same(text, raw.Fields.Title); Assert.Same(text, raw.Fields.Body);
        Assert.Same(text, raw.Fields.MappingTaxonId); Assert.Same(text, raw.Fields.StepInstructions);
        Assert.Same(text, raw.Fields.TranslationBody); Assert.Equal("unsupported", raw.Fields.InventionStage);
        Assert.Empty(raw.UploadedMedia); Assert.Empty(raw.TutorialSteps); Assert.Empty(raw.TaxonMappings);
    }
    [Fact]
    public void ContentRawCollectionCopiesRetainNestedMetadataAndOriginalOrder()
    {
        var rendition = new MediaRenditionDto("original", "https://example.org/video", "video/mp4", 100, 200, 50);
        var caption = new CaptionDto("en", "human", "https://example.org/caption", null) { Id = Guid.NewGuid(), SourceRevision = 4 };
        var media = new MediaDto { Id = Guid.NewGuid(), Revision = 4, ContentType = "video/mp4", Renditions = [rendition], Captions = [caption] };
        var step = new TutorialStepDto(3, "Title", "Instructions", media.Id);
        var mapping = new TaxonMappingDto("namespace", "dataset", "v1", "taxon", null);
        MediaDto[] mediaList = [media]; TutorialStepDto[] steps = [step]; TaxonMappingDto[] mappings = [mapping];
        SourceDto[] sources = [new() { Url = "https://example.org/source", Version = "exact-v1" }];
        var raw = new ContentEditorRawForm(new() { Body = "raw" }, mediaList, steps, mappings, sources, media);
        mediaList[0] = new(); media.Renditions[0] = rendition with { Url = "changed" };
        media.Captions[0] = caption with { SourceRevision = 99 }; steps[0] = step with { Title = "changed" };
        mappings[0] = mapping with { Version = "changed" }; sources[0] = new() { Version = "changed" };
        Assert.Equal(media.Id, raw.UploadedMedia[0].Id); Assert.Equal(rendition, raw.UploadedMedia[0].Renditions[0]);
        Assert.Equal(caption, raw.UploadedMedia[0].Captions[0]); Assert.Equal(caption, raw.PendingStepMedia!.Captions[0]);
        Assert.Equal(step, raw.TutorialSteps[0]); Assert.Equal(mapping, raw.TaxonMappings[0]);
        Assert.Equal("exact-v1", raw.ExistingSources[0].Version);
        Assert.Throws<NotSupportedException>(() => ((IList<CaptionDto>)raw.UploadedMedia[0].Captions)[0] = caption);
        Assert.Throws<NotSupportedException>(() => ((IList<TutorialStepDto>)raw.TutorialSteps)[0] = step);
    }
    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)]
    public void ContentRawBoundsRefuseWithoutTruncatingOriginalInput(int scenario)
    {
        var fields = new ContentEditorRawFields { Body = "original" };
        MediaDto[] media = [];
        if (scenario == 0) fields = fields with { Body = new('x', RawFormSnapshotLimits.MaximumFieldCodeUnits + 1) };
        if (scenario == 1) fields = fields with { Body = new('x', RawFormSnapshotLimits.MaximumFieldCodeUnits),
            Title = new('y', RawFormSnapshotLimits.MaximumFieldCodeUnits), Summary = "one more" };
        if (scenario == 2) media = Enumerable.Range(0, ContentEditorRawForm.MaximumCollectionItems + 1).Select(_ => new MediaDto()).ToArray();
        var originalBody = fields.Body; var originalMedia = media;
        Assert.Throws<ArgumentException>(() => new ContentEditorRawForm(fields, media, [], [], [], null));
        Assert.Same(originalBody, fields.Body); Assert.Same(originalMedia, media);
    }
    [AvaloniaFact]
    public async Task ContentLiveRawPrecedesBorrowedFieldAndCollectionObserversWithoutSending()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = ContentMemoryEditor(session, review, "showcase");
        editor.NewDocument(); var observed = false;
        editor.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(editor.StepTitle))
            { Assert.Equal("unfinished\uD800", ContentCurrentValues(editor).Fields.StepTitle); observed = true; }
        };
        editor.StepTitle = "unfinished\uD800";
        var step = new TutorialStepDto(1, "part", "instructions", null);
        editor.TutorialSteps.CollectionChanged += (_, _) => Assert.Equal(step, ContentCurrentValues(editor).TutorialSteps[0]);
        editor.TutorialSteps.Add(step);
        Assert.True(observed); Assert.True(editor.HasDraft); Assert.Null(editor.LastEditorSubmission);
        var recovery = editor.FormRecovery; Assert.True(recovery.TryReserveKeep("content-source-case", out var reservation)); var reader = new object();
        Assert.True(recovery.TryBorrowCapturedSnapshot(reservation!, editor, reader, out var borrowed));
        Assert.Equal(FormRecoveryCompletion.Refused, recovery.InspectOwned(reservation!, borrowed!).Disposition);
        Assert.True(recovery.TryReturnSnapshotBorrow(borrowed!, editor, reader)); Assert.False(editor.FormRecovery.HasCurrentCheckpoint);
        Assert.Equal(1, gateway.AccountRequests);
    }
    [AvaloniaTheory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)]
    public async Task DraftSubmittedBaselineAndOriginalTasksStaySeparateFromLaterEdits(int laterEdit)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = ContentMemoryEditor(session, review, "news");
        editor.NewDocument(); editor.Title = "Original title"; editor.Body = "original body";
        var started = PresentationSignal(); var release = PresentationSignal(); DocumentInput? input = null; ContentDocumentDto? returned = null;
        gateway.Route = (request, ct) => Send(request, ct);
        async Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken ct)
        {
            input = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.DocumentInput)!;
            started.TrySetResult(); await release.Task;
            returned = ContentMemoryResponse(input, session.CurrentProfile!.Id); return Response(returned, PlatformJsonContext.Default.ContentDocumentDto);
        }
        var full = editor.SaveDraftCommand.ExecuteAsync(null); await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var work = editor.LastEditorSubmission!;
        await WaitUntilAssignedAsync(() => work.OriginalSendTask is not null && work.OriginalRequestTask is not null && work.ActualFullTask is not null && work.Frame is not null && work.Frame.ActualFullTask is not null, full);
        var send = work.OriginalSendTask; var requestTask = work.OriginalRequestTask;
        Assert.Same(full, work.ActualFullTask); Assert.Same(full, work.Frame!.ActualFullTask);
        Assert.NotNull(send); Assert.NotSame(full, send); Assert.NotNull(requestTask); Assert.False(full.IsCompleted);
        if (laterEdit != 0) { editor.Body = "later body"; if (laterEdit == 2) editor.Body = "original body"; }
        release.TrySetResult(); await full;
        Assert.Equal("original body", input!.Body); Assert.True(work.SendReturnObserved); Assert.True(work.BaselineAdopted);
        var actualReturned = await (Task<ContentDocumentDto>)send!;
        Assert.Equal(returned!.Id, actualReturned.Id); Assert.Equal(returned.Revision, actualReturned.Revision);
        Assert.Equal(returned.Title, actualReturned.Title); Assert.Equal(returned.Body, actualReturned.Body);
        Assert.Same(actualReturned, work.ActualReturnedDto); Assert.Same(work.ActualReturnedDto, work.Frame.ActualReturnedValue);
        Assert.True(work.Frame.OriginalReturnObserved); Assert.Same(send, work.OriginalSendTask); Assert.Same(requestTask, work.OriginalRequestTask);
        Assert.Equal(laterEdit != 0, editor.HasDraft); Assert.Equal(laterEdit == 1 ? "later body" : "original body", editor.Body);
        Assert.Equal(returned!.Id.ToString(), editor.CaptureDraft()["editorId"]!.GetValue<string>());
        Assert.Equal(returned.Revision.ToString(), editor.CaptureDraft()["revision"]!.GetValue<string>());
        Assert.False(review.IsOpen); Assert.False(editor.FormRecovery.HasCurrentCheckpoint);
    }
    [AvaloniaFact]
    public async Task ContentRequestUsesDeepSubmittedCollectionsBeforeBusyObserverEdits()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = ContentMemoryEditor(session, review, "showcase");
        var media = new MediaDto { Id = Guid.NewGuid(), Revision = 2, ContentType = "video/mp4", Captions = [new("en", "human", "https://example.org/old", null)] };
        editor.NewDocument(); editor.Title = "Original"; editor.Body = "Original body"; editor.UploadedMedia.Add(media);
        editor.TutorialSteps.Add(new(1, "Original step", "Original instruction", media.Id));
        editor.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(editor.IsBusy) || !editor.IsBusy) return;
            Assert.NotNull(editor.LastEditorSubmission!.ActualFullTask); Assert.NotNull(editor.LastEditorSubmission.Frame!.ActualFullTask);
            editor.Title = "Later"; editor.UploadedMedia.Clear(); editor.TutorialSteps[0] = new(1, "Later step", "Later instruction", null);
            media.Captions[0] = media.Captions[0] with { Url = "https://example.org/later" };
        };
        DocumentInput? input = null;
        gateway.Route = (request, ct) => Send(request, ct);
        async Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken ct)
        {
            input = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.DocumentInput)!;
            return Response(ContentMemoryResponse(input, session.CurrentProfile!.Id), PlatformJsonContext.Default.ContentDocumentDto);
        }
        await editor.SaveDraftCommand.ExecuteAsync(null);
        var raw = editor.LastEditorSubmission!.SubmittedValues!;
        Assert.Equal("Original", input!.Title); Assert.Equal(media.Id, Assert.Single(input.MediaIds));
        Assert.Equal("Original step", Assert.Single(input.Showcase!.Steps).Title); Assert.Equal("video", input.Showcase.MediaKind);
        Assert.Equal("https://example.org/old", raw.UploadedMedia[0].Captions[0].Url);
        Assert.Equal("Later", editor.Title); Assert.Empty(editor.UploadedMedia); Assert.Equal("Later step", editor.TutorialSteps[0].Title); Assert.True(editor.HasDraft);
    }
    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task ContentBusyObserverCannotRebindOriginalSubmissionToReplacementActorOrEditor(bool replaceActor)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = ContentMemoryEditor(session, review, "news");
        editor.NewDocument(); editor.Body = "Original"; var sends = 0; var stable = editor.FormRecovery;
        gateway.Route = (_, _) => { sends++; return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent)); };
        editor.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(editor.IsBusy) || !editor.IsBusy) return;
            if (replaceActor) session.CurrentProfile = session.Profiles[1]; else editor.ClearPrivateContext();
        };
        await editor.SaveDraftCommand.ExecuteAsync(null);
        var work = editor.LastEditorSubmission!;
        Assert.Equal(0, sends); Assert.Null(work.OriginalSendTask); Assert.False(work.SendReturnObserved);
        Assert.IsType<OperationCanceledException>(work.FirstFailure); Assert.Same(work.FirstFailure, work.Frame!.FirstFailure);
        Assert.Same(editor, work.FirstFailureReceiver); Assert.False(work.BaselineAdopted);
        if (replaceActor) Assert.Same(stable, editor.FormRecovery); else Assert.NotSame(stable, editor.FormRecovery);
        Assert.True(editor.FormRecovery.TryGetOwnedInputStamp(out _)); Assert.Null(editor.ClosedSnapshotFailure);
        if (replaceActor) Assert.Same(session.Profiles[1], session.CurrentProfile); else Assert.False(editor.IsEditing);
    }
    [AvaloniaFact]
    public async Task ContentKnowledgeRequestRetainsOriginalSourceAndTaxonCopiesThroughBusyEdits()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = ContentMemoryEditor(session, review, "knowledge");
        var originalSource = new SourceDto { Url = "https://example.org/original", Title = "Original source", License = "CC0", Version = "v1" };
        var existing = ContentMemoryKnowledgeBasis() with { OwnerProfileId = session.CurrentProfile!.Id, Status = "draft", PublishedAtUtc = null, Sources = [originalSource] };
        Assert.True(editor.TryEditDraft(existing)); editor.Title = "Submitted knowledge";
        var mapping = new TaxonMappingDto("original", "dataset", "v1", "taxon", "https://example.org/taxon"); editor.TaxonMappings.Add(mapping);
        editor.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(editor.IsBusy) || !editor.IsBusy) return;
            existing.Sources[0] = originalSource with { Version = "later" };
            editor.SourceVersion = "later editor version"; editor.TaxonMappings[0] = mapping with { TaxonId = "later taxon" };
        };
        DocumentInput? sent = null;
        gateway.Route = (request, ct) => Send(request, ct);
        async Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken ct)
        {
            sent = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.DocumentInput)!;
            return Response(ContentMemoryResponse(sent, session.CurrentProfile!.Id, existing.Id, existing.Revision + 1), PlatformJsonContext.Default.ContentDocumentDto);
        }
        await editor.SaveDraftCommand.ExecuteAsync(null);
        var work = editor.LastEditorSubmission!;
        Assert.Equal("v1", work.SubmittedValues!.ExistingSources[0].Version);
        Assert.Equal("v1", Assert.Single(sent!.Sources).Version); Assert.Equal(mapping, Assert.Single(sent.Knowledge!.TaxonMappings));
        Assert.Equal("later editor version", editor.SourceVersion); Assert.Equal("later taxon", Assert.Single(editor.TaxonMappings).TaxonId); Assert.True(editor.HasDraft);
    }
    [AvaloniaTheory]
    [InlineData(false, false)] [InlineData(true, false)] [InlineData(false, true)] [InlineData(true, true)]
    public async Task ContentActorReturningToOriginalReferenceCannotAdoptOrSendOriginalSubmission(bool profile, bool afterSend)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = ContentMemoryEditor(session, review, "news");
        editor.NewDocument(); editor.Body = "keep original";
        var account = session.Account; var selectedProfile = session.CurrentProfile; var context = session.ContextVersion;
        var started = PresentationSignal(); var release = PresentationSignal(); var sends = 0;
        void PublishAndReturn()
        {
            if (profile) { session.CurrentProfile = session.Profiles[1]; session.CurrentProfile = selectedProfile; }
            else { session.Account = account! with { DisplayName = "intermediate publication" }; session.Account = account; }
        }
        editor.PropertyChanged += (_, args) =>
        {
            if (!afterSend && args.PropertyName == nameof(editor.IsBusy) && editor.IsBusy) PublishAndReturn();
        };
        gateway.Route = (request, ct) => Send(request, ct);
        async Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken ct)
        {
            sends++; var input = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.DocumentInput)!;
            started.TrySetResult(); await release.Task;
            return Response(ContentMemoryResponse(input, selectedProfile!.Id), PlatformJsonContext.Default.ContentDocumentDto);
        }
        var full = editor.SaveDraftCommand.ExecuteAsync(null);
        if (afterSend)
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            PublishAndReturn(); editor.NewDocument(); editor.Body = "later actor input"; release.TrySetResult();
        }
        await full;
        var work = editor.LastEditorSubmission!;
        Assert.Same(account, session.Account); Assert.Same(selectedProfile, session.CurrentProfile); Assert.Equal(context, session.ContextVersion);
        Assert.Same(account, work.OriginalAccount); Assert.Same(selectedProfile, work.OriginalProfile);
        Assert.Equal(afterSend ? 1 : 0, sends); Assert.Equal(afterSend, work.SendReturnObserved); Assert.False(work.BaselineAdopted);
        Assert.Null(editor.Selected); Assert.Null(editor.CaptureDraft()["editorId"]); Assert.Equal(afterSend, editor.HasDraft);
        // Actual base actor publication retires the private presentation root before notifications.
        // The original submitted input/work remains held even when this safe current editor is empty.
        Assert.Equal(afterSend ? "later actor input" : "", editor.Body); Assert.Equal("keep original", work.SubmittedValues!.Fields.Body);
        AssertContentCapturedValues(editor, work);
        if (afterSend) { Assert.NotNull(work.ActualReturnedDto); Assert.Same(work.ActualReturnedDto, work.Frame!.ActualReturnedValue); }
        else { Assert.Null(work.OriginalSendTask); Assert.IsType<OperationCanceledException>(work.FirstFailure); }
    }
    [AvaloniaFact]
    public async Task DraftKnownReturnedRowCannotOverwriteContextChangedBySelectionChangingObserver()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = ContentMemoryEditor(session, review, "news");
        editor.NewDocument(); editor.Body = "submitted";
        gateway.Route = (request, ct) => Send(request, ct);
        async Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken ct)
        {
            var input = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.DocumentInput)!;
            return Response(ContentMemoryResponse(input, session.CurrentProfile!.Id), PlatformJsonContext.Default.ContentDocumentDto);
        }
        editor.PropertyChanging += (_, args) =>
        {
            if (args.PropertyName != nameof(editor.Selected) || !editor.LastEditorSubmission!.SendReturnObserved) return;
            editor.ClearPrivateContext(); session.CurrentProfile = session.Profiles[1];
        };
        await editor.SaveDraftCommand.ExecuteAsync(null);
        var work = editor.LastEditorSubmission!; Assert.True(work.SendReturnObserved); Assert.NotNull(work.ActualReturnedDto);
        Assert.Same(work.ActualReturnedDto, work.Frame!.ActualReturnedValue); Assert.Null(editor.Selected); Assert.False(editor.IsEditing);
        Assert.Empty(editor.UploadedMedia); Assert.Same(session.Profiles[1], session.CurrentProfile);
    }
    [AvaloniaFact]
    public async Task ContentPreServiceBusyObserverFailureRetainsOriginalFaultWithoutSending()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = ContentMemoryEditor(session, review, "news");
        editor.NewDocument(); editor.Body = "keep"; var original = new InvalidOperationException("original busy observer"); var sends = 0;
        gateway.Route = (_, _) => { sends++; throw new InvalidOperationException("must not enter transport"); };
        editor.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(editor.IsBusy) && editor.IsBusy) throw original; };
        var actual = editor.SaveDraftCommand.ExecuteAsync(null); Assert.Same(original, await Assert.ThrowsAsync<InvalidOperationException>(() => actual));
        var work = editor.LastEditorSubmission!; Assert.Same(actual, work.ActualFullTask); Assert.Same(actual, work.Frame!.ActualFullTask);
        Assert.Same(original, work.FirstFailure); Assert.Same(original, work.Frame.FirstFailure); Assert.NotNull(work.OriginalRequestTask);
        Assert.True(work.OriginalRequestTask!.IsFaulted); Assert.Null(work.OriginalSendTask); Assert.Equal(0, sends); Assert.Equal("keep", editor.Body); Assert.False(editor.IsBusy);
    }
    [AvaloniaTheory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)]
    public async Task ContentKnownSaveReturnKeepsTruthfulFeedbackAndOriginalPresentationFailure(int kind)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = ContentMemoryEditor(session, review, "news");
        editor.NewDocument(); editor.Body = "submitted";
        Exception original = kind == 0 ? new InvalidOperationException("presentation") : kind == 1
            ? new ArgumentException("presentation") : new OperationCanceledException("presentation");
        editor.PropertyChanging += (_, args) => { if (args.PropertyName == nameof(editor.Selected)) throw original; };
        gateway.Route = (request, ct) => Send(request, ct);
        async Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken ct)
        {
            var input = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.DocumentInput)!;
            return Response(ContentMemoryResponse(input, session.CurrentProfile!.Id), PlatformJsonContext.Default.ContentDocumentDto);
        }
        await editor.SaveDraftCommand.ExecuteAsync(null);
        var work = editor.LastEditorSubmission!; Assert.True(work.SendReturnObserved); Assert.True(work.ResponseAccepted);
        Assert.Same(work.ActualReturnedDto, work.Frame!.ActualReturnedValue); Assert.Same(original, work.FirstFailure);
        Assert.Same(original, work.Frame.FirstFailure); Assert.True(work.BaselineAdopted); Assert.False(editor.IsBusy);
        Assert.Equal(AppText.Get("ui.draft.saved.to.the.gateway.it.has.not.been.published") + " "
            + AppText.Get("ui.save.or.discard.the.current.connected.draft.first"), editor.Status);
    }

    [AvaloniaFact]
    public async Task OriginalContentSendFailureRemainsFirstDespiteDiagnosticFailureAndNoAutomaticReplay()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = ContentMemoryEditor(session, review, "news");
        editor.NewDocument(); editor.Body = "keep"; var original = new HttpRequestException("original send"); var diagnostic = new InvalidOperationException("diagnostic"); var sends = 0;
        gateway.Route = (_, _) => { sends++; throw original; }; editor.OperationDiagnostic = _ => throw diagnostic;
        await editor.SaveDraftCommand.ExecuteAsync(null);
        var work = editor.LastEditorSubmission!; Assert.Same(original, work.FirstFailure); Assert.Same(original, work.Frame!.FirstFailure);
        Assert.Same(work.OriginalSendTask, work.FirstFailureReceiver); Assert.Same(diagnostic, editor.FormDiagnosticFailure);
        Assert.True(work.OriginalSendTask!.IsFaulted); Assert.False(work.SendReturnObserved); Assert.False(work.BaselineAdopted);
        Assert.Equal(1, sends); Assert.Equal("keep", editor.Body); Assert.True(editor.HasDraft);
    }
    [AvaloniaFact]
    public async Task ContentBookkeepingConflictDoesNotAbandonOriginalTaskOrKnownReturnedDto()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = ContentMemoryEditor(session, review, "news");
        editor.NewDocument(); editor.Body = "original"; var fakeReturn = new object();
        gateway.Route = (request, ct) => Send(request, ct);
        async Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken ct)
        {
            editor.LastEditorSubmission!.OriginalRecovery.ObserveActionReturn(editor.LastEditorSubmission.Frame!, fakeReturn); // Deliberate synthetic conflict, never a domain return.
            var input = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.DocumentInput)!;
            return Response(ContentMemoryResponse(input, session.CurrentProfile!.Id), PlatformJsonContext.Default.ContentDocumentDto);
        }
        var actual = editor.SaveDraftCommand.ExecuteAsync(null); await actual;
        var work = editor.LastEditorSubmission!; Assert.Same(actual, work.ActualFullTask); Assert.Same(actual, work.Frame!.ActualFullTask);
        Assert.True(work.SendReturnObserved); Assert.NotNull(work.ActualReturnedDto); Assert.NotSame(fakeReturn, work.ActualReturnedDto);
        Assert.NotNull(work.BookkeepingFailure); Assert.Same(work.BookkeepingFailure, editor.FormBookkeepingFailure);
        Assert.Same(work.ActualReturnedDto, work.Frame.FirstConflictingReturnedValue); Assert.True(editor.HasDraft);
        Assert.False(editor.FormRecovery.HasCurrentCheckpoint); var last = editor.LastEditorSubmission;
        await editor.SaveDraftCommand.ExecuteAsync(null); Assert.Same(last, editor.LastEditorSubmission);
    }
    [AvaloniaTheory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)]
    public async Task CorrectionReturnClearsOnlyUnchangedOriginalInputAndPreservesLaterOrReturningEdit(int laterEdit)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        session.CurrentProfile = session.CurrentProfile! with { CanProposeKnowledgeCorrection = true };
        using var review = new ActionReviewViewModel(session); using var editor = ContentMemoryEditor(session, review, "knowledge");
        var basis = ContentMemoryKnowledgeBasis(); editor.Selected = basis; editor.ProposeCorrectionCommand.Execute(null); editor.Body = "submitted correction";
        var started = PresentationSignal(); var release = PresentationSignal(); KnowledgeCorrectionInput? input = null;
        gateway.Route = (request, ct) => Send(request, ct);
        async Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal($"/api/v1/content/documents/{basis.Id:D}/correction-proposals", request.RequestUri!.AbsolutePath);
            input = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.KnowledgeCorrectionInput)!;
            started.TrySetResult(); await release.Task; return Response(ContentMemoryProposal(basis, input), PlatformJsonContext.Default.KnowledgeCorrectionProposalDto);
        }
        var actual = editor.SubmitCorrectionCommand.ExecuteAsync(null); await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        if (laterEdit != 0) { editor.Body = "later correction"; if (laterEdit == 2) editor.Body = "submitted correction"; }
        release.TrySetResult(); await actual;
        var work = editor.LastEditorSubmission!; Assert.Equal("submitted correction", input!.Body); Assert.Equal(7, input.BaseRevision);
        Assert.Same(actual, work.ActualFullTask); Assert.Same(actual, work.Frame!.ActualFullTask); Assert.True(work.SendReturnObserved);
        Assert.Same(work.ActualReturnedDto, work.Frame.ActualReturnedValue); Assert.Same(basis, editor.Selected);
        Assert.Single(editor.Corrections); Assert.False(review.IsOpen); Assert.False(work.BaselineAdopted);
        Assert.Equal(laterEdit != 0, editor.IsEditing); Assert.Equal(laterEdit != 0, editor.IsCorrection); Assert.Equal(laterEdit != 0, editor.HasDraft);
        Assert.Equal(laterEdit == 0 ? "" : laterEdit == 1 ? "later correction" : "submitted correction", editor.Body);
    }
    [AvaloniaFact]
    public async Task CorrectionSelectedProposalObserverEditCannotBeDiscardedByOriginalReturn()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        session.CurrentProfile = session.CurrentProfile! with { CanProposeKnowledgeCorrection = true };
        using var review = new ActionReviewViewModel(session); using var editor = ContentMemoryEditor(session, review, "knowledge");
        var basis = ContentMemoryKnowledgeBasis(); editor.Selected = basis; editor.ProposeCorrectionCommand.Execute(null); editor.Body = "submitted";
        editor.PropertyChanging += (_, args) => { if (args.PropertyName == nameof(editor.SelectedCorrection)) editor.Body = "observer newer input"; };
        gateway.Route = (request, ct) => Send(request, ct);
        async Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken ct)
        {
            var input = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.KnowledgeCorrectionInput)!;
            return Response(ContentMemoryProposal(basis, input), PlatformJsonContext.Default.KnowledgeCorrectionProposalDto);
        }
        await editor.SubmitCorrectionCommand.ExecuteAsync(null);
        Assert.Equal("submitted", Assert.IsType<KnowledgeCorrectionInput>(editor.LastEditorSubmission!.ParsedRequest).Body);
        Assert.Equal("observer newer input", editor.Body); Assert.True(editor.IsCorrection); Assert.True(editor.HasDraft);
        Assert.Single(editor.Corrections); Assert.True(editor.LastEditorSubmission.SendReturnObserved);
    }
    [AvaloniaTheory]
    [InlineData("body")] [InlineData("collection")] [InlineData("editing")]
    public async Task CorrectionAutomaticClearStopsAtNewInputFromItsOwnClearObservers(string during)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        session.CurrentProfile = session.CurrentProfile! with { CanProposeKnowledgeCorrection = true };
        using var review = new ActionReviewViewModel(session); using var editor = ContentMemoryEditor(session, review, "knowledge");
        var basis = ContentMemoryKnowledgeBasis(); editor.Selected = basis; editor.ProposeCorrectionCommand.Execute(null); editor.Body = "submitted";
        var changed = false;
        void LaterInput()
        {
            if (changed || editor.LastEditorSubmission?.SendReturnObserved != true) return;
            changed = true; editor.Body = "new input during original clear";
        }
        editor.PropertyChanged += (_, args) =>
        {
            if (during == "body" && args.PropertyName == nameof(editor.Body) && editor.Body == "") LaterInput();
            if (during == "editing" && args.PropertyName == nameof(editor.IsEditing) && !editor.IsEditing) LaterInput();
        };
        editor.TaxonMappings.CollectionChanged += (_, _) =>
        {
            if (during != "collection" || changed || editor.LastEditorSubmission?.SendReturnObserved != true) return;
            LaterInput(); editor.TaxonMappings.Add(new("later", "dataset", "v2", "new taxon", null));
        };
        gateway.Route = (request, ct) => Send(request, ct);
        async Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken ct)
        {
            var input = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.KnowledgeCorrectionInput)!;
            return Response(ContentMemoryProposal(basis, input), PlatformJsonContext.Default.KnowledgeCorrectionProposalDto);
        }
        await editor.SubmitCorrectionCommand.ExecuteAsync(null);
        var work = editor.LastEditorSubmission!;
        Assert.True(changed); Assert.True(work.SendReturnObserved); Assert.True(work.ResponseAccepted);
        Assert.Equal("submitted", Assert.IsType<KnowledgeCorrectionInput>(work.ParsedRequest).Body);
        Assert.Equal("new input during original clear", editor.Body); Assert.True(editor.IsEditing); Assert.True(editor.IsCorrection); Assert.True(editor.HasDraft);
        Assert.Equal(basis.Id.ToString(), editor.CaptureDraft()["editorId"]!.GetValue<string>());
        if (during == "collection") Assert.Equal("new taxon", Assert.Single(editor.TaxonMappings).TaxonId);
        Assert.Single(editor.Corrections); Assert.False(editor.FormRecovery.HasCurrentCheckpoint);
    }
    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task CorrectionCapturesPendingDetailBeforeRefusalWithoutSubmitting(bool mapping)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        session.CurrentProfile = session.CurrentProfile! with { CanProposeKnowledgeCorrection = true };
        using var review = new ActionReviewViewModel(session); using var editor = ContentMemoryEditor(session, review, "knowledge");
        editor.Selected = ContentMemoryKnowledgeBasis(); editor.ProposeCorrectionCommand.Execute(null); var sends = 0;
        if (mapping) editor.MappingSource = "pending namespace"; else editor.StepTitle = "pending step";
        gateway.Route = (_, _) => { sends++; throw new InvalidOperationException("must not send"); };
        await editor.SubmitCorrectionCommand.ExecuteAsync(null);
        var work = editor.LastEditorSubmission!; Assert.True(work.SubmittedValues!.HasPendingDetail);
        Assert.Null(work.OriginalSendTask); Assert.IsType<ArgumentException>(work.FirstFailure); Assert.Equal(0, sends);
        Assert.True(editor.IsCorrection); Assert.True(editor.HasDraft); Assert.False(work.SendReturnObserved);
    }
    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task ContentSealClosesNewRawIntakeButJoinsOriginalInFlightRequestWithoutNativeRetirementClaim(bool privateClear)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = ContentMemoryEditor(session, review, "news");
        editor.NewDocument(); editor.Body = "original"; var entered = PresentationSignal(); var release = PresentationSignal();
        gateway.Route = (request, ct) => Send(request, ct);
        async Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken ct)
        {
            var input = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.DocumentInput)!;
            entered.TrySetResult(); await release.Task; // Original transport ignores cancellation until its own return.
            return Response(ContentMemoryResponse(input, session.CurrentProfile!.Id), PlatformJsonContext.Default.ContentDocumentDto);
        }
        var full = editor.SaveDraftCommand.ExecuteAsync(null); var failures = new PresentationCleanup(); var stopFailures = new PresentationCleanup(); Task? settled = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var operation = editor.LastEditorSubmission!; var sendTask = operation.OriginalSendTask;
            var stable = editor.FormRecovery; var current = ContentStamp(stable); var currentValues = ContentCurrentValues(editor, stable); var charged = stable.ChargedCustodyFrames;
            settled = editor.BeginStop(stopFailures);
            Assert.False(full.IsCompleted); Assert.False(settled.IsCompleted); Assert.Same(full, operation.ActualFullTask);
            Assert.True(stable.TryGetOwnedInputStamp(out var sealedCurrent)); Assert.Same(current, sealedCurrent); // Seal alone never relinquishes.
            if (privateClear) editor.ClearPrivateContext();
            editor.Body = "post-seal setter";
            Assert.Same(stable, editor.FormRecovery); Assert.Equal(!privateClear, stable.TryGetOwnedInputStamp(out _));
            Assert.Equal(charged, stable.ChargedCustodyFrames); Assert.Null(editor.ClosedSnapshotFailure);
            if (privateClear) Assert.Equal("", editor.Body);
            Assert.Equal("original", currentValues.Fields.Body);
            Assert.Equal("original", operation.SubmittedValues!.Fields.Body);
            Assert.Same(full, operation.Frame!.ActualFullTask); Assert.False(operation.Frame.IsExplicitlyRetired);
            Assert.Contains(editor.ContentSubmissions, held => ReferenceEquals(held, operation));
            await editor.SaveDraftCommand.ExecuteAsync(null); Assert.Same(operation, editor.LastEditorSubmission);
            release.TrySetResult(); await full; await settled;
            Assert.Same(sendTask, operation.OriginalSendTask); Assert.True(sendTask!.IsCompleted); Assert.True(operation.ActualFullTask!.IsCompleted);
            Assert.False(operation.BaselineAdopted); Assert.False(stable.HasCurrentCheckpoint);
            Assert.Equal(charged, stable.ChargedCustodyFrames); Assert.Equal(!privateClear, stable.TryGetOwnedInputStamp(out _));
            AssertContentCapturedValues(editor, operation); Assert.Equal("original", operation.SubmittedValues!.Fields.Body);
            if (!privateClear)
            {
                Assert.True(stable.TryReserveKeep("post-seal", out var reservation)); var reader = new object();
                Assert.True(stable.TryBorrowCapturedSnapshot(reservation!, editor, reader, out var borrowed));
                Assert.Equal(FormRecoveryCompletion.Refused, stable.InspectOwned(reservation!, borrowed!).Disposition);
                Assert.True(stable.TryReturnSnapshotBorrow(borrowed!, editor, reader));
            }
        }
        catch (Exception error) { failures = new PresentationCleanup(error); }
        finally
        {
            release.TrySetResult();
            try { await release.Task; } catch (Exception error) { failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
            try { await full; } catch (Exception error) { failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
            if (settled is not null) try { await settled; } catch (Exception error) { failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
            failures.Attempt(stopFailures.ThrowIfFailed);
            failures.ThrowIfFailed();
        }
    }

    [AvaloniaFact]
    public async Task ContentRawParticipantLeavesExistingPrivateDraftFormatAndRestoredBaselineCompatible()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = ContentMemoryEditor(session, review, "showcase");
        editor.NewDocument(); editor.Title = "unsaved tutorial"; editor.StepTitle = "unfinished";
        var snapshot = editor.CaptureDraft(); Assert.Equal(1, snapshot["version"]!.GetValue<int>());
        using var restored = ContentMemoryEditor(session, review, "showcase"); restored.RestoreDraft(snapshot);
        Assert.Equal("unsaved tutorial", restored.Title); Assert.Equal("unfinished", restored.StepTitle); Assert.True(restored.HasDraft);
        Assert.Null(restored.LastEditorSubmission); Assert.Equal(snapshot.ToJsonString(), restored.CaptureDraft().ToJsonString());
        Assert.False(snapshot.ContainsKey("formRecovery")); Assert.Equal(1, gateway.AccountRequests);
    }
    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task PendingContentSaveCannotReplaceSameOwnerRestoredEditorIdsBaselineOrSelection(bool sameId)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = ContentMemoryEditor(session, review, "news");
        var basis = new ContentDocumentDto { Id = Guid.NewGuid(), Revision = 7, OwnerProfileId = session.CurrentProfile!.Id,
            Kind = "news", Status = "draft", Visibility = "private", Language = "en", Title = "Original saved title", Body = "Original saved body" };
        editor.Selected = basis; editor.EditSelectedCommand.Execute(null); editor.Body = "submitted old edit";
        var started = PresentationSignal(); var release = PresentationSignal(); DocumentInput? sent = null;
        gateway.Route = (request, ct) => Send(request, ct);
        async Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Put, request.Method); Assert.Equal($"/api/v1/content/documents/{basis.Id:D}", request.RequestUri!.AbsolutePath);
            sent = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.DocumentInput)!;
            started.TrySetResult(); await release.Task;
            return Response(ContentMemoryResponse(sent, session.CurrentProfile!.Id, basis.Id, 8), PlatformJsonContext.Default.ContentDocumentDto);
        }
        var full = editor.SaveDraftCommand.ExecuteAsync(null); await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var work = editor.LastEditorSubmission!; Assert.Equal(basis.Id, work.SubmittedValues!.Fields.EditingId);
        using var restoredSource = ContentMemoryEditor(session, review, "news");
        var restoredBasis = basis with { Id = sameId ? basis.Id : Guid.NewGuid(), Revision = 31,
            Title = "Restored saved title", Body = "Restored saved body" };
        restoredSource.Selected = restoredBasis; restoredSource.EditSelectedCommand.Execute(null);
        restoredSource.Body = "restored unsent input"; restoredSource.StepTitle = "restored pending detail";
        var snapshot = restoredSource.CaptureDraft(); editor.RestoreDraft(snapshot);
        var expectedDraft = editor.CaptureDraft().ToJsonString(); var restoredRecovery = editor.FormRecovery; var restoredCurrent = ContentStamp(restoredRecovery); var restoredValues = ContentCurrentValues(editor);
        var selectedBeforeReturn = editor.Selected;
        Assert.Equal(snapshot.ToJsonString(), expectedDraft); Assert.Equal(restoredBasis.Id, restoredValues.Fields.EditingId);
        Assert.Equal(restoredBasis.Revision, restoredValues.Fields.Revision);
        Assert.Equal("restored pending detail", restoredValues.Fields.StepTitle);
        release.TrySetResult(); await full;
        var returned = await (Task<ContentDocumentDto>)work.OriginalSendTask!;
        Assert.Equal("submitted old edit", sent!.Body); Assert.Equal(basis.Id, returned.Id); Assert.Equal(8, returned.Revision);
        Assert.Same(full, work.ActualFullTask); Assert.Same(full, work.Frame!.ActualFullTask); Assert.NotNull(work.OriginalRequestTask);
        Assert.Same(returned, work.ActualReturnedDto); Assert.Same(returned, work.Frame.ActualReturnedValue); Assert.True(work.SendReturnObserved);
        Assert.True(work.ResponseAccepted); Assert.False(work.BaselineAdopted); Assert.Null(work.FirstFailure);
        Assert.Equal(expectedDraft, editor.CaptureDraft().ToJsonString()); Assert.Same(selectedBeforeReturn, editor.Selected);
        var currentAfterReturn = ContentStamp(editor.FormRecovery);
        Assert.Same(restoredRecovery, editor.FormRecovery); Assert.Same(restoredCurrent, currentAfterReturn);
        Assert.NotSame(work.OriginalRecovery, restoredRecovery); AssertContentValues(restoredValues, ContentCurrentValues(editor));
        ReadContentCurrent(editor, restoredRecovery, current => Assert.Empty(current.ImmutablePayload.Submissions));
        AssertContentCapturedValues(editor, work); Assert.True(work.Frame!.OriginalReturnObserved); Assert.Equal("restored unsent input", editor.Body); Assert.True(editor.HasDraft);
    }
    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task PendingContentCorrectionCannotPublishOrClearSameOwnerRestoredInput(bool sameId)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        session.CurrentProfile = session.CurrentProfile! with { CanProposeKnowledgeCorrection = true };
        using var review = new ActionReviewViewModel(session); using var editor = ContentMemoryEditor(session, review, "knowledge");
        var basis = ContentMemoryKnowledgeBasis(); editor.Selected = basis; editor.ProposeCorrectionCommand.Execute(null); editor.Body = "submitted old correction";
        var started = PresentationSignal(); var release = PresentationSignal(); KnowledgeCorrectionInput? sent = null;
        gateway.Route = (request, ct) => Send(request, ct);
        async Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal($"/api/v1/content/documents/{basis.Id:D}/correction-proposals", request.RequestUri!.AbsolutePath);
            sent = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.KnowledgeCorrectionInput)!;
            started.TrySetResult(); await release.Task;
            return Response(ContentMemoryProposal(basis, sent), PlatformJsonContext.Default.KnowledgeCorrectionProposalDto);
        }
        var full = editor.SubmitCorrectionCommand.ExecuteAsync(null); await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var work = editor.LastEditorSubmission!; using var restoredSource = ContentMemoryEditor(session, review, "knowledge");
        var restoredBasis = basis with { Id = sameId ? basis.Id : Guid.NewGuid(), Revision = 31, Title = "Restored source" };
        restoredSource.Selected = restoredBasis; restoredSource.ProposeCorrectionCommand.Execute(null); restoredSource.Body = "restored unsent correction";
        var snapshot = restoredSource.CaptureDraft(); editor.RestoreDraft(snapshot);
        var expectedDraft = editor.CaptureDraft().ToJsonString(); var restoredRecovery = editor.FormRecovery; var restoredCurrent = ContentStamp(restoredRecovery); var restoredValues = ContentCurrentValues(editor);
        var selectedBeforeReturn = editor.Selected; var selectedProposalBeforeReturn = editor.SelectedCorrection;
        Assert.Equal(snapshot.ToJsonString(), expectedDraft); Assert.Equal(restoredBasis.Id, restoredValues.Fields.EditingId);
        Assert.Equal(restoredBasis.Revision, restoredValues.Fields.Revision); Assert.True(editor.IsCorrection);
        release.TrySetResult(); await full;
        var returned = await (Task<KnowledgeCorrectionProposalDto>)work.OriginalSendTask!;
        Assert.Equal("submitted old correction", sent!.Body); Assert.Equal(basis.Id, returned.DocumentId); Assert.Equal(basis.Revision, returned.BaseRevision);
        Assert.Same(full, work.ActualFullTask); Assert.Same(full, work.Frame!.ActualFullTask); Assert.NotNull(work.OriginalRequestTask);
        Assert.Same(returned, work.ActualReturnedDto); Assert.Same(returned, work.Frame.ActualReturnedValue); Assert.True(work.SendReturnObserved);
        Assert.False(work.ResponseAccepted); Assert.False(work.BaselineAdopted); Assert.Null(work.FirstFailure);
        Assert.Equal(expectedDraft, editor.CaptureDraft().ToJsonString()); Assert.Same(selectedBeforeReturn, editor.Selected);
        Assert.Same(selectedProposalBeforeReturn, editor.SelectedCorrection); Assert.Empty(editor.Corrections); Assert.False(review.IsOpen);
        var currentAfterReturn = ContentStamp(editor.FormRecovery);
        Assert.Same(restoredRecovery, editor.FormRecovery); Assert.Same(restoredCurrent, currentAfterReturn);
        Assert.NotSame(work.OriginalRecovery, restoredRecovery); AssertContentValues(restoredValues, ContentCurrentValues(editor));
        ReadContentCurrent(editor, restoredRecovery, current => Assert.Empty(current.ImmutablePayload.Submissions));
        AssertContentCapturedValues(editor, work); Assert.True(work.Frame!.OriginalReturnObserved); Assert.Equal("restored unsent correction", editor.Body);
        Assert.True(editor.IsEditing); Assert.True(editor.IsCorrection); Assert.True(editor.HasDraft);
    }
    private sealed class ContentAdmissionEditor(CloudSessionViewModel session, ActionReviewViewModel review, AppLocaleService locale)
        : DocumentsViewModel(session, review, locale, new NoFiles(), new NoPlayback(), ["news"])
    {
        internal Task HoldOriginalSlot(Task original) => AdmitOperation(() => original);
    }
    [AvaloniaFact]
    public async Task ContentSaveUsesOnlyTheLastOriginalAdmissionSlotAndRetainsItsActualProducer()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session);
        using var editor = new ContentAdmissionEditor(session, review, new AppLocaleService(Path.Combine(_directory, "content-last-slot.json")));
        editor.NewDocument(); editor.Body = "sixteenth original operation";
        var held = Enumerable.Range(0, 15).Select(_ => PresentationSignal()).ToArray();
        var originalTasks = held.Select(item => editor.HoldOriginalSlot(item.Task)).ToArray();
        Assert.All(originalTasks, task => Assert.False(task.IsCompleted));
        var entered = PresentationSignal(); var release = PresentationSignal(); var sends = 0;
        gateway.Route = (request, ct) => Send(request, ct);
        async Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken ct)
        {
            sends++; var input = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.DocumentInput)!;
            entered.TrySetResult(); await release.Task;
            return Response(ContentMemoryResponse(input, session.CurrentProfile!.Id), PlatformJsonContext.Default.ContentDocumentDto);
        }
        var full = editor.SaveDraftCommand.ExecuteAsync(null);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var originalSave = editor.LastEditorSubmission!;
        Assert.Equal(1, sends); Assert.Same(full, originalSave.ActualFullTask);
        Assert.NotNull(originalSave.OriginalRequestTask); Assert.False(originalSave.OriginalRequestTask!.IsCompleted);
        release.TrySetResult(); await full;
        Assert.True(originalSave.BaselineAdopted); Assert.False(editor.HasDraft);
        foreach (var item in held) item.TrySetResult(); await Task.WhenAll(originalTasks);
        Assert.All(originalTasks, task => Assert.True(task.IsCompleted)); Assert.Equal(1, sends);
    }
    [AvaloniaFact]
    public async Task ClosedContentAdmissionRefusesCaptureAndSendWhileRetainingTheAlreadyAdmittedOriginalTask()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session);
        using var editor = new ContentAdmissionEditor(session, review, new AppLocaleService(Path.Combine(_directory, "content-closed-slot.json")));
        editor.NewDocument(); editor.Body = "retained after refusal";
        var release = PresentationSignal(); var original = editor.HoldOriginalSlot(release.Task); var current = ContentStamp(editor.FormRecovery);
        var sends = 0; gateway.Route = (_, _) => { sends++; throw new InvalidOperationException("closed admission must not send"); };
        editor.SealInteractiveAdmission(); await editor.SaveDraftCommand.ExecuteAsync(null);
        Assert.Null(editor.LastEditorSubmission); Assert.Same(current, ContentStamp(editor.FormRecovery));
        Assert.Equal("retained after refusal", editor.Body); Assert.Equal(0, sends);
        var cleanup = new PresentationCleanup(); var joined = editor.BeginStop(cleanup); cleanup.ThrowIfFailed();
        Assert.False(original.IsCompleted); Assert.False(joined.IsCompleted);
        release.TrySetResult(); await original; await joined;
        Assert.True(original.IsCompletedSuccessfully); Assert.Equal(0, sends); Assert.False(editor.FormRecovery.HasCurrentCheckpoint);
    }

}
