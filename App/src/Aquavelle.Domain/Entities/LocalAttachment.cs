// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Domain.ValueObjects;
namespace Aquavelle.Domain.Entities;

/// <summary>Private attachment bytes live in the same database as their owning entry.</summary>
public sealed class LocalAttachment
{
    private LocalAttachment() { }
    public Guid Id { get; private set; }
    public Guid EntryId { get; private set; }
    public string FileName { get; private set; } = string.Empty;
    public string ContentType { get; private set; } = "application/octet-stream";
    public byte[] Data { get; private set; } = [];
    public DateTime CreatedAtUtc { get; private set; }
    public static LocalAttachment Create(Guid entryId, string fileName, string contentType, byte[] data,
        Guid? id = null, DateTime? createdAtUtc = null)
    {
        if (entryId == Guid.Empty || id == Guid.Empty) throw new ArgumentException("An attachment needs valid identifiers.");
        if (string.IsNullOrWhiteSpace(fileName) || !TextBounds.Fits(fileName, 200, 800) || fileName.IndexOfAny(['/', '\\', '\0']) >= 0)
            throw new ArgumentException("Use a file name without folders, with at most 200 characters.");
        if (string.IsNullOrWhiteSpace(contentType) || contentType.Length > 100 || contentType.Any(char.IsControl))
            throw new ArgumentException("The attachment content type is invalid.");
        if (data is null || data.Length is < 1 or > 10 * 1024 * 1024)
            throw new ArgumentException("Choose an attachment between 1 byte and 10 MB.");
        var created = createdAtUtc ?? DateTime.UtcNow;
        if (created.Kind != DateTimeKind.Utc || created == DateTime.MinValue) throw new ArgumentException("Attachment dates must be UTC.");
        return new() { Id = id ?? Guid.NewGuid(), EntryId = entryId, FileName = fileName, ContentType = contentType,
            Data = data.ToArray(), CreatedAtUtc = created };
    }
}
