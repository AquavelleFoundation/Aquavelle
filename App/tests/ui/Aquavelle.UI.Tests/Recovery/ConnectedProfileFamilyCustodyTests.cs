// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Profile;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Recovery;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Features.Connected;

// Existing real CloudSessionTests/Product command/Gateway owners. Nineteen authored rows UNRUN.
// These managed source cases prove no remote commit, native cleanup or restart outcome.
public sealed partial class CloudSessionTests
{
    [Theory]
    [InlineData("discard")] [InlineData("restore")] [InlineData("clear")] [InlineData("profile")]
    public async Task ConnectedProfileFamilySeventeenthSaveAfterFreshEpochsKeepsRawAndEntersNoProducer(string epoch)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var editor = new PeopleViewModel(ProfileRevisionSession(session), new NoFiles()); editor.EditCurrentProfileCommand.Execute(null);
        await FillProfileFamilyAsync(editor, session, http, 16, epoch);
        var scope = editor.ProfileSaveRetentionScope; var head = editor.ProfileCaptureHead;
        ProfileFamilyEpoch(editor, session, epoch, 16); editor.Bio = "  seventeenth private biography 🪴  "; editor.IsPublic = true;
        var before = editor.CaptureDraft().ToJsonString(); var recovery = editor.ProfileRecovery; var busy = 0; var sends = 0;
        http.Route = (_, _) => { sends++; throw new InvalidOperationException("Full custody must precede the producer request"); };
        PropertyChangedEventHandler observer = (_, args) => { if (args.PropertyName == nameof(editor.IsBusy)) busy++; };
        editor.PropertyChanged += observer;
        try { await editor.SaveProfileCommand.ExecuteAsync(null); }
        finally { editor.PropertyChanged -= observer; }
        Assert.Equal(before, editor.CaptureDraft().ToJsonString()); Assert.Same(recovery, editor.ProfileRecovery);
        Assert.Equal(16, editor.ProfileSaves.Count); Assert.Equal(16, scope.ChargedCustodyFrames); Assert.Same(head, editor.ProfileCaptureHead);
        Assert.Equal(0, sends); Assert.Equal(0, busy); Assert.Equal(AppText.Get("ui.form.custody.full"), editor.Status);
        editor.Bio = "still editable"; Assert.Equal("still editable", editor.Bio);
        editor.ClearPrivateContext(); editor.EditCurrentProfileCommand.Execute(null);
        Assert.True(editor.IsEditingProfile); editor.Bio = "reopened private editor"; Assert.Equal("reopened private editor", editor.Bio);
        Assert.Same(scope, editor.ProfileSaveRetentionScope); Assert.Equal(16, scope.ChargedCustodyFrames);
    }

    [Theory]
    [InlineData("success")] [InlineData("fault")] [InlineData("cancel")]
    public async Task ConnectedProfileFamilyTaskSettlementWithoutRevisionAcknowledgementDoesNotRefund(string settlement)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var editor = new PeopleViewModel(ProfileRevisionSession(session), new NoFiles()); var calls = 0;
        http.Route = (_, _) =>
        {
            calls++; var profile = session.CurrentProfile!;
            return Task.FromResult(ProfileResponse(profile with { Bio = editor.Bio, IsPublic = editor.IsPublic, Revision = profile.Revision }));
        };
        var fault = new IOException("Original profile busy observer"); var cancelled = new OperationCanceledException(new CancellationToken(true));
        PropertyChangingEventHandler observer = (_, args) =>
        {
            if (args.PropertyName != nameof(editor.IsBusy) || editor.IsBusy || settlement == "success") return;
            if (settlement == "cancel") throw cancelled; throw fault;
        };
        editor.PropertyChanging += observer;
        try
        {
            for (var index = 0; index < 16; index++)
            {
                editor.ClearPrivateContext(); editor.EditCurrentProfileCommand.Execute(null); editor.Bio = "actual original " + index;
                var actual = editor.SaveProfileCommand.ExecuteAsync(null); var error = await Record.ExceptionAsync(() => actual);
                var work = editor.ProfileSaves[index]; Assert.Same(actual, work.ProducerTask); Assert.Same(actual, work.Action.ActualFullTask);
                if (settlement == "success") { Assert.Null(error); Assert.True(actual.IsCompletedSuccessfully); Assert.True(work.ReturnObserved); Assert.True(work.ResponseRejected); Assert.Null(work.SavedBaselineAcknowledgement); }
                else if (settlement == "fault") { Assert.Same(fault, error); Assert.True(actual.IsFaulted); Assert.Same(fault, work.FirstFailure); }
                else { Assert.Same(cancelled, error); Assert.True(actual.IsCanceled); Assert.Same(cancelled, work.FirstFailure); }
                Assert.Equal(index + 1, editor.ProfileSaveRetentionScope.ChargedCustodyFrames);
            }
        }
        finally { editor.PropertyChanging -= observer; }
        editor.ClearPrivateContext(); editor.EditCurrentProfileCommand.Execute(null); editor.Bio = "full family draft";
        await editor.SaveProfileCommand.ExecuteAsync(null);
        Assert.Equal(settlement == "success" ? 16 : 0, calls); Assert.Equal(16, editor.ProfileSaves.Count);
        Assert.Equal(16, editor.ProfileSaveRetentionScope.ChargedCustodyFrames); Assert.Equal("full family draft", editor.Bio);
    }

    [Theory]
    [InlineData(false, false)] [InlineData(true, false)] [InlineData(false, true)]
    public async Task ConnectedProfileFamilyPendingOriginalTaskAndLateReturnStayWithOldEditor(bool restore, bool failed)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var editor = new PeopleViewModel(ProfileRevisionSession(session), new NoFiles()); editor.EditCurrentProfileCommand.Execute(null);
        var profile = session.CurrentProfile!; editor.Bio = "original pending private raw"; var draft = editor.CaptureDraft();
        var entered = ProfileSignal(); var reply = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var failure = new HttpRequestException("Original failed PATCH after private editor replacement");
        using var response = ProfileResponse(profile with { Bio = "late returned biography", Revision = profile.Revision + 1 });
        http.Route = (request, _) => { if (!ProfilePatch(request)) return null; entered.TrySetResult(); return reply.Task; };
        var actual = editor.SaveProfileCommand.ExecuteAsync(null); PeopleViewModel.ProfileSaveWork? work = null;
        var failures = new PresentationCleanup();
        try
        {
            await ProfileWait(entered.Task); work = Assert.Single(editor.ProfileSaves); var prefix = editor.ProfileCaptureHead!;
            Assert.Same(actual, work.ProducerTask); Assert.Same(actual, work.Action.ActualFullTask); Assert.False(actual.IsCompleted);
            Assert.Same(work, prefix.Work); Assert.Same(work.Values, prefix.Values); Assert.Same(work.InputStamp, prefix.InputStamp);
            Assert.True(work.InputReadReturned); Assert.Null(work.InputReadBorrow); AssertPeopleCapturedValues(editor, work);
            var closed = PeopleCurrentValues(editor, work.Recovery);
            if (restore) editor.RestoreDraft(draft); else editor.DiscardProfileDraftCommand.Execute(null);
            Assert.False(work.Recovery.TryGetOwnedInputStamp(out _)); Assert.False(work.Recovery.HasCurrentCheckpoint);
            Assert.Equal(work.Values, closed); AssertPeopleCapturedValues(editor, work);
            Assert.Null(editor.ProfileClosedSnapshotFailure);
            editor.Bio = "new editor raw"; editor.Status = "new editor status";
            Assert.NotSame(work.Recovery, editor.ProfileRecovery); Assert.Same(prefix, editor.ProfileCaptureHead);
            Assert.Equal("original pending private raw", prefix.Values.Bio); Assert.Equal(1, editor.ProfileSaveRetentionScope.ChargedCustodyFrames);
        }
        catch (Exception error) { failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
        finally
        {
            if (failed)
            {
                reply.TrySetException(failure);
                try { await reply.Task; }
                catch (Exception error) when (ReferenceEquals(error, failure)) { }
                catch (Exception error) { failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
            }
            else reply.TrySetResult(response);
            try { await actual; }
            catch (Exception error) { failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
        }
        failures.ThrowIfFailed();
        Assert.NotNull(work);
        if (failed)
        {
            Assert.False(work.ReturnObserved); Assert.Null(work.ReturnedValue); Assert.True(work.SendTask!.IsFaulted);
            Assert.Same(failure, work.OriginalSendFailure); Assert.Same(failure, work.FirstFailure); Assert.Same(failure, work.Action.FirstFailure);
        }
        else { Assert.True(work.ReturnObserved); Assert.Same(await work.SendTask!, work.ReturnedValue); }
        Assert.False(work.Recovery.TryGetOwnedInputStamp(out _));
        Assert.Null(work.SavedBaselineAcknowledgement); Assert.False(work.Action.IsExplicitlyRetired);
        Assert.Same(actual, work.Action.ActualFullTask); Assert.Equal("new editor raw", editor.Bio); Assert.Equal("new editor status", editor.Status);
        Assert.Equal(profile.Revision, editor.CaptureDraft()["revision"]!.GetValue<long>());
        Assert.Equal(profile.Bio, editor.CaptureDraft()["savedBio"]!.GetValue<string>());
        Assert.Equal(1, editor.ProfileSaveRetentionScope.ChargedCustodyFrames);
    }

    [Theory]
    [InlineData("status")] [InlineData("raw-aba")] [InlineData("actor-aba")] [InlineData("editor")]
    public async Task ConnectedProfileFamilyCapacityFeedbackCannotOverwriteNewerRawStatusOrAba(string change)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var editor = new PeopleViewModel(ProfileRevisionSession(session), new NoFiles()); editor.EditCurrentProfileCommand.Execute(null);
        await FillProfileFamilyAsync(editor, session, http, 16, "clear"); editor.Bio = "original current raw";
        var before = PeopleStamp(editor.ProfileRecovery!); var original = session.CurrentProfile; var called = false; var sends = 0;
        http.Route = (_, _) => { sends++; throw new InvalidOperationException("No new request at full custody"); };
        PropertyChangingEventHandler observer = (_, args) =>
        {
            if (called || args.PropertyName != nameof(editor.Status)) return; called = true;
            if (change == "raw-aba") { editor.Bio = "intervening raw"; editor.Bio = "original current raw"; }
            if (change == "actor-aba")
            {
                session.CurrentProfile = session.Profiles.First(profile => !ReferenceEquals(profile, original)); session.CurrentProfile = original;
                editor.Bio = "new actor raw";
            }
            if (change == "editor") { editor.ClearPrivateContext(); editor.EditCurrentProfileCommand.Execute(null); editor.Bio = "new editor raw"; }
            editor.Status = "newer owner status";
        };
        editor.PropertyChanging += observer;
        try { await editor.SaveProfileCommand.ExecuteAsync(null); }
        finally { editor.PropertyChanging -= observer; }
        Assert.True(called); Assert.Equal("newer owner status", editor.Status); Assert.Equal(0, sends);
        Assert.Equal(change == "editor" ? "new editor raw" : change == "actor-aba" ? "new actor raw" : "original current raw", editor.Bio);
        if (change != "status") Assert.NotSame(before, PeopleStamp(editor.ProfileRecovery!));
        Assert.Equal(16, editor.ProfileSaves.Count); Assert.Equal(16, editor.ProfileSaveRetentionScope.ChargedCustodyFrames);
    }

    [Fact]
    public async Task ConnectedProfileFamilyActualReturnedBaselineAndPublicationFailureRemainChargedAfterDiscard()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var editor = new PeopleViewModel(ProfileRevisionSession(session), new NoFiles()); editor.EditCurrentProfileCommand.Execute(null); editor.Bio = "submitted";
        var profile = session.CurrentProfile!; var returned = profile with { Bio = "committed normalization", IsPublic = true, Revision = profile.Revision + 1 };
        var first = new IOException("Original returned biography observer");
        http.Route = (request, _) => ProfilePatch(request) ? Task.FromResult(ProfileResponse(returned)) : null;
        PropertyChangedEventHandler observer = (_, args) =>
        { if (args.PropertyName == nameof(editor.Bio) && editor.Bio == returned.Bio) { editor.Bio = "newer live raw"; throw first; } };
        editor.PropertyChanged += observer;
        try { await editor.SaveProfileCommand.ExecuteAsync(null); }
        finally { editor.PropertyChanged -= observer; }
        var work = Assert.Single(editor.ProfileSaves); Assert.True(work.ReturnObserved); Assert.Same(first, work.FirstFailure);
        Assert.Equal(returned.Bio, editor.CaptureDraft()["savedBio"]!.GetValue<string>()); Assert.Equal("newer live raw", editor.Bio);
        editor.DiscardProfileDraftCommand.Execute(null); Assert.Equal(returned.Bio, editor.Bio); Assert.True(editor.IsPublic); Assert.False(editor.HasDraft);
        Assert.Equal(1, editor.ProfileSaveRetentionScope.ChargedCustodyFrames); Assert.Same(work, editor.ProfileCaptureHead!.Work);
        await FillProfileFamilyAsync(editor, session, http, 15, "restore"); editor.Bio = "seventeenth after known return";
        await editor.SaveProfileCommand.ExecuteAsync(null);
        Assert.Equal(16, editor.ProfileSaves.Count); Assert.Equal(16, editor.ProfileSaveRetentionScope.ChargedCustodyFrames);
        Assert.Same(first, work.FirstFailure); Assert.Equal("seventeenth after known return", editor.Bio);
    }

    [Fact]
    public async Task ConnectedProfileFamilyRawCopyRefusalChargesNothingAndKeepsActualEditorError()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var editor = new PeopleViewModel(ProfileRevisionSession(session), new NoFiles()); editor.EditCurrentProfileCommand.Execute(null);
        var text = new string('x', RawFormSnapshotLimits.MaximumFieldCodeUnits + 1); editor.Bio = text;
        var first = await Assert.ThrowsAsync<ArgumentException>(() => editor.SaveProfileCommand.ExecuteAsync(null));
        Assert.Same(text, editor.Bio); Assert.Same(first, editor.ProfileCaptureFailure); Assert.True(editor.HasDraft);
        Assert.Null(editor.ProfileCaptureHead); Assert.Empty(editor.ProfileSaves); Assert.Equal(0, editor.ProfileSaveRetentionScope.ChargedCustodyFrames);
        editor.Bio = "valid newer raw"; Assert.Null(editor.ProfileCaptureFailure);
        http.Route = (request, _) => ProfilePatch(request) ? Task.FromException<HttpResponseMessage>(new HttpRequestException("Original send failure")) : null;
        await editor.SaveProfileCommand.ExecuteAsync(null);
        Assert.Equal(1, editor.ProfileSaveRetentionScope.ChargedCustodyFrames); Assert.Equal("valid newer raw", Assert.Single(editor.ProfileSaves).Values.Bio);
    }

    [Fact]
    public async Task ConnectedProfileFamilyStopJoinsTheOriginalPendingTaskWithoutRefundOrReplay()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var editor = new PeopleViewModel(ProfileRevisionSession(session), new NoFiles()); editor.EditCurrentProfileCommand.Execute(null); editor.Bio = "retained at stop";
        var profile = session.CurrentProfile!; var entered = ProfileSignal(); var sends = 0;
        var reply = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var response = ProfileResponse(profile with { Bio = editor.Bio, Revision = profile.Revision + 1 });
        http.Route = (request, _) => { if (!ProfilePatch(request)) return null; sends++; entered.TrySetResult(); return reply.Task; };
        var actual = editor.SaveProfileCommand.ExecuteAsync(null); Task? join = null; var failures = new PresentationCleanup();
        try
        {
            await ProfileWait(entered.Task); var work = Assert.Single(editor.ProfileSaves);
            join = editor.BeginStop(failures); Assert.False(join.IsCompleted); Assert.Same(actual, work.ProducerTask);
            editor.ClearPrivateContext(); Assert.Null(editor.ProfileRecovery); Assert.Equal("", editor.Bio);
            Assert.Equal("retained at stop", work.Values.Bio); Assert.Same(work, editor.ProfileCaptureHead!.Work);
            await editor.SaveProfileCommand.ExecuteAsync(null); Assert.Equal(1, editor.ProfileSaveRetentionScope.ChargedCustodyFrames);
        }
        finally { reply.TrySetResult(response); await actual; if (join is not null) await join; }
        Assert.Equal(1, sends); Assert.Single(editor.ProfileSaves); Assert.Equal(1, editor.ProfileSaveRetentionScope.ChargedCustodyFrames); failures.ThrowIfFailed();
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ConnectedProfilePrivateReplacementDropsOnlyTheClosedOwnSnapshotBeforeRawNotices(bool stopped)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var editor = new PeopleViewModel(ProfileRevisionSession(session), new NoFiles()); editor.EditCurrentProfileCommand.Execute(null);
        editor.Bio = "private spelling kept only by escaped immutable alias"; editor.IsPublic = true;
        var previous = editor.ProfileRecovery!; var raw = PeopleCurrentValues(editor, previous);
        var scope = editor.ProfileSaveRetentionScope; bool? droppedAtBioNotice = null;
        if (stopped) { editor.SealProfileMemoryInput(); editor.SealInteractiveAdmission(); }
        PropertyChangedEventHandler notice = (sender, args) => { if (args.PropertyName == nameof(editor.Bio)) droppedAtBioNotice = !previous.TryGetOwnedInputStamp(out _); };
        editor.PropertyChanged += notice;
        try { editor.ClearPrivateContext(); }
        finally { editor.PropertyChanged -= notice; }
        Assert.True(droppedAtBioNotice); Assert.False(previous.TryGetOwnedInputStamp(out _)); Assert.False(previous.HasCurrentCheckpoint);
        Assert.Throws<InvalidOperationException>(() => _ = previous.Current); Assert.Null(editor.ProfileClosedSnapshotFailure);
        Assert.Equal("private spelling kept only by escaped immutable alias", raw.Bio); // The surviving independent value copy is not an escaped recovery snapshot.
        Assert.Equal("", editor.Bio); Assert.False(editor.IsPublic); Assert.False(editor.IsEditingProfile);
        Assert.Same(scope, editor.ProfileSaveRetentionScope); Assert.Equal(0, scope.ChargedCustodyFrames); Assert.Empty(editor.ProfileSaves);
        if (stopped) Assert.Null(editor.ProfileRecovery);
        else { Assert.NotSame(previous, editor.ProfileRecovery); Assert.Equal("", PeopleCurrentValues(editor, editor.ProfileRecovery!).Bio); }
    }

    private static async Task FillProfileFamilyAsync(PeopleViewModel editor, CloudSessionViewModel session, Gateway http, int count, string epoch)
    {
        http.Route = (request, _) => ProfilePatch(request) ? Task.FromException<HttpResponseMessage>(new HttpRequestException("Original retained profile request")) : null;
        for (var index = 0; index < count; index++)
        {
            ProfileFamilyEpoch(editor, session, epoch, index); editor.Bio = "retained private biography " + index;
            await editor.SaveProfileCommand.ExecuteAsync(null); var work = editor.ProfileSaves.Last();
            Assert.NotNull(work.SendTask); Assert.NotNull(work.ProducerTask); Assert.NotNull(work.FirstFailure);
        }
    }

    private static void ProfileFamilyEpoch(PeopleViewModel editor, CloudSessionViewModel session, string epoch, int index)
    {
        if (epoch == "discard") editor.DiscardProfileDraftCommand.Execute(null);
        else if (epoch == "restore") editor.RestoreDraft(editor.CaptureDraft());
        else
        {
            editor.ClearPrivateContext();
            if (epoch == "profile") session.CurrentProfile = session.Profiles[index % session.Profiles.Count];
            editor.EditCurrentProfileCommand.Execute(null);
        }
        Assert.True(editor.IsEditingProfile);
    }
}
