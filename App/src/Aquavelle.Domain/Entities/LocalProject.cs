// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Domain.ValueObjects;
namespace Aquavelle.Domain.Entities;

public sealed class LocalProject
{
    private LocalProject() { }
    public Guid Id { get; private set; }
    public string Title { get; private set; } = string.Empty;
    public string Description { get; private set; } = string.Empty;
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    public static LocalProject Create(string title, string description, Guid? id = null)
    {
        var project = new LocalProject { Id = id ?? Guid.NewGuid(), CreatedAtUtc = DateTime.UtcNow };
        if (project.Id == Guid.Empty) throw new ArgumentException("A project needs an identifier.", nameof(id));
        project.Update(title, description);
        return project;
    }

    public static LocalProject Restore(Guid id, string title, string description, DateTime createdAtUtc, DateTime updatedAtUtc)
    {
        ValidateDates(createdAtUtc, updatedAtUtc);
        var project = Create(title, description, id);
        project.CreatedAtUtc = createdAtUtc;
        project.UpdatedAtUtc = updatedAtUtc;
        return project;
    }

    internal static void ValidateDates(DateTime createdAtUtc, DateTime updatedAtUtc)
    {
        if (createdAtUtc.Kind != DateTimeKind.Utc || updatedAtUtc.Kind != DateTimeKind.Utc
            || createdAtUtc == DateTime.MinValue || updatedAtUtc < createdAtUtc)
            throw new ArgumentException("The saved record has invalid UTC dates.");
    }

    public void Update(string title, string description)
    {
        Validate(title, description);
        Title = title.Trim();
        Description = description.Trim();
        UpdatedAtUtc = DateTime.UtcNow;
    }

    public static void Validate(string title, string description)
    {
        if (string.IsNullOrWhiteSpace(title) || !TextBounds.Fits(title.Trim(), 200, 800))
            throw new ArgumentException("Enter a project name between 1 and 200 characters.", nameof(title));
        if (!TextBounds.Fits(description, 8000, 32000))
            throw new ArgumentException("Keep the description within 8,000 characters.", nameof(description));
    }
}
