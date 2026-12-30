// SPDX-License-Identifier: MPL-2.0
using Avalonia.Headless.XUnit;
using System.ComponentModel;
using System.Text.Json;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Content;
using Aquavelle.UI.Features.Profile;
using Aquavelle.UI.Features.Projects;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Recovery;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Features.Connected;

// Managed public entry/command cases only. UNRUN_NOT_COMPILED_NOT_PARSED.
// The real client uses the existing synthetic HTTP handler; no server/native effects are proved.
public sealed partial class CloudSessionTests
{
    public static IEnumerable<object[]> CapturedPublicationKinds() =>
        new[] { "documents", "community", "haven", "market", "eligibility", "project-save", "project-media", "profile-save", "guardian", "moderation" }
            .Select(kind => new object[] { kind });
    public static IEnumerable<object[]> CapturedPublicationBusyEvents() =>
        CapturedPublicationKinds().SelectMany(row => new[] { new object[] { row[0], false }, new object[] { row[0], true } });

    // This is fixture data for ten actual consumers, not a substitute publication implementation.
    private sealed class CapturedPublicationCase(ConnectedFeatureViewModel feature) : IDisposable
    {
        public ConnectedFeatureViewModel Feature { get; } = feature;
        public required Func<Task> Submit { get; init; }
        public required Func<HttpRequestMessage, bool> Matches { get; init; }
        public required Func<HttpResponseMessage> Reply { get; init; }
        public Func<HttpRequestMessage, HttpResponseMessage?> AuxiliaryReply { get; init; } = _ => null;
        public required Func<Task?> OriginalTask { get; init; }
        public required Func<Task?> ChildTask { get; init; }
        public required Func<bool> ReturnObserved { get; init; }
        public required Func<Exception?> FirstFailure { get; init; }
        public required Action EditLater { get; init; }
        public required Action AssertLater { get; init; }
        public Action? RefuseCapture { get; init; }
        public void Dispose() => Feature.Dispose();
    }

    private async Task<CapturedPublicationCase> CapturedCaseAsync(string kind, CloudSessionViewModel session,
        ActionReviewViewModel review, Gateway http, Clock clock)
    {
        var profile = session.CurrentProfile!;
        switch (kind)
        {
            case "documents":
            {
                var editor = ContentMemoryEditor(session, review, "news");
                editor.NewDocument(); editor.Title = "Original title"; editor.Body = "Original body";
                var returned = ContentMemoryResponse(new DocumentInput { Kind = "news", Title = editor.Title, Body = editor.Body, Language = "en" }, profile.Id);
                return new(editor)
                {
                    Submit = () => editor.SaveDraftCommand.ExecuteAsync(null),
                    Matches = request => request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath == "/api/v1/content/documents",
                    Reply = () => PresentationJson(returned, PlatformJsonContext.Default.ContentDocumentDto),
                    OriginalTask = () => editor.LastEditorSubmission?.ActualFullTask,
                    ChildTask = () => editor.LastEditorSubmission?.OriginalSendTask,
                    ReturnObserved = () => editor.LastEditorSubmission?.SendReturnObserved == true,
                    FirstFailure = () => editor.LastEditorSubmission?.FirstFailure,
                    EditLater = () => editor.Body = "Later body",
                    AssertLater = () => Assert.Equal("Later body", editor.Body)
                };
            }
            case "community":
            {
                var editor = GroveEditor(session, review); editor.GroupName = "Original group"; editor.GroupDescription = "Original description";
                var returned = GroveGroup(session, editor.GroupName, editor.GroupDescription);
                return new(editor)
                {
                    Submit = () => editor.CreateGroupCommand.ExecuteAsync(null),
                    Matches = request => request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath == "/api/v1/community/groups",
                    Reply = () => PresentationJson(returned, PlatformJsonContext.Default.GroupDto),
                    OriginalTask = () => editor.CommunitySubmissions.LastOrDefault()?.ProducerTask,
                    ChildTask = () => editor.CommunitySubmissions.LastOrDefault()?.SendTask,
                    ReturnObserved = () => editor.CommunitySubmissions.LastOrDefault()?.ReturnObserved == true,
                    FirstFailure = () => editor.CommunitySubmissions.LastOrDefault()?.FirstFailure,
                    EditLater = () => editor.GroupName = "Later group",
                    AssertLater = () => Assert.Equal("Later group", editor.GroupName),
                    RefuseCapture = () => editor.GroupName = new string('x', RawFormSnapshotLimits.MaximumFieldCodeUnits + 1)
                };
            }
            case "haven":
            {
                var editor = HavenEditor(session, review); FillHavenForSave(editor); var returnedId = Guid.NewGuid();
                return new(editor)
                {
                    Submit = () => editor.SaveDraftCommand.ExecuteAsync(null), Matches = HavenSaveRequest,
                    Reply = () => PresentationJson(HavenReply(editor.HavenSubmissions[0], returnedId), PlatformJsonContext.Default.PlaceDto),
                    OriginalTask = () => editor.HavenSubmissions.LastOrDefault()?.ProducerTask,
                    ChildTask = () => editor.HavenSubmissions.LastOrDefault()?.SendTask,
                    ReturnObserved = () => editor.HavenSubmissions.LastOrDefault()?.ReturnObserved == true,
                    FirstFailure = () => editor.HavenSubmissions.LastOrDefault()?.FirstFailure,
                    EditLater = () => editor.Name = "Later haven",
                    AssertLater = () => Assert.Equal("Later haven", editor.Name),
                    RefuseCapture = () => editor.Name = new string('x', RawFormSnapshotLimits.MaximumFieldCodeUnits + 1)
                };
            }
            case "market":
            {
                var editor = MarketEditor(session, review); FillMarketForSave(editor); var returnedId = Guid.NewGuid();
                return new(editor)
                {
                    Submit = () => editor.SaveDraftCommand.ExecuteAsync(null), Matches = MarketListingRequest,
                    Reply = () => PresentationJson(MarketReply(editor.MarketSubmissions[0], returnedId), PlatformJsonContext.Default.ListingDto),
                    OriginalTask = () => editor.MarketSubmissions.LastOrDefault()?.ProducerTask,
                    ChildTask = () => editor.MarketSubmissions.LastOrDefault()?.SendTask,
                    ReturnObserved = () => editor.MarketSubmissions.LastOrDefault()?.ReturnObserved == true,
                    FirstFailure = () => editor.MarketSubmissions.LastOrDefault()?.FirstFailure,
                    EditLater = () => editor.Name = "Later market",
                    AssertLater = () => Assert.Equal("Later market", editor.Name),
                    RefuseCapture = () => editor.Name = new string('x', RawFormSnapshotLimits.MaximumFieldCodeUnits + 1)
                };
            }
            case "eligibility":
            {
                var editor = MarketEditor(session, review); PrepareMarketEligibilityEditor(editor, session); var returned = MarketEligibilityResult(editor.Listing!);
                return new(editor)
                {
                    Submit = () => editor.LoadEligibilityCommand.ExecuteAsync(null), Matches = MarketEligibilityRequest,
                    Reply = () => PresentationJson(returned, PlatformJsonContext.Default.ListingEligibilityDto),
                    OriginalTask = () => editor.MarketEligibilityReads.LastOrDefault()?.ProducerTask,
                    ChildTask = () => editor.MarketEligibilityReads.LastOrDefault()?.QueryTask,
                    ReturnObserved = () => editor.MarketEligibilityReads.LastOrDefault()?.ReturnObserved == true,
                    FirstFailure = () => editor.MarketEligibilityReads.LastOrDefault()?.FirstFailure,
                    EditLater = () => editor.ProofDescription = "Later proof editor",
                    AssertLater = () => Assert.Equal("Later proof editor", editor.ProofDescription),
                    RefuseCapture = () => editor.ProofDescription = new string('x', RawFormSnapshotLimits.MaximumFieldCodeUnits + 1)
                };
            }
            case "project-save":
            {
                var editor = ProjectEditor(session); editor.NewProject(); editor.Name = "Original project"; editor.Description = "Original description";
                var returned = ProjectResult(session, editor.Name, editor.Description);
                return new(editor)
                {
                    Submit = () => editor.SaveCommand.ExecuteAsync(null), Matches = ProjectWrite, Reply = () => ProjectResponse(returned),
                    OriginalTask = () => editor.Submissions.LastOrDefault()?.ProducerTask,
                    ChildTask = () => editor.Submissions.LastOrDefault()?.SendTask,
                    ReturnObserved = () => editor.Submissions.LastOrDefault()?.ReturnObserved == true,
                    FirstFailure = () => editor.Submissions.LastOrDefault()?.FirstFailure,
                    EditLater = () => editor.Name = "Later project",
                    AssertLater = () => Assert.Equal("Later project", editor.Name)
                };
            }
            case "project-media":
            {
                ProjectReadStream? chosenStream = null;
                var files = new ProjectFiles(_ =>
                {
                    chosenStream = new ProjectReadStream();
                    return Task.FromResult<ChosenAttachment?>(new("photo.png", "image/png", chosenStream));
                });
                var editor = new CloudProjectsViewModel(session, new AppLocaleService(Path.Combine(_directory, "captured-media.json")), files);
                var project = ProjectResult(session); try { await ProjectOpen(editor, http, project); } catch { editor.Dispose(); throw; }
                await ReviewUploadForFixtureAsync(editor,http);
                var media = new MediaDto { Id = Guid.NewGuid(), FileName = "photo.png", ContentType = "image/png" };
                var returned = project with { Revision = 2, Media = [media] };
                return new(editor)
                {
                    Submit = () => editor.AttachMediaCommand.ExecuteAsync(null), Matches = ProjectWrite,
                    Reply = () => ProjectResponse(returned),
                    AuxiliaryReply = request => ProjectUpload(request) ? ProjectMediaResponse(media) : null,
                    OriginalTask = () => editor.Transfers.LastOrDefault()?.ProducerTask,
                    ChildTask = () => editor.Transfers.LastOrDefault()?.SendTask,
                    ReturnObserved = () => editor.Transfers.LastOrDefault()?.ReturnObserved == true && chosenStream?.Closes == 1,
                    FirstFailure = () => editor.Transfers.LastOrDefault()?.FirstFailure,
                    EditLater = () => editor.Name = "Later media project",
                    AssertLater = () => Assert.Equal("Later media project", editor.Name)
                };
            }
            case "profile-save":
            {
                var savingProfile = ProfileRevisionSession(session).CurrentProfile!;
                var editor = new PeopleViewModel(session, new NoFiles()); editor.EditCurrentProfileCommand.Execute(null); editor.Bio = "Original bio";
                var returned = savingProfile with { Bio = editor.Bio, Revision = savingProfile.Revision + 1 };
                return new(editor)
                {
                    Submit = () => editor.SaveProfileCommand.ExecuteAsync(null), Matches = ProfilePatch, Reply = () => ProfileResponse(returned),
                    OriginalTask = () => editor.ProfileSaves.LastOrDefault()?.ProducerTask,
                    ChildTask = () => editor.ProfileSaves.LastOrDefault()?.SendTask,
                    ReturnObserved = () => editor.ProfileSaves.LastOrDefault()?.ReturnObserved == true,
                    FirstFailure = () => editor.ProfileSaves.LastOrDefault()?.FirstFailure,
                    EditLater = () => editor.Bio = "Later bio",
                    AssertLater = () => Assert.Equal("Later bio", editor.Bio)
                };
            }
            case "guardian":
            {
                var editor = new PeopleViewModel(session, new NoFiles(), clock); var a = GuardianProposal(clock, "A"); var b = GuardianProposal(clock, "B"); GuardianLoad(editor, a, b);
                return new(editor)
                {
                    Submit = () => editor.ApproveChildActionCommand.ExecuteAsync(null), Matches = GuardianPost, Reply = GuardianNoContent,
                    OriginalTask = () => editor.GuardianReviews.LastOrDefault()?.ProducerTask,
                    ChildTask = () => editor.GuardianReviews.LastOrDefault()?.SendTask,
                    ReturnObserved = () => editor.GuardianReviews.LastOrDefault()?.ReturnObserved == true,
                    FirstFailure = () => editor.GuardianReviews.LastOrDefault()?.FirstFailure,
                    EditLater = () => editor.GuardianAction = b,
                    AssertLater = () => Assert.Same(b, editor.GuardianAction)
                };
            }
            case "moderation":
            {
                var editor = new ModerationViewModel(session, new NoPlayback()); var row = ModerationLoad(editor, "documents", session);
                return new(editor)
                {
                    Submit = () => editor.SubmitReviewCommand.ExecuteAsync(null), Matches = ModerationPost, Reply = () => ModerationReply(row.Kind, row.Id),
                    OriginalTask = () => editor.LastReviewWork?.ProducerTask,
                    ChildTask = () => editor.LastReviewWork?.SendTask,
                    ReturnObserved = () => editor.LastReviewWork?.ReturnObserved == true,
                    FirstFailure = () => editor.LastReviewWork?.FirstFailure,
                    EditLater = () => editor.Reason = "Later reason",
                    AssertLater = () => Assert.Equal("Later reason", editor.Reason),
                    RefuseCapture = () => editor.Reason = new string('x', RawFormSnapshotLimits.MaximumFieldCodeUnits + 1)
                };
            }
            default: throw new ArgumentException(kind);
        }
    }

    [AvaloniaTheory] [MemberData(nameof(CapturedPublicationKinds))]
    public async Task CapturedManualCoreCurrentSuccessRetainsOriginalFullAndChildTasks(string kind)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var operation = await CapturedCaseAsync(kind, session, review, http, clock);
        var entered = PresentationSignal(); var response = GroveResponse(); var calls = 0;
        http.Route = (request, _) =>
        {
            if (operation.AuxiliaryReply(request) is { } auxiliary) return Task.FromResult(auxiliary);
            if (!operation.Matches(request)) return null; calls++; entered.TrySetResult(); return response.Task;
        };
        var original = operation.Submit(); Exception? first = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.Same(original, operation.OriginalTask()); Assert.False(original.IsCompleted);
            Assert.NotNull(operation.ChildTask()); Assert.False(operation.ChildTask()!.IsCompleted); Assert.True(operation.Feature.IsBusy);
        }
        catch (Exception error) { first = error; }
        finally { response.TrySetResult(operation.Reply()); await SettleReadTasks(first, () => { }, original); }
        Assert.Equal(1, calls); Assert.True(operation.ReturnObserved()); Assert.True(operation.ChildTask()!.IsCompletedSuccessfully);
        Assert.Same(original, operation.OriginalTask()); Assert.Null(operation.FirstFailure()); Assert.False(operation.Feature.IsBusy);
    }

    [AvaloniaTheory] [MemberData(nameof(CapturedPublicationBusyEvents))]
    public async Task CapturedBusyChangingOrChangedProfileSwitchRefusesOldDispatchAndPublication(string kind, bool changedEvent)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var operation = await CapturedCaseAsync(kind, session, review, http, clock);
        var calls = 0; var switched = false;
        http.Route = (request, _) =>
        {
            if (operation.AuxiliaryReply(request) is { } auxiliary) return Task.FromResult(auxiliary);
            if (!operation.Matches(request)) return null; calls++; return Task.FromResult(operation.Reply());
        };
        void Switch(string? property)
        {
            if (switched || property != nameof(operation.Feature.IsBusy) || changedEvent && !operation.Feature.IsBusy) return;
            switched = true; session.ProfileChoice = session.Profiles[1]; operation.Feature.Status = "Replacement context status";
        }
        PropertyChangingEventHandler changing = (_, args) => { if (!changedEvent) Switch(args.PropertyName); };
        PropertyChangedEventHandler changed = (_, args) => { if (changedEvent) Switch(args.PropertyName); };
        operation.Feature.PropertyChanging += changing; operation.Feature.PropertyChanged += changed;
        try { await operation.Submit(); }
        finally { operation.Feature.PropertyChanging -= changing; operation.Feature.PropertyChanged -= changed; }
        Assert.True(switched); Assert.Equal(0, calls); Assert.False(operation.Feature.IsBusy); Assert.Equal("Replacement context status", operation.Feature.Status);
    }

    [AvaloniaTheory] [MemberData(nameof(CapturedPublicationKinds))]
    public async Task CapturedBusyActorAbaCannotTurnOriginalWorkIntoANewActorDispatch(string kind)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var operation = await CapturedCaseAsync(kind, session, review, http, clock);
        var calls = 0; var changed = false; var version = session.ContextVersion; var profile = session.CurrentProfile;
        http.Route = (request, _) =>
        {
            if (operation.AuxiliaryReply(request) is { } auxiliary) return Task.FromResult(auxiliary);
            if (!operation.Matches(request)) return null; calls++; return Task.FromResult(operation.Reply());
        };
        PropertyChangingEventHandler observer = (_, args) =>
        {
            if (changed || args.PropertyName != nameof(operation.Feature.IsBusy)) return;
            changed = true; session.CurrentProfile = session.Profiles[1]; session.CurrentProfile = profile;
            operation.Feature.Status = "Later actor observation";
        };
        operation.Feature.PropertyChanging += observer;
        try { await operation.Submit(); }
        finally { operation.Feature.PropertyChanging -= observer; }
        Assert.True(changed); Assert.Equal(version, session.ContextVersion); Assert.Same(profile, session.CurrentProfile);
        Assert.Equal(0, calls); Assert.False(operation.Feature.IsBusy); Assert.Equal("Later actor observation", operation.Feature.Status);
    }

    [AvaloniaTheory] [MemberData(nameof(CapturedPublicationKinds))]
    public async Task CapturedSameActorLaterRawOrSelectionDoesNotEraseTheKnownOriginalReturn(string kind)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var operation = await CapturedCaseAsync(kind, session, review, http, clock);
        var entered = PresentationSignal(); var response = GroveResponse(); var calls = 0;
        http.Route = (request, _) =>
        {
            if (operation.AuxiliaryReply(request) is { } auxiliary) return Task.FromResult(auxiliary);
            if (!operation.Matches(request)) return null; calls++; entered.TrySetResult(); return response.Task;
        };
        var original = operation.Submit(); Exception? first = null;
        try { await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); operation.EditLater(); }
        catch (Exception error) { first = error; }
        finally { response.TrySetResult(operation.Reply()); await SettleReadTasks(first, () => { }, original); }
        operation.AssertLater(); Assert.True(operation.ReturnObserved()); Assert.Same(original, operation.OriginalTask()); Assert.Equal(1, calls); Assert.False(operation.Feature.IsBusy);
    }

    [AvaloniaTheory] [MemberData(nameof(CapturedPublicationKinds))]
    public async Task CapturedStatusChangingCannotOverwriteANewerProfileWarning(string kind)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var operation = await CapturedCaseAsync(kind, session, review, http, clock);
        var calls = 0; var switched = false; operation.Feature.Status = "Before original result";
        http.Route = (request, _) =>
        {
            if (operation.AuxiliaryReply(request) is { } auxiliary) return Task.FromResult(auxiliary);
            if (!operation.Matches(request)) return null; calls++; return Task.FromResult(operation.Reply());
        };
        PropertyChangingEventHandler observer = (_, args) =>
        {
            if (switched || args.PropertyName != nameof(operation.Feature.Status)) return;
            switched = true; session.ProfileChoice = session.Profiles[1]; operation.Feature.Status = "New profile owns this warning";
        };
        operation.Feature.PropertyChanging += observer;
        try { await operation.Submit(); }
        finally { operation.Feature.PropertyChanging -= observer; }
        Assert.True(switched); Assert.Equal(1, calls); Assert.True(operation.ReturnObserved()); Assert.False(operation.Feature.IsBusy);
        Assert.Equal("New profile owns this warning", operation.Feature.Status);
    }

    [AvaloniaTheory] [MemberData(nameof(CapturedPublicationKinds))]
    public async Task CapturedBusyOpeningAndCleanupFaultsRetainFirstAndBothOriginalErrors(string kind)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var operation = await CapturedCaseAsync(kind, session, review, http, clock);
        var first = new IOException("Original busy Changed failure"); var cleanup = new IOException("Original busy retirement Changing failure"); var calls = 0;
        http.Route = (request, _) => { if (operation.Matches(request)) calls++; return null; };
        PropertyChangedEventHandler changed = (_, args) => { if (args.PropertyName == nameof(operation.Feature.IsBusy) && operation.Feature.IsBusy) throw first; };
        PropertyChangingEventHandler changing = (_, args) => { if (args.PropertyName == nameof(operation.Feature.IsBusy) && operation.Feature.IsBusy) throw cleanup; };
        operation.Feature.PropertyChanged += changed; operation.Feature.PropertyChanging += changing;
        try
        {
            var original = operation.Submit(); var error = await Assert.ThrowsAsync<AggregateException>(() => original);
            Assert.Equal(new[] { first, cleanup }, error.Flatten().InnerExceptions); Assert.Same(first, operation.FirstFailure()); Assert.Same(original, operation.OriginalTask());
        }
        finally { operation.Feature.PropertyChanged -= changed; operation.Feature.PropertyChanging -= changing; }
        Assert.Equal(0, calls); Assert.False(operation.Feature.IsBusy);
    }

    [AvaloniaTheory] [MemberData(nameof(CapturedPublicationKinds))]
    public async Task CapturedCallerPreflightWarningDoesNotOverwriteReentrantActorStatusOrSend(string kind)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var operation = await CapturedCaseAsync(kind, session, review, http, clock);
        var profile = session.CurrentProfile; session.CurrentProfile = null; operation.Feature.Status = "Before preflight";
        var calls = 0; var changed = false;
        http.Route = (request, _) => { if (operation.Matches(request)) calls++; return null; };
        PropertyChangingEventHandler observer = (_, args) =>
        {
            if (changed || args.PropertyName != nameof(operation.Feature.Status)) return;
            changed = true; session.CurrentProfile = profile; operation.Feature.Status = "Later caller warning";
        };
        operation.Feature.PropertyChanging += observer;
        try { await operation.Submit(); }
        finally { operation.Feature.PropertyChanging -= observer; }
        Assert.True(changed); Assert.Equal(0, calls); Assert.Equal("Later caller warning", operation.Feature.Status); Assert.False(operation.Feature.IsBusy);
        // No artificial work/frame is fabricated by this test when the original caller refuses before capture.
    }

    [AvaloniaTheory] [InlineData("community")] [InlineData("haven")] [InlineData("market")] [InlineData("eligibility")] [InlineData("moderation")]
    public async Task ActualBoundedCaptureRefusalDoesNotPublishItsOldWarningIntoNewContext(string kind)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var operation = await CapturedCaseAsync(kind, session, review, http, clock);
        Assert.NotNull(operation.RefuseCapture); operation.RefuseCapture!.Invoke(); operation.Feature.Status = "Before capture warning";
        var calls = 0; var changed = false;
        http.Route = (request, _) => { if (operation.Matches(request)) calls++; return null; };
        PropertyChangingEventHandler observer = (_, args) =>
        {
            if (changed || args.PropertyName != nameof(operation.Feature.Status)) return;
            changed = true; session.ProfileChoice = session.Profiles[1]; operation.Feature.Status = "New context capture status";
        };
        operation.Feature.PropertyChanging += observer;
        try { await operation.Submit(); }
        finally { operation.Feature.PropertyChanging -= observer; }
        Assert.True(changed); Assert.Equal(0, calls); Assert.False(operation.Feature.IsBusy); Assert.Null(operation.OriginalTask());
        Assert.Equal("New context capture status", operation.Feature.Status);
    }

    [AvaloniaFact]
    public async Task DocumentsRetirementCannotClearTheNewerSameContextRefreshOwner()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session); using var operation = await CapturedCaseAsync("documents", session, review, http, clock);
        var editor = Assert.IsType<DocumentsViewModel>(operation.Feature); var entered = PresentationSignal(); var response = GroveResponse();
        Task? newer = null; var nested = false; var reads = 0; var writes = 0;
        http.Route = (request, _) =>
        {
            if (operation.Matches(request)) { writes++; return Task.FromResult(operation.Reply()); }
            if (request.Method != HttpMethod.Get) return null; reads++; entered.TrySetResult(); return response.Task;
        };
        PropertyChangedEventHandler observer = (_, args) =>
        {
            if (nested || args.PropertyName != nameof(editor.IsBusy) || editor.IsBusy) return;
            nested = true; newer = editor.RefreshAsync();
        };
        editor.PropertyChanged += observer; var original = operation.Submit(); Exception? first = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            // A bounded completion barrier exposes the obsolete outer reset without
            // letting an unexpected parent join strand the deferred child forever.
            await original.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.True(operation.ReturnObserved()); Assert.True(editor.IsBusy); Assert.NotNull(newer); Assert.False(newer!.IsCompleted);
            Assert.Equal(1, reads); Assert.Equal(1, writes);
        }
        catch (Exception error) { first = error; }
        finally
        {
            response.TrySetResult(PresentationJson(new Page<ContentDocumentDto>([], null, null), PlatformJsonContext.Default.DocumentPage));
            await SettleReadTasks(first, () => editor.PropertyChanged -= observer, original, newer);
        }
        Assert.False(editor.IsBusy); Assert.Same(original, operation.OriginalTask()); Assert.Equal(1, writes); Assert.Equal(1, reads);
    }

    [Theory] [InlineData("none")] [InlineData("selected")] [InlineData("status")]
    public async Task ProjectOpenPublishesOnlyItsOwnedReplacementFrameAfterAdvance(string phase)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var editor = ProjectEditor(session); var project = ProjectResult(session); var sends = 0; var edited = false;
        http.Route = (request, _) => request.Method == HttpMethod.Get ? Reply() : null;
        Task<HttpResponseMessage> Reply() { sends++; return Task.FromResult(ProjectResponse(project)); }
        PropertyChangedEventHandler observer = (_, args) =>
        {
            if (phase != "selected" || edited || args.PropertyName != nameof(editor.Selected)) return;
            edited = true; editor.Name = "Later open editor"; editor.Status = "Later open status";
        };
        PropertyChangingEventHandler changing = (_, args) =>
        {
            if (phase != "status" || edited || args.PropertyName != nameof(editor.Status)) return;
            edited = true; editor.NewProject(); editor.Name = "Later open editor"; editor.Status = "Later open status";
        };
        editor.PropertyChanged += observer; editor.PropertyChanging += changing; Task original;
        try { original = editor.OpenProjectAsync(project.Id); await original; }
        finally { editor.PropertyChanged -= observer; editor.PropertyChanging -= changing; }
        var work = Assert.Single(editor.Transfers); Assert.True(work.ReturnObserved); Assert.Same(original, work.ProducerTask);
        Assert.True(work.GetTask!.IsCompletedSuccessfully); Assert.Equal(1, sends); Assert.False(editor.IsBusy);
        if (phase != "none") { Assert.True(edited); Assert.Equal("Later open editor", editor.Name); Assert.Equal("Later open status", editor.Status); }
        else { Assert.Equal(project.Name, editor.Name); Assert.Equal(AppText.Get("ui.linked.project.loaded"), editor.Status); }
    }

    [AvaloniaTheory] [InlineData("none")] [InlineData("discard")] [InlineData("status")] [InlineData("status-fault")]
    public async Task CorrectionCompletionStatusBelongsToOnlyTheOriginalOrItsOwnedReturnedEditor(string phase)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        session.CurrentProfile = session.CurrentProfile! with { CanProposeKnowledgeCorrection = true };
        using var review = new ActionReviewViewModel(session); using var editor = ContentMemoryEditor(session, review, "knowledge");
        var basis = ContentMemoryKnowledgeBasis(); editor.Selected = basis; editor.ProposeCorrectionCommand.Execute(null); editor.Body = "Submitted correction";
        var edited = false; var sends = 0; var presentationFailure = new IOException("Known correction result status observer");
        http.Route = (request, ct) => Reply(request, ct);
        async Task<HttpResponseMessage> Reply(HttpRequestMessage request, CancellationToken ct)
        {
            sends++; Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal($"/api/v1/content/documents/{basis.Id:D}/correction-proposals", request.RequestUri!.AbsolutePath);
            var input = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.KnowledgeCorrectionInput)!;
            Assert.Equal("Submitted correction", input.Body);
            return PresentationJson(ContentMemoryProposal(basis, input), PlatformJsonContext.Default.KnowledgeCorrectionProposalDto);
        }
        void ReplaceEditor()
        {
            if (edited) return; edited = true;
            editor.NewDocumentCommand.Execute(null); editor.Body = "Later replacement editor"; editor.Status = "Later editor owns status";
        }
        PropertyChangedEventHandler changed = (_, args) =>
        { if (phase == "discard" && args.PropertyName == nameof(editor.IsEditing) && !editor.IsEditing) ReplaceEditor(); };
        PropertyChangingEventHandler changing = (_, args) =>
        {
            if (args.PropertyName != nameof(editor.Status)) return;
            if (phase == "status") ReplaceEditor();
            else if (phase == "status-fault" && !edited) { edited = true; throw presentationFailure; }
        };
        editor.PropertyChanged += changed; editor.PropertyChanging += changing; Task original;
        try { original = editor.SubmitCorrectionCommand.ExecuteAsync(null); await original; }
        finally { editor.PropertyChanged -= changed; editor.PropertyChanging -= changing; }
        var work = editor.LastEditorSubmission!; Assert.Same(original, work.ActualFullTask); Assert.True(work.SendReturnObserved);
        Assert.True(work.ResponseAccepted); Assert.Equal(1, sends); Assert.False(editor.IsBusy); Assert.False(review.IsOpen);
        if (phase is "none" or "status-fault")
        {
            Assert.Equal(phase == "status-fault", edited); Assert.False(editor.IsEditing); Assert.False(editor.IsCorrection); Assert.Equal("", editor.Body);
            if (phase == "status-fault") { Assert.Same(presentationFailure, work.FirstFailure); Assert.StartsWith(AppText.Get("ui.knowledge.correction.submitted"), editor.Status); }
            else { Assert.Null(work.FirstFailure); Assert.Equal(AppText.Get("ui.knowledge.correction.submitted"), editor.Status); }
        }
        else { Assert.True(edited); Assert.True(editor.IsEditing); Assert.Equal("Later replacement editor", editor.Body); Assert.Equal("Later editor owns status", editor.Status); }
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task ProjectEarlyReturnStillFaultsItsOriginalProducerWhenBusyRetirementFails(bool discardDuringBusy)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var editor = ProjectEditor(session); editor.NewProject(); editor.Name = "Original unsaved project"; editor.TaskTitle = "Original unsaved task";
        var failure = new IOException("Original early-return Busy cleanup failure"); var calls = 0; var discarded = false;
        http.Route = (_, _) => { calls++; throw new InvalidOperationException("Early-return case must not send"); };
        PropertyChangedEventHandler changed = (_, args) =>
        {
            if (!discardDuringBusy || discarded || args.PropertyName != nameof(editor.IsBusy) || !editor.IsBusy) return;
            discarded = true; editor.DiscardDraftCommand.Execute(null);
        };
        PropertyChangingEventHandler changing = (_, args) =>
        { if (args.PropertyName == nameof(editor.IsBusy) && editor.IsBusy) throw failure; };
        editor.PropertyChanged += changed; editor.PropertyChanging += changing; Task original;
        try
        {
            // Project Save loses its original editor during Busy Changed; Task Save
            // reaches the real CanAddSubmittedItem refusal for an unsaved project.
            original = discardDuringBusy ? editor.SaveCommand.ExecuteAsync(null) : editor.SaveTaskCommand.ExecuteAsync(null);
            Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => original));
        }
        finally { editor.PropertyChanged -= changed; editor.PropertyChanging -= changing; }
        var work = Assert.Single(editor.Submissions); Assert.Same(original, work.ProducerTask); Assert.Same(original, work.Action.ActualFullTask);
        Assert.Equal(discardDuringBusy, discarded); Assert.Null(work.Values.ProjectId); Assert.Equal("Original unsaved project", work.Values.Name);
        Assert.Same(failure, work.FirstFailure); Assert.Same(editor, work.FirstFailureReceiver); Assert.Same(failure, Assert.Single(work.Failures));
        Assert.Same(failure, work.Action.FirstFailure); Assert.True(original.IsFaulted); Assert.False(editor.IsBusy);
        Assert.Null(work.ParsedRequest); Assert.Null(work.SendTask); Assert.False(work.ReturnObserved); Assert.Equal(0, calls);
    }
}
