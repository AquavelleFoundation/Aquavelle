// SPDX-License-Identifier: MPL-2.0
using System.Reflection;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Domain.Entities;
using Aquavelle.Domain.Enums;
using Aquavelle.Presentation.Preferences;

namespace Aquavelle.Synthetic.Desktop;

internal sealed class MemoryAppInfo : IAppInfoService
{
    public AppStatusDto GetStatus() => new("Aquavelle Synthetic Preview", typeof(MemoryAppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.4.4-synthetic", "Memory only — lost on close");
}
internal sealed class MemoryInitialization : IDatabaseInitializationService
{
    public Task InitializeAsync(CancellationToken ct = default)
    { ct.ThrowIfCancellationRequested(); return Task.CompletedTask; }
}
internal sealed class MemoryAccessibility : IAccessibilityService
{
    public double FontScale => 1;
    public event EventHandler? FontScaleChanged { add { } remove { } }
}
internal sealed class MemoryAppearance : IPresentationPreferenceStore
{
    private PresentationPreferences _value = new(AppearanceMode.Light, MaterialMode.Solid, ReduceMotion: true);
    public Task<PresentationPreferences> LoadAsync(CancellationToken ct = default)
    { ct.ThrowIfCancellationRequested(); return Task.FromResult(_value); }
    public Task SaveAsync(PresentationPreferences preferences, CancellationToken ct = default)
    { ct.ThrowIfCancellationRequested(); _value = preferences; return Task.CompletedTask; }
}
internal sealed class SyntheticVisualEnvironment : IVisualEnvironment
{
    public VisualEnvironmentSnapshot Snapshot { get; private set; } = new(ReduceMotion: true, ReduceTransparency: true,
        Description: "Synthetic preview; no native accessibility or material capability is claimed.");
    public event EventHandler? Changed;
    public void Refresh() => Changed?.Invoke(this, EventArgs.Empty);
    public void SetActive(bool active)
    { Snapshot = Snapshot with { IsActive = active }; Changed?.Invoke(this, EventArgs.Empty); }
}
internal sealed class MemoryProfile : ILocalProfileService
{
    private readonly object _gate = new();
    private AppProfileDto _value = new(Guid.NewGuid(), "Synthetic preview visitor", Currency.INR, DateTime.UtcNow);
    public Task<AppProfileDto> GetAsync(CancellationToken ct = default)
    { lock (_gate) { ct.ThrowIfCancellationRequested(); return Task.FromResult(_value); } }
    public Task<AppProfileDto> SaveAsync(string displayName, Currency preferredCurrency, CancellationToken ct = default)
    {
        AppProfile.ValidatePreferences(displayName, preferredCurrency);
        lock (_gate)
        {
            ct.ThrowIfCancellationRequested();
            _value = _value with { DisplayName = displayName.Trim(), PreferredCurrency = preferredCurrency };
            return Task.FromResult(_value);
        }
    }
}

/// <summary>Fictional local records only. Original view-model tasks may use worker threads.</summary>
internal sealed class MemoryWorkspace : ILocalWorkspaceService, IDisposable
{
    private readonly object _gate = new();
    private readonly Dictionary<Guid, LocalProjectDto> _projects = [];
    private readonly Dictionary<Guid, WorkspaceEntryDto> _entries = [];
    private readonly Dictionary<Guid, LocalAttachmentDto> _attachments = [];
    private bool _disposed;
    public MemoryWorkspace()
    {
        var at = DateTime.UtcNow;
        var first = new LocalProjectDto(Guid.NewGuid(), "Synthetic garden journal", "Fictional records; all changes disappear when this preview closes.", at, at);
        var second = new LocalProjectDto(Guid.NewGuid(), "Synthetic project B", "A separate fictional selection for captured-target confirmation.", at, at);
        _projects.Add(first.Id, first); _projects.Add(second.Id, second);
        var note = new WorkspaceEntryDto(Guid.NewGuid(), first.Id, WorkspaceEntryKind.Note, "Synthetic planting note", "Try editing this fictional note.", false, at, at);
        var task = new WorkspaceEntryDto(Guid.NewGuid(), first.Id, WorkspaceEntryKind.Task, "Synthetic watering task", "No real work or user data is represented.", false, at, at);
        _entries.Add(note.Id, note); _entries.Add(task.Id, task);
        var attachment = new LocalAttachmentDto(Guid.NewGuid(), note.Id, "synthetic-garden-note.txt", "text/plain", 0, at);
        _attachments.Add(attachment.Id, attachment); // Metadata-only fixture; no file/stream is opened.
    }
    private void RequireOpen(CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this); ct.ThrowIfCancellationRequested();
    }
    public Task<IReadOnlyList<LocalProjectDto>> GetProjectsAsync(CancellationToken ct = default)
    { lock (_gate) { RequireOpen(ct); return Task.FromResult<IReadOnlyList<LocalProjectDto>>(_projects.Values.OrderByDescending(p => p.UpdatedAtUtc).ToArray()); } }
    public Task<LocalProjectDto> SaveProjectAsync(Guid? id, string title, string description, CancellationToken ct = default)
    {
        LocalProject.Validate(title, description);
        lock (_gate)
        {
            RequireOpen(ct); var at = DateTime.UtcNow;
            var value = id is { } existing
                ? _projects.TryGetValue(existing, out var old) ? old with { Title = title.Trim(), Description = description.Trim(), UpdatedAtUtc = at }
                    : throw new InvalidOperationException("This synthetic project no longer exists. Refresh the preview.")
                : new LocalProjectDto(Guid.NewGuid(), title.Trim(), description.Trim(), at, at);
            _projects[value.Id] = value; return Task.FromResult(value);
        }
    }
    public Task<IReadOnlyList<WorkspaceEntryDto>> GetEntriesAsync(Guid projectId, CancellationToken ct = default)
    { lock (_gate) { RequireOpen(ct); return Task.FromResult<IReadOnlyList<WorkspaceEntryDto>>(_entries.Values.Where(e => e.ProjectId == projectId).OrderByDescending(e => e.UpdatedAtUtc).ToArray()); } }
    public Task<WorkspaceEntryDto> SaveEntryAsync(Guid? id, Guid projectId, WorkspaceEntryKind kind, string title, string body,
        bool isCompleted, CancellationToken ct = default)
    {
        WorkspaceEntry.Validate(kind, title, body, isCompleted);
        lock (_gate)
        {
            RequireOpen(ct);
            if (!_projects.ContainsKey(projectId)) throw new InvalidOperationException("Choose a synthetic project that still exists.");
            var at = DateTime.UtcNow; WorkspaceEntryDto value;
            if (id is { } existing)
            {
                if (!_entries.TryGetValue(existing, out var old) || old.ProjectId != projectId || old.Kind != kind)
                    throw new InvalidOperationException("This synthetic entry no longer belongs to the selected project/kind.");
                value = old with { Title = title.Trim(), Body = body.Trim(), IsCompleted = isCompleted, UpdatedAtUtc = at };
            }
            else value = new(Guid.NewGuid(), projectId, kind, title.Trim(), body.Trim(), isCompleted, at, at);
            _entries[value.Id] = value; return Task.FromResult(value);
        }
    }
    public Task DeleteProjectAsync(Guid id, CancellationToken ct = default)
    {
        lock (_gate)
        {
            RequireOpen(ct);
            var entries = _entries.Values.Where(e => e.ProjectId == id).Select(e => e.Id).ToHashSet();
            foreach (var key in _attachments.Values.Where(a => entries.Contains(a.EntryId)).Select(a => a.Id).ToArray()) _attachments.Remove(key);
            foreach (var key in entries) _entries.Remove(key);
            _projects.Remove(id); return Task.CompletedTask;
        }
    }
    public Task DeleteEntryAsync(Guid id, CancellationToken ct = default)
    {
        lock (_gate)
        {
            RequireOpen(ct);
            foreach (var key in _attachments.Values.Where(a => a.EntryId == id).Select(a => a.Id).ToArray()) _attachments.Remove(key);
            _entries.Remove(id); return Task.CompletedTask;
        }
    }
    public Task<IReadOnlyList<LocalAttachmentDto>> GetAttachmentsAsync(Guid entryId, CancellationToken ct = default)
    { lock (_gate) { RequireOpen(ct); return Task.FromResult<IReadOnlyList<LocalAttachmentDto>>(_attachments.Values.Where(a => a.EntryId == entryId).ToArray()); } }
    public Task DeleteAttachmentAsync(Guid id, CancellationToken ct = default)
    { lock (_gate) { RequireOpen(ct); _attachments.Remove(id); return Task.CompletedTask; } }
    public Task<LocalAttachmentDto> AddAttachmentAsync(Guid entryId, string fileName, string contentType, Stream source, CancellationToken ct = default)
        => Task.FromException<LocalAttachmentDto>(new NotSupportedException("Importing files is unavailable in the memory-only synthetic preview."));
    public Task CopyAttachmentAsync(Guid attachmentId, Stream destination, CancellationToken ct = default)
        => Task.FromException(new NotSupportedException("Exporting files is unavailable in the memory-only synthetic preview."));
    public void Dispose()
    { lock (_gate) { _disposed = true; _attachments.Clear(); _entries.Clear(); _projects.Clear(); } }
}
internal sealed class UnavailablePreviewFiles : ILocalAttachmentFiles
{
    public Task<ChosenAttachment?> ChooseAttachmentAsync(CancellationToken ct = default)
        => Task.FromException<ChosenAttachment?>(new NotSupportedException("File picking is unavailable in the memory-only synthetic preview."));
    public Task<LocalAttachmentExportResult> SaveAttachmentAsync(string fileName, Stream completedContent, CancellationToken ct = default)
        => Task.FromException<LocalAttachmentExportResult>(new NotSupportedException("Export is unavailable in the memory-only synthetic preview."));
}
