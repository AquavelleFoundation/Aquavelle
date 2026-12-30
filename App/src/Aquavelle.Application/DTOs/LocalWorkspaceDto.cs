// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Domain.Enums;

namespace Aquavelle.Application.DTOs;

public sealed record LocalProjectDto(Guid Id, string Title, string Description, DateTime CreatedAtUtc, DateTime UpdatedAtUtc);
public sealed record WorkspaceEntryDto(Guid Id, Guid ProjectId, WorkspaceEntryKind Kind, string Title, string Body,
    bool IsCompleted, DateTime CreatedAtUtc, DateTime UpdatedAtUtc);
public sealed record LocalAttachmentDto(Guid Id, Guid EntryId, string FileName, string ContentType, long SizeBytes, DateTime CreatedAtUtc);
public sealed record ArchiveAttachmentDto(Guid Id, Guid EntryId, string FileName, string ContentType, byte[] Data, DateTime CreatedAtUtc);
public sealed record WorkspaceArchive(int FormatVersion, DateTime ExportedAtUtc, AppProfileDto Preferences,
    IReadOnlyList<LocalProjectDto> Projects, IReadOnlyList<WorkspaceEntryDto> Entries,
    IReadOnlyList<ArchiveAttachmentDto>? Attachments = null);
public sealed record WorkspaceRestorePreview(WorkspaceArchive Archive, int ProjectCount, int EntryCount);
public sealed record WorkspaceRestoreResult(int ProjectCount, int EntryCount, int RemappedIdentifiers, bool PreferencesRestored);
