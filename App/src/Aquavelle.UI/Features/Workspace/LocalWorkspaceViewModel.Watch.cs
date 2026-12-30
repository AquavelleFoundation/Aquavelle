// SPDX-License-Identifier: MPL-2.0
// Copyright Aquavelle contributors.
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Domain.Enums;
using Aquavelle.UI.Localization;
using CommunityToolkit.Mvvm.Input;
using Innvt.Framework.Core.Localization;

namespace Aquavelle.UI.Features.Workspace;

public partial class LocalWorkspaceViewModel
{
    private readonly ILocalProjectWatchTransport? _watchTransport;
    private WatchReview? _watchReview;
    internal Func<bool>? WatchParentCurrent { get; set; }
    internal Func<Func<bool>?>? CaptureWatchParentScope { get; set; }
    internal Func<bool>? WatchContinueOriginal { get; set; }
    // Route admission is separate from the gateway connection preference. Until a
    // real original product route choice is supplied, Google relay stays disabled.
    // Capture returns the original preference/currentness predicate, never a future
    // selected profile, provider or mutable global-device lookup.
    internal Func<LocalWatchDeliveryRoute, Func<bool>?> CaptureWatchRouteScope { get; set; } =
        route => route == LocalWatchDeliveryRoute.AppleWatchConnectivity ? static () => true : null;
    internal LocalWatchSendResult? LastWatchResult { get; private set; }
    private sealed record TaskRevision(Guid Id, DateTime UpdatedAtUtc, string Title, bool Complete);
    private sealed record WatchReview(LocalProjectGlance Copy, ILocalWatchRecipient Recipient,
        LocalWatchRecipientReview RecipientReview, long ProjectContext, long InputVersion, Guid Project,
        LocalProjectDto OriginalSavedProject, TaskRevision[] TaskRevisions, Func<bool> OriginalParentCurrent,
        Func<bool> OriginalRouteCurrent)
    { internal bool Submitted, GoogleRelayApproved; }
    public bool WatchSharingSupported => _watchTransport is not null;
    public bool WatchCopyCanSend => _watchReview is { Submitted: false } review
        && (review.RecipientReview.Route != LocalWatchDeliveryRoute.GoogleWearDataLayer || review.GoogleRelayApproved);
    public bool WatchIsAppleRecipient => _watchReview?.RecipientReview.Platform == LocalWatchPlatform.AppleWatch;
    public bool WatchIsWearRecipient => _watchReview?.RecipientReview.Platform == LocalWatchPlatform.WearOs;
    public bool WatchHasNativeRecipientName => !string.IsNullOrEmpty(_watchReview?.RecipientReview.NativeName);
    public bool WatchHasNodeReference => !string.IsNullOrEmpty(_watchReview?.RecipientReview.NodeReference);
    public string WatchNativeRecipientName => LanguageTags.IsolateDisplaySegment(_watchReview?.RecipientReview.NativeName ?? "");
    public string WatchNodeReference => LanguageTags.IsolateDisplaySegment(_watchReview?.RecipientReview.NodeReference ?? "");
    public bool WatchRequiresGoogleRelayApproval => _watchReview?.RecipientReview.Route == LocalWatchDeliveryRoute.GoogleWearDataLayer;
    public bool WatchApprovalCanChange => _watchReview is { Submitted: false };
    public bool WatchGoogleRelayApproved
    {
        get => _watchReview?.GoogleRelayApproved == true;
        set
        {
            if (_watchReview is not { Submitted: false } review || !WatchRequiresGoogleRelayApproval
                || review.GoogleRelayApproved == value) return;
            review.GoogleRelayApproved = value;
            OnPropertyChanged(); OnPropertyChanged(nameof(WatchCopyCanSend));
        }
    }
    public bool HasWatchReview => _watchReview is not null;
    public LocalProjectGlance? WatchCopy => _watchReview?.Copy;
    public IReadOnlyList<string> WatchTaskLines => _watchReview?.Copy.Tasks.Select(task =>
        (task.Completed ? AppText.Get("ui.watch.complete") : AppText.Get("ui.watch.open")) + ": " + task.Title).ToArray() ?? [];
    private bool WatchCurrent(WatchReview review) => WatchSourceCurrent(review) && WatchParentCurrent?.Invoke() == true
        && _watchTransport?.IsRecipientCurrent(review.Recipient) == true;
    private bool WatchSourceCurrent(WatchReview review) => !_disposed && !_stopping && ReferenceEquals(_watchReview, review)
        && review.RecipientReview.IsSupported && review.Recipient.Review == review.RecipientReview
        && _watchTransport?.DeliveryRoute == review.RecipientReview.Route
        && _projectContext == review.ProjectContext && CurrentProject?.Id == review.Project
        && ReferenceEquals(CurrentProject, review.OriginalSavedProject) && WatchTaskRevisionsCurrent(review)
        && FormRecovery.TryGetOwnedInputStamp(out var stamp) && stamp.InputVersion == review.InputVersion
        && review.Copy.ExpiresAt > DateTimeOffset.UtcNow && review.OriginalParentCurrent() && review.OriginalRouteCurrent();
    private bool WatchTaskRevisionsCurrent(WatchReview review) => WatchTaskRevisionsCurrent(review.Project, review.TaskRevisions);
    private bool WatchTaskRevisionsCurrent(Guid project, TaskRevision[] revisions)
    {
        var index = 0;
        foreach (var row in Entries)
        {
            if (row.ProjectId != project) return false;
            if (row.Kind != WorkspaceEntryKind.Task) continue;
            if (index >= revisions.Length) return false;
            var before = revisions[index++];
            if (row.Id != before.Id || row.UpdatedAtUtc != before.UpdatedAtUtc || row.Title != before.Title
                || row.IsCompleted != before.Complete) return false;
        }
        return index == revisions.Length;
    }
    private void PublishWatchReview()
    {
        foreach (var name in new[] { nameof(WatchCopyCanSend), nameof(HasWatchReview), nameof(WatchCopy), nameof(WatchTaskLines),
            nameof(WatchIsAppleRecipient), nameof(WatchIsWearRecipient), nameof(WatchHasNativeRecipientName), nameof(WatchHasNodeReference),
            nameof(WatchNativeRecipientName), nameof(WatchNodeReference), nameof(WatchRequiresGoogleRelayApproval), nameof(WatchGoogleRelayApproved), nameof(WatchApprovalCanChange) })
            OnPropertyChanged(name);
    }
    [RelayCommand]
    private Task PrepareWatchCopyAsync() => RunAsync(async ct =>
    {
        if (_disposed || _stopping || CurrentProject is not { } project || _watchTransport is null
            || WatchParentCurrent?.Invoke() != true || !FormRecovery.TryGetOwnedInputStamp(out var stamp)) return;
        var parentCurrent = CaptureWatchParentScope?.Invoke();
        if (parentCurrent is null || !parentCurrent()) return;
        var context = _projectContext; var inputVersion = stamp.InputVersion;
        // Permission for a provider route precedes even native discovery/activation.
        var route = _watchTransport.DeliveryRoute;
        var originalRouteCurrent = CaptureWatchRouteScope(route);
        if (originalRouteCurrent is null || !originalRouteCurrent())
        { Message = AppText.Get("ui.watch.route.unavailable"); return; }
        var actual = _watchTransport.PrepareRecipientAsync(ct);
        var recipient = await actual;
        if (_disposed || _stopping || !parentCurrent() || _projectContext != context || CurrentProject?.Id != project.Id
            || WatchParentCurrent?.Invoke() != true || !FormRecovery.TryGetOwnedInputStamp(out var after)
            || after.InputVersion != inputVersion || !originalRouteCurrent() || _watchTransport.DeliveryRoute != route) return;
        if (recipient is null || !_watchTransport.IsRecipientCurrent(recipient)) { Message = AppText.Get("ui.watch.unavailable"); return; }
        var recipientReview = recipient.Review;
        if (recipientReview is null || !recipientReview.IsSupported || recipientReview.Route != route)
        { Message = AppText.Get("ui.watch.route.unavailable"); return; }
        // The existing loaded collection alone may represent a failed/old read. Join
        // the actual original service readers; cancellation cannot abandon a worker.
        var projectsWork = Task.Run(() => service.GetProjectsAsync(ct));
        var savedProjects = await projectsWork;
        var entriesWork = Task.Run(() => service.GetEntriesAsync(project.Id, ct));
        var savedRows = await entriesWork;
        if (_disposed || _stopping || !parentCurrent() || _projectContext != context || !ReferenceEquals(CurrentProject, project)
            || WatchParentCurrent?.Invoke() != true || !FormRecovery.TryGetOwnedInputStamp(out var completed)
            || completed.InputVersion != inputVersion || !_watchTransport.IsRecipientCurrent(recipient)
            || recipient.Review != recipientReview || !originalRouteCurrent()) return;
        var taskRows = savedRows.Where(row => row.Kind == WorkspaceEntryKind.Task)
            .Take(LocalProjectGlance.MaximumTasks + 1).ToArray();
        if (taskRows.Length > LocalProjectGlance.MaximumTasks)
        { Message = AppText.Get("ui.watch.cannot.prepare"); return; } // Admission only; never truncate a sent copy.
        var revisions = taskRows.Select(row => new TaskRevision(row.Id, row.UpdatedAtUtc, row.Title, row.IsCompleted)).ToArray();
        if (savedProjects.SingleOrDefault(row => row.Id == project.Id) != project || !WatchTaskRevisionsCurrent(project.Id, revisions))
        { Message = AppText.Get("ui.watch.refresh"); return; }
        try
        {
            var copy = LocalProjectGlance.Capture(project, savedRows, Guid.NewGuid(), DateTimeOffset.UtcNow,
                LocalProjectGlance.MaximumLifetime);
            var review = new WatchReview(copy, recipient, recipientReview, context, inputVersion, project.Id,
                project, revisions, parentCurrent, originalRouteCurrent);
            _watchReview = review;
            if (!WatchCurrent(review)) { _watchReview = null; return; }
            PublishWatchReview();
        }
        catch (Exception error) when (error is ArgumentException or OverflowException)
        { Message = AppText.Get("ui.watch.cannot.prepare"); }
    });
    [RelayCommand]
    private void CancelWatchCopy() { _watchReview = null; PublishWatchReview(); }
    [RelayCommand]
    private Task SendWatchCopyAsync() => RunAsync(async ct =>
    {
        var review = _watchReview;
        if (review is null || !WatchCopyCanSend || _watchTransport is null || !WatchCurrent(review))
        { Message = AppText.Get("ui.watch.expired"); return; }
        review.Submitted = true; OnPropertyChanged(nameof(WatchCopyCanSend)); OnPropertyChanged(nameof(WatchApprovalCanChange));
        if (!WatchCurrent(review)) return;
        var original = _watchTransport.SendAsync(review.Recipient, review.Copy, () => WatchCurrent(review),
            () => WatchSourceCurrent(review), () =>
            {
                if (!WatchSourceCurrent(review)) return false;
                var continued = WatchContinueOriginal?.Invoke() == true;
                return continued && WatchSourceCurrent(review);
            }, ct);
        var result = await original; LastWatchResult = result;
        if (!WatchCurrent(review)) return;
        Message = AppText.Get(result.Outcome switch
        {
            LocalWatchSendOutcome.AcceptedInMemory => "ui.watch.accepted",
            LocalWatchSendOutcome.Unknown => "ui.watch.unknown",
            LocalWatchSendOutcome.Unavailable => "ui.watch.unavailable",
            _ => "ui.watch.refused"
        });
        // The exact original review remains held for expiry-scoped phone continuation. A later
        // change/cancel retires its callback; no result grants automatic resending.
    });
}
