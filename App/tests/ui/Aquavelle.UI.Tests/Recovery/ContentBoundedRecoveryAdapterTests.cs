// SPDX-License-Identifier: MPL-2.0
using Avalonia.Headless.XUnit;
using System.ComponentModel;
using System.Net;
using System.Text.Json;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Content;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Recovery;

namespace Aquavelle.UI.Tests.Features.Connected;

// Actual managed original commands and synthetic transport. All definitions UNRUN;
// no source-only assertion establishes a Server commit, persistence or native cleanup.
public sealed partial class CloudSessionTests
{
    // R1215 actual Content owners/public owned-reader paths; all scenarios remain UNRUN.
    [AvaloniaFact]
    public async Task ContentOwnedThreeOriginalHostsKeepIndependentScopesAndAtlasKindsShareOneScope()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        session.CurrentProfile = session.CurrentProfile! with { CanProposeKnowledgeCorrection = true };
        using var review = new ActionReviewViewModel(session);
        using var stream = new DocumentsViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "owned-stream.json")), new NoFiles(), new NoPlayback(), ["news", "research"]);
        using var bloom = ContentMemoryEditor(session, review, "showcase"); using var atlas = ContentMemoryEditor(session, review, "knowledge");
        Assert.NotSame(stream.ContentRetentionScope, bloom.ContentRetentionScope); Assert.NotSame(stream.ContentRetentionScope, atlas.ContentRetentionScope);
        Assert.NotSame(bloom.ContentRetentionScope, atlas.ContentRetentionScope);
        var basis = ContentMemoryKnowledgeBasis(); var beforeBusy = 0;
        gateway.Route = async (request, ct) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/correction-proposals", StringComparison.Ordinal))
            {
                var input = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.KnowledgeCorrectionInput)!;
                return Response(ContentMemoryProposal(basis, input), PlatformJsonContext.Default.KnowledgeCorrectionProposalDto);
            }
            var inputDocument = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.DocumentInput)!;
            return Response(BoundedContentResponse(request, inputDocument, session.CurrentProfile!.Id), PlatformJsonContext.Default.ContentDocumentDto);
        };
        foreach (var editor in new[] { stream, bloom, atlas })
        {
            editor.NewDocument(); editor.Title = "Original " + editor.Kind; if (editor.Kind == "knowledge") editor.KnowledgeTopic = "species"; editor.Body = "original " + editor.Kind;
            PropertyChangingEventHandler changing = (_, args) =>
            {
                if (args.PropertyName != nameof(editor.IsBusy) || editor.IsBusy) return;
                beforeBusy++; AssertContentCapturedValues(editor, editor.LastEditorSubmission!);
            };
            editor.PropertyChanging += changing;
            try { await editor.SaveDraftCommand.ExecuteAsync(null); }
            finally { editor.PropertyChanging -= changing; }
            Assert.Equal(1, editor.ContentRetentionScope.ChargedCustodyFrames);
        }
        var scope = atlas.ContentRetentionScope; var saved = atlas.LastEditorSubmission!; var bloomRecovery = bloom.FormRecovery; var streamRecovery = stream.FormRecovery;
        atlas.DiscardDraftCommand.Execute(null); atlas.Selected = basis; atlas.ProposeCorrectionCommand.Execute(null); atlas.Body = "same Atlas family correction";
        await atlas.SubmitCorrectionCommand.ExecuteAsync(null); var correction = atlas.LastEditorSubmission!;
        Assert.Equal(3, beforeBusy); Assert.Same(scope, atlas.ContentRetentionScope); Assert.Equal(2, scope.ChargedCustodyFrames);
        Assert.False(saved.IsCorrection); Assert.True(correction.IsCorrection); Assert.Same(saved, correction.Previous);
        Assert.NotSame(saved.OriginalRecovery, correction.OriginalRecovery); AssertContentCapturedValues(atlas, saved); AssertContentCapturedValues(atlas, correction);
        Assert.Same(bloomRecovery, bloom.FormRecovery); Assert.Same(streamRecovery, stream.FormRecovery);
        Assert.Equal(1, bloom.ContentRetentionScope.ChargedCustodyFrames); Assert.Equal(1, stream.ContentRetentionScope.ChargedCustodyFrames);
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task ContentOwnedDeepSubmittedValuesPreserveExactDateOffsetAndNestedGraphsBeforeBusy(bool correction)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        session.CurrentProfile = session.CurrentProfile! with { CanProposeKnowledgeCorrection = true };
        using var review = new ActionReviewViewModel(session); using var editor = ContentMemoryEditor(session, review, "knowledge");
        var when = new DateTimeOffset(2026, 10, 28, 7, 30, 0, TimeSpan.FromHours(5.5)).AddTicks(7);
        var originalSource = new SourceDto { Url = "https://example.org/original", Title = "  Original  ", Author = "author", License = "CC0", Identifier = "id", Version = "v1", ExternalVersion = "external", RightsUrl = null, PublicationDate = null, CorrectionStatus = "current", RetrievedAtUtc = when, SourceLanguage = "en" };
        var basis = ContentMemoryKnowledgeBasis() with { OwnerProfileId = session.CurrentProfile!.Id, Sources = [originalSource, originalSource with { Version = "v2", RetrievedAtUtc = null }] };
        editor.Selected = correction ? basis : basis with { Status = "draft", PublishedAtUtc = null };
        if (correction) editor.ProposeCorrectionCommand.Execute(null); else editor.EditSelectedCommand.Execute(null);
        var draft = editor.CaptureDraft(); draft["sourceRetrieved"] = when.ToString("O"); editor.RestoreDraft(draft);
        var media = new MediaDto { Id = Guid.NewGuid(), Revision = -2, FileName = null!, ContentType = "invalid/type", SizeBytes = -1, Url = null, Status = "processing", PosterUrl = null,
            Renditions = [new("original", "original-url", "invalid/type", -1, null, -3)],
            Captions = [new("unknown", "unknown", "caption-url", null) { Id = Guid.NewGuid(), Status = "pending-review", SourceRevision = -4 }] };
        editor.UploadedMedia.Add(media); editor.UploadedMedia.Add(media with { Revision = 9 });
        editor.TutorialSteps.Add(new(3, "duplicate order", "  unparsed  ", media.Id)); editor.TutorialSteps.Add(new(3, "second", "steps", null));
        editor.TaxonMappings.Add(new("namespace", "dataset", "v1", "taxon", null)); editor.TaxonMappings.Add(new("namespace", "dataset", "v2", "taxon", ""));
        if (!correction) { editor.StepMedia = media; editor.StepTitle = "unfinished\uD800"; editor.MappingTaxonId = " unfinished "; }
        editor.Body = "submitted original body"; var entered = false;
        gateway.Route = async (request, ct) =>
        {
            if (correction)
            {
                var input = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.KnowledgeCorrectionInput)!;
                Assert.Equal("submitted original body", input.Body); Assert.Equal("v1", input.Sources[0].Version);
                return Response(ContentMemoryProposal(basis, input), PlatformJsonContext.Default.KnowledgeCorrectionProposalDto);
            }
            var inputDocument = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.DocumentInput)!;
            Assert.Equal("submitted original body", inputDocument.Body); Assert.Equal(new[] { media.Id, media.Id }, inputDocument.MediaIds);
            return Response(BoundedContentResponse(request, inputDocument, session.CurrentProfile!.Id), PlatformJsonContext.Default.ContentDocumentDto);
        };
        PropertyChangingEventHandler changing = (_, args) =>
        {
            if (args.PropertyName != nameof(editor.IsBusy) || editor.IsBusy) return;
            entered = true; var work = editor.LastEditorSubmission!; AssertContentCapturedValues(editor, work);
            Assert.Null(work.OriginalRequestTask); // Original Busy opens inside the request before it returns its Task to Core.
            media.Renditions[0] = media.Renditions[0] with { Url = "later" }; media.Captions[0] = media.Captions[0] with { SourceRevision = 99 };
            basis.Sources[0] = originalSource with { Version = "later" }; editor.Body = "later live body";
        };
        editor.PropertyChanging += changing;
        try { await (correction ? editor.SubmitCorrectionCommand : editor.SaveDraftCommand).ExecuteAsync(null); }
        finally { editor.PropertyChanging -= changing; }
        var values = editor.LastEditorSubmission!.SubmittedValues!; Assert.True(entered); Assert.Equal("later live body", editor.Body);
        Assert.Equal(when.Ticks, values.Fields.SourceRetrievedAtUtc.Ticks); Assert.Equal(when.Offset, values.Fields.SourceRetrievedAtUtc.Offset);
        Assert.Equal(when.Ticks, values.ExistingSources[0].RetrievedAtUtc!.Value.Ticks); Assert.Equal(when.Offset, values.ExistingSources[0].RetrievedAtUtc!.Value.Offset);
        Assert.Null(values.ExistingSources[1].RetrievedAtUtc); Assert.Equal("v1", values.ExistingSources[0].Version);
        Assert.Null(values.UploadedMedia[0].FileName); Assert.Equal("original-url", values.UploadedMedia[0].Renditions[0].Url);
        Assert.Equal(-4, values.UploadedMedia[0].Captions[0].SourceRevision); Assert.Equal(new[] { -2L, 9L }, values.UploadedMedia.Select(row => row.Revision));
        Assert.Equal(new[] { 3, 3 }, values.TutorialSteps.Select(row => row.Order)); Assert.Null(values.TaxonMappings[0].Url); Assert.Equal("", values.TaxonMappings[1].Url);
        if (correction) Assert.Null(values.PendingStepMedia); else { Assert.NotNull(values.PendingStepMedia); Assert.Equal("original-url", values.PendingStepMedia.Renditions[0].Url); Assert.Equal("unfinished\uD800", values.Fields.StepTitle); }
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task ContentOwnedActorAbaChangesHistoryUseAndKeepsOriginalWorkAndFamilyCharges(bool profile)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = ContentMemoryEditor(session, review, "news");
        editor.NewDocument(); InstallBoundedContentReturns(gateway, session);
        for (var i = 0; i < 3; i++) { editor.Body = "clean original " + i; await editor.SaveDraftCommand.ExecuteAsync(null); }
        var old = editor.FormRecovery; var scope = editor.ContentRetentionScope; var held = editor.ContentSubmissions.ToArray(); var charged = scope.ChargedCustodyFrames;
        ReadContentCurrent(editor, old, current => Assert.Single(current.ImmutablePayload.Submissions)); Assert.Equal(1, scope.AcknowledgedHistoryCount);
        var account = session.Account!; var originalProfile = session.CurrentProfile!;
        if (profile) { session.CurrentProfile = session.Profiles[1]; session.CurrentProfile = originalProfile; }
        else { session.Account = account with { DisplayName = "later publication" }; session.Account = account; }
        editor.Body = "new actor raw"; var next = editor.FormRecovery;
        Assert.NotSame(old, next); Assert.Same(scope, editor.ContentRetentionScope); Assert.False(old.TryGetOwnedInputStamp(out _));
        Assert.Equal(charged, scope.ChargedCustodyFrames); Assert.Equal(1, scope.AcknowledgedHistoryCount);
        ReadContentCurrent(editor, next, current => Assert.Empty(current.ImmutablePayload.Submissions)); Assert.Equal("new actor raw", ContentCurrentValues(editor).Fields.Body);
        foreach (var work in held) { Assert.Contains(editor.ContentSubmissions, item => ReferenceEquals(item, work)); Assert.Same(old, work.OriginalRecovery); AssertContentCapturedValues(editor, work); }
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task ContentOwnedFailedActualReaderBlocksOriginalCleanCutUntilExactKnownFinalUseReturn(bool correction)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        session.CurrentProfile = session.CurrentProfile! with { CanProposeKnowledgeCorrection = true };
        using var review = new ActionReviewViewModel(session); using var editor = ContentMemoryEditor(session, review, correction ? "knowledge" : "news");
        var basis = ContentMemoryKnowledgeBasis();
        gateway.Route = async (request, ct) =>
        {
            if (correction)
            {
                var input = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.KnowledgeCorrectionInput)!;
                return Response(ContentMemoryProposal(basis, input), PlatformJsonContext.Default.KnowledgeCorrectionProposalDto);
            }
            var inputDocument = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.DocumentInput)!;
            return Response(BoundedContentResponse(request, inputDocument, session.CurrentProfile!.Id), PlatformJsonContext.Default.ContentDocumentDto);
        };
        async Task Submit(string body)
        {
            if (correction) { editor.Selected = basis; editor.ProposeCorrectionCommand.Execute(null); } else if (!editor.IsEditing) editor.NewDocument();
            editor.Body = body; await (correction ? editor.SubmitCorrectionCommand : editor.SaveDraftCommand).ExecuteAsync(null);
        }
        await Submit("first"); var first = editor.LastEditorSubmission!; await Submit("second");
        var recovery = first.OriginalRecovery; var reader = new object(); Assert.True(recovery.TryBorrowCapturedSnapshot(first.Frame!, editor, reader, out var borrow));
        var failure = new IOException("Original known Content reader failure");
        try { Assert.Equal("first", borrow!.Snapshot.ImmutablePayload.ImmutableRawInput.Fields.Body); throw failure; }
        catch (IOException error) { Assert.Same(failure, error); recovery.RecordSnapshotBorrowFailure(borrow!, reader, error); }
        Assert.False(recovery.TryReturnSnapshotBorrow(borrow!, editor, reader));
        await Submit("third with original reader held"); Assert.False(first.Frame!.IsExplicitlyRetired); Assert.Null(first.RetirementReceipt);
        Assert.Single(borrow!.Failures); Assert.Same(reader, borrow.Failures[0].OriginalReceiver); Assert.Same(failure, borrow.FirstFailure);
        Assert.False(recovery.TryReturnSnapshotBorrow(borrow, editor, reader, new IOException("not the same failure"), [new(reader, failure)]));
        // This original reader has ended all actual snapshot/derived use and acknowledges only its exact known failure.
        Assert.True(recovery.TryReturnSnapshotBorrow(borrow, editor, reader, failure, [new(reader, failure)]));
        await Submit("after exact reader final return"); Assert.True(first.Frame.IsExplicitlyRetired); Assert.NotNull(first.RetirementReceipt);
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task ContentBoundedManyCleanDraftOrCorrectionCommandsJoinActualTasksAndPreserveOneHistory(bool correction)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        if (correction) session.CurrentProfile = session.CurrentProfile! with { CanProposeKnowledgeCorrection = true };
        using var review = new ActionReviewViewModel(session); using var editor = ContentMemoryEditor(session, review, correction ? "knowledge" : "news");
        var basis = ContentMemoryKnowledgeBasis(); var id = Guid.NewGuid(); var sends = 0;
        var originals = new List<DocumentsViewModel.ContentEditorSubmission>();
        gateway.Route = (request, ct) => Send(request, ct);
        async Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken ct)
        {
            sends++;
            if (correction)
            {
                var input = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.KnowledgeCorrectionInput)!;
                return Response(ContentMemoryProposal(basis, input), PlatformJsonContext.Default.KnowledgeCorrectionProposalDto);
            }
            var document = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.DocumentInput)!;
            return Response(ContentMemoryResponse(document, session.CurrentProfile!.Id, id, sends), PlatformJsonContext.Default.ContentDocumentDto);
        }
        try
        {
            if (!correction) editor.NewDocument();
            for (var index = 0; index < 48; index++)
            {
                if (correction) { editor.Selected = basis; editor.ProposeCorrectionCommand.Execute(null); }
                editor.Body = "submitted body " + index;
                var full = (correction ? editor.SubmitCorrectionCommand : editor.SaveDraftCommand).ExecuteAsync(null); await full;
                var work = editor.LastEditorSubmission!; originals.Add(work);
                Assert.Same(full, work.CommandTask); Assert.Same(full, work.ActualFullTask); Assert.Same(full, work.Frame!.ActualFullTask);
                Assert.True(work.OriginalRequestTask!.IsCompletedSuccessfully); Assert.True(work.OriginalSendTask!.IsCompletedSuccessfully);
                Assert.True(work.ResponseAccepted); Assert.True(work.SendReturnObserved); Assert.NotNull(work.RequiredReturns);
                Assert.Same(work.ActualReturnedDto, work.DomainAcknowledgement); Assert.Null(work.FirstFailure); Assert.Null(work.BookkeepingFailure);
                Assert.Equal(!correction, work.BaselineAdopted); Assert.Equal("submitted body " + index, work.SubmittedValues!.Fields.Body);
                Assert.Equal(Math.Min(index + 1, 2), editor.ContentSubmissions.Count);
                ReadContentCurrent(editor, editor.FormRecovery, current => Assert.Equal(!correction && index > 1 ? 1 : 0, current.ImmutablePayload.Submissions.Count));
                Assert.Equal(index > 1 ? 1 : 0, editor.ContentRetentionScope.AcknowledgedHistoryCount);
                AssertContentCapturedValues(editor, work);
                Assert.Same(index == 0 ? null : originals[index - 1], work.Previous);
                if (index > 1) { Assert.True(originals[index - 2].Frame!.IsExplicitlyRetired); Assert.NotNull(originals[index - 2].RetirementReceipt); }
                Assert.False(work.Frame.IsExplicitlyRetired); Assert.False(editor.HasDraft);
                if (correction) { Assert.Same(work.ActualReturnedDto, editor.SelectedCorrection); Assert.False(editor.IsEditing); }
                else { Assert.Same(work.ActualReturnedDto, editor.Selected); Assert.Equal(id.ToString(), editor.CaptureDraft()["editorId"]!.GetValue<string>()); }
            }
            Assert.Equal(48, sends); Assert.Null(editor.ContentSubmissions[0].Previous);
            Assert.False(editor.FormRecovery.HasCurrentCheckpoint); Assert.False(review.IsOpen);
        }
        finally { await JoinContentOriginalsAsync(originals.Concat(editor.ContentSubmissions)); }
    }

    [AvaloniaFact]
    public async Task ContentBoundedPendingOriginalSurvivesSameOwnerRestoreAndLateReturnWithoutAnAcknowledgement()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = ContentMemoryEditor(session, review, "news");
        editor.NewDocument(); editor.Body = "old original"; var snapshot = editor.CaptureDraft();
        var started = PresentationSignal(); var release = PresentationSignal(); var sends = 0;
        gateway.Route = (request, ct) => Send(request, ct);
        async Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken ct)
        {
            var n = ++sends; var input = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.DocumentInput)!;
            if (n == 1) { started.TrySetResult(); await release.Task; }
            return Response(BoundedContentResponse(request, input, session.CurrentProfile!.Id), PlatformJsonContext.Default.ContentDocumentDto);
        }
        var oldFull = editor.SaveDraftCommand.ExecuteAsync(null);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var old = editor.LastEditorSubmission!; var send = old.OriginalSendTask;
            editor.IsBusy = false; editor.RestoreDraft(snapshot); editor.Body = "new restored draft";
            await editor.SaveDraftCommand.ExecuteAsync(null); var current = editor.LastEditorSubmission!; var selected = editor.Selected;
            Assert.False(oldFull.IsCompleted); Assert.Same(oldFull, old.Frame!.ActualFullTask); Assert.Same(send, old.OriginalSendTask);
            Assert.Contains(editor.ContentSubmissions, row => ReferenceEquals(row, old)); Assert.False(old.Frame.IsExplicitlyRetired);
            release.TrySetResult(); await oldFull;
            Assert.True(old.SendReturnObserved); Assert.True(old.ResponseAccepted); Assert.Null(old.DomainAcknowledgement); Assert.False(old.BaselineAdopted);
            Assert.Same(selected, editor.Selected); Assert.Same(current, editor.LastEditorSubmission); Assert.Equal("new restored draft", editor.Body);
            for (var i = 0; i < 24; i++) { editor.Body = "later clean " + i; await editor.SaveDraftCommand.ExecuteAsync(null); }
            Assert.Contains(editor.ContentSubmissions, row => ReferenceEquals(row, old)); Assert.False(old.Frame.IsExplicitlyRetired);
            Assert.Null(old.RetirementReceipt); Assert.Same(old, editor.ContentSubmissions.First());
        }
        finally { release.TrySetResult(); await oldFull; await JoinContentOriginalsAsync(editor.ContentSubmissions); }
    }

    [AvaloniaFact]
    public async Task ContentBoundedUnknownAncestorStaysInBothActualCustodyAndPreviousChainAfterLaterCleanCuts()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = ContentMemoryEditor(session, review, "news");
        editor.NewDocument(); editor.Body = "unknown original"; var original = new HttpRequestException("response lost after possible commit"); var sends = 0;
        gateway.Route = (request, ct) => Send(request, ct);
        async Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken ct)
        {
            if (++sends == 1) throw original;
            var input = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.DocumentInput)!;
            return Response(BoundedContentResponse(request, input, session.CurrentProfile!.Id), PlatformJsonContext.Default.ContentDocumentDto);
        }
        try
        {
            await editor.SaveDraftCommand.ExecuteAsync(null); var unknown = editor.LastEditorSubmission!;
            Assert.Same(original, unknown.FirstFailure); Assert.False(unknown.SendReturnObserved); Assert.Null(unknown.DomainAcknowledgement);
            for (var i = 0; i < 48; i++) { editor.Body = "new explicit action " + i; await editor.SaveDraftCommand.ExecuteAsync(null); }
            Assert.Equal(49, sends); Assert.Equal(3, editor.ContentSubmissions.Count);
            Assert.Same(unknown, editor.ContentSubmissions[0]); Assert.Same(unknown, editor.ContentSubmissions[1].Previous);
            Assert.Same(editor.ContentSubmissions[1], editor.LastEditorSubmission!.Previous);
            Assert.False(unknown.Frame!.IsExplicitlyRetired); Assert.Null(unknown.RetirementReceipt);
            Assert.True(unknown.OriginalSendTask!.IsFaulted); Assert.Same(original, unknown.Frame.FirstFailure);
        }
        finally { await JoinContentOriginalsAsync(editor.ContentSubmissions); }
    }

    [AvaloniaTheory]
    [InlineData("none")] [InlineData("raw")] [InlineData("raw-aba")]
    [InlineData("status")] [InlineData("status-aba")] [InlineData("discard")]
    public async Task ContentBoundedFullQuotaPreservesNewRawStatusAndActualDiscardWithoutASeventeenthSend(string change)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = ContentMemoryEditor(session, review, "news");
        editor.NewDocument(); var failure = new HttpRequestException("unknown original effects"); var sends = 0;
        gateway.Route = (_, _) => { sends++; return Task.FromException<HttpResponseMessage>(failure); };
        PropertyChangingEventHandler? listener = null;
        try
        {
            for (var i = 0; i < 16; i++) { editor.Body = "unknown input " + i; await editor.SaveDraftCommand.ExecuteAsync(null); }
            var last = editor.LastEditorSubmission; var held = editor.ContentSubmissions.ToArray();
            editor.Body = "keep editable input"; var body = editor.Body; var status = editor.Status; var fired = false;
            listener = (_, args) =>
            {
                if (args.PropertyName != nameof(editor.Status) || fired) return; fired = true;
                switch (change)
                {
                    case "raw": editor.Body = "newer raw"; break;
                    case "raw-aba": editor.Body = "newer raw"; editor.Body = body; break;
                    case "status": editor.Status = "newer status"; break;
                    case "status-aba": editor.Status = "newer status"; editor.Status = status; break;
                    case "discard": editor.DiscardDraftCommand.Execute(null); break;
                }
            };
            editor.PropertyChanging += listener; await editor.SaveDraftCommand.ExecuteAsync(null);
            editor.PropertyChanging -= listener; listener = null;
            Assert.True(fired); Assert.Equal(16, sends); Assert.Equal(16, editor.ContentSubmissions.Count); Assert.Same(last, editor.LastEditorSubmission);
            Assert.All(held, work => { Assert.Same(failure, work.FirstFailure); Assert.False(work.Frame!.IsExplicitlyRetired); Assert.Null(work.RetirementReceipt); });
            Assert.Equal(change switch { "raw" => "newer raw", "discard" => "", _ => body }, editor.Body);
            Assert.Equal(change switch { "none" => AppText.Get("ui.content.form.custody.full"), "status" => "newer status", _ => status }, editor.Status);
            editor.Body = "still editable after refusal"; Assert.Equal("still editable after refusal", editor.Body);
            Assert.Equal(16, sends); Assert.False(editor.FormRecovery.HasCurrentCheckpoint);
        }
        finally { if (listener is not null) editor.PropertyChanging -= listener; await JoinContentOriginalsAsync(editor.ContentSubmissions); }
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task ContentBoundedEnteredDiscardAndNestedEditorResetRetainOldCleanOriginalUntilTheirReturn(bool nested)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = ContentMemoryEditor(session, review, "news");
        editor.NewDocument(); editor.Body = "first"; InstallBoundedContentReturns(gateway, session);
        await editor.SaveDraftCommand.ExecuteAsync(null); var first = editor.LastEditorSubmission!;
        editor.Body = "second"; await editor.SaveDraftCommand.ExecuteAsync(null);
        Task? callbackTask = null; var fired = false; var nestedEntered = false;
        PropertyChangedEventHandler listener = (_, args) =>
        {
            if (args.PropertyName != nameof(editor.DraftCollections) || editor.IsEditing || fired) return;
            if (nested && !nestedEntered) { nestedEntered = true; editor.DiscardDraftCommand.Execute(null); return; }
            fired = true; editor.NewDocument(); editor.Body = "reset callback new input";
            callbackTask = editor.SaveDraftCommand.ExecuteAsync(null);
            Assert.False(first.Frame!.IsExplicitlyRetired); Assert.Null(first.RetirementReceipt);
            Assert.Contains(editor.ContentSubmissions, row => ReferenceEquals(row, first));
        };
        editor.PropertyChanged += listener;
        try
        {
            editor.DiscardDraftCommand.Execute(null); editor.PropertyChanged -= listener;
            Assert.True(fired); Assert.NotNull(callbackTask); await callbackTask; Assert.False(first.Frame!.IsExplicitlyRetired);
            editor.Body = "after actual reset return"; await editor.SaveDraftCommand.ExecuteAsync(null);
            Assert.True(first.Frame.IsExplicitlyRetired); Assert.NotNull(first.RetirementReceipt);
        }
        finally { editor.PropertyChanged -= listener; if (callbackTask is not null) await callbackTask; await JoinContentOriginalsAsync(editor.ContentSubmissions); }
    }

    [AvaloniaFact]
    public async Task ContentBoundedMismatchedCorrectionReturnAndCurrentSelectedProposalNeverSupplyUnreceivedAcknowledgement()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        session.CurrentProfile = session.CurrentProfile! with { CanProposeKnowledgeCorrection = true };
        using var review = new ActionReviewViewModel(session); using var editor = ContentMemoryEditor(session, review, "knowledge");
        var basis = ContentMemoryKnowledgeBasis(); editor.Selected = basis; editor.ProposeCorrectionCommand.Execute(null); editor.Body = "mismatched correction";
        var wrong = true;
        gateway.Route = (request, ct) => Send(request, ct);
        async Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken ct)
        {
            var input = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.KnowledgeCorrectionInput)!;
            var proposal = ContentMemoryProposal(basis, input); if (wrong) proposal = proposal with { DocumentId = Guid.NewGuid() };
            return Response(proposal, PlatformJsonContext.Default.KnowledgeCorrectionProposalDto);
        }
        try
        {
            await editor.SubmitCorrectionCommand.ExecuteAsync(null); var unknown = editor.LastEditorSubmission!;
            Assert.True(unknown.SendReturnObserved); Assert.False(unknown.ResponseAccepted); Assert.Null(unknown.DomainAcknowledgement);
            Assert.IsType<InvalidDataException>(unknown.FirstFailure); Assert.Empty(editor.Corrections);
            editor.DiscardDraftCommand.Execute(null); wrong = false; editor.Selected = basis; editor.ProposeCorrectionCommand.Execute(null); editor.Body = "correct original";
            await editor.SubmitCorrectionCommand.ExecuteAsync(null); var selected = editor.LastEditorSubmission!;
            Assert.Same(selected.ActualReturnedDto, selected.DomainAcknowledgement); Assert.Same(selected.ActualReturnedDto, editor.SelectedCorrection);
            // A later failed (not returned) original still must not release the current selected proposal.
            editor.Selected = basis; editor.ProposeCorrectionCommand.Execute(null); editor.StepTitle = "unsubmitted pending detail";
            await editor.SubmitCorrectionCommand.ExecuteAsync(null); editor.StepTitle = "";
            await editor.SubmitCorrectionCommand.ExecuteAsync(null);
            Assert.False(unknown.Frame!.IsExplicitlyRetired); Assert.Null(unknown.RetirementReceipt);
            Assert.False(selected.Frame!.IsExplicitlyRetired); Assert.Null(selected.RetirementReceipt);
        }
        finally { await JoinContentOriginalsAsync(editor.ContentSubmissions); }
    }

    [AvaloniaFact]
    public async Task ContentBoundedOriginalFullReturnCannotBeCertifiedInsideItsBusyReleaseCallback()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = ContentMemoryEditor(session, review, "news");
        editor.NewDocument(); editor.Body = "first"; InstallBoundedContentReturns(gateway, session); await editor.SaveDraftCommand.ExecuteAsync(null);
        editor.Body = "second"; await editor.SaveDraftCommand.ExecuteAsync(null); Task? callbackTask = null; var fired = false;
        PropertyChangedEventHandler listener = (_, args) =>
        {
            if (args.PropertyName != nameof(editor.IsBusy) || editor.IsBusy || fired) return; fired = true;
            var original = editor.LastEditorSubmission!; Assert.True(original.ResponseAccepted);
            Assert.False(original.ActualFullTask!.IsCompleted); Assert.False(original.OriginalRequestTask?.IsCompleted ?? false);
            editor.Body = "postlude callback input"; callbackTask = editor.SaveDraftCommand.ExecuteAsync(null);
            Assert.False(original.Frame!.IsExplicitlyRetired); Assert.Null(original.RetirementReceipt);
        };
        editor.PropertyChanged += listener;
        try
        {
            editor.Body = "third"; await editor.SaveDraftCommand.ExecuteAsync(null); editor.PropertyChanged -= listener;
            Assert.True(fired); Assert.NotNull(callbackTask); await callbackTask;
        }
        finally { editor.PropertyChanged -= listener; if (callbackTask is not null) await callbackTask; await JoinContentOriginalsAsync(editor.ContentSubmissions); }
    }

    [AvaloniaFact]
    public async Task ContentBoundedCopyFailureRetainsActualChargedReceiverAndOriginalFaultWithoutStaleSubmittedInput()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = ContentMemoryEditor(session, review, "news");
        editor.NewDocument(); var raw = new string('x', RawFormSnapshotLimits.MaximumFieldCodeUnits + 1); editor.Body = raw; var sends = 0;
        gateway.Route = (_, _) => { sends++; throw new InvalidOperationException("must not send"); };
        try
        {
            var actual = editor.SaveDraftCommand.ExecuteAsync(null); await Assert.ThrowsAsync<ArgumentException>(() => actual);
            var work = Assert.Single(editor.ContentSubmissions); Assert.Same(work, editor.LastEditorSubmission);
            Assert.Same(actual, work.CommandTask); Assert.Same(actual, work.ActualFullTask);
            Assert.NotNull(work.CaptureAdmission); Assert.True(work.CaptureAdmission.ReceiverConstructionAttempted);
            Assert.Same(work.CaptureFailure, work.CaptureAdmission.FirstConstructionFailure);
            Assert.Same(work.CaptureFailure, work.FirstFailure); Assert.Null(work.Frame); Assert.Null(work.SubmittedValues);
            Assert.Null(work.OriginalRequestTask); Assert.Null(work.OriginalSendTask); Assert.Equal(0, sends);
            Assert.Same(raw, editor.Body); Assert.True(editor.HasDraft); Assert.Null(work.DomainAcknowledgement);
        }
        finally { await JoinContentOriginalsAsync(editor.ContentSubmissions); }
    }

    private static ContentDocumentDto BoundedContentResponse(HttpRequestMessage original, DocumentInput input, Guid owner)
    {
        Guid? id = null;
        if (original.Method == HttpMethod.Put)
        {
            Assert.True(Guid.TryParse(original.RequestUri!.Segments.Last().Trim('/'), out var actual));
            id = actual;
        }
        return ContentMemoryResponse(input, owner, id, (input.ExpectedRevision ?? 0) + 1);
    }
    private static void InstallBoundedContentReturns(Gateway gateway, CloudSessionViewModel session)
    {
        gateway.Route = async (request, ct) =>
        {
            var input = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.DocumentInput)!;
            return Response(BoundedContentResponse(request, input, session.CurrentProfile!.Id), PlatformJsonContext.Default.ContentDocumentDto);
        };
    }
    private static async Task JoinContentOriginalsAsync(IEnumerable<DocumentsViewModel.ContentEditorSubmission> originals)
    {
        var rows = originals.Distinct().ToArray(); var seen = new HashSet<Task>(ReferenceEqualityComparer.Instance);
        // Preserve precisely asserted per-operation raw faults during teardown, including
        // the real outer raw-copy failure; a successful request wrapper never hides its send.
        var expected = rows.Where(row => row.FirstFailure is not null).Select(row => row.FirstFailure!)
            .Concat(rows.Where(row => row.CaptureFailure is not null).Select(row => row.CaptureFailure!)).ToHashSet(ReferenceEqualityComparer.Instance);
        bool Expected(Exception error) => expected.Contains(error) || error is AggregateException aggregate && aggregate.InnerExceptions.All(Expected);
        var unexpected = new List<Exception>();
        foreach (var row in rows)
            foreach (var original in new[] { row.CommandTask, row.ActualFullTask, row.OriginalRequestTask, row.OriginalSendTask })
            {
                if (original is null || !seen.Add(original)) continue;
                try { await original; } catch (Exception error) { if (!Expected(error)) unexpected.Add(error); }
            }
        if (unexpected.Count != 0) throw new AggregateException(unexpected);
    }
}
