// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using Aquavelle.Application.DTOs;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Recovery;

namespace Aquavelle.UI.Tests.Features.Connected;

// Source definitions only. Configure memory custody is not remote revocation, native
// cleanup or the still-pending direct Connect/Disconnect/Profile epoch policy.
public sealed partial class CloudSessionTests
{
    [Fact] public async Task BoundedConfigureJoinsOriginalCompoundTasksAndPrunesOnlyLaterCleanReceivers()
    {
        var clock = new Clock(); var auth = new Authorization(clock);
        var transports = new List<PreparationTransport>();
        var session = BoundedConfigureSession(auth, clock, transports);
        var originals = new List<CloudSessionViewModel.CloudFormSubmission<ConnectionRawForm>>();
        try
        {
            for (var index = 0; index < 48; index++)
            {
                session.ClientId = " native-" + index + " ";
                var actual = session.ConfigureCommand.ExecuteAsync(null); await actual;
                var work = session.ConnectionSubmissions.Last(); originals.Add(work);
                Assert.Same(auth, work.OriginalService); Assert.Same(actual, work.CommandTask);
                Assert.Same(actual, work.ProducerTask); Assert.Same(actual, work.Action.ActualFullTask);
                Assert.NotNull(work.CaptureAdmission); Assert.NotNull(work.RequiredReturns);
                Assert.True(work.ConnectionInputReadReturned); Assert.Null(work.ConnectionInputReadBorrow); Assert.Null(work.ConnectionInputReadFailure);
                Assert.NotNull(work.BodyTask); Assert.True(work.BodyTask.IsCompletedSuccessfully);
                Assert.Same(work.ReturnedValue, work.DomainAcknowledgement);
                var preparation = work.ConnectionPreparation!; var mode = work.ConnectionMode!;
                Assert.Same(preparation.Options, work.ReturnedValue); Assert.Same(preparation.PreparedClient, session.Client);
                Assert.True(preparation.SettingsMoveEntered); Assert.True(preparation.SettingsMoveReturned);
                Assert.True(preparation.SettingsWriteTask!.IsCompletedSuccessfully);
                foreach (var original in new[] { work.QuiesceTask, work.AfterClearJoinTask, work.BeforeResumeJoinTask, work.FinalJoinTask })
                    Assert.True(original!.IsCompletedSuccessfully);
                Assert.True(mode.WorkJoined); Assert.True(mode.Complete); Assert.Null(work.FirstFailure);
                Assert.Null(work.BookkeepingFailure); Assert.False(session.HasConnectionDraft);
                Assert.Equal("native-" + index, preparation.Options.ClientId);
                Assert.Equal(" native-" + index + " ", work.ConnectionValues!.ClientId);
                if (index > 0)
                {
                    Assert.True(preparation.SignOutReturned); Assert.Same(work.RequestTask, preparation.SignOutTask);
                    Assert.True(preparation.SignOutTask!.IsCompletedSuccessfully);
                    Assert.Same(transports[index - 1], preparation.OriginalTransport);
                    Assert.True(preparation.PreviousDisposeReturned); Assert.Equal(1, transports[index - 1].Disposals);
                }
                Assert.Equal(Math.Min(index + 1, 2), session.ConnectionSubmissions.Count);
                Assert.Equal(Math.Min(index + 1, 2), session.ConnectionModes.Count);
                Assert.Equal(index < 2 ? 0 : 1, ConnectionHistoryCount(session));
                Assert.Equal(index < 2 ? 0 : 1, session.ConnectionRetentionScope!.AcknowledgedHistoryCount);
                if (index > 1) Assert.True(originals[index - 2].Action.IsExplicitlyRetired);
                Assert.False(work.Action.IsExplicitlyRetired); Assert.Null(work.RetirementReceipt);
            }
            Assert.True(auth.SignedOut); Assert.Equal(48, transports.Count);
            Assert.All(originals.Take(46), work => { Assert.NotNull(work.RetirementReceipt); Assert.NotNull(work.RetirementPreparation); });
            Assert.Equal(0, transports[^1].Disposals);
        }
        finally { await FinishBoundedConfigureAsync(session, originals); }
    }

    [Fact] public async Task BoundedConfigureCancelKeepsOriginalIgnoringPreservationUntilItsActualReturn()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var transports = new List<PreparationTransport>();
        var session = BoundedConfigureSession(auth, clock, transports);
        var preservation = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.PreserveDraftsAsync = _ => { entered.TrySetResult(); return preservation.Task; };
        var original = session.ConfigureCommand.ExecuteAsync(null);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var work = Assert.Single(session.ConnectionSubmissions);
            Assert.Same(preservation.Task, work.PreservationTask); Assert.Same(original, work.ProducerTask);
            Assert.False(work.BodyTask!.IsCompleted); Assert.False(original.IsCompleted);
            session.CancelPendingCommand.Execute(null); await session.ConfigureCommand.ExecuteAsync(null);
            Assert.Single(session.ConnectionSubmissions); Assert.True(session.IsBusy); Assert.Empty(transports);
            Assert.False(work.Action.IsExplicitlyRetired);
            preservation.TrySetResult(); await original;
            Assert.IsAssignableFrom<OperationCanceledException>(work.FirstFailure);
            Assert.Null(work.ConnectionPreparation); Assert.False(work.ReturnObserved);
            session.PreserveDraftsAsync = null;
            for (var index = 0; index < 20; index++)
            { session.ClientId = "after-cancel-" + index; await session.ConfigureCommand.ExecuteAsync(null); }
            Assert.Contains(session.ConnectionSubmissions, row => ReferenceEquals(row, work));
            Assert.False(work.Action.IsExplicitlyRetired); Assert.Null(work.RetirementReceipt);
        }
        finally { preservation.TrySetResult(); await original; await FinishBoundedConfigureAsync(session); }
    }

    [Fact] public async Task BoundedConfigureQuiesceKeepsActualChildAndFullProducerThroughPendingOriginalJoin()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var transports = new List<PreparationTransport>();
        var session = BoundedConfigureSession(auth, clock, transports);
        var child = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var receiver = new object();
        void Quiescing(CloudSessionViewModel.ConnectionModeOperation mode)
        { mode.RetainChild(receiver, child.Task); entered.TrySetResult(); }
        session.ConnectionWorkQuiescing += Quiescing;
        var actual = session.ConfigureCommand.ExecuteAsync(null);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var work = Assert.Single(session.ConnectionSubmissions); var mode = work.ConnectionMode!;
            var originalChild = Assert.Single(mode.Children); Assert.Same(receiver, originalChild.Receiver);
            Assert.Same(child.Task, originalChild.Actual); Assert.False(originalChild.Joined);
            Assert.False(work.QuiesceTask!.IsCompleted); Assert.False(work.BodyTask!.IsCompleted); Assert.False(actual.IsCompleted);
            Assert.Same(actual, work.CommandTask); Assert.Same(actual, work.Action.ActualFullTask);
            session.CancelPendingCommand.Execute(null); Assert.True(session.IsBusy); Assert.False(actual.IsCompleted);
            Assert.False(work.Action.IsExplicitlyRetired); Assert.False(work.ConnectionPreparation!.Published);
            child.TrySetResult(); await actual;
            Assert.True(originalChild.Joined); Assert.True(originalChild.Returned); Assert.Same(child.Task, originalChild.Actual);
            Assert.IsAssignableFrom<OperationCanceledException>(work.FirstFailure); Assert.False(work.ReturnObserved);
            Assert.True(work.ConnectionPreparation!.CandidateCleanupReturned);
        }
        finally
        { session.ConnectionWorkQuiescing -= Quiescing; child.TrySetResult(); await actual; await FinishBoundedConfigureAsync(session); }
    }

    [Theory]
    [InlineData("none")]
    [InlineData("raw")]
    [InlineData("raw-aba")]
    [InlineData("feedback")]
    [InlineData("feedback-aba")]
    [InlineData("discard")]
    public async Task BoundedConfigureFullQuotaKeepsRawAndCannotOverwriteAReentrantNewerInput(string change)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var transports = new List<PreparationTransport>();
        var session = BoundedConfigureSession(auth, clock, transports);
        PropertyChangingEventHandler? observer = null;
        try
        {
            for (var index = 0; index < 16; index++)
            { session.Gateway = "not-a-gateway-" + index; await session.ConfigureCommand.ExecuteAsync(null); }
            var held = session.ConnectionSubmissions.ToArray();
            Assert.Equal(16, held.Length); Assert.All(held, work => Assert.NotNull(work.FirstFailure));
            Assert.Empty(transports); session.Gateway = "https://gateway.example/"; session.ClientId = "new live draft";
            var rawClientId = session.ClientId; var message = session.Message;
            var fired = false;
            observer = (_, args) =>
            {
                if (args.PropertyName != nameof(CloudSessionViewModel.Message) || fired) return;
                fired = true;
                switch (change)
                {
                    case "raw": session.ClientId = "callback draft"; break;
                    case "raw-aba": session.ClientId = "callback draft"; session.ClientId = rawClientId; break;
                    case "feedback": session.Message = "newer feedback"; break;
                    case "feedback-aba": session.Message = "newer feedback"; session.Message = message; break;
                    case "discard": session.DiscardConnectionCommand.Execute(null); break;
                }
            };
            session.PropertyChanging += observer;
            await session.ConfigureCommand.ExecuteAsync(null);
            session.PropertyChanging -= observer; observer = null;
            Assert.True(fired); Assert.Equal(16, session.ConnectionSubmissions.Count); Assert.Empty(transports);
            Assert.All(held, work => { Assert.False(work.Action.IsExplicitlyRetired); Assert.Null(work.RetirementReceipt); });
            Assert.Equal(change switch { "raw" => "callback draft", "discard" => "", _ => rawClientId }, session.ClientId);
            Assert.Equal(change switch { "none" => AppText.Get("ui.connection.form.custody.full"), "feedback" => "newer feedback",
                "discard" => AppText.Get("ui.departure.connection.discarded"), _ => message }, session.Message);
            // Full Configure custody must not become authority to block the existing local-only cleanup action.
            await session.DisconnectCommand.ExecuteAsync(null);
            Assert.True(session.IsLocalOnly); Assert.Null(session.Client); Assert.False(session.AcceptsConnectedWork);
            Assert.True(session.LastConnectionMode!.Complete); Assert.True(session.LastConnectionMode.AccountClearReturned);
            Assert.Equal(16, session.ConnectionSubmissions.Count); Assert.Empty(transports);
        }
        finally
        { if (observer is not null) session.PropertyChanging -= observer; await FinishBoundedConfigureAsync(session); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BoundedConfigureActualOuterAndNestedDiscardBorrowMustReturnBeforeOldCleanCut(bool nested)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var transports = new List<PreparationTransport>();
        var session = BoundedConfigureSession(auth, clock, transports); Task? callbackCommand = null;
        PropertyChangedEventHandler? observer = null;
        try
        {
            await session.ConfigureCommand.ExecuteAsync(null); session.ClientId = "second";
            await session.ConfigureCommand.ExecuteAsync(null); var first = session.ConnectionSubmissions[0];
            session.ClientId = "discard this"; var depth = 0; var fired = false;
            observer = (_, args) =>
            {
                if (args.PropertyName != nameof(CloudSessionViewModel.ClientId) || fired) return;
                if (nested && depth == 0) { depth++; session.DiscardConnectionCommand.Execute(null); depth--; return; }
                fired = true; callbackCommand = session.ConfigureCommand.ExecuteAsync(null);
                Assert.Contains(session.ConnectionSubmissions, row => ReferenceEquals(row, first));
                Assert.False(first.Action.IsExplicitlyRetired); Assert.Null(first.RetirementReceipt);
            };
            session.PropertyChanged += observer;
            session.DiscardConnectionCommand.Execute(null); session.PropertyChanged -= observer; observer = null;
            Assert.True(fired); Assert.NotNull(callbackCommand); await callbackCommand;
            Assert.False(first.Action.IsExplicitlyRetired);
            session.ClientId = "after-discard-return"; await session.ConfigureCommand.ExecuteAsync(null);
            Assert.True(first.Action.IsExplicitlyRetired); Assert.NotNull(first.RetirementReceipt);
        }
        finally
        { if (observer is not null) session.PropertyChanged -= observer; if (callbackCommand is not null) await callbackCommand; await FinishBoundedConfigureAsync(session); }
    }

    [Fact] public async Task BoundedConfigureFailedPreviousDisposalKeepsPublishedTupleButNoFileAcknowledgementOrRetirement()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var transports = new List<PreparationTransport>();
        var session = BoundedConfigureSession(auth, clock, transports); PreparationTransport? old = null;
        try
        {
            await session.ConfigureCommand.ExecuteAsync(null); var first = session.ConnectionSubmissions.Last();
            var settings = File.ReadAllBytes(BoundedConfigurePath); var original = new InvalidOperationException("original old transport disposal");
            old = transports[0]; old.DisposeFailure = original; session.ClientId = "replacement";
            await session.ConfigureCommand.ExecuteAsync(null); var failed = session.ConnectionSubmissions.Last();
            var preparation = failed.ConnectionPreparation!;
            Assert.Same(original, failed.FirstFailure); Assert.Same(original, preparation.FirstFailure);
            Assert.Same(old, preparation.FirstFailureReceiver); Assert.True(preparation.Published);
            Assert.True(preparation.PreviousDisposeEntered); Assert.False(preparation.PreviousDisposeReturned);
            Assert.Same(preparation.PreparedClient, session.Client); Assert.True(session.IsConfigured);
            Assert.Null(preparation.SettingsWriteTask); Assert.False(preparation.SettingsMoveEntered);
            Assert.False(failed.ReturnObserved); Assert.Null(failed.DomainAcknowledgement);
            Assert.Equal(settings, File.ReadAllBytes(BoundedConfigurePath)); Assert.True(session.HasConnectionDraft);
            for (var index = 0; index < 24; index++)
            { session.ClientId = "separate-intent-" + index; await session.ConfigureCommand.ExecuteAsync(null); }
            Assert.Equal(1, old.Disposals); Assert.False(failed.Action.IsExplicitlyRetired);
            Assert.Same(first.ConnectionPreparation!.ReturnedTransport, preparation.OriginalTransport);
            Assert.Same(first.ReturnedValue, failed.OriginalOptions); // Failed original retains its own old tuple even if a clean sibling retires.
            Assert.Contains(session.ConnectionSubmissions, work => ReferenceEquals(work, failed));
            Assert.Null(failed.RetirementReceipt); Assert.True(preparation.Published);
        }
        finally
        {
            await FinishBoundedConfigureAsync(session);
            // Test-owned managed transport teardown only, never an App retry or outcome correction.
            if (old is not null) { old.DisposeFailure = null; old.Dispose(); }
        }
    }

    [Fact] public async Task BoundedConfigureCannotCertifyAnOriginalFullTaskWhileItsBusyReleaseCallbackIsStillEntered()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var transports = new List<PreparationTransport>();
        var session = BoundedConfigureSession(auth, clock, transports); Task? callbackCommand = null;
        PropertyChangedEventHandler? observer = null;
        try
        {
            await session.ConfigureCommand.ExecuteAsync(null); session.ClientId = "second";
            await session.ConfigureCommand.ExecuteAsync(null); var fired = false;
            observer = (_, args) =>
            {
                if (args.PropertyName != nameof(CloudSessionViewModel.IsBusy) || session.IsBusy || fired) return;
                fired = true; var original = session.ConnectionSubmissions.Last();
                Assert.True(original.ConnectionMode!.Complete); Assert.False(original.ProducerTask?.IsCompleted ?? false);
                session.ClientId = "from actual full postlude"; callbackCommand = session.ConfigureCommand.ExecuteAsync(null);
                Assert.Contains(session.ConnectionSubmissions, work => ReferenceEquals(work, original));
                Assert.False(original.Action.IsExplicitlyRetired); Assert.Null(original.RetirementReceipt);
            };
            session.PropertyChanged += observer; session.ClientId = "third";
            var third = session.ConfigureCommand.ExecuteAsync(null); await third;
            session.PropertyChanged -= observer; observer = null;
            Assert.True(fired); Assert.NotNull(callbackCommand); await callbackCommand;
        }
        finally
        { if (observer is not null) session.PropertyChanged -= observer; if (callbackCommand is not null) await callbackCommand; await FinishBoundedConfigureAsync(session); }
    }

    [Fact] public async Task OwnedConnectionCapacityNoticeRejectsBookkeepingOnlyStampReplacement()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var transports = new List<PreparationTransport>();
        var session = BoundedConfigureSession(auth, clock, transports); var fired = false;
        PropertyChangingEventHandler? observer = null;
        try
        {
            for (var index = 0; index < 16; index++)
            { session.Gateway = "invalid-" + index; await session.ConfigureCommand.ExecuteAsync(null); }
            var original = session.ConnectionSubmissions[0]; var first = original.FirstFailure;
            session.Gateway = "https://gateway.example/"; session.Message = "Keep the original feedback";
            observer = (_, args) =>
            {
                if (args.PropertyName != nameof(CloudSessionViewModel.Message) || fired) return;
                fired = true; var before = ConnectionStamp(session);
                // This actual test-owned notice failure adds bookkeeping to an already held
                // original; it supplies no service outcome, Task return, ACK or capacity refund.
                original.RecordFailure(new IOException("Later original notice bookkeeping"), session);
                var after = ConnectionStamp(session);
                Assert.Equal(before.InputVersion, after.InputVersion); Assert.NotSame(before, after);
            };
            session.PropertyChanging += observer; await session.ConfigureCommand.ExecuteAsync(null);
            Assert.True(fired); Assert.Equal("Keep the original feedback", session.Message);
            Assert.Same(first, original.FirstFailure); Assert.Equal(16, session.ConnectionSubmissions.Count);
            Assert.Empty(transports); Assert.False(original.Action.IsExplicitlyRetired); Assert.Null(original.RetirementReceipt);
        }
        finally
        { if (observer is not null) session.PropertyChanging -= observer; await FinishBoundedConfigureAsync(session); }
    }

    private string BoundedConfigurePath => Path.Combine(_directory, "bounded-configure.json");
    private CloudSessionViewModel BoundedConfigureSession(Authorization auth, Clock clock, List<PreparationTransport> transports)
    {
        return WithConnectionFields(new CloudSessionViewModel(auth, BoundedConfigurePath, uri =>
        { var actual = new PreparationTransport { BaseAddress = uri }; transports.Add(actual); return actual; }, clock));
    }
    private static async Task FinishBoundedConfigureAsync(CloudSessionViewModel session,
        IEnumerable<CloudSessionViewModel.CloudFormSubmission<ConnectionRawForm>>? prior = null)
    {
        var unexpected = new List<Exception>(); var seen = new HashSet<Task>(ReferenceEqualityComparer.Instance);
        var work = (prior ?? []).Concat(session.ConnectionSubmissions).Distinct().ToArray();
        var expected = work.SelectMany(row => row.ConnectionPreparation?.Failures.Select(failure => failure.Error)
                ?? Enumerable.Empty<Exception>()).Concat(work.SelectMany(row => row.ConnectionMode?.Failures.Select(failure => failure.Error)
                ?? Enumerable.Empty<Exception>())).Concat(work.Where(row => row.FirstFailure is not null).Select(row => row.FirstFailure!))
            .ToHashSet(ReferenceEqualityComparer.Instance);
        bool Expected(Exception error) => expected.Contains(error) || error is AggregateException aggregate && aggregate.InnerExceptions.All(Expected);
        async Task Join(Task? actual)
        {
            if (actual is null || !seen.Add(actual)) return;
            try { await actual; } catch (Exception error) { if (!Expected(error)) unexpected.Add(error); }
        }
        foreach (var row in work)
        {
            foreach (var actual in new[] { row.CommandTask, row.ProducerTask, row.BodyTask, row.PreservationTask,
                row.RequestTask, row.QuiesceTask, row.AfterClearJoinTask, row.BeforeResumeJoinTask, row.FinalJoinTask,
                row.ConnectionPreparation?.SettingsWriteTask, row.ConnectionMode?.InitialPreservationTask, row.ConnectionMode?.FinalPreservationTask })
                await Join(actual);
            if (row.ConnectionMode is { } mode) foreach (var child in mode.Children) await Join(child.Actual);
        }
        try { session.Dispose(); } catch (Exception error) { if (!Expected(error)) unexpected.Add(error); }
        if (unexpected.Count != 0) throw new AggregateException(unexpected);
    }
}
