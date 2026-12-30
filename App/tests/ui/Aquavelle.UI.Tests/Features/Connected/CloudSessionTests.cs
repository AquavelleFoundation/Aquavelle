// SPDX-License-Identifier: MPL-2.0
using Avalonia.Headless.XUnit;
using System.Net;
using System.Text.Json;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Platform.Contracts;
using Aquavelle.Platform.Contracts.Media;
using Aquavelle.UI.Features.Assistant;
using Aquavelle.UI.Features.Content;
using Aquavelle.UI.Features.Discovery;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Profile;
using Aquavelle.UI.Localization;

namespace Aquavelle.UI.Tests.Features.Connected;

public sealed partial class CloudSessionTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "Aquavelle-session-tests-" + Guid.NewGuid().ToString("N"));
    [Fact] public async Task LateRefreshAfterProfileSwitchCannotSendMixedActorContext()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway(); using var session = await CreateAsync(auth, clock, http);
        clock.Advance(); var request = session.Client!.GetAsync<AccountDto>("api/v1/identity/me", TestContext.Current.CancellationToken); await auth.Started.Task;
        session.ProfileChoice = session.Profiles[1]; Assert.Equal(session.Profiles[1].Id, session.CurrentProfile!.Id);
        auth.Complete(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
        Assert.Equal(1, http.AccountRequests); // Only initial sign-in reached transport.
    }
    [Fact] public async Task DisposalDuringRefreshCannotRestoreTokensOrSendRequest()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway(); var session = await CreateAsync(auth, clock, http);
        clock.Advance(); var request = session.Client!.GetAsync<AccountDto>("api/v1/identity/me", TestContext.Current.CancellationToken); await auth.Started.Task;
        session.Dispose(); auth.Complete(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
        Assert.Equal(1, http.AccountRequests);
    }
    [Fact] public async Task LogoutSerializesRefreshRevokesAndLeavesNoUsableBearer()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway(); using var session = await CreateAsync(auth, clock, http);
        clock.Advance(); var refresh = session.GetAccessTokenAsync(TestContext.Current.CancellationToken); await auth.Started.Task;
        var logout = session.SignOutCommand.ExecuteAsync(null); auth.Complete(); await refresh; await logout;
        Assert.Equal(1, http.Revocations); Assert.False(session.IsSignedIn); Assert.Null(await session.GetAccessTokenAsync(TestContext.Current.CancellationToken)); Assert.True(auth.SignedOut);
    }
    [Fact] public async Task SameProfileAuthorityRefreshPreservesOldPartitionThenInvalidatesPrivateContext()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway(); using var session = await CreateAsync(auth, clock, http);
        var profile = session.CurrentProfile!.Id; var version = session.ContextVersion; var transitions = new List<string>();
        session.PreserveDraftsAsync = _ => { Assert.True(session.CanReview); Assert.True(session.Policy.CanPublish); transitions.Add("preserved-old"); return Task.CompletedTask; };
        session.ContextChanged += (_, _) => { Assert.False(session.CanReview); Assert.False(session.Policy.CanPublish); transitions.Add("invalidated"); };
        session.RestoreDraftsAsync = _ => { transitions.Add("restored-same-partition"); return Task.CompletedTask; };
        http.RestrictAuthority(); await session.RefreshAccountCommand.ExecuteAsync(null);
        Assert.Equal(profile, session.CurrentProfile!.Id); Assert.True(session.ContextVersion > version);
        Assert.Equal(new[] { "preserved-old", "invalidated", "restored-same-partition" }, transitions);
        Assert.False(session.CanReview); Assert.False(session.Policy.CanPublish);
    }
    [Fact] public async Task ProfileEditorSurvivesAuthorityRefreshWithOriginalRevisionAndNoChildPassword()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway(); using var session = await CreateAsync(auth, clock, http);
        using var people = new PeopleViewModel(session, new NoFiles());
        using var drafts = new DraftPersistenceCoordinator(session, new ConnectedDraftStore(new SecureStorage(), Path.Combine(_directory, "drafts")),
            new Dictionary<string, ConnectedFeatureViewModel> { ["people"] = people });
        people.EditCurrentProfileCommand.Execute(null); people.Bio = "My private profile edit"; people.ChildPassword = "Do not persist this";
        await drafts.PreserveAsync(TestContext.Current.CancellationToken); http.RestrictAuthority(); await session.RefreshAccountCommand.ExecuteAsync(null);
        Assert.Equal("My private profile edit", people.Bio); Assert.True(people.HasDraft); Assert.True(people.IsEditingProfile);
        Assert.Equal(0, people.CaptureDraft()["revision"]!.GetValue<long>()); Assert.Equal(1, session.CurrentProfile!.Revision);
        Assert.Equal("", people.ChildPassword); Assert.DoesNotContain("Do not persist this", people.CaptureDraft().ToJsonString());
        people.DiscardProfileDraftCommand.Execute(null); Assert.False(people.HasDraft);
    }
    [AvaloniaFact] public async Task UnfinishedTutorialDetailBlocksEditorReplacementAndSurvivesPrivateRestore()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway(); using var session = await CreateAsync(auth, clock, http);
        using var review = new ActionReviewViewModel(session);
        using var document = new DocumentsViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "language.json")), new NoFiles(), new NoPlayback(), ["showcase"]);
        document.NewDocumentCommand.Execute(null); document.StepTitle = "Partly written step"; Assert.True(document.HasDraft);
        document.NewDocumentCommand.Execute(null); Assert.Equal("Partly written step", document.StepTitle);
        var draft = document.CaptureDraft(); document.ClearPrivateContext(); document.RestoreDraft(draft);
        Assert.True(document.HasDraft); Assert.Equal("Partly written step", document.StepTitle); Assert.Equal(1, http.AccountRequests);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GuardianRecoveryTargetsSelectedChildAndNeverRetainsThePassword(bool rejected)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway { RejectRecovery = rejected };
        using var session = await CreateAsync(auth, clock, http); using var people = new PeopleViewModel(session, new NoFiles());
        var childId = Guid.NewGuid(); people.Child = new FamilyChildDto(childId, "Child", "child", []);
        people.ChildRecoveryPassword = "Fixture password that must not persist";
        Assert.DoesNotContain("Fixture password", people.CaptureDraft().ToJsonString());
        await people.ResetChildPasswordCommand.ExecuteAsync(null);
        Assert.Equal($"/api/v1/identity/family/children/{childId:D}/password", http.RecoveryPath);
        Assert.Equal("", people.ChildRecoveryPassword); Assert.DoesNotContain("Fixture password", people.CaptureDraft().ToJsonString());
    }
    [AvaloniaTheory]
    [InlineData("completed")]
    [InlineData("failed")]
    [InlineData("cancelled")]
    [InlineData("unknown")]
    public async Task AssistantRequiresExactCompletionReceiptRatherThanStreamEofOrProgressStatus(string status)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway(); using var session = await CreateAsync(auth, clock, http);
        using var review = new ActionReviewViewModel(session);
        using var assistant = new ConnectedAssistantViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "language.json")), new NoFiles());
        assistant.PersistRecoveryAsync = _ => Task.CompletedTask;
        await assistant.RefreshAsync(); assistant.Prompt = "Explain this plant";
        http.Events = "data: " + JsonSerializer.Serialize(new AssistantEventDto("completion", null, status, null, null, null), PlatformJsonContext.Default.AssistantEventDto) + "\n\n";
        await assistant.RunAssistantCommand.ExecuteAsync(null); Assert.Equal(status, assistant.Status);
        Assert.Equal(status == "unknown", assistant.NeedsRecovery);
        if (status == "unknown")
        {
            await assistant.RunAssistantCommand.ExecuteAsync(null); Assert.Equal(1, http.RunRequests);
            await assistant.StartSeparateRequestCommand.ExecuteAsync(null);
        }
        http.Events = "data: " + JsonSerializer.Serialize(new AssistantEventDto("progress", null, "completed", null, null, null), PlatformJsonContext.Default.AssistantEventDto) + "\n\n";
        await assistant.RunAssistantCommand.ExecuteAsync(null);
        Assert.Equal(AppText.Get("ui.the.stream.ended.without.a.completion.receipt.the.result.remains"), assistant.Status);
        Assert.Empty(assistant.Proposals); Assert.False(assistant.IsRunning); Assert.True(assistant.NeedsRecovery);
    }
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnconfirmedAssistantCreationOrEofSurvivesRestoreAndRequiresExplicitSeparateRequest(bool loseCreationResponse)
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway { LoseCreationResponse = loseCreationResponse };
        using var session = await CreateAsync(auth, clock, http); using var review = new ActionReviewViewModel(session);
        using var assistant = new ConnectedAssistantViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "language.json")), new NoFiles());
        var journals = new List<System.Text.Json.Nodes.JsonObject>();
        assistant.PersistRecoveryAsync = _ => { journals.Add(assistant.CaptureDraft()); return Task.CompletedTask; };
        await assistant.RefreshAsync(); assistant.Prompt = "An explicit new question";
        await assistant.RunAssistantCommand.ExecuteAsync(null);
        Assert.True(journals[0]["needsRecovery"]!.GetValue<bool>()); Assert.Equal(1, http.RunRequests); Assert.True(assistant.NeedsRecovery);
        var snapshot = assistant.CaptureDraft(); Assert.Equal(!loseCreationResponse, snapshot["run"] is not null);
        using var restored = new ConnectedAssistantViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "second-language.json")), new NoFiles());
        restored.PersistRecoveryAsync = _ => Task.CompletedTask; restored.RestoreDraft(snapshot); await restored.RefreshAsync();
        await restored.RunAssistantCommand.ExecuteAsync(null); Assert.Equal(1, http.RunRequests);
        await restored.StartSeparateRequestCommand.ExecuteAsync(null); Assert.Equal(1, http.RunRequests); Assert.False(restored.NeedsRecovery);
        await restored.RunAssistantCommand.ExecuteAsync(null); Assert.Equal(2, http.RunRequests);
    }
    [AvaloniaFact] public async Task PendingNatureEvidenceBlocksReplacementAndClearsWithPrivateContext()
    {
        var clock = new Clock(); var auth = new Authorization(clock); var http = new Gateway(); using var session = await CreateAsync(auth, clock, http);
        using var review = new ActionReviewViewModel(session);
        using var haven = new DiscoveryViewModel(session, review, new AppLocaleService(Path.Combine(_directory, "language.json")), false);
        haven.NewDraft(); haven.EvidenceDescription = "Private unfinished ethics evidence"; haven.EvidenceLicense = "My pending source rights";
        haven.Name = "Draft"; haven.PriceText = "50"; haven.Tags = "private"; haven.Region = "private region"; haven.Category = "private category";
        haven.WildlifePolicy = haven.Accessibility = haven.VisitorGuidance = "private guidance";
        haven.NoZooOrCaptiveEntertainment = true; haven.ExperienceType = "legacy-unsupported-experience";
        Assert.Contains(haven.ExperienceType, haven.ExperienceChoices);
        Assert.True(haven.HasDraft); haven.NewDraft(); Assert.Equal("Private unfinished ethics evidence", haven.EvidenceDescription);
        var draft = haven.CaptureDraft(); haven.ClearPrivateContext();
        Assert.False(haven.HasDraft); Assert.False(haven.NoZooOrCaptiveEntertainment); Assert.All(new[] { haven.PriceText, haven.Tags, haven.Region, haven.Category, haven.WildlifePolicy,
            haven.Accessibility, haven.VisitorGuidance, haven.EvidenceDescription, haven.EvidenceLicense }, value => Assert.Equal("", value));
        haven.RestoreDraft(draft); Assert.True(haven.HasDraft); Assert.True(haven.NoZooOrCaptiveEntertainment); Assert.Equal("legacy-unsupported-experience", haven.ExperienceType); Assert.Equal("Private unfinished ethics evidence", haven.EvidenceDescription);
        haven.DiscardDraftCommand.Execute(null); Assert.False(haven.HasDraft); Assert.False(haven.NoZooOrCaptiveEntertainment);
    }
    private async Task<CloudSessionViewModel> CreateAsync(Authorization auth, Clock clock, Gateway handler)
    {
        var session = new CloudSessionViewModel(auth, Path.Combine(_directory, "gateway.json"), uri => new HttpClient(handler) { BaseAddress = uri }, clock)
        { Gateway = "https://gateway.example/", Issuer = "https://gateway.example", ClientId = "native", RedirectUri = "http://127.0.0.1:54123/oauth/callback" };
        await session.ConfigureCommand.ExecuteAsync(null); await session.SignInCommand.ExecuteAsync(null);
        Assert.True(session.IsSignedIn); return session;
    }
    private static async Task WaitUntilAssignedAsync(Func<bool> ready, Task? owner = null)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(10));
        var spins = 0;
        while (!ready())
        {
            if (owner is { IsCompleted: true } && !ready())
                throw new InvalidOperationException("Owner completed before expected task field was assigned.", owner.Exception);
            cts.Token.ThrowIfCancellationRequested();
            if (++spins <= 16) await Task.Yield();
            else await Task.Delay(1, cts.Token);
        }
    }
    public void Dispose() { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }
    private sealed class NoFiles : ILocalAttachmentFiles
    {
        public Task<ChosenAttachment?> ChooseAttachmentAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<LocalAttachmentExportResult> SaveAttachmentAsync(string fileName, Stream completedContent, CancellationToken ct = default) => throw new NotSupportedException();
    }
    private sealed class SecureStorage : ISecureStorageService
    {
        private readonly Dictionary<string, string> _values = [];
        public Task<string?> GetAsync(string key) => Task.FromResult(_values.GetValueOrDefault(key));
        public Task SetAsync(string key, string value) { _values[key] = value; return Task.CompletedTask; }
        public Task<bool> RemoveAsync(string key) => Task.FromResult(_values.Remove(key));
    }
    private sealed class NoPlayback : IMediaPlayback
    {
        public MediaPlaybackAvailability Availability => new(false, "Not used by this editor test.");
        public Task OpenAsync(MediaPlaybackRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task PauseAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task CloseAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance() => _now = _now.AddMinutes(3);
    }
    private sealed class Authorization(Clock clock) : ICloudAuthorizationService
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<CloudSessionTokens> _renewed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool SignedOut { get; private set; }
        public Task<CloudSessionTokens?> RestoreAsync(CloudConnectionOptions options, CancellationToken ct = default) => Task.FromResult<CloudSessionTokens?>(null);
        public Task<CloudSessionTokens> SignInAsync(CloudConnectionOptions options, CancellationToken ct = default) => Task.FromResult(new CloudSessionTokens("initial", "refresh", clock.GetUtcNow().AddMinutes(1)));
        public Task<CloudSessionTokens> RefreshAsync(CloudConnectionOptions options, CloudSessionTokens tokens, CancellationToken ct = default) { Started.TrySetResult(); return _renewed.Task; }
        public void Complete() => _renewed.TrySetResult(new("renewed", "rotated", clock.GetUtcNow().AddMinutes(1)));
        public Task SignOutAsync(CloudConnectionOptions options, CloudSessionTokens? tokens, CancellationToken ct = default) { SignedOut = true; return Task.CompletedTask; }
    }
    private sealed class Gateway : HttpMessageHandler
    {
        public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>?>? Route { get; set; }
        public int AccountRequests { get; private set; }
        public int Revocations { get; private set; }
        public int RunRequests { get; private set; }
        public bool LoseCreationResponse { get; init; }
        public string? RecoveryPath { get; private set; }
        public bool RejectRecovery { get; init; }
        public string Events { get; set; } = "";
        private AccountDto _account = new() { AccountId = Guid.NewGuid(), DisplayName = "Test", Permissions = ["platform.moderate"], FamilyPolicy = new() { IsMinor = false, CanPublish = true, HostedAiEligible = true }, Profiles = [new() { Id = Guid.NewGuid(), DisplayName = "Personal" }, new() { Id = Guid.NewGuid(), DisplayName = "Farm" }] };
        public void RestrictAuthority() => _account = _account with { Permissions = [], FamilyPolicy = new(), Profiles = _account.Profiles.Select(profile => profile with { Role = "viewer", Revision = profile.Revision + 1 }).ToArray() };
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (Route?.Invoke(request, ct) is { } routed) return routed;
            if (request.RequestUri!.AbsolutePath.EndsWith("/revoke", StringComparison.Ordinal))
            { Revocations++; return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent)); }
            var path = request.RequestUri.AbsolutePath;
            if (path.EndsWith("/password", StringComparison.Ordinal))
            { RecoveryPath = path; return Task.FromResult(new HttpResponseMessage(RejectRecovery ? HttpStatusCode.Forbidden : HttpStatusCode.NoContent)); }
            if (path.EndsWith("/providers", StringComparison.Ordinal)) return Json(JsonSerializer.Serialize(new[] { new ProviderCapabilities { Id = "test", Available = true, Recipients = new(1, new string('a', 64), "https://model.invalid", null, false, false) } }, PlatformJsonContext.Default.ProviderCapabilitiesArray));
            if (path.EndsWith("/runs", StringComparison.Ordinal))
            { RunRequests++; if (LoseCreationResponse) throw new HttpRequestException("Simulated loss after server may have accepted creation"); return Json(JsonSerializer.Serialize(new AssistantRunDto(Guid.NewGuid(), "queued", Guid.NewGuid()), PlatformJsonContext.Default.AssistantRunDto)); }
            if (path.EndsWith("/events", StringComparison.Ordinal)) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Events, System.Text.Encoding.UTF8, "text/event-stream") });
            AccountRequests++; return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(_account, PlatformJsonContext.Default.AccountDto), System.Text.Encoding.UTF8, "application/json") });
        }
        private static Task<HttpResponseMessage> Json(string value) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(value, System.Text.Encoding.UTF8, "application/json") });
    }
}
