// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Text.Json;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Localization;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;

namespace Aquavelle.UI.Tests.Features.Connected;

// SOURCE ONLY: UNRUN_NOT_PARSED_NOT_COMPILED. Real moderation commands, original
// typed transport and review approval; no operator, native or Server execution.
public sealed partial class CloudSessionTests
{
    [AvaloniaFact]
    public async Task ModerationOwnedCorrectionRemainsApprovableAfterItsPreparationProducerSettles()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var vm = new ModerationViewModel(session, new NoPlayback()) { Review = review };
        var row = ModerationCorrectionLoad(vm); var preparation = ModerationPrepared(row, session); var prepares = 0; var effects = 0; var journals = 0;
        gateway.Route = (request, _) =>
        {
            if (ModerationPreparation(request)) { prepares++; return Task.FromResult(ModerationPreparedReply(preparation)); }
            Assert.Equal(HttpMethod.Post, request.Method); Assert.Equal($"/api/v1/content/actions/{preparation.Id:D}/execute", request.RequestUri!.AbsolutePath);
            effects++; return Task.FromResult(PresentationJson(new ActionReceiptDto { ActionId = preparation.Id, Status = "succeeded", Message = "Known correction review" }, PlatformJsonContext.Default.ActionReceiptDto));
        };
        review.PersistBeforeEffectAsync = _ => { journals++; return Task.CompletedTask; };
        var original = vm.PrepareCorrectionReviewCommand.ExecuteAsync(null); await original;
        Assert.Same(original, vm.LastReviewWork!.ProducerTask); Assert.True(vm.LastReviewWork.ReturnObserved); Assert.False(vm.IsBusy);
        Assert.True(review.CaptureDraft()["presentationGuardRequired"]!.GetValue<bool>()); Assert.True(review.CanApproveCurrentAction);
        var approval = review.ApproveCommand.ExecuteAsync(null); await approval;
        Assert.Equal(1, prepares); Assert.Equal(1, journals); Assert.Equal(1, effects);
        Assert.Same(approval, review.LastApprovalOperation!.ActualFullTask); Assert.Equal("succeeded", review.Receipt!.Status);
    }

    [AvaloniaTheory]
    [InlineData("summary-changing", "reason-aba")] [InlineData("summary-changed", "reason-aba")]
    [InlineData("summary-changing", "selection-aba")] [InlineData("summary-changed", "selection-aba")]
    [InlineData("summary-changing", "review-aba")] [InlineData("summary-changed", "review-aba")]
    [InlineData("summary-changing", "clear")] [InlineData("summary-changed", "clear")]
    [InlineData("summary-changing", "dispose")] [InlineData("summary-changed", "dispose")]
    public async Task ModerationActualCallerChangesInsideReviewPublicationCannotCommitAnApproachableOldReview(string boundary, string change)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var other = new ActionReviewViewModel(session);
        using var vm = new ModerationViewModel(session, new NoPlayback()) { Review = review };
        var row = ModerationCorrectionLoad(vm); var preparation = ModerationPrepared(row, session); var calls = 0;
        gateway.Route = (request, _) => { Assert.True(ModerationPreparation(request)); calls++; return Task.FromResult(ModerationPreparedReply(preparation)); };
        using var hook = new HandoffNotification(review, boundary, () =>
        {
            if (change == "reason-aba") { vm.Reason = "Later reason"; vm.Reason = "Original reason"; }
            else if (change == "selection-aba") { vm.Selected = ModerationRowFor("documents"); vm.Selected = row; vm.Decision = "accepted"; vm.Reason = "Original reason"; }
            else if (change == "review-aba") { vm.Review = other; vm.Review = review; }
            else if (change == "clear") vm.ClearPrivateContext();
            else vm.Dispose();
        });
        var original = vm.PrepareCorrectionReviewCommand.ExecuteAsync(null); await original;
        var work = vm.LastReviewWork!; Assert.True(hook.Fired); Assert.Same(original, work.ProducerTask);
        Assert.True(work.ReturnObserved); Assert.Same(await (Task<PreparedActionDto>)work.SendTask!, work.ReturnedDto);
        Assert.Equal(preparation.Id, Assert.IsType<PreparedActionDto>(work.ReturnedDto).Id); Assert.Null(work.FirstFailure);
        Assert.Equal(1, calls); HandoffClosed(review); Assert.False(other.IsOpen);
        var noResend = review.ApproveCommand.ExecuteAsync(null); await noResend; Assert.Equal(1, calls);
    }

    [AvaloniaFact]
    public async Task ModerationNestedNewReviewKeepsItsOwnExactFrameAndBacking()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var vm = new ModerationViewModel(session, new NoPlayback()) { Review = review };
        var row = ModerationCorrectionLoad(vm); var preparation = ModerationPrepared(row, session); var newer = HandoffPreparation(session, "Newer actual review");
        gateway.Route = (_, _) => Task.FromResult(ModerationPreparedReply(preparation));
        using var hook = new HandoffNotification(review, "summary-changing", () => review.Present("content", newer));
        var original = vm.PrepareCorrectionReviewCommand.ExecuteAsync(null); await original;
        Assert.True(hook.Fired); Assert.True(vm.LastReviewWork!.ReturnObserved); Assert.Null(vm.LastReviewWork.FirstFailure);
        Assert.Equal(newer.Summary, review.Summary); Assert.True(review.CanApproveCurrentAction);
        Assert.False(review.CaptureDraft()["presentationGuardRequired"]!.GetValue<bool>());
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task ModerationLaterInputOrPermissionLossRefusesTheOriginalApprovalBeforeJournal(bool permission)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var vm = new ModerationViewModel(session, new NoPlayback()) { Review = review };
        var row = ModerationCorrectionLoad(vm); var preparation = ModerationPrepared(row, session); var effects = 0; var journals = 0;
        gateway.Route = (request, _) =>
        { if (ModerationPreparation(request)) return Task.FromResult(ModerationPreparedReply(preparation)); effects++; throw new InvalidOperationException("Retired source must not dispatch"); };
        await vm.PrepareCorrectionReviewCommand.ExecuteAsync(null); Assert.True(review.CanApproveCurrentAction);
        review.PersistBeforeEffectAsync = _ => { journals++; return Task.CompletedTask; };
        if (permission) session.Account!.Permissions[0] = "no-review-permission";
        else { vm.Reason = "Later reason"; vm.Reason = "Original reason"; }
        Assert.False(review.CanApproveCurrentAction); var original = review.ApproveCommand.ExecuteAsync(null); await original;
        Assert.Equal(0, journals); Assert.Equal(0, effects); Assert.False(review.LastApprovalOperation!.TransportEntered);
    }

    [AvaloniaFact]
    public async Task ModerationSourceLossDuringOriginalJournalWaitsTheSameRetirementJournalWithoutSending()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var vm = new ModerationViewModel(session, new NoPlayback()) { Review = review };
        var row = ModerationCorrectionLoad(vm); var preparation = ModerationPrepared(row, session); var effects = 0; var journals = 0;
        gateway.Route = (request, _) =>
        { if (ModerationPreparation(request)) return Task.FromResult(ModerationPreparedReply(preparation)); effects++; throw new InvalidOperationException("No effect after source retirement"); };
        await vm.PrepareCorrectionReviewCommand.ExecuteAsync(null);
        var entered = PresentationSignal(); var release = PresentationSignal(); var retiring = PresentationSignal(); var retired = PresentationSignal();
        review.PersistBeforeEffectAsync = _ => { journals++; if (journals == 1) { entered.TrySetResult(); return release.Task; } retiring.TrySetResult(); return retired.Task; };
        Task? original = null; Exception? first = null;
        try
        {
            original = review.ApproveCommand.ExecuteAsync(null); await ModerationWait(entered.Task);
            var work = review.LastApprovalOperation!; Assert.Same(original, work.ActualFullTask); Assert.Same(release.Task, work.JournalTask);
            vm.Reason = "Later raw review reason"; release.TrySetResult(); await ModerationWait(retiring.Task);
            Assert.False(original.IsCompleted); Assert.Same(retired.Task, work.JournalRetirementTask); Assert.Equal(0, effects);
            retired.TrySetResult(); await original; Assert.Equal(2, journals); Assert.False(review.CanApproveCurrentAction);
            Assert.False(review.CaptureDraft()["attempted"]!.GetValue<bool>()); Assert.Equal("Later raw review reason", vm.Reason);
        }
        catch (Exception error) { first = error; }
        finally { release.TrySetResult(); retired.TrySetResult(); await SettleMutation(first, original, () => { }); }
    }

    [AvaloniaFact]
    public async Task ModerationSourceRetirementAfterSendKeepsTheActualNormallyReturnedReceipt()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var vm = new ModerationViewModel(session, new NoPlayback()) { Review = review };
        var row = ModerationCorrectionLoad(vm); var preparation = ModerationPrepared(row, session); var effects = 0;
        var entered = PresentationSignal(); var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var result = new ActionReceiptDto { ActionId = preparation.Id, Status = "succeeded", Message = "Known original correction effect" };
        using var reply = PresentationJson(result, PlatformJsonContext.Default.ActionReceiptDto);
        gateway.Route = (request, _) => { if (ModerationPreparation(request)) return Task.FromResult(ModerationPreparedReply(preparation)); effects++; entered.TrySetResult(); return response.Task; };
        review.PersistBeforeEffectAsync = _ => Task.CompletedTask; await vm.PrepareCorrectionReviewCommand.ExecuteAsync(null);
        Task? original = null; Exception? first = null;
        try
        {
            original = review.ApproveCommand.ExecuteAsync(null); await ModerationWait(entered.Task); var work = review.LastApprovalOperation!;
            vm.Reason = "New raw reason after effect entry"; response.TrySetResult(reply); await original;
            Assert.Equal(1, effects); Assert.Same(original, work.ActualFullTask); Assert.True(work.ResponseReturned); Assert.True(work.ReceiptValidated);
            Assert.Equal(result, review.Receipt); Assert.Same(work.ReturnedReceipt, review.Receipt); Assert.Null(work.FirstFailure);
            Assert.Equal(result.Message, review.Status); Assert.Equal("New raw reason after effect entry", vm.Reason);
            var duplicate = review.ApproveCommand.ExecuteAsync(null); await duplicate; Assert.Equal(1, effects);
        }
        catch (Exception error) { first = error; }
        finally { response.TrySetResult(reply); await SettleMutation(first, original, () => { }); }
    }

    [AvaloniaFact]
    public async Task ModerationRawReviewObserverFailureRetainsPreparationReturnAndExactFirstWithoutAnEffect()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var vm = new ModerationViewModel(session, new NoPlayback()) { Review = review };
        var row = ModerationCorrectionLoad(vm); var preparation = ModerationPrepared(row, session); var calls = 0;
        gateway.Route = (request, _) => { Assert.True(ModerationPreparation(request)); calls++; return Task.FromResult(ModerationPreparedReply(preparation)); };
        var first = new IOException("Original borrowed review Summary failure");
        using var hook = new HandoffNotification(review, "summary-changing", () => throw first);
        var original = vm.PrepareCorrectionReviewCommand.ExecuteAsync(null); await original;
        var work = vm.LastReviewWork!; Assert.True(hook.Fired); Assert.Same(original, work.ProducerTask);
        Assert.True(work.ReturnObserved); Assert.Same(await (Task<PreparedActionDto>)work.SendTask!, work.ReturnedDto);
        Assert.Equal(preparation.Id, Assert.IsType<PreparedActionDto>(work.ReturnedDto).Id); Assert.Same(first, work.FirstFailure);
        Assert.Equal(1, calls); HandoffClosed(review); Assert.Null(review.Receipt);
    }

    [AvaloniaFact]
    public async Task R157_ModerationReportsQueue_RetainsTargetIdsAndInspectsDocumentListingPlaceReadOnly()
    {
        var clock = new Clock();
        var gateway = new Gateway();
        using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session);
        using var vm = new ModerationViewModel(session, new NoPlayback()) { Review = review };
        var docId = Guid.NewGuid();
        var listingId = Guid.NewGuid();
        var placeId = Guid.NewGuid();
        var docReport = new ReportDto(Guid.NewGuid(), Guid.NewGuid(), "document", docId, "misinformation", "Check citations", "open", DateTimeOffset.UtcNow, 2);
        var listingReport = new ReportDto(Guid.NewGuid(), Guid.NewGuid(), "listing", listingId, "prohibited", "Protected species claim", "open", DateTimeOffset.UtcNow, 3);
        var placeReport = new ReportDto(Guid.NewGuid(), Guid.NewGuid(), "place", placeId, "safety", "Captive wildlife concern", "open", DateTimeOffset.UtcNow, 4);

        var inspected = new List<string>();
        gateway.Route = (request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Get && path == "/api/v1/content/moderation/reports")
                return Task.FromResult(ModerationJson(new Page<ReportDto>([docReport, listingReport, placeReport], null, null), PlatformJsonContext.Default.ReportPage));
            if (request.Method == HttpMethod.Get && path == $"/api/v1/content/documents/{docId:D}")
            {
                inspected.Add(path);
                return Task.FromResult(ModerationJson(new ContentDocumentDto { Id = docId, Revision = 9, Status = "published", Title = "Wetland report doc", Body = "Reported doc body" }, PlatformJsonContext.Default.ContentDocumentDto));
            }
            if (request.Method == HttpMethod.Get && path == $"/api/v1/app-services/listings/{listingId:D}")
            {
                inspected.Add(path);
                return Task.FromResult(ModerationJson(new ListingDto { Id = listingId, Revision = 5, Status = "published", Eligibility = "approved", Title = "Seed batch", Description = "Reported listing description" }, PlatformJsonContext.Default.ListingDto));
            }
            if (request.Method == HttpMethod.Get && path == $"/api/v1/app-services/places/{placeId:D}")
            {
                inspected.Add(path);
                return Task.FromResult(ModerationJson(new PlaceDto { Id = placeId, Revision = 7, Status = "published", CurationStatus = "approved", Name = "Estuary reserve", Description = "Reported place description" }, PlatformJsonContext.Default.PlaceDto));
            }
            return null;
        };

        vm.Queue = vm.Queues.Single(q => q.Id == "reports");
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(3, vm.Rows.Count);
        Assert.Equal("document", vm.Rows[0].TargetKind);
        Assert.Equal(docId, vm.Rows[0].TargetId);
        Assert.Equal("listing", vm.Rows[1].TargetKind);
        Assert.Equal(listingId, vm.Rows[1].TargetId);
        Assert.Equal("place", vm.Rows[2].TargetKind);
        Assert.Equal(placeId, vm.Rows[2].TargetId);

        vm.Selected = vm.Rows[0];
        vm.Decision = "restricted";
        vm.Reason = "Verify target facts first";
        Assert.True(vm.IsReport);
        Assert.True(vm.CanLoadReportedTarget);
        await vm.LoadReportedTargetCommand.ExecuteAsync(null);
        Assert.Contains("Wetland report doc", vm.ReportedTargetSummary);
        Assert.Equal("restricted", vm.Decision);
        Assert.Equal("Verify target facts first", vm.Reason);

        vm.Selected = vm.Rows[1];
        Assert.Empty(vm.ReportedTargetSummary);
        await vm.LoadReportedTargetCommand.ExecuteAsync(null);
        Assert.Contains("Seed batch", vm.ReportedTargetSummary);

        vm.Selected = vm.Rows[2];
        await vm.LoadReportedTargetCommand.ExecuteAsync(null);
        Assert.Contains("Estuary reserve", vm.ReportedTargetSummary);
        Assert.Equal(new[]
        {
            $"/api/v1/content/documents/{docId:D}",
            $"/api/v1/app-services/listings/{listingId:D}",
            $"/api/v1/app-services/places/{placeId:D}"
        }, inspected);
    }

    [AvaloniaFact]
    public async Task R157_ModerationReportsQueue_PostTargetAndSelectionABA_NeverFabricateOrMutateView()
    {
        var clock = new Clock();
        var gateway = new Gateway();
        using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session);
        using var vm = new ModerationViewModel(session, new NoPlayback()) { Review = review };
        var docId = Guid.NewGuid();
        var postId = Guid.NewGuid();
        var docRow = new ModerationRow(Guid.NewGuid(), "reports", 1, "document report", "spam\nDetails", "open", ["dismissed", "withdrawn", "restricted"]) { TargetKind = "document", TargetId = docId };
        var postRow = new ModerationRow(Guid.NewGuid(), "reports", 1, "post report", "harassment\nDetails", "open", ["dismissed", "withdrawn", "restricted"]) { TargetKind = "post", TargetId = postId };
        vm.Rows.Add(docRow);
        vm.Rows.Add(postRow);

        var httpCalls = 0;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        gateway.Route = (request, _) =>
        {
            httpCalls++;
            entered.TrySetResult();
            return release.Task;
        };

        vm.Selected = postRow;
        await vm.LoadReportedTargetCommand.ExecuteAsync(null);
        Assert.Equal(0, httpCalls);
        Assert.Contains(postId.ToString("D"), vm.ReportedTargetSummary);

        vm.Selected = docRow;
        var loadTask = vm.LoadReportedTargetCommand.ExecuteAsync(null);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            vm.Selected = postRow;
            vm.Selected = docRow;
            release.TrySetResult(ModerationJson(new ContentDocumentDto { Id = docId, Revision = 4, Status = "published", Title = "Stale returned doc", Body = "Body" }, PlatformJsonContext.Default.ContentDocumentDto));
            await loadTask;
            Assert.Empty(vm.ReportedTargetSummary);

            var view = new ModerationView { DataContext = vm };
            var window = new Window { Width = 1000, Height = 900, Content = view };
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                var button = view.FindControl<Button>("LoadReportedTargetAction");
                Assert.NotNull(button);
                Assert.Same(vm.LoadReportedTargetCommand, button!.Command);
            }
            finally
            {
                window.Close();
                view.DataContext = null;
            }
        }
        finally
        {
            release.TrySetResult(ModerationJson(new ContentDocumentDto { Id = docId, Revision = 4, Status = "published", Title = "Stale returned doc", Body = "Body" }, PlatformJsonContext.Default.ContentDocumentDto));
            await loadTask;
        }
    }

    private static HttpResponseMessage ModerationJson<T>(T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(value, type), System.Text.Encoding.UTF8, "application/json")
    };
}
