// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Runtime.ExceptionServices;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Recovery;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Features.Connected;

// Existing real Session/Gateway helper and original managed Tasks. Definitions UNRUN.
public sealed partial class CloudSessionTests
{
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task PendingProfilePostCannotPublishAcrossAccountA_B_SameAObject(bool sameId)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); FillCreation(session);
        var accountA = session.Account!; var epoch = session.ProfileCreationRecovery!;
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var posted = PresentationSignal(); var posts = 0; var preserves = 0;
        var created = new ProfileDto { Id = Guid.NewGuid(), Revision = 1, DisplayName = "Original POST result" };
        session.PreserveDraftsAsync = _ => { preserves++; return Task.CompletedTask; };
        http.Route = (request, _) =>
        { if (!MemoryIsProfilePost(request)) return null; posts++; posted.TrySetResult(); return response.Task; };
        var command = session.CreateProfileCommand.ExecuteAsync(null);
        CloudSessionViewModel.CloudFormSubmission<ProfileCreationRawForm>? work = null; Exception? first = null;
        try
        {
            await posted.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            work = Assert.Single(session.ProfileCreationSubmissions);
            await WaitUntilAssignedAsync(() => work.RequestTask is not null, command);
            var actual = (Task<ProfileDto>)work.RequestTask!;
            session.Account = accountA with { AccountId = sameId ? accountA.AccountId : Guid.NewGuid(), DisplayName = "Intermediate authority" };
            session.Account = accountA; Assert.Same(accountA, session.Account);
            if (sameId) Assert.Same(epoch, session.ProfileCreationRecovery);
            else { Assert.NotSame(epoch, session.ProfileCreationRecovery); AssertCreationDefaults(session); }
            response.TrySetResult(PresentationJson(created, PlatformJsonContext.Default.ProfileDto)); await command;
            var returned = await actual;
            Assert.Same(actual, session.ProfileCreationRequest); Assert.Same(returned, work.ReturnedValue);
            Assert.True(work.ReturnObserved); Assert.Same(returned, work.Action.ActualReturnedValue);
            Assert.IsType<InvalidOperationException>(work.FirstFailure); Assert.Same(work.FirstFailure, work.Action.FirstFailure);
            Assert.Null(work.DomainAcknowledgement); Assert.Null(work.PreservationTask); Assert.Null(work.ProfileSelectionTask);
            Assert.Equal(0, preserves); Assert.Equal(1, posts);
            Assert.DoesNotContain(session.Profiles, row => row.Id == returned.Id); Assert.NotEqual(returned.Id, session.CurrentProfile?.Id);
            if (sameId) Assert.Equal(work.ProfileValues!.Name, session.NewProfileName); else AssertCreationDefaults(session);
        }
        catch (Exception error) { first = error; }
        finally
        {
            response.TrySetResult(PresentationJson(created, PlatformJsonContext.Default.ProfileDto));
            await FinishProfileEpoch(session, command, work, [], first);
        }
    }

    [Fact]
    public async Task NewerRawEditSurvivesPendingOriginalSelectionRestoreAndOnlyRealReadyReturnAcknowledges()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); FillCreation(session);
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var restore = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var posted = PresentationSignal(); var restoring = PresentationSignal(); var posts = 0; var restores = 0; var preserves = 0;
        var epoch = session.ProfileCreationRecovery!;
        var created = CreationHonestReply(session);
        session.PreserveDraftsAsync = _ => { preserves++; return Task.CompletedTask; };
        Func<CancellationToken, Task> actualRestore = _ => { restores++; restoring.TrySetResult(); return restore.Task; };
        session.RestoreDraftsAsync = actualRestore;
        http.Route = (request, _) =>
        { if (!MemoryIsProfilePost(request)) return null; posts++; posted.TrySetResult(); return response.Task; };
        var command = session.CreateProfileCommand.ExecuteAsync(null);
        CloudSessionViewModel.CloudFormSubmission<ProfileCreationRawForm>? work = null; Exception? first = null;
        try
        {
            await posted.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            work = Assert.Single(session.ProfileCreationSubmissions); session.NewProfileName = "Later current raw text";
            response.TrySetResult(PresentationJson(created, PlatformJsonContext.Default.ProfileDto));
            await restoring.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            await WaitUntilAssignedAsync(() => work.ProfileRestoreTask is not null && work.ProfileSelectionTask is not null && work.BodyTask is not null && work.ProducerTask is not null, command);
            Assert.Same(actualRestore, work.ProfileRestoreReceiver); Assert.True(work.ProfileRestoreEntered);
            Assert.Same(restore.Task, work.ProfileRestoreTask); Assert.False(work.ProfileRestoreReturned);
            Assert.False(work.ProfileSelectionTask!.IsCompleted); Assert.False(work.BodyTask!.IsCompleted);
            Assert.False(work.ProducerTask!.IsCompleted); Assert.False(command.IsCompleted); Assert.Null(work.DomainAcknowledgement);
            Assert.Same(command, work.CommandTask); Assert.Same(command, work.Action.ActualFullTask);
            restore.SetResult(); await command; var returned = await (Task<ProfileDto>)work.RequestTask!;
            Assert.Same(returned, work.DomainAcknowledgement); Assert.Same(returned, session.CurrentProfile);
            Assert.Same(returned, session.ProfileChoice); Assert.Contains(session.Profiles, row => ReferenceEquals(row, returned));
            Assert.True(work.ProfileRestoreReturned); Assert.True(work.ProfileSelectionTask.IsCompletedSuccessfully);
            Assert.True(work.BodyTask.IsCompletedSuccessfully); Assert.True(work.ProducerTask.IsCompletedSuccessfully);
            Assert.Equal("Later current raw text", session.NewProfileName); Assert.Same(epoch, session.ProfileCreationRecovery);
            Assert.Equal(1, posts); Assert.Equal(1, preserves); Assert.Equal(1, restores); Assert.True(session.IsContextReady);
        }
        catch (Exception error) { first = error; }
        finally
        {
            response.TrySetResult(PresentationJson(created, PlatformJsonContext.Default.ProfileDto)); restore.TrySetResult();
            await FinishProfileEpoch(session, command, work, [], first);
        }
    }

    [Fact]
    public async Task ActualCreationOwnedSelectionAndResetAdvanceOnlyTheirOwnPublicationAndKeepSuccessfulOutcome()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); FillCreation(session);
        var originalSession = session.ProfileCreationRecovery!;
        var created = CreationHonestReply(session); var posts = 0;
        http.Route = (request, _) =>
        { if (!MemoryIsProfilePost(request)) return null; posts++; return Task.FromResult(PresentationJson(created, PlatformJsonContext.Default.ProfileDto)); };
        var command = session.CreateProfileCommand.ExecuteAsync(null);
        CloudSessionViewModel.CloudFormSubmission<ProfileCreationRawForm>? work = null; Exception? first = null;
        try
        {
            await command; work = Assert.Single(session.ProfileCreationSubmissions); var returned = await (Task<ProfileDto>)work.RequestTask!;
            Assert.Same(returned, work.DomainAcknowledgement); Assert.Same(returned, session.CurrentProfile);
            Assert.Same(returned, session.ProfileChoice); Assert.Null(work.FirstFailure); Assert.Null(work.Action.FirstFailure);
            Assert.True(work.ProfileSelectionTask!.IsCompletedSuccessfully); Assert.True(work.BodyTask!.IsCompletedSuccessfully);
            Assert.True(work.ProducerTask!.IsCompletedSuccessfully); AssertCreationDefaults(session);
            Assert.NotSame(originalSession, session.ProfileCreationRecovery);
            Assert.Throws<InvalidOperationException>(() => originalSession.AcceptOwnedInput(ProfileRawCopy(work.ProfileValues!)));
            Assert.Equal(Aquavelle.UI.Localization.AppText.Get("ui.profile.created"), session.Message);
            Assert.Equal(1, posts); Assert.True(session.IsContextReady);
        }
        catch (Exception error) { first = error; }
        finally { await FinishProfileEpoch(session, command, work, [], first); }
    }

    [Fact]
    public async Task OriginalRestoreFailureStaysFirstWhenAccountA_B_AEndsTheEnteredSelectionPublication()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); FillCreation(session);
        var accountA = session.Account!; var restore = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var restoring = PresentationSignal(); var original = new IOException("Original profile restore failure");
        var created = CreationHonestReply(session); var posts = 0;
        session.RestoreDraftsAsync = _ => { restoring.TrySetResult(); return restore.Task; };
        http.Route = (request, _) =>
        { if (!MemoryIsProfilePost(request)) return null; posts++; return Task.FromResult(PresentationJson(created, PlatformJsonContext.Default.ProfileDto)); };
        var command = session.CreateProfileCommand.ExecuteAsync(null);
        CloudSessionViewModel.CloudFormSubmission<ProfileCreationRawForm>? work = null; Exception? first = null;
        try
        {
            await restoring.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            work = Assert.Single(session.ProfileCreationSubmissions);
            await WaitUntilAssignedAsync(() => work.RequestTask is not null && work.ProfileRestoreTask is not null, command);
            var actual = (Task<ProfileDto>)work.RequestTask!;
            Assert.True(actual.IsCompletedSuccessfully); Assert.Same(restore.Task, work.ProfileRestoreTask);
            session.Account = accountA with { AccountId = Guid.NewGuid() }; session.Account = accountA;
            session.NewProfileName = "Only the later privacy epoch"; restore.SetException(original); await command;
            Assert.Same(original, work.FirstFailure); Assert.Same(original, work.Action.FirstFailure);
            Assert.Same(original, await Assert.ThrowsAsync<IOException>(() => work.ProfileRestoreTask!));
            Assert.True(work.ReturnObserved); Assert.Same(await actual, work.ReturnedValue);
            Assert.Null(work.DomainAcknowledgement); Assert.Equal("Only the later privacy epoch", session.NewProfileName);
            Assert.False(session.IsContextReady); Assert.Equal(1, posts); Assert.False(work.ProfileRestoreReturned);
        }
        catch (Exception error) { first = error; }
        finally { restore.TrySetException(original); await FinishProfileEpoch(session, command, work, [original], first); }
    }

    private static async Task FinishProfileEpoch(CloudSessionViewModel session, Task command,
        CloudSessionViewModel.CloudFormSubmission<ProfileCreationRawForm>? work, IReadOnlyCollection<Exception> expected, Exception? first)
    {
        var failures = new PresentationCleanup(first); var joined = new HashSet<Task>(ReferenceEqualityComparer.Instance);
        bool Expected(Exception error) => ReferenceEquals(error, first) || expected.Any(known => ReferenceEquals(known, error))
            || error is AggregateException aggregate && aggregate.InnerExceptions.All(Expected);
        async Task Join(Task? actual)
        {
            if (actual is null || !joined.Add(actual)) return;
            try { await actual; }
            catch (Exception error) { if (!Expected(error)) failures.Attempt(() => ExceptionDispatchInfo.Capture(error).Throw()); }
        }
        await Join(command); await Join(work?.CommandTask); await Join(work?.ProducerTask); await Join(work?.BodyTask);
        await Join(work?.RequestTask); await Join(work?.PreservationTask); await Join(work?.ProfileSelectionTask); await Join(work?.ProfileRestoreTask);
        await Join(session.BeginStop(failures)); failures.ThrowIfFailed();
    }
}
