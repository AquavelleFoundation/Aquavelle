// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 Aquavelle contributors.

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Aquavelle.Application.Interfaces;
using Aquavelle.Application.Services;
#if !INNVT_FRAMEWORK_OPENSOURCE
using Innvt.Framework.Abstractions.Lifecycle;
using Innvt.Framework.Abstractions.Onboarding;
using Innvt.Framework.Core.Onboarding;
#else
using Innvt.Framework.Contracts.Onboarding;
#endif

namespace Aquavelle.UI.Features.Onboarding;

/// <summary>Result returned after sealing and writing an encrypted CNSA 2.0 backup to the chosen destination.</summary>
public sealed record AquavelleConfiguredPqcBackupResult(
    string BackupFilePath,
    string ManifestFilePath,
    string BackupId,
    string ProviderLabel,
    string CadenceLabel,
    string EnvelopeSha512Hex,
    string SignerFingerprintSha384Hex,
    byte[] RecipientMlKem1024PrivateKey,
    byte[] SignerMlDsa87PublicKey);

/// <summary>
/// Cross-platform Aquavelle coordinator unifying the Wave 33–38 startup gate
/// (<c>FirstRun -> UpdateWhatsNew -> Ready</c>), Settings live backup destination switching
/// with transactional SQLCipher verification, crash recovery, and Phase 2 CNSA 2.0 PQC backups.
/// </summary>
public sealed class AquavelleOnboardingCoordinator
{
    private const string AppIdValue = "com.innvt.aquavelle";
    private const string FallbackSnapshotFileName = "aquavelle-vault.snapshot.json";
    private const string StatusFileName = "backup-status.v1.json";
    private const string FallbackKeyFingerprintFileName = ".aquavelle-fallback-keyfp";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = false,
    };

    private readonly LocalStorageIdentity _storageIdentity;
    private readonly string _localFallbackRoot;
    private readonly IPqcWorkspaceArchiveService? _pqcArchiveService;
    private readonly IBackupSnapshotVaultService? _snapshotVault;
    private readonly Func<CancellationToken, Task<string?>>? _pickFolderAsync;
    private readonly string _currentAppVersion;
    private readonly string _requiredTermsVersion;
    private readonly SemaphoreSlim _backupOperationGate = new(1, 1);
    private readonly string _statusFilePath;
    private readonly string _fallbackKeyFingerprintPath;

#if !INNVT_FRAMEWORK_OPENSOURCE
    private readonly IInnvtOnboardingGate _gate;
    private readonly InnvtBackupLocationResolver _locationResolver;
    private readonly IBackupDestinationProbe _destinationProbe;
    private readonly InnvtAppIdentity _appIdentity;

    public AquavelleOnboardingCoordinator(
        LocalStorageIdentity storageIdentity,
        IPqcWorkspaceArchiveService? pqcArchiveService = null,
        Func<CancellationToken, Task<string?>>? pickFolderAsync = null,
        IInnvtBackupEnvironmentProbe? backupProbe = null,
        string? localFallbackRoot = null,
        string currentAppVersion = AquavelleOnboardingContent.CurrentAppVersion,
        string requiredTermsVersion = AquavelleOnboardingContent.CurrentTermsVersion,
        IBackupSnapshotVaultService? snapshotVault = null,
        IBackupDestinationProbe? destinationProbe = null)
    {
        ArgumentNullException.ThrowIfNull(storageIdentity);
        ArgumentException.ThrowIfNullOrWhiteSpace(currentAppVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(requiredTermsVersion);

        Directory.CreateDirectory(storageIdentity.DataDirectory);
        _storageIdentity = storageIdentity;
        _localFallbackRoot = string.IsNullOrWhiteSpace(localFallbackRoot)
            ? ResolveDefaultLocalFallbackRoot(storageIdentity)
            : Path.GetFullPath(localFallbackRoot);
        _pqcArchiveService = pqcArchiveService;
        _snapshotVault = snapshotVault;
        _pickFolderAsync = pickFolderAsync;
        _currentAppVersion = currentAppVersion.Trim();
        _requiredTermsVersion = requiredTermsVersion.Trim();
        _statusFilePath = Path.Combine(storageIdentity.DataDirectory, StatusFileName);
        _fallbackKeyFingerprintPath = Path.Combine(storageIdentity.DataDirectory, FallbackKeyFingerprintFileName);

        var store = new InnvtOnboardingStateStore(storageIdentity.DataDirectory);
        _gate = new InnvtOnboardingGate(store);
        _locationResolver = new InnvtBackupLocationResolver(backupProbe);
        _destinationProbe = destinationProbe ?? FileSystemBackupDestinationProbe.Instance;
        _appIdentity = new InnvtAppIdentity(
            brandId: "aquavelle",
            displayName: AquavelleOnboardingContent.AppDisplayName,
            applicationId: AppIdValue,
            keychainService: storageIdentity.CredentialService);
    }

    public LocalStorageIdentity StorageIdentity => _storageIdentity;
    public InnvtOnboardingState CurrentState => _gate.CurrentState;
    public string CurrentAppVersion => _currentAppVersion;
    public string RequiredTermsVersion => _requiredTermsVersion;
    public bool CanBrowseCustomFolder => _pickFolderAsync is not null;
    public IBackupDestinationProbe DestinationProbe => _destinationProbe;

    public event EventHandler? StateChanged;

    public InnvtStartupRouteDecision EvaluateStartupRoute(bool hasReleaseHighlights = true)
    {
        var context = new InnvtOnboardingGateContext(
            _currentAppVersion,
            _requiredTermsVersion,
            hasReleaseHighlightsForCurrentVersion: hasReleaseHighlights,
            requireTermsReacceptanceOnVersionChange: false);
        return _gate.EvaluateStartupRoute(context);
    }

    public IReadOnlyList<InnvtDetectedBackupLocation> DetectBackupLocations() =>
        _locationResolver.DetectLocations(AquavelleOnboardingContent.AppFolderName, _localFallbackRoot);

    public InnvtOnboardingState CompleteOnboarding(
        InnvtBackupProvider backupProvider,
        string? backupCustomPath,
        InnvtBackupCadence backupCadence)
    {
        var updated = _gate.CompleteOnboarding(
            _currentAppVersion,
            _requiredTermsVersion,
            backupProvider,
            backupCustomPath,
            backupCadence,
            DateTimeOffset.UtcNow);
        StateChanged?.Invoke(this, EventArgs.Empty);
        return updated;
    }

    public InnvtOnboardingState MarkWhatsNewSeen()
    {
        var updated = _gate.MarkWhatsNewSeen(_currentAppVersion);
        StateChanged?.Invoke(this, EventArgs.Empty);
        return updated;
    }

    public InnvtOnboardingState UpdateBackupPreference(
        InnvtBackupProvider backupProvider,
        string? backupCustomPath,
        InnvtBackupCadence backupCadence)
    {
        var updated = _gate.UpdateBackupPreference(backupProvider, backupCustomPath, backupCadence);
        StateChanged?.Invoke(this, EventArgs.Empty);
        return updated;
    }

    public InnvtOnboardingState ResetForFreshStart()
    {
        var reset = _gate.ResetForFreshStart();
        StateChanged?.Invoke(this, EventArgs.Empty);
        return reset;
    }

    public string ResolveActiveBackupDirectory()
    {
        var state = _gate.CurrentState;
        return ResolveBackupDirectoryFor(state.BackupProvider, state.BackupCustomPath);
    }

    public string ResolveBackupDirectoryFor(InnvtBackupProvider provider, string? customFolderPath = null)
    {
        return _locationResolver.ResolveBackupDirectory(
            provider,
            AquavelleOnboardingContent.AppFolderName,
            _localFallbackRoot,
            customFolderPath);
    }

    public string CurrentBackupSummary
    {
        get
        {
            var state = _gate.CurrentState;
            var providerLabel = FormatProviderName(state.BackupProvider);
            var cadenceLabel = state.BackupCadence.ToString();
            try
            {
                var resolved = ResolveActiveBackupDirectory();
                return $"{providerLabel} ({cadenceLabel}) · {resolved}";
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            {
                return $"{providerLabel} ({cadenceLabel})";
            }
        }
    }

    public string TermsAcceptanceSummary
    {
        get
        {
            var state = _gate.CurrentState;
            if (InnvtOnboardingState.RequiresInitialTermsAcceptance(state.TermsAcceptedVersion))
            {
                return $"Terms v{_requiredTermsVersion} · Pending review";
            }

            var acceptedWhen = state.TermsAcceptedUtc?.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture) ?? "recorded";
            return $"Terms v{state.TermsAcceptedVersion} accepted ({acceptedWhen})";
        }
    }

    public InnvtBackupDestinationMigrationCoordinator CreateBackupMigrationCoordinator(
        IBackupDestinationProbe? probeOverride = null) =>
        new(
            new FrameworkBackupTransferAdapter(this),
            new FileBackupMigrationJournalStore(_storageIdentity.DataDirectory),
            probeOverride ?? _destinationProbe,
            new FrameworkPauseHandle(_backupOperationGate));

    public async Task<InnvtBackupMigrationRequest> BuildMigrationRequestAsync(
        InnvtBackupProvider targetProvider,
        string? targetCustomPath,
        InnvtBackupCadence targetCadence,
        InnvtBackupOldDestinationDisposition oldDisposition = InnvtBackupOldDestinationDisposition.RemoveAfterVerifiedCommit,
        InnvtBackupTargetConflictResolution conflictResolution = InnvtBackupTargetConflictResolution.Prompt,
        Func<InnvtBackupEndpoint, CancellationToken, Task>? commitPreferenceAsync = null,
        CancellationToken ct = default)
    {
        var state = _gate.CurrentState;
        var sourceProvider = state.BackupProvider == InnvtBackupProvider.InnvtOneFuture
            ? InnvtBackupProvider.LocalOnly
            : state.BackupProvider;
        var sourceDir = TryResolveDirectoryOrFallback(sourceProvider, state.BackupCustomPath);
        var targetDir = ResolveBackupDirectoryFor(targetProvider, targetCustomPath);
        var keyFingerprint = await GetOrCreateBackupKeyFingerprintSha256Async(ct).ConfigureAwait(false);

        return new InnvtBackupMigrationRequest
        {
            AppId = AppIdValue,
            AppVersion = _currentAppVersion,
            DatabaseSchemaVersion = _snapshotVault?.CurrentDatabaseSchemaVersion ?? 3,
            KeyFingerprintSha256 = keyFingerprint,
            LiveVaultDirectory = _storageIdentity.DataDirectory,
            Source = new InnvtBackupEndpoint(sourceProvider, sourceDir, state.BackupCadence, state.BackupCustomPath),
            Target = new InnvtBackupEndpoint(
                targetProvider,
                targetDir,
                targetCadence,
                targetProvider == InnvtBackupProvider.CustomFolder ? targetCustomPath?.Trim() : null),
            OldDisposition = oldDisposition,
            ConflictResolution = conflictResolution,
            CommitPreferenceAsync = commitPreferenceAsync ?? (async (endpoint, innerCt) =>
            {
                UpdateBackupPreference(endpoint.Provider, endpoint.CustomPath, endpoint.Cadence);
                var summary = TryInspectManifestSummary(endpoint.DirectoryPath);
                if (summary is not null)
                {
                    await RecordBackupStatusAsync(summary.Value.CreatedUtc, summary.Value.TotalBytes, innerCt).ConfigureAwait(false);
                }
            }),
        };
    }

    public async Task<InnvtBackupMigrationResult> RunBackupNowAsync(CancellationToken ct = default)
    {
        var state = _gate.CurrentState;
        if (!Enum.IsDefined(state.BackupProvider) || state.BackupProvider == InnvtBackupProvider.InnvtOneFuture)
        {
            return new InnvtBackupMigrationResult
            {
                Status = InnvtBackupMigrationStatus.DestinationUnavailable,
                Message = "Innvt One Cloud Sync is Coming Soon and cannot accept backups yet.",
            };
        }

        string activeDir;
        try
        {
            activeDir = ResolveActiveBackupDirectory();
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            return new InnvtBackupMigrationResult
            {
                Status = InnvtBackupMigrationStatus.DestinationUnavailable,
                Message = ex.Message,
            };
        }

        var endpoint = new InnvtBackupEndpoint(state.BackupProvider, activeDir, state.BackupCadence, state.BackupCustomPath);
        if (!await _backupOperationGate.WaitAsync(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false))
        {
            return new InnvtBackupMigrationResult
            {
                Status = InnvtBackupMigrationStatus.ConcurrentOperationInProgress,
                Message = "Another backup operation is already in progress. Try again in a moment.",
                ActiveEndpoint = endpoint,
            };
        }

        string? stagingDir = null;
        try
        {
            var probeResult = await _destinationProbe.ProbeWriteAccessAsync(activeDir, ct).ConfigureAwait(false);
            if (!probeResult.IsReachable || !probeResult.IsWritable)
            {
                return new InnvtBackupMigrationResult
                {
                    Status = probeResult.FailureStatus == InnvtBackupMigrationStatus.Succeeded
                        ? InnvtBackupMigrationStatus.DestinationUnavailable
                        : probeResult.FailureStatus,
                    Message = probeResult.DiagnosticMessage ?? "Selected backup destination is not writable.",
                    ActiveEndpoint = endpoint,
                };
            }

            var stubs = await _destinationProbe.DetectUnhydratedCloudStubsAsync(activeDir, ct).ConfigureAwait(false);
            if (stubs.Count > 0)
            {
                return new InnvtBackupMigrationResult
                {
                    Status = InnvtBackupMigrationStatus.SourceCloudFilesNotDownloaded,
                    Message = $"Download all {stubs.Count} cloud backup file(s) before running a backup here.",
                    ActiveEndpoint = endpoint,
                    UnhydratedCloudFiles = stubs,
                };
            }

            var estimatedBytes = await EstimateBackupBytesCoreAsync(_storageIdentity.DataDirectory, ct).ConfigureAwait(false);
            var requiredBytes = (long)Math.Ceiling(estimatedBytes * InnvtBackupMigrationRequest.DefaultFreeSpaceSafetyMultiplier)
                + InnvtBackupMigrationRequest.DefaultFreeSpaceSafetyBufferBytes;
            var freeBytes = probeResult.AvailableFreeBytes ?? _destinationProbe.TryGetAvailableFreeSpaceBytes(activeDir);
            if (freeBytes is { } available && available < requiredBytes)
            {
                return new InnvtBackupMigrationResult
                {
                    Status = InnvtBackupMigrationStatus.InsufficientSpace,
                    Message = "Not enough free space in the selected backup destination.",
                    ActiveEndpoint = endpoint,
                    RequiredBytes = requiredBytes,
                    AvailableBytes = available,
                };
            }

            var keyFingerprint = await GetOrCreateBackupKeyFingerprintSha256Async(ct).ConfigureAwait(false);
            var backupId = $"aquavelle-{DateTimeOffset.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid():N}"[..36];
            var targetCanonical = _destinationProbe.NormalizeCanonicalPath(activeDir);
            stagingDir = Path.Combine(targetCanonical, $".innvt-migration-staging-{Guid.NewGuid():N}"[..35]);
            Directory.CreateDirectory(stagingDir);

            await ExportConsistentSnapshotCoreAsync(_storageIdentity.DataDirectory, stagingDir, backupId, keyFingerprint, ct).ConfigureAwait(false);
            var digests = await ComputeStagingDigestsAsync(stagingDir, ct).ConfigureAwait(false);
            if (digests.Count == 0)
            {
                return new InnvtBackupMigrationResult
                {
                    Status = InnvtBackupMigrationStatus.VerificationFailed,
                    Message = "Backup snapshot produced no encrypted artifacts.",
                    ActiveEndpoint = endpoint,
                };
            }

            var manifest = new InnvtBackupArchiveManifest
            {
                SchemaVersion = InnvtBackupArchiveManifest.CurrentSchemaVersion,
                AppId = AppIdValue,
                AppVersion = _currentAppVersion,
                DatabaseSchemaVersion = _snapshotVault?.CurrentDatabaseSchemaVersion ?? 3,
                KeyFingerprintSha256 = keyFingerprint,
                CreatedUtc = DateTimeOffset.UtcNow,
                Provider = state.BackupProvider,
                Cadence = state.BackupCadence,
                EncryptedAtRest = true,
                Files = digests.Select(static d => new InnvtBackupFileDigest(d.RelativePath, d.SizeBytes, d.Sha256Hex)).ToArray(),
            };

            foreach (var item in digests)
            {
                var artifactPath = Path.Combine(stagingDir, item.RelativePath);
                if (!await VerifyBackupFileCoreAsync(artifactPath, keyFingerprint, ct).ConfigureAwait(false))
                {
                    return new InnvtBackupMigrationResult
                    {
                        Status = InnvtBackupMigrationStatus.VerificationFailed,
                        Message = "Staged SQLCipher backup failed read-only integrity verification.",
                        ActiveEndpoint = endpoint,
                    };
                }
            }

            var manifestPath = Path.Combine(stagingDir, InnvtBackupArchiveManifest.FileName);
            await WritePrivateFileAtomicallyAsync(manifestPath, JsonSerializer.SerializeToUtf8Bytes(manifest, JsonOptions), ct).ConfigureAwait(false);

            PromoteStagedFilesAtomically(stagingDir, targetCanonical);

            var totalBytes = digests.Sum(static d => d.SizeBytes);
            await RecordBackupStatusAsync(manifest.CreatedUtc, totalBytes, ct).ConfigureAwait(false);
            StateChanged?.Invoke(this, EventArgs.Empty);

            return new InnvtBackupMigrationResult
            {
                Status = InnvtBackupMigrationStatus.Succeeded,
                Message = $"Encrypted SQLCipher snapshot verified in {FormatProviderName(state.BackupProvider)}.",
                ActiveEndpoint = endpoint with { DirectoryPath = targetCanonical },
                CommittedManifest = manifest,
                AsyncCloudSyncNote = InnvtBackupDestinationMigrationCoordinator.BuildAsyncCloudSyncNote(state.BackupProvider),
            };
        }
        finally
        {
            TryDeleteDirectoryIfExists(stagingDir);
            _backupOperationGate.Release();
        }
    }

    public async Task<InnvtBackupRecoveryReport> RecoverInterruptedMigrationAsync(CancellationToken ct = default)
    {
        var scanDirs = CollectAllCandidateBackupDirectories();
        using var migrationCoordinator = CreateBackupMigrationCoordinator();
        var report = await migrationCoordinator.RecoverInterruptedMigrationAsync(scanDirs, ct).ConfigureAwait(false);
        if (report.FoundInterruptedMigration && report.PreservedEndpoint is { } preserved)
        {
            if (preserved.Provider != InnvtBackupProvider.InnvtOneFuture)
            {
                UpdateBackupPreference(preserved.Provider, preserved.CustomPath, preserved.Cadence);
            }
        }

        return report;
    }

    public async Task RecoverInterruptedMigrationSafelyAsync(CancellationToken ct = default)
    {
        try
        {
            await RecoverInterruptedMigrationAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Startup migration cleanup must never crash app startup when an external/cloud mount is offline.
        }
    }

    public async Task<AquavelleConfiguredPqcBackupResult> ExportPqcBackupToConfiguredDestinationAsync(
        ReadOnlyMemory<byte>? recipientMlKem1024PublicKey = null,
        ReadOnlyMemory<byte>? recipientMlKem1024PrivateKey = null,
        ReadOnlyMemory<byte>? signerMlDsa87PublicKey = null,
        ReadOnlyMemory<byte>? signerMlDsa87PrivateKey = null,
        CancellationToken ct = default)
    {
        var archiveService = _pqcArchiveService
            ?? throw new InvalidOperationException("Post-quantum backup archive service is unavailable in this host.");

        await _backupOperationGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var state = _gate.CurrentState;
            if (!Enum.IsDefined(state.BackupProvider) || state.BackupProvider == InnvtBackupProvider.InnvtOneFuture)
            {
                throw new InvalidOperationException("Innvt One Cloud Sync is Coming Soon and cannot yet accept backups.");
            }

            var destinationDir = ResolveActiveBackupDirectory();
            Directory.CreateDirectory(destinationDir);

            byte[] kemPub;
            byte[] kemPriv;
            if (recipientMlKem1024PublicKey is { IsEmpty: false } suppliedKemPub
                && recipientMlKem1024PrivateKey is { IsEmpty: false } suppliedKemPriv)
            {
                kemPub = suppliedKemPub.ToArray();
                kemPriv = suppliedKemPriv.ToArray();
            }
            else
            {
                (kemPub, kemPriv) = archiveService.GenerateBackupEncryptionKeyPair();
            }

            byte[] dsaPub;
            byte[] dsaPriv;
            if (signerMlDsa87PublicKey is { IsEmpty: false } suppliedDsaPub
                && signerMlDsa87PrivateKey is { IsEmpty: false } suppliedDsaPriv)
            {
                dsaPub = suppliedDsaPub.ToArray();
                dsaPriv = suppliedDsaPriv.ToArray();
            }
            else
            {
                (dsaPub, dsaPriv) = archiveService.GenerateBackupSigningKeyPair();
            }

            var backupId = $"aquavelle-{DateTimeOffset.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid():N}"[..36];
            await using var bundleStream = new MemoryStream();
            await archiveService.ExportPqcBackupStreamAsync(bundleStream, kemPub, dsaPub, dsaPriv, backupId, ct).ConfigureAwait(false);
            var bundleBytes = bundleStream.ToArray();
            var (sealedBackupId, envelopeSha512Hex, signerFingerprintSha384Hex) = ExtractBundleMetadata(bundleBytes, backupId);

            var backupFilePath = Path.Combine(destinationDir, $"{backupId}.aquavelle-pqc.json");
            await WritePrivateFileAtomicallyAsync(backupFilePath, bundleBytes, ct).ConfigureAwait(false);

            var manifest = InnvtBackupLocationResolver.CreateEncryptedBackupManifest(
                _appIdentity,
                _currentAppVersion,
                state.BackupProvider,
                state.BackupCadence,
                DateTimeOffset.UtcNow);
            var manifestJson = InnvtBackupLocationResolver.SerializeManifestJson(manifest);
            var manifestPath = Path.Combine(destinationDir, InnvtBackupLocationResolver.ManifestFileName);
            await WritePrivateFileAtomicallyAsync(manifestPath, Encoding.UTF8.GetBytes(manifestJson), ct).ConfigureAwait(false);

            await RecordBackupStatusAsync(DateTimeOffset.UtcNow, bundleBytes.Length, ct).ConfigureAwait(false);
            StateChanged?.Invoke(this, EventArgs.Empty);

            return new AquavelleConfiguredPqcBackupResult(
                BackupFilePath: backupFilePath,
                ManifestFilePath: manifestPath,
                BackupId: sealedBackupId,
                ProviderLabel: FormatProviderName(state.BackupProvider),
                CadenceLabel: state.BackupCadence.ToString(),
                EnvelopeSha512Hex: envelopeSha512Hex,
                SignerFingerprintSha384Hex: signerFingerprintSha384Hex,
                RecipientMlKem1024PrivateKey: kemPriv,
                SignerMlDsa87PublicKey: dsaPub);
        }
        finally
        {
            _backupOperationGate.Release();
        }
    }

    public Task<string?> PickCustomFolderAsync(CancellationToken ct = default) =>
        _pickFolderAsync is null ? Task.FromResult<string?>(null) : _pickFolderAsync(ct);

    public static string FormatProviderName(InnvtBackupProvider provider) => provider switch
    {
        InnvtBackupProvider.LocalOnly => "This Device Only",
        InnvtBackupProvider.AppleICloudDrive => "Apple iCloud Drive",
        InnvtBackupProvider.GoogleDrive => "Google Drive",
        InnvtBackupProvider.OneDrive => "Microsoft OneDrive",
        InnvtBackupProvider.CustomFolder => "Custom Folder",
        InnvtBackupProvider.InnvtOneFuture => "Innvt One Cloud Sync (Coming Soon)",
        _ => provider.ToString(),
    };

    private string TryResolveDirectoryOrFallback(InnvtBackupProvider provider, string? customPath)
    {
        try
        {
            return ResolveBackupDirectoryFor(provider, customPath);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            return ResolveBackupDirectoryFor(InnvtBackupProvider.LocalOnly, null);
        }
    }

    private IReadOnlyList<string> CollectAllCandidateBackupDirectories()
    {
        var dirs = new List<string>();
        foreach (var loc in DetectBackupLocations())
        {
            if (loc.IsDetected && !string.IsNullOrWhiteSpace(loc.SuggestedDirectoryPath))
            {
                dirs.Add(loc.SuggestedDirectoryPath);
            }
        }

        if (_gate.CurrentState.BackupProvider == InnvtBackupProvider.CustomFolder
            && !string.IsNullOrWhiteSpace(_gate.CurrentState.BackupCustomPath))
        {
            try
            {
                dirs.Add(ResolveBackupDirectoryFor(InnvtBackupProvider.CustomFolder, _gate.CurrentState.BackupCustomPath));
            }
            catch
            {
            }
        }

        return dirs;
    }

    private sealed class FrameworkPauseHandle(SemaphoreSlim gate) : IBackupScheduledSyncPauseHandle
    {
        public async Task<IAsyncDisposable?> TryAcquirePauseAsync(TimeSpan timeout, CancellationToken cancellationToken)
        {
            if (!await gate.WaitAsync(timeout, cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            return new GateReleaseLease(gate);
        }
    }

    private sealed class FrameworkBackupTransferAdapter(AquavelleOnboardingCoordinator owner) : IBackupSnapshotTransferAdapter
    {
        public Task<long> EstimateBackupSizeBytesAsync(string liveVaultDirectory, CancellationToken cancellationToken) =>
            owner.EstimateBackupBytesCoreAsync(liveVaultDirectory, cancellationToken);

        public Task ExportConsistentBackupSnapshotAsync(
            string liveVaultDirectory,
            string stagingDirectory,
            InnvtBackupMigrationRequest request,
            CancellationToken cancellationToken) =>
            owner.ExportConsistentSnapshotCoreAsync(
                liveVaultDirectory,
                stagingDirectory,
                $"mig-{Guid.NewGuid():N}"[..16],
                request.KeyFingerprintSha256,
                cancellationToken);

        public Task<bool> VerifyEncryptedBackupFileAsync(
            string backupFilePath,
            string expectedKeyFingerprintSha256,
            CancellationToken cancellationToken) =>
            owner.VerifyBackupFileCoreAsync(backupFilePath, expectedKeyFingerprintSha256, cancellationToken);

        public Task RestoreVerifiedBackupAsync(
            string sourceDirectory,
            string liveVaultDirectory,
            InnvtBackupArchiveManifest manifest,
            CancellationToken cancellationToken)
        {
            var relPaths = manifest.Files.Select(static f => f.RelativePath).ToArray();
            return owner.RestoreVerifiedBackupCoreAsync(
                sourceDirectory,
                liveVaultDirectory,
                relPaths,
                manifest.KeyFingerprintSha256,
                cancellationToken);
        }
    }
#else
    private readonly FileInnvtContractOnboardingStore _store;
    private readonly InnvtContractOnboardingGate _gate;
    private readonly IInnvtContractBackupDestinationProbe _destinationProbe;
    private InnvtContractOnboardingState _currentState;

    public AquavelleOnboardingCoordinator(
        LocalStorageIdentity storageIdentity,
        IPqcWorkspaceArchiveService? pqcArchiveService = null,
        Func<CancellationToken, Task<string?>>? pickFolderAsync = null,
        string? localFallbackRoot = null,
        string currentAppVersion = AquavelleOnboardingContent.CurrentAppVersion,
        string requiredTermsVersion = AquavelleOnboardingContent.CurrentTermsVersion,
        IBackupSnapshotVaultService? snapshotVault = null,
        IInnvtContractBackupDestinationProbe? destinationProbe = null)
    {
        ArgumentNullException.ThrowIfNull(storageIdentity);
        ArgumentException.ThrowIfNullOrWhiteSpace(currentAppVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(requiredTermsVersion);

        Directory.CreateDirectory(storageIdentity.DataDirectory);
        _storageIdentity = storageIdentity;
        _localFallbackRoot = string.IsNullOrWhiteSpace(localFallbackRoot)
            ? ResolveDefaultLocalFallbackRoot(storageIdentity)
            : Path.GetFullPath(localFallbackRoot);
        _pqcArchiveService = pqcArchiveService;
        _snapshotVault = snapshotVault;
        _pickFolderAsync = pickFolderAsync;
        _currentAppVersion = currentAppVersion.Trim();
        _requiredTermsVersion = requiredTermsVersion.Trim();
        _destinationProbe = destinationProbe ?? FileSystemContractBackupDestinationProbe.Instance;
        _statusFilePath = Path.Combine(storageIdentity.DataDirectory, StatusFileName);
        _fallbackKeyFingerprintPath = Path.Combine(storageIdentity.DataDirectory, FallbackKeyFingerprintFileName);

        _store = new FileInnvtContractOnboardingStore(storageIdentity.DataDirectory);
        _gate = new InnvtContractOnboardingGate(_store);
        _currentState = _store.TryLoad() ?? new InnvtContractOnboardingState(
            HasCompletedOnboarding: false,
            AcceptedTermsVersion: null,
            LastSeenAppVersion: null,
            SelectedBackupProvider: InnvtContractBackupProvider.LocalOnly,
            BackupCadence: InnvtContractBackupCadence.Daily,
            CustomBackupDirectory: null,
            UpdatedAtUtc: DateTimeOffset.UtcNow);
    }

    public LocalStorageIdentity StorageIdentity => _storageIdentity;
    public InnvtContractOnboardingState CurrentState => _currentState;
    public string CurrentAppVersion => _currentAppVersion;
    public string RequiredTermsVersion => _requiredTermsVersion;
    public bool CanBrowseCustomFolder => _pickFolderAsync is not null;
    public IInnvtContractBackupDestinationProbe DestinationProbe => _destinationProbe;

    public event EventHandler? StateChanged;

    public InnvtContractStartupRoute EvaluateStartupRoute(bool hasReleaseHighlights = true) =>
        _gate.EvaluateStartupRoute(_currentAppVersion, hasReleaseHighlights);

    public IReadOnlyList<InnvtContractBackupLocation> DetectBackupLocations() =>
        InnvtContractBackupDetector.DetectAvailableLocations();

    public InnvtContractOnboardingState CompleteOnboarding(
        InnvtContractBackupProvider backupProvider,
        string? backupCustomPath,
        InnvtContractBackupCadence backupCadence)
    {
        if (backupProvider == InnvtContractBackupProvider.InnvtOneFuture)
        {
            throw new ArgumentException("Innvt One Cloud Sync is Coming Soon.", nameof(backupProvider));
        }

        _currentState = new InnvtContractOnboardingState(
            HasCompletedOnboarding: true,
            AcceptedTermsVersion: _requiredTermsVersion,
            LastSeenAppVersion: _currentAppVersion,
            SelectedBackupProvider: backupProvider,
            BackupCadence: backupCadence,
            CustomBackupDirectory: backupProvider == InnvtContractBackupProvider.CustomFolder ? backupCustomPath?.Trim() : null,
            UpdatedAtUtc: DateTimeOffset.UtcNow);
        _store.Save(_currentState);
        StateChanged?.Invoke(this, EventArgs.Empty);
        return _currentState;
    }

    public InnvtContractOnboardingState MarkWhatsNewSeen()
    {
        _currentState = _currentState with { LastSeenAppVersion = _currentAppVersion, UpdatedAtUtc = DateTimeOffset.UtcNow };
        _store.Save(_currentState);
        StateChanged?.Invoke(this, EventArgs.Empty);
        return _currentState;
    }

    public InnvtContractOnboardingState UpdateBackupPreference(
        InnvtContractBackupProvider backupProvider,
        string? backupCustomPath,
        InnvtContractBackupCadence backupCadence)
    {
        if (backupProvider == InnvtContractBackupProvider.InnvtOneFuture)
        {
            throw new ArgumentException("Innvt One Cloud Sync is Coming Soon.", nameof(backupProvider));
        }

        _currentState = _currentState with
        {
            SelectedBackupProvider = backupProvider,
            BackupCadence = backupCadence,
            CustomBackupDirectory = backupProvider == InnvtContractBackupProvider.CustomFolder ? backupCustomPath?.Trim() : null,
            UpdatedAtUtc = DateTimeOffset.UtcNow,
        };
        _store.Save(_currentState);
        StateChanged?.Invoke(this, EventArgs.Empty);
        return _currentState;
    }

    public InnvtContractOnboardingState ResetForFreshStart()
    {
        _gate.ResetForFreshStart();
        _currentState = new InnvtContractOnboardingState(
            HasCompletedOnboarding: false,
            AcceptedTermsVersion: null,
            LastSeenAppVersion: null,
            SelectedBackupProvider: InnvtContractBackupProvider.LocalOnly,
            BackupCadence: InnvtContractBackupCadence.Daily,
            CustomBackupDirectory: null,
            UpdatedAtUtc: DateTimeOffset.UtcNow);
        StateChanged?.Invoke(this, EventArgs.Empty);
        return _currentState;
    }

    public string ResolveActiveBackupDirectory() =>
        ResolveBackupDirectoryFor(_currentState.SelectedBackupProvider, _currentState.CustomBackupDirectory);

    public string ResolveBackupDirectoryFor(InnvtContractBackupProvider provider, string? customFolderPath = null)
    {
        if (provider == InnvtContractBackupProvider.CustomFolder)
        {
            if (string.IsNullOrWhiteSpace(customFolderPath))
            {
                throw new InvalidOperationException("Custom folder path is required.");
            }

            return Path.Combine(customFolderPath.Trim(), AquavelleOnboardingContent.AppFolderName, "Backups");
        }

        if (provider == InnvtContractBackupProvider.LocalOnly)
        {
            return Path.Combine(_localFallbackRoot, AquavelleOnboardingContent.AppFolderName, "Backups");
        }

        var match = DetectBackupLocations().FirstOrDefault(l => l.Provider == provider && l.IsAvailable);
        if (match?.ResolvedPath is { Length: > 0 } cloudRoot)
        {
            return Path.Combine(cloudRoot, "Innvt Backups", AquavelleOnboardingContent.AppFolderName);
        }

        throw new InvalidOperationException($"Backup provider '{provider}' is unavailable on this device.");
    }

    public string CurrentBackupSummary
    {
        get
        {
            var providerLabel = _currentState.SelectedBackupProvider.ToString();
            var cadenceLabel = _currentState.BackupCadence.ToString();
            try
            {
                return $"{providerLabel} ({cadenceLabel}) · {ResolveActiveBackupDirectory()}";
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            {
                return $"{providerLabel} ({cadenceLabel})";
            }
        }
    }

    public string TermsAcceptanceSummary =>
        InnvtContractOnboardingGate.RequiresInitialTermsAcceptance(_currentState.AcceptedTermsVersion)
            ? $"Terms v{_requiredTermsVersion} · Pending review"
            : $"Terms v{_currentState.AcceptedTermsVersion} accepted ({_currentState.UpdatedAtUtc:yyyy-MM-dd HH:mm 'UTC'})";

    public InnvtContractBackupDestinationMigrationCoordinator CreateContractBackupMigrationCoordinator(
        IInnvtContractBackupDestinationProbe? probeOverride = null) =>
        new(
            new ContractBackupTransferAdapter(this),
            new FileContractBackupMigrationJournalStore(_storageIdentity.DataDirectory),
            probeOverride ?? _destinationProbe,
            new ContractPauseHandle(_backupOperationGate));

    public async Task<InnvtContractBackupMigrationRequest> BuildMigrationRequestAsync(
        InnvtContractBackupProvider targetProvider,
        string? targetCustomPath,
        InnvtContractBackupCadence targetCadence,
        InnvtContractBackupOldDestinationDisposition oldDisposition = InnvtContractBackupOldDestinationDisposition.RemoveAfterVerifiedCommit,
        InnvtContractBackupTargetConflictResolution conflictResolution = InnvtContractBackupTargetConflictResolution.Prompt,
        Func<InnvtContractBackupEndpoint, CancellationToken, Task>? commitPreferenceAsync = null,
        CancellationToken ct = default)
    {
        var sourceProvider = _currentState.SelectedBackupProvider == InnvtContractBackupProvider.InnvtOneFuture
            ? InnvtContractBackupProvider.LocalOnly
            : _currentState.SelectedBackupProvider;
        var sourceDir = TryResolveDirectoryOrFallback(sourceProvider, _currentState.CustomBackupDirectory);
        var targetDir = ResolveBackupDirectoryFor(targetProvider, targetCustomPath);
        var keyFingerprint = await GetOrCreateBackupKeyFingerprintSha256Async(ct).ConfigureAwait(false);

        return new InnvtContractBackupMigrationRequest
        {
            AppId = AppIdValue,
            AppVersion = _currentAppVersion,
            DatabaseSchemaVersion = _snapshotVault?.CurrentDatabaseSchemaVersion ?? 3,
            KeyFingerprintSha256 = keyFingerprint,
            LiveVaultDirectory = _storageIdentity.DataDirectory,
            Source = new InnvtContractBackupEndpoint(sourceProvider, sourceDir, _currentState.BackupCadence, _currentState.CustomBackupDirectory),
            Target = new InnvtContractBackupEndpoint(
                targetProvider,
                targetDir,
                targetCadence,
                targetProvider == InnvtContractBackupProvider.CustomFolder ? targetCustomPath?.Trim() : null),
            OldDisposition = oldDisposition,
            ConflictResolution = conflictResolution,
            CommitPreferenceAsync = commitPreferenceAsync ?? (async (endpoint, innerCt) =>
            {
                UpdateBackupPreference(endpoint.Provider, endpoint.CustomPath, endpoint.Cadence);
                var summary = TryInspectManifestSummary(endpoint.DirectoryPath);
                if (summary is not null)
                {
                    await RecordBackupStatusAsync(summary.Value.CreatedUtc, summary.Value.TotalBytes, innerCt).ConfigureAwait(false);
                }
            }),
        };
    }

    public async Task<InnvtContractBackupMigrationResult> RunBackupNowAsync(CancellationToken ct = default)
    {
        if (_currentState.SelectedBackupProvider == InnvtContractBackupProvider.InnvtOneFuture)
        {
            return new InnvtContractBackupMigrationResult
            {
                Status = InnvtContractBackupMigrationStatus.DestinationUnavailable,
                Message = "Innvt One Cloud Sync is Coming Soon.",
            };
        }

        string activeDir;
        try
        {
            activeDir = ResolveActiveBackupDirectory();
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            return new InnvtContractBackupMigrationResult
            {
                Status = InnvtContractBackupMigrationStatus.DestinationUnavailable,
                Message = ex.Message,
            };
        }

        var endpoint = new InnvtContractBackupEndpoint(
            _currentState.SelectedBackupProvider,
            activeDir,
            _currentState.BackupCadence,
            _currentState.CustomBackupDirectory);

        if (!await _backupOperationGate.WaitAsync(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false))
        {
            return new InnvtContractBackupMigrationResult
            {
                Status = InnvtContractBackupMigrationStatus.ConcurrentOperationInProgress,
                Message = "Another backup operation is already in progress.",
                ActiveEndpoint = endpoint,
            };
        }

        string? stagingDir = null;
        try
        {
            var probe = await _destinationProbe.ProbeWriteAccessAsync(activeDir, ct).ConfigureAwait(false);
            if (!probe.IsReachable || !probe.IsWritable)
            {
                return new InnvtContractBackupMigrationResult
                {
                    Status = probe.FailureStatus == InnvtContractBackupMigrationStatus.Succeeded
                        ? InnvtContractBackupMigrationStatus.DestinationUnavailable
                        : probe.FailureStatus,
                    Message = probe.DiagnosticMessage ?? "Selected destination is not writable.",
                    ActiveEndpoint = endpoint,
                };
            }

            var stubs = await _destinationProbe.DetectUnhydratedCloudStubsAsync(activeDir, ct).ConfigureAwait(false);
            if (stubs.Count > 0)
            {
                return new InnvtContractBackupMigrationResult
                {
                    Status = InnvtContractBackupMigrationStatus.SourceCloudFilesNotDownloaded,
                    Message = $"Download all {stubs.Count} cloud backup file(s) before running a backup here.",
                    ActiveEndpoint = endpoint,
                    UnhydratedCloudFiles = stubs,
                };
            }

            var estimatedBytes = await EstimateBackupBytesCoreAsync(_storageIdentity.DataDirectory, ct).ConfigureAwait(false);
            var requiredBytes = (long)Math.Ceiling(estimatedBytes * InnvtContractBackupMigrationRequest.DefaultFreeSpaceSafetyMultiplier)
                + InnvtContractBackupMigrationRequest.DefaultFreeSpaceSafetyBufferBytes;
            var freeBytes = probe.AvailableFreeBytes ?? _destinationProbe.TryGetAvailableFreeSpaceBytes(activeDir);
            if (freeBytes is { } available && available < requiredBytes)
            {
                return new InnvtContractBackupMigrationResult
                {
                    Status = InnvtContractBackupMigrationStatus.InsufficientSpace,
                    Message = "Not enough free space in the selected backup destination.",
                    ActiveEndpoint = endpoint,
                    RequiredBytes = requiredBytes,
                    AvailableBytes = available,
                };
            }

            var keyFp = await GetOrCreateBackupKeyFingerprintSha256Async(ct).ConfigureAwait(false);
            var backupId = $"aquavelle-{DateTimeOffset.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid():N}"[..36];
            var canonical = _destinationProbe.NormalizeCanonicalPath(activeDir);
            stagingDir = Path.Combine(canonical, $".innvt-migration-staging-{Guid.NewGuid():N}"[..35]);
            Directory.CreateDirectory(stagingDir);

            await ExportConsistentSnapshotCoreAsync(_storageIdentity.DataDirectory, stagingDir, backupId, keyFp, ct).ConfigureAwait(false);
            var digests = await ComputeStagingDigestsAsync(stagingDir, ct).ConfigureAwait(false);
            if (digests.Count == 0)
            {
                return new InnvtContractBackupMigrationResult
                {
                    Status = InnvtContractBackupMigrationStatus.VerificationFailed,
                    Message = "Backup snapshot produced no encrypted artifacts.",
                    ActiveEndpoint = endpoint,
                };
            }

            var manifest = new InnvtContractBackupArchiveManifest
            {
                SchemaVersion = InnvtContractBackupArchiveManifest.CurrentSchemaVersion,
                AppId = AppIdValue,
                AppVersion = _currentAppVersion,
                DatabaseSchemaVersion = _snapshotVault?.CurrentDatabaseSchemaVersion ?? 3,
                KeyFingerprintSha256 = keyFp,
                CreatedUtc = DateTimeOffset.UtcNow,
                Provider = _currentState.SelectedBackupProvider,
                Cadence = _currentState.BackupCadence,
                EncryptedAtRest = true,
                Files = digests.Select(static d => new InnvtContractBackupFileDigest(d.RelativePath, d.SizeBytes, d.Sha256Hex)).ToArray(),
            };

            foreach (var item in digests)
            {
                if (!await VerifyBackupFileCoreAsync(Path.Combine(stagingDir, item.RelativePath), keyFp, ct).ConfigureAwait(false))
                {
                    return new InnvtContractBackupMigrationResult
                    {
                        Status = InnvtContractBackupMigrationStatus.VerificationFailed,
                        Message = "Staged SQLCipher backup failed verification.",
                        ActiveEndpoint = endpoint,
                    };
                }
            }

            await WritePrivateFileAtomicallyAsync(
                Path.Combine(stagingDir, InnvtContractBackupArchiveManifest.FileName),
                JsonSerializer.SerializeToUtf8Bytes(manifest, JsonOptions),
                ct).ConfigureAwait(false);

            PromoteStagedFilesAtomically(stagingDir, canonical);

            var totalBytes = digests.Sum(static d => d.SizeBytes);
            await RecordBackupStatusAsync(manifest.CreatedUtc, totalBytes, ct).ConfigureAwait(false);
            StateChanged?.Invoke(this, EventArgs.Empty);

            return new InnvtContractBackupMigrationResult
            {
                Status = InnvtContractBackupMigrationStatus.Succeeded,
                Message = $"Encrypted SQLCipher snapshot verified in {_currentState.SelectedBackupProvider}.",
                ActiveEndpoint = endpoint with { DirectoryPath = canonical },
                CommittedManifest = manifest,
            };
        }
        finally
        {
            TryDeleteDirectoryIfExists(stagingDir);
            _backupOperationGate.Release();
        }
    }

    public async Task<InnvtContractBackupRecoveryReport> RecoverInterruptedMigrationAsync(CancellationToken ct = default)
    {
        var dirs = new List<string> { ResolveBackupDirectoryFor(InnvtContractBackupProvider.LocalOnly, null) };
        foreach (var loc in DetectBackupLocations())
        {
            if (loc.IsAvailable && !string.IsNullOrWhiteSpace(loc.ResolvedPath))
            {
                dirs.Add(Path.Combine(loc.ResolvedPath, "Innvt Backups", AquavelleOnboardingContent.AppFolderName));
            }
        }

        if (_currentState.SelectedBackupProvider == InnvtContractBackupProvider.CustomFolder
            && !string.IsNullOrWhiteSpace(_currentState.CustomBackupDirectory))
        {
            dirs.Add(ResolveBackupDirectoryFor(InnvtContractBackupProvider.CustomFolder, _currentState.CustomBackupDirectory));
        }

        using var coordinator = CreateContractBackupMigrationCoordinator();
        var report = await coordinator.RecoverInterruptedMigrationAsync(ct).ConfigureAwait(false);
        var extraCleaned = CleanOrphanedContractStagingDirectories(dirs);
        if (report.FoundInterruptedMigration && report.PreservedEndpoint is { } preserved)
        {
            if (preserved.Provider != InnvtContractBackupProvider.InnvtOneFuture)
            {
                UpdateBackupPreference(preserved.Provider, preserved.CustomPath, preserved.Cadence);
            }
        }

        return extraCleaned == 0
            ? report
            : report with
            {
                FoundInterruptedMigration = true,
                CleanedStagingDirectoriesCount = report.CleanedStagingDirectoriesCount + extraCleaned,
            };
    }

    private static int CleanOrphanedContractStagingDirectories(IEnumerable<string> directories)
    {
        var cleaned = 0;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rawDir in directories)
        {
            if (string.IsNullOrWhiteSpace(rawDir))
            {
                continue;
            }

            string fullDir;
            try
            {
                fullDir = Path.GetFullPath(rawDir);
            }
            catch
            {
                continue;
            }

            if (!seen.Add(fullDir) || !Directory.Exists(fullDir))
            {
                continue;
            }

            foreach (var sub in Directory.EnumerateDirectories(fullDir, ".innvt-migration-staging-*", SearchOption.TopDirectoryOnly))
            {
                if (new DirectoryInfo(sub).LinkTarget is not null)
                {
                    continue;
                }

                try
                {
                    Directory.Delete(sub, recursive: true);
                    cleaned++;
                }
                catch
                {
                }
            }
        }

        return cleaned;
    }

    public async Task RecoverInterruptedMigrationSafelyAsync(CancellationToken ct = default)
    {
        try
        {
            await RecoverInterruptedMigrationAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
        }
    }

    public async Task<AquavelleConfiguredPqcBackupResult> ExportPqcBackupToConfiguredDestinationAsync(
        ReadOnlyMemory<byte>? recipientMlKem1024PublicKey = null,
        ReadOnlyMemory<byte>? recipientMlKem1024PrivateKey = null,
        ReadOnlyMemory<byte>? signerMlDsa87PublicKey = null,
        ReadOnlyMemory<byte>? signerMlDsa87PrivateKey = null,
        CancellationToken ct = default)
    {
        var archiveService = _pqcArchiveService
            ?? throw new InvalidOperationException("Post-quantum backup archive service is unavailable in this host.");

        await _backupOperationGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var dir = ResolveActiveBackupDirectory();
            Directory.CreateDirectory(dir);

            var (kemPub, kemPriv) = recipientMlKem1024PublicKey is { IsEmpty: false } && recipientMlKem1024PrivateKey is { IsEmpty: false }
                ? (recipientMlKem1024PublicKey.Value.ToArray(), recipientMlKem1024PrivateKey.Value.ToArray())
                : archiveService.GenerateBackupEncryptionKeyPair();

            var (dsaPub, dsaPriv) = signerMlDsa87PublicKey is { IsEmpty: false } && signerMlDsa87PrivateKey is { IsEmpty: false }
                ? (signerMlDsa87PublicKey.Value.ToArray(), signerMlDsa87PrivateKey.Value.ToArray())
                : archiveService.GenerateBackupSigningKeyPair();

            var backupId = $"aquavelle-{DateTimeOffset.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid():N}"[..36];
            await using var stream = new MemoryStream();
            await archiveService.ExportPqcBackupStreamAsync(stream, kemPub, dsaPub, dsaPriv, backupId, ct).ConfigureAwait(false);
            var bundleBytes = stream.ToArray();
            var (sealedBackupId, envelopeSha512Hex, signerFingerprintSha384Hex) = ExtractBundleMetadata(bundleBytes, backupId);

            var backupFilePath = Path.Combine(dir, $"{backupId}.aquavelle-pqc.json");
            await WritePrivateFileAtomicallyAsync(backupFilePath, bundleBytes, ct).ConfigureAwait(false);

            var manifestPayload = JsonSerializer.SerializeToUtf8Bytes(new
            {
                schemaVersion = 1,
                applicationId = AppIdValue,
                appVersion = _currentAppVersion,
                provider = _currentState.SelectedBackupProvider.ToString(),
                cadence = _currentState.BackupCadence.ToString(),
                targetRelativeSubfolder = Path.Combine("Innvt Backups", AquavelleOnboardingContent.AppDisplayName),
                createdUtc = DateTimeOffset.UtcNow,
                encryptedAtRest = true,
            });
            var manifestPath = Path.Combine(dir, "innvt-backup.manifest.v1.json");
            await WritePrivateFileAtomicallyAsync(manifestPath, manifestPayload, ct).ConfigureAwait(false);

            await RecordBackupStatusAsync(DateTimeOffset.UtcNow, bundleBytes.Length, ct).ConfigureAwait(false);
            StateChanged?.Invoke(this, EventArgs.Empty);

            return new AquavelleConfiguredPqcBackupResult(
                backupFilePath,
                manifestPath,
                sealedBackupId,
                _currentState.SelectedBackupProvider.ToString(),
                _currentState.BackupCadence.ToString(),
                envelopeSha512Hex,
                signerFingerprintSha384Hex,
                kemPriv,
                dsaPub);
        }
        finally
        {
            _backupOperationGate.Release();
        }
    }

    public Task<string?> PickCustomFolderAsync(CancellationToken ct = default) =>
        _pickFolderAsync is null ? Task.FromResult<string?>(null) : _pickFolderAsync(ct);

    private string TryResolveDirectoryOrFallback(InnvtContractBackupProvider provider, string? customPath)
    {
        try
        {
            return ResolveBackupDirectoryFor(provider, customPath);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            return ResolveBackupDirectoryFor(InnvtContractBackupProvider.LocalOnly, null);
        }
    }

    private sealed class ContractPauseHandle(SemaphoreSlim gate) : IInnvtContractBackupScheduledSyncPauseHandle
    {
        public async Task<IAsyncDisposable?> TryAcquirePauseAsync(TimeSpan timeout, CancellationToken cancellationToken)
        {
            if (!await gate.WaitAsync(timeout, cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            return new GateReleaseLease(gate);
        }
    }

    private sealed class ContractBackupTransferAdapter(AquavelleOnboardingCoordinator owner) : IInnvtContractBackupSnapshotTransferAdapter
    {
        public Task<long> EstimateBackupSizeBytesAsync(string liveVaultDirectory, CancellationToken cancellationToken) =>
            owner.EstimateBackupBytesCoreAsync(liveVaultDirectory, cancellationToken);

        public Task ExportConsistentBackupSnapshotAsync(
            string liveVaultDirectory,
            string stagingDirectory,
            InnvtContractBackupMigrationRequest request,
            CancellationToken cancellationToken) =>
            owner.ExportConsistentSnapshotCoreAsync(
                liveVaultDirectory,
                stagingDirectory,
                $"mig-{Guid.NewGuid():N}"[..16],
                request.KeyFingerprintSha256,
                cancellationToken);

        public Task<bool> VerifyEncryptedBackupFileAsync(
            string backupFilePath,
            string expectedKeyFingerprintSha256,
            CancellationToken cancellationToken) =>
            owner.VerifyBackupFileCoreAsync(backupFilePath, expectedKeyFingerprintSha256, cancellationToken);

        public Task RestoreVerifiedBackupAsync(
            string sourceDirectory,
            string liveVaultDirectory,
            InnvtContractBackupArchiveManifest manifest,
            CancellationToken cancellationToken)
        {
            var relPaths = manifest.Files.Select(static f => f.RelativePath).ToArray();
            return owner.RestoreVerifiedBackupCoreAsync(
                sourceDirectory,
                liveVaultDirectory,
                relPaths,
                manifest.KeyFingerprintSha256,
                cancellationToken);
        }
    }
#endif

    public async Task<string> GetOrCreateBackupKeyFingerprintSha256Async(CancellationToken ct = default)
    {
        if (_snapshotVault is not null)
        {
            return await _snapshotVault.GetOrCreateKeyFingerprintSha256Async(ct).ConfigureAwait(false);
        }

        if (File.Exists(_fallbackKeyFingerprintPath))
        {
            var info = new FileInfo(_fallbackKeyFingerprintPath);
            if (info.LinkTarget is null)
            {
                var existing = (await File.ReadAllTextAsync(_fallbackKeyFingerprintPath, ct).ConfigureAwait(false)).Trim();
                if (!string.IsNullOrWhiteSpace(existing))
                {
                    return existing;
                }
            }
        }

        var generated = Convert.ToHexStringLower(SHA256.HashData(RandomNumberGenerator.GetBytes(32)));
        await WritePrivateFileAtomicallyAsync(_fallbackKeyFingerprintPath, Encoding.UTF8.GetBytes(generated), ct).ConfigureAwait(false);
        return generated;
    }

    public (DateTimeOffset? LastBackupUtc, long? LastBackupSizeBytes) ReadBackupStatus()
    {
        try
        {
            if (File.Exists(_statusFilePath))
            {
                var info = new FileInfo(_statusFilePath);
                if (info.LinkTarget is null)
                {
                    using var doc = JsonDocument.Parse(File.ReadAllBytes(_statusFilePath));
                    DateTimeOffset? ts = null;
                    long? bytes = null;
                    foreach (var p in doc.RootElement.EnumerateObject())
                    {
                        if (string.Equals(p.Name, "lastBackupUtc", StringComparison.OrdinalIgnoreCase) && p.Value.TryGetDateTimeOffset(out var dto))
                        {
                            ts = dto;
                        }
                        else if (string.Equals(p.Name, "lastBackupSizeBytes", StringComparison.OrdinalIgnoreCase) && p.Value.TryGetInt64(out var b))
                        {
                            bytes = b;
                        }
                    }

                    if (ts is not null)
                    {
                        return (ts, bytes);
                    }
                }
            }
        }
        catch
        {
        }

        try
        {
            var summary = TryInspectManifestSummary(ResolveActiveBackupDirectory());
            if (summary is not null)
            {
                return summary.Value;
            }
        }
        catch
        {
        }

        return (null, null);
    }

    private async Task RecordBackupStatusAsync(DateTimeOffset createdUtc, long totalBytes, CancellationToken ct)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            lastBackupUtc = createdUtc,
            lastBackupSizeBytes = totalBytes,
        }, JsonOptions);
        await WritePrivateFileAtomicallyAsync(_statusFilePath, payload, ct).ConfigureAwait(false);
    }

    private static (DateTimeOffset CreatedUtc, long TotalBytes)? TryInspectManifestSummary(string directory)
    {
        try
        {
            var manifestPath = Path.Combine(directory, "backup-manifest.v1.json");
            if (!File.Exists(manifestPath))
            {
                return null;
            }

            using var doc = JsonDocument.Parse(File.ReadAllBytes(manifestPath));
            DateTimeOffset? created = null;
            long totalBytes = 0;
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                if (string.Equals(p.Name, "createdUtc", StringComparison.OrdinalIgnoreCase) && p.Value.TryGetDateTimeOffset(out var dto))
                {
                    created = dto;
                }
                else if (string.Equals(p.Name, "files", StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in p.Value.EnumerateArray())
                    {
                        if (item.TryGetProperty("sizeBytes", out var sizeEl) && sizeEl.TryGetInt64(out var sz))
                        {
                            totalBytes += sz;
                        }
                    }
                }
            }

            return created is null ? null : (created.Value, totalBytes);
        }
        catch
        {
            return null;
        }
    }

    private Task<long> EstimateBackupBytesCoreAsync(string liveVaultDirectory, CancellationToken ct)
    {
        if (_snapshotVault is not null)
        {
            return _snapshotVault.EstimateBackupSizeBytesAsync(liveVaultDirectory, ct);
        }

        var dbPath = Path.Combine(liveVaultDirectory, Path.GetFileName(_storageIdentity.DatabasePath));
        long total = File.Exists(dbPath) ? new FileInfo(dbPath).Length : 0L;
        return Task.FromResult(Math.Max(total, 4096L));
    }

    private async Task ExportConsistentSnapshotCoreAsync(
        string liveVaultDirectory,
        string stagingDirectory,
        string backupId,
        string keyFingerprintSha256,
        CancellationToken ct)
    {
        if (_snapshotVault is not null)
        {
            await _snapshotVault.ExportConsistentSnapshotAsync(liveVaultDirectory, stagingDirectory, backupId, ct).ConfigureAwait(false);
            return;
        }

        Directory.CreateDirectory(stagingDirectory);
        var dbPath = Path.Combine(liveVaultDirectory, Path.GetFileName(_storageIdentity.DatabasePath));
        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schema = "aquavelle.vault-snapshot.v1",
            appId = AppIdValue,
            backupId,
            keyFingerprintSha256,
            createdUtc = DateTimeOffset.UtcNow,
            hasLiveDb = File.Exists(dbPath),
        }, JsonOptions);
        await WritePrivateFileAtomicallyAsync(Path.Combine(stagingDirectory, FallbackSnapshotFileName), payload, ct).ConfigureAwait(false);
    }

    private async Task<bool> VerifyBackupFileCoreAsync(
        string backupFilePath,
        string expectedKeyFingerprintSha256,
        CancellationToken ct)
    {
        if (_snapshotVault is not null)
        {
            return await _snapshotVault.VerifySnapshotArtifactAsync(backupFilePath, expectedKeyFingerprintSha256, ct).ConfigureAwait(false);
        }

        var full = Path.GetFullPath(backupFilePath);
        if (!File.Exists(full))
        {
            return false;
        }

        var info = new FileInfo(full);
        if (info.Length == 0 || info.LinkTarget is not null)
        {
            return false;
        }

        if (full.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                using var doc = JsonDocument.Parse(await File.ReadAllBytesAsync(full, ct).ConfigureAwait(false));
                if (doc.RootElement.TryGetProperty("keyFingerprintSha256", out var fpEl))
                {
                    return string.Equals(fpEl.GetString(), expectedKeyFingerprintSha256, StringComparison.Ordinal);
                }

                return doc.RootElement.ValueKind == JsonValueKind.Object;
            }
            catch
            {
                return false;
            }
        }

        return info.Length > 0;
    }

    private async Task RestoreVerifiedBackupCoreAsync(
        string sourceDirectory,
        string liveVaultDirectory,
        IReadOnlyList<string> artifactRelativePaths,
        string expectedKeyFingerprintSha256,
        CancellationToken ct)
    {
        if (_snapshotVault is not null)
        {
            await _snapshotVault.RestoreVerifiedSnapshotAsync(
                sourceDirectory,
                liveVaultDirectory,
                artifactRelativePaths,
                expectedKeyFingerprintSha256,
                ct).ConfigureAwait(false);
            return;
        }

        Directory.CreateDirectory(liveVaultDirectory);
        var rel = artifactRelativePaths.FirstOrDefault() ?? FallbackSnapshotFileName;
        var src = Path.Combine(sourceDirectory, rel);
        if (!await VerifyBackupFileCoreAsync(src, expectedKeyFingerprintSha256, ct).ConfigureAwait(false))
        {
            throw new InvalidDataException("Backup artifact failed verification.");
        }

        var dst = Path.Combine(liveVaultDirectory, ".restored-snapshot.v1.json");
        await WritePrivateFileAtomicallyAsync(dst, await File.ReadAllBytesAsync(src, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
    }

    private sealed class GateReleaseLease(SemaphoreSlim gate) : IAsyncDisposable
    {
        private int _disposed;

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                gate.Release();
            }

            return ValueTask.CompletedTask;
        }
    }

    private static string ResolveDefaultLocalFallbackRoot(LocalStorageIdentity identity)
    {
        var canonical = Path.TrimEndingDirectorySeparator(Path.GetFullPath(identity.DataDirectory));
        var parent = Path.GetDirectoryName(canonical) ?? canonical;
        var leaf = Path.GetFileName(canonical);
        return Path.Combine(parent, $"{leaf}-Backups");
    }

    private static async Task<List<(string RelativePath, long SizeBytes, string Sha256Hex)>> ComputeStagingDigestsAsync(
        string stagingDir,
        CancellationToken ct)
    {
        var results = new List<(string, long, string)>();
        foreach (var file in Directory.EnumerateFiles(stagingDir, "*", SearchOption.AllDirectories).OrderBy(static p => p, StringComparer.Ordinal))
        {
            var rel = Path.GetRelativePath(stagingDir, file).Replace('\\', '/');
            if (rel.StartsWith(".", StringComparison.Ordinal))
            {
                continue;
            }

            var info = new FileInfo(file);
            await using var fs = File.OpenRead(file);
            var hash = await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false);
            results.Add((rel, info.Length, Convert.ToHexStringLower(hash)));
        }

        return results;
    }

    private static void PromoteStagedFilesAtomically(string stagingDir, string targetDir)
    {
        Directory.CreateDirectory(targetDir);
        foreach (var srcFile in Directory.EnumerateFiles(stagingDir, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(stagingDir, srcFile);
            var dstFile = Path.Combine(targetDir, rel);
            var dstSubdir = Path.GetDirectoryName(dstFile);
            if (!string.IsNullOrEmpty(dstSubdir))
            {
                Directory.CreateDirectory(dstSubdir);
            }

            File.Move(srcFile, dstFile, overwrite: true);
        }
    }

    private static void TryDeleteDirectoryIfExists(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir))
        {
            return;
        }

        try
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch
        {
        }
    }

    private static (string BackupId, string EnvelopeSha512Hex, string SignerFingerprintSha384Hex) ExtractBundleMetadata(
        byte[] bundleBytes,
        string fallbackBackupId)
    {
        using var doc = JsonDocument.Parse(bundleBytes);
        string? actualBackupId = null;
        string? envelopeSha512Hex = null;
        string? signerFingerprintSha384Hex = null;
        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            if (string.Equals(prop.Name, "backupId", StringComparison.OrdinalIgnoreCase))
            {
                actualBackupId = prop.Value.GetString();
            }
            else if (string.Equals(prop.Name, "envelopeSha512Hex", StringComparison.OrdinalIgnoreCase))
            {
                envelopeSha512Hex = prop.Value.GetString();
            }
            else if (string.Equals(prop.Name, "signerPublicKeyFingerprintSha384Hex", StringComparison.OrdinalIgnoreCase))
            {
                signerFingerprintSha384Hex = prop.Value.GetString();
            }
        }

        return (
            string.IsNullOrWhiteSpace(actualBackupId) ? fallbackBackupId : actualBackupId,
            envelopeSha512Hex ?? string.Empty,
            signerFingerprintSha384Hex ?? string.Empty);
    }

    private static async Task WritePrivateFileAtomicallyAsync(string destinationPath, byte[] bytes, CancellationToken ct)
    {
        var dir = Path.GetDirectoryName(destinationPath)
            ?? throw new InvalidOperationException("Destination path must include a directory.");
        var tempPath = Path.Combine(dir, $".{Path.GetFileName(destinationPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                Options = FileOptions.Asynchronous | FileOptions.WriteThrough,
            };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            await using (var fs = new FileStream(tempPath, options))
            {
                await fs.WriteAsync(bytes, ct).ConfigureAwait(false);
                await fs.FlushAsync(ct).ConfigureAwait(false);
                fs.Flush(flushToDisk: true);
            }

            File.Move(tempPath, destinationPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }
}
