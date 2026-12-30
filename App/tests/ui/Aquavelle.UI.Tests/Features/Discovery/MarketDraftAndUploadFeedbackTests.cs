// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Discovery;
using Aquavelle.UI.Localization;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;

namespace Aquavelle.UI.Tests.Features.Connected;

public sealed partial class CloudSessionTests
{
    [AvaloniaFact]
    public async Task R1243_MarketSave_KnownSuccess_LostResponseConfirmationUnavailable_And_PriceValidationPreserveRawDraft()
    {
        var clock = new Clock();
        var http = new Gateway();
        using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session);
        using var market = MarketEditor(session, review);

        R1130FillMarket(market);
        market.Eligibility = new(Guid.NewGuid(), 1, "eligible", "Prior policy", "p1", "1", [], [], []);

        // 1. Direct invalid price input sets typed inline price validation while keeping raw PriceText untouched.
        var requests = 0;
        http.Route = (_, _) => { requests++; return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)); };
        market.PriceText = "not-a-decimal";
        await market.SaveDraftCommand.ExecuteAsync(null);
        Assert.Equal(0, requests);
        Assert.Equal("not-a-decimal", market.PriceText);
        Assert.True(market.HasMarketPriceValidation);
        Assert.Equal(AppText.Get("ui.enter.a.price.using.your.selected.regional.number.format"), market.MarketPriceValidationMessage);
        Assert.False(market.HasMarketSaveUnconfirmed);

        // Editing PriceText clears inline price error.
        market.PriceText = "250";
        Assert.False(market.HasMarketPriceValidation);

        // 2. Lost network response after dispatch surfaces confirmation-unavailable without auto-resending or fabricating baseline.
        http.Route = (req, _) =>
        {
            if (!req.RequestUri!.AbsolutePath.EndsWith("/listings", StringComparison.Ordinal))
                return null;
            requests++;
            return Task.FromException<HttpResponseMessage>(new HttpRequestException("Connection lost after send"));
        };
        await market.SaveDraftCommand.ExecuteAsync(null);
        Assert.Equal(1, requests);
        Assert.True(market.HasMarketSaveUnconfirmed);
        Assert.Equal(AppText.Get("ui.market.save.confirmation.unavailable"), market.MarketSaveFeedback);
        Assert.Null(market.MarketSavedRevisionAwaitingReview);
        Assert.Null(market.Listing);

        // 3. Explicit retry succeeds: clears unconfirmed flag, resets prior Eligibility, and surfaces saved revision awaiting review (outside ActionReview).
        var savedId = Guid.NewGuid();
        http.Route = (req, _) =>
        {
            if (!req.RequestUri!.AbsolutePath.EndsWith("/listings", StringComparison.Ordinal))
                return null;
            requests++;
            return R1130MarketSavedResponseAsync(req, session.CurrentProfile!.Id, createdId: savedId);
        };
        await market.SaveDraftCommand.ExecuteAsync(null);
        Assert.Equal(2, requests);
        Assert.False(market.HasMarketSaveUnconfirmed);
        Assert.Null(market.Eligibility);
        Assert.Equal(1L, market.MarketSavedRevisionAwaitingReview);
        Assert.True(market.HasMarketSavedRevisionAwaitingReview);
        Assert.Equal(AppText.Format("ui.market.save.awaiting.review.0", 1L), market.MarketSaveFeedback);
        Assert.False(review.IsOpen);
    }

    [AvaloniaFact]
    public async Task R1243_MarketUploadProof_LostResponseConfirmationUnavailable_And_SuccessPreserveReturnedMediaAndInlineUtcValidation()
    {
        var clock = new Clock();
        var http = new Gateway();
        using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session);

        var stream = new MemoryStream([1, 2, 3]);
        var files = new Workspace.SelectedStorageInputLifetimeTests.InputFiles(
            new("proof.pdf", "application/pdf", stream, new Workspace.SelectedStorageInputLifetimeTests.InputOwner([])));
        using var market = new DiscoveryViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "r1243-upload.json")), true, files);
        market.NewDraft();
        await ReviewUploadForFixtureAsync(market, http);

        var priorMedia = new MediaDto { Id = Guid.NewGuid(), Status = "ready", ContentType = "application/pdf", FileName = "prior.pdf" };
        market.UploadedProof = priorMedia;

        // 1. Transport loss during UploadMediaAsync marks confirmation unavailable & retains prior UploadedProof without synthesizing a fake ID.
        http.Route = (req, _) => req.RequestUri!.AbsolutePath.EndsWith("/media", StringComparison.Ordinal)
            ? Task.FromException<HttpResponseMessage>(new HttpRequestException("Timed out reading media receipt"))
            : null;
        await market.UploadProofCommand.ExecuteAsync(null);
        Assert.True(market.HasMarketProofUploadUnconfirmed);
        Assert.Equal(AppText.Get("ui.market.proof.upload.confirmation.unavailable"), market.MarketProofUploadFeedback);
        Assert.Same(priorMedia, market.UploadedProof);

        // 2. Explicit successful retry uploads proof and surfaces real returned MediaId & FileName.
        var uploaded = new MediaDto { Id = Guid.NewGuid(), Status = "ready", ContentType = "application/pdf", FileName = "proof.pdf" };
        files.Selected = new("proof.pdf", "application/pdf", new MemoryStream([1, 2, 3]), new Workspace.SelectedStorageInputLifetimeTests.InputOwner([]));
        http.Route = (req, _) => req.RequestUri!.AbsolutePath.EndsWith("/media", StringComparison.Ordinal)
            ? Task.FromResult(PresentationJson(uploaded, PlatformJsonContext.Default.MediaDto))
            : null;
        await market.UploadProofCommand.ExecuteAsync(null);
        Assert.False(market.HasMarketProofUploadUnconfirmed);
        Assert.NotNull(market.UploadedProof);
        Assert.Equal(uploaded.Id, market.UploadedProof!.Id);
        Assert.Equal(AppText.Format("ui.market.proof.uploaded.id.0", uploaded.Id.ToString("D"), "proof.pdf"), market.MarketProofUploadFeedback);

        // 3. Direct invalid UTC input exposes inline UTC parser error without modifying raw ProofObservedUtc or UploadedProof.
        market.Eligibility = new(Guid.NewGuid(), 1, "evidence-required", "Need proof", "p1", "1", ["cert"], [], []);
        market.ProofKind = "cert";
        market.ProofDescription = "Lab test report";
        market.ProofObservedUtc = "not-utc-timestamp";
        market.AddListingProofCommand.Execute(null);
        Assert.True(market.HasMarketProofUtcValidation);
        Assert.Equal(AppText.Get("ui.market.proof.utc.required"), market.MarketProofUtcValidationMessage);
        Assert.Equal("not-utc-timestamp", market.ProofObservedUtc);
        Assert.Equal(uploaded.Id, market.UploadedProof!.Id);

        market.ProofObservedUtc = "2026-10-04T12:00:00Z";
        Assert.False(market.HasMarketProofUtcValidation);
    }

    [AvaloniaTheory]
    [InlineData(390)]
    [InlineData(1000)]
    public async Task R1243_DiscoveryView_BindsLiveMarketFeedbackVisibilityTextAndButtonWrappingAcrossWidths(double width)
    {
        var clock = new Clock();
        var http = new Gateway();
        using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var review = new ActionReviewViewModel(session);
        var files = new Workspace.SelectedStorageInputLifetimeTests.InputFiles(
            new("proof.pdf", "application/pdf", new MemoryStream([1, 2, 3]), new Workspace.SelectedStorageInputLifetimeTests.InputOwner([])));
        using var market = new DiscoveryViewModel(session, review, new AppLocaleService(Path.Combine(_directory, $"r1243-view-{width}.json")), true, files);

        var view = new DiscoveryView { DataContext = market };
        var window = new Window { Width = width, Height = 900, Content = new ScrollViewer { Content = view } };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();

            foreach (var buttonName in new[] { "EditSelectedAction", "PreparePublicationAction", "DiscardDraftAction", "LoadEnquiriesAction", "PrepareReplyAction" })
            {
                var button = view.FindControl<Button>(buttonName);
                Assert.NotNull(button);
                var label = Assert.IsType<AccessText>(button.Content);
                Assert.Equal(TextWrapping.Wrap, label.TextWrapping);
            }

            var priceValidation = Assert.IsAssignableFrom<TextBlock>(view.FindControl<TextBlock>("MarketPriceValidationText"));
            var uploadFeedback = Assert.IsAssignableFrom<TextBlock>(view.FindControl<TextBlock>("MarketProofUploadFeedbackText"));
            var utcValidation = Assert.IsAssignableFrom<TextBlock>(view.FindControl<TextBlock>("MarketProofUtcValidationText"));
            var saveFeedback = Assert.IsAssignableFrom<TextBlock>(view.FindControl<TextBlock>("MarketSaveFeedbackText"));
            var savedRevision = Assert.IsAssignableFrom<TextBlock>(view.FindControl<TextBlock>("MarketSavedRevisionTextBlock"));

            Assert.False(priceValidation.IsVisible);
            Assert.False(uploadFeedback.IsVisible);
            Assert.False(utcValidation.IsVisible);
            Assert.False(saveFeedback.IsVisible);
            Assert.False(savedRevision.IsVisible);

            var proofExpander = view.GetLogicalDescendants().OfType<Expander>()
                .Single(expander => string.Equals(AutomationProperties.GetName(expander), AppText.Get("ui.market.editor.private.proof"), StringComparison.Ordinal));
            proofExpander.IsExpanded = true;
            Dispatcher.UIThread.RunJobs();

            // 1. Live price validation text & visibility
            R1130FillMarket(market);
            market.PriceText = "not-a-decimal";
            await market.SaveDraftCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();

            var expectedPriceError = AppText.Get("ui.enter.a.price.using.your.selected.regional.number.format");
            Assert.True(priceValidation.IsVisible);
            Assert.True(priceValidation.IsEffectivelyVisible);
            Assert.Equal(expectedPriceError, priceValidation.Text);
            Assert.True(saveFeedback.IsVisible);
            Assert.True(saveFeedback.IsEffectivelyVisible);
            Assert.Equal(expectedPriceError, saveFeedback.Text);

            market.PriceText = "250";
            Dispatcher.UIThread.RunJobs();
            Assert.False(priceValidation.IsVisible);

            // 2. Live proof upload feedback text & visibility
            await ReviewUploadForFixtureAsync(market, http);
            http.Route = (req, _) => req.RequestUri!.AbsolutePath.EndsWith("/media", StringComparison.Ordinal)
                ? Task.FromException<HttpResponseMessage>(new HttpRequestException("Timed out reading media receipt"))
                : null;
            await market.UploadProofCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();
            Assert.True(uploadFeedback.IsVisible);
            Assert.True(uploadFeedback.IsEffectivelyVisible);
            Assert.Equal(AppText.Get("ui.market.proof.upload.confirmation.unavailable"), uploadFeedback.Text);

            var uploaded = new MediaDto { Id = Guid.NewGuid(), Status = "ready", ContentType = "application/pdf", FileName = "proof.pdf" };
            files.Selected = new("proof.pdf", "application/pdf", new MemoryStream([1, 2, 3]), new Workspace.SelectedStorageInputLifetimeTests.InputOwner([]));
            http.Route = (req, _) => req.RequestUri!.AbsolutePath.EndsWith("/media", StringComparison.Ordinal)
                ? Task.FromResult(PresentationJson(uploaded, PlatformJsonContext.Default.MediaDto))
                : null;
            await market.UploadProofCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();
            Assert.True(uploadFeedback.IsVisible);
            Assert.True(uploadFeedback.IsEffectivelyVisible);
            Assert.Equal(AppText.Format("ui.market.proof.uploaded.id.0", uploaded.Id.ToString("D"), "proof.pdf"), uploadFeedback.Text);

            // 3. Live UTC validation text & visibility
            market.Eligibility = new(Guid.NewGuid(), 1, "evidence-required", "Need proof", "p1", "1", ["cert"], [], []);
            market.ProofKind = "cert";
            market.ProofDescription = "Lab test report";
            market.ProofObservedUtc = "not-utc-timestamp";
            market.AddListingProofCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            Assert.True(utcValidation.IsVisible);
            Assert.True(utcValidation.IsEffectivelyVisible);
            Assert.Equal(AppText.Get("ui.market.proof.utc.required"), utcValidation.Text);

            market.ProofObservedUtc = "2026-10-04T12:00:00Z";
            Dispatcher.UIThread.RunJobs();
            Assert.False(utcValidation.IsVisible);

            // 4. Live save feedback & saved revision awaiting review text & visibility
            var savedId = Guid.NewGuid();
            http.Route = (req, _) => req.RequestUri!.AbsolutePath.EndsWith("/listings", StringComparison.Ordinal)
                ? R1130MarketSavedResponseAsync(req, session.CurrentProfile!.Id, createdId: savedId)
                : null;
            await market.SaveDraftCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();

            var expectedSavedMessage = AppText.Format("ui.market.save.awaiting.review.0", 1L);
            Assert.True(saveFeedback.IsVisible);
            Assert.True(saveFeedback.IsEffectivelyVisible);
            Assert.Equal(expectedSavedMessage, saveFeedback.Text);
            Assert.True(savedRevision.IsVisible);
            Assert.True(savedRevision.IsEffectivelyVisible);
            Assert.Equal(expectedSavedMessage, savedRevision.Text);
        }
        finally
        {
            window.Close();
            view.DataContext = null;
        }
    }

    [AvaloniaFact]
    public async Task R1243_MarketBackAction_PreservesRawEdits_Validation_ProofMedia_AndPendingUploadWithoutAutoSaving()
    {
        var clock = new Clock();
        var http = new Gateway();
        using var session = await CreateAsync(new Authorization(clock), clock, http);
        GrantConnectedReadPolicies(session);
        var uploadEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var uploadRelease = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var attachments = new MarketTestFiles(new ChosenAttachment("proof.png", "image/png", new MemoryStream([1, 2, 3, 4], writable: false)));
        using var main = await DepartureMainAsync(session, new DeparturePreferences(), attachments: attachments);
        var market = main.Workspace!.Market;
        var saveRequests = 0;
        var recipient = new MediaUploadRecipientDto(1, "service-filesystem", null, null, "local-filesystem", "tcp://127.0.0.1:3310", "tcp-plaintext", "service-local-ffmpeg-ffprobe", new string('a', 64));
        http.Route = (request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/media/upload-recipients", StringComparison.Ordinal))
                return Task.FromResult(JsonContentResponse(new MediaUploadAvailabilityDto(true, "available", recipient), PlatformJsonContext.Default.MediaUploadAvailabilityDto));
            if (request.RequestUri.AbsolutePath.EndsWith("/media", StringComparison.Ordinal))
            {
                uploadEntered.TrySetResult();
                return uploadRelease.Task;
            }
            if (request.RequestUri.AbsolutePath.Contains("/listings", StringComparison.Ordinal))
                saveRequests++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        };

        Task? pendingUpload = null;
        var view = new DiscoveryView { DataContext = market };
        var window = new Window { Width = 900, Height = 800, Content = view };
        try
        {
            Assert.True(main.Navigate("market"));
            await market.RefreshMediaUploadRecipientsCommand.ExecuteAsync(null);
            market.MediaUploadDisclosureAccepted = true;
            market.NewDraft();
            market.Name = "Unsaved paddy seed";
            market.Description = "Keep edits across Back";
            market.PriceText = "not-a-number";
            await market.SaveDraftCommand.ExecuteAsync(null);
            Assert.True(market.HasMarketPriceValidation);
            Assert.Equal(0, saveRequests);
            var proofMedia = new MediaDto { Id = Guid.NewGuid(), FileName = "existing-proof.png", Status = "ready" };
            market.UploadedProof = proofMedia;

            window.Show();
            Dispatcher.UIThread.RunJobs();
            var backButton = view.FindControl<Button>("BackAction")!;
            var resumeButton = view.FindControl<Button>("ResumeDraftAction")!;
            Assert.False(resumeButton.IsVisible);

            pendingUpload = market.UploadProofCommand.ExecuteAsync(null);
            await uploadEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.True(market.HasPendingUploadWork);

            new ButtonAutomationPeer(backButton).Invoke();
            Dispatcher.UIThread.RunJobs();
            Assert.False(market.IsEditing);
            Assert.True(market.HasPreservedUnsavedDraft);
            Assert.True(market.HasDraft);
            Assert.True(resumeButton.IsVisible);
            Assert.Equal(AppText.Get("ui.market.draft.preserved.on.back"), market.Status);
            Assert.Equal("Unsaved paddy seed", market.Name);
            Assert.Equal("not-a-number", market.PriceText);
            Assert.True(market.HasMarketPriceValidation);
            Assert.Same(proofMedia, market.UploadedProof);
            Assert.True(market.HasPendingUploadWork);
            Assert.Equal(0, saveRequests);

            new ButtonAutomationPeer(backButton).Invoke();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("home", main.SelectedModule!.Id);
            Assert.True(market.HasPreservedUnsavedDraft);
            Assert.Equal("Unsaved paddy seed", market.Name);
            Assert.True(market.HasPendingUploadWork);
            Assert.Equal(0, saveRequests);

            Assert.True(main.Navigate("market"));
            new ButtonAutomationPeer(resumeButton).Invoke();
            Dispatcher.UIThread.RunJobs();
            Assert.True(market.IsEditing);
            Assert.False(market.HasPreservedUnsavedDraft);
            Assert.Equal("Unsaved paddy seed", market.Name);
            Assert.Same(proofMedia, market.UploadedProof);

            uploadRelease.TrySetResult(JsonContentResponse(new MediaDto { Id = Guid.NewGuid(), FileName = "proof.png", Status = "ready" }, PlatformJsonContext.Default.MediaDto));
            await pendingUpload;
            Assert.False(market.HasPendingUploadWork);
            Assert.Equal(0, saveRequests);
        }
        finally
        {
            uploadRelease.TrySetResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
            if (pendingUpload is not null)
            {
                try { await pendingUpload; } catch { }
            }
            window.Close();
            view.DataContext = null;
        }
    }

    [AvaloniaFact]
    public async Task R1243_MainViewModel_TryResolveDeparture_HoldsOnPendingMarketUploadOrSuspendedDraft_WithoutAutoSaving()
    {
        var clock = new Clock();
        var http = new Gateway();
        using var session = await CreateAsync(new Authorization(clock), clock, http);
        GrantConnectedReadPolicies(session);
        var uploadEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var uploadRelease = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var attachments = new MarketTestFiles(new ChosenAttachment("permit.png", "image/png", new MemoryStream([5, 6, 7], writable: false)));
        using var main = await DepartureMainAsync(session, new DeparturePreferences(), attachments: attachments);
        var market = main.Workspace!.Market;
        var saves = 0;
        var recipient = new MediaUploadRecipientDto(1, "service-filesystem", null, null, "local-filesystem", "tcp://127.0.0.1:3310", "tcp-plaintext", "service-local-ffmpeg-ffprobe", new string('a', 64));
        http.Route = (request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/media/upload-recipients", StringComparison.Ordinal))
                return Task.FromResult(JsonContentResponse(new MediaUploadAvailabilityDto(true, "available", recipient), PlatformJsonContext.Default.MediaUploadAvailabilityDto));
            if (request.RequestUri.AbsolutePath.EndsWith("/media", StringComparison.Ordinal))
            {
                uploadEntered.TrySetResult();
                return uploadRelease.Task;
            }
            if (request.RequestUri.AbsolutePath.Contains("/listings", StringComparison.Ordinal))
                saves++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        };

        Assert.True(main.Navigate("home"));
        Assert.True(main.TryResolveDeparture());

        await market.RefreshMediaUploadRecipientsCommand.ExecuteAsync(null);
        market.MediaUploadDisclosureAccepted = true;
        market.NewDraft();
        market.Name = "Stay preserved on departure";
        var uploadTask = market.UploadProofCommand.ExecuteAsync(null);
        try
        {
            await uploadEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.False(main.TryResolveDeparture());
            Assert.Equal("market", main.SelectedModule!.Id);
            Assert.Equal(AppText.Get("ui.departure.wait.discovery"), market.Status);
            Assert.Equal(0, saves);

            uploadRelease.TrySetResult(JsonContentResponse(new MediaDto { Id = Guid.NewGuid(), FileName = "permit.png", Status = "ready" }, PlatformJsonContext.Default.MediaDto));
            await uploadTask;
            market.BackCommand.Execute(null);
            Assert.True(main.Navigate("home"));
            Assert.False(main.TryResolveDeparture());
            Assert.Equal("market", main.SelectedModule!.Id);
            Assert.Equal(AppText.Get("ui.departure.discovery"), market.Status);
            Assert.Equal("Stay preserved on departure", market.Name);
            Assert.Equal(0, saves);

            market.DiscardDraftCommand.Execute(null);
            Assert.True(main.TryResolveDeparture());
            Assert.Equal(0, saves);
        }
        finally
        {
            uploadRelease.TrySetResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
            try { await uploadTask; } catch { }
        }
    }

    private static HttpResponseMessage JsonContentResponse<T>(T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(value, type), System.Text.Encoding.UTF8, "application/json")
    };

    private sealed class MarketTestFiles(ChosenAttachment file) : ILocalAttachmentFiles
    {
        public Task<ChosenAttachment?> ChooseAttachmentAsync(CancellationToken ct = default) => Task.FromResult<ChosenAttachment?>(file);
        public Task<LocalAttachmentExportResult> SaveAttachmentAsync(string fileName, Stream completedContent, CancellationToken ct = default)
            => throw new NotSupportedException();
    }
}
