// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Domain.Enums;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Shell;
using Avalonia.Headless.XUnit;

namespace Aquavelle.UI.Tests.Features.Connected;

public sealed partial class CloudSessionTests
{
    [AvaloniaFact]
    public async Task R1024_PlatformWorkspace_OperatingModes_LocalOnly_GatewayA_GatewayB_KeepLocalOperational_AndFailRemoteClosed()
    {
        var clock = new Clock();
        var auth = new ModeBoundaryAuthorization(clock);
        var requests = new List<(string Host, string? Auth, string? Profile, string Path, HttpMethod Method)>();

        var accountA = new AccountDto
        {
            AccountId = Guid.NewGuid(),
            DisplayName = "Gateway A user",
            Permissions = ["platform.moderate"],
            FamilyPolicy = new() { IsMinor = false, CanPublish = true, CanMessage = true, CanTrade = true, HostedAiEligible = true },
            Profiles = [new() { Id = Guid.NewGuid(), DisplayName = "Profile A" }]
        };
        var accountB = new AccountDto
        {
            AccountId = Guid.NewGuid(),
            DisplayName = "Gateway B user",
            Permissions = ["platform.moderate"],
            FamilyPolicy = new() { IsMinor = false, CanPublish = true, CanMessage = true, CanTrade = true, HostedAiEligible = true },
            Profiles = [new() { Id = Guid.NewGuid(), DisplayName = "Profile B" }]
        };

        var handler = new ModeBoundaryHandler(requests, accountA, accountB);
        using var session = new CloudSessionViewModel(
            auth,
            Path.Combine(_directory, "r1024-session.json"),
            uri => new HttpClient(handler) { BaseAddress = uri },
            clock);
        var localService = new OperatingModeLocalService();
        var archives = new OperatingModeArchives();
        var drafts = new ConnectedDraftStore(new SecureStorage(), Path.Combine(_directory, "r1024-drafts"));
        var workspace = new PlatformWorkspace(
            new AppLocaleService(Path.Combine(_directory, "r1024-locale.json")),
            session,
            localService,
            archives,
            archives,
            new NoFiles(),
            new NoPlayback(),
            drafts);

        try
        {
            await session.InitializeAsync();
            Assert.Null(session.Client);

            // 1. Offline / unconfigured: local workspace works; remote areas fail closed with zero requests.
            await workspace.Local.RefreshCommand.ExecuteAsync(null);
            workspace.Local.ProjectTitle = "Offline local watershed";
            workspace.Local.ProjectDescription = "Kept exclusively offline";
            await workspace.Local.SaveProjectCommand.ExecuteAsync(null);
            var localProject = Assert.Single(workspace.Local.Projects);
            Assert.Equal("Offline local watershed", localProject.Title);

            await workspace.Projects.RefreshCommand.ExecuteAsync(null);
            await workspace.Grove.RefreshCommand.ExecuteAsync(null);
            await workspace.Market.RefreshCommand.ExecuteAsync(null);
            await workspace.Atlas.RefreshCommand.ExecuteAsync(null);
            Assert.Empty(requests);

            // 2. Connect to Gateway A: remote operations route only to gateway-a with token-a; zero local upload.
            auth.Token = "token-gateway-a";
            session.Gateway = "https://gateway-a.example/";
            session.Issuer = "https://gateway-a.example";
            session.ClientId = "native";
            session.RedirectUri = "http://127.0.0.1:54123/oauth/callback";
            await session.ConfigureCommand.ExecuteAsync(null);
            await session.SignInCommand.ExecuteAsync(null);
            Assert.True(session.IsSignedIn);
            Assert.Equal("https://gateway-a.example/", session.ConfiguredGateway);

            workspace.Projects.Name = "Gateway A remote project";
            workspace.Grove.PostBody = "Gateway A private draft";
            workspace.Market.NewDraft();
            workspace.Market.Name = "Gateway A listing draft";
            workspace.Atlas.NewDocument();
            workspace.Atlas.Title = "Gateway A article draft";

            await workspace.Projects.RefreshCommand.ExecuteAsync(null);
            await workspace.Grove.RefreshCommand.ExecuteAsync(null);
            await workspace.Market.RefreshCommand.ExecuteAsync(null);
            await workspace.Atlas.RefreshCommand.ExecuteAsync(null);
            Assert.All(requests, r =>
            {
                Assert.Equal("gateway-a.example", r.Host);
                Assert.Equal("Bearer token-gateway-a", r.Auth);
            });
            Assert.DoesNotContain(requests, r => r.Method != HttpMethod.Get && !r.Path.EndsWith("/me", StringComparison.Ordinal));

            await drafts.WriteAsync("https://gateway-a.example/", accountA.AccountId, accountA.Profiles[0].Id,
                "atlas", new JsonObject { ["title"] = "Gateway A encrypted draft" }, CancellationToken.None);

            // 3. Switch to LocalOnly: local workspace stays operational; remote drafts cleared & remote calls fail closed.
            var countBeforeLocalOnly = requests.Count;
            await session.DisconnectCommand.ExecuteAsync(null);
            Assert.True(session.IsLocalOnly);
            Assert.Null(session.Client);
            Assert.Equal("", workspace.Projects.Name);
            Assert.Equal("", workspace.Grove.PostBody);
            Assert.Equal("", workspace.Market.Name);
            Assert.Equal("", workspace.Atlas.Title);

            workspace.Local.ProjectChoice = localProject;
            await workspace.Local.OpenProjectCommand.ExecuteAsync(null);
            workspace.Local.EntryTitle = "Local entry during LocalOnly";
            await workspace.Local.SaveEntryCommand.ExecuteAsync(null);
            Assert.Single(workspace.Local.Entries);

            await workspace.Projects.RefreshCommand.ExecuteAsync(null);
            await workspace.Grove.RefreshCommand.ExecuteAsync(null);
            await workspace.Market.RefreshCommand.ExecuteAsync(null);
            await workspace.Atlas.RefreshCommand.ExecuteAsync(null);
            Assert.Equal(countBeforeLocalOnly, requests.Count);

            // 4. Connect to Gateway B: zero token-a or gateway-a requests, zero cross-origin draft reuse, local untouched.
            var countBeforeGatewayB = requests.Count;
            auth.Token = "token-gateway-b";
            session.Gateway = "https://gateway-b.example/";
            session.Issuer = "https://gateway-b.example";
            await session.ConfigureCommand.ExecuteAsync(null);
            await session.SignInCommand.ExecuteAsync(null);
            Assert.False(session.IsLocalOnly);
            Assert.Equal("https://gateway-b.example/", session.ConfiguredGateway);
            Assert.Equal(accountB.AccountId, session.Account!.AccountId);

            var gatewayBDraft = await drafts.ReadAsync("https://gateway-b.example/", accountB.AccountId, accountB.Profiles[0].Id, "atlas", CancellationToken.None);
            Assert.Null(gatewayBDraft);

            await workspace.Projects.RefreshCommand.ExecuteAsync(null);
            await workspace.Grove.RefreshCommand.ExecuteAsync(null);
            await workspace.Market.RefreshCommand.ExecuteAsync(null);
            await workspace.Atlas.RefreshCommand.ExecuteAsync(null);

            var gatewayBRequests = requests.Skip(countBeforeGatewayB).ToArray();
            Assert.NotEmpty(gatewayBRequests);
            Assert.All(gatewayBRequests, r =>
            {
                Assert.Equal("gateway-b.example", r.Host);
                Assert.Equal("Bearer token-gateway-b", r.Auth);
                Assert.NotEqual("Bearer token-gateway-a", r.Auth);
            });
            Assert.Equal("Offline local watershed", Assert.Single(workspace.Local.Projects).Title);
            Assert.Equal("Local entry during LocalOnly", Assert.Single(workspace.Local.Entries).Title);
        }
        finally
        {
            workspace.Dispose();
        }
    }

    private sealed class ModeBoundaryAuthorization(Clock clock) : ICloudAuthorizationService
    {
        public string Token { get; set; } = "token-gateway-a";
        public Task<CloudSessionTokens?> RestoreAsync(CloudConnectionOptions options, CancellationToken ct = default)
            => Task.FromResult<CloudSessionTokens?>(null);
        public Task<CloudSessionTokens> SignInAsync(CloudConnectionOptions options, CancellationToken ct = default)
            => Task.FromResult(new CloudSessionTokens(Token, null, clock.GetUtcNow().AddHours(1)));
        public Task<CloudSessionTokens> RefreshAsync(CloudConnectionOptions options, CloudSessionTokens tokens, CancellationToken ct = default)
            => Task.FromResult(tokens);
        public Task SignOutAsync(CloudConnectionOptions options, CloudSessionTokens? tokens, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    private sealed class ModeBoundaryHandler(
        List<(string Host, string? Auth, string? Profile, string Path, HttpMethod Method)> requests,
        AccountDto accountA,
        AccountDto accountB) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var host = request.RequestUri!.Host;
            var path = request.RequestUri.AbsolutePath;
            var auth = request.Headers.Authorization?.ToString();
            var profile = request.Headers.TryGetValues("X-Aquavelle-Profile", out var values) ? values.FirstOrDefault() : null;
            requests.Add((host, auth, profile, path, request.Method));

            if (path.EndsWith("/me", StringComparison.Ordinal))
            {
                var account = host == "gateway-b.example" ? accountB : accountA;
                return Task.FromResult(ModeJson(account, PlatformJsonContext.Default.AccountDto));
            }
            if (path.EndsWith("/app-services/projects", StringComparison.Ordinal))
                return Task.FromResult(ModeJson(new Page<ProjectDto>([], null, null), PlatformJsonContext.Default.ProjectPage));
            if (path.EndsWith("/community/groups", StringComparison.Ordinal))
                return Task.FromResult(ModeJson(new Page<GroupDto>([], null, null), PlatformJsonContext.Default.GroupPage));
            if (path.EndsWith("/app-services/listings", StringComparison.Ordinal))
                return Task.FromResult(ModeJson(new Page<ListingDto>([], null, null), PlatformJsonContext.Default.ListingPage));
            if (path.EndsWith("/content/documents", StringComparison.Ordinal))
                return Task.FromResult(ModeJson(new Page<ContentDocumentDto>([], null, null), PlatformJsonContext.Default.DocumentPage));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"items\":[],\"nextCursor\":null}", Encoding.UTF8, "application/json")
            });
        }

        private static HttpResponseMessage ModeJson<T>(T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type) => new(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(value, type), Encoding.UTF8, "application/json")
        };
    }

    private sealed class OperatingModeLocalService : ILocalWorkspaceService
    {
        private readonly List<LocalProjectDto> _projects = [];
        private readonly List<WorkspaceEntryDto> _entries = [];
        public Task<IReadOnlyList<LocalProjectDto>> GetProjectsAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<LocalProjectDto>>(_projects.ToArray());
        public Task<LocalProjectDto> SaveProjectAsync(Guid? id, string title, string description, CancellationToken ct = default)
        {
            var project = new LocalProjectDto(id ?? Guid.NewGuid(), title, description, DateTime.UtcNow, DateTime.UtcNow);
            _projects.RemoveAll(item => item.Id == project.Id);
            _projects.Add(project);
            return Task.FromResult(project);
        }
        public Task<IReadOnlyList<WorkspaceEntryDto>> GetEntriesAsync(Guid projectId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<WorkspaceEntryDto>>(_entries.Where(item => item.ProjectId == projectId).ToArray());
        public Task<WorkspaceEntryDto> SaveEntryAsync(Guid? id, Guid projectId, WorkspaceEntryKind kind, string title, string body, bool isCompleted, CancellationToken ct = default)
        {
            var entry = new WorkspaceEntryDto(id ?? Guid.NewGuid(), projectId, kind, title, body, isCompleted, DateTime.UtcNow, DateTime.UtcNow);
            _entries.RemoveAll(item => item.Id == entry.Id);
            _entries.Add(entry);
            return Task.FromResult(entry);
        }
        public Task DeleteEntryAsync(Guid id, CancellationToken ct = default)
        {
            _entries.RemoveAll(item => item.Id == id);
            return Task.CompletedTask;
        }
        public Task DeleteProjectAsync(Guid id, CancellationToken ct = default)
        {
            _projects.RemoveAll(item => item.Id == id);
            return Task.CompletedTask;
        }
        public Task<IReadOnlyList<LocalAttachmentDto>> GetAttachmentsAsync(Guid entryId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<LocalAttachmentDto>>([]);
        public Task<LocalAttachmentDto> AddAttachmentAsync(Guid entryId, string fileName, string contentType, Stream source, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task CopyAttachmentAsync(Guid attachmentId, Stream destination, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task DeleteAttachmentAsync(Guid attachmentId, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class OperatingModeArchives : IWorkspaceArchiveService, IWorkspaceArchiveFiles
    {
        public Task ExportAsync(Stream destination, string password, CancellationToken ct = default) => Task.CompletedTask;
        public Task<WorkspaceRestorePreview> PreviewRestoreAsync(Stream source, string password, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task<WorkspaceRestoreResult> RestoreAsync(WorkspaceRestorePreview preview, bool restorePreferences, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task<WorkspaceArchiveExportResult> SaveExportAsync(Stream encryptedArchive, CancellationToken ct = default)
            => Task.FromResult(new WorkspaceArchiveExportResult(false));
        public Task<Stream?> ChooseRestoreAsync(CancellationToken ct = default) => Task.FromResult<Stream?>(null);
    }
}
