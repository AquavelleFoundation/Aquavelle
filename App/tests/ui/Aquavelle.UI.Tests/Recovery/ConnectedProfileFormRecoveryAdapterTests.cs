// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Profile;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Recovery;
using Innvt.Framework.Avalonia.Presentation;
using Innvt.Framework.Abstractions.Recovery;
using Innvt.Framework.Core.Recovery;

namespace Aquavelle.UI.Tests.Features.Connected;

// Source-only cases of original commands, tasks and HTTP boundaries. Memory is not
// a persistent checkpoint, external-effect proof, native admission or key custody.
public sealed partial class CloudSessionTests
{
    [Theory]
    [InlineData(null)] [InlineData("")] [InlineData("  ")] [InlineData("\ud800")]
    public void ConnectedProfileRawCopiesNullableInvalidOriginalTextAndFacts(string? text)
    {
        var id = Guid.NewGuid(); var raw = new ConnectedProfileRawForm(text, true, id, -1, true, null, id, text, -2, -3);
        Assert.Same(text, raw.Bio); Assert.Same(text, raw.Gateway); Assert.Equal(id, raw.EditingProfileId);
        Assert.Null(raw.AccountId); Assert.Equal(id, raw.ActingProfileId); Assert.True(raw.IsPublic);
        Assert.True(raw.IsEditing); Assert.Equal(-1, raw.ExpectedRevision); Assert.Equal(-3, raw.EditorVersion);
    }

    [Fact] public async Task ConnectedProfileSaveFreezesBeforeBusyAndCommittedBaselineDoesNotOverwriteLaterRaw()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var editor = new PeopleViewModel(ProfileRevisionSession(session), new NoFiles());
        editor.EditCurrentProfileCommand.Execute(null); var profile = session.CurrentProfile!;
        editor.Bio = "Submitted bio"; editor.IsPublic = true;
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously); var entered = ProfileSignal();
        http.Route = (request, _) => { if (!ProfilePatch(request)) return null; entered.TrySetResult(); return response.Task; };
        PropertyChangedEventHandler later = (_, args) =>
        { if (args.PropertyName == nameof(editor.IsBusy) && editor.IsBusy) { editor.Bio = "Later bio"; editor.IsPublic = false; } };
        using var originalReply = ProfileResponse(profile with { Bio = "Submitted bio", IsPublic = true, Revision = profile.Revision + 1 });
        Exception? first = null; editor.PropertyChanged += later; var actual = editor.SaveProfileCommand.ExecuteAsync(null);
        try
        {
            await ProfileWait(entered.Task); var work = Assert.Single(editor.ProfileSaves);
            Assert.True(work.InputReadReturned); Assert.Null(work.InputReadBorrow); Assert.Null(work.InputReadFailure);
            AssertPeopleCapturedValues(editor, work);
            Assert.Equal("Submitted bio", work.Values.Bio); Assert.True(work.Values.IsPublic); Assert.Equal(profile.Id, work.Values.EditingProfileId);
            Assert.Equal("Submitted bio", work.ParsedRequest!.Bio); Assert.True(work.ParsedRequest.IsPublic);
            Assert.Equal(profile.Revision, work.ParsedRequest.ExpectedRevision); Assert.Equal(profile.DisplayName, work.ParsedRequest.DisplayName);
            Assert.Same(actual, work.ProducerTask); Assert.Same(actual, work.Action.ActualFullTask); Assert.Same(work, work.Action.OriginalReceiver);
            response.TrySetResult(originalReply); await actual;
            Assert.True(work.ReturnObserved); Assert.Same(await work.SendTask!, work.ReturnedValue); Assert.Same(work.ReturnedValue, work.Action.ActualReturnedValue);
            Assert.Equal("Later bio", editor.Bio); Assert.False(editor.IsPublic); Assert.True(editor.HasDraft);
            Assert.Equal("Submitted bio", editor.CaptureDraft()["savedBio"]!.GetValue<string>()); Assert.True(editor.CaptureDraft()["savedPublic"]!.GetValue<bool>());
            Assert.Equal("Submitted bio", editor.ProfileRecoveryDetails!.SavedBio); Assert.True(editor.ProfileRecoveryDetails.SavedIsPublic);
            Assert.True(editor.ProfileRecoveryDetails.FieldsChanged); Assert.Null(editor.ProfileRecoveryDisplayFailure);
            editor.PropertyChanged -= later; editor.DiscardProfileDraftCommand.Execute(null);
            Assert.Equal("Submitted bio", editor.Bio); Assert.True(editor.IsPublic); Assert.False(editor.HasDraft);
            Assert.False(editor.ProfileRecoveryDetails!.FieldsChanged); Assert.True(editor.HasProfileRecoveryDetails);
        }
        catch (Exception error) { first = error; }
        finally
        {
            editor.PropertyChanged -= later; response.TrySetResult(originalReply);
            var failures = new PresentationCleanup(first);
            try { await actual; } catch (Exception error) { if (!ReferenceEquals(error, first)) failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
            failures.ThrowIfFailed();
        }
    }

    [Fact] public async Task ConnectedProfileRepeatedExplicitSaveUsesUniqueWorkAndRealReturnedRevision()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var editor = new PeopleViewModel(ProfileRevisionSession(session), new NoFiles());
        editor.EditCurrentProfileCommand.Execute(null); var profile = session.CurrentProfile!; var sends = 0;
        http.Route = (request, _) =>
        { if (!ProfilePatch(request)) return null; sends++; return Task.FromResult(ProfileResponse(profile with { Bio = sends == 1 ? "First" : "Second", Revision = profile.Revision + sends })); };
        editor.Bio = "First"; await editor.SaveProfileCommand.ExecuteAsync(null); var first = Assert.Single(editor.ProfileSaves);
        editor.Bio = "Second"; await editor.SaveProfileCommand.ExecuteAsync(null); var second = editor.ProfileSaves[1];
        Assert.Same(first.Recovery, second.Recovery); Assert.NotSame(first, second); Assert.NotSame(first.Action, second.Action);
        Assert.Same(first, first.Action.OriginalReceiver); Assert.Same(second, second.Action.OriginalReceiver); Assert.Same(first.Client, second.Client);
        Assert.Equal(profile.Revision + 1, second.Values.ExpectedRevision); Assert.Equal(profile.Revision + 1, second.ParsedRequest!.ExpectedRevision);
        Assert.Equal(2, sends); Assert.Equal("Second", editor.Bio); Assert.False(editor.HasDraft); Assert.Null(first.FirstFailure); Assert.Null(second.FirstFailure);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ConnectedProfileOpeningChangingOrChangedFailureRetainsRealProducerAndFirst(bool changed)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var editor = new PeopleViewModel(ProfileRevisionSession(session), new NoFiles());
        editor.EditCurrentProfileCommand.Execute(null); editor.Bio = "Kept raw";
        var first = new IOException("Original busy listener");
        PropertyChangingEventHandler before = (_, args) => { if (args.PropertyName == nameof(editor.IsBusy) && !editor.IsBusy) throw first; };
        PropertyChangedEventHandler after = (_, args) => { if (args.PropertyName == nameof(editor.IsBusy) && editor.IsBusy) throw first; };
        if (changed) editor.PropertyChanged += after; else editor.PropertyChanging += before;
        Task actual = Task.CompletedTask;
        try { actual = editor.SaveProfileCommand.ExecuteAsync(null); Assert.Same(first, await Assert.ThrowsAsync<IOException>(() => actual)); }
        finally { editor.PropertyChanging -= before; editor.PropertyChanged -= after; }
        var work = Assert.Single(editor.ProfileSaves); Assert.Same(actual, work.ProducerTask); Assert.Same(actual, work.Action.ActualFullTask);
        Assert.Same(first, work.FirstFailure); Assert.Same(editor, work.FirstFailureReceiver); Assert.Same(first, work.Action.FirstFailure);
        Assert.Null(work.SendTask); Assert.Equal("Kept raw", editor.Bio); Assert.True(editor.HasDraft); Assert.False(editor.IsBusy);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ConnectedProfileActorChangeAndA_B_AAtBusyPreventAnyProfileTransmission(bool returnToA)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var editor = new PeopleViewModel(ProfileRevisionSession(session), new NoFiles());
        editor.EditCurrentProfileCommand.Execute(null); editor.Bio = "Original actor"; var original = session.CurrentProfile; var sends = 0;
        http.Route = (request, _) => { if (ProfilePatch(request)) sends++; return null; };
        PropertyChangedEventHandler change = (_, args) =>
        { if (args.PropertyName == nameof(editor.IsBusy) && editor.IsBusy) { session.CurrentProfile = session.Profiles[1]; if (returnToA) session.CurrentProfile = original; } };
        editor.PropertyChanged += change;
        try { await editor.SaveProfileCommand.ExecuteAsync(null); }
        finally { editor.PropertyChanged -= change; }
        var work = Assert.Single(editor.ProfileSaves); Assert.Same(original, work.Profile); Assert.Equal(0, sends);
        Assert.Null(work.SendTask); Assert.IsType<InvalidOperationException>(work.FirstFailure); Assert.False(work.ReturnObserved);
        Assert.Null(editor.ProfileRecoveryDetails); Assert.False(editor.HasProfileRecoveryDetails);
    }

    [Fact] public async Task ConnectedProfileFailedActualSendKeepsOriginalReceiverFirstAndUncommittedRaw()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var editor = new PeopleViewModel(ProfileRevisionSession(session), new NoFiles());
        editor.EditCurrentProfileCommand.Execute(null); var saved = editor.Bio; editor.Bio = "Uncommitted";
        var first = new HttpRequestException("Original profile Send");
        http.Route = (request, _) => ProfilePatch(request) ? Task.FromException<HttpResponseMessage>(first) : null;
        await editor.SaveProfileCommand.ExecuteAsync(null); var work = Assert.Single(editor.ProfileSaves);
        Assert.Same(first, work.FirstFailure); Assert.Same(work.Client, work.FirstFailureReceiver); Assert.Same(first, work.Action.FirstFailure);
        Assert.True(work.SendTask!.IsFaulted); Assert.False(work.ReturnObserved); Assert.Equal("Uncommitted", editor.Bio); Assert.True(editor.HasDraft);
        Assert.Equal(saved, editor.CaptureDraft()["savedBio"]!.GetValue<string>()); Assert.False(editor.IsBusy);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ConnectedProfileReturnedPublicationFailureKeepsCommittedBaselineAndNewerRaw(bool argument)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var editor = new PeopleViewModel(ProfileRevisionSession(session), new NoFiles());
        editor.EditCurrentProfileCommand.Execute(null); var profile = session.CurrentProfile!; editor.Bio = "Submitted";
        var returned = profile with { Bio = "Server committed normalization", IsPublic = true, Revision = profile.Revision + 1 };
        http.Route = (request, _) => ProfilePatch(request) ? Task.FromResult(ProfileResponse(returned)) : null;
        Exception first = argument ? new ArgumentException("Original returned Bio observer") : new IOException("Original returned Bio observer");
        PropertyChangedEventHandler fail = (_, args) =>
        { if (args.PropertyName == nameof(editor.Bio) && editor.Bio == returned.Bio) { editor.Bio = "Newer raw"; throw first; } };
        editor.PropertyChanged += fail;
        try { await editor.SaveProfileCommand.ExecuteAsync(null); }
        finally { editor.PropertyChanged -= fail; }
        var work = Assert.Single(editor.ProfileSaves); Assert.True(work.ReturnObserved); Assert.Same(first, work.FirstFailure); Assert.Same(editor, work.FirstFailureReceiver);
        Assert.Equal("Newer raw", editor.Bio); Assert.True(editor.HasDraft); Assert.Equal(returned.Bio, editor.CaptureDraft()["savedBio"]!.GetValue<string>());
        Assert.StartsWith(AppText.Get("ui.profile.saved.refresh.account.to.load.its.updated.revision"), editor.Status);
        editor.DiscardProfileDraftCommand.Execute(null); Assert.Equal(returned.Bio, editor.Bio); Assert.True(editor.IsPublic); Assert.False(editor.HasDraft);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ConnectedProfileResetAndSameIdV1RestoreFenceOlderReturnedProfile(bool restore)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var editor = new PeopleViewModel(ProfileRevisionSession(session), new NoFiles());
        editor.EditCurrentProfileCommand.Execute(null); var profile = session.CurrentProfile!; editor.Bio = "Original submission"; var draft = editor.CaptureDraft();
        var entered = ProfileSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        http.Route = (request, _) => { if (!ProfilePatch(request)) return null; entered.TrySetResult(); return response.Task; };
        using var originalReply = ProfileResponse(profile with { Bio = "Old returned", Revision = profile.Revision + 1 }); Exception? first = null;
        var actual = editor.SaveProfileCommand.ExecuteAsync(null);
        try
        {
            await ProfileWait(entered.Task);
            if (restore) editor.RestoreDraft(draft); else editor.DiscardProfileDraftCommand.Execute(null);
            editor.Bio = "New editor";
            response.TrySetResult(originalReply); await actual;
            var work = Assert.Single(editor.ProfileSaves); Assert.True(work.ReturnObserved); Assert.Same(await work.SendTask!, work.ReturnedValue);
            Assert.Null(work.SavedBaselineAcknowledgement); Assert.False(work.Action.IsExplicitlyRetired);
            Assert.Equal("New editor", editor.Bio); Assert.True(editor.HasDraft); Assert.Equal(profile.Revision, editor.CaptureDraft()["revision"]!.GetValue<long>());
            Assert.Equal(profile.Bio, editor.CaptureDraft()["savedBio"]!.GetValue<string>());
            Assert.Equal(profile.Bio, editor.ProfileRecoveryDetails!.SavedBio); Assert.Equal(profile.IsPublic, editor.ProfileRecoveryDetails.SavedIsPublic);
            Assert.True(editor.ProfileRecoveryDetails.FieldsChanged); Assert.Null(editor.ProfileRecoveryDisplayFailure);
        }
        catch (Exception error) { first = error; }
        finally
        {
            response.TrySetResult(originalReply); var failures = new PresentationCleanup(first);
            try { await actual; } catch (Exception error) { if (!ReferenceEquals(error, first)) failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
            failures.ThrowIfFailed();
        }
    }

    [Fact] public async Task ConnectedProfileRawPrewriteCallbackCannotInjectOldInputIntoNewActor()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var editor = new PeopleViewModel(ProfileRevisionSession(session), new NoFiles());
        editor.EditCurrentProfileCommand.Execute(null); editor.Bio = "Original raw";
        PropertyChangingEventHandler change = (_, args) => { if (args.PropertyName == nameof(editor.Bio)) session.CurrentProfile = session.Profiles[1]; };
        editor.PropertyChanging += change;
        try { editor.Bio = "Stale borrowed write"; }
        finally { editor.PropertyChanging -= change; }
        Assert.Equal("Original raw", editor.Bio); Assert.NotEqual("Stale borrowed write", PeopleCurrentValues(editor, editor.ProfileRecovery!).Bio);
        Assert.Empty(editor.ProfileSaves);
    }

    [Fact] public async Task ConnectedProfileBoundRefusalLeavesLiveOversizedTextAndNoProducerOrBusy()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var editor = new PeopleViewModel(ProfileRevisionSession(session), new NoFiles());
        editor.EditCurrentProfileCommand.Execute(null); var text = new string('x', RawFormSnapshotLimits.MaximumFieldCodeUnits + 1); editor.Bio = text;
        var busy = 0; PropertyChangedEventHandler change = (_, args) => { if (args.PropertyName == nameof(editor.IsBusy)) busy++; };
        editor.PropertyChanged += change;
        try { await Assert.ThrowsAsync<ArgumentException>(() => editor.SaveProfileCommand.ExecuteAsync(null)); }
        finally { editor.PropertyChanged -= change; }
        Assert.Same(text, editor.Bio); Assert.True(editor.HasDraft); Assert.Empty(editor.ProfileSaves); Assert.Equal(0, busy);
        Assert.IsType<ArgumentException>(editor.ProfileCaptureFailure);
    }

    [Fact] public async Task ConnectedProfileClosedIntakeRetainsOriginalSaveUntilOriginalJoinAndDoesNotReplay()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var editor = new PeopleViewModel(ProfileRevisionSession(session), new NoFiles());
        editor.EditCurrentProfileCommand.Execute(null); editor.Bio = "Submitted";
        var entered = ProfileSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously); var sends = 0;
        http.Route = (request, _) => { if (!ProfilePatch(request)) return null; sends++; entered.TrySetResult(); return response.Task; };
        var actual = editor.SaveProfileCommand.ExecuteAsync(null);
        try
        {
            await ProfileWait(entered.Task); var work = Assert.Single(editor.ProfileSaves);
            editor.SealProfileMemoryInput(); editor.SealInteractiveAdmission(); var failures = new PresentationCleanup(); var join = editor.BeginStop(failures);
            Assert.False(join.IsCompleted); Assert.Same(actual, work.ProducerTask); Assert.Same(actual, work.Action.ActualFullTask);
            editor.Bio = "Not admitted"; Assert.Equal("Submitted", editor.Bio); await editor.SaveProfileCommand.ExecuteAsync(null); Assert.Single(editor.ProfileSaves);
            response.TrySetResult(ProfileResponse(work.Profile with { Bio = "Submitted", Revision = work.Profile.Revision + 1 })); await actual; await join;
            Assert.Equal(1, sends); Assert.True(actual.IsCompleted); Assert.Null(editor.ProfileSaves[0].BookkeepingFailure); failures.ThrowIfFailed();
        }
        finally { response.TrySetCanceled(TestContext.Current.CancellationToken); await actual; }
    }

    [Fact] public async Task ConnectedProfileStoppedContextClearDoesNotLeavePrivateBioBehindClosedSetters()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var editor = new PeopleViewModel(ProfileRevisionSession(session), new NoFiles());
        editor.EditCurrentProfileCommand.Execute(null); editor.Bio = "Private profile draft"; editor.IsPublic = true;
        var raw = PeopleCurrentValues(editor, editor.ProfileRecovery!);
        editor.SealProfileMemoryInput(); Assert.True(editor.ProfileRecovery!.TryGetOwnedInputStamp(out _));
        Assert.Null(editor.ProfileRecoveryDetails); Assert.False(editor.HasProfileRecoveryDetails);
        editor.SealInteractiveAdmission(); editor.ClearPrivateContext();
        Assert.Null(editor.ProfileRecoveryDetails); Assert.False(editor.HasProfileRecoveryDetails);
        Assert.Equal("", editor.Bio); Assert.False(editor.IsPublic); Assert.False(editor.IsEditingProfile); Assert.False(editor.HasDraft);
        Assert.Equal("Private profile draft", raw.Bio); Assert.True(raw.IsPublic); Assert.Null(editor.ProfileRecovery); Assert.Empty(editor.ProfileSaves);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ConnectedProfileExplicitDiscardBorrowedCallbackKeepsNewerRaw(bool publicField)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); using var editor = new PeopleViewModel(ProfileRevisionSession(session), new NoFiles());
        editor.EditCurrentProfileCommand.Execute(null); var savedBio = editor.Bio; var savedPublic = editor.IsPublic;
        editor.Bio = "Unsent"; editor.IsPublic = !savedPublic;
        var once = false;
        PropertyChangingEventHandler change = (_, args) =>
        {
            if (once || args.PropertyName != (publicField ? nameof(editor.IsPublic) : nameof(editor.Bio))) return;
            once = true; editor.Bio = "Newer during discard";
        };
        editor.PropertyChanging += change;
        try { editor.DiscardProfileDraftCommand.Execute(null); }
        finally { editor.PropertyChanging -= change; }
        Assert.True(once); Assert.Equal("Newer during discard", editor.Bio); Assert.True(editor.HasDraft);
        Assert.Equal(savedBio, editor.CaptureDraft()["savedBio"]!.GetValue<string>());
        Assert.Equal(savedPublic, editor.CaptureDraft()["savedPublic"]!.GetValue<bool>()); Assert.Empty(editor.ProfileSaves);
    }

    [Fact]
    public async Task ProfileRecoveryDetailsKeepKnownValuesAndDiscardBothCurrentFieldsWithoutSending()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var editor = new PeopleViewModel(ProfileRevisionSession(session), new NoFiles()); var profile = session.CurrentProfile!;
        Assert.Null(editor.ProfileRecoveryDetails); editor.EditCurrentProfileCommand.Execute(null);
        var original = editor.ProfileRecoveryDetails!; Assert.Equal(profile.Bio, original.SavedBio);
        Assert.Equal(profile.IsPublic, original.SavedIsPublic); Assert.False(original.FieldsChanged);
        editor.Bio = "Unsent local biography"; editor.IsPublic = !profile.IsPublic;
        Assert.Equal(profile.Bio, editor.ProfileRecoveryDetails!.SavedBio); Assert.Equal(profile.IsPublic, editor.ProfileRecoveryDetails.SavedIsPublic);
        Assert.True(editor.ProfileRecoveryDetails.FieldsChanged); var oldSession = editor.ProfileRecovery!;
        editor.DiscardProfileDraftCommand.Execute(null);
        Assert.False(oldSession.TryGetOwnedInputStamp(out _)); Assert.NotSame(oldSession, editor.ProfileRecovery);
        Assert.Equal(profile.Bio, editor.Bio); Assert.Equal(profile.IsPublic, editor.IsPublic);
        Assert.Equal(profile.Bio, editor.ProfileRecoveryDetails!.SavedBio); Assert.False(editor.ProfileRecoveryDetails.FieldsChanged);
        Assert.Empty(editor.ProfileSaves); Assert.Equal(0, editor.ProfileSaveRetentionScope.ChargedCustodyFrames);
        Assert.Null(editor.ProfileRecoveryDisplayFailure); Assert.Equal(1, http.AccountRequests);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ProfileRecoveryDisclosureCallbacksCannotReinstallAnOlderEditorOrActor(bool afterCommit)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var editor = new PeopleViewModel(ProfileRevisionSession(session), new NoFiles()); editor.EditCurrentProfileCommand.Execute(null);
        var profile = session.CurrentProfile!; var once = false;
        void Replace()
        {
            once = true;
            if (afterCommit) session.CurrentProfile = session.Profiles[1];
            else { editor.DiscardProfileDraftCommand.Execute(null); editor.Bio = "Newer editor input"; }
        }
        PropertyChangingEventHandler changing = (_, args) => { if (!afterCommit && !once && args.PropertyName == nameof(editor.ProfileRecoveryDetails)) Replace(); };
        PropertyChangedEventHandler changed = (_, args) => { if (afterCommit && !once && args.PropertyName == nameof(editor.ProfileRecoveryDetails)) Replace(); };
        editor.PropertyChanging += changing; editor.PropertyChanged += changed;
        try { editor.Bio = "Superseded outer input"; }
        finally { editor.PropertyChanging -= changing; editor.PropertyChanged -= changed; }
        Assert.True(once);
        if (afterCommit) { Assert.Null(editor.ProfileRecoveryDetails); Assert.False(editor.HasProfileRecoveryDetails); }
        else
        {
            Assert.Equal("Newer editor input", editor.Bio); Assert.Equal(profile.Bio, editor.ProfileRecoveryDetails!.SavedBio);
            Assert.Equal(profile.IsPublic, editor.ProfileRecoveryDetails.SavedIsPublic); Assert.True(editor.ProfileRecoveryDetails.FieldsChanged);
        }
        Assert.Empty(editor.ProfileSaves); Assert.Equal(0, editor.ProfileSaveRetentionScope.ChargedCustodyFrames);
        Assert.Null(editor.ProfileRecoveryDisplayFailure); Assert.Equal(1, http.AccountRequests);
    }

    [Fact]
    public async Task ProfileRecoveryDisplayFailureKeepsItsFirstDiagnosticWithoutBlockingCurrentRawOrSavingWork()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var editor = new PeopleViewModel(ProfileRevisionSession(session), new NoFiles()); editor.EditCurrentProfileCommand.Execute(null);
        var original = new IOException("Original optional disclosure observer"); var later = new IOException("Later optional disclosure observer");
        Exception expected = original;
        PropertyChangingEventHandler changing = (_, args) => { if (args.PropertyName == nameof(editor.ProfileRecoveryDetails)) throw expected; };
        editor.PropertyChanging += changing;
        try
        {
            editor.Bio = "Retained current raw"; Assert.Equal("Retained current raw", editor.Bio); Assert.Null(editor.ProfileRecoveryDetails);
            Assert.Same(original, editor.ProfileRecoveryDisplayFailure); expected = later; editor.IsPublic = !editor.IsPublic;
            Assert.Same(original, editor.ProfileRecoveryDisplayFailure); Assert.Null(editor.ProfileCaptureFailure);
            var profile = session.CurrentProfile!;
            var returned = profile with { Bio = "Server accepted bio", IsPublic = editor.IsPublic, Revision = profile.Revision + 1 };
            http.Route = (request, _) => ProfilePatch(request) ? Task.FromResult(ProfileResponse(returned)) : null;
            var actual = editor.SaveProfileCommand.ExecuteAsync(null); await actual; var work = Assert.Single(editor.ProfileSaves);
            Assert.Same(actual, work.CommandTask); Assert.Same(actual, work.ProducerTask); Assert.Same(actual, work.Action.ActualFullTask);
            Assert.Same(await work.SendTask!, work.ReturnedValue); Assert.Same(work.ReturnedValue, work.SavedBaselineAcknowledgement);
            Assert.Null(work.FirstFailure); Assert.Null(work.BookkeepingFailure); Assert.Null(editor.ProfileRecoveryDetails);
            Assert.Same(original, editor.ProfileRecoveryDisplayFailure); Assert.Equal("Server accepted bio", editor.Bio);
        }
        finally { editor.PropertyChanging -= changing; }
        editor.Bio = "Current preview can recover";
        Assert.NotNull(editor.ProfileRecoveryDetails); Assert.True(editor.ProfileRecoveryDetails.FieldsChanged);
        Assert.Equal("Server accepted bio", editor.ProfileRecoveryDetails.SavedBio);
        Assert.Same(original, editor.ProfileRecoveryDisplayFailure); Assert.Single(editor.ProfileSaves);
        Assert.Equal(1, editor.ProfileSaveRetentionScope.ChargedCustodyFrames); Assert.Equal(1, http.AccountRequests);
    }

    private static FormRecoverySession<ConnectedProfileRawForm>.OwnedInputStamp PeopleStamp(FormRecoverySession<ConnectedProfileRawForm> recovery)
    { Assert.True(recovery.TryGetOwnedInputStamp(out var stamp)); return stamp!; }
    private static PeopleViewModel.ProfileDraftValues PeopleValueCopy(ConnectedProfileRawForm raw) => new(raw.Bio, raw.IsPublic,
        raw.EditingProfileId, raw.ExpectedRevision, raw.IsEditing, raw.AccountId, raw.ActingProfileId, raw.Gateway,
        raw.ContextVersion, raw.EditorVersion);
    private static void ReadPeopleCurrent(PeopleViewModel editor, FormRecoverySession<ConnectedProfileRawForm> recovery,
        Action<FormRecoverySnapshot<ConnectedProfileRawForm>> assertion)
    {
        var reader = new object(); Assert.True(recovery.TryBorrowCurrentSnapshot(editor, reader, out var borrow));
        try { assertion(borrow!.Snapshot); }
        catch (Exception error)
        {
            try { recovery.RecordSnapshotBorrowFailure(borrow!, reader, error); }
            catch (Exception bookkeeping) { throw new AggregateException(error, bookkeeping); }
            throw;
        }
        Assert.True(recovery.TryReturnSnapshotBorrow(borrow!, editor, reader));
    }
    private static PeopleViewModel.ProfileDraftValues PeopleCurrentValues(PeopleViewModel editor,
        FormRecoverySession<ConnectedProfileRawForm> recovery)
    {
        PeopleViewModel.ProfileDraftValues? values = null;
        ReadPeopleCurrent(editor, recovery, snapshot => values = PeopleValueCopy(snapshot.ImmutablePayload.ImmutableRawInput));
        return values!;
    }
    private static void AssertPeopleCapturedValues(PeopleViewModel editor, PeopleViewModel.ProfileSaveWork work)
    {
        var reader = new object(); var recovery = work.Recovery;
        Assert.True(recovery.TryBorrowCapturedSnapshot(work.Action, editor, reader, out var borrow));
        try
        {
            Assert.Equal(work.InputStamp.InputVersion, borrow!.Snapshot.InputVersion);
            Assert.Equal(work.Values, PeopleValueCopy(borrow.Snapshot.ImmutablePayload.ImmutableRawInput));
        }
        catch (Exception error)
        {
            try { recovery.RecordSnapshotBorrowFailure(borrow!, reader, error); }
            catch (Exception bookkeeping) { throw new AggregateException(error, bookkeeping); }
            throw;
        }
        Assert.True(recovery.TryReturnSnapshotBorrow(borrow!, editor, reader));
    }

    private static CloudSessionViewModel ProfileRevisionSession(CloudSessionViewModel session)
    {
        if (session.CurrentProfile is { } profile && (profile.Revision <= 0 || string.IsNullOrEmpty(profile.CountryCode)))
            session.CurrentProfile = profile with { Revision = profile.Revision > 0 ? profile.Revision : 1,
                CountryCode = string.IsNullOrEmpty(profile.CountryCode) ? "IN" : profile.CountryCode };
        return session; // Ordinary actual setter; no runtime fault seam or global Gateway change.
    }

    private static bool ProfilePatch(HttpRequestMessage request) => request.Method == HttpMethod.Patch
        && request.RequestUri!.AbsolutePath.StartsWith("/api/v1/identity/profiles/", StringComparison.Ordinal);
    private static HttpResponseMessage ProfileResponse(ProfileDto profile) => PresentationJson(profile, PlatformJsonContext.Default.ProfileDto);
    private static TaskCompletionSource ProfileSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static Task ProfileWait(Task actual) => actual.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
}
