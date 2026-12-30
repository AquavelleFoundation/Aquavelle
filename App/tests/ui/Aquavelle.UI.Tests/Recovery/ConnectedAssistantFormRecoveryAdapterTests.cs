// SPDX-License-Identifier: MPL-2.0
using Avalonia.Headless.XUnit;
using System.Net;
using System.Text.Json;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Assistant;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Recovery;
using Innvt.Framework.Abstractions.Recovery;
using Innvt.Framework.Core.Recovery;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Features.Connected;

// Authored synthetic managed receiver/transport cases only. No provider, native operation,
// conditional storage, durable raw recovery, real server effect or retirement is exercised here.
public sealed partial class CloudSessionTests
{
    private ConnectedAssistantViewModel AssistantMemoryEditor(CloudSessionViewModel session, ActionReviewViewModel review) =>
        new(session, review, new AppLocaleService(Path.Combine(_directory, "assistant-raw-" + Guid.NewGuid().ToString("N") + ".json")), new NoFiles());
    private static void AssistantMemoryProvider(ConnectedAssistantViewModel editor) =>
        editor.Provider = new() { Id = "original-provider", DisplayName = "Original", Available = true, SupportsImages = true,
            Hosting = "private", PrivacyStatus = "fixture", Languages = ["en"], ModelId = "model", ModelRevision = "revision",
            Recipients = new(1, new string('a', 64), "https://model.invalid", null, false, false) };
    private static void AssistantMemoryCompletion(Gateway gateway, string status = "completed") =>
        gateway.Events = "data: " + JsonSerializer.Serialize(new AssistantEventDto("completion", null, status, null, null, null), PlatformJsonContext.Default.AssistantEventDto) + "\n\n";
    private static ConnectedAssistantRawForm AssistantMemoryRaw(string? prompt, ProviderCapabilities? provider = null, IEnumerable<MediaDto>? media = null) =>
        new(prompt, "home-assistant", " raw name ", " raw,entity ", "en", provider, media ?? [], null, null, false);

    // Test-only original readers: callbacks below assert scalar/value fields and do not retain
    // a raw/snapshot/history alias. A failed assertion remains a held borrow, never an automatic ACK.
    private static FormRecoverySession<ConnectedAssistantRawForm>.OwnedInputStamp AssistantInputStamp(ConnectedAssistantViewModel editor)
    {
        Assert.True(editor.FormRecovery.TryGetOwnedInputStamp(out var stamp)); return stamp!;
    }
    private static void AssertAssistantCurrentRaw(ConnectedAssistantViewModel editor, Action<ConnectedAssistantRawForm> assertion)
    {
        var reader = new object(); var recovery = editor.FormRecovery;
        Assert.True(recovery.TryBorrowCurrentSnapshot(editor, reader, out var borrow));
        try { assertion(borrow!.Snapshot.ImmutablePayload.ImmutableRawInput); }
        catch (Exception error)
        {
            try { recovery.RecordSnapshotBorrowFailure(borrow!, reader, error); }
            catch (Exception bookkeeping) { throw new AggregateException(error, bookkeeping); }
            throw;
        }
        Assert.True(recovery.TryReturnSnapshotBorrow(borrow!, editor, reader));
    }
    private static void AssertAssistantCapturedRaw(ConnectedAssistantViewModel editor,
        ConnectedAssistantViewModel.AssistantSubmission original, Action<ConnectedAssistantRawForm> assertion)
    {
        var reader = new object(); var recovery = editor.FormRecovery;
        Assert.True(recovery.TryBorrowCapturedSnapshot(original.Frame!, editor, reader, out var borrow));
        try { assertion(borrow!.Snapshot.ImmutablePayload.ImmutableRawInput); }
        catch (Exception error)
        {
            try { recovery.RecordSnapshotBorrowFailure(borrow!, reader, error); }
            catch (Exception bookkeeping) { throw new AggregateException(error, bookkeeping); }
            throw;
        }
        Assert.True(recovery.TryReturnSnapshotBorrow(borrow!, editor, reader));
    }

    [Theory]
    [InlineData(null)] [InlineData("")] [InlineData("   ")] [InlineData(" raw\uD800\t ")]
    public void AssistantRawRetainsNullableUnparsedTextWithoutParsingOrSecretFields(string? text)
    {
        var raw = new ConnectedAssistantRawForm(text, text, text, text, text, null, [], null, null, false);
        Assert.Equal(text, raw.Prompt); Assert.Equal(text, raw.IntegrationKind); Assert.Equal(text, raw.IntegrationName);
        Assert.Equal(text, raw.AllowedEntities); Assert.Equal(text, raw.Language); Assert.Null(raw.Provider); Assert.Empty(raw.Media);
    }
    [Fact]
    public void AssistantRawDeepCopiesOriginalProviderAndUploadedMediaMetadata()
    {
        var languages = new[] { "en" }; var provider = new ProviderCapabilities { Id = "original", Languages = languages, Available = true,
            Recipients = new(1, new string('a', 64), "https://model.invalid", "https://safety.invalid", true, false) };
        var captions = new[] { new CaptionDto("en", "reviewed", "https://example.org/caption", null) { SourceRevision = 4 } };
        var renditions = new[] { new MediaRenditionDto("video", "https://example.org/video", "video/mp4", 1, 2, 3) };
        var media = new[] { new MediaDto { Id = Guid.NewGuid(), Revision = 7, SizeBytes = 10, Captions = captions, Renditions = renditions } };
        var raw = AssistantMemoryRaw("question", provider, media); var id = media[0].Id;
        languages[0] = "changed"; captions[0] = captions[0] with { Language = "changed" }; renditions[0] = renditions[0] with { Url = "changed" };
        media[0] = media[0] with { Id = Guid.NewGuid() };
        Assert.Equal("en", raw.Provider!.Languages[0]); Assert.Equal(id, raw.Media[0].Id); Assert.Equal(7, raw.Media[0].Revision);
        Assert.Equal("en", raw.Media[0].Captions[0].Language); Assert.Equal("https://example.org/video", raw.Media[0].Renditions[0].Url);
        Assert.IsAssignableFrom<IReadOnlyList<AssistantMediaRaw>>(raw.Media);
        Assert.Equal(provider.Recipients, raw.Provider.Recipients); Assert.NotSame(provider.Recipients, raw.Provider.Recipients);
    }
    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)]
    public void AssistantRawBoundsRefuseRatherThanTruncateOriginalTextOrCollections(int limit)
    {
        var text = new string('x', RawFormSnapshotLimits.MaximumFieldCodeUnits + (limit == 0 ? 1 : 0));
        var media = Enumerable.Repeat(new MediaDto(), ConnectedAssistantRawForm.MaximumCollectionItems + 1).ToArray();
        if (limit == 0) Assert.Throws<ArgumentException>(() => AssistantMemoryRaw(text));
        if (limit == 1) Assert.Throws<ArgumentException>(() => new ConnectedAssistantRawForm(text, text, "x", "", "", null, [], null, null, false));
        if (limit == 2) Assert.Throws<ArgumentException>(() => AssistantMemoryRaw("raw", media: media));
        Assert.Equal(RawFormSnapshotLimits.MaximumFieldCodeUnits + (limit == 0 ? 1 : 0), text.Length);
        Assert.Equal(ConnectedAssistantRawForm.MaximumCollectionItems + 1, media.Length);
    }
    [AvaloniaFact]
    public async Task AssistantLiveRawPrecedesBorrowedObserversAndNeverIncludesEnrollmentSecrets()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        var observed = false; editor.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(editor.Prompt)) return;
            observed = true; AssertAssistantCurrentRaw(editor, raw => Assert.Equal(" raw\uD800 ", raw.Prompt));
        };
        editor.Prompt = " raw\uD800 "; Assert.True(observed);
        var original = AssistantInputStamp(editor); editor.EnrollmentToken = "not recovery input"; editor.RevealEnrollment = true;
        Assert.Same(original, AssistantInputStamp(editor)); Assert.DoesNotContain("not recovery input", editor.CaptureDraft().ToJsonString());
        Assert.Null(editor.LastAssistantSubmission); Assert.Equal(0, gateway.RunRequests);
    }
    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task AssistantFreezesOriginalPromptProviderAndMediaBeforeBusyAndBlockedPersistence(bool busyEdit)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        AssistantMemoryProvider(editor); editor.Prompt = "original question"; var media = new MediaDto { Id = Guid.NewGuid(), FileName = "original.png" }; editor.Attachments.Add(media);
        var entered = PresentationSignal(); var release = PresentationSignal(); var calls = 0; var originalPersist = release.Task;
        editor.PersistRecoveryAsync = _ => ++calls == 1 ? originalPersist : Task.CompletedTask;
        editor.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(editor.IsBusy) && editor.IsBusy) { entered.TrySetResult(); if (busyEdit) Edit(); } };
        void Edit() { editor.Prompt = "later question"; editor.Attachments.Clear(); editor.Provider = editor.Provider! with { Id = "later-provider" }; }
        AssistantRunInput? sent = null; gateway.Route = (request, ct) => request.RequestUri!.AbsolutePath.EndsWith("/runs", StringComparison.Ordinal) ? Send(request, ct) : null;
        async Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken ct)
        { sent = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.AssistantRunInput); return PresentationJson(new AssistantRunDto(Guid.NewGuid(), "queued", Guid.NewGuid()), PlatformJsonContext.Default.AssistantRunDto); }
        AssistantMemoryCompletion(gateway); var full = editor.RunAssistantCommand.ExecuteAsync(null);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var work = editor.LastRunSubmission!; Assert.Same(full, work.ActualFullTask);
        Assert.False(full.IsCompleted); AssertAssistantCapturedRaw(editor, work, raw => Assert.Equal("original question", raw.Prompt));
        Assert.True(work.InputReadReturned); Assert.Null(work.InputReadBorrow);
        if (!busyEdit) Edit(); release.TrySetResult(); await full;
        Assert.Equal("original question", sent!.Prompt); Assert.Equal("original-provider", sent.ProviderId); Assert.Equal(new[] { media.Id }, sent.Attachments);
        AssertAssistantCapturedRaw(editor, work, raw =>
        { Assert.Equal(raw.Provider!.Recipients, sent.ReviewedRecipients); Assert.NotSame(raw.Provider.Recipients, sent.ReviewedRecipients); });
        Assert.Equal("later question", editor.Prompt); Assert.Empty(editor.Attachments); Assert.True(editor.HasDraft);
        Assert.Same(work.ActualReturnedDto, work.Frame!.ActualReturnedValue); Assert.True(work.SendReturnObserved); Assert.True(work.TerminalObserved);
        Assert.Same(originalPersist, work.OriginalPersistenceTasks[0]); Assert.Equal(2, work.OriginalPersistenceTasks.Count);
    }
    [AvaloniaTheory]
    [InlineData(false, false)] [InlineData(true, false)] [InlineData(false, true)] [InlineData(true, true)]
    public async Task AssistantActorReturningToOriginalReferenceCannotSendOrAdoptOldRun(bool profile, bool afterSend)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        AssistantMemoryProvider(editor); editor.Prompt = "original"; var entered = PresentationSignal(); var release = PresentationSignal(); var sends = 0;
        editor.PersistRecoveryAsync = _ => afterSend ? Task.CompletedTask : Block();
        Task Block() { entered.TrySetResult(); return release.Task; }
        gateway.Route = (request, _) => request.RequestUri!.AbsolutePath.EndsWith("/runs", StringComparison.Ordinal) ? Send() : null;
        async Task<HttpResponseMessage> Send() { sends++; entered.TrySetResult(); await release.Task; return PresentationJson(new AssistantRunDto(Guid.NewGuid(), "queued", Guid.NewGuid()), PlatformJsonContext.Default.AssistantRunDto); }
        var full = editor.RunAssistantCommand.ExecuteAsync(null); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        if (profile) { var original = session.CurrentProfile; session.CurrentProfile = session.Profiles[1]; session.CurrentProfile = original; }
        else { var original = session.Account; session.Account = original! with { DisplayName = "other" }; session.Account = original; }
        var work = editor.LastRunSubmission!; release.TrySetResult(); await full;
        Assert.Equal(afterSend ? 1 : 0, sends); Assert.Equal(afterSend, work.SendReturnObserved); Assert.False(work.KnownRunAdopted);
        Assert.Null(editor.CaptureDraft()["run"]); Assert.Same(full, work.ActualFullTask);
    }
    [AvaloniaFact]
    public async Task KnownAssistantRunIdsAreRetainedBeforeLocalCancelAndAreNeverResentAutomatically()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        AssistantMemoryProvider(editor); editor.Prompt = "original"; editor.PersistRecoveryAsync = _ => Task.CompletedTask;
        var id = Guid.NewGuid(); var conversation = Guid.NewGuid(); var sends = 0; Task? cancel = null;
        gateway.Route = (request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/runs", StringComparison.Ordinal)) { sends++; return Task.FromResult(PresentationJson(new AssistantRunDto(id, "queued", conversation), PlatformJsonContext.Default.AssistantRunDto)); }
            if (request.RequestUri.AbsolutePath.EndsWith("/cancel", StringComparison.Ordinal)) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            return null;
        };
        editor.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(editor.RunProvenance) && editor.RunProvenance.Length > 0) cancel = editor.CancelRunCommand.ExecuteAsync(null); };
        await editor.RunAssistantCommand.ExecuteAsync(null); if (cancel is not null) await cancel;
        var work = editor.LastRunSubmission!; var returned = Assert.IsType<AssistantRunDto>(work.ActualReturnedDto);
        Assert.Equal(id, returned.Id); Assert.Equal(id.ToString(), editor.CaptureDraft()["run"]!.GetValue<string>());
        Assert.Equal(conversation.ToString(), editor.CaptureDraft()["conversation"]!.GetValue<string>()); Assert.True(editor.NeedsRecovery);
        await editor.RunAssistantCommand.ExecuteAsync(null); Assert.Equal(1, sends); Assert.True(work.KnownRunAdopted);
    }
    [AvaloniaFact]
    public async Task UnknownAssistantCreationPreservesOriginalFaultAndRequiresExplicitSeparateRequest()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        AssistantMemoryProvider(editor); editor.Prompt = "original"; editor.PersistRecoveryAsync = _ => Task.CompletedTask;
        var original = new HttpRequestException("lost after acceptance is possible"); var sends = 0;
        gateway.Route = (request, _) => { if (!request.RequestUri!.AbsolutePath.EndsWith("/runs", StringComparison.Ordinal)) return null; sends++; throw original; };
        await editor.RunAssistantCommand.ExecuteAsync(null); var work = editor.LastRunSubmission!;
        Assert.Same(original, work.FirstFailure); Assert.False(work.SendReturnObserved); Assert.True(work.CreationAttempted); Assert.True(editor.NeedsRecovery);
        Assert.Equal(AppText.Get("ui.assistant.creation.outcome.unconfirmed"), editor.Status);
        await editor.RunAssistantCommand.ExecuteAsync(null); Assert.Equal(1, sends);
        await editor.StartSeparateRequestCommand.ExecuteAsync(null); Assert.False(editor.NeedsRecovery); Assert.Equal(1, sends);
    }
    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task FailedOriginalAssistantRecoveryWriteNeverSendsAndRetainsTaskAndFirstError(bool synchronous)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        AssistantMemoryProvider(editor); editor.Prompt = "unsent"; var original = new IOException("original write failure"); var task = Task.FromException(original);
        Func<CancellationToken, Task> receiver = _ => synchronous ? throw original : task; editor.PersistRecoveryAsync = receiver;
        var diagnostic = new InvalidOperationException("diagnostic"); editor.OperationDiagnostic = _ => throw diagnostic;
        await editor.RunAssistantCommand.ExecuteAsync(null); var work = editor.LastRunSubmission!;
        Assert.Same(receiver, work.FirstFailureReceiver); Assert.Same(original, work.FirstFailure); Assert.Same(diagnostic, editor.FormDiagnosticFailure);
        Assert.Equal(synchronous ? null : task, work.CurrentPersistenceTask); Assert.Null(work.OriginalSendTask);
        Assert.False(work.CreationAttempted); Assert.False(editor.NeedsRecovery); Assert.Equal("unsent", editor.Prompt); Assert.Equal(0, gateway.RunRequests);
    }
    [AvaloniaFact]
    public async Task AssistantPreServiceBusyObserverFailureRetainsOriginalFaultAndReleasesBusyWithoutSending()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        AssistantMemoryProvider(editor); editor.Prompt = "unsent"; var original = new InvalidOperationException("busy publication");
        editor.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(editor.IsBusy) && editor.IsBusy) throw original; };
        var full = editor.RunAssistantCommand.ExecuteAsync(null); var observed = await Assert.ThrowsAsync<InvalidOperationException>(() => full);
        Assert.Same(original, observed); Assert.Same(original, editor.LastRunSubmission!.FirstFailure); Assert.Same(full, editor.LastRunSubmission.ActualFullTask);
        Assert.Null(editor.LastRunSubmission.OriginalSendTask); Assert.False(editor.IsBusy); Assert.Equal(0, gateway.RunRequests);
    }
    [AvaloniaFact]
    public async Task AssistantKnownReturnSurvivesOriginalPresentationFailureAndKeepsRecoveryRequired()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        AssistantMemoryProvider(editor); editor.Prompt = "original"; editor.PersistRecoveryAsync = _ => Task.CompletedTask;
        var original = new InvalidOperationException("provenance observer");
        editor.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(editor.RunProvenance) && editor.RunProvenance.Length > 0) throw original; };
        await editor.RunAssistantCommand.ExecuteAsync(null); var work = editor.LastRunSubmission!;
        Assert.Same(original, work.FirstFailure); Assert.True(work.SendReturnObserved); Assert.IsType<AssistantRunDto>(work.ActualReturnedDto);
        Assert.NotNull(editor.CaptureDraft()["run"]); Assert.True(editor.NeedsRecovery); Assert.Equal(AppText.Get("ui.assistant.stream.outcome.unconfirmed"), editor.Status);
    }
    [AvaloniaFact]
    public async Task AssistantCommonBookkeepingConflictCannotReplaceOriginalSendTaskOrKnownReturn()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        AssistantMemoryProvider(editor); editor.Prompt = "original"; var entered = PresentationSignal(); var release = PresentationSignal();
        editor.PersistRecoveryAsync = _ => { entered.TrySetResult(); return release.Task; }; AssistantMemoryCompletion(gateway);
        var full = editor.RunAssistantCommand.ExecuteAsync(null); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var work = editor.LastRunSubmission!; var falseReturn = new object();
        editor.FormRecovery.ObserveActionReturn(work.Frame!, falseReturn); // Deliberate synthetic common conflict, not a domain return.
        release.TrySetResult(); await full;
        Assert.Same(full, work.ActualFullTask); Assert.Same(full, work.Frame!.ActualFullTask);
        Assert.Same(work.ActualReturnedDto, work.Frame.FirstConflictingReturnedValue); Assert.NotSame(falseReturn, work.ActualReturnedDto);
        Assert.True(work.SendReturnObserved); Assert.IsType<AssistantRunDto>(work.ActualReturnedDto); Assert.NotNull(work.OriginalSendTask);
        Assert.Same(await (Task<AssistantRunDto>)work.OriginalSendTask!, work.ActualReturnedDto);
        Assert.NotNull(work.BookkeepingFailure); Assert.NotNull(editor.FormBookkeepingFailure); Assert.False(editor.FormRecovery.HasCurrentCheckpoint);
    }
    [AvaloniaTheory]
    [InlineData("name")] [InlineData("entities")] [InlineData("clear-observer")]
    public async Task IntegrationUsesFrozenOriginalInputAndNeverClearsLaterEdits(string later)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        session.Account = session.Account! with { FamilyPolicy = session.Policy with { CanControlEquipment = true } };
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        editor.IntegrationName = "Original"; editor.AllowedEntities = "switch.original";
        var entered = PresentationSignal(); var release = PresentationSignal(); IntegrationInput? sent = null;
        gateway.Route = (request, ct) => request.RequestUri!.AbsolutePath == "/api/v1/app-services/integrations" ? Send(request, ct) : null;
        async Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken ct)
        { sent = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.IntegrationInput); entered.TrySetResult(); await release.Task; return PresentationJson(new ConnectorInstance(Guid.NewGuid(), session.CurrentProfile!.Id, sent!.Kind, sent.DisplayName, "active", sent.AllowedCapabilities), PlatformJsonContext.Default.ConnectorInstance); }
        if (later == "clear-observer") editor.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(editor.IntegrationName) && editor.IntegrationName == "") editor.AllowedEntities = "switch.later"; };
        var full = editor.CreateIntegrationCommand.ExecuteAsync(null); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        if (later == "name") editor.IntegrationName = "Later"; if (later == "entities") editor.AllowedEntities = "switch.later";
        release.TrySetResult(); await full;
        Assert.Equal("Original", sent!.DisplayName); Assert.Equal(new[] { "switch.original" }, sent.AllowedEntities);
        Assert.Equal(later == "clear-observer" ? "" : later == "name" ? "Later" : "Original", editor.IntegrationName);
        Assert.Equal(later == "name" ? "switch.original" : "switch.later", editor.AllowedEntities);
        var work = editor.LastAssistantSubmission!; Assert.Same(full, work.ActualFullTask); Assert.True(work.SendReturnObserved); Assert.IsType<ConnectorInstance>(work.ActualReturnedDto);
    }
    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task IntegrationActorPublicationCannotRebindBeforeSendOrAdoptReturnedConnector(bool afterSend)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        session.Account = session.Account! with { FamilyPolicy = session.Policy with { CanControlEquipment = true } };
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        editor.IntegrationName = "Original"; editor.AllowedEntities = "switch.original";
        var entered = PresentationSignal(); var release = PresentationSignal(); var sends = 0;
        void Replace() { var original = session.CurrentProfile; session.CurrentProfile = session.Profiles[1]; session.CurrentProfile = original; }
        if (!afterSend) editor.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(editor.IsBusy) && editor.IsBusy) Replace(); };
        gateway.Route = (request, _) => request.RequestUri!.AbsolutePath == "/api/v1/app-services/integrations" ? Send() : null;
        async Task<HttpResponseMessage> Send() { sends++; entered.TrySetResult(); await release.Task; return PresentationJson(new ConnectorInstance(Guid.NewGuid(), session.CurrentProfile!.Id, "home-assistant", "Original", "active", ["home-assistant.service"]), PlatformJsonContext.Default.ConnectorInstance); }
        var full = editor.CreateIntegrationCommand.ExecuteAsync(null);
        if (afterSend) { await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); Replace(); }
        release.TrySetResult(); await full;
        Assert.Equal(afterSend ? 1 : 0, sends); Assert.Equal(afterSend, editor.LastAssistantSubmission!.SendReturnObserved);
        Assert.Empty(editor.Connectors); Assert.Equal("Original", editor.IntegrationName); Assert.Equal("switch.original", editor.AllowedEntities);
    }
    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task AssistantOriginalTextSetterCannotResumeIntoAnActorPublishedByChangingObserver(bool integration)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        editor.PropertyChanging += (_, args) =>
        {
            if (args.PropertyName != (integration ? nameof(editor.IntegrationName) : nameof(editor.Prompt))) return;
            var original = session.Account; session.Account = original! with { DisplayName = "other" }; session.Account = original;
        };
        if (integration) editor.IntegrationName = "old actor value"; else editor.Prompt = "old actor value";
        Assert.Equal("", integration ? editor.IntegrationName : editor.Prompt); Assert.Null(editor.LastAssistantSubmission);
        Assert.Equal(0, gateway.RunRequests);
    }
    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task AssistantSealRetainsAndJoinsOriginalBlockedPersistenceWithoutSendingOrAcceptingNewInput(bool privateClear)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        AssistantMemoryProvider(editor); editor.Prompt = "original"; var entered = PresentationSignal(); var release = PresentationSignal();
        editor.PersistRecoveryAsync = _ => { entered.TrySetResult(); return release.Task; };
        var full = editor.RunAssistantCommand.ExecuteAsync(null); var failures = new PresentationCleanup(); var stopFailures = new PresentationCleanup(); Task? joined = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var work = editor.LastRunSubmission!; var stable = editor.FormRecovery; var current = AssistantInputStamp(editor);
            var charged = stable.ChargedCustodyFrames;
            joined = editor.BeginStop(stopFailures);
            Assert.False(full.IsCompleted); Assert.False(joined.IsCompleted);
            Assert.True(stable.TryGetOwnedInputStamp(out var sealedCurrent)); Assert.Same(current, sealedCurrent);
            if (privateClear) editor.ClearPrivateContext();
            editor.Prompt = "post-seal";
            Assert.Same(stable, editor.FormRecovery); Assert.Equal(!privateClear, stable.TryGetOwnedInputStamp(out _));
            Assert.Equal(charged, stable.ChargedCustodyFrames); Assert.Null(editor.ClosedSnapshotFailure);
            Assert.Equal(privateClear ? "" : "original", editor.Prompt);
            AssertAssistantCapturedRaw(editor, work, raw => Assert.Equal("original", raw.Prompt));
            Assert.True(work.InputReadReturned); Assert.Null(work.InputReadBorrow);
            Assert.Same(full, work.ActualFullTask); Assert.Same(full, work.Frame!.ActualFullTask);
            Assert.Contains(editor.AssistantCustody, held => ReferenceEquals(held, work)); Assert.False(work.Frame.IsExplicitlyRetired);
            await editor.RunAssistantCommand.ExecuteAsync(null); Assert.Same(work, editor.LastRunSubmission);
            release.TrySetResult(); await full; await joined;
            Assert.Same(release.Task, work.CurrentPersistenceTask); Assert.Contains(release.Task, work.OriginalPersistenceTasks);
            Assert.True(work.CurrentPersistenceTask!.IsCompleted); Assert.Equal(0, gateway.RunRequests);
            Assert.Equal(charged, stable.ChargedCustodyFrames); Assert.Equal(!privateClear, stable.TryGetOwnedInputStamp(out _));
            Assert.Throws<InvalidOperationException>(() => work.Frame.Captured);
            AssertAssistantCapturedRaw(editor, work, raw => Assert.Equal("original", raw.Prompt));
            Assert.Throws<InvalidOperationException>(() => stable.Current); // No legacy snapshot route in owned mode.
        }
        catch (Exception error) { failures = new PresentationCleanup(error); }
        finally
        {
            release.TrySetResult();
            try { await release.Task; } catch (Exception error) { failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
            try { await full; } catch (Exception error) { failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
            if (joined is not null) try { await joined; } catch (Exception error) { failures.Attempt(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
            failures.Attempt(stopFailures.ThrowIfFailed);
            failures.ThrowIfFailed();
        }
    }

    [AvaloniaFact]
    public async Task AssistantExistingVersionOneDraftSeparatesCurrentTextFromPendingRunWithoutAddingASchema()
    {
        var clock = new Clock(); var gateway = new Gateway { LoseCreationResponse = true }; using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        AssistantMemoryProvider(editor); editor.Prompt = "sent question"; editor.PersistRecoveryAsync = _ => Task.CompletedTask;
        await editor.RunAssistantCommand.ExecuteAsync(null); var work = editor.LastRunSubmission!; editor.Prompt = "later draft";
        var snapshot = editor.CaptureDraft(); Assert.Equal(1, snapshot["version"]!.GetValue<int>()); Assert.True(snapshot["needsRecovery"]!.GetValue<bool>());
        using var restored = AssistantMemoryEditor(session, review); restored.RestoreDraft(snapshot);
        Assert.Equal(snapshot.ToJsonString(), restored.CaptureDraft().ToJsonString());
        AssertAssistantCurrentRaw(restored, raw => Assert.Equal("later draft", raw.Prompt));
        AssertAssistantCapturedRaw(editor, work, raw => Assert.Equal("sent question", raw.Prompt)); Assert.Null(restored.LastAssistantSubmission);
        Assert.False(snapshot.ContainsKey("formRecovery")); Assert.False(snapshot.ContainsKey("submittedInput"));
        AssistantMemoryProvider(restored); restored.PersistRecoveryAsync = _ => Task.CompletedTask; await restored.RunAssistantCommand.ExecuteAsync(null);
        Assert.Equal(1, gateway.RunRequests); Assert.True(restored.NeedsRecovery);
        var stable = restored.FormRecovery; var original = restored.LastAssistantSubmission;
        restored.ClearPrivateContext();
        Assert.Same(stable, restored.FormRecovery); Assert.True(stable.TryGetOwnedInputStamp(out _)); Assert.Null(restored.ClosedSnapshotFailure);
        AssertAssistantCurrentRaw(restored, raw => Assert.Equal("", raw.Prompt)); Assert.Same(original, restored.LastAssistantSubmission);
    }
    [AvaloniaFact]
    public async Task KnownIntegrationReturnCannotResumeItsConnectorSetterOverReentrantActorSelectionOrToken()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        session.Account = session.Account! with { FamilyPolicy = session.Policy with { CanControlEquipment = true } };
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        editor.IntegrationName = "Original"; editor.AllowedEntities = "switch.original";
        var other = new ConnectorInstance(Guid.NewGuid(), session.Profiles[1].Id, "mqtt", "Other", "active", ["mqtt.command"]);
        var changed = false; editor.PropertyChanging += (_, args) =>
        {
            if (changed || args.PropertyName != nameof(editor.Connector)) return;
            changed = true; session.CurrentProfile = session.Profiles[1]; editor.Connector = other; editor.EnrollmentToken = "other-actor-token";
        };
        gateway.Route = (request, _) => request.RequestUri!.AbsolutePath == "/api/v1/app-services/integrations"
            ? Task.FromResult(PresentationJson(new ConnectorInstance(Guid.NewGuid(), session.CurrentProfile!.Id, "home-assistant", "Original", "active", ["home-assistant.service"]), PlatformJsonContext.Default.ConnectorInstance)) : null;
        await editor.CreateIntegrationCommand.ExecuteAsync(null); var work = editor.LastAssistantSubmission!;
        Assert.True(work.SendReturnObserved); Assert.Same(other, editor.Connector); Assert.Equal("other-actor-token", editor.EnrollmentToken);
        Assert.DoesNotContain("other-actor-token", editor.CaptureDraft().ToJsonString()); Assert.IsType<ConnectorInstance>(work.ActualReturnedDto);
    }
    [AvaloniaFact]
    public async Task AssistantProviderSetterCannotOverwriteASelectionPublishedByItsChangingObserver()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        var other = new ProviderCapabilities { Id = "other", Available = true }; var changed = false;
        editor.PropertyChanging += (_, args) =>
        {
            if (changed || args.PropertyName != nameof(editor.Provider)) return;
            changed = true; session.CurrentProfile = session.Profiles[1]; editor.Provider = other;
        };
        AssistantMemoryProvider(editor);
        Assert.Same(other, editor.Provider); AssertAssistantCurrentRaw(editor, raw => Assert.Equal("other", raw.Provider!.Id));
        Assert.Null(editor.LastAssistantSubmission); Assert.Equal(0, gateway.RunRequests);
    }
    private sealed class AssistantAdmissionEditor(CloudSessionViewModel session, ActionReviewViewModel review, AppLocaleService locale)
        : ConnectedAssistantViewModel(session, review, locale, new NoFiles())
    { internal Task HoldOriginalSlot(Task task) => AdmitOperation(() => task); }
    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task AssistantUsesOneOriginalAdmissionAndClosedIntakeCannotInventAnotherProducer(bool closed)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session);
        using var editor = new AssistantAdmissionEditor(session, review, new AppLocaleService(Path.Combine(_directory, "assistant-last-slot.json")));
        AssistantMemoryProvider(editor); editor.Prompt = "original"; editor.PersistRecoveryAsync = _ => Task.CompletedTask; AssistantMemoryCompletion(gateway);
        var held = Enumerable.Range(0, 15).Select(_ => PresentationSignal()).ToArray(); var originals = held.Select(item => editor.HoldOriginalSlot(item.Task)).ToArray();
        if (closed) editor.SealInteractiveAdmission(); await editor.RunAssistantCommand.ExecuteAsync(null);
        Assert.Equal(closed ? 0 : 1, gateway.RunRequests); if (closed) Assert.Null(editor.LastRunSubmission); else Assert.True(editor.LastRunSubmission!.SendReturnObserved);
        var cleanup = new PresentationCleanup(); var joined = editor.BeginStop(cleanup); cleanup.ThrowIfFailed(); Assert.False(joined.IsCompleted);
        foreach (var item in held) item.TrySetResult(); await Task.WhenAll(originals); await joined;
        Assert.All(originals, task => Assert.True(task.IsCompletedSuccessfully)); Assert.False(editor.FormRecovery.HasCurrentCheckpoint);
    }
    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task MissingOrMalformedRecipientMetadataKeepsRawQuestionWithoutRecoveryOrSend(bool malformed)
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        AssistantMemoryProvider(editor); editor.Provider = editor.Provider! with { Recipients = malformed ? new(1, "bad", "https://model.invalid", null, false, false) : null };
        editor.Prompt = " original unsent question "; var persists = 0; var sends = 0;
        editor.PersistRecoveryAsync = _ => { persists++; return Task.CompletedTask; };
        gateway.Route = (_, _) => { sends++; throw new InvalidOperationException("Missing metadata must not dispatch"); };
        await editor.RunAssistantCommand.ExecuteAsync(null);
        Assert.Equal(0, sends); Assert.Equal(0, persists); Assert.False(editor.NeedsRecovery);
        Assert.Equal(" original unsent question ", editor.Prompt); Assert.Contains("Refresh", editor.ProviderRecipients);
        Assert.Null(editor.LastRunSubmission!.OriginalSendTask); Assert.NotNull(editor.LastRunSubmission.ActualFullTask);
    }
    [AvaloniaFact]
    public async Task CapturedRecipientTupleSurvivesNewerProviderAndQuestionWhileOriginalPersistenceIsPending()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        AssistantMemoryProvider(editor); var original = editor.Provider!.Recipients!; editor.Prompt = "original";
        var entered = PresentationSignal(); var release = PresentationSignal(); var persists = 0;
        editor.PersistRecoveryAsync = _ => { if (++persists != 1) return Task.CompletedTask; entered.TrySetResult(); return release.Task; };
        AssistantRunInput? sent = null;
        gateway.Route = (request, ct) => request.RequestUri!.AbsolutePath.EndsWith("/runs", StringComparison.Ordinal) ? Send(request, ct) : null;
        async Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken ct)
        {
            sent = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.AssistantRunInput);
            return PresentationJson(new AssistantRunDto(Guid.NewGuid(), "queued", Guid.NewGuid()), PlatformJsonContext.Default.AssistantRunDto);
        }
        AssistantMemoryCompletion(gateway); var full = editor.RunAssistantCommand.ExecuteAsync(null);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        editor.Provider = editor.Provider with { Recipients = new(1, new string('b', 64), "https://later.invalid", null, false, false) }; editor.Prompt = "later draft";
        release.TrySetResult(); await full;
        Assert.Equal(original, sent!.ReviewedRecipients); Assert.Equal("original", sent.Prompt); Assert.Equal("later draft", editor.Prompt);
        Assert.Equal("https://later.invalid", editor.Provider!.Recipients!.InferenceOrigin); Assert.Same(full, editor.LastRunSubmission!.ActualFullTask);
    }

    [AvaloniaFact]
    public async Task ProviderSpecificEducationalChildTextAdmissionDoesNotUseTheAccountHostedFlagOrAllowImages()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        session.Account = session.Account! with { FamilyPolicy = session.Policy with { IsMinor = true, HostedAiEligible = false } };
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        AssistantMemoryProvider(editor); editor.Provider = editor.Provider! with { SupportsImages = false, Recipients = new(1, new string('a', 64), "https://model.invalid", "https://safety.invalid", true, false) };
        editor.Prompt = "education question"; editor.PersistRecoveryAsync = _ => Task.CompletedTask; AssistantMemoryCompletion(gateway);
        await editor.AddImageCommand.ExecuteAsync(null); Assert.Null(editor.SelectedInputWork); Assert.Empty(editor.Attachments);
        editor.Attachments.Add(new MediaDto { Id = Guid.NewGuid(), FileName = "retained-image.png" });
        await editor.RunAssistantCommand.ExecuteAsync(null); Assert.False(editor.LastRunSubmission!.SendReturnObserved); Assert.False(editor.NeedsRecovery);
        Assert.Single(editor.Attachments); editor.Attachments.Clear(); // Deliberate removal; no automatic draft deletion.
        await editor.RunAssistantCommand.ExecuteAsync(null);
        Assert.True(editor.LastRunSubmission!.SendReturnObserved); Assert.True(editor.LastRunSubmission.TerminalObserved);
        Assert.True(editor.LastRunSubmission.ParsedRunInput!.ReviewedRecipients!.IsMinor); Assert.Empty(editor.LastRunSubmission.ParsedRunInput.Attachments);
    }
    [AvaloniaFact]
    public async Task UnavailableCapturedProviderCannotSendEvenWhenAccountHostedFlagIsTrue()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        AssistantMemoryProvider(editor); editor.Provider = editor.Provider! with { Available = false, UnavailableReason = "Current policy refused" }; editor.Prompt = "unsent raw question";
        var sends = 0; gateway.Route = (_, _) => { sends++; throw new InvalidOperationException("Unavailable provider must not dispatch"); };
        await editor.RunAssistantCommand.ExecuteAsync(null); Assert.Equal(0, sends); Assert.False(editor.NeedsRecovery); Assert.Equal("unsent raw question", editor.Prompt);
    }

    [AvaloniaFact]
    public async Task ActualApiRecipientRefusalKeepsOriginalRecoveryTaskAndUsesOnlyExplicitRefreshAndSeparateRequest()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        AssistantMemoryProvider(editor); editor.Prompt = "kept question"; editor.PersistRecoveryAsync = _ => Task.CompletedTask;
        var sends = 0; AssistantRunInput? later = null;
        gateway.Route = (request, ct) => request.RequestUri!.AbsolutePath.EndsWith("/runs", StringComparison.Ordinal) ? Send(request, ct) : null;
        async Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken ct)
        {
            if (++sends == 1) return new(HttpStatusCode.Conflict) { Content = new StringContent(JsonSerializer.Serialize(new PlatformProblem
                { Status = 409, Code = "assistant_recipients_unavailable", Detail = "Recipients changed; refresh provider details." }, PlatformJsonContext.Default.PlatformProblem), System.Text.Encoding.UTF8, "application/problem+json") };
            later = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(ct), PlatformJsonContext.Default.AssistantRunInput);
            return PresentationJson(new AssistantRunDto(Guid.NewGuid(), "queued", Guid.NewGuid()), PlatformJsonContext.Default.AssistantRunDto);
        }
        AssistantMemoryCompletion(gateway); var full = editor.RunAssistantCommand.ExecuteAsync(null); await full; var original = editor.LastRunSubmission!;
        Assert.Same(full, original.ActualFullTask); Assert.True(original.OriginalSendTask!.IsFaulted); Assert.IsType<Aquavelle.Platform.Client.PlatformApiException>(original.FirstFailure);
        Assert.True(editor.NeedsRecovery); Assert.False(original.SendReturnObserved); Assert.Equal("kept question", editor.Prompt);
        await editor.RunAssistantCommand.ExecuteAsync(null); Assert.Equal(1, sends);
        var refusal = editor.LastRunSubmission!;
        Assert.Same(original, refusal.Previous);
        Assert.Equal("ui.assistant.recovery.required", refusal.LocalValidationBodyReturn!.RefusalKey);
        await editor.RefreshAsync(); Assert.True(editor.NeedsRecovery); Assert.Equal("kept question", editor.Prompt);
        Assert.Same(refusal, editor.LastRunSubmission); Assert.False(original.Frame!.IsExplicitlyRetired);
        await editor.StartSeparateRequestCommand.ExecuteAsync(null); Assert.False(editor.NeedsRecovery); Assert.Equal(1, sends);
        await editor.RunAssistantCommand.ExecuteAsync(null); Assert.Equal(2, sends); Assert.Equal("test", later!.ProviderId); Assert.Equal(editor.Provider!.Recipients, later.ReviewedRecipients);
        Assert.NotSame(original, editor.LastRunSubmission); Assert.True(original.OriginalSendTask.IsFaulted); Assert.Equal("kept question", editor.Prompt);
    }
    [AvaloniaFact]
    public async Task ActualSdkStreamRecipientMetadataNeverBecomesGeneratedProse()
    {
        var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
        using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
        AssistantMemoryProvider(editor); editor.Prompt = "question"; editor.PersistRecoveryAsync = _ => Task.CompletedTask;
        var metadata = new AssistantEventDto("recipient-disclosure", null, null, null, null,
            JsonSerializer.Serialize(editor.Provider!.Recipients!, PlatformJsonContext.Default.AssistantRecipientDisclosure));
        gateway.Events = string.Concat(new AssistantEventDto[] { metadata, new("delta", "actual response", null, null, null, null), new("completion", null, "completed", null, null, null) }
            .Select(value => "data: " + JsonSerializer.Serialize(value, PlatformJsonContext.Default.AssistantEventDto) + "\n\n"));
        await editor.RunAssistantCommand.ExecuteAsync(null); Assert.Equal("actual response", editor.Response); Assert.True(editor.LastRunSubmission!.TerminalObserved);
        Assert.DoesNotContain("model.invalid", editor.Response); Assert.DoesNotContain("configurationSha256", editor.Response);
    }

    [AvaloniaFact]
    public async Task ActualSdkRefreshRefusesEveryMissingReceivedDisclosureFieldBeforeProviderPublicationOrAsk()
    {
        foreach (var field in new[] { "schemaVersion", "configurationSha256", "inferenceOrigin", "safetyOrigin", "isMinor", "subjectIsMinor" })
        {
            var clock = new Clock(); var gateway = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, gateway);
            using var review = new ActionReviewViewModel(session); using var editor = AssistantMemoryEditor(session, review);
            var providers = new[] { new ProviderCapabilities { Id = "incomplete", Available = true,
                Recipients = new(1, new string('a', 64), "https://model.invalid", null, false, false) } };
            var payload = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(providers, PlatformJsonContext.Default.ProviderCapabilitiesArray))!.AsArray();
            Assert.True(payload[0]!["recipients"]!.AsObject().Remove(field)); var sends = 0;
            gateway.Route = (request, _) =>
            {
                if (request.RequestUri!.AbsolutePath.EndsWith("/providers", StringComparison.Ordinal)) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    { Content = new StringContent(payload.ToJsonString(), System.Text.Encoding.UTF8, "application/json") });
                sends++; throw new InvalidOperationException("Incomplete received metadata must not create a request");
            };
            editor.Prompt = "original unsent draft"; var refresh = editor.RefreshAsync(); await refresh;
            var read = editor.LastReadOperation!; Assert.Same(refresh, read.ActualFullTask); Assert.True(read.OriginalRequestTask!.IsFaulted);
            Assert.IsType<JsonException>(read.BodyFailure); Assert.Null(editor.Provider); Assert.Empty(editor.Providers);
            await editor.RunAssistantCommand.ExecuteAsync(null); Assert.Equal(0, sends); Assert.False(editor.NeedsRecovery); Assert.Equal("original unsent draft", editor.Prompt);
        }
    }

    [Fact]
    public void ActualSourceGeneratedAdultDescriptorAndRequestRoundTripRetainRequiredNullSafetyOrigin()
    {
        var recipients = new AssistantRecipientDisclosure(1, new string('a', 64), "https://model.invalid", null, false, false);
        var descriptor = new ProviderCapabilities { Id = "adult", Available = true, Recipients = recipients };
        var descriptorBytes = JsonSerializer.SerializeToUtf8Bytes(new[] { descriptor }, PlatformJsonContext.Default.ProviderCapabilitiesArray);
        using (var json = JsonDocument.Parse(descriptorBytes))
            Assert.Equal(JsonValueKind.Null, json.RootElement[0].GetProperty("recipients").GetProperty("safetyOrigin").ValueKind);
        Assert.Equal(recipients, JsonSerializer.Deserialize(descriptorBytes, PlatformJsonContext.Default.ProviderCapabilitiesArray)![0].Recipients);
        var input = new AssistantRunInput("adult", "question", null, [], "en") { ReviewedRecipients = recipients };
        var requestBytes = JsonSerializer.SerializeToUtf8Bytes(input, PlatformJsonContext.Default.AssistantRunInput);
        using (var json = JsonDocument.Parse(requestBytes))
            Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("reviewedRecipients").GetProperty("safetyOrigin").ValueKind);
        Assert.Equal(recipients, JsonSerializer.Deserialize(requestBytes, PlatformJsonContext.Default.AssistantRunInput)!.ReviewedRecipients);
        var missing = System.Text.Json.Nodes.JsonNode.Parse(requestBytes)!.AsObject();
        Assert.True(missing["reviewedRecipients"]!.AsObject().Remove("safetyOrigin"));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(missing.ToJsonString(), PlatformJsonContext.Default.AssistantRunInput));
        var legacy = new AssistantRunInput("adult", "legacy", null, [], "en");
        Assert.Null(JsonSerializer.Deserialize(JsonSerializer.Serialize(legacy, PlatformJsonContext.Default.AssistantRunInput), PlatformJsonContext.Default.AssistantRunInput)!.ReviewedRecipients);
    }

}
