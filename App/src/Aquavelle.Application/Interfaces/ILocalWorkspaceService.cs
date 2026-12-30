// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.DTOs;
using Aquavelle.Domain.Enums;

namespace Aquavelle.Application.Interfaces;

public interface ILocalWorkspaceService
{
    Task<IReadOnlyList<LocalProjectDto>> GetProjectsAsync(CancellationToken ct = default);
    Task<LocalProjectDto> SaveProjectAsync(Guid? id, string title, string description, CancellationToken ct = default);
    Task<IReadOnlyList<WorkspaceEntryDto>> GetEntriesAsync(Guid projectId, CancellationToken ct = default);
    Task<WorkspaceEntryDto> SaveEntryAsync(Guid? id, Guid projectId, WorkspaceEntryKind kind, string title, string body,
        bool isCompleted, CancellationToken ct = default);
    Task DeleteEntryAsync(Guid id, CancellationToken ct = default);
    Task DeleteProjectAsync(Guid id, CancellationToken ct = default);
    Task<IReadOnlyList<LocalAttachmentDto>> GetAttachmentsAsync(Guid entryId, CancellationToken ct = default);
    Task<LocalAttachmentDto> AddAttachmentAsync(Guid entryId, string fileName, string contentType, Stream source, CancellationToken ct = default);
    Task CopyAttachmentAsync(Guid attachmentId, Stream destination, CancellationToken ct = default);
    Task DeleteAttachmentAsync(Guid attachmentId, CancellationToken ct = default);
}
