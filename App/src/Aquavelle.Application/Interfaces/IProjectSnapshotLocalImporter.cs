// SPDX-License-Identifier: MPL-2.0
namespace Aquavelle.Application.Interfaces;

public enum ProjectSnapshotImportConflictPolicy
{
    ImportAsNewCopy = 0,
    SkipIfDuplicateProvenance = 1,
}

public sealed record ProjectSnapshotImportTask(Guid Id, string Title, bool Completed);

public sealed record ProjectSnapshotImportObservation(
    Guid Id,
    string Subject,
    double? Value,
    string? Unit,
    string? Notes,
    DateTimeOffset ObservedAtUtc);

public sealed record ProjectSnapshotImportAttachment(
    Guid Id,
    long Revision,
    long ContentRevision,
    string FileName,
    string ContentType,
    long SizeBytes,
    string Status);

public sealed record ProjectSnapshotImportRequest(
    string Format,
    int SchemaVersion,
    Guid ProjectId,
    long Revision,
    string Name,
    string? Description,
    string? Notes,
    string? Plan,
    bool SavedProjectIncluded,
    bool AttachmentBytesIncluded,
    IReadOnlyList<ProjectSnapshotImportTask> Tasks,
    IReadOnlyList<ProjectSnapshotImportObservation> Observations,
    IReadOnlyList<ProjectSnapshotImportAttachment> Attachments);

public sealed record ProjectSnapshotImportResult(
    bool Imported,
    bool SkippedDuplicate,
    Guid? LocalProjectId,
    Guid SourceProjectId,
    long SourceRevision,
    int ImportedEntryCount,
    int TaskCount,
    int ObservationCount,
    int AttachmentMetadataNotedCount,
    bool AttachmentBytesExcluded,
    bool SecretsExcluded,
    string ProvenanceMarker);

/// <summary>
/// Atomically imports a schema-validated Schema 1 connected project snapshot into local SQLite workspace storage.
/// Attachment files and account credentials are never imported.
/// </summary>
public interface IProjectSnapshotLocalImporter
{
    Task<ProjectSnapshotImportResult> ImportAsync(
        ProjectSnapshotImportRequest snapshot,
        ProjectSnapshotImportConflictPolicy conflictPolicy = ProjectSnapshotImportConflictPolicy.ImportAsNewCopy,
        CancellationToken ct = default);
}
