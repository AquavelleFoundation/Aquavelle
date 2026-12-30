// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using Aquavelle.Application.DTOs;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Recovery;
using Innvt.Framework.Abstractions.Recovery;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Features.Connected;

// Authored source only. These managed fakes do not establish OS credential,
// actual Gateway, native transport cleanup or whole direct-mode enrollment.
public sealed partial class CloudSessionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BoundedConnectKeepsActualVoidReadyTupleWriterAndReleasedRestoreAcrossCleanTurns(bool signedIn)
    {
        var setup = await ModeSessionAsync(signedIn: signedIn); var session = setup.Session;
        var originals = new List<CloudSessionViewModel.CloudFormSubmission<ConnectionRawForm>>();
        try
        {
            for (var index = 0; index < 40; index++)
            {
                await session.DisconnectCommand.ExecuteAsync(null); Assert.True(session.CanConnect);
                var actual = session.ConnectCommand.ExecuteAsync(null); await actual;
                var work = session.ConnectionSubmissions.Last(); originals.Add(work);
                var mode = work.ConnectionMode!; var preparation = mode.Preparation!;
                Assert.Same(setup.Authorization, work.OriginalService); Assert.Same(actual, work.CommandTask);
                Assert.Same(actual, work.ProducerTask); Assert.Same(actual, work.Action.ActualFullTask);
                Assert.Same(actual, mode.ProducerTask); Assert.Same(work, mode.OriginalConnectForm);
                Assert.True(work.OriginalProducerEntered); Assert.True(work.ReturnObserved); Assert.Null(work.ReturnedValue);
                Assert.True(work.ConnectionInputReadReturned); Assert.Null(work.ConnectionInputReadBorrow); Assert.Null(work.ConnectionInputReadFailure);
                Assert.Same(preparation.Options, work.DomainAcknowledgement);
                Assert.Same(preparation.Options, mode.ReadySavedOptionsAcknowledgement);
                Assert.Same(preparation, await work.DirectInitializationTask!);
                Assert.True(work.BodyTask!.IsCompletedSuccessfully); Assert.True(work.ConnectTask!.IsCompletedSuccessfully);
                Assert.True(mode.SettingsWriteTask!.IsCompletedSuccessfully); Assert.True(mode.SettingsMoveEntered);
                Assert.Null(mode.SettingsBindingFailure); Assert.Null(mode.SettingsWriteFailure);
                Assert.Null(mode.SettingsBindingReportingFailure); Assert.Null(mode.SettingsWriteReportingFailure);
                Assert.Null(mode.FirstFailure); Assert.Null(mode.FirstFailureReceiver);
                Assert.True(mode.SettingsMoveReturned); Assert.True(mode.TemporaryCleanupEntered); Assert.True(mode.TemporaryCleanupReturned);
                Assert.Null(preparation.SettingsWriteTask); Assert.False(preparation.SettingsMoveEntered); // Configure-only receipt is not substituted.
                Assert.True(preparation.RestoreEntered); Assert.True(preparation.RestoreTaskReceived);
                Assert.True(preparation.RestoreTaskJoined); Assert.True(preparation.RestoreReturned);
                Assert.Equal(!signedIn, preparation.RestoreResultWasNull); Assert.True(preparation.RestoreTaskReferenceReleased);
                Assert.Null(preparation.RestoreTask); Assert.Null(work.ConnectionPreparation);
                if (signedIn) Assert.True(mode.AccountLoadTask!.IsCompletedSuccessfully); else Assert.Null(mode.AccountLoadTask);
                Assert.True(mode.Complete); Assert.True(mode.WorkJoined); Assert.Null(work.FirstFailure);
                Assert.True(session.AcceptsConnectedWork); Assert.False(session.HasConnectionDraft);
                Assert.False(session.IsLocalOnly); Assert.Null(work.RetirementReceipt);
                // Entry retains its then-current preparation; a later genuine preparation displaces that root.
                // This does not assert a bound for the separate unenrolled Disconnect history.
                Assert.Equal(2, session.ConnectionSubmissions.Count);
                if (index > 1)
                {
                    Assert.True(originals[index - 2].Action.IsExplicitlyRetired);
                    Assert.NotNull(originals[index - 2].RetirementReceipt);
                    Assert.Null(originals[index - 2].ConnectionMode!.OriginalConnectForm);
                    Assert.DoesNotContain(session.ConnectionModes, row => ReferenceEquals(row, originals[index - 2].ConnectionMode));
                }
                Assert.True(ConnectionHistoryCount(session) <= 1);
                Assert.True(session.ConnectionRetentionScope!.AcknowledgedHistoryCount <= 1);
            }
            Assert.Equal(40, setup.Authorization.Restores); Assert.Equal(0, setup.Authorization.SignOuts);
        }
        finally { await FinishBoundedConnectAsync(session, originals); }
    }

    [Fact]
    public async Task BoundedConfigureAndConnectRetireInActualCombinedCaptureOrderAndShareOneHistory()
    {
        var setup = await ModeSessionAsync(signedIn: false); var session = setup.Session;
        var originals = new List<CloudSessionViewModel.CloudFormSubmission<ConnectionRawForm>>(session.ConnectionSubmissions);
        try
        {
            for (var index = 0; index < 24; index++)
            {
                session.ClientId = " mixed-" + index + " "; await session.ConfigureCommand.ExecuteAsync(null);
                originals.Add(session.ConnectionSubmissions.Last());
                await session.DisconnectCommand.ExecuteAsync(null); await session.ConnectCommand.ExecuteAsync(null);
                originals.Add(session.ConnectionSubmissions.Last());
                Assert.All(session.ConnectionSubmissions, work => Assert.Same(session.ConnectionRecovery, work.Session));
                Assert.True(session.ConnectionSubmissions.Count <= 2);
                // H1 is the latest actually retired earlier input, independent of producer kind.
                var retired = originals.Where(work => work.Action.IsExplicitlyRetired).ToArray();
                Assert.NotEmpty(retired);
                ReadConnectionSnapshot(session, snapshot =>
                {
                    var historical = Assert.Single(snapshot.ImmutablePayload.Submissions);
                    Assert.Equal(FormSubmissionDescription.Returned, historical.Description);
                    var last = retired[^1]; var copied = last.ConnectionValues!;
                    Assert.Equal(last.ConnectionInputStamp!.InputVersion, historical.HistoricalInputVersion);
                    Assert.Equal(copied.Gateway, historical.ImmutableInput.Gateway); Assert.Equal(copied.Issuer, historical.ImmutableInput.Issuer);
                    Assert.Equal(copied.ClientId, historical.ImmutableInput.ClientId); Assert.Equal(copied.RedirectUri, historical.ImmutableInput.RedirectUri);
                });
                Assert.Equal(" mixed-" + index + " ", session.ClientId); Assert.False(session.HasConnectionDraft);
            }
        }
        finally { await FinishBoundedConnectAsync(session, originals); }
    }

    [Fact]
    public async Task BoundedConnectPendingOriginalRestoreCannotSupplyReturnOrRetirementBeforeItsActualJoin()
    {
        var setup = await ModeSessionAsync(signedIn: false); var session = setup.Session;
        await session.DisconnectCommand.ExecuteAsync(null);
        var restore = new TaskCompletionSource<CloudSessionTokens?>(TaskCreationOptions.RunContinuationsAsynchronously);
        setup.Authorization.RestoreRelease = restore; var actual = session.ConnectCommand.ExecuteAsync(null);
        try
        {
            await setup.Authorization.RestoreEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var work = session.ConnectionSubmissions.Last(); var mode = work.ConnectionMode!; var preparation = mode.Preparation!;
            Assert.Same(restore.Task, preparation.RestoreTask); Assert.Same(actual, work.Action.ActualFullTask);
            Assert.False(actual.IsCompleted); Assert.False(work.ConnectTask!.IsCompleted); Assert.False(work.BodyTask!.IsCompleted);
            Assert.False(work.DirectInitializationTask!.IsCompleted); Assert.False(work.ReturnObserved);
            Assert.Null(work.DomainAcknowledgement); Assert.False(work.Action.IsExplicitlyRetired);
            Assert.False(preparation.RestoreTaskJoined); Assert.False(preparation.RestoreTaskReferenceReleased);
            session.ClientId = "new raw while the original restore is entered"; session.CancelPendingCommand.Execute(null);
            Assert.Equal("new raw while the original restore is entered", session.ClientId);
            Assert.False(actual.IsCompleted); restore.TrySetResult(null); await actual;
            Assert.True(preparation.RestoreTaskJoined); Assert.True(preparation.RestoreTaskReferenceReleased); Assert.Null(preparation.RestoreTask);
            Assert.NotNull(work.FirstFailure); Assert.False(work.ReturnObserved); Assert.False(work.Action.IsExplicitlyRetired);
            Assert.Null(work.DomainAcknowledgement); Assert.Null(work.RetirementReceipt);
            Assert.Equal("new raw while the original restore is entered", session.ClientId);
        }
        finally { restore.TrySetResult(null); await actual; await FinishBoundedConnectAsync(session); }
    }

    [Fact]
    public async Task BoundedConnectActualRestoreFailureAndCandidateCleanupStayChargedAcrossLaterCleanTurns()
    {
        var setup = await ModeSessionAsync(signedIn: false); var session = setup.Session;
        var first = new InvalidOperationException("original restore refused");
        await session.DisconnectCommand.ExecuteAsync(null);
        setup.Authorization.RestoreRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
        setup.Authorization.RestoreRelease.SetException(first);
        try
        {
            await session.ConnectCommand.ExecuteAsync(null); var failed = session.ConnectionSubmissions.Last();
            var preparation = failed.ConnectionMode!.Preparation!;
            Assert.Same(first, failed.FirstFailure); Assert.Same(first, preparation.FirstFailure);
            Assert.True(preparation.RestoreTaskJoined); Assert.False(preparation.RestoreReturned);
            Assert.True(preparation.RestoreTaskReferenceReleased); Assert.Null(preparation.RestoreTask);
            Assert.True(preparation.CandidateCleanupEntered); Assert.True(preparation.CandidateCleanupReturned);
            Assert.False(failed.ReturnObserved); Assert.Null(failed.DomainAcknowledgement); Assert.False(failed.Action.IsExplicitlyRetired);
            setup.Authorization.RestoreRelease = null;
            for (var index = 0; index < 24; index++)
            { await session.DisconnectCommand.ExecuteAsync(null); await session.ConnectCommand.ExecuteAsync(null); }
            Assert.Contains(session.ConnectionSubmissions, work => ReferenceEquals(work, failed));
            Assert.False(failed.Action.IsExplicitlyRetired); Assert.Null(failed.RetirementReceipt);
            Assert.Same(first, failed.FirstFailure); Assert.Same(first, preparation.FirstFailure);
        }
        finally { await FinishBoundedConnectAsync(session); }
    }

    [Fact]
    public async Task BoundedConnectSettingsMoveFailureKeepsActualWriterAndPublishedTupleWithoutReadyAcknowledgement()
    {
        var setup = await ModeSessionAsync(signedIn: false); var session = setup.Session;
        PropertyChangedEventHandler? observer = null;
        try
        {
            await session.DisconnectCommand.ExecuteAsync(null); var replaced = false;
            observer = (_, args) =>
            {
                if (args.PropertyName != nameof(CloudSessionViewModel.IsConfigured) || !session.IsConfigured || replaced) return;
                replaced = true; File.Delete(setup.Path); Directory.CreateDirectory(setup.Path);
            };
            session.PropertyChanged += observer; await session.ConnectCommand.ExecuteAsync(null);
            session.PropertyChanged -= observer; observer = null;
            Assert.True(replaced); var work = session.ConnectionSubmissions.Last(); var mode = work.ConnectionMode!;
            var preparation = mode.Preparation!;
            Assert.True(preparation.Published); Assert.Same(preparation.PreparedClient, session.Client);
            Assert.True(mode.SettingsWriteTask!.IsCompletedSuccessfully); Assert.True(mode.SettingsMoveEntered);
            Assert.False(mode.SettingsMoveReturned); Assert.True(mode.TemporaryCleanupEntered); Assert.True(mode.TemporaryCleanupReturned);
            Assert.False(File.Exists(mode.TemporaryPath)); Assert.True(Directory.Exists(setup.Path));
            Assert.NotNull(work.FirstFailure); Assert.Same(work.FirstFailure, mode.FirstFailure);
            Assert.Same(session, mode.FirstFailureReceiver); // Original File.Move/report owner, not the common binder.
            Assert.Null(mode.SettingsBindingFailure); Assert.Null(mode.SettingsWriteFailure);
            Assert.Null(mode.SettingsBindingReportingFailure); Assert.Null(mode.SettingsWriteReportingFailure);
            Assert.Null(mode.ReadySavedOptionsAcknowledgement); Assert.Null(work.DomainAcknowledgement);
            Assert.False(work.ReturnObserved); Assert.False(mode.Complete); Assert.False(work.Action.IsExplicitlyRetired);
            Assert.Null(work.RetirementReceipt); Assert.Null(preparation.SettingsWriteTask);
        }
        finally
        {
            if (observer is not null) session.PropertyChanged -= observer;
            await FinishBoundedConnectAsync(session);
        }
    }

    [Theory]
    [InlineData("none")]
    [InlineData("raw-aba")]
    [InlineData("feedback")]
    [InlineData("discard")]
    public async Task BoundedConnectSharesConfigureQuotaAndRefusalKeepsNewerInputWhileMandatoryCleanupStillEnters(string change)
    {
        var setup = await ModeSessionAsync(signedIn: false); var session = setup.Session;
        PropertyChangingEventHandler? observer = null;
        try
        {
            // A real failed restoration displaces the clean setup preparation root. Later rejected
            // Configure and Connect prefixes consume the same original stable admission pool.
            await session.DisconnectCommand.ExecuteAsync(null);
            setup.Authorization.RestoreRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
            setup.Authorization.RestoreRelease.SetException(new InvalidOperationException("original queued restore refusal"));
            await session.ConnectCommand.ExecuteAsync(null);
            for (var index = 0; index < 15; index++)
            {
                session.Gateway = "invalid-" + index;
                if (index % 2 == 0) await session.ConfigureCommand.ExecuteAsync(null);
                else await session.ConnectCommand.ExecuteAsync(null);
            }
            Assert.Equal(16, session.ConnectionSubmissions.Count);
            var held = session.ConnectionSubmissions.ToArray(); Assert.All(held, row => Assert.NotNull(row.FirstFailure));
            session.Gateway = "  https://gateway.example/  "; session.Issuer = "https://gateway.example";
            session.ClientId = "native"; session.RedirectUri = ModeOptions().RedirectUri;
            var rawClientId = session.ClientId; var message = session.Message;
            var modes = session.ConnectionModes.Count; var factories = setup.Transports.Count; var restores = setup.Authorization.Restores;
            var lastMode = session.LastConnectionMode; var fired = false;
            observer = (_, args) =>
            {
                if (args.PropertyName != nameof(CloudSessionViewModel.Message) || fired) return;
                fired = true;
                if (change == "raw-aba") { session.ClientId = "callback"; session.ClientId = rawClientId; }
                if (change == "feedback") session.Message = "newer callback feedback";
                if (change == "discard") session.DiscardConnectionCommand.Execute(null);
            };
            session.PropertyChanging += observer; await session.ConnectCommand.ExecuteAsync(null);
            session.PropertyChanging -= observer; observer = null;
            Assert.True(fired); Assert.Equal(16, session.ConnectionSubmissions.Count); Assert.Equal(modes, session.ConnectionModes.Count);
            Assert.Same(lastMode, session.LastConnectionMode); Assert.Equal(factories, setup.Transports.Count);
            Assert.Equal(restores, setup.Authorization.Restores);
            Assert.Equal(change switch { "none" => AppText.Get("ui.connection.form.custody.full"), "feedback" => "newer callback feedback",
                "discard" => AppText.Get("ui.departure.connection.discarded"), _ => message }, session.Message);
            Assert.All(held, row => { Assert.False(row.Action.IsExplicitlyRetired); Assert.Null(row.RetirementReceipt); });
            await session.DisconnectCommand.ExecuteAsync(null);
            Assert.True(session.IsLocalOnly); Assert.Null(session.Client); Assert.True(session.LastConnectionMode!.Complete);
            Assert.Equal(16, session.ConnectionSubmissions.Count); Assert.Equal(restores, setup.Authorization.Restores);
            var cleanup = new PresentationCleanup(); await session.BeginStop(cleanup); cleanup.ThrowIfFailed();
            Assert.Equal(16, session.ConnectionSubmissions.Count);
        }
        finally { if (observer is not null) session.PropertyChanging -= observer; await FinishBoundedConnectAsync(session); }
    }

    [Fact]
    public async Task BoundedConnectCannotRetireAnOriginalFullTaskDuringItsBorrowedBusyReleasePostlude()
    {
        var setup = await ModeSessionAsync(signedIn: false); var session = setup.Session;
        Task? nested = null; PropertyChangedEventHandler? observer = null;
        try
        {
            await session.DisconnectCommand.ExecuteAsync(null); var fired = false;
            observer = (_, args) =>
            {
                if (args.PropertyName != nameof(CloudSessionViewModel.IsBusy) || session.IsBusy || fired) return;
                fired = true; var original = session.ConnectionSubmissions.Last();
                Assert.True(original.ReturnObserved); Assert.NotNull(original.DomainAcknowledgement);
                Assert.False(original.ProducerTask?.IsCompleted ?? false);
                nested = session.ConnectCommand.ExecuteAsync(null);
                Assert.Contains(session.ConnectionSubmissions, row => ReferenceEquals(row, original));
                Assert.False(original.Action.IsExplicitlyRetired); Assert.Null(original.RetirementReceipt);
            };
            session.PropertyChanged += observer; await session.ConnectCommand.ExecuteAsync(null);
            session.PropertyChanged -= observer; observer = null;
            Assert.True(fired); Assert.NotNull(nested); await nested;
        }
        finally
        {
            if (observer is not null) session.PropertyChanged -= observer;
            if (nested is not null) await nested; await FinishBoundedConnectAsync(session);
        }
    }

    [Fact]
    public async Task BoundedConnectBusyPrefixStaysChargedWithoutInventingAFullTaskOrReturn()
    {
        var setup = await ModeSessionAsync(signedIn: false); var session = setup.Session;
        try
        {
            await session.DisconnectCommand.ExecuteAsync(null); var factories = setup.Transports.Count;
            session.IsBusy = true; await session.ConnectCommand.ExecuteAsync(null);
            var prefix = session.ConnectionSubmissions.Last();
            Assert.True(prefix.ConnectionInputReadReturned); Assert.Null(prefix.ConnectionInputReadBorrow);
            Assert.NotNull(prefix.ConnectionValues);
            Assert.True(prefix.OriginalProducerEntered); Assert.True(prefix.ConnectionMode!.AdmissionRefused);
            Assert.Null(prefix.ProducerTask); Assert.Null(prefix.CommandTask); Assert.Null(prefix.BodyTask);
            Assert.Null(prefix.ConnectTask); Assert.False(prefix.ReturnObserved); Assert.Null(prefix.DomainAcknowledgement);
            Assert.Null(prefix.Action.ActualFullTask); Assert.False(prefix.Action.IsExplicitlyRetired);
            Assert.Equal(factories, setup.Transports.Count); Assert.Equal(0, setup.Authorization.Restores);
            session.IsBusy = false;
            for (var index = 0; index < 20; index++)
            { await session.DisconnectCommand.ExecuteAsync(null); await session.ConnectCommand.ExecuteAsync(null); }
            Assert.Contains(session.ConnectionSubmissions, row => ReferenceEquals(row, prefix));
            Assert.False(prefix.Action.IsExplicitlyRetired); Assert.Null(prefix.RetirementReceipt);
        }
        finally { session.IsBusy = false; await FinishBoundedConnectAsync(session); }
    }

    [Fact]
    public async Task OwnedConnectionCapturedReaderReturnsBeforeOriginalConnectModePublisher()
    {
        var setup = await ModeSessionAsync(signedIn: false); var session = setup.Session;
        await session.DisconnectCommand.ExecuteAsync(null); var fired = false;
        var previousPublisher = session.OriginalPresentationPublisher;
        session.OriginalPresentationPublisher = original =>
        {
            var work = session.ConnectionSubmissions.Last();
            if (!fired && work.ConnectionMode is { } mode && ReferenceEquals(mode.OriginalConnectForm, work)
                && work.BodyTask is null)
            {
                fired = true; Assert.True(work.ConnectionInputReadReturned); Assert.Null(work.ConnectionInputReadBorrow);
                Assert.Null(work.ConnectionInputReadFailure); Assert.True(work.OriginalProducerEntered); Assert.False(session.IsBusy);
                var values = Assert.IsType<CloudSessionViewModel.ConnectionDraftValues>(work.ConnectionValues);
                Assert.Equal((session.Gateway, session.Issuer, session.ClientId, session.RedirectUri),
                    (values.Gateway, values.Issuer, values.ClientId, values.RedirectUri));
            }
            if (previousPublisher is null) original(); else previousPublisher(original);
        };
        try
        {
            await session.ConnectCommand.ExecuteAsync(null); var work = session.ConnectionSubmissions.Last();
            Assert.True(fired); Assert.True(work.ReturnObserved); Assert.Null(work.ReturnedValue);
            Assert.Same(work.ConnectionMode!.ReadySavedOptionsAcknowledgement, work.DomainAcknowledgement);
            Assert.True(work.ConnectTask!.IsCompletedSuccessfully); Assert.True(work.ProducerTask!.IsCompletedSuccessfully);
        }
        finally { session.OriginalPresentationPublisher = previousPublisher; await FinishBoundedConnectAsync(session); }
    }

    private static async Task FinishBoundedConnectAsync(CloudSessionViewModel session,
        IEnumerable<CloudSessionViewModel.CloudFormSubmission<ConnectionRawForm>>? earlier = null)
    {
        var work = (earlier ?? []).Concat(session.ConnectionSubmissions).Distinct().ToArray();
        var expected = work.Where(row => row.FirstFailure is not null).Select(row => row.FirstFailure!)
            .Concat(work.SelectMany(row => row.ConnectionMode?.Failures.Select(item => item.Error) ?? Enumerable.Empty<Exception>()))
            .Concat(work.SelectMany(row => row.ConnectionMode?.Preparation?.Failures.Select(item => item.Error) ?? Enumerable.Empty<Exception>()))
            .ToHashSet(ReferenceEqualityComparer.Instance);
        bool Expected(Exception error) => expected.Contains(error) || error is AggregateException aggregate && aggregate.InnerExceptions.All(Expected);
        var errors = new List<Exception>(); var seen = new HashSet<Task>(ReferenceEqualityComparer.Instance);
        async Task Join(Task? actual)
        {
            if (actual is null || !seen.Add(actual)) return;
            try { await actual; } catch (Exception error) { if (!Expected(error)) errors.Add(error); }
        }
        foreach (var row in work)
        {
            var mode = row.ConnectionMode;
            foreach (var actual in new Task?[] { row.CommandTask, row.ProducerTask, row.BodyTask, row.ConnectTask, row.DirectInitializationTask,
                row.PreservationTask, row.RequestTask, row.QuiesceTask, row.AfterClearJoinTask, row.BeforeResumeJoinTask, row.FinalJoinTask,
                row.ConnectionPreparation?.SettingsWriteTask, mode?.SettingsWriteTask, mode?.InitialPreservationTask,
                mode?.FinalPreservationTask, mode?.AccountLoadTask, mode?.Preparation?.InitializationPreservationTask }) await Join(actual);
            if (mode is not null) foreach (var child in mode.Children) await Join(child.Actual);
        }
        try { session.Dispose(); } catch (Exception error) { if (!Expected(error)) errors.Add(error); }
        if (errors.Count != 0) throw new AggregateException(errors);
    }
}
