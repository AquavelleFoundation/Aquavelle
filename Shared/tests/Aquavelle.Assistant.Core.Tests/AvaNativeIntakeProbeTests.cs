// SPDX-License-Identifier: MPL-2.0
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Innvt.Framework.Abstractions.Lifecycle;
using Innvt.Framework.AI.Abstractions;
using Innvt.Framework.AI.Ava;

namespace Aquavelle.Assistant.Core.Tests;

public sealed class AvaNativeIntakeProbeTests
{
    private sealed record ExpectedStagedRid(
        string Rid,
        string TargetTriple,
        string MinimumOs,
        string InstallName,
        string LibraryFilename,
        long LibraryBytes,
        string LibrarySha256,
        bool RootAvaCoreQualified);

    private const long PromotedOsxArm64LibraryBytes = 24_029_104L;
    private const string PromotedOsxArm64LibrarySha256 = "007891771774a8afee3128181b3e44d0f31ad2960939b5541913065b6bc1f6ac";
    private const string PromotedOsxArm64LcUuid = "A7E17894-3253-318C-8105-111B907C3EA3";
    private const long PromotedAndroidArm64LibraryBytes = 17_668_128L;
    private const string PromotedAndroidArm64LibrarySha256 = "0cd4947f71e807ea9983947e5115f0095cc9b0cce675eac738da393e2839a565";
    private const long PromotedAndroidX64LibraryBytes = 20_108_056L;
    private const string PromotedAndroidX64LibrarySha256 = "bdaa410034b686b78e683294d54d7562ffc276e856a8d56e63ebb41b609d5c55";
    private const long PromotedIosArm64LibraryBytes = 28_383_200L;
    private const string PromotedIosArm64LibrarySha256 = "ba2843fc0d902e9c8b630d03d885a65aa5b2cfc171a3e136a45f37876a152179";
    private const long PromotedIosSimulatorArm64LibraryBytes = 27_389_704L;
    private const string PromotedIosSimulatorArm64LibrarySha256 = "0d5e618af4bac7bf1249da55ecbeb9ce57b258aac5ee062763b67f6fd7f8e3bd";
    private const long PromotedRootManifestBytes = 10_595L;
    private const string PromotedRootManifestSha256 = "934584bf05097d29a50d9871a3724ba3eb816e1c91941936d00bab36b0fd95bc";
    private const long PromotedNoticeBytes = 16_553L;
    private const string PromotedNoticeSha256 = "ecc18ea3b4b51610b1a9c102bbffcb92c22f32b3a2688b291ee9063a3861141a";

    private static readonly ExpectedStagedRid[] ExpectedStagedRids =
    [
        new("android-arm64", "aarch64-linux-android", "Android API 24 (NDK r29)", string.Empty, "libava_mobile_ffi.so", PromotedAndroidArm64LibraryBytes, PromotedAndroidArm64LibrarySha256, true),
        new("android-x64", "x86_64-linux-android", "Android API 24 (NDK r29)", string.Empty, "libava_mobile_ffi.so", PromotedAndroidX64LibraryBytes, PromotedAndroidX64LibrarySha256, true),
        new("ios-arm64", "aarch64-apple-ios", "16.0", string.Empty, "libava_mobile_ffi.a", PromotedIosArm64LibraryBytes, PromotedIosArm64LibrarySha256, true),
        new("iossimulator-arm64", "aarch64-apple-ios-sim", "16.0", string.Empty, "libava_mobile_ffi.a", PromotedIosSimulatorArm64LibraryBytes, PromotedIosSimulatorArm64LibrarySha256, true),
        new("osx-arm64", "aarch64-apple-darwin", "14.0", "@rpath/libava_mobile_ffi.dylib", "libava_mobile_ffi.dylib", PromotedOsxArm64LibraryBytes, PromotedOsxArm64LibrarySha256, true),
    ];

    private static bool IsOsxArm64Host =>
        OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64;

    [Fact]
    public void DefaultProbe_And_DefaultSmoke_AreDisabledByDefault_And_NeverLoadOrOpenNativeLibrary()
    {
        Assert.False(AvaNativeIntakeProbe.DefaultEnabled);

        var report = AvaNativeIntakeProbe.Probe();
        Assert.Equal(AvaNativeIntakeStatus.DisabledByDefault, report.Status);
        Assert.False(report.IsEnabledByDefault);
        Assert.False(report.RuntimeOpenInvoked);
        Assert.False(report.LibraryReleasedCleanly);
        Assert.Null(report.ObservedAbiVersion);
        Assert.Null(report.Manifest);
        Assert.Null(report.StagedBinaryPath);

        var smoke = AvaNativeIntakeProbe.RunQualifiedMockSmoke();
        Assert.Equal(AvaNativeIntakeStatus.DisabledByDefault, smoke.GateStatus);
        Assert.False(smoke.IsEnabledByDefault);
        Assert.False(smoke.RuntimeOpenInvoked);
        Assert.False(smoke.IsPinnedForProcessLifetime);
        Assert.False(smoke.LibraryReleasedAfterOpen);
        Assert.Null(smoke.Manifest);
        Assert.Null(smoke.SmokeReport);
    }

    [Fact]
    public void Probe_And_Smoke_FailClosed_OnMissingManifest_TamperedBinary_And_UnqualifiedManifest()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "aquavelle-ava-probe-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempRoot);

            var missing = AvaNativeIntakeProbe.Probe(allowLoaderProbe: true, baseDirectory: tempRoot);
            if (!IsOsxArm64Host)
                return;

            Assert.Equal(AvaNativeIntakeStatus.ManifestUnavailable, missing.Status);
            Assert.False(missing.RuntimeOpenInvoked);
            Assert.False(missing.LibraryReleasedCleanly);

            var sourceManifest = Path.Combine(AppContext.BaseDirectory, "runtimes", "ava-native-handoff-manifest.json");
            var sourceBinary = Path.Combine(AppContext.BaseDirectory, "runtimes", "osx-arm64", "native", "libava_mobile_ffi.dylib");
            Assert.True(File.Exists(sourceManifest), $"Expected staged manifest at '{sourceManifest}'.");
            Assert.True(File.Exists(sourceBinary), $"Expected staged binary at '{sourceBinary}'.");

            var runtimesDir = Path.Combine(tempRoot, "runtimes");
            var nativeDir = Path.Combine(runtimesDir, "osx-arm64", "native");
            Directory.CreateDirectory(nativeDir);
            var tempManifest = Path.Combine(runtimesDir, "ava-native-handoff-manifest.json");
            var tempBinary = Path.Combine(nativeDir, "libava_mobile_ffi.dylib");

            File.Copy(sourceManifest, tempManifest);
            File.WriteAllBytes(tempBinary, [0x01]);

            var tampered = AvaNativeIntakeProbe.Probe(allowLoaderProbe: true, baseDirectory: tempRoot);
            Assert.Equal(AvaNativeIntakeStatus.BinaryIntegrityFailed, tampered.Status);
            Assert.False(tampered.RuntimeOpenInvoked);
            Assert.False(tampered.LibraryReleasedCleanly);

            // Restore real binary, hold runtime_open_qualified=false -> held cleanly without runtime_open.
            File.Copy(sourceBinary, tempBinary, overwrite: true);
            var manifestJson = File.ReadAllText(sourceManifest);
            File.WriteAllText(
                tempManifest,
                manifestJson.Replace("\"runtime_open_qualified\": true", "\"runtime_open_qualified\": false", StringComparison.Ordinal));

            var smokeState = Path.Combine(tempRoot, "state");
            var smokeWorkspace = Path.Combine(tempRoot, "workspace");
            Directory.CreateDirectory(smokeState);
            Directory.CreateDirectory(smokeWorkspace);

            var heldRuntimeOpen = AvaNativeIntakeProbe.RunQualifiedMockSmoke(
                allowLiveRuntimeOpen: true,
                statePath: smokeState,
                workspacePath: smokeWorkspace,
                baseDirectory: tempRoot);
            Assert.Equal(AvaNativeIntakeStatus.LoaderAndAbiVerifiedRuntimeHeld, heldRuntimeOpen.GateStatus);
            Assert.False(heldRuntimeOpen.RuntimeOpenInvoked);
            Assert.False(heldRuntimeOpen.IsPinnedForProcessLifetime);
            Assert.Null(heldRuntimeOpen.SmokeReport);

            // Restore runtime_open_qualified=true, hold bounded_engine_lifetime_qualified=false -> held cleanly without runtime_open.
            File.WriteAllText(
                tempManifest,
                manifestJson.Replace("\"bounded_engine_lifetime_qualified\": true", "\"bounded_engine_lifetime_qualified\": false", StringComparison.Ordinal));

            var heldLifetime = AvaNativeIntakeProbe.RunQualifiedMockSmoke(
                allowLiveRuntimeOpen: true,
                statePath: smokeState,
                workspacePath: smokeWorkspace,
                baseDirectory: tempRoot);
            Assert.Equal(AvaNativeIntakeStatus.LoaderAndAbiVerifiedRuntimeHeld, heldLifetime.GateStatus);
            Assert.False(heldLifetime.RuntimeOpenInvoked);
            Assert.False(heldLifetime.IsPinnedForProcessLifetime);
            Assert.Null(heldLifetime.SmokeReport);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void Probe_OnOsxArm64_VerifiesPromotedManifest_Sha256_AbiVersion1_And_UnenteredRelease_WithoutRuntimeOpen()
    {
        if (!IsOsxArm64Host)
            return;

        var report = AvaNativeIntakeProbe.Probe(allowLoaderProbe: true);
        Assert.Equal(AvaNativeIntakeStatus.RuntimeOpenQualifiedReady, report.Status);
        Assert.False(report.IsEnabledByDefault);
        Assert.False(report.RuntimeOpenInvoked);
        Assert.True(report.LibraryReleasedCleanly);
        Assert.Equal(1u, report.ObservedAbiVersion);

        Assert.NotNull(report.Manifest);
        Assert.Equal("osx-arm64", report.Manifest.Rid);
        Assert.Equal("aarch64-apple-darwin", report.Manifest.TargetTriple);
        Assert.Equal(PromotedOsxArm64LibraryBytes, report.Manifest.LibraryBytes);
        Assert.Equal(PromotedOsxArm64LibrarySha256, report.Manifest.LibrarySha256);
        Assert.Equal("bounded-engine-lifetime", report.Manifest.QualificationStage);
        Assert.True(report.Manifest.RuntimeOpenQualified);
        Assert.True(report.Manifest.BoundedEngineLifetimeQualified);
        Assert.True(report.Manifest.LoaderSmokeVerified);

        Assert.NotNull(report.StagedBinaryPath);
        Assert.True(File.Exists(report.StagedBinaryPath));

        var noticePath = AvaNativeLibraryApi.TryResolveStagedNoticePath(AppContext.BaseDirectory, "osx-arm64");
        Assert.NotNull(noticePath);
        Assert.True(File.Exists(noticePath));
        Assert.Equal(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "runtimes", "NOTICE")), noticePath);
        Assert.Equal(PromotedNoticeBytes, new FileInfo(noticePath).Length);
        Assert.Equal(PromotedNoticeSha256, Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(noticePath))));
    }

    [Fact]
    public void RunQualifiedMockSmoke_OnOsxArm64_ExecutesFullBoundedEngineLifetime_And_PinsLibrary()
    {
        if (!IsOsxArm64Host)
            return;

        var tempRoot = Path.Combine(Path.GetTempPath(), "aquavelle-ava-live-smoke-" + Guid.NewGuid().ToString("N"));
        try
        {
            var stateDir = Path.Combine(tempRoot, "state");
            var workspaceDir = Path.Combine(tempRoot, "workspace");
            Directory.CreateDirectory(stateDir);
            Directory.CreateDirectory(workspaceDir);

            var result = AvaNativeIntakeProbe.RunQualifiedMockSmoke(
                allowLiveRuntimeOpen: true,
                statePath: stateDir,
                workspacePath: workspaceDir);

            Assert.Equal(AvaNativeIntakeStatus.RuntimeOpenQualifiedReady, result.GateStatus);
            Assert.False(result.IsEnabledByDefault);
            Assert.True(result.RuntimeOpenInvoked);
            Assert.True(result.IsPinnedForProcessLifetime);
            Assert.False(result.LibraryReleasedAfterOpen);
            Assert.NotNull(result.Manifest);
            Assert.Equal(PromotedOsxArm64LibraryBytes, result.Manifest.LibraryBytes);
            Assert.Equal(PromotedOsxArm64LibrarySha256, result.Manifest.LibrarySha256);

            Assert.NotNull(result.SmokeReport);
            Assert.True(result.SmokeReport.Succeeded, $"{result.SmokeReport.FailureStep}: {result.SmokeReport.FailureReason}");
            Assert.Null(result.SmokeReport.FailureStep);
            Assert.Equal(AvaStatus.Ok, result.SmokeReport.OpenStatus);
            Assert.Equal(AvaStatus.Ok, result.SmokeReport.ShutdownStatus);
            Assert.Equal(AvaStatus.Ok, result.SmokeReport.CloseStatus);
            Assert.False(string.IsNullOrWhiteSpace(result.SmokeReport.WorkspaceId));
            Assert.False(string.IsNullOrWhiteSpace(result.SmokeReport.SessionId));
            Assert.False(string.IsNullOrWhiteSpace(result.SmokeReport.RunId));
            Assert.True(result.SmokeReport.StreamedEventCount >= 1);
            Assert.True(result.SmokeReport.SawTerminalRunEvent);
            Assert.False(result.SmokeReport.IsOwnershipUnresolved);
            Assert.Empty(result.SmokeReport.UnresolvedBufferIds);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task ProbeCapabilitiesAsync_IsDisabledByDefault_And_FailsClosedOnMissingOrUnqualifiedManifest()
    {
        var defaultResult = await AvaNativeIntakeProbe.ProbeCapabilitiesAsync();
        Assert.Equal(AvaNativeIntakeStatus.DisabledByDefault, defaultResult.GateStatus);
        Assert.False(defaultResult.IsEnabledByDefault);
        Assert.False(defaultResult.RuntimeOpenInvoked);
        Assert.False(defaultResult.Succeeded);
        Assert.Null(defaultResult.Manifest);
        Assert.Null(defaultResult.Capabilities);
        Assert.Null(defaultResult.CloseReport);

        if (!IsOsxArm64Host)
            return;

        var tempRoot = Path.Combine(Path.GetTempPath(), "aquavelle-ava-caps-fail-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempRoot);
            var missing = await AvaNativeIntakeProbe.ProbeCapabilitiesAsync(allowLiveRuntimeOpen: true, baseDirectory: tempRoot);
            Assert.Equal(AvaNativeIntakeStatus.ManifestUnavailable, missing.GateStatus);
            Assert.False(missing.RuntimeOpenInvoked);
            Assert.False(missing.Succeeded);
            Assert.Null(missing.Capabilities);

            var sourceManifest = Path.Combine(AppContext.BaseDirectory, "runtimes", "ava-native-handoff-manifest.json");
            var sourceBinary = Path.Combine(AppContext.BaseDirectory, "runtimes", "osx-arm64", "native", "libava_mobile_ffi.dylib");
            var runtimesDir = Path.Combine(tempRoot, "runtimes");
            var nativeDir = Path.Combine(runtimesDir, "osx-arm64", "native");
            Directory.CreateDirectory(nativeDir);
            var tempManifest = Path.Combine(runtimesDir, "ava-native-handoff-manifest.json");
            File.Copy(sourceBinary, Path.Combine(nativeDir, "libava_mobile_ffi.dylib"));

            var manifestJson = File.ReadAllText(sourceManifest);
            File.WriteAllText(
                tempManifest,
                manifestJson.Replace("\"bounded_engine_lifetime_qualified\": true", "\"bounded_engine_lifetime_qualified\": false", StringComparison.Ordinal));

            var held = await AvaNativeIntakeProbe.ProbeCapabilitiesAsync(allowLiveRuntimeOpen: true, baseDirectory: tempRoot);
            Assert.Equal(AvaNativeIntakeStatus.LoaderAndAbiVerifiedRuntimeHeld, held.GateStatus);
            Assert.False(held.RuntimeOpenInvoked);
            Assert.False(held.Succeeded);
            Assert.Null(held.Capabilities);
            Assert.Null(held.CloseReport);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task ProbeCapabilitiesAsync_OnOsxArm64_NegotiatesV03Schema_And_ClosesCleanly()
    {
        if (!IsOsxArm64Host)
            return;

        var tempRoot = Path.Combine(Path.GetTempPath(), "aquavelle-ava-caps-live-" + Guid.NewGuid().ToString("N"));
        try
        {
            var stateDir = Path.Combine(tempRoot, "state");
            Directory.CreateDirectory(stateDir);

            var result = await AvaNativeIntakeProbe.ProbeCapabilitiesAsync(
                allowLiveRuntimeOpen: true,
                statePath: stateDir);

            Assert.Equal(AvaNativeIntakeStatus.RuntimeOpenQualifiedReady, result.GateStatus);
            Assert.False(result.IsEnabledByDefault);
            Assert.True(result.RuntimeOpenInvoked);
            Assert.True(result.Succeeded, result.Detail);
            Assert.NotNull(result.Manifest);
            Assert.Equal(PromotedOsxArm64LibraryBytes, result.Manifest.LibraryBytes);
            Assert.Equal(PromotedOsxArm64LibrarySha256, result.Manifest.LibrarySha256);

            Assert.NotNull(result.Capabilities);
            Assert.NotNull(result.Capabilities.ProviderDescriptors);
            var mockDescriptor = Assert.IsType<AvaProviderDescriptorSnapshotV1>(result.Capabilities.ProviderDescriptors["mock"]);
            Assert.Equal(AvaProviderDescriptorKind.Legacy, mockDescriptor.Kind);

            var protocol = Assert.IsType<AvaCapabilitiesProtocolNegotiation>(result.Capabilities.EvaCapabilitiesProtocol);
            Assert.True(protocol.SupportsV03);
            Assert.Equal(AvaCapabilitiesProtocolConstants.NegotiatedNativeSchemaId, protocol.NegotiatedNativeSchema);
            var mockProfile = protocol.Profiles["mock"];
            Assert.Equal(AvaCapabilitiesBindingKind.Model, mockProfile.BindingKind);
            Assert.Equal(AvaProviderDescriptorKind.Legacy, mockProfile.DescriptorKind);

            Assert.NotNull(result.CloseReport);
            Assert.True(result.CloseReport.Succeeded, result.CloseReport.ErrorMessage);
            Assert.False(result.CloseReport.IsOwnershipUnresolved);
            Assert.Empty(result.CloseReport.UnresolvedBufferIds);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void MultiRidStaging_VerifiesTriArch_AndroidLinuxOsx_ManifestsAndBinaries_IncludingV2RootManifest()
    {
        var stagedRids = AvaNativeLibraryApi.EnumerateStagedRids(AppContext.BaseDirectory);
        Assert.Equal(ExpectedStagedRids.Select(r => r.Rid).ToArray(), stagedRids);

        var rootManifestPath = Path.Combine(AppContext.BaseDirectory, "runtimes", "ava-native-handoff-manifest.json");
        Assert.True(File.Exists(rootManifestPath), $"Expected staged root manifest at '{rootManifestPath}'.");
        Assert.Equal(PromotedRootManifestBytes, new FileInfo(rootManifestPath).Length);
        Assert.Equal(PromotedRootManifestSha256, Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(rootManifestPath))));

        var expectedNoticePath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "runtimes", "NOTICE"));
        Assert.True(File.Exists(expectedNoticePath), $"Expected staged Ava NOTICE at '{expectedNoticePath}'.");
        Assert.Equal(PromotedNoticeBytes, new FileInfo(expectedNoticePath).Length);
        Assert.Equal(PromotedNoticeSha256, Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(expectedNoticePath))));

        foreach (var expected in ExpectedStagedRids)
        {
            Assert.True(AvaNativeManifest.TryReadForRid(rootManifestPath, expected.Rid, out var rootManifest, out var rootError), rootError);
            AssertManifestMatchesExpected(rootManifest, AvaNativeManifest.MultiRidSchema, expected);
            Assert.True(rootManifest.TryVerifyStagedBinary(AppContext.BaseDirectory, out var rootBinaryPath, out var rootVerifyError), rootVerifyError);
            Assert.NotNull(rootBinaryPath);
            Assert.True(File.Exists(rootBinaryPath));

            Assert.True(AvaNativeManifest.TryReadStaged(AppContext.BaseDirectory, expected.Rid, out var ridManifest, out var ridManifestPath, out var ridError), ridError);
            Assert.NotNull(ridManifestPath);
            Assert.True(File.Exists(ridManifestPath));
            AssertManifestMatchesExpected(ridManifest, AvaNativeManifest.ExpectedSchema, expected);
            Assert.True(ridManifest.TryVerifyStagedBinary(AppContext.BaseDirectory, out var ridBinaryPath, out var ridVerifyError), ridVerifyError);
            Assert.Equal(rootBinaryPath, ridBinaryPath);

            var noticePath = AvaNativeLibraryApi.TryResolveStagedNoticePath(AppContext.BaseDirectory, expected.Rid);
            Assert.Equal(expectedNoticePath, noticePath);
        }
    }

    [Fact]
    public void StagedIosAndIosSimulatorStaticArchives_VerifyArMagic_MinimumOs16_And_EmptyInstallName()
    {
        ReadOnlySpan<byte> arMagic = "!<arch>\n"u8;
        Span<byte> header = stackalloc byte[8];
        var rootManifestPath = Path.Combine(AppContext.BaseDirectory, "runtimes", "ava-native-handoff-manifest.json");

        foreach (var expected in ExpectedStagedRids.Where(r => r.Rid is "ios-arm64" or "iossimulator-arm64"))
        {
            Assert.True(AvaNativeManifest.TryReadForRid(rootManifestPath, expected.Rid, out var rootManifest, out var rootError), rootError);
            Assert.Equal("16.0", rootManifest.MinimumOs);
            Assert.Equal(string.Empty, rootManifest.InstallName);

            Assert.True(AvaNativeManifest.TryReadStaged(AppContext.BaseDirectory, expected.Rid, out var stagedManifest, out _, out var stagedError), stagedError);
            Assert.Equal("16.0", stagedManifest.MinimumOs);
            Assert.Equal(string.Empty, stagedManifest.InstallName);

            Assert.True(stagedManifest.TryVerifyStagedBinary(AppContext.BaseDirectory, out var binaryPath, out var verifyError), verifyError);
            header.Clear();
            using var stream = File.OpenRead(binaryPath);
            Assert.Equal(header.Length, stream.Read(header));
            Assert.True(header.SequenceEqual(arMagic), $"Expected static archive ar magic header in '{binaryPath}'.");
        }
    }

    [Fact]
    public void TryValidateCapabilitiesV03Descriptors_ValidatesModelIdAndProvenance_And_FailsClosedOnInvalidPayloads()
    {
        var json = BuildValidV03CapabilitiesJson();
        Assert.True(AvaCapabilitiesProtocolParser.TryParseCapabilitiesListResult(json, out var parsed, out var parseError), parseError);
        Assert.NotNull(parsed);

        Assert.True(AvaNativeIntakeProbe.TryValidateCapabilitiesV03Descriptors(parsed, out var okError, requiredProvider: "local"), okError);
        Assert.True(AvaNativeIntakeProbe.TryValidateCapabilitiesV03Descriptors(parsed, out var mockError, requiredProvider: "mock"), mockError);
        Assert.True(AvaNativeIntakeProbe.TryValidateCapabilitiesV03Descriptors(parsed, out var appleError, requiredProvider: "apple"), appleError);

        // Explicitly selecting a null-descriptor provider fails closed.
        Assert.False(AvaNativeIntakeProbe.TryValidateCapabilitiesV03Descriptors(parsed, out var unknownErr, requiredProvider: "unknown"));
        Assert.Contains("unknown", unknownErr, StringComparison.Ordinal);

        // Legacy 0.2 payload without provider_descriptors / eva_capabilities_protocol fails closed.
        var legacy02 = new AvaCapabilitiesListResult(
            Providers: new Dictionary<string, AvaProviderCapabilities>(StringComparer.Ordinal)
            {
                ["mock"] = new(false, false, false, true),
            },
            Tools: ["file_read"],
            TaskDelegateScope: "actual_task_bound_normal_run_with_family_policy_review",
            DesktopAutomation: false,
            ProcessExecution: false,
            Autonomy: "supervised");
        Assert.False(AvaNativeIntakeProbe.TryValidateCapabilitiesV03Descriptors(legacy02, out var v02Error));
        Assert.Contains("0.3", v02Error, StringComparison.Ordinal);

        // Missing/empty model_id on HTTP profile fails closed.
        var emptyModelProfile = parsed.EvaCapabilitiesProtocol!.Profiles["local"] with { ModelId = "   " };
        var mutatedProfiles = new Dictionary<string, AvaCapabilitiesProtocolProfile>(parsed.EvaCapabilitiesProtocol.Profiles, StringComparer.Ordinal)
        {
            ["local"] = emptyModelProfile,
        };
        var invalidModelCaps = parsed with
        {
            EvaCapabilitiesProtocol = parsed.EvaCapabilitiesProtocol with { Profiles = mutatedProfiles },
        };
        Assert.False(AvaNativeIntakeProbe.TryValidateCapabilitiesV03Descriptors(invalidModelCaps, out var emptyModelErr, requiredProvider: "local"));
        Assert.Contains("model_id", emptyModelErr, StringComparison.Ordinal);

        // Empty provenance on declared_limits fails closed.
        var badLimitProfile = parsed.EvaCapabilitiesProtocol.Profiles["local"] with
        {
            DeclaredLimits = new AvaDeclaredLimits(
                ContextRequestBytes: new AvaDeclaredLimit(256, "   "),
                OutputTokens: new AvaDeclaredLimit(128, "http-owner")),
        };
        var badLimitProfiles = new Dictionary<string, AvaCapabilitiesProtocolProfile>(parsed.EvaCapabilitiesProtocol.Profiles, StringComparer.Ordinal)
        {
            ["local"] = badLimitProfile,
        };
        var invalidProvenanceCaps = parsed with
        {
            EvaCapabilitiesProtocol = parsed.EvaCapabilitiesProtocol with { Profiles = badLimitProfiles },
        };
        Assert.False(AvaNativeIntakeProbe.TryValidateCapabilitiesV03Descriptors(invalidProvenanceCaps, out var provErr, requiredProvider: "local"));
        Assert.Contains("provenance", provErr, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TryValidateProviderTurnAlignment_EnforcesModalityAndContextRequestByteLimits()
    {
        var json = BuildValidV03CapabilitiesJson();
        Assert.True(AvaCapabilitiesProtocolParser.TryParseCapabilitiesListResult(json, out var parsed, out var parseError), parseError);
        Assert.NotNull(parsed);

        Assert.True(
            AvaNativeIntakeProbe.TryValidateProviderTurnAlignment(
                parsed,
                providerName: "local",
                prompt: "ping",
                attachmentCount: 0,
                hasImageOrVisionAttachments: false,
                out var validErr),
            validErr);

        Assert.False(
            AvaNativeIntakeProbe.TryValidateProviderTurnAlignment(
                parsed,
                providerName: "local",
                prompt: "describe image",
                attachmentCount: 1,
                hasImageOrVisionAttachments: true,
                out var noVisionErr));
        Assert.Contains("vision=false", noVisionErr, StringComparison.Ordinal);

        Assert.False(
            AvaNativeIntakeProbe.TryValidateProviderTurnAlignment(
                parsed,
                providerName: "vision-local",
                prompt: "describe image",
                attachmentCount: 1,
                hasImageOrVisionAttachments: true,
                out var visionUnsupportedWireErr));
        Assert.Contains("text prompts only", visionUnsupportedWireErr, StringComparison.Ordinal);

        var oversizedPrompt = new string('a', 512);
        Assert.False(
            AvaNativeIntakeProbe.TryValidateProviderTurnAlignment(
                parsed,
                providerName: "local",
                prompt: oversizedPrompt,
                attachmentCount: 0,
                hasImageOrVisionAttachments: false,
                out var bytesErr));
        Assert.Contains("context_request_bytes", bytesErr, StringComparison.Ordinal);
    }

    private static string BuildValidV03CapabilitiesJson()
    {
        var mockSha = new string('1', 64);
        var localSha = new string('2', 64);
        var visionSha = new string('3', 64);
        var appleSha = new string('4', 64);
        var fixtureSha = new string('7', 64);

        return $$"""
        {
          "providers": {
            "mock": { "tools": false, "vision": false, "structured_output": false, "streaming": true },
            "local": { "tools": false, "vision": false, "structured_output": false, "streaming": true },
            "vision-local": { "tools": false, "vision": true, "structured_output": false, "streaming": true },
            "apple": { "tools": false, "vision": false, "structured_output": true, "streaming": true },
            "unknown": { "tools": false, "vision": false, "structured_output": false, "streaming": true }
          },
          "tools": ["file_read"],
          "task_delegate_scope": "actual_task_bound_normal_run_with_family_policy_review",
          "desktop_automation": false,
          "process_execution": false,
          "autonomy": "supervised",
          "provider_descriptors": {
            "unknown": null,
            "mock": {
              "kind": "legacy",
              "fingerprint": "{{mockSha}}",
              "snapshot": {
                "descriptor_version": 1,
                "adapter_revision": "ava-scripted-mock-v1",
                "identity": { "backend": "mock", "fixture_sha256": "{{fixtureSha}}" },
                "capabilities": { "tools": false, "vision": false, "structured_output": false, "streaming": true },
                "declared_limits": { "context_request_bytes": null, "output_tokens": null }
              }
            },
            "local": {
              "kind": "legacy",
              "fingerprint": "{{localSha}}",
              "snapshot": {
                "descriptor_version": 1,
                "adapter_revision": "ava-http-json-stream-v2",
                "identity": { "backend": "http", "kind": "ollama", "model": "llama-fixture" },
                "capabilities": { "tools": false, "vision": false, "structured_output": false, "streaming": true },
                "declared_limits": {
                  "context_request_bytes": { "value": 256, "provenance": "http-owner" },
                  "output_tokens": { "value": 256, "provenance": "http-owner" }
                }
              }
            },
            "vision-local": {
              "kind": "legacy",
              "fingerprint": "{{visionSha}}",
              "snapshot": {
                "descriptor_version": 1,
                "adapter_revision": "ava-http-json-stream-v2",
                "identity": { "backend": "http", "kind": "ollama", "model": "llava-fixture" },
                "capabilities": { "tools": false, "vision": true, "structured_output": false, "streaming": true },
                "declared_limits": {
                  "context_request_bytes": { "value": 1024, "provenance": "http-owner" },
                  "output_tokens": { "value": 256, "provenance": "http-owner" }
                }
              }
            },
            "apple": {
              "kind": "native",
              "fingerprint": "{{appleSha}}",
              "snapshot": {
                "native_descriptor_version": 1,
                "adapter_selection": "apple_foundation_models",
                "adapter_implementation_revision": "adapter-rev-7",
                "configuration": {
                  "config_version": 1,
                  "profile": "apple_on_device_system_default",
                  "declared_limits": {
                    "context_request_bytes": { "value": 16384, "provenance": "owner-byte-ceiling" },
                    "output_tokens": { "value": 512, "provenance": "owner-output-ceiling" }
                  }
                },
                "capabilities": { "tools": false, "vision": false, "structured_output": true, "streaming": true }
              }
            }
          },
          "eva_capabilities_protocol": {
            "supported_versions": [[0, 2], [0, 3]],
            "default_version": [0, 2],
            "negotiated_native_schema": "urn:eva:proposal:provider-capabilities:0.3",
            "profiles": {
              "unknown": {
                "binding_kind": null,
                "descriptor_kind": null,
                "fingerprint": null,
                "capabilities": { "tools": false, "vision": false, "structured_output": false, "streaming": true },
                "declared_limits": { "context_request_bytes": null, "output_tokens": null }
              },
              "mock": {
                "binding_kind": "model",
                "descriptor_kind": "legacy",
                "fingerprint": "{{mockSha}}",
                "fixture_sha256": "{{fixtureSha}}",
                "model_id": null,
                "capabilities": { "tools": false, "vision": false, "structured_output": false, "streaming": true },
                "declared_limits": { "context_request_bytes": null, "output_tokens": null }
              },
              "local": {
                "binding_kind": "model",
                "descriptor_kind": "legacy",
                "fingerprint": "{{localSha}}",
                "provider_kind": "ollama",
                "model_id": "llama-fixture",
                "capabilities": { "tools": false, "vision": false, "structured_output": false, "streaming": true },
                "declared_limits": {
                  "context_request_bytes": { "value": 256, "provenance": "http-owner" },
                  "output_tokens": { "value": 256, "provenance": "http-owner" }
                }
              },
              "vision-local": {
                "binding_kind": "model",
                "descriptor_kind": "legacy",
                "fingerprint": "{{visionSha}}",
                "provider_kind": "ollama",
                "model_id": "llava-fixture",
                "capabilities": { "tools": false, "vision": true, "structured_output": false, "streaming": true },
                "declared_limits": {
                  "context_request_bytes": { "value": 1024, "provenance": "http-owner" },
                  "output_tokens": { "value": 256, "provenance": "http-owner" }
                }
              },
              "apple": {
                "binding_kind": "selected_native_runtime",
                "descriptor_kind": "native",
                "fingerprint": "{{appleSha}}",
                "runtime_profile_ref": "apple_on_device_system_default",
                "adapter_id": "apple_foundation_models",
                "adapter_revision": "adapter-rev-7",
                "model_id": null,
                "model_revision": null,
                "capabilities": { "tools": false, "vision": false, "structured_output": true, "streaming": true },
                "declared_limits": {
                  "context_request_bytes": { "value": 16384, "provenance": "owner-byte-ceiling" },
                  "output_tokens": { "value": 512, "provenance": "owner-output-ceiling" }
                },
                "declared_limit_units": {
                  "context_request_bytes": "neutral_request_json_utf8",
                  "output_tokens": "tokens"
                }
              }
            }
          }
        }
        """;
    }

    [Fact]
    public async Task LiveOsxArm64StagedRuntime_ReportsMediaArtifactsV1_LcUuid_And_EnforcesAdr001ConfinementFailClosed()
    {
        if (!OperatingSystem.IsMacOS() || RuntimeInformation.ProcessArchitecture != Architecture.Arm64)
            return;

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = cts.Token;

        var rootManifestPath = Path.Combine(AppContext.BaseDirectory, "runtimes", "ava-native-handoff-manifest.json");
        Assert.True(AvaNativeManifest.TryRead(rootManifestPath, out var rootManifest, out var readError), readError);
        Assert.NotNull(rootManifest);
        Assert.Equal(PromotedOsxArm64LibraryBytes, rootManifest.LibraryBytes);
        Assert.Equal(PromotedOsxArm64LibrarySha256, rootManifest.LibrarySha256);
        Assert.Equal(PromotedOsxArm64LcUuid, rootManifest.LcUuid);
        Assert.True(rootManifest.MediaArtifactsV1);

        var tempRoot = Path.Combine(Path.GetTempPath(), $"aq-ava-media-w30-{Guid.NewGuid():N}");
        var capsStateDir = Path.Combine(tempRoot, "caps-state");
        var profileRoot = Path.Combine(tempRoot, "profile");
        Directory.CreateDirectory(capsStateDir);
        Directory.CreateDirectory(profileRoot);

        try
        {
            Assert.True(AvaNativeLibraryApi.TryLoadDefault(out var api, out var loadError), loadError);
            Assert.NotNull(api);

            var open = AvaRuntimeClient.Open(api, capsStateDir);
            Assert.Equal(AvaStatus.Ok, open.Status);
            var runtimeClient = Assert.IsType<AvaRuntimeClient>(open.Client);
            try
            {
                var caps = AvaRuntimeSmokeRunner.ExecuteUnaryProtocolCommand(
                    runtimeClient,
                    "capabilities_list",
                    "aq-w30-caps",
                    AvaProtocolV1.BuildCapabilitiesListRequest("aq-w30-caps"));
                Assert.True(caps.Succeeded, caps.ErrorReason);
                Assert.True(
                    AvaCapabilitiesProtocolParser.TryParseCapabilitiesListResult(
                        caps.ResponseEnvelope?.ResultJson,
                        out var parsed,
                        out var parseError),
                    parseError);
                Assert.NotNull(parsed);
                Assert.True(parsed.MediaArtifactsV1);
                Assert.NotNull(parsed.MediaArtifactLimits);
                Assert.Equal(AvaAbiConstants.MaxFrameBytes, parsed.MediaArtifactLimits.MaxFrameBytes);
                Assert.Equal(16, parsed.MediaArtifactLimits.MaxInputsPerDispatch);
                Assert.Equal(16, parsed.MediaArtifactLimits.MaxOutputsPerDispatch);
            }
            finally
            {
                Assert.Equal(AvaStatus.Ok, runtimeClient.Shutdown());
                Assert.Equal(AvaStatus.Ok, runtimeClient.Close());
            }

            var binding = new CanonicalLocalInstanceRoleBinding(
                LocalInstanceRole.Test,
                LocalInstanceHostKind.Desktop,
                "aquavelle-wave30-probe",
                profileRoot,
                ".instance.lock");

            await using var reg = await UnifiedAiHostFactory.OpenStagedAsync(
                binding,
                new UnifiedAiServiceOptions
                {
                    AllowStagedNativeRuntimeOpen = true,
                    StagedBaseDirectory = AppContext.BaseDirectory,
                    ReportedHardwareTier = AiHardwareTier.WorkstationHighMemory,
                    ReportedAvailableMemoryMegabytes = 16384,
                },
                ct: ct);

            var services = new Dictionary<Type, object>();
            UnifiedAiHostFactory.RegisterServices(reg, (t, inst) => services[t] = inst);
            var store = Assert.IsAssignableFrom<IAiMediaArtifactScratchStore>(services[typeof(IAiMediaArtifactScratchStore)]);
            var multi = Assert.IsAssignableFrom<IUnifiedAiMultimodalClient>(services[typeof(IUnifiedAiMultimodalClient)]);

            var png = CreateMinimalPng(8, 8);
            const string nonce = "op0194b1a0aqw3001";
            using var pngStream = new MemoryStream(png);
            await using var lease = await store.StageInputsAsync(
                binding,
                nonce,
                [("crop_live", AiMediaArtifactRole.DocumentImage, "image/png", pngStream)],
                ct: ct);

            var validDispatch = await multi.DispatchSpecialistAsync(
                new AiMultimodalSpecialistRequest(
                    "cat_12_doc_ocr_region",
                    "Extract equation",
                    AiRoutingPolicy.OfflineOnlyDefault,
                    lease.StagedInputs,
                    OperationNonce: nonce),
                ct);
            Assert.NotEqual(AiMediaArtifactRefusalCode.CapabilityUnsupported, validDispatch.RefusalCode);
            Assert.NotEqual(AiMediaArtifactRefusalCode.PathEscape, validDispatch.RefusalCode);
            Assert.NotEqual(AiMediaArtifactRefusalCode.DigestMismatch, validDispatch.RefusalCode);
            Assert.NotEqual(AiMediaArtifactRefusalCode.MagicMismatch, validDispatch.RefusalCode);

            var tamperedDescriptor = lease.StagedInputs[0] with { Sha256Hex = new string('f', 64) };
            var digestDenied = await multi.DispatchSpecialistAsync(
                new AiMultimodalSpecialistRequest(
                    "cat_12_doc_ocr_region",
                    "Extract equation",
                    AiRoutingPolicy.OfflineOnlyDefault,
                    [tamperedDescriptor],
                    OperationNonce: nonce),
                ct);
            Assert.False(digestDenied.Succeeded);
            Assert.Equal(AiMediaArtifactRefusalCode.DigestMismatch, digestDenied.RefusalCode);

            var policyEscape = Assert.Throws<AiMediaArtifactValidationException>(() =>
                AiMediaArtifactMediaPolicy.ValidateAndSplitRelativePath(
                    AiMediaArtifactDirection.Input,
                    $"in/{nonce}/../secret.png"));
            Assert.Equal(AiMediaArtifactRefusalCode.PathEscape, policyEscape.RefusalCode);

            var storeEscape = Assert.Throws<AiMediaArtifactValidationException>(() =>
                store.ResolveAndValidateScopedPath(binding, AiMediaArtifactDirection.Input, $"in/{nonce}/../escape.png"));
            Assert.Equal(AiMediaArtifactRefusalCode.PathEscape, storeEscape.RefusalCode);

            Assert.True(await multi.UnloadLocalBrainAsync(ct));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task LiveOsxArm64MemKernel_VerifiesNativeCAbiTrustRingsAndUnifiedAiHostFactoryRegistration()
    {
        if (!IsOsxArm64Host)
            return;

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = cts.Token;

        Assert.True(AvaNativeLibraryApi.TryLoadDefault(out var api, out var loadError), loadError);
        Assert.NotNull(api);
        Assert.True(api.TryCreateMemKernelNativeApi(out var memApi));
        Assert.NotNull(memApi);

        await using var memStore = AvaMemKernelStore.OpenNative(
            memApi,
            new MemKernelStoreConfig(Namespace: "aquavelle-wave37-test"));
        Assert.True(memStore.IsNativeBackendActive);

        var userUpsert = await memStore.UpsertFactAsync(
            new MemKernelFact(
                Key: "aquavelle.tank.ph",
                Value: "6.8",
                TrustRing: MemKernelTrustRing.User,
                Zone: MemKernelZone.VerifiedFacts,
                SourceId: "aq-test-user"),
            ct);
        Assert.True(userUpsert.Accepted, userUpsert.RefusalReason);
        Assert.Equal(MemKernelTrustRing.User, userUpsert.EffectiveTrustRing);

        var downgradeAttempt = await memStore.UpsertFactAsync(
            new MemKernelFact(
                Key: "aquavelle.tank.ph",
                Value: "9.9",
                TrustRing: MemKernelTrustRing.Assistant,
                Zone: MemKernelZone.VerifiedFacts,
                SourceId: "aq-test-assistant"),
            ct);
        Assert.False(downgradeAttempt.Accepted);
        Assert.Equal(MemKernelTrustRing.User, downgradeAttempt.EffectiveTrustRing);

        var queryResult = await memStore.QueryAsync(new MemKernelQuery("aquavelle.tank.ph", MaxResults: 4), ct);
        var hit = Assert.Single(queryResult.Hits, h => h.Fact.Key == "aquavelle.tank.ph");
        Assert.Equal("6.8", hit.Fact.Value);
        Assert.Equal(MemKernelTrustRing.User, hit.Fact.TrustRing);

        var brief = await memStore.BuildSubagentBriefAsync("Review tank water chemistry", tokenBudget: 512, ct);
        Assert.NotNull(brief);
        Assert.Contains(brief.UserRules, r => r.Key == "aquavelle.tank.ph");
        Assert.Contains("6.8", brief.RenderedBrief, StringComparison.Ordinal);

        var snapshot = await memStore.SnapshotAsync(ct);
        Assert.Equal("aquavelle-wave37-test", snapshot.Namespace);
        Assert.Contains(snapshot.Facts, f => f.Key == "aquavelle.tank.ph" && f.Value == "6.8");

        await using var reg = UnifiedAiHostFactory.Create(sessionHost: null, memKernelStore: memStore);
        var registeredServices = new Dictionary<Type, object>();
        UnifiedAiHostFactory.RegisterServices(reg, (t, inst) => registeredServices[t] = inst);
        Assert.True(registeredServices.TryGetValue(typeof(IMemKernelStore), out var registeredStore));
        Assert.Same(memStore, registeredStore);
    }

    private static byte[] CreateMinimalPng(int width, int height)
    {
        var ihdr = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(0, 4), (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4, 4), (uint)height);
        ihdr[8] = 8;
        ihdr[9] = 6;
        ihdr[10] = 0;
        ihdr[11] = 0;
        ihdr[12] = 0;

        using var ms = new MemoryStream();
        ms.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        WritePngChunk(ms, "IHDR"u8, ihdr);
        WritePngChunk(ms, "IDAT"u8, [0x78, 0x9C, 0x63, 0x60, 0x00, 0x00, 0x00, 0x02, 0x00, 0x01]);
        WritePngChunk(ms, "IEND"u8, []);
        return ms.ToArray();
    }

    private static void WritePngChunk(Stream dest, ReadOnlySpan<byte> chunkType, ReadOnlySpan<byte> payload)
    {
        Span<byte> len = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(len, (uint)payload.Length);
        dest.Write(len);
        dest.Write(chunkType);
        dest.Write(payload);
        dest.Write([0, 0, 0, 0]);
    }

    private static void AssertManifestMatchesExpected(AvaNativeManifest manifest, string expectedSchema, ExpectedStagedRid expected)
    {
        Assert.Equal(expectedSchema, manifest.Schema);
        Assert.Equal(expected.Rid, manifest.Rid);
        Assert.Equal(expected.TargetTriple, manifest.TargetTriple);
        Assert.Equal(expected.MinimumOs, manifest.MinimumOs);
        Assert.Equal(expected.InstallName, manifest.InstallName);
        Assert.Equal(expected.LibraryFilename, manifest.LibraryFilename);
        Assert.Equal(expected.LibraryBytes, manifest.LibraryBytes);
        Assert.Equal(expected.LibrarySha256, manifest.LibrarySha256);
        var expectQualified = !string.Equals(expectedSchema, AvaNativeManifest.MultiRidSchema, StringComparison.Ordinal) ||
                              expected.RootAvaCoreQualified;
        if (expectQualified)
            Assert.True(manifest.MediaArtifactsV1);
        if (string.Equals(expected.Rid, "osx-arm64", StringComparison.Ordinal) &&
            string.Equals(expectedSchema, AvaNativeManifest.MultiRidSchema, StringComparison.Ordinal))
            Assert.Equal(PromotedOsxArm64LcUuid, manifest.LcUuid);
        Assert.Equal(expectQualified ? "bounded-engine-lifetime" : "pre-ava-core-baseline", manifest.QualificationStage);
        Assert.Equal(expectQualified, manifest.RuntimeOpenQualified);
        Assert.Equal(expectQualified, manifest.BoundedEngineLifetimeQualified);
        Assert.Equal(expectQualified, manifest.LoaderSmokeVerified);
        if (expectQualified)
        {
            Assert.True(manifest.MemKernelV1);
            Assert.True(manifest.FirecrawlV1);
            Assert.Equal(19, manifest.ExportedSymbols.Count);
            Assert.True(manifest.Stage2Integrated);
            Assert.Contains("global", manifest.LanguageTracks);
            Assert.Contains("indic", manifest.LanguageTracks);
            Assert.Equal(6, manifest.Stage2ModelsCount);
            Assert.Equal(56, manifest.TotalCatalogModels);
        }
    }
}
