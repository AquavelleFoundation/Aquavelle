// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Assistant.Core;
using Aquavelle.Platform.Contracts;
using Aquavelle.Presentation.Assistant;
using Aquavelle.Presentation.Controls;
using Aquavelle.Presentation.Design;
using Aquavelle.Presentation.Preferences;
using Aquavelle.Presentation.Shell;
using Aquavelle.UI;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Projects;
using Aquavelle.UI.Features.Workspace;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Platform;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Tests.Features.Workspace;

public sealed class R1025_R1042_ProtectedExportToLocalImportE2ETests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "Aquavelle-r1025-e2e-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    [AvaloniaFact]
    public async Task LoopbackHttpProtectedExportWritesOpaqueV1FileThenRecoveryInspectsAndImportsLocallyOnButtonClick()
    {
        Directory.CreateDirectory(_directory);
        var projectId = Guid.NewGuid();
        var accountId = Guid.NewGuid();
        var profileId = Guid.NewGuid();
        var now = DateTimeOffset.Parse("2026-12-17T08:00:00Z");

        var snapshot = new ProjectExportSnapshotDto(
            Format: ProjectSnapshotInspector.Format,
            SchemaVersion: 1,
            AccountId: accountId,
            OwnerProfileId: profileId,
            ProjectId: projectId,
            Revision: 9,
            UpdatedAtUtc: now,
            CapturedAtUtc: now,
            Project: new ProjectExportDataDto(
                Name: "Loopback Watershed",
                Description: "Exported from loopback API",
                Notes: "Manual survey notes",
                Plan: "Restore check dams",
                Language: "en",
                Tasks: [new ProjectTaskDto(Guid.NewGuid(), "Check spillway", Completed: true)],
                Observations: [new ManualObservationDto(Guid.NewGuid(), "Turbidity", 4.2, "NTU", "Clear flow", now)],
                Media: [new ProjectExportMediaDto(Guid.NewGuid(), 2, 1, "weir.png", "image/png", 1024, "ready")]),
            Coverage: new ProjectExportCoverageDto(true, true, true, true, false, false, false, false));

        var preview = new ProjectExportPreviewDto(
            profileId,
            projectId,
            9,
            now,
            snapshot.Project.Tasks.Length,
            snapshot.Project.Observations.Length,
            snapshot.Project.Media,
            ProtectedDownloadAvailable: false);

        var account = new AccountDto
        {
            AccountId = accountId,
            DisplayName = "Loopback Owner",
            AgeBand = "adult",
            Permissions = [],
            FamilyPolicy = new() { IsMinor = false, CanPublish = true, CanMessage = true },
            Profiles = [new ProfileDto { Id = profileId, DisplayName = "Field Profile", Kind = "personal" }],
        };
        var projectsPage = new Page<ProjectDto>(
            [new ProjectDto(projectId, profileId, "Loopback Watershed", "Exported from loopback API", "Manual survey notes", "Restore check dams", "en", 9, now, snapshot.Project.Tasks, snapshot.Project.Observations, [])],
            null,
            null);

        using var tcp = new TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        var port = ((IPEndPoint)tcp.LocalEndpoint).Port;
        tcp.Stop();
        var baseUri = $"http://127.0.0.1:{port}/";

        using var listener = new HttpListener();
        listener.Prefixes.Add(baseUri);
        listener.Start();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var serverTask = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try { ctx = await listener.GetContextAsync().WaitAsync(cts.Token); }
                catch { break; }

                ctx.Response.Headers["Cache-Control"] = "private, no-store";
                var path = ctx.Request.Url?.AbsolutePath ?? "";
                byte[] payload;
                if (path.EndsWith("/identity/me", StringComparison.Ordinal))
                    payload = JsonSerializer.SerializeToUtf8Bytes(account, PlatformJsonContext.Default.AccountDto);
                else if (path.EndsWith("/app-services/projects", StringComparison.Ordinal))
                    payload = JsonSerializer.SerializeToUtf8Bytes(projectsPage, PlatformJsonContext.Default.ProjectPage);
                else if (path.EndsWith("/export-scope", StringComparison.Ordinal))
                    payload = JsonSerializer.SerializeToUtf8Bytes(preview, PlatformJsonContext.Default.ProjectExportPreviewDto);
                else if (path.EndsWith("/export-snapshot", StringComparison.Ordinal))
                    payload = JsonSerializer.SerializeToUtf8Bytes(snapshot, PlatformJsonContext.Default.ProjectExportSnapshotDto);
                else
                {
                    ctx.Response.StatusCode = 404;
                    ctx.Response.Close();
                    continue;
                }

                ctx.Response.ContentType = "application/json; charset=utf-8";
                ctx.Response.ContentLength64 = payload.Length;
                await ctx.Response.OutputStream.WriteAsync(payload, cts.Token);
                ctx.Response.Close();
            }
        }, cts.Token);

        try
        {
            var savedFilePath = Path.Combine(_directory, "loopback-export.aquavelle-project");
            var clock = new TestClock();
            using var session = new CloudSessionViewModel(new TestAuth(clock), Path.Combine(_directory, "session.json"),
                uri => new HttpClient { BaseAddress = uri }, clock)
            {
                Gateway = baseUri,
                Issuer = baseUri.TrimEnd('/'),
                ClientId = "native",
                RedirectUri = "http://127.0.0.1:54123/oauth/callback"
            };
            await session.ConfigureCommand.ExecuteAsync(null);
            await session.SignInCommand.ExecuteAsync(null);
            Assert.True(session.IsSignedIn);

            var fileBridge = new DiskBridge(savedFilePath);
            using var projectsVm = new CloudProjectsViewModel(session, new AppLocaleService(Path.Combine(_directory, "lang.json")), fileBridge, fileBridge);
            await projectsVm.RefreshCommand.ExecuteAsync(null);
            projectsVm.Selected = Assert.Single(projectsVm.Projects);
            projectsVm.ProtectedExportPassword = "loopback-e2e-password";
            await projectsVm.ExportProtectedProjectCommand.ExecuteAsync(null);

            Assert.True(File.Exists(savedFilePath));
            Assert.Empty(projectsVm.ProtectedExportPassword);

            var importer = new RecordingImporter();
            var archives = new UnusedArchives();
            using var recovery = new WorkspaceRecoveryViewModel(archives, fileBridge, fileBridge, importer)
            {
                ProtectedProjectPassword = "loopback-e2e-password"
            };
            var model = new TestShellModel(recovery);
            var shell = new WorkspaceShell();
            var window = new Window { Width = 1100, Height = 900, Content = shell };
            var restoredEvents = 0;
            recovery.Restored += (_, _) => restoredEvents++;

            try
            {
                shell.PublishSource(model, moduleViewFactory: ViewLocator.CreateOwnedModule);
                window.Show();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();

                var view = shell.GetVisualDescendants().OfType<WorkspaceRecoveryView>().Single();

                await recovery.InspectProtectedProjectSnapshotCommand.ExecuteAsync(null);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                Assert.True(recovery.HasProtectedProjectInspection);
                Assert.True(recovery.CanImportProtectedSnapshotLocally);
                Assert.Equal("Loopback Watershed", recovery.ProtectedProjectInspection!.ClaimedProjectName);

                var importButton = view.FindControl<Button>("ImportProtectedProjectSnapshotAction")!;
                Assert.IsType<PresentationCommandSlot>(importButton.Command);
                Assert.True(importButton.IsEffectivelyVisible);
                importButton.BringIntoView();
                Dispatcher.UIThread.RunJobs();
                new ButtonAutomationPeer(importButton).Invoke();
                if (recovery.ImportProtectedProjectLocallyCommand.ExecutionTask is { } importTask)
                    await importTask;
                Dispatcher.UIThread.RunJobs();

                Assert.Equal(1, restoredEvents);
                var firstImport = Assert.Single(importer.Imports);
                Assert.Equal(projectId, firstImport.Snapshot.ProjectId);
                Assert.Equal(ProjectSnapshotImportConflictPolicy.ImportAsNewCopy, firstImport.Policy);
                Assert.True(recovery.LastSnapshotImportResult!.AttachmentBytesExcluded);
                Assert.True(recovery.LastSnapshotImportResult.SecretsExcluded);

                recovery.SkipDuplicateSnapshotImports = true;
                await recovery.ImportProtectedProjectLocallyCommand.ExecuteAsync(null);
                Assert.True(recovery.LastSnapshotImportResult.SkippedDuplicate);
                Assert.False(recovery.LastSnapshotImportResult.Imported);
                Assert.Single(importer.Imports);
            }
            finally
            {
                window.Close();
                model.Dispose();
            }
        }
        finally
        {
            cts.Cancel();
            listener.Stop();
            await serverTask;
        }
    }

    private sealed class RecordingImporter : IProjectSnapshotLocalImporter
    {
        public List<(ProjectSnapshotImportRequest Snapshot, ProjectSnapshotImportConflictPolicy Policy)> Imports { get; } = [];
        private readonly HashSet<(Guid ProjectId, long Revision)> _importedKeys = [];

        public Task<ProjectSnapshotImportResult> ImportAsync(ProjectSnapshotImportRequest snapshot, ProjectSnapshotImportConflictPolicy conflictPolicy = ProjectSnapshotImportConflictPolicy.ImportAsNewCopy, CancellationToken ct = default)
        {
            var marker = $"[Imported from connected project {snapshot.ProjectId:D} revision {snapshot.Revision}]";
            if (conflictPolicy == ProjectSnapshotImportConflictPolicy.SkipIfDuplicateProvenance && _importedKeys.Contains((snapshot.ProjectId, snapshot.Revision)))
            {
                return Task.FromResult(new ProjectSnapshotImportResult(false, true, null, snapshot.ProjectId, snapshot.Revision, 0, 0, 0, 0, true, true, marker));
            }
            _importedKeys.Add((snapshot.ProjectId, snapshot.Revision));
            Imports.Add((snapshot, conflictPolicy));
            return Task.FromResult(new ProjectSnapshotImportResult(true, false, Guid.NewGuid(), snapshot.ProjectId, snapshot.Revision,
                snapshot.Tasks.Count + snapshot.Observations.Count + 2,
                snapshot.Tasks.Count, snapshot.Observations.Count, snapshot.Attachments.Count, true, true, marker));
        }
    }

    private sealed class DiskBridge(string filePath) : ILocalAttachmentFiles, IWorkspaceArchiveFiles
    {
        public Task<ChosenAttachment?> ChooseAttachmentAsync(CancellationToken ct = default)
        {
            Stream stream = File.OpenRead(filePath);
            return Task.FromResult<ChosenAttachment?>(new ChosenAttachment(Path.GetFileName(filePath), "application/octet-stream", stream));
        }

        public Task<LocalAttachmentExportResult> SaveAttachmentAsync(string fileName, Stream completedContent, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Stream?> ChooseRestoreAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkspaceArchiveExportResult> SaveExportAsync(Stream encryptedArchive, CancellationToken ct = default) => SaveExportAsync(encryptedArchive, WorkspaceExportKind.LocalBackup, ct);

        public async Task<WorkspaceArchiveExportResult> SaveExportAsync(Stream encryptedArchive, WorkspaceExportKind kind, CancellationToken ct = default)
        {
            Assert.Equal(WorkspaceExportKind.ProtectedConnectedProject, kind);
            await using var dst = File.Create(filePath);
            await encryptedArchive.CopyToAsync(dst, ct);
            return new WorkspaceArchiveExportResult(true);
        }
    }

    private sealed class UnusedArchives : IWorkspaceArchiveService
    {
        public Task ExportAsync(Stream destination, string password, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkspaceRestorePreview> PreviewRestoreAsync(Stream source, string password, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkspaceRestoreResult> RestoreAsync(WorkspaceRestorePreview preview, bool restorePreferences, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class TestClock : TimeProvider { public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow; }

    private sealed class TestAuth(TestClock clock) : ICloudAuthorizationService
    {
        public Task<CloudSessionTokens?> RestoreAsync(CloudConnectionOptions options, CancellationToken ct = default) => Task.FromResult<CloudSessionTokens?>(null);
        public Task<CloudSessionTokens> SignInAsync(CloudConnectionOptions options, CancellationToken ct = default) => Task.FromResult(new CloudSessionTokens("tok", "ref", clock.GetUtcNow().AddMinutes(10)));
        public Task<CloudSessionTokens> RefreshAsync(CloudConnectionOptions options, CloudSessionTokens tokens, CancellationToken ct = default) => Task.FromResult(tokens);
        public Task SignOutAsync(CloudConnectionOptions options, CloudSessionTokens? tokens, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class TestShellModel : WorkspaceShellViewModel
    {
        internal TestShellModel(WorkspaceRecoveryViewModel recovery)
            : base(new AppearanceViewModel(new NullPreferences(), new ManualVisualEnvironment()))
        {
            BodyFontSize = DesignMetrics.FontBody;
            Modules =
            [
                new("recovery", "Recovery", "Loopback E2E", recovery, "project"),
                new("other", "Other", "Other original", new TextBlock { Text = "Other" }, "home")
            ];
            Assistant = new AssistantPanelViewModel(new AquavelleAssistant(new CapabilityRegistry([])));
            SelectedModule = Modules[0];
        }
        public override string ProductLabel => "Loopback recovery import test";
        public override string ContextLabel => "Loopback";
    }

    private sealed class NullPreferences : IPresentationPreferenceStore
    {
        public Task<PresentationPreferences> LoadAsync(CancellationToken ct = default) => Task.FromResult(new PresentationPreferences());
        public Task SaveAsync(PresentationPreferences value, CancellationToken ct = default) => Task.CompletedTask;
    }
}
