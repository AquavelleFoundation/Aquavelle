// SPDX-License-Identifier: MPL-2.0
using Avalonia.Controls;
using Avalonia.Threading;

namespace Aquavelle.UI.Platform;

/// <summary>The current attached host; native ports do not own or retain a closed Avalonia window.</summary>
public static class NativeHost
{
    public static TopLevel? TopLevel { get; internal set; }
    public static async Task InvokeAsync(Func<Task> action, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (Dispatcher.UIThread.CheckAccess()) await action();
        else { var operation = await Dispatcher.UIThread.InvokeAsync(action, DispatcherPriority.Normal, ct); await operation; }
    }
    public static async Task<T> InvokeAsync<T>(Func<Task<T>> action, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (Dispatcher.UIThread.CheckAccess()) return await action();
        var operation = await Dispatcher.UIThread.InvokeAsync(action, DispatcherPriority.Normal, ct); return await operation;
    }
}
