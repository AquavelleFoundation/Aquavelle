// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 Aquavelle contributors.

using System.Globalization;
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
/// Cross-platform Aquavelle coordinator unifying the Wave 33 three-state startup gate
/// (<c>FirstRun -> UpdateWhatsNew -> Ready</c>), Settings re-entry, and Phase 2 CNSA 2.0 PQC encrypted backups.
/// </summary>
public sealed class AquavelleOnboardingCoordinator
{
    private readonly LocalStorageIdentity _storageIdentity;
    private readonly string _localFallbackRoot;
    private readonly IPqcWorkspaceArchiveService? _pqcArchiveService;
    private readonly Func<CancellationToken, Task<string?>>? _pickFolderAsync;
    private readonly string _currentAppVersion;
    private readonly string _requiredTermsVersion;

#if !INNVT_FRAMEWORK_OPENSOURCE
    private readonly IInnvtOnboardingGate _gate;
    private readonly InnvtBackupLocationResolver _locationResolver;
    private readonly InnvtAppIdentity _appIdentity;

    public AquavelleOnboardingCoordinator(
        LocalStorageIdentity storageIdentity,
        IPqcWorkspaceArchiveService? pqcArchiveService = null,
        Func<CancellationToken, Task<string?>>? pickFolderAsync = null,
        IInnvtBackupEnvironmentProbe? backupProbe = null,
        string? localFallbackRoot = null,
        string currentAppVersion = AquavelleOnboardingContent.CurrentAppVersion,
        string requiredTermsVersion = AquavelleOnboardingContent.CurrentTermsVersion)
    {
        ArgumentNullException.ThrowIfNull(storageIdentity);
        ArgumentException.ThrowIfNullOrWhiteSpace(currentAppVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(requiredTermsVersion);

        Directory.CreateDirectory(storageIdentity.DataDirectory);
        _storageIdentity = storageIdentity;
        _localFallbackRoot = string.IsNullOrWhiteSpace(localFallbackRoot)
            ? storageIdentity.DataDirectory
            : Path.GetFullPath(localFallbackRoot);
        _pqcArchiveService = pqcArchiveService;
        _pickFolderAsync = pickFolderAsync;
        _currentAppVersion = currentAppVersion.Trim();
        _requiredTermsVersion = requiredTermsVersion.Trim();

        var store = new InnvtOnboardingStateStore(storageIdentity.DataDirectory);
        _gate = new InnvtOnboardingGate(store);
        _locationResolver = new InnvtBackupLocationResolver(backupProbe);
        _appIdentity = new InnvtAppIdentity(
            brandId: "aquavelle",
            displayName: AquavelleOnboardingContent.AppDisplayName,
            applicationId: "com.innvt.aquavelle",
            keychainService: storageIdentity.CredentialService);
    }

    public LocalStorageIdentity StorageIdentity => _storageIdentity;
    public InnvtOnboardingState CurrentState => _gate.CurrentState;
    public string CurrentAppVersion => _currentAppVersion;
    public string RequiredTermsVersion => _requiredTermsVersion;
    public bool CanBrowseCustomFolder => _pickFolderAsync is not null;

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
        return _locationResolver.ResolveBackupDirectory(
            state.BackupProvider,
            AquavelleOnboardingContent.AppFolderName,
            _localFallbackRoot,
            state.BackupCustomPath);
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

    public async Task<AquavelleConfiguredPqcBackupResult> ExportPqcBackupToConfiguredDestinationAsync(
        ReadOnlyMemory<byte>? recipientMlKem1024PublicKey = null,
        ReadOnlyMemory<byte>? recipientMlKem1024PrivateKey = null,
        ReadOnlyMemory<byte>? signerMlDsa87PublicKey = null,
        ReadOnlyMemory<byte>? signerMlDsa87PrivateKey = null,
        CancellationToken ct = default)
    {
        var archiveService = _pqcArchiveService
            ?? throw new InvalidOperationException("Post-quantum backup archive service is unavailable in this host.");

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
        await WritePrivateFileAtomicallyAsync(manifestPath, System.Text.Encoding.UTF8.GetBytes(manifestJson), ct).ConfigureAwait(false);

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
#else
    private readonly FileInnvtContractOnboardingStore _store;
    private readonly InnvtContractOnboardingGate _gate;
    private InnvtContractOnboardingState _currentState;

    public AquavelleOnboardingCoordinator(
        LocalStorageIdentity storageIdentity,
        IPqcWorkspaceArchiveService? pqcArchiveService = null,
        Func<CancellationToken, Task<string?>>? pickFolderAsync = null,
        string? localFallbackRoot = null,
        string currentAppVersion = AquavelleOnboardingContent.CurrentAppVersion,
        string requiredTermsVersion = AquavelleOnboardingContent.CurrentTermsVersion)
    {
        ArgumentNullException.ThrowIfNull(storageIdentity);
        ArgumentException.ThrowIfNullOrWhiteSpace(currentAppVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(requiredTermsVersion);

        Directory.CreateDirectory(storageIdentity.DataDirectory);
        _storageIdentity = storageIdentity;
        _localFallbackRoot = string.IsNullOrWhiteSpace(localFallbackRoot)
            ? storageIdentity.DataDirectory
            : Path.GetFullPath(localFallbackRoot);
        _pqcArchiveService = pqcArchiveService;
        _pickFolderAsync = pickFolderAsync;
        _currentAppVersion = currentAppVersion.Trim();
        _requiredTermsVersion = requiredTermsVersion.Trim();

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

    public string ResolveActiveBackupDirectory()
    {
        if (_currentState.SelectedBackupProvider == InnvtContractBackupProvider.CustomFolder)
        {
            if (string.IsNullOrWhiteSpace(_currentState.CustomBackupDirectory))
            {
                throw new InvalidOperationException("Custom folder path is required.");
            }

            return Path.Combine(_currentState.CustomBackupDirectory, AquavelleOnboardingContent.AppFolderName, "Backups");
        }

        if (_currentState.SelectedBackupProvider == InnvtContractBackupProvider.LocalOnly)
        {
            return Path.Combine(_localFallbackRoot, AquavelleOnboardingContent.AppFolderName, "Backups");
        }

        var match = DetectBackupLocations().FirstOrDefault(l => l.Provider == _currentState.SelectedBackupProvider && l.IsAvailable);
        if (match?.ResolvedPath is { Length: > 0 } cloudRoot)
        {
            return Path.Combine(cloudRoot, "Innvt Backups", AquavelleOnboardingContent.AppFolderName);
        }

        throw new InvalidOperationException($"Backup provider '{_currentState.SelectedBackupProvider}' is unavailable on this device.");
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

    public async Task<AquavelleConfiguredPqcBackupResult> ExportPqcBackupToConfiguredDestinationAsync(
        ReadOnlyMemory<byte>? recipientMlKem1024PublicKey = null,
        ReadOnlyMemory<byte>? recipientMlKem1024PrivateKey = null,
        ReadOnlyMemory<byte>? signerMlDsa87PublicKey = null,
        ReadOnlyMemory<byte>? signerMlDsa87PrivateKey = null,
        CancellationToken ct = default)
    {
        var archiveService = _pqcArchiveService
            ?? throw new InvalidOperationException("Post-quantum backup archive service is unavailable in this host.");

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
            applicationId = "com.innvt.aquavelle",
            appVersion = _currentAppVersion,
            provider = _currentState.SelectedBackupProvider.ToString(),
            cadence = _currentState.BackupCadence.ToString(),
            targetRelativeSubfolder = Path.Combine("Innvt Backups", AquavelleOnboardingContent.AppDisplayName),
            createdUtc = DateTimeOffset.UtcNow,
            encryptedAtRest = true,
        });
        var manifestPath = Path.Combine(dir, "innvt-backup.manifest.v1.json");
        await WritePrivateFileAtomicallyAsync(manifestPath, manifestPayload, ct).ConfigureAwait(false);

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

    public Task<string?> PickCustomFolderAsync(CancellationToken ct = default) =>
        _pickFolderAsync is null ? Task.FromResult<string?>(null) : _pickFolderAsync(ct);
#endif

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
