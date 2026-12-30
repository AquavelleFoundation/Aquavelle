// SPDX-License-Identifier: MPL-2.0
using System.Net;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Community;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Discovery;
using Aquavelle.UI.Features.Profile;
using Aquavelle.UI.Features.Projects;
using Avalonia.Headless.XUnit;
using Innvt.Framework.Abstractions.Recovery;
using Innvt.Framework.Core.Recovery;

namespace Aquavelle.UI.Tests.Features.Connected;

public sealed partial class CloudSessionTests
{
    private static void VerifyOrderedFailureBorrowAck<TInput>(
        FormRecoverySession<TInput> recovery,
        FormRecoverySession<TInput>.OriginalAction action,
        object owner,
        object borrower,
        Func<bool> getReturned,
        Func<bool> getKnownFailedReturned,
        Func<FormRecoverySession<TInput>.SnapshotBorrow?> getBorrow,
        Func<Exception?> getFailure,
        Action<FormRecoverySession<TInput>.SnapshotBorrow, Exception> bindFailedReaderState,
        Func<Exception, FormRecoveryFailure[], bool> tryAcknowledge)
        where TInput : class
    {
        Assert.True(getReturned());
        Assert.Null(getBorrow());
        Assert.False(getKnownFailedReturned());

        Assert.True(recovery.TryBorrowCapturedSnapshot(action, owner, borrower, out var borrow));
        Assert.NotNull(borrow);

        var failure = new IOException("Simulated captured-snapshot reader failure");
        recovery.RecordSnapshotBorrowFailure(borrow!, borrower, failure);
        bindFailedReaderState(borrow!, failure);

        // Clean 3-argument return must refuse a failed borrow.
        Assert.False(recovery.TryReturnSnapshotBorrow(borrow!, owner, borrower));
        // Wrong error, empty ordered failures, or mismatched receiver must refuse and keep borrow held.
        Assert.False(tryAcknowledge(new InvalidOperationException("Mismatched failure"), [new FormRecoveryFailure(borrower, failure)]));
        Assert.False(tryAcknowledge(failure, []));
        Assert.False(tryAcknowledge(failure, [new FormRecoveryFailure(new object(), failure)]));
        Assert.Same(borrow, getBorrow());
        Assert.Same(failure, getFailure());
        Assert.False(getKnownFailedReturned());
        Assert.False(getReturned());

        // Exact ordered failure ACK returns custody cleanly without forging a clean read or retiring the frame.
        Assert.True(tryAcknowledge(failure, [new FormRecoveryFailure(borrower, failure)]));
        Assert.True(getKnownFailedReturned());
        Assert.Null(getBorrow());
        Assert.False(getReturned());
        Assert.False(action.IsExplicitlyRetired);

        // Replay must refuse once already acknowledged.
        Assert.False(tryAcknowledge(failure, [new FormRecoveryFailure(borrower, failure)]));
    }

    [Fact]
    public async Task R1076_ConnectionOrderedFailureAck_ClosedRelinquish_And_ImplicitSwitchInitialize()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = MemoryConnection(auth, clock, http);
        var failed = new IOException("Original draft preservation failed");
        session.PreserveDraftsAsync = _ => Task.FromException(failed);
        await session.ConfigureCommand.ExecuteAsync(null);
        var work = Assert.Single(session.ConnectionSubmissions);

        VerifyOrderedFailureBorrowAck(
            work.Session,
            work.Action,
            session,
            work,
            () => work.ConnectionInputReadReturned,
            () => work.ConnectionInputReadKnownFailedReturned,
            () => work.ConnectionInputReadBorrow,
            () => work.ConnectionInputReadFailure,
            (borrow, error) =>
            {
                work.ConnectionInputReadReturned = false;
                work.ConnectionInputReadBorrow = borrow;
                work.ConnectionInputReadFailure = error;
            },
            (first, ordered) => session.TryAcknowledgeConnectionInputReadFailure(work, first, ordered));

        // Terminal Dispose closes _connectionRecovery and cleanly relinquishes its closed snapshot without bookkeeping error.
        session.Dispose();
        Assert.Null(session.ConnectionCaptureBookkeepingFailure);
        Assert.False(session.ConnectionRecovery!.TryGetOwnedInputStamp(out _));
        Assert.False(session.TryRelinquishClosedConnectionInput(out _));

        // Implicit-switch InitializeAsync over an active connection preserves Mode & Preparation custody.
        var modeSetup = await ModeSessionAsync(clock, signedIn: true);
        try
        {
            await modeSetup.Session.InitializeAsync(TestContext.Current.CancellationToken);
            var mode = modeSetup.Session.LastConnectionMode!;
            var prep = modeSetup.Session.LastConnectionPreparation!;
            Assert.NotNull(mode);
            Assert.NotNull(prep);
            Assert.True(prep.RestoreEntered);
            Assert.True(prep.RestoreReturned);
            Assert.True(mode.WorkJoined);
            Assert.True(mode.Complete);
        }
        finally
        {
            modeSetup.Session.Dispose();
        }
        Assert.Null(modeSetup.Session.ConnectionCaptureBookkeepingFailure);
        Assert.False(modeSetup.Session.ConnectionRecovery!.TryGetOwnedInputStamp(out _));
    }

    [Fact]
    public async Task R1077_ProfileCreationOrderedFailureAck_HoldsMismatchAndClearsOnExactAck()
    {
        var clock = new Clock(); var http = new Gateway();
        using var session = await CreateAsync(new Authorization(clock), clock, http);
        http.Route = (request, _) => MemoryIsProfilePost(request)
            ? Task.FromException<HttpResponseMessage>(new HttpRequestException("Profile POST offline"))
            : null;
        FillCreation(session);
        session.NewProfileName = "Ordered Failure Profile";
        await session.CreateProfileCommand.ExecuteAsync(null);
        var work = Assert.Single(session.ProfileCreationSubmissions);

        VerifyOrderedFailureBorrowAck(
            work.Session,
            work.Action,
            session,
            work,
            () => work.ProfileInputReadReturned,
            () => work.ProfileInputReadKnownFailedReturned,
            () => work.ProfileInputReadBorrow,
            () => work.ProfileInputReadFailure,
            (borrow, error) =>
            {
                work.ProfileInputReadReturned = false;
                work.ProfileInputReadBorrow = borrow;
                work.ProfileInputReadFailure = error;
            },
            (first, ordered) => session.TryAcknowledgeProfileCreationInputReadFailure(work, first, ordered));

        // Pre-dispose input remains open; terminal Dispose closes and cleanly relinquishes its closed snapshot.
        Assert.False(session.TryRelinquishClosedProfileCreationInput(out _));
        session.Dispose();
        Assert.Null(session.ProfileCaptureBookkeepingFailure);
        Assert.False(session.ProfileCreationRecovery!.TryGetOwnedInputStamp(out _));
        Assert.False(session.TryRelinquishClosedProfileCreationInput(out _));
        Assert.False(work.Action.IsExplicitlyRetired);
    }

    [AvaloniaFact]
    public async Task R1078_ConnectedPeopleOrderedFailureAck_HoldsMismatchAndClearsOnExactAck()
    {
        var clock = new Clock(); var http = new Gateway();
        using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var editor = new PeopleViewModel(ProfileRevisionSession(session), new NoFiles());
        editor.EditCurrentProfileCommand.Execute(null);
        editor.Bio = "Ordered Failure People Bio";
        http.Route = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        await editor.SaveProfileCommand.ExecuteAsync(null);
        var work = Assert.Single(editor.ProfileSaves);

        VerifyOrderedFailureBorrowAck(
            work.Recovery,
            work.Action,
            editor,
            work,
            () => work.InputReadReturned,
            () => work.InputReadKnownFailedReturned,
            () => work.InputReadBorrow,
            () => work.InputReadFailure,
            (borrow, error) =>
            {
                work.InputReadReturned = false;
                work.InputReadBorrow = borrow;
                work.InputReadFailure = error;
            },
            (first, ordered) => editor.TryAcknowledgeProfileInputReadFailure(work, first, ordered));

        // Pre-dispose input remains open; terminal Dispose closes and cleanly relinquishes its closed snapshot.
        Assert.False(editor.TryRelinquishClosedProfileInput(out _));
        editor.Dispose();
        Assert.Null(editor.ProfileClosedSnapshotFailure);
        Assert.False(editor.ProfileRecovery!.TryGetOwnedInputStamp(out _));
        Assert.False(editor.TryRelinquishClosedProfileInput(out _));
        Assert.False(work.Action.IsExplicitlyRetired);
    }

    [Fact]
    public async Task R1080_ConnectedProjectsOrderedFailureAck_HoldsMismatchAndClearsOnExactAck()
    {
        var clock = new Clock(); var http = new Gateway();
        using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var editor = ProjectEditor(session);
        editor.NewProject();
        editor.Name = "Ordered Failure Project";
        http.Route = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        await editor.SaveCommand.ExecuteAsync(null);
        var work = Assert.Single(editor.Submissions);

        VerifyOrderedFailureBorrowAck(
            work.Recovery,
            work.Action,
            editor,
            work,
            () => work.InputReadReturned,
            () => work.InputReadKnownFailedReturned,
            () => work.InputReadBorrow,
            () => work.InputReadFailure,
            (borrow, error) =>
            {
                work.InputReadReturned = false;
                work.InputReadBorrow = borrow;
                work.InputReadFailure = error;
            },
            (first, ordered) => editor.TryAcknowledgeProjectInputReadFailure(work, first, ordered));

        // Pre-dispose input remains open; terminal Dispose closes and cleanly relinquishes its closed snapshot.
        Assert.False(editor.TryRelinquishClosedProjectInput(out _));
        editor.Dispose();
        Assert.Null(editor.ClosedSnapshotFailure);
        Assert.False(editor.Recovery!.TryGetOwnedInputStamp(out _));
        Assert.False(editor.TryRelinquishClosedProjectInput(out _));
        Assert.False(work.Action.IsExplicitlyRetired);
    }

    [AvaloniaFact]
    public async Task R1081_CommunityOrderedFailureAck_HoldsMismatchAndClearsOnExactAck()
    {
        var clock = new Clock(); var http = new Gateway();
        using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session);
        using var grove = GroveEditor(session, review);
        grove.GroupName = "Ordered Failure Group";
        grove.GroupDescription = "Original group";
        grove.Visibility = "private";
        http.Route = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        await grove.CreateGroupCommand.ExecuteAsync(null);
        var work = Assert.Single(grove.CommunitySubmissions);

        VerifyOrderedFailureBorrowAck(
            work.Recovery,
            work.Action,
            grove,
            work,
            () => work.InputReadReturned,
            () => work.InputReadKnownFailedReturned,
            () => work.InputReadBorrow,
            () => work.InputReadFailure,
            (borrow, error) =>
            {
                work.InputReadReturned = false;
                work.InputReadBorrow = borrow;
                work.InputReadFailure = error;
            },
            (first, ordered) => grove.TryAcknowledgeCommunityInputReadFailure(work, first, ordered));

        // Pre-dispose input remains open; terminal Dispose closes and cleanly relinquishes its closed snapshot.
        Assert.False(grove.TryRelinquishClosedCommunityInput(out _));
        grove.Dispose();
        Assert.Null(grove.CommunityClosedSnapshotFailure);
        Assert.False(grove.CommunityRecovery!.TryGetOwnedInputStamp(out _));
        Assert.False(grove.TryRelinquishClosedCommunityInput(out _));
        Assert.False(work.Action.IsExplicitlyRetired);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task R1082_R1083_DiscoveryMarketAndHavenOrderedFailureAck_HoldMismatchAndClearOnExactAck(bool marketKind)
    {
        var clock = new Clock(); var http = new Gateway();
        using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session);
        using var editor = marketKind ? MarketEditor(session, review) : HavenEditor(session, review);
        if (marketKind) R1130FillMarket(editor);
        else { editor.NewDraft(); FillHaven(editor); }
        http.Route = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        await editor.SaveDraftCommand.ExecuteAsync(null);

        if (marketKind)
        {
            var work = Assert.Single(editor.MarketSubmissions);
            var prefix = work.CapturePrefix;
            VerifyOrderedFailureBorrowAck(
                prefix.Recovery,
                prefix.Action!,
                editor,
                work,
                () => prefix.InputReadReturned,
                () => prefix.InputReadKnownFailedReturned,
                () => prefix.InputReadBorrow,
                () => prefix.InputReadFailure,
                (borrow, error) =>
                {
                    prefix.InputReadReturned = false;
                    prefix.InputReadBorrow = borrow;
                    prefix.InputReadFailure = error;
                },
                (first, ordered) => editor.TryAcknowledgeMarketInputReadFailure(prefix, first, ordered));

            Assert.False(editor.TryRelinquishClosedMarketInput(out _));
            editor.Dispose();
            Assert.Null(editor.MarketClosedSnapshotFailure);
            Assert.False(editor.MarketRecovery!.TryGetOwnedInputStamp(out _));
            Assert.False(editor.TryRelinquishClosedMarketInput(out _));
            Assert.False(editor.TryRelinquishClosedHavenInput(out _));
            Assert.False(prefix.Action!.IsExplicitlyRetired);
        }
        else
        {
            var work = Assert.Single(editor.HavenSubmissions);
            var prefix = work.CapturePrefix;
            VerifyOrderedFailureBorrowAck(
                prefix.Recovery,
                work.Action,
                editor,
                work,
                () => prefix.InputReadReturned,
                () => prefix.InputReadKnownFailedReturned,
                () => prefix.InputReadBorrow,
                () => prefix.InputReadFailure,
                (borrow, error) =>
                {
                    prefix.InputReadReturned = false;
                    prefix.InputReadBorrow = borrow;
                    prefix.InputReadFailure = error;
                },
                (first, ordered) => editor.TryAcknowledgeHavenInputReadFailure(prefix, first, ordered));

            Assert.False(editor.TryRelinquishClosedHavenInput(out _));
            editor.Dispose();
            Assert.Null(editor.HavenClosedSnapshotFailure);
            Assert.False(editor.HavenRecovery!.TryGetOwnedInputStamp(out _));
            Assert.False(editor.TryRelinquishClosedHavenInput(out _));
            Assert.False(editor.TryRelinquishClosedMarketInput(out _));
            Assert.False(work.Action.IsExplicitlyRetired);
        }
    }
}
