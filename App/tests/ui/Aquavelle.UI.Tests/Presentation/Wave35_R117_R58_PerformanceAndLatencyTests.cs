// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Domain.Enums;
using Aquavelle.Platform.Contracts;
using Aquavelle.Platform.Contracts.Media;
using Aquavelle.Presentation.Companion;
using Aquavelle.Presentation.Design;
using Aquavelle.Presentation.Preferences;
using Aquavelle.UI.Features.Profile;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Platform;
using Aquavelle.UI.Shell;
using Aquavelle.UI.Views;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Home;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Innvt.Framework.Avalonia.Controls;
using Microsoft.Extensions.Logging.Abstractions;
using ProductWorkspaceShell = Aquavelle.Presentation.Controls.WorkspaceShell;

namespace Aquavelle.UI.Tests.Presentation;

public sealed class Wave35_R117_R58_PerformanceAndLatencyTests : IDisposable
{
    private const double FrameBudgetMs = 16.7d;
    private const double InputLatencyBudgetMs = 100.0d;
    private readonly string _directory = Path.Combine(AppContext.BaseDirectory, "wave35-perf-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    private sealed record CellSpec(string Id, double Width, double Height, bool Solid, bool ReducedMotion, bool ExpectedCompact);

    private sealed record MetricStats(
        int Count,
        double MinMs,
        double MedianMs,
        double P95Ms,
        double MaxMs,
        int ExceedancesOverBudget,
        double BudgetMs,
        double[] SamplesMs);

    private sealed record CellReport(
        string Id,
        double Width,
        double Height,
        bool Solid,
        bool ReducedMotion,
        bool GlassFallbackVerified,
        MetricStats InputDispatchAndLayout,
        MetricStats InputSoftwareSkiaRender,
        MetricStats InputToDestination,
        MetricStats SteadyFrameRender);

    private sealed record BenchmarkReceipt(
        string RequirementIds,
        string RecordedAtUtc,
        string MachineArchitecture,
        string OsDescription,
        string RuntimeDescription,
        int ProcessorCount,
        string ExecutionSurface,
        string AppVersion,
        double ColdStartupAndFirstFrameMs,
        CellReport[] Cells,
        string SoftwareBackdropLimitNote,
        string ContentionAndScopeNote);

    [AvaloniaFact]
    public async Task R117_R58_EightCellMatrix_MeasuresRealFrameWorkAndInputToDestinationLatency()
    {
        Directory.CreateDirectory(_directory);
        var environment = new MutableVisualEnvironment();
        using var host = await CreateReadyMainHostAsync(_directory, environment);
        try
        {
            host.Window.Width = 1280;
            host.Window.Height = 800;
            host.Window.RequestedThemeVariant = ThemeVariant.Dark;
            host.Window.Background = new SolidColorBrush(Color.Parse("#09090b"));
            if (Math.Abs(host.Window.RenderScaling - 1.0) > 0.01) host.Window.SetRenderScaling(1.0);

            var coldStartTicks = Stopwatch.GetTimestamp();
            host.Window.Show();
            Settle(host.Window);
            using (var coldFrame = host.Window.CaptureRenderedFrame())
            {
                Assert.NotNull(coldFrame);
            }
            var coldStartupAndFirstFrameMs = ElapsedMs(coldStartTicks);
            Assert.False(host.Main.ShowWelcome);
            Assert.Single(host.Window.GetVisualDescendants().OfType<HomeView>());

            var cells = new CellSpec[]
            {
                new("wide-1280-glass-normal", 1280, 800, false, false, false),
                new("wide-1280-solid-normal", 1280, 800, true, false, false),
                new("wide-1280-glass-reduced", 1280, 800, false, true, false),
                new("wide-1280-solid-reduced", 1280, 800, true, true, false),
                new("compact-390-glass-normal", 390, 844, false, false, true),
                new("compact-390-solid-normal", 390, 844, true, false, true),
                new("compact-390-glass-reduced", 390, 844, false, true, true),
                new("compact-390-solid-reduced", 390, 844, true, true, true),
            };

            var routes = new (string Kind, string Target)[]
            {
                ("nav", "community"),
                ("nav", "bloom"),
                ("nav", "haven"),
                ("nav", "atlas"),
                ("nav", "market"),
                ("nav", "profile"),
                ("nav", "home"),
                ("assistant", "open"),
                ("assistant", "close"),
                ("nav", "recovery"),
                ("nav", "language"),
                ("nav", "home"),
            };

            // One route-template JIT warm-up cycle after coldStartupAndFirstFrameMs so the 8-cell matrix
            // measures steady runtime navigation & rendering rather than one-time .NET JIT compilation.
            foreach (var (warmKind, warmTarget) in routes)
            {
                if (warmKind == "nav") host.Main.Navigate(warmTarget);
                else if (warmTarget == "open") host.Main.OpenAssistantCommand.Execute(null);
                else host.Main.CloseAssistantCommand.Execute(null);
                Dispatcher.UIThread.RunJobs();
                host.Window.UpdateLayout();
            }
            host.Main.CloseAssistantCommand.Execute(null);
            host.Main.Navigate("home");
            Dispatcher.UIThread.RunJobs();
            host.Window.UpdateLayout();

            var reports = new List<CellReport>(cells.Length);
            var failures = new List<string>();
            foreach (var cell in cells)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();

                host.Main.CloseAssistantCommand.Execute(null);
                host.Main.Navigate("home");
                host.Main.Appearance.Material = cell.Solid ? MaterialMode.Solid : MaterialMode.Glass;
                host.Main.Appearance.ReduceMotion = cell.ReducedMotion;
                environment.Update(new VisualEnvironmentSnapshot(
                    ReduceMotion: cell.ReducedMotion,
                    ReduceTransparency: cell.Solid,
                    HighContrast: false,
                    IsActive: true));

                host.Window.Width = cell.Width;
                host.Window.Height = cell.Height;
                if (Math.Abs(host.Window.RenderScaling - 1.0) > 0.01) host.Window.SetRenderScaling(1.0);

                for (var warm = 0; warm < 2; warm++)
                {
                    Settle(host.Window);
                    using var warmFrame = host.Window.CaptureRenderedFrame();
                    Assert.NotNull(warmFrame);
                }

                var spatialShell = host.Window.GetVisualDescendants().OfType<InnvtSpatialShell>().Single();
                Assert.Equal(cell.ExpectedCompact, spatialShell.IsCompactLayout);

                var workspaceShell = host.Window.GetVisualDescendants().OfType<ProductWorkspaceShell>().Single();
                Assert.Equal(cell.ReducedMotion, host.Main.Appearance.EffectiveReduceMotion);
                Assert.Equal(cell.ReducedMotion, workspaceShell.Classes.Contains("reduce-motion"));

                var visibleGlass = host.Window.GetVisualDescendants()
                    .OfType<Innvt.Framework.Avalonia.Controls.GlassSurface>()
                    .Where(s => s.IsVisible)
                    .ToArray();
                Assert.NotEmpty(visibleGlass);
                foreach (var surface in visibleGlass)
                {
                    if (cell.Solid)
                    {
                        Assert.Equal(GlassMaterialMode.SolidReducedTransparency, surface.EffectiveMaterialMode);
                        Assert.Equal(0d, surface.EffectiveBlurRadius);
                    }
                    else
                    {
                        Assert.Equal(GlassMaterialMode.FrostedDefault, surface.EffectiveMaterialMode);
                        Assert.True(surface.EffectiveBlurRadius > 0d);
                    }
                }

                var navAndLayoutSamples = new double[routes.Length];
                var renderSamples = new double[routes.Length];
                var inputSamples = new double[routes.Length];
                var slowestRoute = string.Empty;
                var slowestTotalMs = -1d;
                var slowestNavMs = 0d;
                var slowestLayoutMs = 0d;
                var slowestRenderMs = 0d;
                for (var i = 0; i < routes.Length; i++)
                {
                    var (kind, target) = routes[i];
                    var t0 = Stopwatch.GetTimestamp();
                    if (kind == "nav")
                    {
                        Assert.True(host.Main.Navigate(target));
                    }
                    else if (target == "open")
                    {
                        host.Main.OpenAssistantCommand.Execute(null);
                    }
                    else
                    {
                        host.Main.CloseAssistantCommand.Execute(null);
                    }

                    var tNav = Stopwatch.GetTimestamp();
                    host.Window.UpdateLayout();
                    var tLayout = Stopwatch.GetTimestamp();
                    Dispatcher.UIThread.RunJobs();
                    using var frame = host.Window.CaptureRenderedFrame();
                    var tRender = Stopwatch.GetTimestamp();

                    var dispatchLayoutMs = (tLayout - t0) * 1000.0d / Stopwatch.Frequency;
                    var renderMs = (tRender - tLayout) * 1000.0d / Stopwatch.Frequency;
                    var totalMs = (tRender - t0) * 1000.0d / Stopwatch.Frequency;
                    navAndLayoutSamples[i] = dispatchLayoutMs;
                    renderSamples[i] = renderMs;
                    inputSamples[i] = totalMs;
                    if (totalMs > slowestTotalMs)
                    {
                        slowestTotalMs = totalMs;
                        slowestRoute = $"{kind}:{target}";
                        slowestNavMs = (tNav - t0) * 1000.0d / Stopwatch.Frequency;
                        slowestLayoutMs = (tLayout - tNav) * 1000.0d / Stopwatch.Frequency;
                        slowestRenderMs = renderMs;
                    }

                    Assert.NotNull(frame);
                    Assert.Equal((int)cell.Width, frame!.PixelSize.Width);
                    Assert.Equal((int)cell.Height, frame.PixelSize.Height);
                    if (kind == "nav") Assert.Equal(target, host.Main.SelectedModule!.Id);
                    else Assert.Equal(target == "open", host.Main.IsAssistantOpen);
                }

                const int frameCount = 12;
                var frameSamples = new double[frameCount];
                for (var i = 0; i < frameCount; i++)
                {
                    var t0 = Stopwatch.GetTimestamp();
                    host.Window.InvalidateVisual();
                    Dispatcher.UIThread.RunJobs();
                    host.Window.UpdateLayout();
                    using var frame = host.Window.CaptureRenderedFrame();
                    frameSamples[i] = ElapsedMs(t0);
                    Assert.NotNull(frame);
                }

                var dispatchLayoutStats = ComputeStats(navAndLayoutSamples, InputLatencyBudgetMs);
                var renderStats = ComputeStats(renderSamples, InputLatencyBudgetMs);
                var inputStats = ComputeStats(inputSamples, InputLatencyBudgetMs);
                var frameStats = ComputeStats(frameSamples, FrameBudgetMs);

                reports.Add(new CellReport(
                    cell.Id,
                    cell.Width,
                    cell.Height,
                    cell.Solid,
                    cell.ReducedMotion,
                    GlassFallbackVerified: false,
                    dispatchLayoutStats,
                    renderStats,
                    inputStats,
                    frameStats));

                if (frameStats.MedianMs > FrameBudgetMs)
                    failures.Add($"Cell {cell.Id} steady-frame median {frameStats.MedianMs:F2}ms exceeded {FrameBudgetMs:F1}ms (p95={frameStats.P95Ms:F2}ms, max={frameStats.MaxMs:F2}ms).");
                if (dispatchLayoutStats.P95Ms > InputLatencyBudgetMs)
                    failures.Add($"Cell {cell.Id} dispatch+layout p95 {dispatchLayoutStats.P95Ms:F2}ms exceeded {InputLatencyBudgetMs:F1}ms (median={dispatchLayoutStats.MedianMs:F2}ms, max={dispatchLayoutStats.MaxMs:F2}ms, skiaRenderMedian={renderStats.MedianMs:F2}ms, slowest={slowestRoute} nav={slowestNavMs:F2}ms layout={slowestLayoutMs:F2}ms render={slowestRenderMs:F2}ms).");
                if (cell.Solid && inputStats.MedianMs > InputLatencyBudgetMs)
                    failures.Add($"Solid cell {cell.Id} end-to-end input-to-destination median {inputStats.MedianMs:F2}ms exceeded {InputLatencyBudgetMs:F1}ms (p95={inputStats.P95Ms:F2}ms, max={inputStats.MaxMs:F2}ms, slowest={slowestRoute} nav={slowestNavMs:F2}ms layout={slowestLayoutMs:F2}ms render={slowestRenderMs:F2}ms).");
            }

            var pairVerified = new Dictionary<(double Width, bool ReducedMotion), bool>();
            foreach (var group in reports.GroupBy(r => (r.Width, r.ReducedMotion)))
            {
                var glass = group.Single(r => !r.Solid);
                var solid = group.Single(r => r.Solid);
                var faster = solid.InputToDestination.MedianMs < glass.InputToDestination.MedianMs;
                pairVerified[group.Key] = faster;
                if (!faster)
                {
                    failures.Add($"Glass fallback did not reduce median input-to-destination latency for {group.Key}: solid={solid.InputToDestination.MedianMs:F2}ms vs glass={glass.InputToDestination.MedianMs:F2}ms.");
                }
            }

            for (var i = 0; i < reports.Count; i++)
            {
                var r = reports[i];
                reports[i] = r with { GlassFallbackVerified = pairVerified[(r.Width, r.ReducedMotion)] };
            }

            var glassSummary = string.Join("; ", reports.Where(r => !r.Solid).Select(r =>
                $"{r.Id} median={r.InputToDestination.MedianMs:F2}ms (render={r.InputSoftwareSkiaRender.MedianMs:F2}ms)"));
            var solidSummary = string.Join("; ", reports.Where(r => r.Solid).Select(r =>
                $"{r.Id} median={r.InputToDestination.MedianMs:F2}ms (render={r.InputSoftwareSkiaRender.MedianMs:F2}ms)"));
            var softwareBackdropLimitNote = $"Unvarnished Avalonia Headless CPU-Skia measurements: FrostedDefault Glass applies single-threaded CPU SKImageFilter.CreateBlur(15.6) per surface during CaptureRenderedFrame() ({glassSummary}), whereas SolidReducedTransparency sets BlurRadius=0 ({solidSummary}), proving R58 deterministic glass fallback across all 4 (Width, ReducedMotion) pairs. Hardware Metal/GPU compositor display timing remains scoped to physical hardware.";

            var receiptPath = Environment.GetEnvironmentVariable("AQUAVELLE_WAVE35_PERF_RECEIPT_PATH");
            if (!string.IsNullOrWhiteSpace(receiptPath))
            {
                var receiptDir = Path.GetDirectoryName(receiptPath);
                if (!string.IsNullOrWhiteSpace(receiptDir)) Directory.CreateDirectory(receiptDir);

                var receipt = new BenchmarkReceipt(
                    "R58, R117",
                    DateTimeOffset.UtcNow.ToString("O"),
                    RuntimeInformation.ProcessArchitecture.ToString(),
                    RuntimeInformation.OSDescription,
                    RuntimeInformation.FrameworkDescription,
                    Environment.ProcessorCount,
                    "Avalonia 12 Headless Skia (CaptureRenderedFrame software/Skia composition, RenderScaling=1.0, Dark theme)",
                    typeof(MainView).Assembly.GetName().Version?.ToString() ?? "0.4.4",
                    Math.Round(coldStartupAndFirstFrameMs, 3),
                    reports.ToArray(),
                    softwareBackdropLimitNote,
                    "Measured deterministically in-process without synthetic delays; coldStartupAndFirstFrameMs is un-warmed while the 8-cell steady navigation loop follows one route-template JIT warm-up pass and inter-cell GC collection on Release CPU Skia composition without GPU compositor or concurrent heavy builds. Budgets: SteadyFrameRender median <= 16.7ms (all 8 cells), InputDispatchAndLayout p95 <= 100.0ms (all 8 cells), Solid InputToDestination median <= 100.0ms (all 4 Solid cells), and Solid < Glass on every pair.");

                var json = JsonSerializer.Serialize(receipt, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(receiptPath, json);
            }

            if (failures.Count > 0)
                Assert.Fail(string.Join(Environment.NewLine, failures));
        }
        finally
        {
            host.Main.SealInteractiveAdmission();
            await host.Main.PrepareShutdownAsync();
        }
    }

    private static MetricStats ComputeStats(double[] samples, double budgetMs)
    {
        var sorted = samples.OrderBy(v => v).ToArray();
        var count = sorted.Length;
        var median = count % 2 == 1 ? sorted[count / 2] : 0.5d * (sorted[(count / 2) - 1] + sorted[count / 2]);
        var p95Idx = Math.Clamp((int)Math.Ceiling(0.95d * count) - 1, 0, count - 1);
        var rounded = samples.Select(v => Math.Round(v, 3)).ToArray();
        return new MetricStats(
            count,
            Math.Round(sorted[0], 3),
            Math.Round(median, 3),
            Math.Round(sorted[p95Idx], 3),
            Math.Round(sorted[^1], 3),
            sorted.Count(v => v > budgetMs),
            budgetMs,
            rounded);
    }

    private static double ElapsedMs(long startTimestamp) =>
        (Stopwatch.GetTimestamp() - startTimestamp) * 1000.0d / Stopwatch.Frequency;

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static async Task<PerfHost> CreateReadyMainHostAsync(string directory, IVisualEnvironment environment)
    {
        var init = new ReadyInit();
        init.Complete();
        var locale = new AppLocaleService(Path.Combine(directory, "language.json"));
        var session = new CloudSessionViewModel(new NoopAuth(), Path.Combine(directory, "gateway.json"));
        var files = new NoopFiles();
        var workspace = new PlatformWorkspace(locale, session, new NoopLocal(), files, files, files, new NoopPlayback(),
            new ConnectedDraftStore(new NoopSecure(), Path.Combine(directory, "drafts")));
        var profile = new LocalProfileViewModel(new NoopAppInfo(), init, new NoopProfiles(), new NoopAccessibility(),
            NullLogger<LocalProfileViewModel>.Instance);
        var appearance = new AppearanceViewModel(new NoopPreferences(), environment);
        var main = new MainViewModel(profile, appearance, workspace);
        await main.InitializeAsync();
        return new PerfHost(main);
    }

    private sealed class PerfHost : IDisposable
    {
        public MainViewModel Main { get; }
        public Window Window { get; }

        public PerfHost(MainViewModel main)
        {
            Main = main;
            Window = new Window { Width = 1280, Height = 800, Content = new MainView(main) };
        }

        public void Dispose()
        {
            Window.Close();
            Main.Dispose();
        }
    }

    private sealed class MutableVisualEnvironment : IVisualEnvironment
    {
        public VisualEnvironmentSnapshot Snapshot { get; private set; } = new() { IsObservationCurrent = true };
        public event EventHandler? Changed;
        public void Refresh() => Changed?.Invoke(this, EventArgs.Empty);
        public void SetActive(bool active) => Update(Snapshot with { IsActive = active });
        public void Update(VisualEnvironmentSnapshot snapshot)
        {
            Snapshot = snapshot with { IsObservationCurrent = true };
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private sealed class ReadyInit : IDatabaseInitializationService
    {
        private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Complete() => _ready.TrySetResult();
        public Task InitializeAsync(CancellationToken ct = default) => _ready.Task.WaitAsync(ct);
    }

    private sealed class NoopAuth : ICloudAuthorizationService
    {
        public Task<CloudSessionTokens?> RestoreAsync(CloudConnectionOptions options, CancellationToken ct = default) => Task.FromResult<CloudSessionTokens?>(null);
        public Task<CloudSessionTokens> SignInAsync(CloudConnectionOptions options, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<CloudSessionTokens> RefreshAsync(CloudConnectionOptions options, CloudSessionTokens tokens, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SignOutAsync(CloudConnectionOptions options, CloudSessionTokens? tokens, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoopLocal : ILocalWorkspaceService
    {
        public Task<IReadOnlyList<LocalProjectDto>> GetProjectsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<LocalProjectDto>>([]);
        public Task<LocalProjectDto> SaveProjectAsync(Guid? id, string title, string description, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<WorkspaceEntryDto>> GetEntriesAsync(Guid projectId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<WorkspaceEntryDto>>([]);
        public Task<WorkspaceEntryDto> SaveEntryAsync(Guid? id, Guid projectId, WorkspaceEntryKind kind, string title, string body, bool isCompleted, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteEntryAsync(Guid id, CancellationToken ct = default) => Task.CompletedTask;
        public Task DeleteProjectAsync(Guid id, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<LocalAttachmentDto>> GetAttachmentsAsync(Guid entryId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<LocalAttachmentDto>>([]);
        public Task<LocalAttachmentDto> AddAttachmentAsync(Guid entryId, string fileName, string contentType, Stream source, CancellationToken ct = default) => throw new NotSupportedException();
        public Task CopyAttachmentAsync(Guid attachmentId, Stream destination, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteAttachmentAsync(Guid attachmentId, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoopFiles : ILocalAttachmentFiles, IWorkspaceArchiveFiles, IWorkspaceArchiveService
    {
        public Task<ChosenAttachment?> ChooseAttachmentAsync(CancellationToken ct = default) => Task.FromResult<ChosenAttachment?>(null);
        public Task<LocalAttachmentExportResult> SaveAttachmentAsync(string fileName, Stream completedContent, CancellationToken ct = default) => Task.FromResult(new LocalAttachmentExportResult(false));
        public Task<WorkspaceArchiveExportResult> SaveExportAsync(Stream encryptedArchive, CancellationToken ct = default) => Task.FromResult(new WorkspaceArchiveExportResult(false));
        public Task<Stream?> ChooseRestoreAsync(CancellationToken ct = default) => Task.FromResult<Stream?>(null);
        public Task ExportAsync(Stream destination, string password, CancellationToken ct = default) => Task.CompletedTask;
        public Task<WorkspaceRestorePreview> PreviewRestoreAsync(Stream source, string password, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkspaceRestoreResult> RestoreAsync(WorkspaceRestorePreview preview, bool restorePreferences, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class NoopSecure : ISecureStorageService
    {
        public Task<string?> GetAsync(string key) => Task.FromResult<string?>(null);
        public Task SetAsync(string key, string value) => Task.CompletedTask;
        public Task<bool> RemoveAsync(string key) => Task.FromResult(true);
    }

    private sealed class NoopPlayback : IMediaPlayback
    {
        public MediaPlaybackAvailability Availability => new(false, "Unused");
        public Task OpenAsync(MediaPlaybackRequest request, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task PauseAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task CloseAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class NoopAppInfo : IAppInfoService { public AppStatusDto GetStatus() => new("Aquavelle", "0.4.4", "local/wave35-parity.db"); }
    private sealed class NoopAccessibility : IAccessibilityService { public double FontScale => 1.0; public event EventHandler? FontScaleChanged { add { } remove { } } }
    private sealed class NoopPreferences : IPresentationPreferenceStore
    {
        public Task<PresentationPreferences> LoadAsync(CancellationToken ct = default) => Task.FromResult(new PresentationPreferences());
        public Task SaveAsync(PresentationPreferences preferences, CancellationToken ct = default) => Task.CompletedTask;
    }
    private sealed class NoopProfiles : ILocalProfileService
    {
        private readonly AppProfileDto _profile = new(Guid.NewGuid(), "Local user", Currency.INR, DateTime.UtcNow);
        public Task<AppProfileDto> GetAsync(CancellationToken ct = default) => Task.FromResult(_profile);
        public Task<AppProfileDto> SaveAsync(string displayName, Currency preferredCurrency, CancellationToken ct = default) => Task.FromResult(_profile);
    }
}
