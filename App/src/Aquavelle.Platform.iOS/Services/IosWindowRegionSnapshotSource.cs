// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 Aquavelle contributors.
using CoreFoundation;
using Foundation;
using Innvt.Framework.Abstractions.Presentation;
using UIKit;

namespace Aquavelle.Platform.iOS.Services;

/// <summary>
/// Fail-closed iOS <see cref="IWindowRegionSnapshotSource"/> reporting logical point bounds and asymmetric
/// <see cref="UIView.SafeAreaInsets"/> from the foreground active <see cref="UIWindowScene"/> without
/// synthesizing foldable hinges or claiming unshipped iOS 27.1+ Duo bindings.
/// </summary>
public sealed class IosWindowRegionSnapshotSource : IWindowRegionSnapshotSource, IDisposable
{
    private readonly object _gate = new();
    private readonly List<NSObject> _observers = [];
    private WindowRegionSnapshot _currentSnapshot = new(
        CapabilityKnowledgeKind.Unknown,
        0,
        0,
        0,
        ReadOnlySpan<WindowReservedRegion>.Empty);
    private long _generation;
    private bool _disposed;
    private bool _orientationNotificationsStarted;

    public WindowRegionSnapshot CurrentSnapshot
    {
        get
        {
            lock (_gate) return _currentSnapshot;
        }
    }

    public event EventHandler? SnapshotChanged;

    public IosWindowRegionSnapshotSource()
    {
        try
        {
            if (NSThread.IsMain)
            {
                UIDevice.CurrentDevice.BeginGeneratingDeviceOrientationNotifications();
                _orientationNotificationsStarted = true;
            }
            else
            {
                DispatchQueue.MainQueue.DispatchAsync(() =>
                {
                    if (_disposed) return;
                    UIDevice.CurrentDevice.BeginGeneratingDeviceOrientationNotifications();
                    _orientationNotificationsStarted = true;
                    RefreshOnMain();
                });
            }

            _observers.Add(UIApplication.Notifications.ObserveDidBecomeActive((_, _) => Refresh()));
            _observers.Add(UIApplication.Notifications.ObserveWillResignActive((_, _) => Refresh()));
            _observers.Add(UIApplication.Notifications.ObserveContentSizeCategoryChanged((_, _) => Refresh()));
            _observers.Add(NSNotificationCenter.DefaultCenter.AddObserver(
                UIDevice.OrientationDidChangeNotification,
                _ => Refresh()));
            Refresh();
        }
        catch (Exception)
        {
            // Preserve fail-closed Unknown snapshot rather than crashing app composition.
        }
    }

    public void Refresh()
    {
        if (NSThread.IsMain) RefreshOnMain();
        else DispatchQueue.MainQueue.DispatchAsync(RefreshOnMain);
    }

    private void RefreshOnMain()
    {
        var next = Observe(_generation + 1);
        EventHandler? handlers;
        lock (_gate)
        {
            if (_disposed) return;
            if (SnapshotsEquivalent(_currentSnapshot, next)) return;
            _generation = next.Generation;
            _currentSnapshot = next;
            handlers = SnapshotChanged;
        }

        handlers?.Invoke(this, EventArgs.Empty);
    }

    private static WindowRegionSnapshot Observe(long nextGeneration)
    {
        var activeScenes = UIApplication.SharedApplication.ConnectedScenes
            .OfType<UIWindowScene>()
            .Where(scene => scene.ActivationState == UISceneActivationState.ForegroundActive)
            .ToArray();
        var window = activeScenes.SelectMany(scene => scene.Windows).FirstOrDefault(w => w.IsKeyWindow)
            ?? activeScenes.SelectMany(scene => scene.Windows).FirstOrDefault();
        if (window is null)
            return new(CapabilityKnowledgeKind.Unknown, 0, 0, nextGeneration, ReadOnlySpan<WindowReservedRegion>.Empty);

        var width = (double)window.Bounds.Width;
        var height = (double)window.Bounds.Height;
        if (!double.IsFinite(width) || width <= 0 || !double.IsFinite(height) || height <= 0)
            return new(CapabilityKnowledgeKind.Unknown, 0, 0, nextGeneration, ReadOnlySpan<WindowReservedRegion>.Empty);

        var insets = window.SafeAreaInsets;
        var regions = new List<WindowReservedRegion>(4);
        AddSafeAreaRegion(regions, 0, 0, width, (double)insets.Top, width, height);
        AddSafeAreaRegion(regions, 0, Math.Max(0, height - (double)insets.Bottom), width, (double)insets.Bottom, width, height);
        AddSafeAreaRegion(regions, 0, 0, (double)insets.Left, height, width, height);
        AddSafeAreaRegion(regions, Math.Max(0, width - (double)insets.Right), 0, (double)insets.Right, height, width, height);

        return new(CapabilityKnowledgeKind.Received, width, height, nextGeneration, regions.ToArray());
    }

    private static void AddSafeAreaRegion(
        List<WindowReservedRegion> regions,
        double rawX,
        double rawY,
        double rawWidth,
        double rawHeight,
        double windowW,
        double windowH)
    {
        if (regions.Count >= WindowRegionSnapshot.MaximumRegions) return;
        if (!double.IsFinite(rawX) || !double.IsFinite(rawY) || !double.IsFinite(rawWidth) || !double.IsFinite(rawHeight)) return;
        var x = Math.Clamp(rawX, 0, windowW);
        var y = Math.Clamp(rawY, 0, windowH);
        var right = Math.Clamp(rawX + rawWidth, x, windowW);
        var bottom = Math.Clamp(rawY + rawHeight, y, windowH);
        var width = Math.Min(right - x, windowW - x);
        var height = Math.Min(bottom - y, windowH - y);
        if (width <= 0 || height <= 0 || x + width > windowW || y + height > windowH) return;
        regions.Add(new(WindowReservedRegionKind.SystemBar, WindowRegionOcclusionKind.Occluding, x, y, width, height));
    }

    private static bool SnapshotsEquivalent(WindowRegionSnapshot current, WindowRegionSnapshot candidate)
    {
        if (current.Knowledge != candidate.Knowledge
            || !current.WindowWidthDip.Equals(candidate.WindowWidthDip)
            || !current.WindowHeightDip.Equals(candidate.WindowHeightDip)
            || current.Regions.Count != candidate.Regions.Count)
            return false;
        for (var i = 0; i < current.Regions.Count; i++)
        {
            if (current.Regions[i] != candidate.Regions[i]) return false;
        }
        return true;
    }

    public void Dispose()
    {
        List<NSObject> toDispose;
        bool stopOrientation;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            SnapshotChanged = null;
            toDispose = [.. _observers];
            _observers.Clear();
            stopOrientation = _orientationNotificationsStarted;
            _orientationNotificationsStarted = false;
        }

        void Release()
        {
            foreach (var observer in toDispose) observer.Dispose();
            if (stopOrientation) UIDevice.CurrentDevice.EndGeneratingDeviceOrientationNotifications();
        }

        if (NSThread.IsMain) Release();
        else DispatchQueue.MainQueue.DispatchAsync(Release);
    }
}
