// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Domain.Enums;
using Aquavelle.Domain.ValueObjects;

namespace Aquavelle.Domain.Entities;

public sealed class WorkspaceEntry
{
    private WorkspaceEntry() { }
    public Guid Id { get; private set; }
    public Guid ProjectId { get; private set; }
    public WorkspaceEntryKind Kind { get; private set; }
    public string Title { get; private set; } = string.Empty;
    public string Body { get; private set; } = string.Empty;
    public bool IsCompleted { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    public static WorkspaceEntry Create(Guid projectId, WorkspaceEntryKind kind, string title, string body, Guid? id = null)
    {
        if (projectId == Guid.Empty) throw new ArgumentException("Choose a project.", nameof(projectId));
        var entry = new WorkspaceEntry { Id = id ?? Guid.NewGuid(), ProjectId = projectId, Kind = kind, CreatedAtUtc = DateTime.UtcNow };
        if (entry.Id == Guid.Empty) throw new ArgumentException("An entry needs an identifier.", nameof(id));
        entry.Update(title, body, false);
        return entry;
    }

    public static WorkspaceEntry Restore(Guid id, Guid projectId, WorkspaceEntryKind kind, string title, string body,
        bool isCompleted, DateTime createdAtUtc, DateTime updatedAtUtc)
    {
        LocalProject.ValidateDates(createdAtUtc, updatedAtUtc);
        var entry = Create(projectId, kind, title, body, id);
        entry.Update(title, body, isCompleted);
        entry.CreatedAtUtc = createdAtUtc;
        entry.UpdatedAtUtc = updatedAtUtc;
        return entry;
    }

    public void Update(string title, string body, bool isCompleted)
    {
        Validate(Kind, title, body, isCompleted);
        Title = title.Trim();
        Body = body.Trim();
        IsCompleted = isCompleted;
        UpdatedAtUtc = DateTime.UtcNow;
    }

    public static void Validate(WorkspaceEntryKind kind, string title, string body, bool isCompleted)
    {
        if (!Enum.IsDefined(kind)) throw new ArgumentException("Choose note, task or observation.", nameof(kind));
        if (string.IsNullOrWhiteSpace(title) || !TextBounds.Fits(title.Trim(), 200, 800))
            throw new ArgumentException("Enter a title between 1 and 200 characters.", nameof(title));
        if (!TextBounds.Fits(body, 100000, 400000))
            throw new ArgumentException("Keep the text within 100,000 characters.", nameof(body));
        if (isCompleted && kind != WorkspaceEntryKind.Task)
            throw new ArgumentException("Only a task can be marked complete.", nameof(isCompleted));
    }
}
