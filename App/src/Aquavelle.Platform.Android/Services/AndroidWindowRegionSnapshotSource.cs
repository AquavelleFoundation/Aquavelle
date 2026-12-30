// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 Aquavelle contributors.
using Android.App;
using Android.Graphics;
using Android.OS;
using Android.Views;
using Innvt.Framework.Abstractions.Presentation;

namespace Aquavelle.Platform.Android.Services;

/// <summary>
/// Fail-closed Android <see cref="IWindowRegionSnapshotSource"/> reporting logical DIP window bounds,
/// active system bars, and display cutouts from observed Android window metrics without synthesizing hinges.
/// Shared Jetpack WindowInfoTracker folding-feature integration belongs in Innvt.Framework.Platform.Android.
/// </summary>
public sealed class AndroidWindowRegionSnapshotSource : IWindowRegionSnapshotSource, IDisposable
{
    private readonly object _gate = new();
    private WindowRegionSnapshot _currentSnapshot = new(
        CapabilityKnowledgeKind.Unknown,
        0,
        0,
        0,
        ReadOnlySpan<WindowReservedRegion>.Empty);
    private long _generation;
    private bool _disposed;

    public WindowRegionSnapshot CurrentSnapshot
    {
        get
        {
            lock (_gate) return _currentSnapshot;
        }
    }

    public event EventHandler? SnapshotChanged;

    /// <summary>Refreshes the observed window snapshot from the current resumed/configured Android activity.</summary>
    public void Refresh(Activity? activity)
    {
        var mainLooper = Looper.MainLooper;
        if (mainLooper is not null && !mainLooper.IsCurrentThread) return;

        var next = Observe(activity, _generation + 1);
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

    private static WindowRegionSnapshot Observe(Activity? activity, long nextGeneration)
    {
        if (activity is null || activity.IsFinishing || activity.IsDestroyed)
            return new(CapabilityKnowledgeKind.Unknown, 0, 0, nextGeneration, ReadOnlySpan<WindowReservedRegion>.Empty);

        var density = activity.Resources?.DisplayMetrics?.Density ?? 1f;
        if (!float.IsFinite(density) || density <= 0f) density = 1f;

        if (OperatingSystem.IsAndroidVersionAtLeast(30) && activity.WindowManager?.CurrentWindowMetrics is { } metrics)
        {
            var bounds = metrics.Bounds;
            var windowW = bounds.Width() / (double)density;
            var windowH = bounds.Height() / (double)density;
            if (!double.IsFinite(windowW) || windowW <= 0 || !double.IsFinite(windowH) || windowH <= 0)
                return new(CapabilityKnowledgeKind.Unknown, 0, 0, nextGeneration, ReadOnlySpan<WindowReservedRegion>.Empty);

            var regions = new List<WindowReservedRegion>(8);
            if (metrics.WindowInsets is { } insets)
            {
                var bars = insets.GetInsets(WindowInsets.Type.SystemBars());
                AddEdgeRegion(regions, 0, 0, windowW, bars.Top / (double)density, windowW, windowH);
                AddEdgeRegion(regions, 0, Math.Max(0, windowH - (bars.Bottom / (double)density)), windowW, bars.Bottom / (double)density, windowW, windowH);
                AddEdgeRegion(regions, 0, 0, bars.Left / (double)density, windowH, windowW, windowH);
                AddEdgeRegion(regions, Math.Max(0, windowW - (bars.Right / (double)density)), 0, bars.Right / (double)density, windowH, windowW, windowH);

                if (insets.DisplayCutout is { BoundingRects: { } cutoutRects })
                {
                    foreach (Rect rect in cutoutRects)
                    {
                        if (regions.Count >= WindowRegionSnapshot.MaximumRegions) break;
                        AddBoundedRegion(
                            regions,
                            WindowReservedRegionKind.Cutout,
                            (rect.Left - bounds.Left) / (double)density,
                            (rect.Top - bounds.Top) / (double)density,
                            rect.Width() / (double)density,
                            rect.Height() / (double)density,
                            windowW,
                            windowH);
                    }
                }
            }

            return new(CapabilityKnowledgeKind.Received, windowW, windowH, nextGeneration, regions.ToArray());
        }

        if (activity.Resources?.DisplayMetrics is { } displayMetrics)
        {
            var windowW = displayMetrics.WidthPixels / (double)density;
            var windowH = displayMetrics.HeightPixels / (double)density;
            if (double.IsFinite(windowW) && windowW > 0 && double.IsFinite(windowH) && windowH > 0)
                return new(CapabilityKnowledgeKind.Received, windowW, windowH, nextGeneration, ReadOnlySpan<WindowReservedRegion>.Empty);
        }

        return new(CapabilityKnowledgeKind.Unknown, 0, 0, nextGeneration, ReadOnlySpan<WindowReservedRegion>.Empty);
    }

    private static void AddEdgeRegion(
        List<WindowReservedRegion> regions,
        double x,
        double y,
        double width,
        double height,
        double windowW,
        double windowH) =>
        AddBoundedRegion(regions, WindowReservedRegionKind.SystemBar, x, y, width, height, windowW, windowH);

    private static void AddBoundedRegion(
        List<WindowReservedRegion> regions,
        WindowReservedRegionKind kind,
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
        regions.Add(new(kind, WindowRegionOcclusionKind.Occluding, x, y, width, height));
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
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            SnapshotChanged = null;
        }
    }
}
