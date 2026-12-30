// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Services;
using Aquavelle.Domain.Enums;
using Aquavelle.Infrastructure.Data;
using Aquavelle.Infrastructure.Recovery;
using Aquavelle.Infrastructure.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Aquavelle.Infrastructure.Tests.Services;

public sealed class WorkspaceRecoveryTests
{
    [Fact]
    public async Task ReopenedWorkspaceAndEncryptedArchivePreserveEveryUtcTimestamp()
    {
        using var fixture = new Fixture(); await fixture.InitializeAsync();
        var profile = await new LocalProfileService(fixture.Factory).GetAsync();
        var workspace = new LocalWorkspaceService(fixture.Factory);
        var project = await workspace.SaveProjectAsync(null, "UTC notebook", "Local timestamps");
        var entry = await workspace.SaveEntryAsync(null, project.Id, WorkspaceEntryKind.Observation, "Water", "Observed locally", false);
        using var attachmentSource = new MemoryStream(new byte[] { 1, 2, 3 });
        var attachment = await workspace.AddAttachmentAsync(entry.Id, "observation.txt", "text/plain", attachmentSource);
        var reopenedFactory = new LocalDatabaseFactory(fixture.Path, false, null);
        var reopened = new LocalWorkspaceService(reopenedFactory);
        var reopenedProfile = await new LocalProfileService(reopenedFactory).GetAsync();
        var reopenedProject = Assert.Single(await reopened.GetProjectsAsync());
        var reopenedEntry = Assert.Single(await reopened.GetEntriesAsync(project.Id));
        var reopenedAttachment = Assert.Single(await reopened.GetAttachmentsAsync(entry.Id));
        var expectedDates = new[] { profile.CreatedAtUtc, project.CreatedAtUtc, project.UpdatedAtUtc,
            entry.CreatedAtUtc, entry.UpdatedAtUtc, attachment.CreatedAtUtc };
        var reopenedDates = new[] { reopenedProfile.CreatedAtUtc, reopenedProject.CreatedAtUtc, reopenedProject.UpdatedAtUtc,
            reopenedEntry.CreatedAtUtc, reopenedEntry.UpdatedAtUtc, reopenedAttachment.CreatedAtUtc };
        Assert.All(reopenedDates, date => Assert.Equal(DateTimeKind.Utc, date.Kind));
        Assert.Equal(expectedDates.Select(date => date.Ticks).ToArray(), reopenedDates.Select(date => date.Ticks).ToArray());
        Assert.Equal(profile, reopenedProfile); Assert.Equal(project, reopenedProject);
        Assert.Equal(entry, reopenedEntry); Assert.Equal(attachment, reopenedAttachment);

        var archives = new WorkspaceArchiveService(reopenedFactory); using var stream = new MemoryStream();
        await archives.ExportAsync(stream, "a long recovery password"); stream.Position = 0;
        var preview = await archives.PreviewRestoreAsync(stream, "a long recovery password");
        var archivedProject = Assert.Single(preview.Archive.Projects); var archivedEntry = Assert.Single(preview.Archive.Entries);
        var archivedAttachment = Assert.Single(preview.Archive.Attachments!);
        var archivedDates = new[] { preview.Archive.Preferences.CreatedAtUtc, archivedProject.CreatedAtUtc, archivedProject.UpdatedAtUtc,
            archivedEntry.CreatedAtUtc, archivedEntry.UpdatedAtUtc, archivedAttachment.CreatedAtUtc };
        Assert.All(archivedDates, date => Assert.Equal(DateTimeKind.Utc, date.Kind));
        Assert.Equal(expectedDates.Select(date => date.Ticks).ToArray(), archivedDates.Select(date => date.Ticks).ToArray());
    }

    [Fact]
    public async Task NonUtcArchiveDatesAreRejectedBeforeRestoreWrites()
    {
        using var fixture = new Fixture(); await fixture.InitializeAsync();
        var profile = await new LocalProfileService(fixture.Factory).GetAsync();
        var workspace = new LocalWorkspaceService(fixture.Factory);
        var project = await workspace.SaveProjectAsync(null, "Existing project", "Keep original work");
        var entry = await workspace.SaveEntryAsync(null, project.Id, WorkspaceEntryKind.Note, "Original note", "Keep original entry", false);
        var data = new byte[] { 1, 2, 3 };
        using var attachmentSource = new MemoryStream(data);
        var attachment = await workspace.AddAttachmentAsync(entry.Id, "note.txt", "text/plain", attachmentSource);
        var archiveAttachment = new ArchiveAttachmentDto(attachment.Id, entry.Id, attachment.FileName, attachment.ContentType, data, attachment.CreatedAtUtc);
        var archive = new WorkspaceArchive(1, DateTime.UtcNow, profile, [project], [entry], [archiveAttachment]);
        var archives = new WorkspaceArchiveService(fixture.Factory);
        foreach (var kind in new[] { DateTimeKind.Unspecified, DateTimeKind.Local })
        {
            var invalidArchives = new[]
            {
                archive with { Projects = [project with { CreatedAtUtc = DateTime.SpecifyKind(project.CreatedAtUtc, kind) }] },
                archive with { Entries = [entry with { CreatedAtUtc = DateTime.SpecifyKind(entry.CreatedAtUtc, kind) }] },
                archive with { Attachments = [archiveAttachment with { CreatedAtUtc = DateTime.SpecifyKind(attachment.CreatedAtUtc, kind) }] }
            };
            foreach (var invalidArchive in invalidArchives)
                await Assert.ThrowsAsync<ArgumentException>(() => archives.RestoreAsync(new WorkspaceRestorePreview(invalidArchive, 1, 1), false));
        }
        Assert.Equal(project, Assert.Single(await workspace.GetProjectsAsync()));
        Assert.Equal(entry, Assert.Single(await workspace.GetEntriesAsync(project.Id)));
        Assert.Equal(attachment, Assert.Single(await workspace.GetAttachmentsAsync(entry.Id)));
        Assert.Equal(profile, await new LocalProfileService(fixture.Factory).GetAsync());
    }

    [Fact]
    public async Task OriginalVersionOneProfileMigratesAndWorkspaceSurvivesReopening()
    {
        using var fixture = new Fixture(); var id = Guid.NewGuid();
        await using (var db = await fixture.Factory.CreateAsync())
        {
            await db.Database.ExecuteSqlRawAsync("CREATE TABLE app_profiles (Id TEXT NOT NULL PRIMARY KEY, DisplayName TEXT NOT NULL, PreferredCurrency TEXT NOT NULL, CreatedAtUtc TEXT NOT NULL);");
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO app_profiles VALUES ({id.ToString()}, {"Existing user"}, {"GBP"}, {DateTime.UtcNow});");
            await db.Database.ExecuteSqlRawAsync("PRAGMA user_version=1;");
        }
        await new DatabaseInitializationService(fixture.Factory).InitializeAsync();
        var preserved = await new LocalProfileService(fixture.Factory).GetAsync();
        Assert.Equal(id, preserved.Id); Assert.Equal("Existing user", preserved.DisplayName); Assert.Equal(Currency.GBP, preserved.PreferredCurrency);
        var workspace = new LocalWorkspaceService(fixture.Factory);
        var project = await workspace.SaveProjectAsync(null, "Aquaponic garden", "On this device");
        var task = await workspace.SaveEntryAsync(null, project.Id, WorkspaceEntryKind.Task, "Inspect water", "Manual observation only", true);
        var reopened = new LocalWorkspaceService(new LocalDatabaseFactory(fixture.Path, false, null));
        Assert.Equal(project, Assert.Single(await reopened.GetProjectsAsync()));
        Assert.Equal(task, Assert.Single(await reopened.GetEntriesAsync(project.Id)));
    }
    [Fact]
    public async Task EncryptedArchiveRejectsWrongPasswordAndTamperingBeforeAnyRestore()
    {
        using var fixture = new Fixture(); await fixture.InitializeAsync();
        var workspace = new LocalWorkspaceService(fixture.Factory);
        await workspace.SaveProjectAsync(null, "Family garden", "Private local text");
        var archives = new WorkspaceArchiveService(fixture.Factory); using var stream = new MemoryStream();
        await archives.ExportAsync(stream, "a long recovery password");
        var bytes = stream.ToArray(); Assert.DoesNotContain("Private local text", System.Text.Encoding.UTF8.GetString(bytes));
        await Assert.ThrowsAsync<InvalidDataException>(() => archives.PreviewRestoreAsync(new MemoryStream(bytes), "a different recovery password"));
        bytes[^1] ^= 1;
        await Assert.ThrowsAsync<InvalidDataException>(() => archives.PreviewRestoreAsync(new MemoryStream(bytes), "a long recovery password"));
        Assert.Single(await workspace.GetProjectsAsync());
    }
    [Fact]
    public async Task RestoreAlongsideRemapsEveryCollidingReferenceAndKeepsProfileId()
    {
        using var fixture = new Fixture(); await fixture.InitializeAsync();
        var original = await new LocalProfileService(fixture.Factory).SaveAsync("Local owner", Currency.INR);
        var workspace = new LocalWorkspaceService(fixture.Factory);
        var project = await workspace.SaveProjectAsync(null, "Tank notebook", "Local only");
        var entry = await workspace.SaveEntryAsync(null, project.Id, WorkspaceEntryKind.Observation, "pH", "Measured manually", false);
        var bytes = new byte[] { 1, 2, 3, 4 };
        await workspace.AddAttachmentAsync(entry.Id, "measurement.txt", "text/plain", new MemoryStream(bytes));
        var archives = new WorkspaceArchiveService(fixture.Factory); using var exported = new MemoryStream();
        await archives.ExportAsync(exported, "a long recovery password"); exported.Position = 0;
        var preview = await archives.PreviewRestoreAsync(exported, "a long recovery password");
        var restored = await archives.RestoreAsync(preview, false);
        Assert.Equal(3, restored.RemappedIdentifiers);
        var projects = await workspace.GetProjectsAsync(); Assert.Equal(2, projects.Count);
        var copied = Assert.Single(projects, item => item.Id != project.Id);
        var copiedEntry = Assert.Single(await workspace.GetEntriesAsync(copied.Id)); Assert.NotEqual(entry.Id, copiedEntry.Id);
        var attachment = Assert.Single(await workspace.GetAttachmentsAsync(copiedEntry.Id));
        using var saved = new MemoryStream(); await workspace.CopyAttachmentAsync(attachment.Id, saved); Assert.Equal(bytes, saved.ToArray());
        Assert.Equal(original, await new LocalProfileService(fixture.Factory).GetAsync());
    }
    [Fact]
    public async Task CancelledRestoreCommitsNothing()
    {
        using var fixture = new Fixture(); await fixture.InitializeAsync();
        var workspace = new LocalWorkspaceService(fixture.Factory); await workspace.SaveProjectAsync(null, "Original", "");
        var archives = new WorkspaceArchiveService(fixture.Factory); using var stream = new MemoryStream();
        await archives.ExportAsync(stream, "a long recovery password"); stream.Position = 0;
        var preview = await archives.PreviewRestoreAsync(stream, "a long recovery password");
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => archives.RestoreAsync(preview, false, cancellation.Token));
        Assert.Single(await workspace.GetProjectsAsync());
    }
    private sealed class Fixture : IDisposable
    {
        private readonly string _directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Aquavelle-recovery-tests", Guid.NewGuid().ToString("N"));
        public string Path => System.IO.Path.Combine(_directory, "aquavelle.db");
        public LocalDatabaseFactory Factory => new(Path, false, null);
        public async Task InitializeAsync() { await new DatabaseInitializationService(Factory).InitializeAsync(); await new LocalProfileService(Factory).GetAsync(); }
        public void Dispose() { SqliteConnection.ClearAllPools(); if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }
    }
}
