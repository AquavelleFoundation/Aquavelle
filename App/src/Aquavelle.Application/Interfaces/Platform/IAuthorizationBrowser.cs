// SPDX-License-Identifier: MPL-2.0
namespace Aquavelle.Application.Interfaces.Platform;

public interface IAuthorizationBrowser
{
    Task<Uri> AuthorizeAsync(Uri authorizationUri, Uri redirectUri, CancellationToken ct = default);
}

/// <summary>Receives only an app-owned OAuth callback; token exchange remains outside native entry points.</summary>
public static class AuthorizationCallbackBroker
{
    private static readonly object Gate = new();
    private static TaskCompletionSource<Uri>? _pending;
    private static Uri? _expected;
    public static Task<Uri> Begin(Uri redirectUri, CancellationToken ct)
    {
        lock (Gate)
        {
            if (_pending is not null) throw new InvalidOperationException("A sign-in request is already open.");
            _expected = redirectUri;
            var pending = _pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var registration = ct.Register(() =>
            {
                lock (Gate)
                    if (ReferenceEquals(_pending, pending)) { _pending = null; _expected = null; pending.TrySetCanceled(ct); }
            });
            _ = pending.Task.ContinueWith(_ => registration.Dispose(), CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return pending.Task;
        }
    }
    public static bool Complete(Uri callback)
    {
        lock (Gate)
        {
            if (_pending is null || _expected is null || callback.Scheme != _expected.Scheme
                || callback.Authority != _expected.Authority || callback.AbsolutePath != _expected.AbsolutePath) return false;
            var completion = _pending; _pending = null; _expected = null;
            return completion.TrySetResult(callback);
        }
    }
    public static void Cancel()
    {
        lock (Gate) { var pending = _pending; _pending = null; _expected = null; pending?.TrySetCanceled(); }
    }
}
