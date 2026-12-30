// SPDX-License-Identifier: MPL-2.0
// Copyright Aquavelle contributors.
// Source definitions only. UNRUN until the whole coding gate.
using System.Text;
using Aquavelle.Application.DTOs;
using Aquavelle.Domain.Enums;
namespace Aquavelle.Application.Tests.Services;

public sealed class LocalProjectGlanceTests
{
    private static readonly Guid Project = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly DateTimeOffset At = new(2026, 10, 30, 0, 0, 0, TimeSpan.Zero);
    private static LocalProjectDto SavedProject(string title = "Rice garden") => new(Project, title, "private description", At.UtcDateTime, At.UtcDateTime);
    private static WorkspaceEntryDto Entry(WorkspaceEntryKind kind, string title = "Check water", Guid? project = null) =>
        new(Guid.NewGuid(), project ?? Project, kind, title, "private body", false, At.UtcDateTime, At.UtcDateTime);
    private static LocalProjectGlance Copy(LocalProjectDto? project = null, params WorkspaceEntryDto[] entries) =>
        LocalProjectGlance.Capture(project ?? SavedProject(), entries, Guid.NewGuid(), At, TimeSpan.FromMinutes(2));

    [Fact]
    public void Saved_task_titles_and_status_are_the_only_entry_fields_moved()
    {
        var task = Entry(WorkspaceEntryKind.Task) with { IsCompleted = true };
        var copy = Copy(null, Entry(WorkspaceEntryKind.Note, "private note title"), task, Entry(WorkspaceEntryKind.Observation, "private observation"));
        Assert.Single(copy.Tasks); Assert.Equal(task.Id, copy.Tasks[0].Id); Assert.True(copy.Tasks[0].Completed);
        var bytes = Encoding.UTF8.GetString(copy.BindRecipient(Guid.NewGuid()));
        Assert.DoesNotContain("private description", bytes); Assert.DoesNotContain("private body", bytes);
        Assert.DoesNotContain("private note title", bytes); Assert.DoesNotContain("private observation", bytes);
    }
    [Fact]
    public void Mixed_project_or_repeated_saved_identity_refuses_the_whole_copy()
    {
        Assert.Throws<ArgumentException>(() => Copy(null, Entry(WorkspaceEntryKind.Task, project: Guid.NewGuid())));
        var task = Entry(WorkspaceEntryKind.Task);
        Assert.Throws<ArgumentException>(() => Copy(null, task, task));
    }
    [Fact]
    public void Fifty_saved_tasks_fit_but_the_next_refuses_instead_of_truncating()
    {
        var fifty = Enumerable.Range(0, 50).Select(_ => Entry(WorkspaceEntryKind.Task)).ToArray();
        Assert.Equal(50, Copy(null, fifty).Tasks.Count);
        Assert.Throws<ArgumentException>(() => Copy(null, fifty.Append(Entry(WorkspaceEntryKind.Task)).ToArray()));
    }
    [Fact]
    public void Exact_multiscript_combining_text_is_preserved()
    {
        const string title = "धान 🌾 e\u0301";
        var copy = Copy(SavedProject(title), Entry(WorkspaceEntryKind.Task, title));
        Assert.Equal(title, copy.Title); Assert.Equal(title, copy.Tasks[0].Title);
        Assert.Contains(title, Encoding.UTF8.GetString(copy.BindRecipient(Guid.NewGuid())));
    }
    [Fact]
    public void Invalid_unicode_is_not_replaced_and_titles_are_not_sliced()
    {
        Assert.ThrowsAny<ArgumentException>(() => Copy(SavedProject("\ud800")));
        Assert.ThrowsAny<ArgumentException>(() => Copy(SavedProject(new string('x', 801))));
    }
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(120001)]
    public void Zero_negative_or_overlong_display_lifetime_refuses(int milliseconds) =>
        Assert.Throws<ArgumentException>(() => LocalProjectGlance.Capture(SavedProject(), [], Guid.NewGuid(), At, TimeSpan.FromMilliseconds(milliseconds)));
    [Fact]
    public void Non_UTC_copy_timestamp_and_missing_recipient_nonce_refuse()
    {
        Assert.Throws<ArgumentException>(() => LocalProjectGlance.Capture(SavedProject(), [], Guid.NewGuid(), At.ToOffset(TimeSpan.FromHours(1)), TimeSpan.FromMinutes(1)));
        Assert.Throws<ArgumentException>(() => Copy().BindRecipient(Guid.Empty));
    }
    [Fact]
    public void Mutating_the_caller_array_or_returned_wire_does_not_rewrite_reviewed_content()
    {
        var original = Entry(WorkspaceEntryKind.Task); var source = new[] { original };
        var copy = Copy(null, source); source[0] = Entry(WorkspaceEntryKind.Task, "changed");
        Assert.Equal(original.Id, copy.Tasks[0].Id);
        var nonce = Guid.NewGuid(); var first = copy.BindRecipient(nonce); first[0] = 0;
        Assert.Equal((byte)'A', copy.BindRecipient(nonce)[0]);
        Assert.Throws<NotSupportedException>(() => ((IList<LocalProjectGlance.TaskStatus>)copy.Tasks)[0] = new(Guid.NewGuid(), "changed", true));
    }
}
