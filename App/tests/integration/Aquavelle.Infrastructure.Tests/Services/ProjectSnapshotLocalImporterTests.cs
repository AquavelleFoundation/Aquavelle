// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Aquavelle.Application.Interfaces;
using Aquavelle.Domain.Enums;
using Aquavelle.Infrastructure.Data;
using Aquavelle.Infrastructure.Services;
using Aquavelle.Platform.Client;
using Aquavelle.Platform.Contracts;
using Innvt.Framework.Core.Archives;
using Innvt.Framework.Core.Lifetime;
using Microsoft.Data.Sqlite;

namespace Aquavelle.Infrastructure.Tests.Services;

public sealed class ProjectSnapshotLocalImporterTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "Aquavelle-snapshot-import-" + Guid.NewGuid().ToString("N"));

    private string DatabasePath => Path.Combine(_directory, "aquavelle.db");

    public void Dispose()
    {
        using var pool = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = DatabasePath }.ToString());
        SqliteConnection.ClearPool(pool);
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    private static ProjectExportSnapshotDto CreateSnapshot(Guid? projectId = null, long revision = 7)
    {
        var pid = projectId ?? Guid.NewGuid();
        var acct = Guid.NewGuid();
        var profile = Guid.NewGuid();
        var now = DateTimeOffset.Parse("2026-12-17T08:00:00Z");
        return new ProjectExportSnapshotDto(
            Format: ProjectSnapshotInspector.Format,
            SchemaVersion: 1,
            AccountId: acct,
            OwnerProfileId: profile,
            ProjectId: pid,
            Revision: revision,
            UpdatedAtUtc: now,
            CapturedAtUtc: now,
            Project: new ProjectExportDataDto(
                Name: "Wetland Restoration",
                Description: "Field notes and baseline plan.",
                Notes: "Private field journal note.",
                Plan: "Phase 1 contour bund repair.",
                Language: "en",
                Tasks:
                [
                    new ProjectTaskDto(Guid.NewGuid(), "Survey inlet siltation", Completed: true),
                    new ProjectTaskDto(Guid.NewGuid(), "Log water clarity reading", Completed: false),
                ],
                Observations:
                [
                    new ManualObservationDto(Guid.NewGuid(), "Dissolved oxygen", 6.8, "mg/L", "Morning manual probe.", now.AddHours(-2)),
                ],
                Media:
                [
                    new ProjectExportMediaDto(Guid.NewGuid(), 4, 2, "bund-site.jpg", "image/jpeg", 20480, "ready"),
                ]),
            Coverage: new ProjectExportCoverageDto(
                SavedProjectIncluded: true,
                TasksIncluded: true,
                ManualObservationsIncluded: true,
                AttachmentMetadataIncluded: true,
                AttachmentBytesIncluded: false,
                UnsavedDraftsIncluded: false,
                PublicationsIncluded: false,
                ConversationAndAccountHistoryIncluded: false));
    }

    private static ProjectSnapshotImportRequest ToImportRequest(ProjectExportSnapshotDto snapshot) => new(
        Format: snapshot.Format,
        SchemaVersion: snapshot.SchemaVersion,
        ProjectId: snapshot.ProjectId,
        Revision: snapshot.Revision,
        Name: snapshot.Project.Name,
        Description: snapshot.Project.Description,
        Notes: snapshot.Project.Notes,
        Plan: snapshot.Project.Plan,
        SavedProjectIncluded: snapshot.Coverage.SavedProjectIncluded,
        AttachmentBytesIncluded: snapshot.Coverage.AttachmentBytesIncluded,
        Tasks: snapshot.Project.Tasks.Select(t => new ProjectSnapshotImportTask(t.Id, t.Title, t.Completed)).ToArray(),
        Observations: snapshot.Project.Observations.Select(o => new ProjectSnapshotImportObservation(o.Id, o.Subject, o.Value, o.Unit, o.Notes, o.ObservedAtUtc)).ToArray(),
        Attachments: snapshot.Project.Media.Select(m => new ProjectSnapshotImportAttachment(m.Id, m.Revision, m.ContentRevision, m.FileName, m.ContentType, m.SizeBytes, m.Status)).ToArray());

    [Fact]
    public async Task ImportAsync_AtomicallyCreatesProjectEntriesExcludesAttachmentsAndSupportsConflictPolicies()
    {
        var factory = new LocalDatabaseFactory(DatabasePath, false, null);
        await new DatabaseInitializationService(factory).InitializeAsync();
        var importer = new ProjectSnapshotLocalImporter(factory);
        var workspace = new LocalWorkspaceService(factory);
        var snapshot = CreateSnapshot();

        var first = await importer.ImportAsync(ToImportRequest(snapshot), ProjectSnapshotImportConflictPolicy.ImportAsNewCopy);
        Assert.True(first.Imported);
        Assert.False(first.SkippedDuplicate);
        Assert.NotNull(first.LocalProjectId);
        Assert.Equal(2, first.TaskCount);
        Assert.Equal(1, first.ObservationCount);
        Assert.Equal(1, first.AttachmentMetadataNotedCount);
        Assert.True(first.AttachmentBytesExcluded);
        Assert.True(first.SecretsExcluded);

        var projects = await workspace.GetProjectsAsync();
        var importedProject = Assert.Single(projects);
        Assert.Equal("Wetland Restoration", importedProject.Title);
        Assert.Contains(first.ProvenanceMarker, importedProject.Description);

        var entries = await workspace.GetEntriesAsync(importedProject.Id);
        Assert.Equal(6, entries.Count); // 1 Note + 1 Plan + 2 Tasks + 1 Observation + 1 Attachment-descriptions note
        var completedTask = Assert.Single(entries, e => e.Kind == WorkspaceEntryKind.Task && e.Title == "Survey inlet siltation");
        Assert.True(completedTask.IsCompleted);
        var openTask = Assert.Single(entries, e => e.Kind == WorkspaceEntryKind.Task && e.Title == "Log water clarity reading");
        Assert.False(openTask.IsCompleted);
        foreach (var entry in entries)
            Assert.Empty(await workspace.GetAttachmentsAsync(entry.Id));

        var skipped = await importer.ImportAsync(ToImportRequest(snapshot), ProjectSnapshotImportConflictPolicy.SkipIfDuplicateProvenance);
        Assert.False(skipped.Imported);
        Assert.True(skipped.SkippedDuplicate);
        Assert.Single(await workspace.GetProjectsAsync());

        var secondCopy = await importer.ImportAsync(ToImportRequest(snapshot), ProjectSnapshotImportConflictPolicy.ImportAsNewCopy);
        Assert.True(secondCopy.Imported);
        Assert.Equal(2, (await workspace.GetProjectsAsync()).Count);
    }

    [Fact]
    public async Task ImportAsync_InvalidSnapshotFailsClosedWithoutMutatingExistingProjects()
    {
        var factory = new LocalDatabaseFactory(DatabasePath, false, null);
        await new DatabaseInitializationService(factory).InitializeAsync();
        var workspace = new LocalWorkspaceService(factory);
        await workspace.SaveProjectAsync(null, "Existing Local Work", "Do not touch");
        var importer = new ProjectSnapshotLocalImporter(factory);

        var badCoverage = CreateSnapshot() with
        {
            Coverage = new ProjectExportCoverageDto(true, true, true, true, AttachmentBytesIncluded: true, false, false, false)
        };
        await Assert.ThrowsAsync<InvalidDataException>(() => importer.ImportAsync(ToImportRequest(badCoverage)));
        Assert.Single(await workspace.GetProjectsAsync());
    }

    [Fact]
    public async Task LoopbackHttp_ServerWire_ExportScopeAndSnapshot_DecryptsOpaqueV1_AndImportsAtomically()
    {
        using var tcp = new TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        var port = ((IPEndPoint)tcp.LocalEndpoint).Port;
        tcp.Stop();

        var baseUri = new Uri($"http://127.0.0.1:{port}/");
        var snapshot = CreateSnapshot();
        var preview = new ProjectExportPreviewDto(
            snapshot.OwnerProfileId,
            snapshot.ProjectId,
            snapshot.Revision,
            snapshot.UpdatedAtUtc,
            snapshot.Project.Tasks.Length,
            snapshot.Project.Observations.Length,
            snapshot.Project.Media,
            ProtectedDownloadAvailable: false);

        using var listener = new HttpListener();
        listener.Prefixes.Add(baseUri.ToString());
        listener.Start();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var scopeRequests = 0;
        var snapshotRequests = 0;

        var serverTask = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try { ctx = await listener.GetContextAsync().WaitAsync(cts.Token); }
                catch { break; }

                ctx.Response.Headers["Cache-Control"] = "private, no-store";
                var path = ctx.Request.Url?.AbsolutePath ?? "";
                if (path.EndsWith("/export-scope", StringComparison.Ordinal))
                {
                    scopeRequests++;
                    var json = JsonSerializer.SerializeToUtf8Bytes(preview, PlatformJsonContext.Default.ProjectExportPreviewDto);
                    ctx.Response.ContentType = "application/json; charset=utf-8";
                    ctx.Response.ContentLength64 = json.Length;
                    await ctx.Response.OutputStream.WriteAsync(json, cts.Token);
                }
                else if (path.EndsWith("/export-snapshot", StringComparison.Ordinal))
                {
                    snapshotRequests++;
                    var json = JsonSerializer.SerializeToUtf8Bytes(snapshot, PlatformJsonContext.Default.ProjectExportSnapshotDto);
                    ctx.Response.ContentType = "application/json; charset=utf-8";
                    ctx.Response.ContentLength64 = json.Length;
                    await ctx.Response.OutputStream.WriteAsync(json, cts.Token);
                }
                else
                {
                    ctx.Response.StatusCode = 404;
                }
                ctx.Response.Close();
            }
        }, cts.Token);

        try
        {
            using var http = new HttpClient { BaseAddress = baseUri };
            var client = new PlatformClient(http, _ => Task.FromResult<string?>("loopback-token"), () => snapshot.OwnerProfileId);

            var receivedPreview = await client.PreviewProjectExportAsync(snapshot.ProjectId, snapshot.Revision, cts.Token);
            Assert.Equal(snapshot.ProjectId, receivedPreview.ProjectId);

            var receivedSnapshot = await client.ReadProjectExportSnapshotAsync(snapshot.ProjectId, snapshot.Revision, cts.Token);
            var plaintext = JsonSerializer.SerializeToUtf8Bytes(receivedSnapshot, PlatformJsonContext.Default.ProjectExportSnapshotDto);
            var passwordBytes = Encoding.UTF8.GetBytes("wave17-loopback-export-pass");
            var op = new PasswordContainerOperation(PasswordContainerProfile.OpaqueV1, ProjectSnapshotInspector.MaximumUtf8Bytes, new OperationLocalExceptionKeeper());
            var opaqueBytes = op.Protect(plaintext, passwordBytes, cts.Token);

            Directory.CreateDirectory(_directory);
            var filePath = Path.Combine(_directory, "exported.aquavelle-project");
            await File.WriteAllBytesAsync(filePath, opaqueBytes, cts.Token);

            var fileBytes = await File.ReadAllBytesAsync(filePath, cts.Token);
            var unprotectOp = new PasswordContainerOperation(PasswordContainerProfile.OpaqueV1, ProjectSnapshotInspector.MaximumUtf8Bytes, new OperationLocalExceptionKeeper());
            var decrypted = unprotectOp.Unprotect(fileBytes, passwordBytes, cts.Token);
            var validated = ProjectSnapshotInspector.ParseValidatedSnapshot(decrypted);

            var factory = new LocalDatabaseFactory(DatabasePath, false, null);
            await new DatabaseInitializationService(factory).InitializeAsync(cts.Token);
            var importer = new ProjectSnapshotLocalImporter(factory);
            var result = await importer.ImportAsync(ToImportRequest(validated), ProjectSnapshotImportConflictPolicy.SkipIfDuplicateProvenance, cts.Token);

            Assert.True(result.Imported);
            Assert.Equal(1, scopeRequests);
            Assert.Equal(1, snapshotRequests);

            var workspace = new LocalWorkspaceService(factory);
            var localProject = Assert.Single(await workspace.GetProjectsAsync(cts.Token));
            Assert.Equal("Wetland Restoration", localProject.Title);
            Assert.Equal(6, (await workspace.GetEntriesAsync(localProject.Id, cts.Token)).Count);
        }
        finally
        {
            cts.Cancel();
            listener.Stop();
            await serverTask;
        }
    }
}
