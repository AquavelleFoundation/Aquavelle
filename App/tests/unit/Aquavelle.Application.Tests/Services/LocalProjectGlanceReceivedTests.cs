// SPDX-License-Identifier: MPL-2.0
// Copyright Aquavelle contributors.
// Source definitions only. UNRUN until the whole coding gate.
using Aquavelle.Application.DTOs;

namespace Aquavelle.Application.Tests.Services;

public sealed class LocalProjectGlanceReceivedTests
{
    private static readonly Guid Transfer = Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa");
    private static readonly Guid Nonce = Guid.Parse("bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb");
    private static readonly DateTimeOffset At = new(2026, 10, 30, 0, 0, 0, TimeSpan.Zero);
    // Independently encoded AQWATCH1 fixture: fixed big-endian millisecond/date,
    // canonical ASCII identities, UTF8 byte lengths and a completed saved task.
    private static byte[] Fixture() => Convert.FromBase64String("QVFXQVRDSDFhYWFhYWFhYS1hYWFhLTRhYWEtOGFhYS1hYWFhYWFhYWFhYWFiYmJiYmJiYi1iYmJiLTRiYmItOGJiYi1iYmJiYmJiYmJiYmIxMTExMTExMS0xMTExLTQxMTEtODExMS0xMTExMTExMTExMTEAAAGhihswAAAAAaGKHQTAAAtSaWNlIGdhcmRlbgABY2NjY2NjY2MtY2NjYy00Y2NjLThjY2MtY2NjY2NjY2NjY2NjAQALQ2hlY2sgd2F0ZXI=");
    private static LocalProjectGlance Read(byte[] bytes, DateTimeOffset? at = null) =>
        LocalProjectGlance.ReadReceivedCopy(bytes, Transfer, Nonce, at ?? At);

    [Fact]
    public void Independent_wire_fixture_preserves_exact_fields_and_producer_encoding()
    {
        var copy = Read(Fixture());
        Assert.Equal(Transfer, copy.TransferId); Assert.Equal("Rice garden", copy.Title);
        Assert.Equal(Guid.Parse("11111111-1111-4111-8111-111111111111"), copy.ProjectId);
        Assert.Equal(At, copy.CopiedAt); Assert.Equal(At.AddMinutes(2), copy.ExpiresAt);
        Assert.Equal("Check water", Assert.Single(copy.Tasks).Title); Assert.True(copy.Tasks[0].Completed);
        Assert.Equal(Fixture(), copy.BindRecipient(Nonce));
    }
    [Fact]
    public void Every_truncated_prefix_trailing_byte_and_oversized_input_refuses()
    {
        var wire = Fixture();
        for (var count = 0; count < wire.Length; count++)
            Assert.Throws<InvalidDataException>(() => Read(wire[..count]));
        Assert.Throws<InvalidDataException>(() => Read(wire.Concat(new byte[] { 0 }).ToArray()));
        Assert.Throws<InvalidDataException>(() => Read(new byte[LocalProjectGlance.MaximumWireBytes + 1]));
    }
    [Fact]
    public void Wrong_challenge_and_noncanonical_identity_refuse_the_whole_copy()
    {
        Assert.Throws<InvalidDataException>(() => LocalProjectGlance.ReadReceivedCopy(Fixture(), Guid.NewGuid(), Nonce, At));
        Assert.Throws<InvalidDataException>(() => LocalProjectGlance.ReadReceivedCopy(Fixture(), Transfer, Guid.NewGuid(), At));
        var wire = Fixture(); wire[8] = (byte)'A';
        Assert.Throws<InvalidDataException>(() => Read(wire));
        Assert.Throws<ArgumentException>(() => LocalProjectGlance.ReadReceivedCopy(Fixture(), Transfer, Guid.Empty, At));
    }
    [Fact]
    public void Invalid_utf8_and_impossible_completion_flag_are_not_replaced()
    {
        var wire = Fixture(); wire[134] = 0xff; // First project title byte.
        Assert.Throws<InvalidDataException>(() => Read(wire));
        wire = Fixture(); wire[183] = 2; // Task completion byte.
        Assert.Throws<InvalidDataException>(() => Read(wire));
    }
    [Fact]
    public void Exact_expiry_and_excess_future_skew_refuse_without_global_replay_ordering()
    {
        Assert.Throws<InvalidDataException>(() => Read(Fixture(), At.AddMinutes(2)));
        Assert.Throws<InvalidDataException>(() => Read(Fixture(), At.AddSeconds(-61)));
        Assert.Equal(At, Read(Fixture(), At.AddSeconds(-60)).CopiedAt);
        Assert.Equal(At, Read(Fixture(), At.AddSeconds(30)).CopiedAt);
        Assert.Equal(At, Read(Fixture(), At.AddSeconds(1)).CopiedAt); // Fresh native nonce owns replay, not wall-clock high water.
    }
    [Fact]
    public void Received_copy_is_immutable_and_does_not_keep_the_incoming_buffer()
    {
        var wire = Fixture(); var copy = Read(wire); Array.Clear(wire);
        Assert.Equal("Rice garden", copy.Title);
        Assert.Throws<NotSupportedException>(() => ((IList<LocalProjectGlance.TaskStatus>)copy.Tasks).Clear());
    }
}
