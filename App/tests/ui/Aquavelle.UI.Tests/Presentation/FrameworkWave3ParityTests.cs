// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Windows.Input;
using Aquavelle.Application.DTOs;
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Assistant.Core;
using Aquavelle.Domain.Enums;
using Aquavelle.Platform.Contracts;
using Aquavelle.Presentation.Controls;
using Aquavelle.Presentation.Preferences;
using Aquavelle.UI.Features.Community;
using Aquavelle.UI.Features.Connected;
using Aquavelle.UI.Features.Profile;
using Aquavelle.UI.Features.Workspace;
using Aquavelle.UI.Localization;
using Aquavelle.UI.Shell;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Innvt.Framework.Avalonia.Controls;
using Innvt.Framework.Core.Layout;
using Innvt.Framework.Modules.Calendar;
using Innvt.Framework.Modules.Chat;
using Microsoft.Extensions.Logging.Abstractions;
using ProductGlassSurface = Aquavelle.Presentation.Controls.GlassSurface;
using FrameworkGlassSurface = Innvt.Framework.Avalonia.Controls.GlassSurface;

namespace Aquavelle.UI.Tests.Presentation;

public sealed class FrameworkWave3ParityTests
{
    [AvaloniaFact]
    public async Task WorkspaceShell_GlassSurface_DefaultsFrosted_SupportsOptInTint_And_SwitchesToSolidUnderEffectiveSolid()
    {
        using var host = new ShellParityHost(1.0);
        await host.InitializeAsync();
        host.Open(1100, 760);

        var shellFrame = Find<AdaptiveShell>(host.Shell, "ShellFrame");
        var header = Find<ProductGlassSurface>(host.Shell, "HeaderChrome");
        var assistant = Find<ProductGlassSurface>(host.Shell, "AssistantRegion");

        Assert.False(shellFrame.IsSolid);
        Assert.Equal(GlassMaterialMode.FrostedDefault, header.EffectiveMaterialMode);
        Assert.Equal(24d, header.EffectiveBlurRadius);
        Assert.Null(header.Effect);
        Assert.Equal(GlassMaterialMode.FrostedDefault, assistant.EffectiveMaterialMode);

        header.UseTint = true;
        header.TintBrush = Brushes.Teal;
        Settle(host.Window);
        Assert.Equal(GlassMaterialMode.FrostedTinted, header.EffectiveMaterialMode);
        Assert.Contains("tinted", header.Classes);

        host.ViewModel.Appearance.Material = MaterialMode.Solid;
        Settle(host.Window);
        Assert.True(host.ViewModel.Appearance.EffectiveSolid);
        Assert.True(shellFrame.IsSolid);
        Assert.Equal(GlassMaterialMode.SolidReducedTransparency, header.EffectiveMaterialMode);
        Assert.Equal(0d, header.EffectiveBlurRadius);
        Assert.Equal(GlassMaterialMode.SolidReducedTransparency, assistant.EffectiveMaterialMode);

        header.UseTint = false;
        host.ViewModel.Appearance.Material = MaterialMode.Glass;
        Settle(host.Window);
        Assert.False(shellFrame.IsSolid);
        Assert.Equal(GlassMaterialMode.FrostedDefault, header.EffectiveMaterialMode);
    }

    [AvaloniaFact]
    public async Task WorkspaceShell_MultiDeviceContinuity_ClassifiesFormFactors_AppliesShellProfiles_And_ValidatesContinuityEnvelope()
    {
        using var host = new ShellParityHost(1.0);
        await host.InitializeAsync();
        host.Open(1280, 820);

        var shellFrame = Find<AdaptiveShell>(host.Shell, "ShellFrame");
        Assert.Equal(DeviceFormFactorClass.DesktopExpanded, host.ViewModel.CurrentFormFactor);
        Assert.Equal(48d, host.ViewModel.RecommendedMinTouchTarget);
        Assert.Equal(24d, host.ViewModel.RecommendedContentPadding);

        host.Window.Width = 720;
        Settle(host.Window);
        Assert.Equal(DeviceFormFactorClass.TabletMedium, host.ViewModel.CurrentFormFactor);
        Assert.Equal(16d, host.ViewModel.RecommendedContentPadding);

        host.Window.Width = 400;
        Settle(host.Window);
        Assert.Equal(DeviceFormFactorClass.PhoneCompact, host.ViewModel.CurrentFormFactor);
        Assert.Equal(NavigationLayout.BottomBar, shellFrame.ResolvedNavigationLayout);

        host.Window.Width = 220;
        Settle(host.Window);
        Assert.Equal(DeviceFormFactorClass.Watch, host.ViewModel.CurrentFormFactor);
        Assert.Equal(40d, host.ViewModel.RecommendedMinTouchTarget);
        Assert.Equal(10d, host.ViewModel.RecommendedContentPadding);

        host.Window.Width = 1000;
        host.ViewModel.DeviceProfile = ShellDeviceProfile.Foldable;
        Settle(host.Window);
        Assert.Equal(ShellDeviceProfile.Foldable, shellFrame.DeviceProfile);
        Assert.Equal(24d, shellFrame.EffectiveHingeGap);
        Assert.Equal(DeviceFormFactorClass.FoldableDualPane, host.ViewModel.CurrentFormFactor);

        host.ViewModel.FoldableHingeGap = 32;
        Settle(host.Window);
        Assert.Equal(32d, shellFrame.EffectiveHingeGap);
        Assert.Equal(32d, host.ViewModel.RecommendedHingeGap);

        host.ViewModel.DeviceProfile = ShellDeviceProfile.Spatial;
        Settle(host.Window);
        Assert.Equal(ShellDeviceProfile.Spatial, shellFrame.DeviceProfile);
        Assert.Equal(DeviceFormFactorClass.SpatialWindow, host.ViewModel.CurrentFormFactor);
        Assert.Equal(32d, host.ViewModel.RecommendedWindowCornerRadius);

        var capturedAt = new DateTimeOffset(2026, 12, 8, 18, 0, 0, TimeSpan.Zero);
        Assert.True(host.ViewModel.TryCreateContinuityEnvelope(capturedAt, out var envelope, selectionId: "project-1", cursorAnchor: "top"));
        Assert.NotNull(envelope);
        Assert.Equal(DeviceContinuityLimits.CurrentSchemaVersion, envelope.SchemaVersion);
        Assert.Equal("aquavelle", envelope.AppId);
        Assert.Equal(DeviceContinuityValidationStatus.Valid, envelope.Validate());

        Assert.False(host.ViewModel.TryCreateContinuityEnvelope(
            new DateTimeOffset(2026, 12, 8, 23, 30, 0, TimeSpan.FromHours(5.5)), out var nonUtc));
        Assert.Null(nonUtc);
    }

    [AvaloniaFact]
    public async Task AppearanceView_FormRecoveryBanner_ProjectsAllStates_And_SyncsSolidMaterial()
    {
        var store = new ControlledPreferenceStore();
        var env = new MutableVisualEnvironment();
        using var vm = new AppearanceViewModel(store, env);
        var view = new AppearanceView { DataContext = vm };
        var window = new Window { Width = 640, Height = 720, Content = view };

        try
        {
            await vm.InitializeAsync();
            window.Show();
            Settle(window);

            var banner = Find<FormRecoveryBanner>(view, "AppearanceRecoveryBanner");
            Assert.False(vm.HasUnresolvedPreferences);
            Assert.False(banner.IsVisible);
            Assert.False(banner.IsSolid);

            var pendingSave = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            store.NextSave = () => pendingSave.Task;
            vm.Material = MaterialMode.Solid;
            Settle(window);

            Assert.True(vm.HasUnresolvedPreferences);
            Assert.True(banner.IsVisible);
            Assert.True(banner.IsSolid);
            Assert.True(banner.IsWorking);
            Assert.Equal(FormRecoveryRecordKind.SavedBaseline, banner.RecordKind);
            Assert.Equal(FormRecoveryOutcomeKind.DiscardConfirm, banner.OutcomeKind);

            pendingSave.SetException(new IOException("Simulated disk error"));
            await Task.Delay(30, TestContext.Current.CancellationToken);
            Settle(window);

            Assert.True(banner.IsVisible);
            Assert.False(banner.IsWorking);
            Assert.Equal(FormRecoveryRecordKind.SavedBaseline, banner.RecordKind);
            Assert.Equal(FormRecoveryOutcomeKind.UnknownRetained, banner.OutcomeKind);

            using var neverSavedVm = new AppearanceViewModel(new ControlledPreferenceStore { NextLoadException = new IOException("Read error") }, env);
            await neverSavedVm.InitializeAsync();
            view.DataContext = neverSavedVm;
            Settle(window);

            Assert.Equal(FormRecoveryRecordKind.NeverSaved, banner.RecordKind);
            Assert.Equal(FormRecoveryOutcomeKind.UnknownRetained, banner.OutcomeKind);

            env.SetReducedTransparency(true);
            Settle(window);
            Assert.True(banner.IsSolid);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CommunityView_GroveChat_PropagatesShellSolidMaterial_And_RendersFrostedComposerSurface()
    {
        var dir = Path.Combine(Path.GetTempPath(), "aquavelle-wave3-chat-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        Window? window = null;
        try
        {
            var gateway = new FakeCommunityGateway();
            using var session = await CreateConnectedSessionAsync(dir, gateway);
            using var review = new ActionReviewViewModel(session);
            var locale = new AppLocaleService(Path.Combine(dir, "locale.json"));
            using var grove = new CommunityViewModel(session, review, locale);

            var community = new CommunityView { DataContext = grove };
            var scroller = new ScrollViewer { Content = community, Width = 780, Height = 560 };
            var shell = new AdaptiveShell
            {
                PrimaryContent = scroller,
                Width = 860,
                Height = 640,
            };
            window = new Window { Width = 900, Height = 700, Content = shell };
            window.Show();
            Settle(window);

            var chat = Find<ChatView>(community, "GroveChat");
            Assert.False(chat.IsSolid);

            var composer = chat.GetVisualDescendants().OfType<FrameworkGlassSurface>()
                .Single(g => g.Classes.Contains("innvt-chat-composer-surface"));
            Assert.Equal(GlassMaterialMode.FrostedDefault, composer.EffectiveMaterialMode);

            shell.IsSolid = true;
            Settle(window);
            Assert.True(chat.IsSolid);
            Assert.Equal(GlassMaterialMode.SolidReducedTransparency, composer.EffectiveMaterialMode);

            shell.IsSolid = false;
            Settle(window);
            Assert.False(chat.IsSolid);
            Assert.Equal(GlassMaterialMode.FrostedDefault, composer.EffectiveMaterialMode);
        }
        finally
        {
            window?.Close();
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [AvaloniaFact]
    public void LocalWorkspaceCalendarAdapter_And_CalendarView_RenderOpaqueHeader_ActiveMode_And_SolidCells()
    {
        var projectId = Guid.NewGuid();
        var entries = new[]
        {
            new WorkspaceEntryDto(Guid.NewGuid(), projectId, WorkspaceEntryKind.Task, "Entry 1", "Body 1", false,
                new DateTime(2026, 12, 8, 9, 0, 0, DateTimeKind.Utc), new DateTime(2026, 12, 8, 10, 0, 0, DateTimeKind.Utc)),
            new WorkspaceEntryDto(Guid.NewGuid(), projectId, WorkspaceEntryKind.Note, "Entry 2", "Body 2", false,
                new DateTime(2026, 12, 8, 9, 30, 0, DateTimeKind.Utc), new DateTime(2026, 12, 8, 11, 0, 0, DateTimeKind.Utc)),
            new WorkspaceEntryDto(Guid.NewGuid(), projectId, WorkspaceEntryKind.Observation, "Entry 3", "Body 3", false,
                new DateTime(2026, 12, 8, 9, 45, 0, DateTimeKind.Utc), new DateTime(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc)),
        };

        var scope = new object();
        var cmd = new ParityCommand();
        var templates = LocalWorkspaceCalendarAdapter.CreateDefaultTemplates();
        var monthSnapshot = LocalWorkspaceCalendarAdapter.CreateSnapshot(
            scope,
            s => ReferenceEquals(s, scope),
            new DateOnly(2026, 12, 1),
            CalendarPresentationMode.Month,
            entries,
            templates,
            selectEntryCommand: cmd,
            openDayCommand: cmd,
            navigateCommand: cmd);

        Assert.Equal(42, monthSnapshot.MonthDays.Count);
        var dec8 = monthSnapshot.MonthDays.Single(d => d.Date == new DateOnly(2026, 12, 8));
        Assert.Equal(2, dec8.PreviewEntries.Count);
        Assert.Equal(1, dec8.AdditionalEntryCount);
        Assert.Equal("+1 more", dec8.OverflowLabel);

        var view = new CalendarView { Snapshot = monthSnapshot };
        var window = new Window { Width = 920, Height = 720, Content = view };
        try
        {
            window.Show();
            Settle(window);

            Assert.True(view.IsPresentationCurrent);
            var header = view.GetVisualDescendants().OfType<Border>()
                .Single(b => b.Classes.Contains("innvt-calendar-header-surface"));
            Assert.True(window.TryFindResource("InnvtSurfaceBrush", window.ActualThemeVariant, out var expectedSurface));
            Assert.Same(expectedSurface, header.Background);

            var cells = view.GetVisualDescendants().OfType<Border>()
                .Where(b => b.Classes.Contains("innvt-calendar-cell"))
                .ToArray();
            Assert.Equal(42, cells.Length);
            Assert.All(cells, c => Assert.DoesNotContain("solid", c.Classes));

            view.IsSolid = true;
            Settle(window);
            Assert.All(cells, c => Assert.Contains("solid", c.Classes));

            view.Snapshot = LocalWorkspaceCalendarAdapter.CreateSnapshot(
                scope,
                s => ReferenceEquals(s, scope),
                new DateOnly(2026, 12, 1),
                CalendarPresentationMode.Agenda,
                entries,
                templates,
                selectEntryCommand: cmd,
                navigateCommand: cmd);
            Settle(window);
            Assert.True(view.IsPresentationCurrent);
        }
        finally
        {
            view.Snapshot = null;
            window.Close();
        }
    }

    [AvaloniaFact]
    public void AquavelleDateTimeField_EnforcesTouchSizing_UseSeconds_PartReplacement_And_UtcRoundTrip()
    {
        var cleared = false;
        var clearCmd = new ParityCommand(() => cleared = true);
        var parts = AquavelleDateTimeField.Create("Scheduled check", "Clear", clearCmd);
        var window = new Window { Width = 640, Height = 260, Content = parts.Field };

        try
        {
            window.Show();
            Settle(window);

            Assert.True(parts.DateInput.MinHeight >= 48);
            Assert.True(parts.DateInput.MinWidth >= 192);
            Assert.True(parts.TimeInput.MinHeight >= 48);
            Assert.True(parts.TimeInput.MinWidth >= 192);
            Assert.True(parts.TimeInput.UseSeconds);
            Assert.NotNull(parts.ClearAction);
            Assert.True(parts.ClearAction.MinHeight >= 48);

            clearCmd.Execute(null);
            Assert.True(cleared);

            var replacement = new CalendarDatePicker();
            parts.Field.DateInput = replacement;
            Settle(window);
            Assert.Null(parts.DateInput.Parent);
            Assert.Same(replacement, parts.Field.DateInput);

            var iso = AquavelleDateTimeField.FormatUtcIso(new DateTime(2026, 12, 8), new TimeSpan(14, 5, 9));
            Assert.Equal("2026-12-08T14:05:09Z", iso);
            Assert.True(AquavelleDateTimeField.TryParseUtcIso(iso, out var parsed));
            Assert.Equal(TimeSpan.Zero, parsed.Offset);
            Assert.Equal(2026, parsed.Year);
            Assert.Equal(12, parsed.Month);
            Assert.Equal(8, parsed.Day);

            Assert.False(AquavelleDateTimeField.TryParseUtcIso("2026-12-08T14:05:09+05:30", out _));
            Assert.False(AquavelleDateTimeField.TryParseUtcIso("2026-12-08T14:05:09", out _));
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public async Task AvaNativeIntake_IsStagedAndFailClosedFromAppTestOutput()
    {
        var defaultReport = AvaNativeIntakeProbe.Probe();
        Assert.Equal(AvaNativeIntakeStatus.DisabledByDefault, defaultReport.Status);
        Assert.False(defaultReport.IsEnabledByDefault);
        Assert.False(defaultReport.RuntimeOpenInvoked);

        var defaultSmoke = AvaNativeIntakeProbe.RunQualifiedMockSmoke();
        Assert.Equal(AvaNativeIntakeStatus.DisabledByDefault, defaultSmoke.GateStatus);
        Assert.False(defaultSmoke.IsEnabledByDefault);
        Assert.False(defaultSmoke.RuntimeOpenInvoked);

        var defaultCapabilities = await AvaNativeIntakeProbe.ProbeCapabilitiesAsync(
            ct: TestContext.Current.CancellationToken);
        Assert.Equal(AvaNativeIntakeStatus.DisabledByDefault, defaultCapabilities.GateStatus);
        Assert.False(defaultCapabilities.IsEnabledByDefault);
        Assert.False(defaultCapabilities.RuntimeOpenInvoked);
        Assert.False(defaultCapabilities.Succeeded);

        if (!(OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64))
            return;

        (string Rid, string TargetTriple, string MinimumOs, string InstallName, string LibraryFilename, long LibraryBytes, string LibrarySha256, bool RootAvaCoreQualified)[] expectedRids =
        [
            ("android-arm64", "aarch64-linux-android", "Android API 24 (NDK r29)", string.Empty, "libava_mobile_ffi.so", 17_668_128L, "0cd4947f71e807ea9983947e5115f0095cc9b0cce675eac738da393e2839a565", true),
            ("android-x64", "x86_64-linux-android", "Android API 24 (NDK r29)", string.Empty, "libava_mobile_ffi.so", 20_108_056L, "bdaa410034b686b78e683294d54d7562ffc276e856a8d56e63ebb41b609d5c55", true),
            ("ios-arm64", "aarch64-apple-ios", "16.0", string.Empty, "libava_mobile_ffi.a", 28_383_200L, "ba2843fc0d902e9c8b630d03d885a65aa5b2cfc171a3e136a45f37876a152179", true),
            ("iossimulator-arm64", "aarch64-apple-ios-sim", "16.0", string.Empty, "libava_mobile_ffi.a", 27_389_704L, "0d5e618af4bac7bf1249da55ecbeb9ce57b258aac5ee062763b67f6fd7f8e3bd", true),
            ("osx-arm64", "aarch64-apple-darwin", "14.0", "@rpath/libava_mobile_ffi.dylib", "libava_mobile_ffi.dylib", 24_029_104L, "007891771774a8afee3128181b3e44d0f31ad2960939b5541913065b6bc1f6ac", true),
        ];

        Assert.Equal(expectedRids.Select(r => r.Rid).ToArray(), Innvt.Framework.AI.Ava.AvaNativeLibraryApi.EnumerateStagedRids(AppContext.BaseDirectory));

        var rootManifestPath = Path.Combine(AppContext.BaseDirectory, "runtimes", "ava-native-handoff-manifest.json");
        Assert.True(File.Exists(rootManifestPath), $"Expected staged root manifest at '{rootManifestPath}'.");
        Assert.Equal(10_595L, new FileInfo(rootManifestPath).Length);
        Assert.Equal(
            "934584bf05097d29a50d9871a3724ba3eb816e1c91941936d00bab36b0fd95bc",
            Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(rootManifestPath))));

        var report = AvaNativeIntakeProbe.Probe(allowLoaderProbe: true);
        Assert.Equal(AvaNativeIntakeStatus.RuntimeOpenQualifiedReady, report.Status);
        Assert.False(report.RuntimeOpenInvoked);
        Assert.True(report.LibraryReleasedCleanly);
        Assert.Equal(1u, report.ObservedAbiVersion);
        Assert.NotNull(report.Manifest);
        Assert.Equal(24_029_104L, report.Manifest.LibraryBytes);
        Assert.Equal("007891771774a8afee3128181b3e44d0f31ad2960939b5541913065b6bc1f6ac", report.Manifest.LibrarySha256);
        Assert.True(report.Manifest.MediaArtifactsV1);
        Assert.True(report.Manifest.MemKernelV1);
        Assert.True(report.Manifest.FirecrawlV1);
        Assert.Equal(19, report.Manifest.ExportedSymbols.Count);
        Assert.Equal("A7E17894-3253-318C-8105-111B907C3EA3", report.Manifest.LcUuid);
        Assert.True(report.Manifest.Stage2Integrated);
        Assert.Contains("global", report.Manifest.LanguageTracks);
        Assert.Contains("indic", report.Manifest.LanguageTracks);
        Assert.Equal(6, report.Manifest.Stage2ModelsCount);
        Assert.Equal(56, report.Manifest.TotalCatalogModels);
        Assert.Equal("bounded-engine-lifetime", report.Manifest.QualificationStage);
        Assert.True(report.Manifest.RuntimeOpenQualified);
        Assert.True(report.Manifest.BoundedEngineLifetimeQualified);
        Assert.True(report.Manifest.LoaderSmokeVerified);
        Assert.NotNull(report.StagedBinaryPath);
        Assert.True(File.Exists(report.StagedBinaryPath));

        var expectedNoticePath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "runtimes", "NOTICE"));
        Assert.True(File.Exists(expectedNoticePath), $"Expected staged Ava NOTICE at '{expectedNoticePath}'.");
        Assert.Equal(16_553L, new FileInfo(expectedNoticePath).Length);
        Assert.Equal(
            "ecc18ea3b4b51610b1a9c102bbffcb92c22f32b3a2688b291ee9063a3861141a",
            Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(expectedNoticePath))));

        foreach (var expected in expectedRids)
        {
            Assert.True(Innvt.Framework.AI.Ava.AvaNativeManifest.TryReadForRid(rootManifestPath, expected.Rid, out var rootEntry, out var rootEntryError), rootEntryError);
            Assert.Equal(Innvt.Framework.AI.Ava.AvaNativeManifest.MultiRidSchema, rootEntry.Schema);
            Assert.Equal(expected.Rid, rootEntry.Rid);
            Assert.Equal(expected.TargetTriple, rootEntry.TargetTriple);
            Assert.Equal(expected.MinimumOs, rootEntry.MinimumOs);
            Assert.Equal(expected.InstallName, rootEntry.InstallName);
            Assert.Equal(expected.LibraryFilename, rootEntry.LibraryFilename);
            Assert.Equal(expected.LibraryBytes, rootEntry.LibraryBytes);
            Assert.Equal(expected.LibrarySha256, rootEntry.LibrarySha256);
            Assert.Equal(expected.RootAvaCoreQualified ? "bounded-engine-lifetime" : "pre-ava-core-baseline", rootEntry.QualificationStage);
            Assert.Equal(expected.RootAvaCoreQualified, rootEntry.RuntimeOpenQualified);
            Assert.Equal(expected.RootAvaCoreQualified, rootEntry.BoundedEngineLifetimeQualified);
            Assert.Equal(expected.RootAvaCoreQualified, rootEntry.LoaderSmokeVerified);
            Assert.True(rootEntry.TryVerifyStagedBinary(AppContext.BaseDirectory, out var rootBinaryPath, out var rootBinError), rootBinError);
            Assert.True(File.Exists(rootBinaryPath));

            Assert.True(Innvt.Framework.AI.Ava.AvaNativeManifest.TryReadStaged(AppContext.BaseDirectory, expected.Rid, out var stagedManifest, out _, out var stagedError), stagedError);
            Assert.Equal(Innvt.Framework.AI.Ava.AvaNativeManifest.ExpectedSchema, stagedManifest.Schema);
            Assert.Equal(expected.Rid, stagedManifest.Rid);
            Assert.Equal(expected.TargetTriple, stagedManifest.TargetTriple);
            Assert.Equal(expected.MinimumOs, stagedManifest.MinimumOs);
            Assert.Equal(expected.InstallName, stagedManifest.InstallName);
            Assert.Equal(expected.LibraryFilename, stagedManifest.LibraryFilename);
            Assert.Equal(expected.LibraryBytes, stagedManifest.LibraryBytes);
            Assert.Equal(expected.LibrarySha256, stagedManifest.LibrarySha256);
            Assert.Equal("bounded-engine-lifetime", stagedManifest.QualificationStage);
            Assert.True(stagedManifest.RuntimeOpenQualified);
            Assert.True(stagedManifest.BoundedEngineLifetimeQualified);
            Assert.True(stagedManifest.LoaderSmokeVerified);
            Assert.True(stagedManifest.TryVerifyStagedBinary(AppContext.BaseDirectory, out var stagedBinaryPath, out var stagedBinError), stagedBinError);
            Assert.Equal(rootBinaryPath, stagedBinaryPath);

            var noticePath = Innvt.Framework.AI.Ava.AvaNativeLibraryApi.TryResolveStagedNoticePath(AppContext.BaseDirectory, expected.Rid);
            Assert.Equal(expectedNoticePath, noticePath);
        }

        var tempRoot = Path.Combine(Path.GetTempPath(), "aquavelle-wave8d-live-smoke-" + Guid.NewGuid().ToString("N"));
        try
        {
            var stateDir = Path.Combine(tempRoot, "state");
            var capsStateDir = Path.Combine(tempRoot, "caps-state");
            var workspaceDir = Path.Combine(tempRoot, "workspace");
            Directory.CreateDirectory(stateDir);
            Directory.CreateDirectory(capsStateDir);
            Directory.CreateDirectory(workspaceDir);

            var smoke = AvaNativeIntakeProbe.RunQualifiedMockSmoke(
                allowLiveRuntimeOpen: true,
                statePath: stateDir,
                workspacePath: workspaceDir);
            Assert.Equal(AvaNativeIntakeStatus.RuntimeOpenQualifiedReady, smoke.GateStatus);
            Assert.False(smoke.IsEnabledByDefault);
            Assert.True(smoke.RuntimeOpenInvoked);
            Assert.True(smoke.IsPinnedForProcessLifetime);
            Assert.NotNull(smoke.SmokeReport);
            Assert.True(smoke.SmokeReport.Succeeded, $"{smoke.SmokeReport.FailureStep}: {smoke.SmokeReport.FailureReason}");
            Assert.Equal(Innvt.Framework.AI.Ava.AvaStatus.Ok, smoke.SmokeReport.OpenStatus);
            Assert.Equal(Innvt.Framework.AI.Ava.AvaStatus.Ok, smoke.SmokeReport.ShutdownStatus);
            Assert.Equal(Innvt.Framework.AI.Ava.AvaStatus.Ok, smoke.SmokeReport.CloseStatus);
            Assert.True(smoke.SmokeReport.SawTerminalRunEvent);

            var caps = await AvaNativeIntakeProbe.ProbeCapabilitiesAsync(
                allowLiveRuntimeOpen: true,
                statePath: capsStateDir,
                ct: TestContext.Current.CancellationToken);
            Assert.Equal(AvaNativeIntakeStatus.RuntimeOpenQualifiedReady, caps.GateStatus);
            Assert.False(caps.IsEnabledByDefault);
            Assert.True(caps.RuntimeOpenInvoked);
            Assert.True(caps.Succeeded, caps.Detail);
            Assert.NotNull(caps.Capabilities);
            Assert.NotNull(caps.Capabilities.ProviderDescriptors);
            var mockDesc = Assert.IsType<Innvt.Framework.AI.Ava.AvaProviderDescriptorSnapshotV1>(
                caps.Capabilities.ProviderDescriptors["mock"]);
            Assert.Equal(Innvt.Framework.AI.Ava.AvaProviderDescriptorKind.Legacy, mockDesc.Kind);
            var protocol = Assert.IsType<Innvt.Framework.AI.Ava.AvaCapabilitiesProtocolNegotiation>(
                caps.Capabilities.EvaCapabilitiesProtocol);
            Assert.True(protocol.SupportsV03);
            Assert.Equal(Innvt.Framework.AI.Ava.AvaCapabilitiesProtocolConstants.NegotiatedNativeSchemaId, protocol.NegotiatedNativeSchema);
            Assert.True(protocol.Profiles.ContainsKey("mock"));
            Assert.NotNull(caps.CloseReport);
            Assert.True(caps.CloseReport.Succeeded, caps.CloseReport.ErrorMessage);
            Assert.False(caps.CloseReport.IsOwnershipUnresolved);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void ProfileNativeArtifacts_VerifyMultiRidManifest_IosStaticArchives_And_OsxAndroidBinaries()
    {
        var profileRoot = ResolveProfileNativeArtifactsRoot();
        var rootManifestPath = Path.Combine(profileRoot, "profile-native-manifest.json");
        Assert.True(File.Exists(rootManifestPath), $"Expected profile-native-manifest.json at '{rootManifestPath}'.");
        Assert.Equal(12_449L, new FileInfo(rootManifestPath).Length);
        Assert.Equal(
            "e182297bc8e9d652f90b46821fddbcd436820665b38d355609ce98eadbeb6833",
            Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(rootManifestPath))));

        (string Rid, string TargetTriple, string MinimumOs, string LibraryFilename, string ArtifactPath, long LibraryBytes, string LibrarySha256, int ExportCount, bool ExpectArArchive)[] expectedTargets =
        [
            ("android-arm64", "aarch64-linux-android24", "24", "libinnvt_android_profile_io.so", "android-arm64/libinnvt_android_profile_io.so", 13_304L, "2abe26fa87f3d5fbd46a7ad0bc379789681c3fcab2bcb5bf2b45102bf4c41274", 12, false),
            ("android-x64", "x86_64-linux-android24", "24", "libinnvt_android_profile_io.so", "android-x64/libinnvt_android_profile_io.so", 12_768L, "ab86e18d4ce3a05875df8e4f8e8e56b3c71b9711423e14342e2b279263f71b9d", 12, false),
            ("ios-arm64", "arm64-apple-ios15.0", "15.0", "libinnvt_profile_ios.a", "ios-arm64/libinnvt_profile_ios.a", 8_224L, "212ba9b5e391d39ad82adc2a3b474ccff4271e550e20ea93859798efaa0d3f78", 12, true),
            ("iossimulator-arm64", "arm64-apple-ios15.0-simulator", "15.0", "libinnvt_profile_ios.a", "iossimulator-arm64/libinnvt_profile_ios.a", 8_224L, "4f8e4a1c2800d520aefe7676472d24d450ecd7e76833cdc471ca5ff9e7f2c38b", 12, true),
            ("osx-arm64", "arm64-apple-macos15.0", "15.0", "libinnvt_profile_darwin.dylib", "osx-arm64/libinnvt_profile_darwin.dylib", 59_120L, "8ad177d77bcb1423b12a2b9af5d5dfd16919e918f0fc7d110b77188001f6bec1", 34, false),
        ];

        using var rootDoc = JsonDocument.Parse(File.ReadAllBytes(rootManifestPath));
        var root = rootDoc.RootElement;
        Assert.Equal("innvt.profile-native-manifest.v1", root.GetProperty("schema").GetString());
        Assert.Equal(1u, root.GetProperty("abi_version").GetUInt32());
        var targets = root.GetProperty("targets");
        Assert.Equal(expectedTargets.Length, targets.EnumerateObject().Count());

        ReadOnlySpan<byte> arMagic = "!<arch>\n"u8;
        Span<byte> header = stackalloc byte[8];

        foreach (var expected in expectedTargets)
        {
            var entry = targets.GetProperty(expected.Rid);
            Assert.Equal(expected.Rid, entry.GetProperty("rid").GetString());
            Assert.Equal(expected.TargetTriple, entry.GetProperty("target_triple").GetString());
            Assert.Equal(expected.MinimumOs, entry.GetProperty("minimum_os").GetString());
            Assert.Equal(expected.LibraryFilename, entry.GetProperty("library_filename").GetString());
            Assert.Equal(expected.ArtifactPath, entry.GetProperty("artifact_path").GetString());
            Assert.Equal(expected.LibraryBytes, entry.GetProperty("library_bytes").GetInt64());
            Assert.Equal(expected.LibrarySha256, entry.GetProperty("library_sha256").GetString());
            Assert.Equal(expected.ExportCount, entry.GetProperty("exported_symbols").GetArrayLength());

            var perRidManifestPath = Path.Combine(profileRoot, expected.Rid, "profile-native-manifest.json");
            Assert.True(File.Exists(perRidManifestPath), $"Expected per-RID manifest at '{perRidManifestPath}'.");
            using var perRidDoc = JsonDocument.Parse(File.ReadAllBytes(perRidManifestPath));
            var perRidRoot = perRidDoc.RootElement;
            Assert.Equal("innvt.profile-native-manifest.v1", perRidRoot.GetProperty("schema").GetString());
            Assert.Equal(1u, perRidRoot.GetProperty("abi_version").GetUInt32());
            Assert.Equal(expected.Rid, perRidRoot.GetProperty("rid").GetString());
            Assert.Equal(expected.LibraryBytes, perRidRoot.GetProperty("library_bytes").GetInt64());
            Assert.Equal(expected.LibrarySha256, perRidRoot.GetProperty("library_sha256").GetString());

            var binaryPath = Path.Combine(profileRoot, expected.ArtifactPath);
            Assert.True(File.Exists(binaryPath), $"Expected profile native binary at '{binaryPath}'.");
            Assert.Equal(expected.LibraryBytes, new FileInfo(binaryPath).Length);
            Assert.Equal(
                expected.LibrarySha256,
                Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(binaryPath))));

            if (expected.ExpectArArchive)
            {
                Assert.Equal("static", entry.GetProperty("linkage").GetString());
                header.Clear();
                using var stream = File.OpenRead(binaryPath);
                Assert.Equal(header.Length, stream.Read(header));
                Assert.True(header.SequenceEqual(arMagic), $"Expected Unix ar static archive magic header in '{binaryPath}'.");
            }
        }
    }

    private static string ResolveProfileNativeArtifactsRoot([CallerFilePath] string? callerFilePath = null)
    {
        var envRoot = Environment.GetEnvironmentVariable("InnvtFrameworkRoot");
        if (!string.IsNullOrWhiteSpace(envRoot))
        {
            var envArtifacts = Path.GetFullPath(Path.Combine(envRoot, "artifacts", "native", "profile"));
            if (Directory.Exists(envArtifacts))
                return envArtifacts;
        }

        string[] startDirs = string.IsNullOrWhiteSpace(callerFilePath)
            ? [AppContext.BaseDirectory]
            : [AppContext.BaseDirectory, Path.GetDirectoryName(callerFilePath)!];

        foreach (var start in startDirs)
        {
            var current = new DirectoryInfo(Path.GetFullPath(start));
            while (current is not null)
            {
                var dependenciesCandidate = Path.Combine(current.FullName, "Dependencies", "InnvtFramework", "artifacts", "native", "profile");
                if (Directory.Exists(dependenciesCandidate))
                    return dependenciesCandidate;

                var siblingCandidate = Path.Combine(current.FullName, "Framework", "artifacts", "native", "profile");
                if (Directory.Exists(siblingCandidate))
                    return siblingCandidate;

                current = current.Parent;
            }
        }

        throw new DirectoryNotFoundException("Unable to locate Framework artifacts/native/profile directory.");
    }

    private static T Find<T>(Control root, string name) where T : Control =>
        root.FindControl<T>(name) ?? throw new InvalidOperationException("Missing control: " + name);

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static async Task<CloudSessionViewModel> CreateConnectedSessionAsync(string directory, FakeCommunityGateway handler)
    {
        var session = new CloudSessionViewModel(
            new FakeCloudAuthorization(),
            Path.Combine(directory, Guid.NewGuid().ToString("N") + "-gateway.json"),
            uri => new HttpClient(handler) { BaseAddress = uri })
        {
            Gateway = "https://gateway.example/",
            Issuer = "https://gateway.example",
            ClientId = "native",
            RedirectUri = "http://127.0.0.1:54123/oauth/callback"
        };
        await session.ConfigureCommand.ExecuteAsync(null);
        await session.SignInCommand.ExecuteAsync(null);
        return session;
    }

    private sealed class ParityCommand(Action? execute = null) : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => execute?.Invoke();
    }

    private sealed class ControlledPreferenceStore : IPresentationPreferenceStore
    {
        public Exception? NextLoadException { get; init; }
        public Func<Task>? NextSave { get; set; }

        public Task<PresentationPreferences> LoadAsync(CancellationToken ct = default)
        {
            if (NextLoadException is not null)
                return Task.FromException<PresentationPreferences>(NextLoadException);
            return Task.FromResult(new PresentationPreferences());
        }

        public Task SaveAsync(PresentationPreferences preferences, CancellationToken ct = default)
            => NextSave?.Invoke() ?? Task.CompletedTask;
    }

    private sealed class MutableVisualEnvironment : IVisualEnvironment
    {
        public VisualEnvironmentSnapshot Snapshot { get; private set; } = new() { IsObservationCurrent = true };
        public event EventHandler? Changed;
        public void Refresh() => Changed?.Invoke(this, EventArgs.Empty);
        public void SetActive(bool active) { Snapshot = Snapshot with { IsActive = active }; Changed?.Invoke(this, EventArgs.Empty); }
        public void SetReducedTransparency(bool solid) { Snapshot = Snapshot with { ReduceTransparency = solid }; Changed?.Invoke(this, EventArgs.Empty); }
    }

    private sealed class FakeCloudAuthorization : ICloudAuthorizationService
    {
        public Task<CloudSessionTokens?> RestoreAsync(CloudConnectionOptions options, CancellationToken ct = default) => Task.FromResult<CloudSessionTokens?>(null);
        public Task<CloudSessionTokens> SignInAsync(CloudConnectionOptions options, CancellationToken ct = default) =>
            Task.FromResult(new CloudSessionTokens("fixture-token", null, DateTimeOffset.UtcNow.AddHours(1)));
        public Task<CloudSessionTokens> RefreshAsync(CloudConnectionOptions options, CloudSessionTokens tokens, CancellationToken ct = default) => Task.FromResult(tokens);
        public Task SignOutAsync(CloudConnectionOptions options, CloudSessionTokens? tokens, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeCommunityGateway : HttpMessageHandler
    {
        private readonly AccountDto _account = new()
        {
            AccountId = Guid.NewGuid(),
            AgeBand = "adult",
            EmailVerified = true,
            FamilyPolicy = new() { IsMinor = false, CanMessage = true },
            Profiles = [new() { Id = Guid.NewGuid(), DisplayName = "Fixture user" }]
        };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/me", StringComparison.Ordinal))
                return Task.FromResult(Json(_account, PlatformJsonContext.Default.AccountDto));

            if (request.RequestUri.AbsolutePath.EndsWith("/conversations", StringComparison.Ordinal))
                return Task.FromResult(Json(new Page<ConversationDto>([], null, null), PlatformJsonContext.Default.ConversationPage));

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }

        private static HttpResponseMessage Json<T>(T value, JsonTypeInfo<T> type) => new(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(value, type), Encoding.UTF8, "application/json")
        };
    }

    private sealed class ShellParityHost : IDisposable
    {
        public MainViewModel ViewModel { get; }
        public WorkspaceShell Shell { get; }
        public Window Window { get; }

        public ShellParityHost(double fontScale)
        {
            var profile = new LocalProfileViewModel(new FakeAppInfo(), new FakeInitialization(), new FakeProfiles(),
                new FakeAccessibility(fontScale), NullLogger<LocalProfileViewModel>.Instance);
            ViewModel = new MainViewModel(profile, new AppearanceViewModel(new ControlledPreferenceStore(), new ManualVisualEnvironment()));
            Shell = new WorkspaceShell();
            Shell.PublishSource(ViewModel, moduleViewFactory: ViewLocator.CreateOwnedModule);
            Window = new Window { Content = Shell };
        }

        public Task InitializeAsync() => ViewModel.InitializeAsync();
        public void Open(double width, double height) { Window.Width = width; Window.Height = height; Window.Show(); Settle(Window); }
        public void Dispose() { Window.Close(); ViewModel.Dispose(); }

        private sealed class FakeAccessibility(double scale) : IAccessibilityService
        {
            public double FontScale { get; } = scale;
            public event EventHandler? FontScaleChanged { add { } remove { } }
        }
        private sealed class FakeAppInfo : IAppInfoService { public AppStatusDto GetStatus() => new("Aquavelle", "0.1.0", "/temporary/aquavelle.db"); }
        private sealed class FakeInitialization : IDatabaseInitializationService { public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask; }
        private sealed class FakeProfiles : ILocalProfileService
        {
            private readonly AppProfileDto _profile = new(Guid.NewGuid(), "Local user", Currency.INR, DateTime.UtcNow);
            public Task<AppProfileDto> GetAsync(CancellationToken ct = default) => Task.FromResult(_profile);
            public Task<AppProfileDto> SaveAsync(string displayName, Currency preferredCurrency, CancellationToken ct = default) =>
                Task.FromResult(_profile with { DisplayName = displayName, PreferredCurrency = preferredCurrency });
        }
    }
}
