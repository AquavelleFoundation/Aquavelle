// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Net.Http.Json;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Profile;
using Avalonia.Headless.XUnit;
using Aquavelle.UI.Localization;
using Innvt.Framework.Abstractions.Recovery;

namespace Aquavelle.UI.Tests.Features.Connected;

// Existing fixture, real Session setters and generated commands. All rows authored UNRUN.
// Synthetic replies establish no Server commit, authority, privacy erasure or native result.
public sealed partial class CloudSessionTests
{
    [AvaloniaTheory]
    [InlineData("account")] [InlineData("profile")]
    public async Task OwnedPeopleActorOnlyAbaRetainsLiveEditorAndSeparatesAcknowledgedHistoryDomain(string actor)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        ProfileRevisionSession(session); var profile = session.CurrentProfile!; var account = session.Account!;
        using var editor = new PeopleViewModel(session, new NoFiles()); editor.EditCurrentProfileCommand.Execute(null);
        var revision = profile.Revision; var sends = 0;
        http.Route = (request, _) => ProfilePatch(request) ? Reply(request) : null;
        async Task<HttpResponseMessage> Reply(HttpRequestMessage request)
        {
            sends++; var input = (await request.Content!.ReadFromJsonAsync(PlatformJsonContext.Default.ProfileInput))!;
            Assert.Equal(revision, input.ExpectedRevision); revision++;
            return ProfileResponse(profile with { Revision = revision, Bio = input.Bio, IsPublic = input.IsPublic });
        }
        for (var index = 0; index < 3; index++)
        { editor.Bio = "original " + index; await editor.SaveProfileCommand.ExecuteAsync(null); }
        var old = editor.ProfileRecovery!; var currentValues = PeopleCurrentValues(editor, old);
        var before = editor.CaptureDraft().ToJsonString(); var scope = editor.ProfileSaveRetentionScope;
        Assert.Equal(1, scope.AcknowledgedHistoryCount);
        ReadPeopleCurrent(editor, old, snapshot => Assert.Single(snapshot.ImmutablePayload.Submissions));
        var held = editor.ProfileSaves.ToArray(); var charge = scope.ChargedCustodyFrames;
        if (actor == "account")
        { session.Account = account with { AccountId = Guid.NewGuid() }; session.Account = account; }
        else
        { session.CurrentProfile = session.Profiles.First(row => !ReferenceEquals(row, profile)); session.CurrentProfile = profile; }
        Assert.Equal(before, editor.CaptureDraft().ToJsonString()); Assert.NotSame(old, editor.ProfileRecovery);
        Assert.False(old.TryGetOwnedInputStamp(out _)); Assert.Same(scope, editor.ProfileSaveRetentionScope);
        Assert.Equal(charge, scope.ChargedCustodyFrames); Assert.Equal(1, scope.AcknowledgedHistoryCount);
        Assert.Equal(currentValues.EditorVersion, PeopleCurrentValues(editor, editor.ProfileRecovery!).EditorVersion);
        ReadPeopleCurrent(editor, editor.ProfileRecovery!, snapshot => Assert.Empty(snapshot.ImmutablePayload.Submissions));
        Assert.Equal(3, sends); Assert.All(held, work =>
        {
            Assert.Contains(editor.ProfileSaves, row => ReferenceEquals(row, work)); Assert.False(work.Action.IsExplicitlyRetired);
            Assert.True(work.InputReadReturned); Assert.Null(work.InputReadBorrow); AssertPeopleCapturedValues(editor, work);
        });
    }

    [AvaloniaTheory]
    [InlineData("account")] [InlineData("profile")]
    public async Task ExhaustedPeopleActorCounterKeepsOriginalPendingPatchButRefusesStaleBaselineAndNotice(string actor)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        ProfileRevisionSession(session); var profile = session.CurrentProfile!; var account = session.Account!;
        using var editor = new PeopleViewModel(session, new NoFiles()); editor.EditCurrentProfileCommand.Execute(null);
        // Test-only original counter boundary; no production reset, callback or alias authority.
        typeof(PeopleViewModel).GetField("_actorVersion", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(editor, long.MaxValue);
        editor.Bio = "original pending"; var baseline = editor.CaptureDraft(); var old = editor.ProfileRecovery!;
        var entered = ProfileSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously); var sends = 0;
        http.Route = (request, _) => { if (!ProfilePatch(request)) return null; sends++; entered.TrySetResult(); return response.Task; };
        using var originalReply = ProfileResponse(profile with { Revision = profile.Revision + 1, Bio = "stale returned baseline" });
        var actual = editor.SaveProfileCommand.ExecuteAsync(null);
        try
        {
            await ProfileWait(entered.Task); var work = Assert.Single(editor.ProfileSaves);
            await WaitUntilAssignedAsync(() => work.ProducerTask is not null && work.SendTask is not null, actual);
            Assert.True(work.InputReadReturned); Assert.Null(work.InputReadBorrow); AssertPeopleCapturedValues(editor, work);
            Assert.Equal(long.MaxValue, work.ActorVersion); Assert.Same(actual, work.ProducerTask); Assert.False(work.SendTask!.IsCompleted);
            if (actor == "account")
            { session.Account = account with { AccountId = Guid.NewGuid() }; session.Account = account; }
            else
            { session.CurrentProfile = session.Profiles.First(row => !ReferenceEquals(row, profile)); session.CurrentProfile = profile; }
            Assert.Same(old, editor.ProfileRecovery); // Failed epoch capture cannot replace the recovery domain or wrap the counter.
            Assert.NotNull(editor.ProfileCaptureFailure); editor.Bio = "later actor raw"; editor.Status = "newer actor notice";
            response.TrySetResult(originalReply); await actual; var returned = await work.SendTask;
            Assert.True(work.ReturnObserved); Assert.Same(returned, work.ReturnedValue); Assert.Same(returned, work.Action.ActualReturnedValue);
            Assert.True(work.SendTask.IsCompletedSuccessfully); Assert.Null(work.OriginalSendFailure); Assert.False(work.Token.IsCancellationRequested);
            Assert.IsType<InvalidOperationException>(work.FirstFailure); Assert.Null(work.SavedBaselineAcknowledgement);
            Assert.Equal(baseline["revision"]!.GetValue<long>(), editor.CaptureDraft()["revision"]!.GetValue<long>());
            Assert.Equal(baseline["savedBio"]!.GetValue<string>(), editor.CaptureDraft()["savedBio"]!.GetValue<string>());
            Assert.Equal("later actor raw", editor.Bio); Assert.Equal("newer actor notice", editor.Status); Assert.False(editor.IsBusy);
            Assert.Equal(1, sends); Assert.Equal(1, editor.ProfileSaveRetentionScope.ChargedCustodyFrames);
            Assert.False(work.Action.IsExplicitlyRetired); Assert.Null(work.BookkeepingFailure);
        }
        finally { response.TrySetResult(originalReply); await actual; }
    }

    [Theory]
    [InlineData("unchanged")] [InlineData("older")] [InlineData("zero")] [InlineData("negative")]
    [InlineData("skipped")] [InlineData("wrong-target")] [InlineData("empty-target")] [InlineData("overflow-request")]
    public async Task ProfilePatchRejectsMalformedTargetOrRevisionBeforeBaselineAndKeepsOriginalRaw(string kind)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        ProfileRevisionSession(session);
        session.CurrentProfile = session.CurrentProfile! with { Revision = kind == "overflow-request" ? long.MaxValue : 7 };
        var profile = session.CurrentProfile!; using var editor = new PeopleViewModel(session, new NoFiles());
        editor.EditCurrentProfileCommand.Execute(null); editor.Bio = "  original unsent biography 🪴  "; editor.IsPublic = true;
        var before = editor.CaptureDraft().ToJsonString();
        var revision = kind switch { "unchanged" => profile.Revision, "older" => 6, "zero" => 0, "negative" => -1,
            "skipped" => 9, "overflow-request" => long.MinValue, _ => 8 };
        var returned = profile with { Id = kind == "wrong-target" ? Guid.NewGuid() : kind == "empty-target" ? Guid.Empty : profile.Id,
            Revision = revision, Bio = "must not become a baseline", IsPublic = false };
        http.Route = (request, _) => ProfilePatch(request) ? Task.FromResult(ProfileResponse(returned)) : null;
        await editor.SaveProfileCommand.ExecuteAsync(null);
        var held = Assert.Single(editor.ProfileSaves); Assert.True(held.ReturnObserved); Assert.True(held.ResponseRejected);
        Assert.Same(await held.SendTask!, held.ReturnedValue); Assert.Equal(revision, held.ReturnedValue!.Revision);
        Assert.IsType<InvalidDataException>(held.FirstFailure); Assert.Null(held.SavedBaselineAcknowledgement);
        Assert.Equal(before, editor.CaptureDraft().ToJsonString()); Assert.True(editor.HasDraft);
        Assert.Equal(AppText.Get("ui.profile.context.changed.refresh.to.load.this.profile.s.content"), editor.Status);
        Assert.Same(profile, session.CurrentProfile); Assert.Equal(1, editor.ProfileSaveRetentionScope.ChargedCustodyFrames);
        Assert.False(held.Action.IsExplicitlyRetired);
        Assert.Equal(profile.Bio, editor.ProfileRecoveryDetails!.SavedBio); Assert.Equal(profile.IsPublic, editor.ProfileRecoveryDetails.SavedIsPublic);
        Assert.True(editor.ProfileRecoveryDetails.FieldsChanged); Assert.Null(editor.ProfileRecoveryDisplayFailure);
    }

    [Fact]
    public async Task ProfilePatchAcceptsActualNormalizationAndRevisionThenRetiresOnlyEarlierUnborrowedReturns()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        ProfileRevisionSession(session); var profile = session.CurrentProfile!; var account = session.Account; var choice = session.ProfileChoice;
        using var editor = new PeopleViewModel(session, new NoFiles()); editor.EditCurrentProfileCommand.Execute(null);
        var revision = profile.Revision; var expectedRaw = ""; var canonical = ""; var calls = 0;
        http.Route = (request, _) => ProfilePatch(request) ? Reply(request) : null;
        async Task<HttpResponseMessage> Reply(HttpRequestMessage request)
        {
            calls++; Assert.Equal(HttpMethod.Patch, request.Method);
            Assert.EndsWith(profile.Id.ToString("D"), request.RequestUri!.AbsolutePath);
            var input = (await request.Content!.ReadFromJsonAsync(PlatformJsonContext.Default.ProfileInput))!;
            Assert.Equal(revision, input.ExpectedRevision); Assert.Equal(expectedRaw, input.Bio);
            Assert.Equal(profile.Kind, input.Kind); Assert.Equal(profile.DisplayName, input.DisplayName);
            Assert.Equal(profile.CountryCode, input.CountryCode); Assert.Equal(profile.Locale, input.Locale);
            revision++;
            return ProfileResponse(profile with { Bio = canonical, IsPublic = input.IsPublic, Revision = revision });
        }
        PeopleViewModel.ProfileSaveWork? first = null;
        for (var index = 0; index < 20; index++)
        {
            expectedRaw = index == 0 ? "  Cafe\u0301  " : "  biography " + index + "  ";
            canonical = index == 0 ? "Café" : "biography " + index;
            editor.Bio = expectedRaw; editor.IsPublic = index % 2 == 0;
            var actual = editor.SaveProfileCommand.ExecuteAsync(null); await actual;
            var work = editor.ProfileSaves.Last(); if (index == 0) first = work;
            Assert.Same(actual, work.ProducerTask); Assert.Same(actual, work.CommandTask);
            Assert.Same(work.ReturnedValue, work.SavedBaselineAcknowledgement); Assert.Null(work.FirstFailure);
            Assert.Equal(canonical, editor.Bio); Assert.Equal(revision, editor.CaptureDraft()["revision"]!.GetValue<long>());
            Assert.False(editor.HasDraft); Assert.Equal(Math.Min(index + 1, 2), editor.ProfileSaves.Count);
            Assert.Equal(Math.Min(index + 1, 2), editor.ProfileSaveRetentionScope.ChargedCustodyFrames);
            Assert.Same(profile, session.CurrentProfile); Assert.Same(account, session.Account); Assert.Same(choice, session.ProfileChoice);
            Assert.Null(editor.PublicProfile); Assert.Null(editor.Picker.Selected);
            Assert.Equal(canonical, editor.ProfileRecoveryDetails!.SavedBio); Assert.Equal(editor.IsPublic, editor.ProfileRecoveryDetails.SavedIsPublic);
            Assert.False(editor.ProfileRecoveryDetails.FieldsChanged); Assert.Null(editor.ProfileRecoveryDisplayFailure);
        }
        Assert.Equal(20, calls); Assert.NotNull(first); Assert.True(first.Action.IsExplicitlyRetired);
        Assert.Equal("  Cafe\u0301  ", first.Values.Bio); // Original submitted raw is never rewritten by server normalization.
        ReadPeopleCurrent(editor, editor.ProfileRecovery!, snapshot =>
        {
            var history = Assert.Single(snapshot.ImmutablePayload.Submissions);
            Assert.Equal("  biography 17  ", history.ImmutableInput.Bio);
            Assert.Equal(FormSubmissionDescription.Returned, history.Description);
        });
        Assert.Equal(1, editor.ProfileSaveRetentionScope.AcknowledgedHistoryCount);
    }

    [Fact]
    public async Task ProfilePatchUnknownFirstSurvivesCleanReturnsAndFreshActualProfileEditors()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        ProfileRevisionSession(session); var profile = session.CurrentProfile!;
        using var editor = new PeopleViewModel(session, new NoFiles()); editor.EditCurrentProfileCommand.Execute(null); editor.Bio = "unknown original";
        var original = new HttpRequestException("Actual original profile send failure");
        http.Route = (request, _) => ProfilePatch(request) ? Task.FromException<HttpResponseMessage>(original) : null;
        await editor.SaveProfileCommand.ExecuteAsync(null); var unknown = Assert.Single(editor.ProfileSaves);
        Assert.Same(original, unknown.OriginalSendFailure); Assert.Same(unknown.Client, unknown.FirstFailureReceiver);
        Assert.Same(original, Assert.Single(unknown.Failures)); Assert.Null(unknown.RequiredSendBindingFailure);
        Assert.Null(unknown.RequiredSendFailureReportingFailure); Assert.Null(unknown.OriginalSendFailureReportingFailure);
        var revision = profile.Revision; var savedBio = profile.Bio;
        for (var index = 0; index < 20; index++)
        {
            // Synthetic refreshed profile data through the real setter; a new object does not borrow an old returned DTO.
            session.CurrentProfile = profile with { Revision = revision, Bio = savedBio };
            editor.ClearPrivateContext(); editor.EditCurrentProfileCommand.Execute(null); editor.Bio = "later profile " + index;
            http.Route = (request, _) => ProfilePatch(request) ? Reply(request) : null;
            async Task<HttpResponseMessage> Reply(HttpRequestMessage request)
            {
                var input = (await request.Content!.ReadFromJsonAsync(PlatformJsonContext.Default.ProfileInput))!;
                Assert.Equal(revision, input.ExpectedRevision); savedBio = input.Bio; revision++;
                return ProfileResponse(profile with { Revision = revision, Bio = savedBio, IsPublic = input.IsPublic });
            }
            await editor.SaveProfileCommand.ExecuteAsync(null);
            Assert.Contains(editor.ProfileSaves, work => ReferenceEquals(work, unknown)); Assert.Same(original, unknown.FirstFailure);
            Assert.False(unknown.Action.IsExplicitlyRetired); Assert.Null(unknown.SavedBaselineAcknowledgement);
            Assert.Equal(index == 0 ? 2 : 3, editor.ProfileSaveRetentionScope.ChargedCustodyFrames);
        }
        Assert.Equal("unknown original", unknown.Values.Bio); Assert.Same(unknown, editor.ProfileCaptureHead!.Previous!.Previous!.Work);
        Assert.Null(editor.ProfileCaptureHead.Previous.Previous.Previous);
    }

    [Theory]
    [InlineData("public-profile")] [InlineData("picker-selected")] [InlineData("picker-row")]
    public async Task ProfilePatchActualPublicOrPickerBorrowPreventsCutUntilThatOwnerDropsIt(string borrow)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        ProfileRevisionSession(session); var profile = session.CurrentProfile!; var revision = profile.Revision;
        using var editor = new PeopleViewModel(session, new NoFiles()); editor.EditCurrentProfileCommand.Execute(null);
        http.Route = (request, _) => ProfilePatch(request) ? Reply(request) : null;
        async Task<HttpResponseMessage> Reply(HttpRequestMessage request)
        {
            var input = (await request.Content!.ReadFromJsonAsync(PlatformJsonContext.Default.ProfileInput))!;
            Assert.Equal(revision, input.ExpectedRevision); revision++;
            return ProfileResponse(profile with { Revision = revision, Bio = input.Bio, IsPublic = input.IsPublic });
        }
        editor.Bio = "first"; editor.IsPublic = true; await editor.SaveProfileCommand.ExecuteAsync(null); var first = Assert.Single(editor.ProfileSaves);
        editor.Bio = "second"; await editor.SaveProfileCommand.ExecuteAsync(null);
        if (borrow == "public-profile") editor.PublicProfile = first.ReturnedValue;
        else if (borrow == "picker-selected") editor.Picker.Selected = first.ReturnedValue;
        else editor.Picker.People.Add(first.ReturnedValue!);
        editor.Bio = "third"; await editor.SaveProfileCommand.ExecuteAsync(null);
        Assert.False(first.Action.IsExplicitlyRetired); Assert.Equal(3, editor.ProfileSaveRetentionScope.ChargedCustodyFrames);
        if (borrow == "public-profile") editor.PublicProfile = null;
        else if (borrow == "picker-selected") editor.Picker.Selected = null;
        else Assert.True(editor.Picker.People.Remove(first.ReturnedValue!));
        Assert.False(first.Action.IsExplicitlyRetired); // Ending a borrow alone is no retirement or acknowledgement.
        editor.Bio = "fourth"; await editor.SaveProfileCommand.ExecuteAsync(null);
        Assert.True(first.Action.IsExplicitlyRetired); Assert.Equal(2, editor.ProfileSaveRetentionScope.ChargedCustodyFrames);
        Assert.Equal("fourth", editor.Bio);
    }

    [Fact]
    public async Task ProfilePatchValidatedBaselineWithLaterPublicationFirstRemainsHeld()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        ProfileRevisionSession(session); var profile = session.CurrentProfile!; var revision = profile.Revision;
        using var editor = new PeopleViewModel(session, new NoFiles()); editor.EditCurrentProfileCommand.Execute(null); editor.Bio = "  normalized  ";
        http.Route = (request, _) => ProfilePatch(request) ? Reply(request) : null;
        async Task<HttpResponseMessage> Reply(HttpRequestMessage request)
        {
            var input = (await request.Content!.ReadFromJsonAsync(PlatformJsonContext.Default.ProfileInput))!;
            Assert.Equal(revision, input.ExpectedRevision); revision++;
            return ProfileResponse(profile with { Bio = input.Bio.Trim(), IsPublic = input.IsPublic, Revision = revision });
        }
        var original = new IOException("Actual Bio publication failure");
        PropertyChangedEventHandler observer = (_, args) =>
        { if (args.PropertyName == nameof(editor.Bio) && editor.Bio == "normalized") throw original; };
        editor.PropertyChanged += observer;
        try { await editor.SaveProfileCommand.ExecuteAsync(null); }
        finally { editor.PropertyChanged -= observer; }
        var held = Assert.Single(editor.ProfileSaves); Assert.Same(original, held.FirstFailure);
        Assert.Same(held.ReturnedValue, held.SavedBaselineAcknowledgement); Assert.False(held.ResponseRejected);
        Assert.Equal("normalized", editor.CaptureDraft()["savedBio"]!.GetValue<string>());
        for (var index = 0; index < 2; index++)
        { editor.Bio = "later " + index; await editor.SaveProfileCommand.ExecuteAsync(null); }
        Assert.Contains(editor.ProfileSaves, work => ReferenceEquals(work, held)); Assert.False(held.Action.IsExplicitlyRetired);
        Assert.Same(original, held.FirstFailure);
    }

    [Fact]
    public async Task ProfilePatchPendingFullAndNewerRawRemainOriginalUntilGenuineReturn()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        ProfileRevisionSession(session); var profile = session.CurrentProfile!;
        using var editor = new PeopleViewModel(session, new NoFiles()); editor.EditCurrentProfileCommand.Execute(null); editor.Bio = "original submitted";
        var started = ProfileSignal(); var reply = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously); var sends = 0; var requests = 0;
        http.Route = (request, _) =>
        { requests++; if (!ProfilePatch(request)) throw new InvalidOperationException("Busy open must precede request entry"); sends++; started.TrySetResult(); return reply.Task; };
        var actual = editor.SaveProfileCommand.ExecuteAsync(null);
        try
        {
            await ProfileWait(started.Task); var work = Assert.Single(editor.ProfileSaves);
            await WaitUntilAssignedAsync(() => work.ProducerTask is not null && work.Action.ActualFullTask is not null && work.SendTask is not null, actual);
            editor.Bio = "newer raw";
            await editor.OpenProfileAsync(Guid.NewGuid()); // Actual Busy read entry cannot replace the SaveProfile command Task.
            Assert.Same(actual, editor.SaveProfileCommand.ExecutionTask); Assert.Same(actual, work.ProducerTask);
            Assert.Same(actual, work.Action.ActualFullTask); Assert.Same(work, editor.ProfileCaptureHead!.Work);
            Assert.NotNull(work.SendTask); Assert.False(work.SendTask!.IsCompleted); Assert.False(actual.IsCompleted);
            Assert.Null(work.RequiredSendBindingFailure); Assert.Null(work.OriginalSendFailure);
            Assert.False(work.Action.IsExplicitlyRetired); Assert.Equal(1, sends); Assert.Equal(1, requests); Assert.Equal(1, editor.ProfileSaveRetentionScope.ChargedCustodyFrames);
        }
        finally { reply.TrySetResult(ProfileResponse(profile with { Bio = "original submitted", Revision = profile.Revision + 1 })); await actual; }
        var completed = Assert.Single(editor.ProfileSaves); Assert.Equal("newer raw", editor.Bio); Assert.True(editor.HasDraft);
        Assert.True(completed.SendTask!.IsCompletedSuccessfully); Assert.Null(completed.OriginalSendFailure);
        Assert.Null(completed.ReturnObservationReportingFailure);
        Assert.Null(completed.RequiredSendFailureReportingFailure); Assert.Null(completed.OriginalSendFailureReportingFailure);
        Assert.Same(completed.ReturnedValue, completed.SavedBaselineAcknowledgement);
        editor.ClearPrivateContext(); Assert.False(completed.Action.IsExplicitlyRetired); Assert.Equal(1, editor.ProfileSaveRetentionScope.ChargedCustodyFrames);
    }
    [AvaloniaTheory]
    [InlineData("public-profile")] [InlineData("picker-selected")] [InlineData("session-current")]
    [InlineData("session-choice")] [InlineData("session-pending")] [InlineData("session-account")]
    [InlineData("editor-discard")] [InlineData("public-clear")] [InlineData("picker-clear")]
    public async Task ProfilePatchCannotCutInsideActualIncomingSetterEditorOrClearCallback(string owner)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        ProfileRevisionSession(session); var profile = session.CurrentProfile!; var account = session.Account!; var revision = profile.Revision;
        using var editor = new PeopleViewModel(session, new NoFiles()); editor.EditCurrentProfileCommand.Execute(null);
        http.Route = (request, _) => ProfilePatch(request) ? Reply(request) : null;
        async Task<HttpResponseMessage> Reply(HttpRequestMessage request)
        {
            var input = (await request.Content!.ReadFromJsonAsync(PlatformJsonContext.Default.ProfileInput))!;
            Assert.Equal(revision, input.ExpectedRevision); revision++;
            return ProfileResponse(profile with { Revision = revision, Bio = input.Bio, IsPublic = input.IsPublic });
        }
        editor.Bio = "first"; await editor.SaveProfileCommand.ExecuteAsync(null); var first = Assert.Single(editor.ProfileSaves);
        editor.Bio = "second"; await editor.SaveProfileCommand.ExecuteAsync(null);
        if (owner == "editor-discard") session.CurrentProfile = first.ReturnedValue;
        if (owner == "public-clear") editor.PublicProfile = first.ReturnedValue;
        if (owner == "picker-clear") editor.Picker.Selected = first.ReturnedValue;
        editor.Bio = "third"; Task? nested = null; var called = false;
        var property = owner switch { "public-profile" or "public-clear" => nameof(editor.PublicProfile),
            "picker-selected" or "picker-clear" => nameof(editor.Picker.Selected), "session-current" => nameof(session.CurrentProfile),
            "session-choice" => nameof(session.ProfileChoice), "session-pending" => nameof(session.PendingProfile),
            "session-account" => nameof(session.Account), _ => nameof(editor.Bio) };
        void Borrowed(string? name)
        {
            if (called || name != property) return; called = true;
            if (owner == "editor-discard") session.CurrentProfile = profile;
            nested = editor.SaveProfileCommand.ExecuteAsync(null);
            Assert.False(first.Action.IsExplicitlyRetired); // The whole actual owner call is still entered.
        }
        INotifyPropertyChanging changingOwner = owner.StartsWith("session-", StringComparison.Ordinal) ? session
            : owner.StartsWith("picker-", StringComparison.Ordinal) ? editor.Picker : editor;
        INotifyPropertyChanged changedOwner = owner.StartsWith("picker-", StringComparison.Ordinal) ? editor.Picker : editor;
        PropertyChangingEventHandler changing = (_, args) => Borrowed(args.PropertyName);
        PropertyChangedEventHandler changed = (_, args) => Borrowed(args.PropertyName);
        var clearing = owner is "public-clear" or "picker-clear";
        if (clearing) changedOwner.PropertyChanged += changed; else changingOwner.PropertyChanging += changing;
        try
        {
            switch (owner)
            {
                case "public-profile": editor.PublicProfile = first.ReturnedValue; break;
                case "picker-selected": editor.Picker.Selected = first.ReturnedValue; break;
                case "session-current": session.CurrentProfile = first.ReturnedValue; break;
                case "session-choice": session.ProfileChoice = first.ReturnedValue; break;
                case "session-pending": session.PendingProfile = first.ReturnedValue; break;
                case "session-account": session.Account = account with { Profiles = [first.ReturnedValue!] }; break;
                case "editor-discard": editor.DiscardProfileDraftCommand.Execute(null); break;
                case "public-clear": editor.ClearPrivateContext(); break;
                default: editor.Picker.ClearPrivateContext(); break;
            }
        }
        finally
        {
            if (clearing) changedOwner.PropertyChanged -= changed; else changingOwner.PropertyChanging -= changing;
        }
        Assert.True(called); Assert.NotNull(nested); await nested!;
        Assert.False(first.Action.IsExplicitlyRetired); Assert.Contains(editor.ProfileSaves, work => ReferenceEquals(work, first));
        // Session/clear reentry may make the nested PATCH stale/non-entered; no success or ACK is forced here.
    }

    [AvaloniaTheory]
    [InlineData("picker")] [InlineData("session-current")] [InlineData("session-account")]
    public async Task ProfilePatchHoldsTheActualUnreturnedPublicationCallbackUntilItsOneOriginalReturn(string owner)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        ProfileRevisionSession(session); var profile = session.CurrentProfile!; var account = session.Account!; var revision = profile.Revision;
        using var editor = new PeopleViewModel(session, new NoFiles()); editor.EditCurrentProfileCommand.Execute(null);
        http.Route = (request, _) => ProfilePatch(request) ? Reply(request) : null;
        async Task<HttpResponseMessage> Reply(HttpRequestMessage request)
        {
            var input = (await request.Content!.ReadFromJsonAsync(PlatformJsonContext.Default.ProfileInput))!;
            Assert.Equal(revision, input.ExpectedRevision); revision++;
            return ProfileResponse(profile with { Revision = revision, Bio = input.Bio, IsPublic = input.IsPublic });
        }
        editor.Bio = "first"; await editor.SaveProfileCommand.ExecuteAsync(null); var first = Assert.Single(editor.ProfileSaves);
        editor.Bio = "second"; await editor.SaveProfileCommand.ExecuteAsync(null);
        Action? callback = null; session.OriginalPresentationPublisher = actual => { Assert.Null(callback); callback = actual; };
        try
        {
            if (owner == "picker") editor.Picker.Selected = first.ReturnedValue;
            else if (owner == "session-current") session.CurrentProfile = first.ReturnedValue;
            else session.Account = account with { Profiles = [first.ReturnedValue!] };
            Assert.NotNull(callback);
            if (owner == "picker") Assert.True(editor.Picker.HasSelectionSetupBorrow); else Assert.True(session.HasProfilePresentationBorrow);
            editor.Bio = "third"; await editor.SaveProfileCommand.ExecuteAsync(null);
            Assert.False(first.Action.IsExplicitlyRetired); Assert.Equal(3, editor.ProfileSaveRetentionScope.ChargedCustodyFrames);
            callback!(); // The existing supplied publisher delivers its actual retained original callback.
            if (owner == "picker") Assert.False(editor.Picker.HasSelectionSetupBorrow); else Assert.False(session.HasProfilePresentationBorrow);
        }
        finally { session.OriginalPresentationPublisher = null; }
        if (owner == "picker") editor.Picker.Selected = null;
        else if (owner == "session-current") session.CurrentProfile = profile;
        else session.Account = account;
        callback!(); // Consumed callback cannot re-publish its released original DTO.
        if (owner == "picker") Assert.Null(editor.Picker.Selected);
        else if (owner == "session-current") Assert.Same(profile, session.CurrentProfile);
        else Assert.Same(account, session.Account);
        editor.Bio = "fourth"; await editor.SaveProfileCommand.ExecuteAsync(null);
        Assert.True(first.Action.IsExplicitlyRetired); Assert.Equal(2, editor.ProfileSaveRetentionScope.ChargedCustodyFrames);
    }

    [AvaloniaFact]
    public async Task ProfilePatchStillHeldByActualFailedProfileCreationOriginalAccountAfterCurrentRosterReplacement()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        ProfileRevisionSession(session); var profile = session.CurrentProfile!; var account = session.Account!; var revision = profile.Revision;
        using var editor = new PeopleViewModel(session, new NoFiles()); editor.EditCurrentProfileCommand.Execute(null);
        var creationFailure = new HttpRequestException("Actual unrelated profile creation outcome is unknown");
        http.Route = (request, _) => MemoryIsProfilePost(request) ? Task.FromException<HttpResponseMessage>(creationFailure)
            : ProfilePatch(request) ? Reply(request) : null;
        async Task<HttpResponseMessage> Reply(HttpRequestMessage request)
        {
            var input = (await request.Content!.ReadFromJsonAsync(PlatformJsonContext.Default.ProfileInput))!;
            Assert.Equal(revision, input.ExpectedRevision); revision++;
            return ProfileResponse(profile with { Revision = revision, Bio = input.Bio, IsPublic = input.IsPublic });
        }
        editor.Bio = "first"; await editor.SaveProfileCommand.ExecuteAsync(null); var first = Assert.Single(editor.ProfileSaves);
        editor.Bio = "second"; await editor.SaveProfileCommand.ExecuteAsync(null);
        session.Account = account with { Profiles = [first.ReturnedValue!] };
        FillCreation(session); await session.CreateProfileCommand.ExecuteAsync(null);
        var creation = Assert.Single(session.ProfileCreationSubmissions); Assert.Same(creationFailure, creation.FirstFailure);
        Assert.Same(first.ReturnedValue, Assert.Single(creation.OriginalAccount!.Profiles));
        session.Account = account; // Current visible roster no longer borrows the returned DTO; original work still does.
        for (var index = 0; index < 2; index++)
        { editor.Bio = "later " + index; await editor.SaveProfileCommand.ExecuteAsync(null); }
        Assert.True(session.RetainsProfileValue(first.ReturnedValue!)); Assert.False(first.Action.IsExplicitlyRetired);
        Assert.Contains(editor.ProfileSaves, work => ReferenceEquals(work, first)); Assert.Equal(3, editor.ProfileSaveRetentionScope.ChargedCustodyFrames);
    }

    [AvaloniaTheory]
    [InlineData("follow", "enter")] [InlineData("follow", "release")]
    [InlineData("picker", "enter")] [InlineData("picker", "release")]
    public async Task ProfilePatchCannotCutCapturedReadValuesInsideActualBusyEntryOrWholeReturn(string owner, string edge)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        ProfileRevisionSession(session); var profile = session.CurrentProfile!; var revision = profile.Revision;
        using var editor = new PeopleViewModel(session, new NoFiles()); editor.EditCurrentProfileCommand.Execute(null);
        http.Route = (request, _) => ProfilePatch(request) ? Reply(request)
            : request.RequestUri!.AbsolutePath.EndsWith("/follow", StringComparison.Ordinal)
                ? Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NoContent))
                : request.RequestUri.AbsolutePath.EndsWith("/people", StringComparison.Ordinal)
                    ? Task.FromException<HttpResponseMessage>(new HttpRequestException("Actual picker read failed before replacing its original rows")) : null;
        async Task<HttpResponseMessage> Reply(HttpRequestMessage request)
        {
            var input = (await request.Content!.ReadFromJsonAsync(PlatformJsonContext.Default.ProfileInput))!;
            Assert.Equal(revision, input.ExpectedRevision); revision++;
            return ProfileResponse(profile with { Revision = revision, Bio = input.Bio, IsPublic = input.IsPublic });
        }
        editor.Bio = "first"; await editor.SaveProfileCommand.ExecuteAsync(null); var first = Assert.Single(editor.ProfileSaves);
        editor.Bio = "second"; await editor.SaveProfileCommand.ExecuteAsync(null);
        if (owner == "follow") editor.PublicProfile = first.ReturnedValue;
        else editor.Picker.People.Add(first.ReturnedValue!);
        editor.Bio = "third"; Task? nested = null; var called = false;
        var reader = owner == "follow" ? (Aquavelle.UI.Features.Connected.ConnectedFeatureViewModel)editor : editor.Picker;
        void Borrowed(string? name)
        {
            if (called || name != nameof(editor.IsBusy) || reader.IsBusy) return; called = true;
            if (owner == "follow") editor.PublicProfile = null; else editor.Picker.ClearPrivateContext();
            Assert.True(reader.HasRequestBorrow); // Real read still owns its closure/old row view, even with Busy false.
            nested = editor.SaveProfileCommand.ExecuteAsync(null);
            Assert.False(first.Action.IsExplicitlyRetired);
        }
        PropertyChangingEventHandler changing = (_, args) => Borrowed(args.PropertyName);
        PropertyChangedEventHandler changed = (_, args) => Borrowed(args.PropertyName);
        if (edge == "enter") reader.PropertyChanging += changing; else reader.PropertyChanged += changed;
        try
        {
            if (owner == "follow") await editor.FollowCommand.ExecuteAsync(null);
            else await editor.Picker.SearchCommand.ExecuteAsync(null);
        }
        finally
        {
            if (edge == "enter") reader.PropertyChanging -= changing; else reader.PropertyChanged -= changed;
        }
        Assert.True(called); Assert.NotNull(nested); await nested!;
        Assert.False(reader.HasRequestBorrow); Assert.False(first.Action.IsExplicitlyRetired);
        Assert.Equal(3, editor.ProfileSaveRetentionScope.ChargedCustodyFrames);
        var nestedWork = editor.ProfileSaves.Last();
        editor.Bio = "fourth"; await editor.SaveProfileCommand.ExecuteAsync(null);
        Assert.True(first.Action.IsExplicitlyRetired);
        Assert.False(nestedWork.Action.IsExplicitlyRetired); // Exact current command remains borrowed, including a no-Send nested entry.
        Assert.Contains(editor.ProfileSaves, work => ReferenceEquals(work, nestedWork));
        // Busy reentry can prevent the nested producer from sending; no nested ACK/success or two-frame total is forced.
    }

    // R1219: public draft/command/notification seams and actual captured readers; all cases UNRUN.
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ProfileNullRevisionRefusalReturnsItsActualTypedOutcomeAfterCleanupAndKeepsLaterRaw(bool omitted)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var editor = new PeopleViewModel(ProfileRevisionSession(session), new NoFiles()); editor.EditCurrentProfileCommand.Execute(null);
        RestoreProfileWithoutRevision(editor, omitted); var before = editor.CaptureDraft(); var sends = 0; var called = false;
        http.Route = (request, _) => { if (ProfilePatch(request)) sends++; return null; };
        PropertyChangingEventHandler later = (_, args) =>
        {
            if (called || args.PropertyName != nameof(editor.Status)) return; called = true;
            editor.Bio = "later live biography"; editor.IsPublic = false;
        };
        editor.PropertyChanging += later;
        Task actual;
        try { actual = editor.SaveProfileCommand.ExecuteAsync(null); await actual; }
        finally { editor.PropertyChanging -= later; }
        var work = Assert.Single(editor.ProfileSaves);
        var full = Assert.IsAssignableFrom<Task<PeopleViewModel.ProfileLocalRefusal?>>(actual);
        var outcome = await full; Assert.NotNull(outcome); Assert.Same(outcome, work.LocalRefusal);
        Assert.Same(work.LocalRefusalIdentity, outcome.WorkIdentity); Assert.Same(outcome.Failure, work.FirstFailure);
        Assert.Same(editor, work.FirstFailureReceiver); Assert.Same(outcome.Failure, Assert.Single(work.Failures));
        var recorded = Assert.Single(work.Action.Failures); Assert.Same(editor, recorded.OriginalReceiver); Assert.Same(outcome.Failure, recorded.Error);
        Assert.Same(actual, work.CommandTask); Assert.Same(actual, work.ProducerTask); Assert.Same(actual, work.Action.ActualFullTask);
        Assert.True(work.InputReadReturned); Assert.Null(work.InputReadBorrow); AssertPeopleCapturedValues(editor, work);
        Assert.Null(work.Values.ExpectedRevision); Assert.True(work.Values.IsEditing); Assert.Equal(session.CurrentProfile!.Id, work.Values.EditingProfileId);
        Assert.Equal("  original local biography 🪴  ", work.Values.Bio); Assert.True(work.Values.IsPublic);
        Assert.True(called); Assert.Equal("later live biography", editor.Bio); Assert.False(editor.IsPublic); Assert.True(editor.HasDraft);
        Assert.Equal(before["savedBio"]!.GetValue<string>(), editor.CaptureDraft()["savedBio"]!.GetValue<string>());
        Assert.Null(editor.CaptureDraft()["revision"]); Assert.Equal(0, sends); Assert.False(editor.IsBusy);
        Assert.Equal(AppText.Get("ui.open.your.current.profile.for.editing.first"), editor.Status);
        Assert.True(work.LocalRefusalStatusAccepted); Assert.Null(work.ParsedRequest); Assert.Null(work.SendTask);
        Assert.False(work.ReturnObserved); Assert.Null(work.ReturnedValue); Assert.Null(work.SavedBaselineAcknowledgement);
        Assert.Null(work.LocalRefusalAcknowledgement); Assert.Null(work.LocalPatchNonentry); Assert.False(work.Action.IsExplicitlyRetired);
        Assert.Same(actual, editor.SaveProfileCommand.ExecutionTask); Assert.Equal(1, editor.ProfileSaveRetentionScope.ChargedCustodyFrames);
    }

    [Fact]
    public async Task RepeatedProfileNullRevisionRefusalsBeyondSixteenRetireOnlyEarlierUnborrowedExactFailures()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var editor = new PeopleViewModel(ProfileRevisionSession(session), new NoFiles()); editor.EditCurrentProfileCommand.Execute(null);
        RestoreProfileWithoutRevision(editor, false); var sends = 0; PeopleViewModel.ProfileSaveWork? first = null;
        http.Route = (request, _) => { if (ProfilePatch(request)) sends++; return null; };
        for (var index = 0; index < 20; index++)
        {
            editor.Bio = "local refusal raw " + index;
            var actual = editor.SaveProfileCommand.ExecuteAsync(null); await actual;
            var work = editor.ProfileSaves.Last(); first ??= work;
            Assert.Same(await Assert.IsAssignableFrom<Task<PeopleViewModel.ProfileLocalRefusal?>>(actual), work.LocalRefusal);
            Assert.NotNull(work.LocalRefusal); Assert.Same(work.LocalRefusal.Failure, work.FirstFailure);
            Assert.False(work.Action.IsExplicitlyRetired); Assert.Same(actual, work.ProducerTask); Assert.Same(actual, work.CommandTask);
            Assert.Equal("local refusal raw " + index, editor.Bio); Assert.Null(editor.CaptureDraft()["revision"]);
            Assert.Equal(Math.Min(index + 1, 2), editor.ProfileSaves.Count);
            Assert.Equal(Math.Min(index + 1, 2), editor.ProfileSaveRetentionScope.ChargedCustodyFrames);
        }
        Assert.Equal(0, sends); Assert.NotNull(first); Assert.True(first.Action.IsExplicitlyRetired);
        Assert.Equal("local refusal raw 0", first.Values.Bio); Assert.NotNull(first.LocalPatchNonentry); Assert.NotNull(first.LocalRefusalAcknowledgement);
        Assert.Same(first.LocalRefusal, first.LocalRefusalAcknowledgement.Outcome);
        Assert.Same(first.LocalRefusalIdentity, first.LocalRefusalAcknowledgement.WorkIdentity);
        Assert.Equal(1, editor.ProfileSaveRetentionScope.AcknowledgedHistoryCount);
        ReadPeopleCurrent(editor, editor.ProfileRecovery!, snapshot =>
        {
            var history = Assert.Single(snapshot.ImmutablePayload.Submissions);
            Assert.Equal("local refusal raw 17", history.ImmutableInput.Bio);
            Assert.Equal(FormSubmissionDescription.FailedUnknown, history.Description); // Preserve the existing descriptive label.
        });
        Assert.NotNull(editor.ProfileCaptureHead?.Previous); Assert.Null(editor.ProfileCaptureHead!.Previous!.Previous);
    }

    [Theory]
    [InlineData(0)] [InlineData(-1)]
    public async Task NonNullProfileRevisionStillEntersTheOriginalPatchAndUnknownSendRemainsHeld(long revision)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var editor = new PeopleViewModel(ProfileRevisionSession(session), new NoFiles()); editor.EditCurrentProfileCommand.Execute(null);
        var draft = editor.CaptureDraft(); draft["revision"] = revision; draft["bio"] = "actual sent revision"; editor.RestoreDraft(draft);
        var original = new HttpRequestException("Actual original PATCH outcome remains unknown"); var sends = 0;
        http.Route = (request, _) => { if (!ProfilePatch(request)) return null; sends++; return Task.FromException<HttpResponseMessage>(original); };
        var actual = editor.SaveProfileCommand.ExecuteAsync(null); await actual; var work = Assert.Single(editor.ProfileSaves);
        Assert.Null(await Assert.IsAssignableFrom<Task<PeopleViewModel.ProfileLocalRefusal?>>(actual)); Assert.Null(work.LocalRefusal);
        Assert.Equal(1, sends); Assert.Equal(revision, work.ParsedRequest!.ExpectedRevision); Assert.True(work.SendTask!.IsFaulted);
        Assert.Same(original, work.FirstFailure); Assert.Same(work.Client, work.FirstFailureReceiver); Assert.Same(original, work.OriginalSendFailure);
        Assert.Null(work.LocalRefusalAcknowledgement); Assert.False(work.Action.IsExplicitlyRetired); Assert.Equal(1, editor.ProfileSaveRetentionScope.ChargedCustodyFrames);
    }

    [Theory]
    [InlineData("opening")] [InlineData("status")] [InlineData("busy-release")]
    public async Task ProfileLocalRefusalNeverAcknowledgesOpeningOrAdditionalStatusCleanupFailures(string edge)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var editor = new PeopleViewModel(ProfileRevisionSession(session), new NoFiles()); editor.EditCurrentProfileCommand.Execute(null);
        RestoreProfileWithoutRevision(editor, false); var sends = 0;
        var observer = new ArgumentException(AppText.Get("ui.open.your.current.profile.for.editing.first"));
        http.Route = (request, _) => { if (ProfilePatch(request)) sends++; return null; };
        PropertyChangingEventHandler fail = (_, args) =>
        {
            if (edge == "status" && args.PropertyName == nameof(editor.Status)
                || edge == "opening" && args.PropertyName == nameof(editor.IsBusy) && !editor.IsBusy
                || edge == "busy-release" && args.PropertyName == nameof(editor.IsBusy) && editor.IsBusy) throw observer;
        };
        editor.PropertyChanging += fail; Task actual;
        try { actual = editor.SaveProfileCommand.ExecuteAsync(null); Assert.Same(observer, await Record.ExceptionAsync(() => actual)); }
        finally { editor.PropertyChanging -= fail; }
        var held = Assert.Single(editor.ProfileSaves);
        if (edge == "opening") { Assert.Null(held.LocalRefusal); Assert.Same(observer, held.FirstFailure); }
        else
        {
            Assert.NotNull(held.LocalRefusal); Assert.Same(held.LocalRefusal.Failure, held.FirstFailure);
            Assert.NotSame(observer, held.FirstFailure); Assert.Equal(2, held.Failures.Count); Assert.Same(observer, held.Failures[1]);
        }
        for (var index = 0; index < 4; index++) { editor.Bio = "later clean local " + index; await editor.SaveProfileCommand.ExecuteAsync(null); }
        Assert.Contains(editor.ProfileSaves, row => ReferenceEquals(row, held)); Assert.False(held.Action.IsExplicitlyRetired);
        Assert.Null(held.LocalRefusalAcknowledgement); Assert.Equal(0, sends); Assert.False(editor.IsBusy);
        Assert.Equal(3, editor.ProfileSaveRetentionScope.ChargedCustodyFrames);
    }

    [AvaloniaTheory]
    [InlineData("actor-aba")] [InlineData("editor")]
    public async Task ProfileGuardSourceMarkerCannotAdoptAfterActualStatusActorOrEditorReplacement(string change)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var editor = new PeopleViewModel(ProfileRevisionSession(session), new NoFiles()); editor.EditCurrentProfileCommand.Execute(null);
        RestoreProfileWithoutRevision(editor, false); var original = session.CurrentProfile; var called = false; var sends = 0;
        http.Route = (request, _) => { if (ProfilePatch(request)) sends++; return null; };
        PropertyChangingEventHandler replace = (_, args) =>
        {
            if (called || args.PropertyName != nameof(editor.Status)) return; called = true;
            if (change == "actor-aba") { session.CurrentProfile = session.Profiles.First(row => !ReferenceEquals(row, original)); session.CurrentProfile = original; }
            else editor.DiscardProfileDraftCommand.Execute(null);
            editor.Bio = "new owner biography"; editor.Status = "new owner status";
        };
        editor.PropertyChanging += replace; Task actual;
        try { actual = editor.SaveProfileCommand.ExecuteAsync(null); await actual; }
        finally { editor.PropertyChanging -= replace; }
        var held = Assert.Single(editor.ProfileSaves); Assert.True(called); Assert.NotNull(held.LocalRefusal);
        Assert.Null(await Assert.IsAssignableFrom<Task<PeopleViewModel.ProfileLocalRefusal?>>(actual));
        Assert.False(held.LocalRefusalStatusAccepted); Assert.Null(held.LocalRefusalAcknowledgement); Assert.Null(held.LocalPatchNonentry);
        Assert.False(held.Action.IsExplicitlyRetired); Assert.Equal(1, editor.ProfileSaveRetentionScope.ChargedCustodyFrames);
        Assert.Equal("new owner biography", editor.Bio); Assert.Equal("new owner status", editor.Status); Assert.Equal(0, sends);
    }

    [Fact]
    public async Task ProfileLocalRefusalKeepsTheActualCapturedSnapshotBorrowUntilPositiveReturn()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var editor = new PeopleViewModel(ProfileRevisionSession(session), new NoFiles()); editor.EditCurrentProfileCommand.Execute(null);
        RestoreProfileWithoutRevision(editor, false); await editor.SaveProfileCommand.ExecuteAsync(null); var first = Assert.Single(editor.ProfileSaves);
        var reader = new object(); Assert.True(first.Recovery.TryBorrowCapturedSnapshot(first.Action, editor, reader, out var borrow));
        try
        {
            Assert.Equal(first.Values.Bio, borrow!.Snapshot.ImmutablePayload.ImmutableRawInput.Bio);
            await editor.SaveProfileCommand.ExecuteAsync(null); await editor.SaveProfileCommand.ExecuteAsync(null);
            Assert.False(first.Action.IsExplicitlyRetired); Assert.Contains(editor.ProfileSaves, row => ReferenceEquals(row, first));
            Assert.Equal(3, editor.ProfileSaveRetentionScope.ChargedCustodyFrames);
        }
        finally { Assert.True(first.Recovery.TryReturnSnapshotBorrow(borrow!, editor, reader)); }
        Assert.False(first.Action.IsExplicitlyRetired); // Return of the actual reader alone grants no retirement.
        await editor.SaveProfileCommand.ExecuteAsync(null); Assert.True(first.Action.IsExplicitlyRetired);
        Assert.Equal(2, editor.ProfileSaveRetentionScope.ChargedCustodyFrames);
    }

    [Fact]
    public async Task ProfileGuardStatusReentryCannotCutTheStillRunningOriginalFullTask()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var editor = new PeopleViewModel(ProfileRevisionSession(session), new NoFiles()); editor.EditCurrentProfileCommand.Execute(null);
        RestoreProfileWithoutRevision(editor, false); Task? nested = null; PeopleViewModel.ProfileSaveWork? original = null; var called = false;
        PropertyChangingEventHandler reenter = (_, args) =>
        {
            if (called || args.PropertyName != nameof(editor.Status)) return; called = true; original = Assert.Single(editor.ProfileSaves);
            Assert.False(original.ProducerTask!.IsCompleted); nested = editor.SaveProfileCommand.ExecuteAsync(null);
            Assert.False(original.Action.IsExplicitlyRetired); Assert.Null(original.LocalPatchNonentry); Assert.Null(original.LocalRefusalAcknowledgement);
        };
        editor.PropertyChanging += reenter;
        try { await editor.SaveProfileCommand.ExecuteAsync(null); }
        finally { editor.PropertyChanging -= reenter; }
        Assert.True(called); Assert.NotNull(nested); await nested!; Assert.NotNull(original);
        Assert.Single(editor.ProfileSaves); Assert.Equal(1, editor.ProfileSaveRetentionScope.ChargedCustodyFrames);
        Assert.False(original.Action.IsExplicitlyRetired); Assert.NotNull(await Assert.IsAssignableFrom<Task<PeopleViewModel.ProfileLocalRefusal?>>(original.ProducerTask));
    }

    [Fact]
    public async Task ProfileLocalKnownFailureDoesNotAcknowledgeAnAdditionalOriginalReportedError()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var editor = new PeopleViewModel(ProfileRevisionSession(session), new NoFiles()); editor.EditCurrentProfileCommand.Execute(null);
        RestoreProfileWithoutRevision(editor, false); await editor.SaveProfileCommand.ExecuteAsync(null); var held = Assert.Single(editor.ProfileSaves);
        var otherReceiver = new object(); var other = new IOException("Additional actual reported failure remains unacknowledged");
        held.Recovery.RecordActionFailure(held.Action, otherReceiver, other); // Existing public reporting seam; no production fault hook.
        for (var index = 0; index < 4; index++) { editor.Bio = "later local " + index; await editor.SaveProfileCommand.ExecuteAsync(null); }
        Assert.False(held.Action.IsExplicitlyRetired); Assert.Null(held.LocalRefusalAcknowledgement);
        Assert.Same(held.LocalRefusal!.Failure, held.Action.FirstFailure); Assert.Equal(2, held.Action.Failures.Count);
        Assert.Same(otherReceiver, held.Action.Failures[1].OriginalReceiver); Assert.Same(other, held.Action.Failures[1].Error);
        Assert.Equal(3, editor.ProfileSaveRetentionScope.ChargedCustodyFrames);
    }

    [Fact]
    public async Task ActualUnknownProfileSendSurvivesTwentyLaterKnownLocalRefusalsAndPrivateEditorReplacement()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var editor = new PeopleViewModel(ProfileRevisionSession(session), new NoFiles()); editor.EditCurrentProfileCommand.Execute(null);
        editor.Bio = "actual original unknown PATCH"; var unknownFailure = new HttpRequestException("Actual original send outcome is unknown"); var sends = 0;
        http.Route = (request, _) => { if (!ProfilePatch(request)) return null; sends++; return Task.FromException<HttpResponseMessage>(unknownFailure); };
        await editor.SaveProfileCommand.ExecuteAsync(null); var unknown = Assert.Single(editor.ProfileSaves); var oldRecovery = unknown.Recovery;
        RestoreProfileWithoutRevision(editor, false); Assert.NotSame(oldRecovery, editor.ProfileRecovery);
        for (var index = 0; index < 20; index++)
        {
            editor.Bio = "later refused biography " + index; await editor.SaveProfileCommand.ExecuteAsync(null);
            Assert.Contains(editor.ProfileSaves, row => ReferenceEquals(row, unknown)); Assert.False(unknown.Action.IsExplicitlyRetired);
            Assert.Same(unknownFailure, unknown.FirstFailure); Assert.Same(unknown.Client, unknown.FirstFailureReceiver); Assert.Same(unknownFailure, unknown.OriginalSendFailure);
            Assert.Equal(index == 0 ? 2 : 3, editor.ProfileSaveRetentionScope.ChargedCustodyFrames);
        }
        Assert.Equal(1, sends); Assert.True(unknown.SendTask!.IsFaulted); Assert.Null(unknown.LocalRefusal);
        Assert.Equal("actual original unknown PATCH", unknown.Values.Bio); Assert.Null(unknown.SavedBaselineAcknowledgement);
        Assert.Equal("later refused biography 19", editor.Bio); Assert.Null(editor.CaptureDraft()["revision"]);
    }

    private static void RestoreProfileWithoutRevision(PeopleViewModel editor, bool omitted)
    {
        var draft = editor.CaptureDraft(); draft["editingProfile"] = true; draft["bio"] = "  original local biography 🪴  "; draft["public"] = true;
        if (omitted) draft.Remove("revision"); else draft["revision"] = null;
        editor.RestoreDraft(draft); Assert.True(editor.IsEditingProfile); Assert.Null(editor.CaptureDraft()["revision"]);
    }
}
