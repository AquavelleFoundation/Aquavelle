// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Net.Http.Json;
using System.Runtime.ExceptionServices;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Recovery;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Features.Connected;

// Maintained source definitions, UNRUN. Uses the existing actual Session/Gateway
// fixture and real command entry. Current/unknown/borrowed outcomes keep their charge;
// a later deliberate creation may retire only a genuinely acknowledged unborrowed success.
public sealed partial class CloudSessionTests
{
    [Theory]
    [InlineData("discard")]
    [InlineData("account-aba")]
    [InlineData("successful-reset")]
    public async Task ProfileScopeSixteenAcrossFreshPrivacyEpochsRefusesSeventeenthWithoutPostOrDraftLoss(string reset)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http);
        var scope = session.ProfileCreationRetentionScope; var accountA = session.Account!; var posts = 0;
        var original = new HttpRequestException("Original profile POST outcome is unknown");
        http.Route = (request, _) =>
        {
            if (!MemoryIsProfilePost(request)) return null;
            posts++;
            return reset == "successful-reset"
                ? HonestCreationReply(request)
                : Task.FromException<HttpResponseMessage>(original);
        };
        async Task<HttpResponseMessage> HonestCreationReply(HttpRequestMessage request)
        {
            var input = (await request.Content!.ReadFromJsonAsync(PlatformJsonContext.Default.ProfileInput))!;
            return PresentationJson(CreationHonestReply(input), PlatformJsonContext.Default.ProfileDto);
        }
        Exception? first = null;
        try
        {
            for (var index = 0; index < 16; index++)
            {
                FillCreation(session); session.NewProfileName = "Original attempt " + index;
                var epoch = session.ProfileCreationRecovery!;
                var command = session.CreateProfileCommand.ExecuteAsync(null); await command;
                var work = session.ProfileCreationSubmissions[index];
                Assert.Same(epoch, work.Session); Assert.Equal("Original attempt " + index, work.ProfileValues!.Name);
                Assert.Same(command, work.CommandTask); Assert.Same(command, work.ProducerTask);
                Assert.Same(command, work.Action.ActualFullTask);
                AssertProfileCapturedValues(session, work);
                Assert.Same(scope, session.ProfileCreationRetentionScope); Assert.Equal(index + 1, scope.ChargedCustodyFrames);
                Assert.False(work.Action.IsExplicitlyRetired); Assert.Null(work.RetirementReceipt);
                Assert.NotNull(work.RequiredReturns); Assert.Null(work.RetirementPreparation);
                Assert.True(work.ProfileInputReadReturned); Assert.Null(work.ProfileInputReadBorrow); Assert.Null(work.ProfileInputReadFailure);
                if (reset == "successful-reset")
                {
                    var post = (Task<ProfileDto>)work.RequestTask!; var returned = await post;
                    Assert.Same(post, session.ProfileCreationRequest); Assert.Same(returned, work.ReturnedValue);
                    Assert.Same(returned, work.Action.ActualReturnedValue); Assert.Same(returned, work.DomainAcknowledgement);
                    Assert.True(work.BodyTask!.IsCompletedSuccessfully); Assert.Null(work.FirstFailure); AssertCreationDefaults(session);
                }
                else
                {
                    Assert.Same(original, work.FirstFailure); Assert.Same(original, work.Action.FirstFailure);
                    Assert.Same(original, await Assert.ThrowsAsync<HttpRequestException>(() => work.RequestTask!));
                    Assert.Same(original, await Assert.ThrowsAsync<HttpRequestException>(() => work.BodyTask!));
                    Assert.False(work.ReturnObserved); Assert.Null(work.DomainAcknowledgement);
                    if (reset == "discard") session.DiscardProfileCreationCommand.Execute(null);
                    else { session.Account = accountA with { AccountId = Guid.NewGuid() }; session.Account = accountA; }
                    AssertCreationDefaults(session);
                }
                Assert.NotSame(epoch, session.ProfileCreationRecovery);
                Assert.False(epoch.TryGetOwnedInputStamp(out var closedOld)); Assert.Null(closedOld);
                Assert.Throws<InvalidOperationException>(() => epoch.Current);
                AssertProfileCapturedValues(session, work);
                Assert.Throws<InvalidOperationException>(() => epoch.AcceptOwnedInput(ProfileRawCopy(work.ProfileValues!)));
                Assert.Equal(index + 1, scope.ChargedCustodyFrames); // Settled/cleared/still-borrowed success does not refund unresolved custody.
            }
            var held = session.ProfileCreationSubmissions.ToArray(); var lastPost = session.ProfileCreationRequest;
            FillCreation(session); session.NewProfileName = "Seventeenth explicit draft";
            var draft = CreationFields(session); var input = session.ProfileCreationRecovery!;
            await session.CreateProfileCommand.ExecuteAsync(null);
            Assert.Equal(16, posts); Assert.Equal(16, session.ProfileCreationSubmissions.Count);
            Assert.Equal(16, scope.ChargedCustodyFrames); Assert.Same(lastPost, session.ProfileCreationRequest);
            Assert.Same(input, session.ProfileCreationRecovery); Assert.Equal(draft, CreationFields(session));
            Assert.True(session.HasProfileCreationDraft); Assert.Null(session.ProfileCaptureFailure);
            Assert.Equal(AppText.Get("ui.form.custody.full"), session.Message);
            Assert.All(held, work => { Assert.Contains(session.ProfileCreationSubmissions, row => ReferenceEquals(row, work)); Assert.False(work.Action.IsExplicitlyRetired); });
        }
        catch (Exception error) { first = error; }
        finally { await FinishProfileCapacityAsync(session, reset == "successful-reset" ? [] : [original], first); }
    }

    [Fact]
    public async Task OriginalPrePostBusyObserverFailureKeepsItsFullTaskAndRawThroughDiscardWithoutRefund()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); FillCreation(session);
        var epoch = session.ProfileCreationRecovery!; var scope = session.ProfileCreationRetentionScope;
        var original = new InvalidOperationException("Actual Busy listener failed before the POST body"); var posts = 0;
        http.Route = (request, _) => { if (MemoryIsProfilePost(request)) posts++; return null; };
        PropertyChangedEventHandler observer = (_, change) =>
        { if (change.PropertyName == nameof(CloudSessionViewModel.IsBusy) && session.IsBusy) throw original; };
        Exception? first = null;
        try
        {
            session.PropertyChanged += observer;
            var command = session.CreateProfileCommand.ExecuteAsync(null);
            Assert.Same(original, await Assert.ThrowsAsync<InvalidOperationException>(() => command));
            session.PropertyChanged -= observer;
            var work = Assert.Single(session.ProfileCreationSubmissions);
            Assert.Same(epoch, work.Session); Assert.Same(command, work.CommandTask);
            Assert.Same(command, work.ProducerTask); Assert.Same(command, work.Action.ActualFullTask);
            Assert.Same(original, work.FirstFailure); Assert.Same(original, work.Action.FirstFailure);
            Assert.True(work.ProfileInputReadReturned); Assert.Null(work.ProfileInputReadBorrow); Assert.Null(work.ProfileInputReadFailure);
            Assert.Null(work.BodyTask); Assert.Null(work.RequestTask); Assert.Null(work.DomainAcknowledgement);
            Assert.False(work.ReturnObserved); Assert.Equal(0, posts); Assert.Equal(1, scope.ChargedCustodyFrames);
            session.DiscardProfileCreationCommand.Execute(null); session.NewProfileName = "Only a later explicit draft";
            Assert.NotSame(epoch, session.ProfileCreationRecovery); Assert.Equal("Original name", work.ProfileValues!.Name);
            AssertProfileCapturedValues(session, work);
            Assert.Equal("Only a later explicit draft", session.NewProfileName); Assert.Equal(1, scope.ChargedCustodyFrames);
            Assert.False(work.Action.IsExplicitlyRetired); Assert.Null(work.RetirementReceipt);
        }
        catch (Exception error) { first = error; }
        finally { session.PropertyChanged -= observer; await FinishProfileCapacityAsync(session, [original], first); }
    }

    [Fact]
    public async Task IgnoringOriginalPostStaysBusyThroughCancellationAndAccountResetAndItsActualFailureDoesNotRefund()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); FillCreation(session);
        var accountA = session.Account!; var epoch = session.ProfileCreationRecovery!;
        var scope = session.ProfileCreationRetentionScope; var started = PresentationSignal(); var posts = 0;
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken received = default;
        http.Route = (request, ct) =>
        { if (!MemoryIsProfilePost(request)) return null; received = ct; posts++; started.TrySetResult(); return response.Task; };
        var command = session.CreateProfileCommand.ExecuteAsync(null); Exception? first = null;
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var work = Assert.Single(session.ProfileCreationSubmissions);
            await WaitUntilAssignedAsync(() => work.RequestTask is not null && work.ProducerTask is not null && work.BodyTask is not null, command);
            var post = work.RequestTask!;
            Assert.Same(command, work.CommandTask); Assert.Same(command, work.ProducerTask);
            Assert.Same(command, work.Action.ActualFullTask); Assert.False(post.IsCompleted); Assert.False(work.BodyTask!.IsCompleted);
            session.CancelPendingCommand.Execute(null); session.Account = accountA with { AccountId = Guid.NewGuid() }; session.Account = accountA;
            session.NewProfileName = "Later privacy epoch draft"; await session.CreateProfileCommand.ExecuteAsync(null);
            Assert.True(received.IsCancellationRequested); Assert.True(session.IsBusy); Assert.False(command.IsCompleted);
            Assert.False(post.IsCompleted); Assert.Single(session.ProfileCreationSubmissions); Assert.Equal(1, posts);
            Assert.NotSame(epoch, session.ProfileCreationRecovery); Assert.Equal(1, scope.ChargedCustodyFrames);
            response.TrySetResult(PresentationJson(new ProfileDto { Id = Guid.NewGuid() }, PlatformJsonContext.Default.ProfileDto)); await command;
            var actualFailure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => post);
            Assert.Same(actualFailure, work.FirstFailure); Assert.Same(actualFailure, work.Action.FirstFailure);
            Assert.Same(actualFailure, session.ProfileCreationFailure);
            Assert.Same(actualFailure, await Assert.ThrowsAnyAsync<OperationCanceledException>(() => work.BodyTask!));
            Assert.False(session.IsBusy); Assert.False(work.ReturnObserved); Assert.Null(work.DomainAcknowledgement);
            Assert.Equal("Original name", work.ProfileValues!.Name); Assert.Equal("Later privacy epoch draft", session.NewProfileName);
            Assert.Same(post, session.ProfileCreationRequest); Assert.Equal(1, scope.ChargedCustodyFrames);
            Assert.False(work.Action.IsExplicitlyRetired); Assert.Null(work.RetirementReceipt); Assert.Equal(1, posts);
        }
        catch (Exception error) { first = error; }
        finally
        {
            response.TrySetResult(PresentationJson(new ProfileDto { Id = Guid.NewGuid() }, PlatformJsonContext.Default.ProfileDto));
            try { await command; } catch (Exception error) { first ??= error; }
            var expected = session.ProfileCreationSubmissions.Select(work => work.FirstFailure).OfType<OperationCanceledException>().Cast<Exception>().ToArray();
            await FinishProfileCapacityAsync(session, expected, first);
        }
    }

    [Theory]
    [InlineData("none")]
    [InlineData("raw")]
    [InlineData("raw-aba")]
    [InlineData("feedback")]
    [InlineData("feedback-aba")]
    [InlineData("account-aba")]
    [InlineData("profile-aba")]
    [InlineData("discard")]
    public async Task FullProfileCapacityFeedbackCannotOverwriteNewerMessageRawOrAuthorityDuringOriginalNotice(string change)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http);
        var original = new HttpRequestException("Unknown original POST outcome held at capacity"); var posts = 0;
        http.Route = (request, _) =>
        { if (!MemoryIsProfilePost(request)) return null; posts++; return Task.FromException<HttpResponseMessage>(original); };
        PropertyChangingEventHandler? observer = null; Exception? first = null;
        try
        {
            for (var index = 0; index < 16; index++)
            { session.NewProfileName = "Charged original " + index; await session.CreateProfileCommand.ExecuteAsync(null); }
            session.DiscardProfileCreationCommand.Execute(null); FillCreation(session);
            var draft = CreationFields(session); var account = session.Account!; var profile = session.CurrentProfile!;
            var otherProfile = session.Profiles.First(row => row.Id != profile.Id);
            var message = "Feedback before capacity notice"; session.Message = message; var fired = false;
            var lastPost = session.ProfileCreationRequest; var held = session.ProfileCreationSubmissions.ToArray();
            observer = (_, args) =>
            {
                if (args.PropertyName != nameof(CloudSessionViewModel.Message) || fired) return;
                fired = true;
                switch (change)
                {
                    case "raw": session.NewProfileName = "Callback draft"; break;
                    case "raw-aba": session.NewProfileName = "Callback draft"; session.NewProfileName = draft.Name; break;
                    case "feedback": session.Message = "Newer callback feedback"; break;
                    case "feedback-aba": session.Message = "Newer callback feedback"; session.Message = message; break;
                    case "account-aba": session.Account = account with { AccountId = Guid.NewGuid() }; session.Account = account; break;
                    case "profile-aba": session.CurrentProfile = otherProfile; session.CurrentProfile = profile; break;
                    case "discard": session.DiscardProfileCreationCommand.Execute(null); break;
                }
            };
            session.PropertyChanging += observer; await session.CreateProfileCommand.ExecuteAsync(null);
            session.PropertyChanging -= observer; observer = null;
            Assert.True(fired); Assert.Equal(16, posts); Assert.Equal(16, session.ProfileCreationSubmissions.Count);
            Assert.Equal(16, session.ProfileCreationRetentionScope.ChargedCustodyFrames); Assert.Same(lastPost, session.ProfileCreationRequest);
            Assert.All(held, work => { Assert.Same(original, work.FirstFailure); Assert.False(work.Action.IsExplicitlyRetired); Assert.Null(work.RetirementReceipt); });
            if (change is "account-aba" or "discard") AssertCreationDefaults(session);
            else Assert.Equal(change == "raw" ? (draft.Kind, "Callback draft", draft.Bio, draft.Country, draft.Locale, draft.Public) : draft, CreationFields(session));
            Assert.Equal(change switch { "none" => AppText.Get("ui.form.custody.full"), "feedback" => "Newer callback feedback",
                "discard" => AppText.Get("ui.profile.creation.discarded"), _ => message }, session.Message);
            Assert.Same(account, session.Account); Assert.Same(profile, session.CurrentProfile);
        }
        catch (Exception error) { first = error; }
        finally { if (observer is not null) session.PropertyChanging -= observer; await FinishProfileCapacityAsync(session, [original], first); }
    }

    [Fact]
    public async Task OwnedProfileCleanEpochTurnsKeepLatestFamilyHistoryWithoutExposingPriorEpochRaw()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        var originals = new List<CloudSessionViewModel.CloudFormSubmission<ProfileCreationRawForm>>(); var posts = 0;
        http.Route = (request, _) => MemoryIsProfilePost(request) ? Reply(request) : null;
        async Task<HttpResponseMessage> Reply(HttpRequestMessage request)
        {
            posts++; var input = (await request.Content!.ReadFromJsonAsync(PlatformJsonContext.Default.ProfileInput))!;
            return PresentationJson(CreationHonestReply(input), PlatformJsonContext.Default.ProfileDto);
        }
        Exception? first = null;
        try
        {
            for (var index = 0; index < 40; index++)
            {
                FillCreation(session); session.NewProfileName = "Epoch original " + index;
                var admittedEpoch = session.ProfileCreationRecovery!;
                await session.CreateProfileCommand.ExecuteAsync(null); var work = session.ProfileCreationSubmissions.Last(); originals.Add(work);
                Assert.Same(admittedEpoch, work.Session); Assert.NotSame(admittedEpoch, session.ProfileCreationRecovery);
                Assert.Equal("Epoch original " + index, work.ProfileValues!.Name);
                Assert.True(work.ProfileInputReadReturned); Assert.Null(work.ProfileInputReadBorrow); Assert.Null(work.ProfileInputReadFailure);
                Assert.Same(work.ReturnedValue, work.DomainAcknowledgement); Assert.True(work.ProducerTask!.IsCompletedSuccessfully);
                Assert.True(work.RequestTask!.IsCompletedSuccessfully); Assert.True(work.ProfileSelectionTask!.IsCompletedSuccessfully);
                Assert.False(admittedEpoch.TryGetOwnedInputStamp(out _)); Assert.False(work.Action.IsExplicitlyRetired);
                ReadProfileCurrent(session, session.ProfileCreationRecovery!, snapshot =>
                {
                    Assert.Empty(snapshot.ImmutablePayload.Submissions); Assert.Equal("", snapshot.ImmutablePayload.ImmutableRawInput.Name);
                });
                Assert.Equal(index < 2 ? 0 : 1, session.ProfileCreationRetentionScope.AcknowledgedHistoryCount);
                Assert.Equal(Math.Min(index + 1, 2), session.ProfileCreationRetentionScope.ChargedCustodyFrames);
                if (index > 1) Assert.True(originals[index - 2].Action.IsExplicitlyRetired);
                // This is the real original GET/roster replacement which ends old actual DTO aliases.
                await session.RefreshAccountCommand.ExecuteAsync(null); Assert.False(session.HasProfilePresentationBorrow);
            }
            Assert.Equal(40, posts); Assert.Equal(2, session.ProfileCreationSubmissions.Count);
        }
        catch (Exception error) { first = error; }
        finally { await FinishProfileCapacityAsync(session, [], first); }
    }

    [Fact]
    public async Task OwnedProfileCapacityNoticeRejectsBookkeepingOnlyWholeStampReplacement()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        var original = new HttpRequestException("Original held POST"); var posts = 0; var fired = false;
        http.Route = (request, _) => { if (!MemoryIsProfilePost(request)) return null; posts++; return Task.FromException<HttpResponseMessage>(original); };
        PropertyChangingEventHandler? observer = null; Exception? first = null;
        try
        {
            for (var index = 0; index < 16; index++)
            { session.NewProfileName = "Same epoch held " + index; await session.CreateProfileCommand.ExecuteAsync(null); }
            var held = session.ProfileCreationSubmissions[0]; var recovery = session.ProfileCreationRecovery!;
            session.Message = "Keep newer profile notice";
            observer = (_, args) =>
            {
                if (args.PropertyName != nameof(CloudSessionViewModel.Message) || fired) return;
                fired = true; var before = ProfileStamp(recovery);
                held.RecordFailure(new IOException("Actual original notice bookkeeping"), session);
                var after = ProfileStamp(recovery); Assert.Equal(before.InputVersion, after.InputVersion); Assert.NotSame(before, after);
            };
            session.PropertyChanging += observer; await session.CreateProfileCommand.ExecuteAsync(null);
            Assert.True(fired); Assert.Equal("Keep newer profile notice", session.Message); Assert.Same(original, held.FirstFailure);
            Assert.Equal(16, posts); Assert.Equal(16, session.ProfileCreationSubmissions.Count);
            Assert.Equal(16, session.ProfileCreationRetentionScope.ChargedCustodyFrames);
            Assert.Equal(0, session.ProfileCreationRetentionScope.AcknowledgedHistoryCount); Assert.False(held.Action.IsExplicitlyRetired);
        }
        catch (Exception error) { first = error; }
        finally { if (observer is not null) session.PropertyChanging -= observer; await FinishProfileCapacityAsync(session, [original], first); }
    }

    // Same existing cleanup ownership as FinishProfileEpoch, extended to all actual
    // submitted originals in these finite quota cases. No production or quota model.
    private static async Task FinishProfileCapacityAsync(CloudSessionViewModel session, IReadOnlyCollection<Exception> expected, Exception? first)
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
        foreach (var work in session.ProfileCreationSubmissions)
        {
            await Join(work.CommandTask); await Join(work.ProducerTask); await Join(work.BodyTask); await Join(work.RequestTask);
            await Join(work.PreservationTask); await Join(work.ProfileSelectionTask); await Join(work.ProfileRestoreTask);
        }
        await Join(session.BeginStop(failures)); failures.ThrowIfFailed();
    }

    // R1155 dated closed-input counterpart; owned mode now uses the same-host issued-stamp API.
    // Source definitions UNRUN; relinquishing the closed editable root is not erasure/refund.
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task R1155ClosedProfileEditableRootStaysAbsentWhileItsOriginalLatePostFactsRemainOwned(bool failed)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); FillCreation(session);
        var account = session.Account!; var old = session.ProfileCreationRecovery!; var snapshot = ProfileCurrentValues(session, old);
        var scope = session.ProfileCreationRetentionScope; var created = CreationHonestReply(session);
        var originalFailure = new HttpRequestException("Original delayed profile POST failure");
        using var rawReply = failed ? null : PresentationJson(created, PlatformJsonContext.Default.ProfileDto);
        var entered = PresentationSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously); var posts = 0;
        http.Route = (request, _) => { if (!MemoryIsProfilePost(request)) return null; posts++; entered.TrySetResult(); return response.Task; };
        var command = session.CreateProfileCommand.ExecuteAsync(null); var failures = new PresentationCleanup();
        CloudSessionViewModel.CloudFormSubmission<ProfileCreationRawForm>? work = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            work = Assert.Single(session.ProfileCreationSubmissions);
            await WaitUntilAssignedAsync(() => work.RequestTask is not null && work.Action.ActualFullTask is not null, command);
            var post = work.RequestTask!; var action = work.Action;
            Assert.Same(old, work.Session); Assert.Same(command, action.ActualFullTask); Assert.False(post.IsCompleted);
            session.Account = account with { AccountId = Guid.NewGuid() }; session.Account = account;
            session.NewProfileName = "Only the later privacy draft";
            Assert.NotSame(old, session.ProfileCreationRecovery); Assert.False(old.TryGetOwnedInputStamp(out var gone)); Assert.Null(gone);
            Assert.Throws<InvalidOperationException>(() => old.Current); Assert.False(command.IsCompleted); Assert.False(post.IsCompleted);
            AssertProfileCapturedValues(session, work); Assert.Equal("Original name", snapshot.Name);
            Assert.Same(scope, session.ProfileCreationRetentionScope); Assert.Equal(1, scope.ChargedCustodyFrames);
            if (failed) response.TrySetException(originalFailure); else response.TrySetResult(rawReply!);
            await command;
            if (failed)
            {
                Assert.Same(originalFailure, await Assert.ThrowsAsync<HttpRequestException>(() => post));
                Assert.Same(originalFailure, work.FirstFailure); Assert.Same(originalFailure, action.FirstFailure); Assert.False(work.ReturnObserved);
            }
            else
            {
                var returned = await Assert.IsAssignableFrom<Task<ProfileDto>>(post);
                Assert.Same(returned, work.ReturnedValue); Assert.Same(returned, action.ActualReturnedValue); Assert.True(work.ReturnObserved);
                Assert.IsType<InvalidOperationException>(work.FirstFailure); Assert.Same(work.FirstFailure, action.FirstFailure);
                Assert.DoesNotContain(session.Profiles, row => row.Id == returned.Id);
            }
            Assert.False(old.TryGetOwnedInputStamp(out gone)); Assert.Null(gone); Assert.Null(work.BookkeepingFailure);
            Assert.Null(session.ProfileCaptureBookkeepingFailure); Assert.Same(post, work.RequestTask); Assert.Same(command, work.ProducerTask);
            Assert.Null(work.DomainAcknowledgement); Assert.False(action.IsExplicitlyRetired); Assert.Null(work.RetirementReceipt);
            Assert.Equal("Original name", work.ProfileValues!.Name); Assert.Equal("Only the later privacy draft", session.NewProfileName);
            Assert.Equal(1, posts); Assert.Equal(1, scope.ChargedCustodyFrames); Assert.False(session.IsBusy);
        }
        catch (Exception error) { failures.Attempt(() => ExceptionDispatchInfo.Capture(error).Throw()); }
        finally
        {
            if (failed) response.TrySetException(originalFailure); else response.TrySetResult(rawReply!);
            try { await response.Task; }
            catch (Exception error) when (failed && ReferenceEquals(error, originalFailure)) { }
            catch (Exception error) { failures.Attempt(() => ExceptionDispatchInfo.Capture(error).Throw()); }
            try { await FinishProfileCapacityAsync(session, work?.FirstFailure is { } capturedFailure ? [capturedFailure] : [], null); }
            catch (Exception error) { failures.Attempt(() => ExceptionDispatchInfo.Capture(error).Throw()); }
        }
        failures.ThrowIfFailed();
    }
    [Fact]
    public async Task R1155ClosedProfileEditableRootDoesNotReplaceOrLoseTheActualPendingRestoreFailure()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); FillCreation(session);
        var account = session.Account!; var old = session.ProfileCreationRecovery!; var scope = session.ProfileCreationRetentionScope;
        var created = CreationHonestReply(session); var restoring = PresentationSignal();
        var restore = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var original = new IOException("Original pending restore failure"); var posts = 0;
        session.RestoreDraftsAsync = _ => { restoring.TrySetResult(); return restore.Task; };
        http.Route = (request, _) => { if (!MemoryIsProfilePost(request)) return null; posts++; return Task.FromResult(PresentationJson(created, PlatformJsonContext.Default.ProfileDto)); };
        var command = session.CreateProfileCommand.ExecuteAsync(null); var failures = new PresentationCleanup();
        CloudSessionViewModel.CloudFormSubmission<ProfileCreationRawForm>? work = null;
        try
        {
            await restoring.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            work = Assert.Single(session.ProfileCreationSubmissions);
            await WaitUntilAssignedAsync(() => work.RequestTask is not null && work.ProfileRestoreTask is not null && work.ProfileSelectionTask is not null && work.BodyTask is not null, command);
            var post = work.RequestTask!;
            Assert.True(post.IsCompletedSuccessfully); Assert.Same(restore.Task, work.ProfileRestoreTask); Assert.False(command.IsCompleted);
            session.Account = account with { AccountId = Guid.NewGuid() }; session.Account = account;
            session.NewProfileName = "Fresh current privacy input";
            Assert.False(old.TryGetOwnedInputStamp(out var gone)); Assert.Null(gone); Assert.Throws<InvalidOperationException>(() => old.Current);
            Assert.False(restore.Task.IsCompleted); Assert.False(work.ProfileSelectionTask!.IsCompleted); Assert.False(work.BodyTask!.IsCompleted);
            restore.TrySetException(original); await command;
            Assert.Same(original, await Assert.ThrowsAsync<IOException>(() => work.ProfileRestoreTask!));
            Assert.Same(original, work.FirstFailure); Assert.Same(original, work.Action.FirstFailure); AssertProfileCapturedValues(session, work);
            Assert.Same(await Assert.IsAssignableFrom<Task<ProfileDto>>(post), work.ReturnedValue); Assert.Same(work.ReturnedValue, work.Action.ActualReturnedValue);
            Assert.True(work.ReturnObserved); Assert.Null(work.DomainAcknowledgement); Assert.False(work.ProfileRestoreReturned);
            Assert.Null(work.BookkeepingFailure); Assert.Null(session.ProfileCaptureBookkeepingFailure); Assert.False(old.TryGetOwnedInputStamp(out gone)); Assert.Null(gone);
            Assert.Same(command, work.CommandTask); Assert.Same(command, work.ProducerTask); Assert.Same(command, work.Action.ActualFullTask);
            Assert.Equal("Original name", work.ProfileValues!.Name); Assert.Equal("Fresh current privacy input", session.NewProfileName);
            Assert.Same(scope, session.ProfileCreationRetentionScope); Assert.Equal(1, scope.ChargedCustodyFrames);
            Assert.False(work.Action.IsExplicitlyRetired); Assert.Null(work.RetirementReceipt); Assert.Equal(1, posts);
        }
        catch (Exception error) { failures.Attempt(() => ExceptionDispatchInfo.Capture(error).Throw()); }
        finally
        {
            restore.TrySetException(original);
            try { await restore.Task; }
            catch (Exception error) when (ReferenceEquals(error, original)) { }
            catch (Exception error) { failures.Attempt(() => ExceptionDispatchInfo.Capture(error).Throw()); }
            try { await FinishProfileCapacityAsync(session, [original], null); }
            catch (Exception error) { failures.Attempt(() => ExceptionDispatchInfo.Capture(error).Throw()); }
        }
        failures.ThrowIfFailed();
    }
    // R1165: actual old POST/body/selection/preservation/restore and encompassing command
    // returns are joined. Real refresh replaces old DTO instances; a later deliberate Create
    // can release only the old no-longer-borrowed acknowledged work. All cases remain UNRUN.
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task R1165LaterCreationRetiresOnlyOldReadyUnborrowedOriginalAfterRealRefresh(bool draftCallbacks)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); var posts = 0;
        if (draftCallbacks)
        {
            session.PreserveDraftsAsync = async _ => { await Task.Yield(); };
            session.RestoreDraftsAsync = async _ => { await Task.Yield(); };
        }
        http.Route = (request, _) => MemoryIsProfilePost(request) ? Reply(request) : null;
        async Task<HttpResponseMessage> Reply(HttpRequestMessage request)
        {
            posts++;
            var input = (await request.Content!.ReadFromJsonAsync(PlatformJsonContext.Default.ProfileInput))!;
            return PresentationJson(CreationHonestReply(input), PlatformJsonContext.Default.ProfileDto);
        }
        var failures = new PresentationCleanup();
        try
        {
            FillCreation(session); await session.CreateProfileCommand.ExecuteAsync(null);
            var original = Assert.Single(session.ProfileCreationSubmissions);
            var returned = Assert.IsType<ProfileDto>(original.ReturnedValue); var full = original.ProducerTask;
            var action = original.Action; var raw = original.ProfileValues!; var scope = session.ProfileCreationRetentionScope;
            Assert.Same(returned, original.DomainAcknowledgement); Assert.NotNull(original.RequiredReturns);
            Assert.Same(returned, session.CurrentProfile); Assert.False(action.IsExplicitlyRetired);
            Assert.Equal(1, scope.ChargedCustodyFrames); Assert.False(original.Session.TryGetOwnedInputStamp(out _));
            await session.RefreshAccountCommand.ExecuteAsync(null);
            Assert.False(session.HasProfilePresentationBorrow);
            Assert.DoesNotContain(session.Profiles, row => ReferenceEquals(row, returned));
            Assert.NotSame(returned, session.CurrentProfile); Assert.False(action.IsExplicitlyRetired);
            FillCreation(session); await session.CreateProfileCommand.ExecuteAsync(null);
            // This original invocation, rather than a possibly shared cached completed Task,
            // still owned the generated command handle at this entry. The next binding is genuine.
            Assert.False(action.IsExplicitlyRetired); Assert.Equal(2, scope.ChargedCustodyFrames);
            Assert.Same(session.ProfileCreationSubmissions.Last().CommandTask, session.CreateProfileCommand.ExecutionTask);
            FillCreation(session); await session.CreateProfileCommand.ExecuteAsync(null);
            Assert.Equal(3, posts); Assert.True(action.IsExplicitlyRetired); Assert.NotNull(original.RetirementReceipt);
            Assert.NotNull(original.RetirementPreparation); Assert.DoesNotContain(session.ProfileCreationSubmissions, work => ReferenceEquals(work, original));
            Assert.Equal(2, session.ProfileCreationSubmissions.Count); Assert.Equal(2, scope.ChargedCustodyFrames);
            Assert.Same(full, original.ProducerTask); Assert.Same(raw, original.ProfileValues!); Assert.Same(returned, original.ReturnedValue);
            Assert.Throws<InvalidOperationException>(() => action.Captured); Assert.Throws<InvalidOperationException>(() => { _ = action.ActualFullTask; });
            Assert.False(original.Session.TryGetOwnedInputStamp(out _)); Assert.Null(original.FirstFailure); Assert.Null(original.BookkeepingFailure);
            Assert.Null(session.ProfileCaptureBookkeepingFailure); Assert.Same(session.ProfileCreationSubmissions.Last().ReturnedValue, session.CurrentProfile);
            Assert.All(session.ProfileCreationSubmissions, work => Assert.False(work.Action.IsExplicitlyRetired));
            if (draftCallbacks)
            {
                Assert.NotNull(original.PreservationTask); Assert.NotNull(original.ProfilePreservationEnvelopeTask);
                Assert.NotNull(original.ProfileRestoreTask); Assert.True(original.ProfileRestoreReturned);
            }
            else { Assert.Null(original.PreservationTask); Assert.Null(original.ProfileRestoreTask); Assert.False(original.ProfileRestoreEntered); }
            AssertCreationDefaults(session);
        }
        catch (Exception error) { failures.Attempt(() => ExceptionDispatchInfo.Capture(error).Throw()); }
        finally
        {
            try { await FinishProfileCapacityAsync(session, [], null); }
            catch (Exception error) { failures.Attempt(() => ExceptionDispatchInfo.Capture(error).Throw()); }
        }
        failures.ThrowIfFailed();
    }

    [Theory] [InlineData("pending-profile")] [InlineData("roster")]
    public async Task R1165ActualPendingOrRosterAliasRefusesCutUntilItsOriginalBorrowEnds(string borrowed)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway();
        using var session = await CreateAsync(auth, clock, http); var posts = 0;
        http.Route = (request, _) => MemoryIsProfilePost(request) ? Reply(request) : null;
        async Task<HttpResponseMessage> Reply(HttpRequestMessage request)
        {
            posts++; var input = (await request.Content!.ReadFromJsonAsync(PlatformJsonContext.Default.ProfileInput))!;
            return PresentationJson(CreationHonestReply(input), PlatformJsonContext.Default.ProfileDto);
        }
        var failures = new PresentationCleanup();
        try
        {
            FillCreation(session); await session.CreateProfileCommand.ExecuteAsync(null);
            var original = Assert.Single(session.ProfileCreationSubmissions); var returned = Assert.IsType<ProfileDto>(original.ReturnedValue);
            await session.RefreshAccountCommand.ExecuteAsync(null);
            FillCreation(session); await session.CreateProfileCommand.ExecuteAsync(null);
            if (borrowed == "pending-profile") session.PendingProfile = returned; else session.Profiles.Add(returned);
            FillCreation(session); await session.CreateProfileCommand.ExecuteAsync(null);
            Assert.Equal(3, posts); Assert.False(original.Action.IsExplicitlyRetired); Assert.Null(original.RetirementReceipt);
            Assert.Equal(3, session.ProfileCreationRetentionScope.ChargedCustodyFrames);
            Assert.Contains(session.ProfileCreationSubmissions, work => ReferenceEquals(work, original));
            AssertProfileCapturedValues(session, original);
            Assert.Same(returned, original.DomainAcknowledgement); Assert.Null(original.FirstFailure);
            if (borrowed == "pending-profile") session.PendingProfile = null; else session.Profiles.Remove(returned);
            FillCreation(session); await session.CreateProfileCommand.ExecuteAsync(null);
            Assert.Equal(4, posts); Assert.True(original.Action.IsExplicitlyRetired); Assert.NotNull(original.RetirementReceipt);
            Assert.Equal(3, session.ProfileCreationRetentionScope.ChargedCustodyFrames);
            Assert.DoesNotContain(session.ProfileCreationSubmissions, work => ReferenceEquals(work, original));
            Assert.Null(original.BookkeepingFailure); Assert.Null(session.ProfileCaptureBookkeepingFailure);
            Assert.DoesNotContain(session.Profiles, row => ReferenceEquals(row, returned)); AssertCreationDefaults(session);
        }
        catch (Exception error) { failures.Attempt(() => ExceptionDispatchInfo.Capture(error).Throw()); }
        finally
        {
            try { await FinishProfileCapacityAsync(session, [], null); }
            catch (Exception error) { failures.Attempt(() => ExceptionDispatchInfo.Capture(error).Throw()); }
        }
        failures.ThrowIfFailed();
    }
}
