// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.Text;
using Aquavelle.Application.Interfaces;
using Aquavelle.Domain.Entities;
using Aquavelle.Domain.Enums;
using Aquavelle.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Aquavelle.Infrastructure.Services;

/// <summary>
/// Atomically imports a schema-validated Schema 1 connected project snapshot into local SQLite storage.
/// Attachment binary bytes and account/cloud credentials remain excluded.
/// </summary>
public sealed class ProjectSnapshotLocalImporter(LocalDatabaseFactory factory) : IProjectSnapshotLocalImporter
{
    public static string FormatProvenanceMarker(Guid projectId, long revision) =>
        $"[Imported from connected project {projectId:D} revision {revision.ToString(CultureInfo.InvariantCulture)}]";

    public async Task<ProjectSnapshotImportResult> ImportAsync(
        ProjectSnapshotImportRequest snapshot,
        ProjectSnapshotImportConflictPolicy conflictPolicy = ProjectSnapshotImportConflictPolicy.ImportAsNewCopy,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.SchemaVersion != 1 || snapshot.ProjectId == Guid.Empty || snapshot.Revision <= 0)
            throw new InvalidDataException("Choose a valid Schema 1 connected project snapshot before importing.");
        if (!snapshot.SavedProjectIncluded || snapshot.AttachmentBytesIncluded)
            throw new InvalidDataException("Only metadata-only connected project snapshots may be imported.");

        var marker = FormatProvenanceMarker(snapshot.ProjectId, snapshot.Revision);
        await using var db = await factory.CreateAsync(ct).ConfigureAwait(false);
        await using var transaction = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);

        if (conflictPolicy == ProjectSnapshotImportConflictPolicy.SkipIfDuplicateProvenance)
        {
            var duplicate = await db.LocalProjects.AsNoTracking()
                .AnyAsync(project => project.Description.Contains(marker), ct)
                .ConfigureAwait(false);
            if (duplicate)
            {
                await transaction.RollbackAsync(ct).ConfigureAwait(false);
                return new ProjectSnapshotImportResult(
                    Imported: false,
                    SkippedDuplicate: true,
                    LocalProjectId: null,
                    SourceProjectId: snapshot.ProjectId,
                    SourceRevision: snapshot.Revision,
                    ImportedEntryCount: 0,
                    TaskCount: 0,
                    ObservationCount: 0,
                    AttachmentMetadataNotedCount: 0,
                    AttachmentBytesExcluded: true,
                    SecretsExcluded: true,
                    ProvenanceMarker: marker);
            }
        }

        var rawTitle = string.IsNullOrWhiteSpace(snapshot.Name)
            ? $"Connected project {snapshot.ProjectId:D}"
            : snapshot.Name.Trim();
        var title = BoundByUtf8AndChars(rawTitle, 200, 800);

        var description = BoundDescriptionWithMarker(snapshot.Description, marker);

        var localProject = LocalProject.Create(title, description);
        db.LocalProjects.Add(localProject);

        var importedEntries = 0;

        if (!string.IsNullOrWhiteSpace(snapshot.Notes))
        {
            db.WorkspaceEntries.Add(WorkspaceEntry.Create(
                localProject.Id,
                WorkspaceEntryKind.Note,
                "Imported notes",
                BoundByUtf8AndChars(snapshot.Notes.Trim(), 100000, 400000)));
            importedEntries++;
        }

        if (!string.IsNullOrWhiteSpace(snapshot.Plan))
        {
            db.WorkspaceEntries.Add(WorkspaceEntry.Create(
                localProject.Id,
                WorkspaceEntryKind.Plan,
                "Imported plan",
                BoundByUtf8AndChars(snapshot.Plan.Trim(), 100000, 400000)));
            importedEntries++;
        }

        var taskCount = 0;
        foreach (var task in snapshot.Tasks)
        {
            var entry = WorkspaceEntry.Create(
                localProject.Id,
                WorkspaceEntryKind.Task,
                BoundByUtf8AndChars(string.IsNullOrWhiteSpace(task.Title) ? "Imported task" : task.Title.Trim(), 200, 800),
                $"{marker} Task ID: {task.Id:D}");
            entry.Update(entry.Title, entry.Body, task.Completed);
            db.WorkspaceEntries.Add(entry);
            importedEntries++;
            taskCount++;
        }

        var observationCount = 0;
        foreach (var obs in snapshot.Observations)
        {
            var obsBody = new StringBuilder();
            if (obs.Value is { } val)
            {
                obsBody.Append(val.ToString(CultureInfo.InvariantCulture));
                if (!string.IsNullOrWhiteSpace(obs.Unit))
                    obsBody.Append(' ').Append(obs.Unit.Trim());
                obsBody.AppendLine();
            }
            obsBody.Append("Observed UTC: ").AppendLine(obs.ObservedAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            if (!string.IsNullOrWhiteSpace(obs.Notes))
                obsBody.AppendLine(obs.Notes.Trim());
            obsBody.Append(marker);

            db.WorkspaceEntries.Add(WorkspaceEntry.Create(
                localProject.Id,
                WorkspaceEntryKind.Observation,
                BoundByUtf8AndChars(string.IsNullOrWhiteSpace(obs.Subject) ? "Imported observation" : obs.Subject.Trim(), 200, 800),
                BoundByUtf8AndChars(obsBody.ToString(), 100000, 400000)));
            importedEntries++;
            observationCount++;
        }

        var mediaNoted = 0;
        if (snapshot.Attachments.Count > 0)
        {
            var mediaBody = new StringBuilder();
            mediaBody.AppendLine("Attachment files and account credentials are excluded from this portable snapshot (metadata only):");
            foreach (var media in snapshot.Attachments)
            {
                mediaBody.Append("- ")
                    .Append(media.FileName)
                    .Append(" (")
                    .Append(media.ContentType)
                    .Append(", ")
                    .Append(media.SizeBytes.ToString(CultureInfo.InvariantCulture))
                    .Append(" bytes, status: ")
                    .Append(media.Status)
                    .Append(", id: ")
                    .Append(media.Id.ToString("D"))
                    .AppendLine(")");
                mediaNoted++;
            }
            mediaBody.Append(marker);

            db.WorkspaceEntries.Add(WorkspaceEntry.Create(
                localProject.Id,
                WorkspaceEntryKind.Note,
                "Attachment descriptions (files excluded)",
                BoundByUtf8AndChars(mediaBody.ToString(), 100000, 400000)));
            importedEntries++;
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);

        return new ProjectSnapshotImportResult(
            Imported: true,
            SkippedDuplicate: false,
            LocalProjectId: localProject.Id,
            SourceProjectId: snapshot.ProjectId,
            SourceRevision: snapshot.Revision,
            ImportedEntryCount: importedEntries,
            TaskCount: taskCount,
            ObservationCount: observationCount,
            AttachmentMetadataNotedCount: mediaNoted,
            AttachmentBytesExcluded: true,
            SecretsExcluded: true,
            ProvenanceMarker: marker);
    }

    private static string BoundDescriptionWithMarker(string? rawDescription, string marker)
    {
        var trimmed = rawDescription?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(trimmed))
            return BoundByUtf8AndChars(marker, 8000, 32000);

        var suffix = "\n\n" + marker;
        var suffixGraphemes = new StringInfo(suffix).LengthInTextElements;
        var suffixBytes = Encoding.UTF8.GetByteCount(suffix);
        var maxPrefixGraphemes = Math.Max(0, 8000 - suffixGraphemes);
        var maxPrefixBytes = Math.Max(0, 32000 - suffixBytes);
        var boundedPrefix = BoundByUtf8AndChars(trimmed, maxPrefixGraphemes, maxPrefixBytes);
        return string.IsNullOrEmpty(boundedPrefix) ? BoundByUtf8AndChars(marker, 8000, 32000) : boundedPrefix + suffix;
    }

    private static string BoundByUtf8AndChars(string text, int maxTextElements, int maxUtf8Bytes)
    {
        if (string.IsNullOrEmpty(text) || maxTextElements <= 0 || maxUtf8Bytes <= 0)
            return string.Empty;

        var elements = StringInfo.GetTextElementEnumerator(text);
        var builder = new StringBuilder();
        var count = 0;
        var bytes = 0;
        while (elements.MoveNext())
        {
            var element = elements.GetTextElement();
            var elementBytes = Encoding.UTF8.GetByteCount(element);
            if (count + 1 > maxTextElements || bytes + elementBytes > maxUtf8Bytes)
                break;
            builder.Append(element);
            count++;
            bytes += elementBytes;
        }
        return builder.ToString().TrimEnd();
    }
}
