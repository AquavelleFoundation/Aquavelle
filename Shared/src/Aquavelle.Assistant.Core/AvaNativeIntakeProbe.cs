// SPDX-License-Identifier: MPL-2.0
using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;
using Innvt.Framework.AI.Ava;

namespace Aquavelle.Assistant.Core;

public enum AvaNativeIntakeStatus
{
    DisabledByDefault,
    LoaderAndAbiVerifiedRuntimeHeld,
    RuntimeOpenQualifiedReady,
    UnsupportedPlatform,
    ManifestUnavailable,
    BinaryIntegrityFailed,
    NativeLoadFailed,
    AbiVersionMismatch,
    UnloadFailed,
}

public sealed record AvaNativeIntakeReport(
    AvaNativeIntakeStatus Status,
    bool IsEnabledByDefault,
    bool RuntimeOpenInvoked,
    bool LibraryReleasedCleanly,
    uint? ObservedAbiVersion,
    AvaNativeManifest? Manifest,
    string? StagedBinaryPath,
    string? Detail);

public sealed record AvaNativeSmokeProbeResult(
    AvaNativeIntakeStatus GateStatus,
    bool IsEnabledByDefault,
    bool RuntimeOpenInvoked,
    bool IsPinnedForProcessLifetime,
    bool LibraryReleasedAfterOpen,
    AvaNativeManifest? Manifest,
    AvaRuntimeSmokeReport? SmokeReport,
    string? Detail);

public sealed record AvaCapabilitiesIntakeResult(
    AvaNativeIntakeStatus GateStatus,
    bool IsEnabledByDefault,
    bool RuntimeOpenInvoked,
    bool Succeeded,
    AvaNativeManifest? Manifest,
    AvaCapabilitiesListResult? Capabilities,
    AvaManagedSessionCloseReport? CloseReport,
    string? Detail);

/// <summary>
/// Fail-closed, disabled-by-default loader, ABI 1, and bounded-engine-lifetime intake probe for Ava's
/// staged native artifact. Verifies manifest metadata, exact byte size/SHA-256, exported <c>abi_version() == 1</c>,
/// clean unentered unload during <see cref="Probe"/>, and opt-in qualified <see cref="RunQualifiedMockSmoke"/>.
/// </summary>
public static class AvaNativeIntakeProbe
{
    public const bool DefaultEnabled = false;

    public static AvaNativeIntakeReport Probe(bool allowLoaderProbe = false, string? baseDirectory = null)
    {
        if (!allowLoaderProbe)
        {
            return new(
                Status: AvaNativeIntakeStatus.DisabledByDefault,
                IsEnabledByDefault: DefaultEnabled,
                RuntimeOpenInvoked: false,
                LibraryReleasedCleanly: false,
                ObservedAbiVersion: null,
                Manifest: null,
                StagedBinaryPath: null,
                Detail: "Ava native intake is disabled by default until explicitly enabled.");
        }

        var root = string.IsNullOrWhiteSpace(baseDirectory) ? AppContext.BaseDirectory : baseDirectory;
        var hostRid = AvaNativeLibraryApi.GetCurrentHostRid();
        var fileName = AvaNativeLibraryApi.GetCurrentPlatformLibraryFileName();
        if (hostRid is null || fileName is null)
        {
            return new(
                Status: AvaNativeIntakeStatus.UnsupportedPlatform,
                IsEnabledByDefault: DefaultEnabled,
                RuntimeOpenInvoked: false,
                LibraryReleasedCleanly: false,
                ObservedAbiVersion: null,
                Manifest: null,
                StagedBinaryPath: null,
                Detail: "Unsupported OS or architecture for Ava native intake.");
        }

        if (!AvaNativeManifest.TryReadStaged(root, hostRid, out var manifest, out _, out var manifestError))
        {
            return new(
                Status: AvaNativeIntakeStatus.ManifestUnavailable,
                IsEnabledByDefault: DefaultEnabled,
                RuntimeOpenInvoked: false,
                LibraryReleasedCleanly: false,
                ObservedAbiVersion: null,
                Manifest: null,
                StagedBinaryPath: null,
                Detail: manifestError);
        }

        if (!string.Equals(manifest.Rid, hostRid, StringComparison.Ordinal) ||
            !string.Equals(manifest.LibraryFilename, fileName, StringComparison.Ordinal))
        {
            return new(
                Status: AvaNativeIntakeStatus.UnsupportedPlatform,
                IsEnabledByDefault: DefaultEnabled,
                RuntimeOpenInvoked: false,
                LibraryReleasedCleanly: false,
                ObservedAbiVersion: null,
                Manifest: manifest,
                StagedBinaryPath: null,
                Detail: $"Manifest RID/binary '{manifest.Rid}/{manifest.LibraryFilename}' does not match host '{hostRid}/{fileName}'.");
        }

        var binaryPath = Path.Combine(root, "runtimes", manifest.Rid, "native", manifest.LibraryFilename);
        if (!manifest.TryVerifyBinary(binaryPath, out var verifyError))
        {
            return new(
                Status: AvaNativeIntakeStatus.BinaryIntegrityFailed,
                IsEnabledByDefault: DefaultEnabled,
                RuntimeOpenInvoked: false,
                LibraryReleasedCleanly: false,
                ObservedAbiVersion: null,
                Manifest: manifest,
                StagedBinaryPath: binaryPath,
                Detail: verifyError);
        }

        var stagedPath = AvaNativeLibraryApi.TryResolveStagedPath(root);
        if (stagedPath is null || !string.Equals(Path.GetFullPath(stagedPath), Path.GetFullPath(binaryPath), StringComparison.Ordinal))
        {
            return new(
                Status: AvaNativeIntakeStatus.BinaryIntegrityFailed,
                IsEnabledByDefault: DefaultEnabled,
                RuntimeOpenInvoked: false,
                LibraryReleasedCleanly: false,
                ObservedAbiVersion: null,
                Manifest: manifest,
                StagedBinaryPath: binaryPath,
                Detail: $"Staged binary resolution mismatch for '{binaryPath}'.");
        }

        if (!AvaNativeLibraryApi.TryLoad(binaryPath, out var api, out var loadError))
        {
            return new(
                Status: AvaNativeIntakeStatus.NativeLoadFailed,
                IsEnabledByDefault: DefaultEnabled,
                RuntimeOpenInvoked: false,
                LibraryReleasedCleanly: false,
                ObservedAbiVersion: null,
                Manifest: manifest,
                StagedBinaryPath: binaryPath,
                Detail: loadError);
        }

        try
        {
            var abi = api.AbiVersion();
            if (abi != AvaAbiConstants.ExpectedAbiVersion)
            {
                var releasedOnMismatch = !api.IsPinnedForProcessLifetime && api.TryReleaseUnenteredLibrary();
                return new(
                    Status: AvaNativeIntakeStatus.AbiVersionMismatch,
                    IsEnabledByDefault: DefaultEnabled,
                    RuntimeOpenInvoked: false,
                    LibraryReleasedCleanly: releasedOnMismatch,
                    ObservedAbiVersion: abi,
                    Manifest: manifest,
                    StagedBinaryPath: binaryPath,
                    Detail: $"Expected ABI {AvaAbiConstants.ExpectedAbiVersion}, observed {abi}.");
            }

            if (api.IsPinnedForProcessLifetime || !api.TryReleaseUnenteredLibrary() || api.IsPinnedForProcessLifetime)
            {
                return new(
                    Status: AvaNativeIntakeStatus.UnloadFailed,
                    IsEnabledByDefault: DefaultEnabled,
                    RuntimeOpenInvoked: false,
                    LibraryReleasedCleanly: false,
                    ObservedAbiVersion: abi,
                    Manifest: manifest,
                    StagedBinaryPath: binaryPath,
                    Detail: "Ava native library could not be cleanly released prior to runtime_open.");
            }

            var status = manifest.RuntimeOpenQualified
                ? AvaNativeIntakeStatus.RuntimeOpenQualifiedReady
                : AvaNativeIntakeStatus.LoaderAndAbiVerifiedRuntimeHeld;

            return new(
                Status: status,
                IsEnabledByDefault: DefaultEnabled,
                RuntimeOpenInvoked: false,
                LibraryReleasedCleanly: true,
                ObservedAbiVersion: abi,
                Manifest: manifest,
                StagedBinaryPath: binaryPath,
                Detail: manifest.RuntimeOpenQualified
                    ? "Ava runtime_open is qualified by manifest."
                    : "Loader and ABI 1 verified; runtime_open held because manifest.runtime_open_qualified is false.");
        }
        catch (Exception ex)
        {
            var released = false;
            try { released = !api.IsPinnedForProcessLifetime && api.TryReleaseUnenteredLibrary(); }
            catch { }

            return new(
                Status: AvaNativeIntakeStatus.NativeLoadFailed,
                IsEnabledByDefault: DefaultEnabled,
                RuntimeOpenInvoked: false,
                LibraryReleasedCleanly: released,
                ObservedAbiVersion: null,
                Manifest: manifest,
                StagedBinaryPath: binaryPath,
                Detail: ex.Message);
        }
    }

    public static AvaNativeSmokeProbeResult RunQualifiedMockSmoke(
        bool allowLiveRuntimeOpen = false,
        string? statePath = null,
        string? workspacePath = null,
        string? baseDirectory = null,
        string workspaceLabel = "Aquavelle Smoke Workspace",
        string sessionTitle = "Aquavelle Smoke Session",
        string prompt = "ping")
    {
        if (!allowLiveRuntimeOpen)
        {
            return new(
                GateStatus: AvaNativeIntakeStatus.DisabledByDefault,
                IsEnabledByDefault: DefaultEnabled,
                RuntimeOpenInvoked: false,
                IsPinnedForProcessLifetime: false,
                LibraryReleasedAfterOpen: false,
                Manifest: null,
                SmokeReport: null,
                Detail: "Ava native runtime_open smoke is disabled by default until explicitly enabled.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(statePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(workspacePath);

        var probe = Probe(allowLoaderProbe: true, baseDirectory: baseDirectory);
        if (probe.Status != AvaNativeIntakeStatus.RuntimeOpenQualifiedReady ||
            probe.Manifest is null ||
            probe.StagedBinaryPath is null)
        {
            return new(
                GateStatus: probe.Status,
                IsEnabledByDefault: DefaultEnabled,
                RuntimeOpenInvoked: false,
                IsPinnedForProcessLifetime: false,
                LibraryReleasedAfterOpen: false,
                Manifest: probe.Manifest,
                SmokeReport: null,
                Detail: probe.Detail);
        }

        if (!probe.Manifest.BoundedEngineLifetimeQualified)
        {
            return new(
                GateStatus: AvaNativeIntakeStatus.LoaderAndAbiVerifiedRuntimeHeld,
                IsEnabledByDefault: DefaultEnabled,
                RuntimeOpenInvoked: false,
                IsPinnedForProcessLifetime: false,
                LibraryReleasedAfterOpen: false,
                Manifest: probe.Manifest,
                SmokeReport: null,
                Detail: "Ava live smoke held because manifest.bounded_engine_lifetime_qualified is false.");
        }

        if (!AvaNativeLibraryApi.TryLoad(probe.StagedBinaryPath, out var api, out var loadError))
        {
            return new(
                GateStatus: AvaNativeIntakeStatus.NativeLoadFailed,
                IsEnabledByDefault: DefaultEnabled,
                RuntimeOpenInvoked: false,
                IsPinnedForProcessLifetime: false,
                LibraryReleasedAfterOpen: false,
                Manifest: probe.Manifest,
                SmokeReport: null,
                Detail: loadError);
        }

        var smoke = AvaRuntimeSmokeRunner.RunMockSmoke(
            api,
            new AvaRuntimeSmokeOptions(
                StatePath: statePath,
                WorkspacePath: workspacePath,
                WorkspaceLabel: workspaceLabel,
                SessionTitle: sessionTitle,
                Prompt: prompt,
                Provider: "mock",
                PollTimeoutMs: 250,
                MaxPollsPerCommand: 128));

        var pinned = api.IsPinnedForProcessLifetime;
        var releasedAfterOpen = api.TryReleaseUnenteredLibrary();

        return new(
            GateStatus: AvaNativeIntakeStatus.RuntimeOpenQualifiedReady,
            IsEnabledByDefault: DefaultEnabled,
            RuntimeOpenInvoked: pinned || smoke.OpenStatus == AvaStatus.Ok,
            IsPinnedForProcessLifetime: pinned,
            LibraryReleasedAfterOpen: releasedAfterOpen,
            Manifest: probe.Manifest,
            SmokeReport: smoke,
            Detail: smoke.Succeeded
                ? "Ava live ABI 1 bounded-engine-lifetime mock smoke succeeded."
                : $"{smoke.FailureStep}: {smoke.FailureReason}");
    }

    public static async Task<AvaCapabilitiesIntakeResult> ProbeCapabilitiesAsync(
        bool allowLiveRuntimeOpen = false,
        string? statePath = null,
        string? baseDirectory = null,
        CancellationToken ct = default)
    {
        if (!allowLiveRuntimeOpen)
        {
            return new(
                GateStatus: AvaNativeIntakeStatus.DisabledByDefault,
                IsEnabledByDefault: DefaultEnabled,
                RuntimeOpenInvoked: false,
                Succeeded: false,
                Manifest: null,
                Capabilities: null,
                CloseReport: null,
                Detail: "Ava native capabilities probe is disabled by default until explicitly enabled.");
        }

        ct.ThrowIfCancellationRequested();

        var probe = Probe(allowLoaderProbe: true, baseDirectory: baseDirectory);
        if (probe.Status != AvaNativeIntakeStatus.RuntimeOpenQualifiedReady ||
            probe.Manifest is null ||
            probe.StagedBinaryPath is null)
        {
            return new(
                GateStatus: probe.Status,
                IsEnabledByDefault: DefaultEnabled,
                RuntimeOpenInvoked: false,
                Succeeded: false,
                Manifest: probe.Manifest,
                Capabilities: null,
                CloseReport: null,
                Detail: probe.Detail);
        }

        if (!probe.Manifest.BoundedEngineLifetimeQualified)
        {
            return new(
                GateStatus: AvaNativeIntakeStatus.LoaderAndAbiVerifiedRuntimeHeld,
                IsEnabledByDefault: DefaultEnabled,
                RuntimeOpenInvoked: false,
                Succeeded: false,
                Manifest: probe.Manifest,
                Capabilities: null,
                CloseReport: null,
                Detail: "Ava capabilities probe held because manifest.bounded_engine_lifetime_qualified is false.");
        }

        string? tempStateDir = null;
        var effectiveStatePath = statePath;
        if (effectiveStatePath is null)
        {
            tempStateDir = Path.Combine(Path.GetTempPath(), "aquavelle-ava-caps-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempStateDir);
            effectiveStatePath = tempStateDir;
        }

        try
        {
            var open = await AvaManagedSessionHost.TryOpenQualifiedStagedAsync(
                new AvaManagedSessionOptions(effectiveStatePath)
                {
                    AllowRuntimeOpen = true,
                    RunHelloOnOpen = true,
                    PollTimeoutMs = 50,
                    ShutdownDrainTimeout = TimeSpan.FromSeconds(5),
                    StagedBaseDirectory = baseDirectory,
                },
                ct).ConfigureAwait(false);

            if (!open.Succeeded || open.Host is null)
            {
                return new(
                    GateStatus: probe.Status,
                    IsEnabledByDefault: DefaultEnabled,
                    RuntimeOpenInvoked: open.HelloResult is not null || open.IsOwnershipUnresolved,
                    Succeeded: false,
                    Manifest: open.Manifest ?? probe.Manifest,
                    Capabilities: null,
                    CloseReport: null,
                    Detail: open.ErrorMessage ?? $"TryOpenQualifiedStagedAsync returned {open.Status}.");
            }

            var host = open.Host;
            AvaCapabilitiesListResult? parsed = null;
            AvaManagedSessionCloseReport? closeReport = null;
            var succeeded = false;
            string? detail;

            try
            {
                var capsUnary = await host.ListCapabilitiesAsync(ct: ct).ConfigureAwait(false);
                if (!AvaCapabilitiesProtocolParser.TryParseCapabilitiesListResult(capsUnary, out parsed, out var parseError))
                {
                    detail = parseError ?? capsUnary.ErrorMessage ?? "capabilities_list failed.";
                }
                else if (!AvaNativeIntakeProbe.TryValidateCapabilitiesV03Descriptors(parsed, out var descriptorError))
                {
                    detail = descriptorError ?? "Ava 0.3 provider_descriptors validation failed.";
                }
                else
                {
                    succeeded = true;
                    detail = $"Ava 0.3 capabilities and provider_descriptors verified ({parsed.EvaCapabilitiesProtocol!.NegotiatedNativeSchema}).";
                }
            }
            finally
            {
                closeReport = await host.ShutdownAndCloseAsync(CancellationToken.None).ConfigureAwait(false);
            }

            if (!closeReport.Succeeded || closeReport.IsOwnershipUnresolved)
            {
                succeeded = false;
                detail = string.IsNullOrWhiteSpace(detail) || detail.StartsWith("Ava 0.", StringComparison.Ordinal)
                    ? (closeReport.ErrorMessage ?? "Ava managed host teardown reported unresolved ownership.")
                    : $"{detail} (close: {closeReport.ErrorMessage ?? closeReport.State.ToString()})";
            }

            return new(
                GateStatus: probe.Status,
                IsEnabledByDefault: DefaultEnabled,
                RuntimeOpenInvoked: true,
                Succeeded: succeeded,
                Manifest: open.Manifest ?? probe.Manifest,
                Capabilities: parsed,
                CloseReport: closeReport,
                Detail: detail);
        }
        finally
        {
            if (tempStateDir is not null && Directory.Exists(tempStateDir))
            {
                try { Directory.Delete(tempStateDir, recursive: true); }
                catch { }
            }
        }
    }

    public static bool TryValidateCapabilitiesV03Descriptors(
        [NotNullWhen(true)] AvaCapabilitiesListResult? capabilities,
        out string? errorMessage,
        string? requiredProvider = null)
    {
        if (capabilities is null)
        {
            errorMessage = "Ava capabilities_list result must not be null.";
            return false;
        }

        if (capabilities.EvaCapabilitiesProtocol is not { SupportsV03: true } protocol)
        {
            errorMessage = "Ava capabilities_list must negotiate 0.3 schema (eva_capabilities_protocol supporting 0.3).";
            return false;
        }

        if (!string.Equals(
                protocol.NegotiatedNativeSchema,
                AvaCapabilitiesProtocolConstants.NegotiatedNativeSchemaId,
                StringComparison.Ordinal))
        {
            errorMessage = $"Ava 0.3 negotiated_native_schema mismatch: expected '{AvaCapabilitiesProtocolConstants.NegotiatedNativeSchemaId}', observed '{protocol.NegotiatedNativeSchema}'.";
            return false;
        }

        var descriptors = capabilities.ProviderDescriptors;
        if (descriptors is null)
        {
            errorMessage = "Ava 0.3 capabilities_list is missing 'provider_descriptors'.";
            return false;
        }

        if (descriptors.Count != capabilities.Providers.Count ||
            protocol.Profiles.Count != capabilities.Providers.Count)
        {
            errorMessage = "Ava 0.3 provider_descriptors/profiles keys do not match advertised providers.";
            return false;
        }

        foreach (var (providerName, advertisedCapabilities) in capabilities.Providers)
        {
            if (!TryValidateLabel(providerName, "provider name", maxUtf8Bytes: 0, out errorMessage))
                return false;

            if (!descriptors.TryGetValue(providerName, out var descriptor))
            {
                errorMessage = $"provider_descriptors is missing entry for advertised provider '{providerName}'.";
                return false;
            }

            if (!protocol.Profiles.TryGetValue(providerName, out var profile))
            {
                errorMessage = $"eva_capabilities_protocol.profiles is missing entry for advertised provider '{providerName}'.";
                return false;
            }

            if (!string.Equals(profile.Name, providerName, StringComparison.Ordinal) ||
                profile.Capabilities != advertisedCapabilities)
            {
                errorMessage = $"eva_capabilities_protocol.profiles['{providerName}'] contradicts providers['{providerName}'].";
                return false;
            }

            if (descriptor is null)
            {
                if (profile.BindingKind != AvaCapabilitiesBindingKind.Unknown ||
                    profile.DescriptorKind != AvaProviderDescriptorKind.Unknown ||
                    profile.Fingerprint is not null ||
                    profile.ModelId is not null ||
                    profile.ProviderKind is not null ||
                    profile.FixtureSha256 is not null ||
                    profile.RuntimeProfileRef is not null ||
                    profile.AdapterId is not null ||
                    profile.DeclaredLimits.ContextRequestBytes is not null ||
                    profile.DeclaredLimits.OutputTokens is not null)
                {
                    errorMessage = $"Provider '{providerName}' with null descriptor must not fabricate binding, model, or limit fields.";
                    return false;
                }

                continue;
            }

            if (!TryValidateLabel(descriptor.Fingerprint, $"provider_descriptors['{providerName}'].fingerprint", maxUtf8Bytes: 0, out errorMessage))
                return false;

            if (descriptor.Kind != profile.DescriptorKind ||
                !string.Equals(descriptor.Fingerprint, profile.Fingerprint, StringComparison.Ordinal))
            {
                errorMessage = $"eva_capabilities_protocol.profiles['{providerName}'] kind/fingerprint contradicts provider_descriptors['{providerName}'].";
                return false;
            }

            if (!TryValidateDescriptorSnapshot(providerName, descriptor, advertisedCapabilities, profile, out errorMessage))
                return false;

            if (!TryValidateDeclaredLimitsAndUnits(providerName, descriptor.Kind, profile, out errorMessage))
                return false;
        }

        if (!string.IsNullOrWhiteSpace(requiredProvider) &&
            !string.Equals(requiredProvider, "none-bundled", StringComparison.Ordinal))
        {
            if (!capabilities.Providers.ContainsKey(requiredProvider))
            {
                errorMessage = $"Configured provider '{requiredProvider}' is not advertised by the Ava host.";
                return false;
            }

            if (!descriptors.TryGetValue(requiredProvider, out var selectedDescriptor) || selectedDescriptor is null)
            {
                errorMessage = $"Configured provider '{requiredProvider}' has a null or missing 0.3 descriptor and cannot be admitted.";
                return false;
            }
        }

        errorMessage = null;
        return true;
    }

    public static bool TryValidateProviderTurnAlignment(
        AvaCapabilitiesListResult? capabilities,
        string? providerName,
        string prompt,
        int attachmentCount,
        bool hasImageOrVisionAttachments,
        out string? errorMessage,
        string? sessionId = null)
    {
        if (!TryValidateCapabilitiesV03Descriptors(capabilities, out errorMessage, requiredProvider: providerName))
            return false;

        if (string.IsNullOrWhiteSpace(prompt))
        {
            errorMessage = "Prompt must be non-empty before SubmitRunAsync.";
            return false;
        }

        if (attachmentCount < 0)
        {
            errorMessage = "Attachment count cannot be negative.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(providerName))
        {
            if (hasImageOrVisionAttachments || attachmentCount > 0)
            {
                errorMessage = "Image or vision attachments require an explicit qualified 0.3 provider descriptor.";
                return false;
            }

            if (capabilities!.Providers.Count == 0)
            {
                errorMessage = "Ava host advertised no providers.";
                return false;
            }

            errorMessage = null;
            return true;
        }

        if (string.Equals(providerName, "none-bundled", StringComparison.Ordinal))
        {
            errorMessage = "Configured provider is 'none-bundled'; no model weights are bundled and no fallback provider was fabricated.";
            return false;
        }

        var profile = capabilities!.EvaCapabilitiesProtocol!.Profiles[providerName];
        if (hasImageOrVisionAttachments || attachmentCount > 0)
        {
            var effectiveCount = Math.Max(1, attachmentCount);
            if (!profile.Capabilities.Vision)
            {
                errorMessage = $"Configured provider '{providerName}' only supports text modality (vision=false); {effectiveCount} image/vision attachment(s) refused before SubmitRunAsync.";
                return false;
            }

            errorMessage = $"Configured provider '{providerName}' advertises vision=true, but local Protocol v1 run submission supports text prompts only; {effectiveCount} attachment(s) refused before SubmitRunAsync.";
            return false;
        }

        if (profile.DeclaredLimits.ContextRequestBytes is { } contextLimit)
        {
            var effectiveSessionId = string.IsNullOrWhiteSpace(sessionId)
                ? "00000000-0000-0000-0000-000000000000"
                : sessionId;
            var neutralRequestJson = AvaProtocolV1.BuildRunSubmitRequest(
                "ava-req-limit-probe",
                effectiveSessionId,
                prompt,
                providerName);
            var utf8Bytes = Encoding.UTF8.GetByteCount(neutralRequestJson);
            if ((ulong)utf8Bytes > contextLimit.Value)
            {
                errorMessage = $"Request payload ({utf8Bytes} UTF-8 bytes) exceeds provider '{providerName}' declared context_request_bytes limit ({contextLimit.Value}, provenance '{contextLimit.Provenance}').";
                return false;
            }
        }

        errorMessage = null;
        return true;
    }

    private static bool TryValidateDescriptorSnapshot(
        string providerName,
        AvaProviderDescriptorSnapshotV1 descriptor,
        AvaProviderCapabilities advertisedCapabilities,
        AvaCapabilitiesProtocolProfile profile,
        out string? errorMessage)
    {
        errorMessage = null;
        if (string.IsNullOrWhiteSpace(descriptor.SnapshotJson))
        {
            errorMessage = $"provider_descriptors['{providerName}'].snapshot must not be empty.";
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(descriptor.SnapshotJson, new JsonDocumentOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
                MaxDepth = 64,
            });

            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                errorMessage = $"provider_descriptors['{providerName}'].snapshot must be a JSON object.";
                return false;
            }

            if (!root.TryGetProperty("capabilities", out var snapCapsEl) ||
                snapCapsEl.ValueKind != JsonValueKind.Object ||
                !TryReadSnapshotBoolean(snapCapsEl, "tools", out var tools) ||
                !TryReadSnapshotBoolean(snapCapsEl, "vision", out var vision) ||
                !TryReadSnapshotBoolean(snapCapsEl, "structured_output", out var structuredOutput) ||
                !TryReadSnapshotBoolean(snapCapsEl, "streaming", out var streaming) ||
                new AvaProviderCapabilities(tools, vision, structuredOutput, streaming) != advertisedCapabilities)
            {
                errorMessage = $"provider_descriptors['{providerName}'].snapshot.capabilities contradicts providers['{providerName}'].";
                return false;
            }

            if (descriptor.Kind == AvaProviderDescriptorKind.Legacy)
            {
                if (profile.BindingKind != AvaCapabilitiesBindingKind.Model)
                {
                    errorMessage = $"Legacy provider '{providerName}' must use binding_kind='model'.";
                    return false;
                }

                if (!root.TryGetProperty("identity", out var identityEl) || identityEl.ValueKind != JsonValueKind.Object)
                {
                    errorMessage = $"Legacy descriptor for '{providerName}' is missing snapshot.identity provenance.";
                    return false;
                }

                if (!identityEl.TryGetProperty("backend", out var backendEl) ||
                    backendEl.ValueKind != JsonValueKind.String ||
                    backendEl.GetString() is not { } backend ||
                    !TryValidateLabel(backend, $"provider_descriptors['{providerName}'].snapshot.identity.backend", 0, out errorMessage))
                {
                    errorMessage = $"Legacy descriptor for '{providerName}' is missing valid snapshot.identity.backend.";
                    return false;
                }

                if (string.Equals(backend, "http", StringComparison.Ordinal))
                {
                    if (!TryReadRequiredSnapshotLabel(identityEl, "kind", out var identityKind) ||
                        !TryReadRequiredSnapshotLabel(identityEl, "model", out var identityModel))
                    {
                        errorMessage = $"Legacy HTTP descriptor for '{providerName}' requires non-empty identity.kind and identity.model.";
                        return false;
                    }

                    if (string.IsNullOrWhiteSpace(profile.ProviderKind) ||
                        !string.Equals(profile.ProviderKind, identityKind, StringComparison.Ordinal) ||
                        string.IsNullOrWhiteSpace(profile.ModelId) ||
                        !string.Equals(profile.ModelId, identityModel, StringComparison.Ordinal))
                    {
                        errorMessage = $"Legacy HTTP profile '{providerName}' requires non-empty model_id and provider_kind matching snapshot identity.";
                        return false;
                    }
                }
                else if (string.Equals(backend, "mock", StringComparison.Ordinal))
                {
                    if (!TryReadRequiredSnapshotLabel(identityEl, "fixture_sha256", out var identityFixtureSha) ||
                        !IsLowercaseHexSha256(identityFixtureSha) ||
                        string.IsNullOrWhiteSpace(profile.FixtureSha256) ||
                        !string.Equals(profile.FixtureSha256, identityFixtureSha, StringComparison.Ordinal))
                    {
                        errorMessage = $"Legacy mock profile '{providerName}' requires valid 64-hex fixture_sha256 provenance.";
                        return false;
                    }

                    if (profile.ModelId is not null &&
                        !TryValidateLabel(profile.ModelId, $"eva_capabilities_protocol.profiles['{providerName}'].model_id", 0, out errorMessage))
                    {
                        return false;
                    }
                }
                else
                {
                    errorMessage = $"Legacy descriptor for '{providerName}' has unsupported backend '{backend}'.";
                    return false;
                }
            }
            else if (descriptor.Kind == AvaProviderDescriptorKind.Native)
            {
                if (profile.BindingKind != AvaCapabilitiesBindingKind.SelectedNativeRuntime)
                {
                    errorMessage = $"Native provider '{providerName}' must use binding_kind='selected_native_runtime'.";
                    return false;
                }

                if (string.IsNullOrWhiteSpace(profile.RuntimeProfileRef) ||
                    !TryValidateLabel(profile.RuntimeProfileRef, $"eva_capabilities_protocol.profiles['{providerName}'].runtime_profile_ref", 0, out errorMessage) ||
                    string.IsNullOrWhiteSpace(profile.AdapterId) ||
                    !TryValidateLabel(profile.AdapterId, $"eva_capabilities_protocol.profiles['{providerName}'].adapter_id", 0, out errorMessage))
                {
                    errorMessage ??= $"Native provider '{providerName}' requires non-empty runtime_profile_ref and adapter_id provenance.";
                    return false;
                }

                if (profile.ModelId is null)
                {
                    if (profile.ModelRevision is not null)
                    {
                        errorMessage = $"Native provider '{providerName}' cannot declare model_revision without model_id.";
                        return false;
                    }
                }
                else if (!TryValidateLabel(profile.ModelId, $"eva_capabilities_protocol.profiles['{providerName}'].model_id", 0, out errorMessage) ||
                         string.Equals(profile.ModelId, profile.RuntimeProfileRef, StringComparison.Ordinal) ||
                         string.Equals(profile.ModelId, profile.AdapterId, StringComparison.Ordinal))
                {
                    errorMessage ??= $"Native provider '{providerName}' model_id must be valid and distinct from runtime_profile_ref/adapter_id.";
                    return false;
                }
            }
            else
            {
                errorMessage = $"provider_descriptors['{providerName}'] has unsupported kind '{descriptor.Kind}'.";
                return false;
            }

            errorMessage = null;
            return true;
        }
        catch (JsonException ex)
        {
            errorMessage = $"provider_descriptors['{providerName}'].snapshot contains invalid JSON: {ex.Message}";
            return false;
        }
    }

    private static bool TryValidateDeclaredLimitsAndUnits(
        string providerName,
        AvaProviderDescriptorKind kind,
        AvaCapabilitiesProtocolProfile profile,
        out string? errorMessage)
    {
        errorMessage = null;
        if (profile.DeclaredLimits.ContextRequestBytes is { } ctxLimit)
        {
            if (ctxLimit.Value == 0 ||
                !TryValidateLabel(ctxLimit.Provenance, $"profiles['{providerName}'].declared_limits.context_request_bytes.provenance", AvaCapabilitiesProtocolConstants.MaxProvenanceBytes, out errorMessage))
            {
                errorMessage ??= $"profiles['{providerName}'].declared_limits.context_request_bytes requires positive value and non-empty provenance.";
                return false;
            }
        }

        if (profile.DeclaredLimits.OutputTokens is { } outLimit)
        {
            if (outLimit.Value == 0 ||
                !TryValidateLabel(outLimit.Provenance, $"profiles['{providerName}'].declared_limits.output_tokens.provenance", AvaCapabilitiesProtocolConstants.MaxProvenanceBytes, out errorMessage))
            {
                errorMessage ??= $"profiles['{providerName}'].declared_limits.output_tokens requires positive value and non-empty provenance.";
                return false;
            }
        }

        if (kind == AvaProviderDescriptorKind.Native &&
            (profile.DeclaredLimits.ContextRequestBytes is not null || profile.DeclaredLimits.OutputTokens is not null))
        {
            if (profile.DeclaredLimitUnits is null)
            {
                errorMessage = $"Native profile '{providerName}' with declared_limits requires declared_limit_units.";
                return false;
            }

            if (profile.DeclaredLimits.ContextRequestBytes is not null &&
                !string.Equals(profile.DeclaredLimitUnits.ContextRequestBytes, AvaCapabilitiesProtocolConstants.NeutralRequestJsonUtf8LimitUnit, StringComparison.Ordinal))
            {
                errorMessage = $"Native profile '{providerName}' declared_limit_units.context_request_bytes must be '{AvaCapabilitiesProtocolConstants.NeutralRequestJsonUtf8LimitUnit}'.";
                return false;
            }

            if (profile.DeclaredLimits.OutputTokens is not null &&
                !string.Equals(profile.DeclaredLimitUnits.OutputTokens, AvaCapabilitiesProtocolConstants.TokensLimitUnit, StringComparison.Ordinal))
            {
                errorMessage = $"Native profile '{providerName}' declared_limit_units.output_tokens must be '{AvaCapabilitiesProtocolConstants.TokensLimitUnit}'.";
                return false;
            }
        }

        errorMessage = null;
        return true;
    }

    private static bool TryReadSnapshotBoolean(JsonElement obj, string propertyName, out bool value)
    {
        value = false;
        if (!obj.TryGetProperty(propertyName, out var prop) ||
            prop.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            return false;
        }

        value = prop.GetBoolean();
        return true;
    }

    private static bool TryReadRequiredSnapshotLabel(JsonElement obj, string propertyName, [NotNullWhen(true)] out string? value)
    {
        value = null;
        if (!obj.TryGetProperty(propertyName, out var prop) || prop.ValueKind != JsonValueKind.String)
            return false;
        var raw = prop.GetString();
        if (string.IsNullOrWhiteSpace(raw) || !TryValidateLabel(raw, propertyName, 0, out _))
            return false;
        value = raw;
        return true;
    }

    private static bool IsLowercaseHexSha256(string value)
    {
        if (value.Length != 64)
            return false;
        foreach (var ch in value)
        {
            if (ch is not ((>= '0' and <= '9') or (>= 'a' and <= 'f')))
                return false;
        }
        return true;
    }

    private static bool TryValidateLabel(string value, string labelName, int maxUtf8Bytes, out string? errorMessage)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            errorMessage = $"{labelName} must not be empty or whitespace.";
            return false;
        }

        var index = 0;
        while (index < value.Length)
        {
            if (Rune.DecodeFromUtf16(value.AsSpan(index), out var rune, out var consumed) != OperationStatus.Done)
            {
                errorMessage = $"{labelName} must contain valid Unicode scalar values.";
                return false;
            }

            if (Rune.IsControl(rune))
            {
                errorMessage = $"{labelName} must not contain control characters.";
                return false;
            }

            index += consumed;
        }

        if (maxUtf8Bytes > 0)
        {
            var utf8Bytes = Encoding.UTF8.GetByteCount(value);
            if (utf8Bytes > maxUtf8Bytes)
            {
                errorMessage = $"{labelName} exceeds {maxUtf8Bytes} UTF-8 bytes ({utf8Bytes} bytes).";
                return false;
            }
        }

        errorMessage = null;
        return true;
    }
}
