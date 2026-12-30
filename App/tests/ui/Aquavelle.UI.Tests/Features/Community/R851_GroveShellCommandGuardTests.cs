// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Text.Json;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Domain.Enums;
using Aquavelle.Platform.Contracts;
using Aquavelle.Platform.Contracts.Media;
using Aquavelle.Presentation.Preferences;
using Aquavelle.UI.Features.Community;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Profile;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Platform;
using Aquavelle.UI.Shell;
using Aquavelle.UI.Views;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Innvt.Framework.Avalonia.Controls;
using Innvt.Framework.Core.Layout;
using Innvt.Framework.Modules.Chat;
using Microsoft.Extensions.Logging.Abstractions;

namespace Aquavelle.UI.Tests.Features.Community;

public sealed class R851_GroveShellCommandGuardTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "Aquavelle-r851-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    [AvaloniaFact]
    public async Task GroveChatCommandsAreGuardedBySharedShellPresentationCommandScope()
    {
        Directory.CreateDirectory(_directory);
        var clock = new TestClock();
        var gateway = new TestGateway();
        var session = new CloudSessionViewModel(new TestAuth(clock), Path.Combine(_directory, "gw.json"),
            uri => new HttpClient(gateway) { BaseAddress = uri }, clock)
        {
            Gateway = "https://gateway.example/",
            Issuer = "https://gateway.example",
            ClientId = "native",
            RedirectUri = "http://127.0.0.1:54123/oauth/callback"
        };
        await session.ConfigureCommand.ExecuteAsync(null);
        await session.SignInCommand.ExecuteAsync(null);

        var files = new TestFiles();
        var workspace = new PlatformWorkspace(
            new AppLocaleService(Path.Combine(_directory, "locale.json")),
            session,
            new TestLocalWorkspace(),
            files,
            files,
            files,
            new TestPlayback(),
            new ConnectedDraftStore(new TestSecureStorage(), Path.Combine(_directory, "drafts")));

        var profile = new LocalProfileViewModel(new TestAppInfo(), new TestInit(), new TestProfiles(), new TestAccessibility(),
            NullLogger<LocalProfileViewModel>.Instance);
        var appearance = new AppearanceViewModel(new TestPreferences(), new ManualVisualEnvironment());
        using var main = new MainViewModel(profile, appearance, workspace);
        var window = new Window { Width = 440, Height = 820, Content = new MainView(main) };

        try
        {
            await main.InitializeAsync();
            window.Show();
            Settle(window);

            Assert.True(main.Navigate("community"));
            Settle(window);

            var view = window.GetVisualDescendants().OfType<CommunityView>().Single();
            var messagesExpander = view.GetLogicalDescendants().OfType<Expander>()
                .Single(e => Equals(e.Header, AppText.Get("ui.consent.based.messages")));
            messagesExpander.IsExpanded = true;
            Settle(window);

            var chat = view.FindControl<ChatView>("GroveChat")!;
            var adapter = Assert.IsType<GroveChatPresentation>(chat.Presentation);
            var refreshCommand = adapter.Composer!.RefreshCommand;

            Assert.True(adapter.IsAdmitted);
            Assert.True(refreshCommand.CanExecute(null));

            // Opening the compact Assistant overlay must block Grove chat command execution via PresentationCommandScope.
            main.OpenAssistantCommand.Execute(null);
            Settle(window);
            Assert.True(main.IsAssistantOpen);
            Assert.False(refreshCommand.CanExecute(null));

            var callsBeforeBlockedOverlay = gateway.ConversationRequests;
            refreshCommand.Execute(null);
            Settle(window);
            Assert.Equal(callsBeforeBlockedOverlay, gateway.ConversationRequests);

            // Closing the overlay re-admits the Grove composer command cleanly.
            main.CloseAssistantCommand.Execute(null);
            Settle(window);
            Assert.False(main.IsAssistantOpen);
            Assert.True(refreshCommand.CanExecute(null));

            refreshCommand.Execute(null);
            await Task.Delay(30, TestContext.Current.CancellationToken);
            Settle(window);
            Assert.True(gateway.ConversationRequests >= callsBeforeBlockedOverlay + 1);

            // Navigating away detaches CommunityView, closing its PresentationCommandScope and retiring the old command.
            var callsAfterNavigateAway = gateway.ConversationRequests;
            Assert.True(main.Navigate("home"));
            Settle(window);
            Assert.False(refreshCommand.CanExecute(null));
            refreshCommand.Execute(null);
            Settle(window);
            Assert.Equal(callsAfterNavigateAway, gateway.ConversationRequests);
        }
        finally
        {
            window.Close();
        }
    }

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private sealed class TestClock : TimeProvider { public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow; }

    private sealed class TestAuth(TestClock clock) : ICloudAuthorizationService
    {
        public Task<CloudSessionTokens?> RestoreAsync(CloudConnectionOptions options, CancellationToken ct = default) => Task.FromResult<CloudSessionTokens?>(null);
        public Task<CloudSessionTokens> SignInAsync(CloudConnectionOptions options, CancellationToken ct = default) => Task.FromResult(new CloudSessionTokens("tok", "ref", clock.GetUtcNow().AddMinutes(10)));
        public Task<CloudSessionTokens> RefreshAsync(CloudConnectionOptions options, CloudSessionTokens tokens, CancellationToken ct = default) => Task.FromResult(tokens);
        public Task SignOutAsync(CloudConnectionOptions options, CloudSessionTokens? tokens, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class TestGateway : HttpMessageHandler
    {
        public int ConversationRequests { get; private set; }
        private readonly AccountDto _account = new()
        {
            AccountId = Guid.NewGuid(),
            DisplayName = "Adult",
            AgeBand = "adult",
            Permissions = [],
            FamilyPolicy = new() { IsMinor = false, CanPublish = true, CanMessage = true },
            Profiles = [new() { Id = Guid.NewGuid(), DisplayName = "Personal" }],
        };
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/conversations", StringComparison.Ordinal))
            {
                ConversationRequests++;
                var page = JsonSerializer.Serialize(new Page<ConversationDto>([], null, null), PlatformJsonContext.Default.ConversationPage);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(page, System.Text.Encoding.UTF8, "application/json") });
            }
            var accountJson = JsonSerializer.Serialize(_account, PlatformJsonContext.Default.AccountDto);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(accountJson, System.Text.Encoding.UTF8, "application/json") });
        }
    }

    private sealed class TestLocalWorkspace : ILocalWorkspaceService
    {
        public Task<IReadOnlyList<LocalProjectDto>> GetProjectsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<LocalProjectDto>>([]);
        public Task<LocalProjectDto> SaveProjectAsync(Guid? id, string title, string description, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<WorkspaceEntryDto>> GetEntriesAsync(Guid projectId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<WorkspaceEntryDto>>([]);
        public Task<WorkspaceEntryDto> SaveEntryAsync(Guid? id, Guid projectId, WorkspaceEntryKind kind, string title, string body, bool isCompleted, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteEntryAsync(Guid id, CancellationToken ct = default) => Task.CompletedTask;
        public Task DeleteProjectAsync(Guid id, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<LocalAttachmentDto>> GetAttachmentsAsync(Guid entryId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<LocalAttachmentDto>>([]);
        public Task<LocalAttachmentDto> AddAttachmentAsync(Guid entryId, string fileName, string contentType, Stream source, CancellationToken ct = default) => throw new NotSupportedException();
        public Task CopyAttachmentAsync(Guid attachmentId, Stream destination, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteAttachmentAsync(Guid attachmentId, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class TestFiles : ILocalAttachmentFiles, IWorkspaceArchiveFiles, IWorkspaceArchiveService
    {
        public Task<ChosenAttachment?> ChooseAttachmentAsync(CancellationToken ct = default) => Task.FromResult<ChosenAttachment?>(null);
        public Task<LocalAttachmentExportResult> SaveAttachmentAsync(string fileName, Stream completedContent, CancellationToken ct = default) => Task.FromResult(new LocalAttachmentExportResult(false));
        public Task<WorkspaceArchiveExportResult> SaveExportAsync(Stream encryptedArchive, CancellationToken ct = default) => Task.FromResult(new WorkspaceArchiveExportResult(false));
        public Task<Stream?> ChooseRestoreAsync(CancellationToken ct = default) => Task.FromResult<Stream?>(null);
        public Task ExportAsync(Stream destination, string password, CancellationToken ct = default) => Task.CompletedTask;
        public Task<WorkspaceRestorePreview> PreviewRestoreAsync(Stream source, string password, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkspaceRestoreResult> RestoreAsync(WorkspaceRestorePreview preview, bool restorePreferences, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class TestSecureStorage : ISecureStorageService
    {
        public Task<string?> GetAsync(string key) => Task.FromResult<string?>(null);
        public Task SetAsync(string key, string value) => Task.CompletedTask;
        public Task<bool> RemoveAsync(string key) => Task.FromResult(true);
    }

    private sealed class TestPlayback : IMediaPlayback
    {
        public MediaPlaybackAvailability Availability => new(false, "Unused");
        public Task OpenAsync(MediaPlaybackRequest request, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task PauseAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task CloseAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class TestAppInfo : IAppInfoService { public AppStatusDto GetStatus() => new("Aquavelle", "0.2.0", "/tmp/test.db"); }
    private sealed class TestInit : IDatabaseInitializationService { public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask; }
    private sealed class TestAccessibility : IAccessibilityService { public double FontScale => 1.0; public event EventHandler? FontScaleChanged { add { } remove { } } }
    private sealed class TestPreferences : IPresentationPreferenceStore
    {
        public Task<PresentationPreferences> LoadAsync(CancellationToken ct = default) => Task.FromResult(new PresentationPreferences());
        public Task SaveAsync(PresentationPreferences preferences, CancellationToken ct = default) => Task.CompletedTask;
    }
    private sealed class TestProfiles : ILocalProfileService
    {
        private readonly AppProfileDto _p = new(Guid.NewGuid(), "Local user", Currency.INR, DateTime.UtcNow);
        public Task<AppProfileDto> GetAsync(CancellationToken ct = default) => Task.FromResult(_p);
        public Task<AppProfileDto> SaveAsync(string displayName, Currency preferredCurrency, CancellationToken ct = default) => Task.FromResult(_p);
    }
}
