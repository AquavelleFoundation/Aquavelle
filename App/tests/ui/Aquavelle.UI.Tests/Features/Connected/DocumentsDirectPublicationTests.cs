// SPDX-License-Identifier: MPL-2.0
using System.Collections.Specialized;
using System.ComponentModel;
using System.Net;
using System.Text.Json;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Content;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Platform;
using Avalonia.Headless.XUnit;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Features.Connected;

// Actual public commands and synthetic DTO transport. UNRUN_NOT_PARSED_NOT_COMPILED.
// Eight-family cases are followed by the real R867 Documents preparation/approval handoff cases.
public sealed partial class CloudSessionTests
{
    private sealed class DirectDocumentCase(DocumentsViewModel editor, ActionReviewViewModel review, IntentPlayback playback) : IDisposable
    {
        internal DocumentsViewModel Editor { get; } = editor;
        internal ActionReviewViewModel Review { get; } = review;
        internal IntentPlayback Player { get; } = playback;
        internal required ContentDocumentDto Source { get; init; }
        internal required KnowledgeCorrectionProposalDto Proposal { get; init; }
        internal required Func<Task> Submit { get; init; }
        internal required string Path { get; init; }
        internal required HttpMethod Method { get; init; }
        internal required Func<HttpResponseMessage> Reply { get; init; }
        internal required Action Aba { get; init; }
        internal required Action VerifyCurrent { get; init; }
        public void Dispose()
        {
            var cleanup = new PresentationCleanup(); cleanup.Attempt(Editor.Dispose);
            cleanup.Attempt(Review.Dispose); cleanup.ThrowIfFailed();
        }
    }
    private DirectDocumentCase DirectDocument(string family, CloudSessionViewModel session)
    {
        var review = new ActionReviewViewModel(session); var player = new IntentPlayback();
        var editor = new DocumentsViewModel(session, review,
            new AppLocaleService(Path.Combine(_directory, "direct-doc-" + Guid.NewGuid().ToString("N") + ".json")),
            new NoFiles(), player, ["knowledge"]);
        var media = new MediaDto { Id = Guid.NewGuid(), Revision = 4, ContentType = "video/mp4", Url = "https://media.example/ready.mp4", Status = "ready" };
        var source = ReviewerRootDocument(session.CurrentProfile!.Id) with { Media = [media] };
        editor.Selected = source; editor.ReportReason = "rights"; editor.ReportDetails = "Exact bounded report details";
        editor.TranslationLanguage = "te"; editor.TranslationTitle = "Exact title";
        editor.TranslationSummary = "Exact summary"; editor.TranslationBody = "Exact body";
        var input = new KnowledgeCorrectionInput(source.Revision, source.Title, source.Summary, source.Body, source.Language,
            source.Tags, source.Sources, source.Knowledge!);
        var proposal = ContentMemoryProposal(source, input); var updated = proposal with { Status = "cancelled", Revision = proposal.Revision + 1 };
        editor.Corrections.Add(proposal); editor.SelectedCorrection = proposal;
        var path = family switch
        {
            "cancel" => $"/api/v1/content/correction-proposals/{proposal.Id:D}/cancel",
            "play" => $"/api/v1/content/media/{media.Id:D}/playback",
            "translation" => $"/api/v1/content/documents/{source.Id:D}/translations",
            _ => $"/api/v1/content/documents/{source.Id:D}/" + (family == "report" ? "report" : "bookmark")
        };
        return new(editor, review, player)
        {
            Source = source, Proposal = proposal, Path = path, Method = family == "remove" ? HttpMethod.Delete : HttpMethod.Post,
            Submit = () => family switch
            {
                "cancel" => editor.CancelCorrectionCommand.ExecuteAsync(null), "play" => editor.PlayCommand.ExecuteAsync(null),
                "translation" => editor.SubmitTranslationCommand.ExecuteAsync(null), "report" => editor.ReportCommand.ExecuteAsync(null),
                "remove" => editor.RemoveBookmarkCommand.ExecuteAsync(null), _ => editor.BookmarkCommand.ExecuteAsync(null)
            },
            Reply = () => family == "cancel" ? PresentationJson(updated, PlatformJsonContext.Default.KnowledgeCorrectionProposalDto)
                : family == "play" ? PresentationJson(media, PlatformJsonContext.Default.MediaDto) : new(HttpStatusCode.NoContent),
            Aba = () =>
            {
                if (family == "cancel") { editor.SelectedCorrection = proposal with { Revision = proposal.Revision + 1 }; editor.SelectedCorrection = proposal; }
                else if (family == "translation") { var raw = editor.TranslationBody; editor.TranslationBody = "Later body"; editor.TranslationBody = raw; }
                else { editor.Selected = source with { Revision = source.Revision + 1 }; editor.Selected = source; }
            },
            VerifyCurrent = () =>
            {
                Assert.False(editor.IsBusy); Assert.False(review.IsOpen);
                if (family == "cancel") { Assert.Equal(updated.Id, editor.SelectedCorrection!.Id); Assert.Equal("cancelled", editor.SelectedCorrection.Status); Assert.Equal(2, editor.SelectedCorrection.Revision); }
                else if (family == "translation")
                { Assert.Equal("", editor.TranslationTitle); Assert.Equal("", editor.TranslationSummary); Assert.Equal("", editor.TranslationBody); Assert.Equal("te", editor.TranslationLanguage); }
                else if (family == "play") { Assert.Equal(media.Id, Assert.Single(player.Requests).MediaId); Assert.True(player.OriginalOpen.IsCompletedSuccessfully); }
                else Assert.Equal(AppText.Get(family == "report" ? "ui.report.submitted.for.moderation" : family == "remove" ? "ui.bookmark.removed" : "ui.bookmark.saved"), editor.Status);
            }
        };
    }
    private static readonly string[] DirectDocumentFamilies = ["cancel", "bookmark", "remove", "report", "translation", "play"];
    public static IEnumerable<object[]> DirectDocumentCurrentCases() => DirectDocumentFamilies.Select(name => new object[] { name });
    public static IEnumerable<object[]> DirectDocumentBusyCases() => DirectDocumentFamilies.SelectMany(name => new[] { false, true }.Select(changed => new object[] { name, changed }));
    public static IEnumerable<object[]> DirectDocumentPendingCases() => DirectDocumentFamilies.SelectMany(name => new[] { "input-aba", "actor-aba", "clear", "dispose" }.Select(boundary => new object[] { name, boundary }));

    [AvaloniaTheory] [MemberData(nameof(DirectDocumentCurrentCases))]
    public async Task DirectDocumentCurrentCommandsKeepTheirExactWireOperandsAndRealPositiveBehavior(string family)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock); using var f = DirectDocument(family, session);
        var calls = 0; string? wire = null;
        gateway.Route = async (request, ct) =>
        {
            calls++; Assert.Equal(f.Path, request.RequestUri!.AbsolutePath); Assert.Equal(f.Method, request.Method);
            if (request.Content is not null) wire = await request.Content.ReadAsStringAsync(ct); return f.Reply();
        };
        await f.Submit(); Assert.Equal(1, calls); f.VerifyCurrent();
        if (family is "report" or "translation" or "cancel")
        {
            using var data = JsonDocument.Parse(wire!);
            if (family == "report") { Assert.Equal("rights", data.RootElement.GetProperty("reason").GetString()); Assert.Equal("Exact bounded report details", data.RootElement.GetProperty("details").GetString()); }
            else if (family == "cancel") Assert.Equal(f.Proposal.Revision, data.RootElement.GetProperty("expectedRevision").GetInt64());
            else
            {
                Assert.Equal("te", data.RootElement.GetProperty("language").GetString()); Assert.Equal("Exact title", data.RootElement.GetProperty("title").GetString());
                Assert.Equal("Exact summary", data.RootElement.GetProperty("summary").GetString()); Assert.Equal("Exact body", data.RootElement.GetProperty("body").GetString());
                Assert.Equal(f.Source.Revision, data.RootElement.GetProperty("sourceRevision").GetInt64()); Assert.Equal("unreviewed", data.RootElement.GetProperty("quality").GetString());
            }
        }
    }
    [AvaloniaTheory] [MemberData(nameof(DirectDocumentBusyCases))]
    public async Task DirectDocumentBusyCallbacksCannotRetargetTheOriginalClickedOperand(string family, bool changed)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock); using var f = DirectDocument(family, session);
        var fired = false; var calls = 0; gateway.Route = (_, _) => { calls++; return Task.FromResult(f.Reply()); };
        void Replace(string? name)
        {
            if (fired || name != nameof(f.Editor.IsBusy) || changed && !f.Editor.IsBusy) return;
            fired = true; f.Aba(); f.Editor.Status = "Later clicked input";
        }
        PropertyChangingEventHandler before = (_, args) => { if (!changed) Replace(args.PropertyName); };
        PropertyChangedEventHandler after = (_, args) => { if (changed) Replace(args.PropertyName); };
        f.Editor.PropertyChanging += before; f.Editor.PropertyChanged += after; Task? actual = null; Exception? first = null;
        try { actual = f.Submit(); await actual; Assert.True(fired); Assert.Equal(0, calls); Assert.Equal("Later clicked input", f.Editor.Status); Assert.False(f.Editor.IsBusy); }
        catch (Exception error) { first = error; throw; }
        finally { await SettlePostReturn(first, () => { f.Editor.PropertyChanging -= before; f.Editor.PropertyChanged -= after; }, actual); }
    }
    [AvaloniaTheory] [MemberData(nameof(DirectDocumentPendingCases))]
    public async Task DirectDocumentReturnedOriginalResultCannotResumeIntoALaterInputActorOrClearedView(string family, string boundary)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock); using var f = DirectDocument(family, session);
        var started = PresentationSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reply = f.Reply(); var calls = 0; gateway.Route = (request, _) => { Assert.Equal(f.Path, request.RequestUri!.AbsolutePath); calls++; started.TrySetResult(); return response.Task; };
        Task? original = null; Exception? first = null;
        try
        {
            original = f.Submit(); await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            if (boundary == "input-aba") f.Aba();
            else if (boundary == "actor-aba") { var actor = session.CurrentProfile; session.CurrentProfile = session.Profiles[1]; session.CurrentProfile = actor; }
            else if (boundary == "clear") f.Editor.ClearPrivateContext(); else f.Editor.Dispose();
            f.Editor.Status = "Later view owns status"; response.TrySetResult(reply); await original;
            Assert.Equal(1, calls); Assert.Equal("Later view owns status", f.Editor.Status); Assert.Empty(f.Player.Requests);
            if (family == "translation" && boundary == "input-aba") Assert.Equal("Exact body", f.Editor.TranslationBody);
            if (family == "cancel" && boundary == "input-aba") Assert.Equal("proposed", f.Editor.SelectedCorrection!.Status);
        }
        catch (Exception error) { first = error; throw; }
        finally { response.TrySetResult(reply); await SettlePostReturn(first, () => { }, original); }
    }
    [AvaloniaTheory] [MemberData(nameof(DirectDocumentCurrentCases))]
    public async Task DirectDocumentKnownReturnRetainsRawObserverFirstAndDoesNotResend(string family)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock); using var f = DirectDocument(family, session);
        var calls = 0; gateway.Route = (_, _) => { calls++; return Task.FromResult(f.Reply()); };
        var failure = new IOException("Actual document result observer"); var armed = true;
        var name = family == "cancel" ? nameof(f.Editor.SelectedCorrection) : family == "translation" ? nameof(f.Editor.TranslationTitle) : nameof(f.Editor.Status);
        PropertyChangingEventHandler before = (_, args) => { if (armed && args.PropertyName == name) { armed = false; throw failure; } };
        f.Editor.PropertyChanging += before; Task? original = null; Exception? observed = null; Exception? first = null;
        try
        {
            original = f.Submit(); observed = await Assert.ThrowsAsync<IOException>(async () => await original);
            Assert.Same(failure, observed); Assert.Equal(1, calls); Assert.False(f.Editor.IsBusy);
            Assert.Equal(AppText.Get("ui.operation.response.received.presentation.failed"), f.Editor.Status);
        }
        catch (Exception error) { first = error; throw; }
        finally { await SettlePostReturn(first, () => f.Editor.PropertyChanging -= before, original, observed); }
    }
    [AvaloniaFact]
    public async Task TranslationClearPublishesOneCoherentThreeFieldRootAndKeepsItsLanguage()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock); using var f = DirectDocument("translation", session);
        gateway.Route = (_, _) => Task.FromResult(f.Reply()); var noticed = new List<string>();
        PropertyChangedEventHandler changed = (_, args) =>
        {
            if (args.PropertyName is not (nameof(f.Editor.TranslationTitle) or nameof(f.Editor.TranslationSummary) or nameof(f.Editor.TranslationBody))) return;
            noticed.Add(args.PropertyName!); Assert.Equal("", f.Editor.TranslationTitle); Assert.Equal("", f.Editor.TranslationSummary); Assert.Equal("", f.Editor.TranslationBody);
            Assert.Equal("te", f.Editor.TranslationLanguage);
        };
        f.Editor.PropertyChanged += changed;
        try { await f.Submit(); Assert.Equal(new[] { nameof(f.Editor.TranslationTitle), nameof(f.Editor.TranslationSummary), nameof(f.Editor.TranslationBody) }, noticed); }
        finally { f.Editor.PropertyChanged -= changed; }
    }
    [AvaloniaTheory]
    [InlineData(false, false)] [InlineData(false, true)] [InlineData(true, false)] [InlineData(true, true)]
    public async Task TranslationOwnedClearDoesNotConsumeANestedRawEditAsItsOwnNotification(bool changed, bool otherField)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock); using var f = DirectDocument("translation", session);
        gateway.Route = (_, _) => Task.FromResult(f.Reply()); var fired = false;
        void Edit(string? name)
        {
            if (fired || name != nameof(f.Editor.TranslationTitle)) return; fired = true;
            if (otherField) f.Editor.Title = "Later raw editor title"; else f.Editor.TranslationBody = "Later exact translation";
            f.Editor.Status = "Later raw input status";
        }
        PropertyChangingEventHandler before = (_, args) => { if (!changed) Edit(args.PropertyName); };
        PropertyChangedEventHandler after = (_, args) => { if (changed) Edit(args.PropertyName); };
        f.Editor.PropertyChanging += before; f.Editor.PropertyChanged += after; Task? original = null; Exception? first = null;
        try
        {
            original = f.Submit(); await original; Assert.True(fired); Assert.Equal("Later raw input status", f.Editor.Status);
            if (otherField) Assert.Equal("Later raw editor title", f.Editor.Title); else Assert.Equal("Later exact translation", f.Editor.TranslationBody);
            Assert.Equal(changed ? "" : "Exact title", f.Editor.TranslationTitle); Assert.Equal(changed ? "" : "Exact summary", f.Editor.TranslationSummary);
        }
        catch (Exception error) { first = error; throw; }
        finally { await SettlePostReturn(first, () => { f.Editor.PropertyChanging -= before; f.Editor.PropertyChanged -= after; }, original); }
    }
    [AvaloniaTheory] [InlineData("reason")] [InlineData("language")]
    public async Task NamedDocumentWireOperandAbaBeforeBusyCannotBeReboundToTheLaterLiveValue(string operand)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock); using var f = DirectDocument(operand == "reason" ? "report" : "translation", session);
        var calls = 0; gateway.Route = (_, _) => { calls++; return Task.FromResult(f.Reply()); }; var fired = false;
        PropertyChangingEventHandler before = (_, args) =>
        {
            if (fired || args.PropertyName != nameof(f.Editor.IsBusy)) return; fired = true;
            if (operand == "reason") { var value = f.Editor.ReportReason; f.Editor.ReportReason = "spam"; f.Editor.ReportReason = value; }
            else { var value = f.Editor.TranslationLanguage; f.Editor.TranslationLanguage = "fr"; f.Editor.TranslationLanguage = value; }
        };
        f.Editor.PropertyChanging += before;
        try { await f.Submit(); Assert.True(fired); Assert.Equal(0, calls); }
        finally { f.Editor.PropertyChanging -= before; }
    }
    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task CancelCorrectionOwnsBindingNullButCannotSelectAcrossALaterReplaceCallback(bool laterChoice)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock); using var f = DirectDocument("cancel", session);
        var other = f.Proposal with { Id = Guid.NewGuid(), Revision = 9 }; gateway.Route = (_, _) => Task.FromResult(f.Reply()); var reset = false;
        NotifyCollectionChangedEventHandler changed = (_, args) =>
        {
            if (args.Action != NotifyCollectionChangedAction.Replace) return; reset = true;
            f.Editor.SelectedCorrection = laterChoice ? other : null;
            if (laterChoice) f.Editor.Status = "Later correction selection";
        };
        f.Editor.Corrections.CollectionChanged += changed;
        try
        {
            await f.Submit(); Assert.True(reset); Assert.Equal("cancelled", Assert.Single(f.Editor.Corrections).Status);
            if (laterChoice) { Assert.Same(other, f.Editor.SelectedCorrection); Assert.Equal("Later correction selection", f.Editor.Status); }
            else { Assert.Equal(f.Proposal.Id, f.Editor.SelectedCorrection!.Id); Assert.Equal("cancelled", f.Editor.SelectedCorrection.Status); }
        }
        finally { f.Editor.Corrections.CollectionChanged -= changed; }
    }
    [AvaloniaTheory] [InlineData("none")] [InlineData("pending-choice")] [InlineData("row-choice")] [InlineData("binding-null")]
    public async Task ExistingCorrectionSubmissionRetainsItsOriginalRowButNotALaterSelection(string boundary)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock);
        session.CurrentProfile = session.CurrentProfile! with { CanProposeKnowledgeCorrection = true };
        using var review = new ActionReviewViewModel(session); using var editor = ContentMemoryEditor(session, review, "knowledge");
        var basis = ContentMemoryKnowledgeBasis(); editor.Selected = basis; editor.ProposeCorrectionCommand.Execute(null); editor.Body = "Exact proposed correction";
        var other = ContentMemoryProposal(basis, new(basis.Revision, basis.Title, basis.Summary, basis.Body, basis.Language, basis.Tags, basis.Sources, basis.Knowledge!));
        editor.Corrections.Add(other); editor.SelectedCorrection = other;
        var started = PresentationSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        KnowledgeCorrectionProposalDto? returned = null;
        gateway.Route = async (request, ct) =>
        {
            Assert.Equal($"/api/v1/content/documents/{basis.Id:D}/correction-proposals", request.RequestUri!.AbsolutePath);
            var input = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.KnowledgeCorrectionInput)!;
            returned = ContentMemoryProposal(basis, input); started.TrySetResult(); return await response.Task;
        };
        var later = other with { Id = Guid.NewGuid(), Revision = 10 }; var callback = false;
        NotifyCollectionChangedEventHandler changed = (_, args) =>
        {
            if (args.Action != NotifyCollectionChangedAction.Add) return;
            if (boundary == "row-choice") { callback = true; editor.SelectedCorrection = later; }
            else if (boundary == "binding-null") { callback = true; editor.SelectedCorrection = null; }
        };
        editor.Corrections.CollectionChanged += changed; Task? original = null; Exception? first = null;
        try
        {
            original = editor.SubmitCorrectionCommand.ExecuteAsync(null); await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var work = editor.LastEditorSubmission!;
            if (boundary == "pending-choice") editor.SelectedCorrection = later;
            response.TrySetResult(PresentationJson(returned!, PlatformJsonContext.Default.KnowledgeCorrectionProposalDto)); await original;
            Assert.Same(original, work.ActualFullTask); Assert.True(work.SendReturnObserved); Assert.True(work.ResponseAccepted); Assert.NotNull(work.ActualReturnedDto);
            Assert.Contains(editor.Corrections, row => row.Id == returned!.Id);
            if (boundary is "pending-choice" or "row-choice") Assert.Same(later, editor.SelectedCorrection);
            else Assert.Equal(returned!.Id, editor.SelectedCorrection!.Id);
            if (boundary is "row-choice" or "binding-null") Assert.True(callback);
        }
        catch (Exception error) { first = error; throw; }
        finally
        {
            response.TrySetResult(PresentationJson(returned ?? other, PlatformJsonContext.Default.KnowledgeCorrectionProposalDto));
            await SettlePostReturn(first, () => editor.Corrections.CollectionChanged -= changed, original);
        }
    }
    [AvaloniaFact]
    public async Task DocumentPlaybackRetainsTheActualCancellableCloseAndOriginalOpenTasks()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock); using var f = DirectDocument("play", session);
        gateway.Route = (_, _) => Task.FromResult(f.Reply());
        var closeEntered = PresentationSignal(); var closing = PresentationSignal(); var openEntered = PresentationSignal(); var opening = PresentationSignal();
        f.Editor.PlaybackCloseBarrier = () => { closeEntered.TrySetResult(); return closing.Task; };
        f.Player.Open = (_, _) => { openEntered.TrySetResult(); return opening.Task; };
        Task? original = null; Exception? first = null;
        try
        {
            original = f.Submit(); await closeEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); Assert.False(original.IsCompleted);
            closing.TrySetResult(); await openEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.False(original.IsCompleted); Assert.Same(opening.Task, f.Player.OriginalOpen);
            opening.TrySetResult(); await original; Assert.Single(f.Player.Requests); Assert.False(f.Editor.IsBusy);
        }
        catch (Exception error) { first = error; throw; }
        finally { closing.TrySetResult(); opening.TrySetResult(); await SettlePostReturn(first, () => { }, original); }
    }
    [AvaloniaTheory] [InlineData("source")] [InlineData("project")]
    public async Task ActualDocumentLinksRefuseNonHttpsBeforeAnyBrowserLaunchAndRetainRawFailure(string kind)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock); using var f = DirectDocument("bookmark", session);
        if (kind == "source") f.Editor.SelectedSource = new() { Url = "http://refused.example/reference", Title = "Synthetic", License = "CC0" };
        else f.Editor.Selected = f.Source with { Kind = "showcase", Knowledge = null, Showcase = new("article", "idea", "http://refused.example/project", null, []) };
        var calls = 0; gateway.Route = (_, _) => { calls++; throw new InvalidOperationException("Source links have no gateway call"); };
        Task? original = null; Exception? first = null; Exception? observed = null;
        try
        {
            original = kind == "source" ? f.Editor.OpenSourceCommand.ExecuteAsync(null) : f.Editor.OpenProjectSourceCommand.ExecuteAsync(null);
            observed = await Assert.ThrowsAsync<ArgumentException>(async () => await original);
            Assert.Equal(AppText.Get("ui.choose.a.valid.https.source.or.transcript.link"), observed.Message);
            Assert.Equal(observed.Message, f.Editor.Status); Assert.Equal(0, calls); Assert.False(f.Editor.IsBusy);
        }
        catch (Exception error) { first = error; throw; }
        finally { await SettlePostReturn(first, () => { }, original, observed); }
    }
    [AvaloniaFact]
    public async Task ActualHeadlessMissingBrowserReportsUnsupportedInsteadOfClaimingALinkOpened()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock); using var f = DirectDocument("bookmark", session);
        Assert.Null(NativeHost.TopLevel); // refuse to enter a real launcher if this headless fixture contract changes
        f.Editor.SelectedSource = new() { Url = "https://refused.example/reference", Title = "Synthetic", License = "CC0" };
        Task? original = null; Exception? first = null; Exception? observed = null;
        try
        {
            original = f.Editor.OpenSourceCommand.ExecuteAsync(null); observed = await Assert.ThrowsAsync<NotSupportedException>(async () => await original);
            Assert.Equal(AppText.Get("ui.no.browser.launcher.is.available"), observed.Message); Assert.Equal(observed.Message, f.Editor.Status);
        }
        catch (Exception error) { first = error; throw; }
        finally { await SettlePostReturn(first, () => { }, original, observed); }
    }
    [AvaloniaTheory] [InlineData("wrong-media")] [InlineData("missing-caption")] [InlineData("wrong-revision")] [InlineData("invalid-link")]
    public async Task TranscriptUsesOnlyTheExactCurrentMediaApprovedCaptionAndActualHttpsLink(string boundary)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock); using var f = DirectDocument("bookmark", session);
        var media = f.Source.Media[0]; var caption = new CaptionDto("en", "reviewed", "https://captions.example/sidecar", "http://refused.example/transcript")
            { Id = Guid.NewGuid(), Status = "approved", SourceRevision = media.Revision };
        f.Editor.SelectedCaption = caption;
        var granted = media with { Captions = [boundary == "wrong-revision" ? caption with { SourceRevision = media.Revision + 1 } : caption] };
        if (boundary == "wrong-media") granted = granted with { Id = Guid.NewGuid() };
        if (boundary == "missing-caption") granted = granted with { Captions = [] };
        var calls = 0; gateway.Route = (request, _) =>
        { calls++; Assert.Equal($"/api/v1/content/media/{media.Id:D}/playback", request.RequestUri!.AbsolutePath); return Task.FromResult(PresentationJson(granted, PlatformJsonContext.Default.MediaDto)); };
        Task? original = null; Exception? first = null; Exception? observed = null;
        try
        {
            original = f.Editor.OpenTranscriptCommand.ExecuteAsync(null);
            if (boundary == "invalid-link") observed = await Assert.ThrowsAsync<ArgumentException>(async () => await original);
            else await original;
            Assert.Equal(1, calls); Assert.False(f.Editor.IsBusy);
            Assert.Equal(AppText.Get(boundary == "wrong-media" ? "ui.media.playback.selection.mismatch" : boundary == "invalid-link"
                ? "ui.choose.a.valid.https.source.or.transcript.link" : "ui.this.approved.transcript.is.no.longer.available.for.the.current.media.revision"), f.Editor.Status);
        }
        catch (Exception error) { first = error; throw; }
        finally { await SettlePostReturn(first, () => { }, original, observed); }
    }

    [AvaloniaTheory] [InlineData("caption-aba")] [InlineData("media-aba")] [InlineData("actor-aba")] [InlineData("clear")]
    public async Task PendingTranscriptCannotOpenAfterItsActualMediaCaptionOrActorRetires(string boundary)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock); using var f = DirectDocument("bookmark", session);
        var media = f.Source.Media[0]; var caption = new CaptionDto("en", "reviewed", "https://captions.example/sidecar", "http://refused.example/never-open")
            { Id = Guid.NewGuid(), Status = "approved", SourceRevision = media.Revision };
        f.Editor.SelectedCaption = caption;
        var grant = media with { Captions = [caption] }; var started = PresentationSignal();
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously); var calls = 0;
        gateway.Route = (_, _) => { calls++; started.TrySetResult(); return response.Task; };
        Task? original = null; Exception? first = null;
        try
        {
            original = f.Editor.OpenTranscriptCommand.ExecuteAsync(null); await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            if (boundary == "caption-aba") { f.Editor.SelectedCaption = caption with { Id = Guid.NewGuid() }; f.Editor.SelectedCaption = caption; }
            else if (boundary == "media-aba") { f.Editor.SelectedMedia = media with { Revision = media.Revision + 1 }; f.Editor.SelectedMedia = media; }
            else if (boundary == "actor-aba") { var actor = session.CurrentProfile; session.CurrentProfile = session.Profiles[1]; session.CurrentProfile = actor; }
            else f.Editor.ClearPrivateContext();
            f.Editor.Status = "Later transcript context";
            response.TrySetResult(PresentationJson(grant, PlatformJsonContext.Default.MediaDto)); await original;
            Assert.Equal(1, calls); Assert.Equal("Later transcript context", f.Editor.Status); Assert.False(f.Editor.IsBusy);
        }
        catch (Exception error) { first = error; throw; }
        finally { response.TrySetResult(PresentationJson(grant, PlatformJsonContext.Default.MediaDto)); await SettlePostReturn(first, () => { }, original); }
    }
    [AvaloniaTheory] [InlineData("transcript")] [InlineData("source")] [InlineData("project")]
    public async Task BrowserEntryDoesNotSurviveABusyCallbackInputAba(string kind)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock); using var f = DirectDocument("bookmark", session);
        var caption = new CaptionDto("en", "reviewed", "https://captions.example/sidecar", "http://refused.example/transcript") { Id = Guid.NewGuid(), Status = "approved" };
        f.Editor.SelectedCaption = caption;
        f.Editor.SelectedSource = new() { Url = "http://refused.example/source", Title = "Source", License = "CC0" };
        f.Editor.Selected = f.Source with { Kind = "showcase", Knowledge = null, Showcase = new("article", "idea", "http://refused.example/project", null, []) };
        // Selected's real hook replaced the source projection; install this exact test operand afterward.
        f.Editor.SelectedSource = new() { Url = "http://refused.example/source", Title = "Source", License = "CC0" };
        var calls = 0; var fired = false; gateway.Route = (_, _) => { calls++; throw new InvalidOperationException("Retired browser ingress must not reach a grant"); };
        PropertyChangingEventHandler before = (_, args) =>
        {
            if (fired || args.PropertyName != nameof(f.Editor.IsBusy)) return; fired = true;
            if (kind == "transcript") { var value = f.Editor.SelectedCaption; f.Editor.SelectedCaption = caption with { Id = Guid.NewGuid() }; f.Editor.SelectedCaption = value; }
            else if (kind == "source") { var value = f.Editor.SelectedSource; f.Editor.SelectedSource = value! with { Title = "Later" }; f.Editor.SelectedSource = value; }
            else { var value = f.Editor.Selected!; f.Editor.Selected = value with { Revision = value.Revision + 1 }; f.Editor.Selected = value; }
            f.Editor.Status = "New browser input";
        };
        f.Editor.PropertyChanging += before; Task? original = null; Exception? first = null;
        try
        {
            original = kind == "transcript" ? f.Editor.OpenTranscriptCommand.ExecuteAsync(null) : kind == "source"
                ? f.Editor.OpenSourceCommand.ExecuteAsync(null) : f.Editor.OpenProjectSourceCommand.ExecuteAsync(null);
            await original; Assert.True(fired); Assert.Equal(0, calls); Assert.Equal("New browser input", f.Editor.Status);
        }
        catch (Exception error) { first = error; throw; }
        finally { await SettlePostReturn(first, () => f.Editor.PropertyChanging -= before, original); }
    }

    private static PreparedActionDto DirectDocumentPublication(CloudSessionViewModel session, ContentDocumentDto row) => new()
    {
        Id = Guid.NewGuid(), OwnerProfileId = session.CurrentProfile!.Id, CapabilityId = "content.publish",
        ResourceId = row.Id, ResourceRevision = row.Revision, Summary = "Publish the original server draft",
        PayloadSha256 = new('a', 64), ApprovalToken = "synthetic-document-approval",
        Arguments = JsonSerializer.SerializeToElement(new { documentId = row.Id, expectedRevision = row.Revision }),
        ExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(10)
    };
    [AvaloniaTheory] [InlineData("discard")] [InlineData("raw-aba")] [InlineData("actor-aba")] [InlineData("already-dirty")]
    public async Task DocumentPublicationCapturesItsActualEditorBeforeBusyAndPreservesPreflight(string boundary)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock);
        using var review = new ActionReviewViewModel(session); using var editor = ReviewerRootEditor(session, review);
        var row = ReviewerRootDocument(session.CurrentProfile!.Id); Assert.True(editor.TryEditDraft(row)); Assert.False(editor.HasDraft);
        if (boundary == "already-dirty") editor.Title = "Unsent edit";
        var calls = 0; var fired = false; gateway.Route = (_, _) => { calls++; throw new InvalidOperationException("Retired/dirty editor must not prepare"); };
        PropertyChangingEventHandler before = (_, args) =>
        {
            if (boundary == "already-dirty" || fired || args.PropertyName != nameof(editor.IsBusy)) return; fired = true;
            if (boundary == "discard") editor.DiscardDraftCommand.Execute(null);
            else if (boundary == "raw-aba") { var value = editor.Title; editor.Title = "Later input"; editor.Title = value; }
            else { var actor = session.CurrentProfile; session.CurrentProfile = session.Profiles[1]; session.CurrentProfile = actor; }
        };
        editor.PropertyChanging += before; Task? original = null; Exception? first = null;
        try
        {
            original = editor.PreparePublicationCommand.ExecuteAsync(null); await original;
            Assert.Equal(0, calls); Assert.False(review.IsOpen); Assert.False(editor.IsBusy);
            if (boundary == "already-dirty") { Assert.True(editor.HasDraft); Assert.Equal(AppText.Get("ui.save.current.changes.before.preparing.publication"), editor.Status); }
            else Assert.True(fired);
        }
        catch (Exception error) { first = error; throw; }
        finally { await SettlePostReturn(first, () => editor.PropertyChanging -= before, original); }
    }
    [AvaloniaTheory]
    [InlineData("pending-aba")] [InlineData("pending-discard")] [InlineData("summary-changing")] [InlineData("summary-changed")]
    [InlineData("wrong-id")] [InlineData("wrong-revision")] [InlineData("wrong-capability")]
    public async Task ActualDocumentPresentOwnedRetainsTheOriginalEditorAcrossPendingAndBorrowedReviewEvents(string boundary)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock);
        using var review = new ActionReviewViewModel(session); using var editor = ReviewerRootEditor(session, review);
        var row = ReviewerRootDocument(session.CurrentProfile!.Id); Assert.True(editor.TryEditDraft(row));
        var action = DirectDocumentPublication(session, row);
        if (boundary == "wrong-id") action = action with { ResourceId = Guid.NewGuid() };
        else if (boundary == "wrong-revision") action = action with { ResourceRevision = row.Revision + 1 };
        else if (boundary == "wrong-capability") action = action with { CapabilityId = "content.other" };
        var started = PresentationSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously); var calls = 0; var fired = false; string? wire = null;
        gateway.Route = async (request, ct) =>
        {
            Assert.Equal($"/api/v1/content/documents/{row.Id:D}/prepare-publication", request.RequestUri!.AbsolutePath); Assert.Equal(HttpMethod.Post, request.Method);
            wire = await request.Content!.ReadAsStringAsync(ct); calls++; started.TrySetResult(); return await response.Task;
        };
        void Retire(string? name)
        { if (fired || name != nameof(review.Summary)) return; fired = true; editor.Title = "Newer source editor"; }
        PropertyChangingEventHandler before = (_, args) => { if (boundary == "summary-changing") Retire(args.PropertyName); };
        PropertyChangedEventHandler after = (_, args) => { if (boundary == "summary-changed") Retire(args.PropertyName); };
        review.PropertyChanging += before; review.PropertyChanged += after; Task? original = null; Exception? observed = null; Exception? first = null;
        try
        {
            original = editor.PreparePublicationCommand.ExecuteAsync(null); await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            if (boundary == "pending-aba") { var value = editor.Title; editor.Title = "Later source"; editor.Title = value; }
            else if (boundary == "pending-discard") editor.DiscardDraftCommand.Execute(null);
            response.TrySetResult(PresentationJson(action, PlatformJsonContext.Default.PreparedActionDto));
            if (boundary.StartsWith("wrong-", StringComparison.Ordinal)) observed = await Assert.ThrowsAsync<InvalidDataException>(async () => await original);
            else await original;
            Assert.Equal(1, calls); Assert.False(review.IsOpen); Assert.False(review.CanApproveCurrentAction);
            using var submitted = JsonDocument.Parse(wire!); Assert.Equal(row.Revision, submitted.RootElement.GetProperty("expectedRevision").GetInt64());
            if (boundary is "summary-changing" or "summary-changed") { Assert.True(fired); Assert.Equal("Newer source editor", editor.Title); }
            if (observed is not null) Assert.Equal(AppText.Get("ui.operation.response.received.presentation.failed"), editor.Status);
        }
        catch (Exception error) { first = error; throw; }
        finally { response.TrySetResult(PresentationJson(action, PlatformJsonContext.Default.PreparedActionDto)); await SettlePostReturn(first, () => { review.PropertyChanging -= before; review.PropertyChanged -= after; }, original, observed); }
    }
    [AvaloniaTheory] [InlineData("before-approval")] [InlineData("journal")] [InlineData("sending")]
    public async Task OriginalDocumentHostGuardBlocksOnlyUnenteredApprovalAndRetainsTheOriginalJournalTasks(string boundary)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock);
        using var review = new ActionReviewViewModel(session); using var editor = ReviewerRootEditor(session, review);
        var row = ReviewerRootDocument(session.CurrentProfile!.Id); Assert.True(editor.TryEditDraft(row)); var action = DirectDocumentPublication(session, row);
        var executions = 0; gateway.Route = (request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/prepare-publication", StringComparison.Ordinal)) return Task.FromResult(PresentationJson(action, PlatformJsonContext.Default.PreparedActionDto));
            executions++; return Task.FromResult(PresentationJson(new ActionReceiptDto { ActionId = action.Id, Status = "succeeded", Message = "Unexpected effect" }, PlatformJsonContext.Default.ActionReceiptDto));
        };
        await editor.PreparePublicationCommand.ExecuteAsync(null); Assert.True(review.IsOpen); Assert.True(review.CanApproveCurrentAction); Assert.False(editor.IsBusy);
        var entered = PresentationSignal(); var journal = PresentationSignal(); var journalCalls = 0;
        review.PersistBeforeEffectAsync = _ => { journalCalls++; if (boundary == "journal" && journalCalls == 1) { entered.TrySetResult(); return journal.Task; } return Task.CompletedTask; };
        var changed = false;
        PropertyChangingEventHandler sending = (_, args) =>
        { if (boundary == "sending" && !changed && args.PropertyName == nameof(review.Status)) { changed = true; editor.Title = "Later source during Sending"; } };
        review.PropertyChanging += sending; Task? original = null; Exception? first = null;
        try
        {
            if (boundary == "before-approval") editor.Title = "Later source before approval";
            original = review.ApproveCommand.ExecuteAsync(null); var work = review.LastApprovalOperation;
            if (boundary == "journal")
            { await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); editor.Title = "Later source during journal"; journal.TrySetResult(); }
            await original; Assert.Equal(0, executions); Assert.False(review.CanApproveCurrentAction);
            if (boundary == "before-approval") Assert.Equal(0, journalCalls);
            else
            {
                Assert.Equal(2, journalCalls); Assert.NotNull(work); Assert.Same(original, work.ActualFullTask);
                Assert.True(work.JournalTask!.IsCompleted); Assert.True(work.JournalRetirementTask!.IsCompleted); Assert.False(work.TransportEntered);
            }
            if (boundary == "sending") Assert.True(changed);
        }
        catch (Exception error) { first = error; throw; }
        finally { journal.TrySetResult(); await SettlePostReturn(first, () => review.PropertyChanging -= sending, original); }
    }
    [AvaloniaFact]
    public async Task DocumentHostEditAfterExecuteEntryDoesNotEraseTheActualKnownReceiptOrPermitResend()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock);
        using var review = new ActionReviewViewModel(session); using var editor = ReviewerRootEditor(session, review);
        var row = ReviewerRootDocument(session.CurrentProfile!.Id); Assert.True(editor.TryEditDraft(row)); var action = DirectDocumentPublication(session, row);
        var entered = PresentationSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var executions = 0; gateway.Route = (request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/prepare-publication", StringComparison.Ordinal)) return Task.FromResult(PresentationJson(action, PlatformJsonContext.Default.PreparedActionDto));
            Assert.Equal($"/api/v1/content/actions/{action.Id:D}/execute", request.RequestUri.AbsolutePath); executions++; entered.TrySetResult(); return response.Task;
        };
        await editor.PreparePublicationCommand.ExecuteAsync(null); Assert.True(review.CanApproveCurrentAction);
        review.PersistBeforeEffectAsync = _ => Task.CompletedTask;
        var receipt = new ActionReceiptDto { ActionId = action.Id, Status = "succeeded", Message = "Actual normally returned receipt" };
        Task? original = null; Exception? first = null;
        try
        {
            original = review.ApproveCommand.ExecuteAsync(null); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var work = review.LastApprovalOperation!; Assert.True(work.TransportEntered);
            editor.DiscardDraftCommand.Execute(null);
            response.TrySetResult(PresentationJson(receipt, PlatformJsonContext.Default.ActionReceiptDto)); await original;
            Assert.Same(original, work.ActualFullTask); Assert.True(work.ResponseReturned); Assert.True(work.ReceiptValidated); Assert.True(work.SendTask!.IsCompletedSuccessfully);
            Assert.Same(work.ReturnedReceipt, review.Receipt); Assert.Equal("succeeded", review.Receipt!.Status); Assert.Equal(receipt.Message, review.Status);
            Assert.False(review.CanApproveCurrentAction); await review.ApproveCommand.ExecuteAsync(null); Assert.Equal(1, executions);
        }
        catch (Exception error) { first = error; throw; }
        finally { response.TrySetResult(PresentationJson(receipt, PlatformJsonContext.Default.ActionReceiptDto)); await SettlePostReturn(first, () => { }, original); }
    }
}
