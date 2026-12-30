// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Domain.Entities;
using Aquavelle.Domain.Enums;
using Aquavelle.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Aquavelle.Infrastructure.Services;

public sealed class LocalWorkspaceService(LocalDatabaseFactory factory) : ILocalWorkspaceService
{
    public async Task<IReadOnlyList<LocalProjectDto>> GetProjectsAsync(CancellationToken ct = default)
    {
        await using var db = await factory.CreateAsync(ct).ConfigureAwait(false);
        var projects = await db.LocalProjects.AsNoTracking().OrderByDescending(project => project.UpdatedAtUtc).ToListAsync(ct).ConfigureAwait(false);
        return projects.Select(ToDto).ToArray();
    }

    public async Task<LocalProjectDto> SaveProjectAsync(Guid? id, string title, string description, CancellationToken ct = default)
    {
        LocalProject.Validate(title, description);
        await using var db = await factory.CreateAsync(ct).ConfigureAwait(false);
        LocalProject project;
        if (id is { } existing)
        {
            project = await db.LocalProjects.SingleOrDefaultAsync(item => item.Id == existing, ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException("This project is no longer on this device. Refresh the workspace.");
            project.Update(title, description);
        }
        else db.LocalProjects.Add(project = LocalProject.Create(title, description));
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return ToDto(project);
    }

    public async Task<IReadOnlyList<WorkspaceEntryDto>> GetEntriesAsync(Guid projectId, CancellationToken ct = default)
    {
        await using var db = await factory.CreateAsync(ct).ConfigureAwait(false);
        var entries = await db.WorkspaceEntries.AsNoTracking().Where(entry => entry.ProjectId == projectId)
            .OrderByDescending(entry => entry.UpdatedAtUtc).ToListAsync(ct).ConfigureAwait(false);
        return entries.Select(ToDto).ToArray();
    }

    public async Task<WorkspaceEntryDto> SaveEntryAsync(Guid? id, Guid projectId, WorkspaceEntryKind kind, string title,
        string body, bool isCompleted, CancellationToken ct = default)
    {
        WorkspaceEntry.Validate(kind, title, body, isCompleted);
        await using var db = await factory.CreateAsync(ct).ConfigureAwait(false);
        if (!await db.LocalProjects.AnyAsync(item => item.Id == projectId, ct).ConfigureAwait(false))
            throw new InvalidOperationException("Choose a project that is on this device.");
        WorkspaceEntry entry;
        if (id is { } existing)
        {
            entry = await db.WorkspaceEntries.SingleOrDefaultAsync(item => item.Id == existing && item.ProjectId == projectId, ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException("This entry is no longer on this device. Refresh the project.");
            if (entry.Kind != kind) throw new ArgumentException("An existing entry keeps its original kind.", nameof(kind));
            entry.Update(title, body, isCompleted);
        }
        else
        {
            entry = WorkspaceEntry.Create(projectId, kind, title, body);
            entry.Update(title, body, isCompleted);
            db.WorkspaceEntries.Add(entry);
        }
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return ToDto(entry);
    }

    public async Task DeleteEntryAsync(Guid id, CancellationToken ct = default)
    {
        await using var db = await factory.CreateAsync(ct).ConfigureAwait(false);
        await using var transaction = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
        await db.LocalAttachments.Where(item => item.EntryId == id).ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await db.WorkspaceEntries.Where(entry => entry.Id == id).ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
    }

    public async Task DeleteProjectAsync(Guid id, CancellationToken ct = default)
    {
        await using var db = await factory.CreateAsync(ct).ConfigureAwait(false);
        await using var transaction = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
        await db.LocalAttachments.Where(item => db.WorkspaceEntries.Any(entry => entry.Id == item.EntryId && entry.ProjectId == id))
            .ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await db.WorkspaceEntries.Where(entry => entry.ProjectId == id).ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await db.LocalProjects.Where(project => project.Id == id).ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
    }

    internal static LocalProjectDto ToDto(LocalProject project) => new(project.Id, project.Title, project.Description, project.CreatedAtUtc, project.UpdatedAtUtc);
    internal static WorkspaceEntryDto ToDto(WorkspaceEntry entry) => new(entry.Id, entry.ProjectId, entry.Kind, entry.Title, entry.Body, entry.IsCompleted, entry.CreatedAtUtc, entry.UpdatedAtUtc);

    public async Task<IReadOnlyList<LocalAttachmentDto>> GetAttachmentsAsync(Guid entryId, CancellationToken ct = default)
    {
        await using var db = await factory.CreateAsync(ct).ConfigureAwait(false);
        return await db.LocalAttachments.AsNoTracking().Where(item => item.EntryId == entryId)
            .Select(item => new LocalAttachmentDto(item.Id, item.EntryId, item.FileName, item.ContentType, item.Data.Length, item.CreatedAtUtc))
            .ToListAsync(ct).ConfigureAwait(false);
    }
    public async Task<LocalAttachmentDto> AddAttachmentAsync(Guid entryId, string fileName, string contentType, Stream source, CancellationToken ct = default)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[8192]; int read;
        while ((read = await source.ReadAsync(chunk, ct).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > 10 * 1024 * 1024) throw new ArgumentException("Choose an attachment no larger than 10 MB.");
            await buffer.WriteAsync(chunk.AsMemory(0, read), ct).ConfigureAwait(false);
        }
        var attachment = LocalAttachment.Create(entryId, fileName, contentType, buffer.ToArray());
        await using var db = await factory.CreateAsync(ct).ConfigureAwait(false);
        if (!await db.WorkspaceEntries.AnyAsync(item => item.Id == entryId, ct).ConfigureAwait(false))
            throw new InvalidOperationException("Save the entry before attaching a file.");
        db.LocalAttachments.Add(attachment); await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return new(attachment.Id, entryId, attachment.FileName, attachment.ContentType, attachment.Data.Length, attachment.CreatedAtUtc);
    }
    public async Task CopyAttachmentAsync(Guid attachmentId, Stream destination, CancellationToken ct = default)
    {
        await using var db = await factory.OpenExistingReadOnlyAsync(ct).ConfigureAwait(false);
        var attachment = await db.LocalAttachments.AsNoTracking().SingleOrDefaultAsync(item => item.Id == attachmentId
            && item.Data.Length >= 1 && item.Data.Length <= 10 * 1024 * 1024, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("This attachment is unavailable or its stored content is outside the supported size.");
        await destination.WriteAsync(attachment.Data, ct).ConfigureAwait(false); await destination.FlushAsync(ct).ConfigureAwait(false);
    }
    public async Task DeleteAttachmentAsync(Guid attachmentId, CancellationToken ct = default)
    {
        await using var db = await factory.CreateAsync(ct).ConfigureAwait(false);
        await db.LocalAttachments.Where(item => item.Id == attachmentId).ExecuteDeleteAsync(ct).ConfigureAwait(false);
    }
}
