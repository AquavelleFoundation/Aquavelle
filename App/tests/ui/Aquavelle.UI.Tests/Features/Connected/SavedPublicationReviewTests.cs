// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Net;
using System.Text.Json;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Content;
using Aquavelle.UI.Localization;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Avalonia.Headless.XUnit;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Features.Connected;

// Actual commands, Display/root bindings and synthetic original transport. ALL CASES UNRUN.
public sealed partial class CloudSessionTests
{
    private static ContentDocumentDto PublicationSavedRow(Guid owner)
    {
        var media = Guid.NewGuid();
        return new()
        {
            Id = Guid.NewGuid(), OwnerProfileId = owner, Revision = 7, Status = "draft", Kind = "showcase",
            Title = "  Café 🌱 saved title  ", Summary = "Exact saved summary", Body = "  Saved body\nSecond line שָׁלוֹם  ",
            Language = "ta-IN", Visibility = "private", Tags = ["original tag"], UpdatedAtUtc = DateTimeOffset.UtcNow,
            Sources = [new() { Title = "Original source", Url = "https://source.example/", Author = "Original author",
                License = "CC-BY-4.0", Identifier = "source-id", Version = "v1", ExternalVersion = "external1",
                RightsUrl = "https://source.example/rights", PublicationDate = "2026-01-01", SourceLanguage = "en",
                RetrievedAtUtc = DateTimeOffset.UtcNow, CorrectionStatus = "current" }],
            Showcase = new("tutorial", "idea", null, null,
                [new(1, "First saved step", "  Exact step one\nMore instructions  ", media), new(2, "Second saved step", "Exact step two", null)]),
            Media = [new() { Id = media, Revision = 3, FileName = "saved-image.png", ContentType = "image/png", SizeBytes = 42,
                Status = "ready", Url = "https://media.example/original", PosterUrl = "https://media.example/poster",
                Renditions = [new("image", "https://media.example/rendition", "image/png", 200, 100, null)],
                Captions = [new("en", "reviewed", "https://media.example/caption", "https://media.example/transcript")
                    { Id = Guid.NewGuid(), SourceRevision = 3, Status = "approved" }] }]
        };
    }
    private DocumentsViewModel PublicationEditor(CloudSessionViewModel session, ActionReviewViewModel review) =>
        new(session, review, new AppLocaleService(Path.Combine(_directory, "saved-review-" + Guid.NewGuid().ToString("N") + ".json")),
            new NoFiles(), new NoPlayback(), ["showcase", "knowledge", "research", "news"]);
    private static string PublicationValue(PublicationReviewItem item, string key) => Assert.Single(item.Fields, field => field.Key == key).Value;

    [AvaloniaFact]
    public async Task OriginalPublicationCommandFreezesSavedBodyOrderedStepsMediaAndSourcesBeforeBusyBorrowersAndBindsOneDisplay()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock);
        using var review = new ActionReviewViewModel(session); using var editor = PublicationEditor(session, review);
        var row = PublicationSavedRow(session.CurrentProfile!.Id); Assert.True(editor.TryEditDraft(row)); Assert.False(editor.HasDraft);
        var action = DirectDocumentPublication(session, row); var capturedBody = row.Body; var fired = false; var calls = 0;
        PropertyChangingEventHandler mutateBorrowedArrays = (_, args) =>
        {
            if (fired || args.PropertyName != nameof(editor.IsBusy)) return; fired = true;
            // Original server DTO aliases are deliberately changed without publishing new editor input.
            row.Tags[0] = "later tag"; row.Sources[0] = row.Sources[0] with { Title = "Later source" };
            row.Showcase!.Steps[0] = row.Showcase.Steps[0] with { Instructions = "Later instructions" };
            row.Media[0].Renditions[0] = row.Media[0].Renditions[0] with { Url = "https://later.example/rendition" };
            row.Media[0].Captions[0] = row.Media[0].Captions[0] with { Language = "fr" };
        };
        editor.PropertyChanging += mutateBorrowedArrays;
        gateway.Route = async (request, ct) =>
        {
            Assert.EndsWith("/prepare-publication", request.RequestUri!.AbsolutePath); calls++;
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            Assert.Equal(row.Revision, body.RootElement.GetProperty("expectedRevision").GetInt64());
            return PresentationJson(action, PlatformJsonContext.Default.PreparedActionDto);
        };
        Task? original = null; Exception? first = null;
        try
        {
            original = editor.PreparePublicationCommand.ExecuteAsync(null); await original;
            Assert.True(fired); Assert.Equal(1, calls); Assert.False(editor.IsBusy); Assert.True(review.CanApproveCurrentAction);
            var snapshot = Assert.IsType<SavedPublicationDisplay>(review.Display.Publication);
            Assert.Equal(row.Id, snapshot.DocumentId); Assert.Equal(7, snapshot.Revision); Assert.Equal(row.OwnerProfileId, snapshot.OwnerProfileId);
            Assert.Equal(capturedBody, snapshot.Body); Assert.Equal("private", snapshot.Visibility); Assert.Equal("ta-IN", snapshot.Language);
            Assert.Equal(new[] { "First saved step", "Second saved step" }, snapshot.Steps.Select(step => step.Title));
            Assert.Equal("  Exact step one\nMore instructions  ", snapshot.Steps[0].Body);
            Assert.Equal("1", PublicationValue(snapshot.Steps[0], "ui.review.publication.step.order"));
            Assert.Equal("original tag", Assert.Single(snapshot.Fields, field => field.Key == "ui.tags").Value);
            Assert.Equal("Original source", snapshot.Sources[0].Title); Assert.Equal("CC-BY-4.0", PublicationValue(snapshot.Sources[0], "ui.source.licence"));
            Assert.Contains(snapshot.Media[0].Fields, field => field.Value == "https://media.example/rendition");
            Assert.Contains(snapshot.Media[0].Fields, field => field.Key == "ui.source.language" && field.Value == "en");
            Assert.Throws<NotSupportedException>(() => ((IList<PublicationReviewItem>)snapshot.Steps)[0] = snapshot.Steps[1]);
            Assert.Equal(action.Arguments.GetRawText(), review.Arguments); Assert.False(review.Display.ShowRawArguments); Assert.True(review.Display.HasReadableDetails);
            ReadableWindow(review, (view, window) =>
            {
                Assert.Same(review.Display, view.FindControl<ContentControl>("PreparedReviewDisplay")!.Content);
                Assert.Equal(row.Title, ReadableControl<SelectableTextBlock>(view, "SavedPublicationTitle").Text);
                Assert.Equal(capturedBody, ReadableControl<SelectableTextBlock>(view, "SavedPublicationBody").Text);
                Assert.False(ReadableControl<TextBox>(view, "RequiredRawArguments").IsEffectivelyVisible);
                var technical = ReadableControl<Expander>(view, "OptionalTechnicalDetails");
                Assert.True(technical.IsVisible); Assert.False(technical.IsExpanded);
                Assert.True(ReadableControl<SelectableTextBlock>(view, "SavedPublicationTitle").IsEffectivelyVisible);
                Assert.True(ReadableControl<SelectableTextBlock>(view, "SavedPublicationBody").IsEffectivelyVisible);
                Assert.DoesNotContain(view.GetVisualDescendants().OfType<TextBlock>(), control => control.IsEffectivelyVisible
                    && (control.Text == row.Id.ToString() || control.Text == review.Display.FromProfileId.ToString()));
                technical.IsExpanded = true; ReadableSettle(window);
                var actorId = ReadableControl<TextBlock>(view, "SavedPublicationActorId");
                var documentId = ReadableControl<TextBlock>(view, "SavedPublicationDocumentId");
                Assert.Equal(review.Display.FromProfileId.ToString(), actorId.Text); Assert.True(actorId.IsEffectivelyVisible);
                Assert.Equal(snapshot.DocumentId.ToString(), documentId.Text); Assert.True(documentId.IsEffectivelyVisible);
                Assert.Contains(technical, actorId.GetVisualAncestors()); Assert.Contains(technical, documentId.GetVisualAncestors());
                var arguments = ReadableControl<TextBox>(view, "OptionalRawArguments");
                Assert.True(arguments.IsReadOnly); Assert.True(arguments.IsEffectivelyVisible); Assert.Equal(action.Arguments.GetRawText(), arguments.Text);
            });
        }
        catch (Exception error) { first = error; throw; }
        finally { await SettlePostReturn(first, () => editor.PropertyChanging -= mutateBorrowedArrays, original); }
    }
    [Theory] [InlineData("news")] [InlineData("research")] [InlineData("knowledge")]
    public async Task OtherSavedKindsKeepTheirActualOptionalAndNestedVersionedDetails(string kind)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock);
        using var review = new ActionReviewViewModel(session);
        var knowledge = new KnowledgeDetailsDto("soil", null, ["saved synonym"], "region", "season", "environment", "scale", "setting", "saved change",
            [new("taxonomy", "saved dataset", "v1", "taxon-id", null)]);
        var row = PublicationSavedRow(session.CurrentProfile!.Id) with { Kind = kind, Showcase = null,
            Research = kind == "research" ? new(null, "saved method", "measured", "saved applicability", false) : null,
            Knowledge = kind == "knowledge" ? knowledge : null };
        var saved = SavedPublicationDisplay.Capture(row, row.Id, row.Revision, row.OwnerProfileId);
        if (kind == "knowledge") { knowledge.Synonyms[0] = "later synonym"; knowledge.TaxonMappings[0] = knowledge.TaxonMappings[0] with { Dataset = "later dataset" }; }
        review.PresentOwned("content", DirectDocumentPublication(session, row), presentationCurrent: () => true, savedPublication: saved);
        var actual = Assert.IsType<SavedPublicationDisplay>(review.Display.Publication); Assert.Equal(kind, actual.Kind);
        Assert.Empty(actual.Steps);
        if (kind == "research") Assert.Contains(actual.Fields, field => field.Key == "ui.research.method" && field.Value == "saved method");
        if (kind == "knowledge")
        {
            Assert.Contains(actual.Fields, field => field.Key == "ui.scientific.name" && field.Value == "");
            Assert.Contains(actual.Fields, field => field.Key == "ui.synonyms" && field.Value == "saved synonym");
            Assert.Contains(actual.Fields, field => field.Key == "ui.dataset" && field.Value == "saved dataset");
        }
    }
    [Theory]
    [InlineData("missing")] [InlineData("id")] [InlineData("revision")] [InlineData("owner")]
    [InlineData("extra")] [InlineData("duplicate")] [InlineData("revision-type")]
    [InlineData("typed-details")] [InlineData("unsaved-revision")]
    public async Task MissingOrNonmatchingSavedBasisAndExtendedPublicationArgumentsKeepTheOriginalRawReview(string boundary)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock);
        using var review = new ActionReviewViewModel(session); var row = PublicationSavedRow(session.CurrentProfile!.Id);
        var action = DirectDocumentPublication(session, row); var savedRow = boundary switch
        { "id" => row with { Id = Guid.NewGuid() }, "revision" => row with { Revision = 8 }, "owner" => row with { OwnerProfileId = Guid.NewGuid() },
            "typed-details" => row with { Showcase = null }, "unsaved-revision" => row with { Revision = 0 }, _ => row };
        var saved = boundary == "missing" ? null : SavedPublicationDisplay.Capture(savedRow, savedRow.Id, savedRow.Revision, savedRow.OwnerProfileId);
        if (boundary == "extra") action = ReadableArguments(action, action.Arguments.GetRawText()[..^1] + ",\"audience\":\"public\"}");
        if (boundary == "duplicate") action = ReadableArguments(action, action.Arguments.GetRawText()[..^1] + ",\"expectedRevision\":7}");
        if (boundary == "revision-type") action = ReadableArguments(action, "{\"documentId\":\"" + row.Id + "\",\"expectedRevision\":\"7\"}");
        review.PresentOwned("content", action, presentationCurrent: () => true, savedPublication: saved);
        Assert.True(review.IsOpen); Assert.True(review.CanApproveCurrentAction); Assert.Null(review.Display.Publication);
        Assert.True(review.Display.ShowRawArguments); Assert.Equal(action.Arguments.GetRawText(), review.Arguments);
    }
    [AvaloniaTheory]
    [InlineData("input-aba")] [InlineData("actor-aba")] [InlineData("signout")] [InlineData("display-reentry")]
    public async Task OriginalPendingPublicationAndReentrantDisplayCannotPublishRetiredSavedData(string boundary)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock);
        using var review = new ActionReviewViewModel(session); using var editor = PublicationEditor(session, review);
        var row = PublicationSavedRow(session.CurrentProfile!.Id); Assert.True(editor.TryEditDraft(row)); var action = DirectDocumentPublication(session, row);
        var entered = PresentationSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        gateway.Route = (request, _) => { Assert.EndsWith("/prepare-publication", request.RequestUri!.AbsolutePath); entered.TrySetResult(); return response.Task; };
        var fired = false;
        PropertyChangedEventHandler reenter = (_, args) =>
        { if (boundary == "display-reentry" && !fired && args.PropertyName == nameof(review.Display)) { fired = true; editor.Title = "Later raw editor"; } };
        review.PropertyChanged += reenter; Task? original = null; Task? signout = null; Exception? first = null;
        try
        {
            original = editor.PreparePublicationCommand.ExecuteAsync(null);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            if (boundary == "input-aba") { var title = editor.Title; editor.Title = "Later"; editor.Title = title; }
            else if (boundary == "actor-aba") { var actor = session.CurrentProfile; session.CurrentProfile = session.Profiles[1]; session.CurrentProfile = actor; }
            else if (boundary == "signout") { gateway.Route = null; signout = session.SignOutCommand.ExecuteAsync(null); await signout; Assert.Null(session.Account); }
            response.TrySetResult(PresentationJson(action, PlatformJsonContext.Default.PreparedActionDto));
            if (signout is not null) await signout;
            await original;
            Assert.False(review.IsOpen); Assert.Null(review.Display.Publication); Assert.Equal("", review.Display.Arguments);
            if (boundary == "display-reentry") Assert.True(fired);
        }
        catch (Exception error) { first = error; throw; }
        finally
        {
            response.TrySetResult(PresentationJson(action, PlatformJsonContext.Default.PreparedActionDto));
            var cleanup = new PresentationCleanup(first);
            foreach (var pending in new[] { original, signout })
                if (pending is not null)
                    try { await pending; }
                    catch (Exception error) { cleanup.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
            cleanup.Attempt(() => review.PropertyChanged -= reenter); cleanup.ThrowIfFailed();
        }
    }
    [Theory] [InlineData("summary")] [InlineData("arguments")] [InlineData("context")] [InlineData("payload")]
    public async Task EqualDisplayAliasesPreserveTheExactSavedProjectionAndUnequalAliasesDropIt(string property)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock);
        using var review = new ActionReviewViewModel(session); var row = PublicationSavedRow(session.CurrentProfile!.Id); var action = DirectDocumentPublication(session, row);
        var saved = SavedPublicationDisplay.Capture(row, row.Id, row.Revision, row.OwnerProfileId);
        review.PresentOwned("content", action, presentationCurrent: () => true, savedPublication: saved); var display = review.Display;
        if (property == "summary") review.Summary = review.Summary;
        else if (property == "arguments") review.Arguments = review.Arguments;
        else if (property == "context") review.Context = review.Context;
        else review.PayloadIdentity = review.PayloadIdentity;
        Assert.Same(display, review.Display); Assert.Same(saved, review.Display.Publication);
        if (property == "summary") review.Summary += " changed";
        else if (property == "arguments") review.Arguments += " changed";
        else if (property == "context") review.Context += " changed";
        else review.PayloadIdentity += " changed";
        Assert.Null(review.Display.Publication); Assert.True(review.Display.ShowRawArguments);
    }
    [AvaloniaFact]
    public async Task OriginalUnknownPublicationReceiptKeepsSavedReviewAndNoResendWhileRestoreHasNoInventedSavedBasis()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await ReviewerSession(gateway, clock);
        using var review = new ActionReviewViewModel(session); using var editor = PublicationEditor(session, review);
        var row = PublicationSavedRow(session.CurrentProfile!.Id); Assert.True(editor.TryEditDraft(row)); var action = DirectDocumentPublication(session, row); var executions = 0;
        gateway.Route = (request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/prepare-publication", StringComparison.Ordinal)) return Task.FromResult(PresentationJson(action, PlatformJsonContext.Default.PreparedActionDto));
            executions++; return Task.FromResult(PresentationJson(new ActionReceiptDto { ActionId = action.Id, Status = "unknown", Message = "Original uncertain outcome" }, PlatformJsonContext.Default.ActionReceiptDto));
        };
        await editor.PreparePublicationCommand.ExecuteAsync(null); var saved = Assert.IsType<SavedPublicationDisplay>(review.Display.Publication);
        review.PersistBeforeEffectAsync = _ => Task.CompletedTask;
        var original = review.ApproveCommand.ExecuteAsync(null); await original; var work = review.LastApprovalOperation!;
        Assert.Same(original, work.ActualFullTask); Assert.Equal(1, executions); Assert.Equal("unknown", review.Receipt!.Status);
        review.CloseCommand.Execute(null); Assert.True(review.IsOpen); Assert.Same(saved, review.Display.Publication);
        await review.ApproveCommand.ExecuteAsync(null); Assert.Equal(1, executions);
        var journal = review.CaptureDraft();
        using var restored = new ActionReviewViewModel(session); restored.RestoreDraft(journal);
        Assert.Null(restored.Display.Publication); Assert.True(restored.Display.ShowRawArguments); Assert.False(restored.CanApproveCurrentAction);
        Assert.Equal(action.Arguments.GetRawText(), restored.Arguments);
    }
}
