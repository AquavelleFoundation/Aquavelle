// SPDX-License-Identifier: MPL-2.0
// Copyright Aquavelle contributors.
using System.Buffers.Binary;
using System.Text;
using Aquavelle.Domain.Enums;
using Innvt.Framework.Core.Localization;

namespace Aquavelle.Application.DTOs;

/// <summary>One phone-reviewed saved-data copy, not login, permission or action authority.</summary>
public sealed class LocalProjectGlance
{
    public const int MaximumWireBytes = 65_536, MaximumTasks = 50;
    public static readonly TimeSpan MaximumLifetime = TimeSpan.FromMinutes(2);
    private static readonly UTF8Encoding Utf8 = new(false, true);
    public sealed record TaskStatus(Guid Id, string Title, bool Completed);
    public Guid TransferId { get; }
    public Guid ProjectId { get; }
    public string Title { get; }
    public DateTimeOffset CopiedAt { get; }
    public DateTimeOffset ExpiresAt { get; }
    public IReadOnlyList<TaskStatus> Tasks { get; }

    private LocalProjectGlance(Guid transferId, Guid projectId, string title, DateTimeOffset copiedAt,
        DateTimeOffset expiresAt, TaskStatus[] tasks)
    {
        TransferId = transferId; ProjectId = projectId; Title = title;
        CopiedAt = copiedAt; ExpiresAt = expiresAt; Tasks = Array.AsReadOnly(tasks);
    }

    /// <summary>The caller owns the real active profile/workspace/read lifetime and exact review.
    /// Only actual saved DTOs may enter; raw editors, connected caches and credentials never enter.
    /// This pure projection performs no IO, source refresh, approval or device transfer.</summary>
    public static LocalProjectGlance Capture(LocalProjectDto project, IReadOnlyList<WorkspaceEntryDto> savedEntries,
        Guid transferId, DateTimeOffset copiedAt, TimeSpan displayLifetime)
    {
        ArgumentNullException.ThrowIfNull(project); ArgumentNullException.ThrowIfNull(savedEntries);
        if (transferId == Guid.Empty || project.Id == Guid.Empty || copiedAt.Offset != TimeSpan.Zero
            || copiedAt.ToUnixTimeMilliseconds() < 0 || displayLifetime <= TimeSpan.Zero || displayLifetime > MaximumLifetime)
            throw new ArgumentException("The local watch copy has invalid identity or display lifetime.");
        RequireTitle(project.Title);
        var tasks = new List<TaskStatus>(); var identities = new HashSet<Guid>();
        foreach (var entry in savedEntries)
        {
            if (entry is null || entry.ProjectId != project.Id || entry.Id == Guid.Empty || !Enum.IsDefined(entry.Kind) || !identities.Add(entry.Id))
                throw new ArgumentException("Saved rows do not belong to this one local project.");
            if (entry.Kind != WorkspaceEntryKind.Task) continue;
            RequireTitle(entry.Title);
            if (tasks.Count == MaximumTasks) throw new ArgumentException("This project has too many tasks for a watch copy.");
            tasks.Add(new(entry.Id, entry.Title, entry.IsCompleted));
        }
        // Milliseconds are this display protocol's explicit precision, never a project revision.
        var copied = DateTimeOffset.FromUnixTimeMilliseconds(copiedAt.ToUnixTimeMilliseconds());
        var expiry = DateTimeOffset.FromUnixTimeMilliseconds(copiedAt.Add(displayLifetime).ToUnixTimeMilliseconds());
        if (expiry <= copied) throw new ArgumentException("The watch display lifetime is too short.");
        return new(transferId, project.Id, project.Title, copied, expiry, tasks.ToArray());
    }

    public byte[] BindRecipient(Guid recipientNonce)
    {
        if (recipientNonce == Guid.Empty) throw new ArgumentException("A live watch challenge is required.");
        return Encode(recipientNonce);
    }
    /// <summary>Reads one untrusted received display copy. The native adapter must first
    /// bind its actual sender, active foreground challenge and reviewed scope; parsing
    /// grants no login, permission, sender authentication, storage or mutation authority.</summary>
    /// <exception cref="InvalidDataException">The copy is malformed, mismatched or expired.</exception>
    public static LocalProjectGlance ReadReceivedCopy(ReadOnlySpan<byte> wire, Guid expectedTransfer,
        Guid expectedRecipientNonce, DateTimeOffset receivedAt)
    {
        if (expectedTransfer == Guid.Empty || expectedRecipientNonce == Guid.Empty
            || receivedAt.Offset != TimeSpan.Zero || receivedAt.ToUnixTimeMilliseconds() < 0)
            throw new ArgumentException("An original receive challenge and UTC receipt time are required.");
        if (wire.Length > MaximumWireBytes) throw new InvalidDataException("The received watch copy is too large.");
        var reader = new ReceivedReader(wire);
        if (!reader.Take(8).SequenceEqual("AQWATCH1"u8)) throw new InvalidDataException("Unsupported watch copy.");
        var transfer = reader.Id(); var nonce = reader.Id(); var project = reader.Id();
        if (transfer != expectedTransfer || nonce != expectedRecipientNonce)
            throw new InvalidDataException("The received watch copy does not match this challenge.");
        var copiedMillis = reader.Int64(); var expiresMillis = reader.Int64();
        var nowMillis = receivedAt.ToUnixTimeMilliseconds();
        // Validate before subtracting or constructing dates. Clocks are not authority:
        // the native foreground display must also impose its own monotonic <=120s cap.
        if (copiedMillis < 0 || expiresMillis <= copiedMillis
            || expiresMillis > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds()
            || expiresMillis - copiedMillis > (long)MaximumLifetime.TotalMilliseconds
            || copiedMillis > nowMillis + 60_000 || expiresMillis <= nowMillis)
            throw new InvalidDataException("The received watch display lease is invalid or expired.");
        var title = reader.Title(); var count = reader.UInt16();
        if (count > MaximumTasks) throw new InvalidDataException("The received watch copy has too many tasks.");
        var tasks = new TaskStatus[count]; var identities = new HashSet<Guid>();
        for (var index = 0; index < count; index++)
        {
            var id = reader.Id(); var completed = reader.Take(1)[0];
            if (completed > 1 || !identities.Add(id)) throw new InvalidDataException("The received task is invalid.");
            tasks[index] = new(id, reader.Title(), completed == 1);
        }
        if (!reader.Finished) throw new InvalidDataException("The received watch copy has trailing data.");
        return new(transfer, project, title, DateTimeOffset.FromUnixTimeMilliseconds(copiedMillis),
            DateTimeOffset.FromUnixTimeMilliseconds(expiresMillis), tasks);
    }

    private ref struct ReceivedReader(ReadOnlySpan<byte> wire)
    {
        private ReadOnlySpan<byte> _remaining = wire;
        internal readonly bool Finished => _remaining.IsEmpty;
        internal ReadOnlySpan<byte> Take(int count)
        {
            if (count < 0 || count > _remaining.Length) throw new InvalidDataException("The received watch copy is truncated.");
            var value = _remaining[..count]; _remaining = _remaining[count..]; return value;
        }
        internal long Int64() => BinaryPrimitives.ReadInt64BigEndian(Take(8));
        internal ushort UInt16() => BinaryPrimitives.ReadUInt16BigEndian(Take(2));
        internal Guid Id()
        {
            var bytes = Take(36);
            foreach (var value in bytes) if (value > 127) throw new InvalidDataException("A received identity is invalid.");
            var text = Encoding.ASCII.GetString(bytes);
            if (!Guid.TryParseExact(text, "D", out var valueId) || valueId == Guid.Empty || valueId.ToString("D") != text)
                throw new InvalidDataException("A received identity is not canonical.");
            return valueId;
        }
        internal string Title()
        {
            var count = UInt16();
            if (count is 0 or > 800) throw new InvalidDataException("A received title is invalid.");
            try { var text = Utf8.GetString(Take(count)); RequireTitle(text); return text; }
            catch (ArgumentException error) { throw new InvalidDataException("A received title is invalid.", error); }
        }
    }

    private static void RequireTitle(string title)
    {
        if (string.IsNullOrWhiteSpace(title) || !UnicodeTextLimits.Fits(title, 200, 800))
            throw new ArgumentException("The saved title does not fit the local watch copy.");
        _ = Utf8.GetByteCount(title); // Refuse invalid UTF-16, never substitute or normalize.
    }
    private byte[] Encode(Guid recipientNonce)
    {
        using var stream = new MemoryStream(MaximumWireBytes);
        stream.Write("AQWATCH1"u8); WriteId(TransferId); WriteId(recipientNonce); WriteId(ProjectId);
        WriteInt64(CopiedAt.ToUnixTimeMilliseconds()); WriteInt64(ExpiresAt.ToUnixTimeMilliseconds());
        WriteTitle(Title); WriteUInt16(Tasks.Count);
        foreach (var task in Tasks) { WriteId(task.Id); stream.WriteByte(task.Completed ? (byte)1 : (byte)0); WriteTitle(task.Title); }
        if (stream.Length > MaximumWireBytes) throw new ArgumentException("The local watch copy is too large.");
        return stream.ToArray();

        void WriteId(Guid value) => stream.Write(Encoding.ASCII.GetBytes(value.ToString("D")));
        void WriteTitle(string value) { var bytes = Utf8.GetBytes(value); WriteUInt16(bytes.Length); stream.Write(bytes); }
        void WriteUInt16(int value) { Span<byte> b = stackalloc byte[2]; BinaryPrimitives.WriteUInt16BigEndian(b, checked((ushort)value)); stream.Write(b); }
        void WriteInt64(long value) { Span<byte> b = stackalloc byte[8]; BinaryPrimitives.WriteInt64BigEndian(b, value); stream.Write(b); }
    }
}
