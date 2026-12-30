// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Projects;
using Avalonia.Headless.XUnit;

namespace Aquavelle.UI.Tests.Features.Connected;

// Real original commands/setters and existing Gateway ports. All cases authored UNRUN.
// Synthetic replies establish neither Server state nor native/physical memory behavior.
public sealed partial class CloudSessionTests
{
    [AvaloniaTheory]
    [InlineData("export", "enter")] [InlineData("export", "release")]
    [InlineData("discussion", "enter")] [InlineData("discussion", "release")]
    public async Task OriginalProjectPreviewReadStillBorrowsItsCapturedDtoAcrossBothBusyEdges(string kind, string edge)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var editor = ProjectEditor(session);
        http.Route = (request, _) => ProjectWrite(request) ? R1133ProjectReply(session, request)
            : Task.FromException<HttpResponseMessage>(new HttpRequestException("Actual preview transport did not return a scope"));
        var (first, _) = await R1133TwoSavedProjects(editor);
        editor.Projects.Add(first.ReturnedValue!); editor.Selected = first.ReturnedValue;
        editor.OfferProjectDiscussion = (_, _) => false;
        Task? nested = null; var called = false;
        void Borrowed(string? property)
        {
            if (called || property != nameof(editor.IsBusy) || editor.IsBusy) return; called = true;
            editor.Selected = null; editor.Projects.Clear(); editor.NewProject(); editor.Name = "nested during original read";
            Assert.True(editor.HasRequestBorrow);
            nested = editor.SaveCommand.ExecuteAsync(null);
            Assert.False(first.Action.IsExplicitlyRetired);
        }
        PropertyChangingEventHandler changing = (_, args) => Borrowed(args.PropertyName);
        PropertyChangedEventHandler changed = (_, args) => Borrowed(args.PropertyName);
        if (edge == "enter") editor.PropertyChanging += changing; else editor.PropertyChanged += changed;
        try
        {
            if (kind == "export") await editor.ReviewExportScopeCommand.ExecuteAsync(null);
            else await editor.DiscussSavedSummaryCommand.ExecuteAsync(null);
        }
        finally
        {
            if (edge == "enter") editor.PropertyChanging -= changing; else editor.PropertyChanged -= changed;
        }
        Assert.True(called); Assert.NotNull(nested); await nested!;
        Assert.False(editor.HasRequestBorrow); Assert.False(first.Action.IsExplicitlyRetired);
        // The nested producer may be refused by genuine Busy/currentness; no ACK or success is forced.
        editor.ClearPrivateContext(); editor.NewProject(); editor.Name = "later explicit after original read returned";
        await editor.SaveCommand.ExecuteAsync(null); Assert.True(first.Action.IsExplicitlyRetired);
    }

    [AvaloniaTheory]
    [InlineData("project", "changing", true)] [InlineData("project", "changed", true)]
    [InlineData("task", "changing", true)] [InlineData("task", "changed", true)]
    [InlineData("project", "changing", false)] [InlineData("project", "changed", false)]
    [InlineData("task", "changing", false)] [InlineData("task", "changed", false)]
    public async Task IncomingOrPreviousSelectionValueIsBorrowedUntilItsActualWholeSetterReturns(string kind, string edge, bool incoming)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var editor = ProjectEditor(session); http.Route = (request, _) => ProjectWrite(request) ? R1133ProjectReply(session, request, tasks: true) : null;
        var (first, _) = await R1133TwoSavedProjects(editor); var child = Assert.Single(first.ReturnedValue!.Tasks);
        editor.Selected = !incoming && kind == "project" ? first.ReturnedValue : null;
        editor.SelectedTask = !incoming && kind == "task" ? child : null;
        Task? nested = null; var called = false;
        var property = kind == "project" ? nameof(editor.Selected) : nameof(editor.SelectedTask);
        void Borrowed(string? name)
        {
            if (called || name != property) return; called = true;
            editor.Selected = null; editor.SelectedTask = null; editor.Projects.Clear(); editor.NewProject(); editor.Name = "nested during original setter";
            nested = editor.SaveCommand.ExecuteAsync(null); Assert.False(first.Action.IsExplicitlyRetired);
        }
        PropertyChangingEventHandler changing = (_, args) => Borrowed(args.PropertyName);
        PropertyChangedEventHandler changed = (_, args) => Borrowed(args.PropertyName);
        if (edge == "changing") editor.PropertyChanging += changing; else editor.PropertyChanged += changed;
        try { if (kind == "project") editor.Selected = incoming ? first.ReturnedValue : null; else editor.SelectedTask = incoming ? child : null; }
        finally { if (edge == "changing") editor.PropertyChanging -= changing; else editor.PropertyChanged -= changed; }
        Assert.True(called); Assert.NotNull(nested); await nested!; Assert.False(first.Action.IsExplicitlyRetired);
        editor.ClearPrivateContext(); editor.NewProject(); editor.Name = "later explicit after original setter returned";
        await editor.SaveCommand.ExecuteAsync(null); Assert.True(first.Action.IsExplicitlyRetired);
    }

    [AvaloniaTheory]
    [InlineData("new")] [InlineData("edit-selected")] [InlineData("discard")]
    [InlineData("edit-task")] [InlineData("new-task")] [InlineData("restore")] [InlineData("clear")]
    public async Task ActualWholeEditorTaskResetAndClearCallsRetainTheirNestedParentBorrowThroughFinalCallbacks(string operation)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var editor = ProjectEditor(session); http.Route = (request, _) => ProjectWrite(request) ? R1133ProjectReply(session, request, tasks: true) : null;
        var (first, snapshot) = await R1133TwoSavedProjects(editor); var child = Assert.Single(first.ReturnedValue!.Tasks);
        if (operation is "edit-selected" or "new-task")
        { editor.SelectedTask = child; editor.EditTaskCommand.Execute(null); }
        if (operation == "edit-selected") editor.Selected = first.ReturnedValue;
        if (operation == "edit-task") editor.SelectedTask = child;
        if (operation == "discard")
        { editor.Selected = first.ReturnedValue; editor.EditSelectedCommand.Execute(null); editor.Name = "dirty before actual discard"; }
        Task? nested = null; var called = false;
        var changingEdge = operation is "edit-selected" or "new-task" or "discard";
        var property = operation is "edit-selected" or "edit-task" or "new-task" ? nameof(editor.TaskTitle)
            : operation == "discard" ? nameof(editor.Status) : nameof(editor.HasSavedProject);
        void Borrowed(string? name)
        {
            if (called || name != property) return; called = true;
            editor.ClearPrivateContext(); editor.NewProject(); editor.Name = "nested inside actual " + operation;
            nested = editor.SaveCommand.ExecuteAsync(null); Assert.False(first.Action.IsExplicitlyRetired);
        }
        PropertyChangingEventHandler changing = (_, args) => Borrowed(args.PropertyName);
        PropertyChangedEventHandler changed = (_, args) => Borrowed(args.PropertyName);
        if (changingEdge) editor.PropertyChanging += changing; else editor.PropertyChanged += changed;
        try
        {
            switch (operation)
            {
                case "new": editor.NewProject(); break;
                case "edit-selected": editor.EditSelectedCommand.Execute(null); break;
                case "discard": editor.DiscardDraftCommand.Execute(null); break;
                case "edit-task": editor.EditTaskCommand.Execute(null); break;
                case "new-task": editor.NewTaskCommand.Execute(null); break;
                case "restore": editor.RestoreDraft(snapshot); break;
                default: editor.ClearPrivateContext(); break;
            }
        }
        finally { if (changingEdge) editor.PropertyChanging -= changing; else editor.PropertyChanged -= changed; }
        Assert.True(called); Assert.NotNull(nested); await nested!;
        Assert.False(first.Action.IsExplicitlyRetired);
        // Original reentry can supersede the nested editor before Send; the actual outcome stays held.
        editor.ClearPrivateContext(); editor.NewProject(); editor.Name = "later explicit after whole owner returned";
        await editor.SaveCommand.ExecuteAsync(null); Assert.True(first.Action.IsExplicitlyRetired);
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task RestoredCopiedConcurrencyTupleIsADenialOnlyUntilTheRealNextPutUsesANewerBaseline(bool includeSnapshot)
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var editor = ProjectEditor(session); http.Route = (request, _) => ProjectWrite(request) ? R1133ProjectReply(session, request) : null;
        var (first, snapshot) = await R1133TwoSavedProjects(editor);
        if (!includeSnapshot) snapshot["project"] = null;
        editor.RestoreDraft(snapshot);
        Assert.NotSame(first.ReturnedValue, editor.Selected);
        Assert.DoesNotContain(editor.Projects, item => ReferenceEquals(item, first.ReturnedValue));
        Assert.Equal(first.ReturnedValue!.Id.ToString(), editor.CaptureDraft()["id"]!.GetValue<string>());
        Assert.Equal(first.ReturnedValue.Revision, editor.CaptureDraft()["revision"]!.GetValue<long>());
        editor.Name = "actual next PUT from copied tuple"; await editor.SaveCommand.ExecuteAsync(null);
        var next = editor.Submissions.Last(); var request = Assert.IsType<ProjectInput>(next.ParsedRequest);
        Assert.Equal(first.ReturnedValue.Id, next.Values.ProjectId); Assert.Equal(first.ReturnedValue.Revision, request.ExpectedRevision);
        Assert.False(first.Action.IsExplicitlyRetired); Assert.Same(next.ReturnedValue, next.SavedBaselineAcknowledgement);
        Assert.Equal(first.ReturnedValue.Revision + 1, next.ReturnedValue!.Revision);
        editor.Name = "later explicit from genuinely installed newer revision"; await editor.SaveCommand.ExecuteAsync(null);
        Assert.True(first.Action.IsExplicitlyRetired);
    }

    [AvaloniaFact]
    public async Task ActualSelectionObserverThrowRestoresTheOriginalSetupBorrowWithoutLosingItsException()
    {
        var clock = new Clock(); var http = new Gateway(); using var session = await CreateAsync(new Authorization(clock), clock, http);
        using var editor = ProjectEditor(session); http.Route = (request, _) => ProjectWrite(request) ? R1133ProjectReply(session, request) : null;
        var (first, _) = await R1133TwoSavedProjects(editor); editor.Selected = null;
        var original = new IOException("Actual Selected observer failure");
        PropertyChangingEventHandler observer = (_, args) => { if (args.PropertyName == nameof(editor.Selected)) throw original; };
        editor.PropertyChanging += observer;
        try { Assert.Same(original, Assert.Throws<IOException>(() => editor.Selected = first.ReturnedValue)); }
        finally { editor.PropertyChanging -= observer; }
        Assert.Null(editor.Selected); Assert.False(first.Action.IsExplicitlyRetired);
        editor.Projects.Clear(); editor.NewProject(); editor.Name = "later explicit after actual setter exception";
        await editor.SaveCommand.ExecuteAsync(null); Assert.True(first.Action.IsExplicitlyRetired);
    }

    private static async Task<(CloudProjectsViewModel.ProjectSubmission First, JsonObject Snapshot)> R1133TwoSavedProjects(CloudProjectsViewModel editor)
    {
        editor.NewProject(); editor.Name = "first saved project"; await editor.SaveCommand.ExecuteAsync(null);
        var first = Assert.Single(editor.Submissions); var snapshot = editor.CaptureDraft();
        Assert.Same(first.ReturnedValue, first.SavedBaselineAcknowledgement);
        editor.NewProject(); editor.Name = "second distinct saved project"; await editor.SaveCommand.ExecuteAsync(null);
        Assert.Equal(2, editor.Submissions.Count); Assert.False(first.Action.IsExplicitlyRetired);
        Assert.True(editor.Projects.Remove(first.ReturnedValue!)); // Remove only the ordinary committed view's exact row.
        return (first, snapshot);
    }
    private static async Task<HttpResponseMessage> R1133ProjectReply(CloudSessionViewModel session, HttpRequestMessage request, bool tasks = false)
    {
        var input = (await request.Content!.ReadFromJsonAsync(PlatformJsonContext.Default.ProjectInput))!;
        var update = request.Method == HttpMethod.Put;
        var id = update ? Guid.Parse(request.RequestUri!.Segments.Last()) : Guid.NewGuid();
        return ProjectResponse(ProjectResult(session, input.Name, input.Description) with
        {
            Id = id, Revision = update ? checked(input.ExpectedRevision!.Value + 1) : 1,
            Notes = input.Notes, Plan = input.Plan, Language = input.Language,
            Tasks = tasks ? [new(Guid.NewGuid(), "Synthetic returned task", true)] : []
        });
    }
}
