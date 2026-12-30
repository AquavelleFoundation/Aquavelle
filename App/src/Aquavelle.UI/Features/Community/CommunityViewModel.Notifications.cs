// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Platform.Client;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Localization;
using CommunityToolkit.Mvvm.Input;
using Innvt.Framework.Avalonia.Presentation;

// The original read/watch publications guard these backing commits around every borrowed notification.
#pragma warning disable MVVMTK0034
namespace Aquavelle.UI.Features.Community;

public partial class CommunityViewModel
{
    // One actual service page, not an accumulating notification cache or event cursor.
    private string? _notificationPageCursor, _notificationNextCursor;
    private object _notificationPageInput = new(), _notificationWatchInput = new();
    public bool HasMoreNotifications => _notificationNextCursor is not null;
    public bool IsFirstNotificationPage => _notificationPageCursor is null;
    internal Exception? FirstUpdatesFailure { get; private set; }

    [RelayCommand] private Task LoadNotificationsAsync() => LoadNotificationPageAsync(_notificationPageCursor);
    [RelayCommand] private Task FirstNotificationsAsync() => LoadNotificationPageAsync(null);
    [RelayCommand] private Task NextNotificationsAsync() => _notificationNextCursor is { } next
        ? LoadNotificationPageAsync(next) : Task.CompletedTask;
    private Task LoadNotificationPageAsync(string? cursor)
    {
        if (IsDisposed) return Task.CompletedTask;
        var read = CaptureNotificationPage();
        return StartRead(read, (current, client, ct) => ReadNotificationPageAsync(current, client, cursor, ct), true);
    }
    private ReadPublication CaptureNotificationPage(Func<bool>? originalCurrent = null)
    {
        var input = new object(); _notificationPageInput = input; // Attempt retirement precedes every borrowed callback.
        var rows = Notifications;
        var read = CaptureRead(nameof(Notification));
        read.TargetCurrent = () => ReferenceEquals(input, _notificationPageInput) && ReferenceEquals(rows, Notifications)
            && (originalCurrent?.Invoke() ?? true);
        return read;
    }
    private async Task ReadNotificationPageAsync(ReadPublication read, PlatformClient client, string? cursor,
        CancellationToken ct)
    {
        var route = "api/v1/community/notifications?limit=20" + (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor));
        var page = await client.GetAsync<Page<NotificationDto>>(route, ct);
        ct.ThrowIfCancellationRequested();
        if (!read.Current) return;
        if (page.Items is null || page.Items.Length > 20 || page.Items.Any(row => row is null || row.Id == Guid.Empty
            || row.Summary is null || row.Kind is null || row.Destination is null || row.CreatedAtUtc == default)
            || page.Items.Select(row => row.Id).Distinct().Count() != page.Items.Length
            || page.NextCursor is { } next && (page.Items.Length == 0 || next == cursor || next.Length is 0 or > 128
                || next.Any(value => !char.IsAsciiLetterOrDigit(value) && value is not ('+' or '/' or '='))))
            throw new InvalidDataException(AppText.Get("ui.notifications.invalid.page"));
        try
        {
            // All service validation precedes mutation. Borrowed callback failures can retain a real partial clear/add prefix.
            var selected = Notification;
            if (selected is not null) read.NotifyBackingChanging(nameof(Notification));
            if (!read.Current) return;
            _notification = null; _notificationPageCursor = cursor; _notificationNextCursor = null;
            if (selected is not null) OnPropertyChanged(nameof(Notification));
            if (!read.Current) return;
            Notifications.Clear();
            if (!read.Current) return;
            foreach (var row in page.Items)
            {
                Notifications.Add(row);
                if (!read.Current) return;
            }
            _notificationNextCursor = page.NextCursor;
            OnPropertyChanged(nameof(HasMoreNotifications));
            if (!read.Current) return;
            OnPropertyChanged(nameof(IsFirstNotificationPage));
        }
        catch (Exception error) { throw ReadPublication.MarkPresentationFailure(error); }
    }

    [RelayCommand(IncludeCancelCommand = true)] private Task WatchUpdatesAsync(CancellationToken cancellationToken) =>
        IsDisposed ? Task.CompletedTask : AdmitOperation(() => WatchUpdatesCoreAsync(cancellationToken));
    private async Task WatchUpdatesCoreAsync(CancellationToken cancellationToken)
    {
        if (!IsPresentationAlive || !Session.IsContextReady || Session.IsChangingContext || IsWatchingUpdates
            || !Session.IsSignedIn || Session.Client is not { } client) return;
        if (notificationEnvironment is not { } environment)
        {
            var unavailable = CaptureRead(nameof(UpdatesMessage));
            var text = AppText.Get("ui.live.updates.foreground.unavailable");
            PublishWatchValue(unavailable, nameof(UpdatesMessage), _updatesMessage, text, () => _updatesMessage = text);
            return;
        }
        if (!environment.Snapshot.IsActive)
        {
            var inactive = CaptureRead(nameof(UpdatesMessage));
            var text = AppText.Get("ui.live.updates.foreground.stopped");
            PublishWatchValue(inactive, nameof(UpdatesMessage), _updatesMessage, text, () => _updatesMessage = text);
            return;
        }
        var watch = new object(); _notificationWatchInput = watch;
        var read = CaptureRead(nameof(IsWatchingUpdates), nameof(UpdatesMessage));
        read.TargetCurrent = () => ReferenceEquals(watch, _notificationWatchInput);
        var publication = read.Publication;
        var failures = new PresentationCleanup();
        void AttemptCleanup(Action action) => failures.Attempt(() =>
        {
            try { action(); }
            catch (Exception error) { FirstUpdatesFailure ??= error; throw; }
        });
        CancellationTokenSource? lifetime = null;
        IAsyncEnumerator<PlatformUpdateDto>? reader = null;
        var ct = cancellationToken;
        var activityGate = new object();
        var activityOpen = false;
        var activityRetired = 0;
        TaskCompletionSource? originalActivityCallback = null;
        // At most three actual cleanup sites: cached read, one Cancel, one unsubscribe.
        var activityFailures = new List<Exception>(3);
        EventHandler? activityChanged = null;
        bool Listening() => Volatile.Read(ref activityRetired) == 0 && environment.Snapshot.IsActive
            && read.Current && Session.IsContextReady && !Session.IsChangingContext && !ct.IsCancellationRequested;
        void OnActivityChanged(object? sender, EventArgs args)
        {
            TaskCompletionSource returned;
            lock (activityGate)
            {
                if (!activityOpen || activityRetired != 0) return;
                try { if (environment.Snapshot.IsActive) return; }
                catch (Exception error) { activityFailures.Add(error); }
                // Retire before any borrowed cancellation callback, including a throwing/reentrant one.
                Volatile.Write(ref activityRetired, 1);
                originalActivityCallback = returned = new(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            try { lifetime!.Cancel(); } // Same original source; no queued UI cancellation or replacement watch.
            catch (Exception error) { lock (activityGate) activityFailures.Add(error); }
            finally { returned.TrySetResult(); } // No product publication follows in this callback.
        }
        async Task ConsumeOriginalAsync()
        {
            if (!PublishWatchValue(read, nameof(IsWatchingUpdates), _isWatchingUpdates, true, () => _isWatchingUpdates = true) || !Listening()) return;
            var listeningText = AppText.Get("ui.live.updates.listening");
            if (!PublishWatchValue(read, nameof(UpdatesMessage), _updatesMessage, listeningText,
                () => _updatesMessage = listeningText) || !Listening()) return;
            reader = client.ReadPlatformUpdatesAsync(ct).GetAsyncEnumerator(ct);
            while (await reader.MoveNextAsync())
            {
                if (!Listening()) break;
                var update = reader.Current;
                if (update.Type != "notifications" || update.Status is not ("ready" or "changed")) continue;
                var cursor = update.Status == "ready" ? null : _notificationPageCursor;
                var pageRead = CaptureNotificationPage(Listening);
                // The original stream Task awaits the actual page Task, including client/response cleanup. Stop cancels that same read.
                await ReadNotificationPageAsync(pageRead, client, cursor, ct);
                if (!Listening()) break;
                var text = AppText.Get("ui.live.updates.listening");
                if (!PublishWatchValue(read, nameof(UpdatesMessage), _updatesMessage, text, () => _updatesMessage = text)) break;
            }
            if (Listening())
            {
                var text = AppText.Get("ui.live.updates.ended");
                PublishWatchValue(read, nameof(UpdatesMessage), _updatesMessage, text, () => _updatesMessage = text);
            }
        }
        try
        {
            lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, publication.Token); ct = lifetime.Token;
            activityChanged = OnActivityChanged;
            lock (activityGate) activityOpen = true;
            environment.Changed += activityChanged;
            // Close an inactive transition that occurred during the actual event subscription.
            OnActivityChanged(environment, EventArgs.Empty);
            if (Listening()) await ConsumeOriginalAsync();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception failure)
        {
            var error = ReadPublication.UnwrapPresentationFailure(failure);
            FirstUpdatesFailure ??= error;
            AttemptCleanup(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw());
            AttemptCleanup(() =>
            {
                if (!Listening()) return;
                var text = AppText.Get("ui.live.updates.failed");
                PublishWatchValue(read, nameof(UpdatesMessage), _updatesMessage, text, () => _updatesMessage = text);
            });
        }
        finally
        {
            Task? activityReturn;
            lock (activityGate) { activityOpen = false; activityReturn = originalActivityCallback?.Task; }
            if (activityChanged is not null)
            {
                try { environment.Changed -= activityChanged; }
                catch (Exception error) { lock (activityGate) activityFailures.Add(error); }
            }
            // An entered callback can synchronously resume this Task from Cancel. Join its own
            // body return before disposing that source or releasing the watching flag.
            if (activityReturn is not null) await activityReturn;
            Exception[] receivedActivityFailures;
            lock (activityGate) receivedActivityFailures = [.. activityFailures];
            foreach (var error in receivedActivityFailures)
                AttemptCleanup(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw());
            if (reader is not null)
            {
                try { await reader.DisposeAsync(); }
                catch (Exception error) { FirstUpdatesFailure ??= error; AttemptCleanup(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw()); }
            }
            if (lifetime is not null) AttemptCleanup(lifetime.Dispose);
            // A failed borrowed Changing cannot hold this exact settled watch forever. Preserve it, then release under the original owner.
            bool Owns() => ReferenceEquals(watch, _notificationWatchInput) && IsCurrentPublication(publication);
            if (Owns() && Volatile.Read(ref activityRetired) != 0)
                AttemptCleanup(() =>
                {
                    var text = AppText.Get("ui.live.updates.foreground.stopped");
                    PublishWatchValue(read, nameof(UpdatesMessage), _updatesMessage, text, () => _updatesMessage = text);
                });
            if (Owns() && _isWatchingUpdates)
            {
                AttemptCleanup(() => OnPropertyChanging(nameof(IsWatchingUpdates)));
                if (Owns())
                {
                    _isWatchingUpdates = false;
                    AttemptCleanup(() => OnPropertyChanged(nameof(IsWatchingUpdates)));
                }
            }
        }
        failures.ThrowIfFailed();
    }
    private bool PublishWatchValue<T>(ReadPublication read, string name, T previous, T value, Action commit)
    {
        if (!read.Current) return false;
        if (EqualityComparer<T>.Default.Equals(previous, value)) return read.Current;
        read.NotifyBackingChanging(name);
        if (!read.Current) return false;
        commit(); OnPropertyChanged(name);
        return read.Current;
    }
}

#pragma warning restore MVVMTK0034
