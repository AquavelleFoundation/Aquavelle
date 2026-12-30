// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.Text.Json;

namespace Aquavelle.Infrastructure.Recovery;

public enum ProfileProviderLifecycleEventKind
{
    ColdBaselineCaptured,
    SchemaMigrationCommitted,
    StoreFileMutated,
    CredentialRotated,
    CredentialIntentionallyDeleted,
    DraftKeyIntentionallyDeleted,
    UnknownRemoteEffectRecorded,
}

public sealed record ProfileRecoveryFenceEntry(
    long FenceEpoch,
    DateTimeOffset RecordedAtUtc,
    ProfileProviderLifecycleEventKind Kind,
    string LogicalTarget,
    string? VersionOrDigestMarker,
    bool PreservesUnknownRemoteEffect)
{
    public override string ToString() => "Profile recovery fence entry (private metadata only)";
}

public sealed record ProfileRecoveryFenceSnapshot(
    string Format,
    int SchemaVersion,
    ulong BindingVersion,
    string CredentialService,
    long CurrentEpoch,
    bool ColdBaselineRetained,
    int ObservedSchemaUserVersion,
    bool PortableArchiveScopePreserved,
    IReadOnlyList<ProfileRecoveryFenceEntry> Entries)
{
    public override string ToString() => "Profile recovery fence snapshot (private metadata only)";
}

/// <summary>
/// Monotonic whole-provider recovery metadata fence preserving cold baseline custody, schema migrations,
/// store file lifecycle transitions, credential rotations, intentional deletions, and unknown remote effects
/// without storing secrets or widening portable AQVBACK1 backups.
/// </summary>
public sealed class ProfileRecoveryMetadataFence
{
    public const string Format = "Aquavelle.ProfileRecoveryFence";
    public const int SchemaVersion = 1;

    private readonly object _gate = new();
    private readonly ulong _bindingVersion;
    private readonly string _credentialService;
    private readonly List<ProfileRecoveryFenceEntry> _entries = [];
    private readonly Dictionary<string, long> _latestKeyFenceEpoch = new(StringComparer.Ordinal);
    private readonly TimeProvider _timeProvider;
    private long _currentEpoch;
    private int _observedSchemaUserVersion;
    private bool _hasUnknownRemoteEffects;

    public ProfileRecoveryMetadataFence(
        ulong bindingVersion,
        string credentialService,
        int initialSchemaUserVersion,
        TimeProvider? timeProvider = null)
    {
        if (bindingVersion == 0)
            throw new ArgumentOutOfRangeException(nameof(bindingVersion), "Binding version must be positive.");
        ArgumentException.ThrowIfNullOrWhiteSpace(credentialService);
        ArgumentOutOfRangeException.ThrowIfNegative(initialSchemaUserVersion);
        RejectSecretMaterial(nameof(credentialService), credentialService);

        _bindingVersion = bindingVersion;
        _credentialService = credentialService.Trim();
        _observedSchemaUserVersion = initialSchemaUserVersion;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _currentEpoch = 1;
        _entries.Add(new ProfileRecoveryFenceEntry(
            _currentEpoch,
            _timeProvider.GetUtcNow(),
            ProfileProviderLifecycleEventKind.ColdBaselineCaptured,
            "cold-baseline",
            initialSchemaUserVersion.ToString(CultureInfo.InvariantCulture),
            PreservesUnknownRemoteEffect: false));
    }

    public bool ColdBaselineRetained => true;
    public bool PortableArchiveScopePreserved => true;

    public bool HasUnknownRemoteEffects
    {
        get { lock (_gate) return _hasUnknownRemoteEffects; }
    }

    public long CurrentEpoch
    {
        get { lock (_gate) return _currentEpoch; }
    }

    public long RecordSchemaMigrationCommitted(int fromVersion, int toVersion)
    {
        if (fromVersion < 0 || toVersion < fromVersion)
            throw new ArgumentOutOfRangeException(nameof(toVersion), "Schema migration version progression must be non-negative and monotonic.");

        lock (_gate)
        {
            var epoch = checked(++_currentEpoch);
            _observedSchemaUserVersion = toVersion;
            _entries.Add(new ProfileRecoveryFenceEntry(
                epoch,
                _timeProvider.GetUtcNow(),
                ProfileProviderLifecycleEventKind.SchemaMigrationCommitted,
                "aquavelle.db",
                $"v{fromVersion.ToString(CultureInfo.InvariantCulture)}->v{toVersion.ToString(CultureInfo.InvariantCulture)}",
                PreservesUnknownRemoteEffect: false));
            return epoch;
        }
    }

    public long RecordStoreFileTransition(string relativePath, string action, string? contentSha256 = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        if (action is not ("created" or "replaced" or "deleted"))
            throw new ArgumentException("Store file action must be created, replaced, or deleted.", nameof(action));
        RejectSecretMaterial(nameof(relativePath), relativePath);
        if (contentSha256 is not null)
        {
            if (contentSha256.Length != 64 || !contentSha256.All(IsLowerHex))
                throw new ArgumentException("Content digest marker must be lowercase 64-character SHA-256 hex.", nameof(contentSha256));
        }

        lock (_gate)
        {
            var epoch = checked(++_currentEpoch);
            var target = relativePath.Trim();
            _latestKeyFenceEpoch["file:" + target] = epoch;
            _entries.Add(new ProfileRecoveryFenceEntry(
                epoch,
                _timeProvider.GetUtcNow(),
                ProfileProviderLifecycleEventKind.StoreFileMutated,
                target,
                contentSha256 is null ? action : $"{action}:{contentSha256}",
                PreservesUnknownRemoteEffect: false));
            return epoch;
        }
    }

    public long RecordCredentialRotation(string logicalKeyName, string rotationMarker)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(logicalKeyName);
        ArgumentException.ThrowIfNullOrWhiteSpace(rotationMarker);
        RejectSecretMaterial(nameof(logicalKeyName), logicalKeyName);
        RejectSecretMaterial(nameof(rotationMarker), rotationMarker);

        lock (_gate)
        {
            var epoch = checked(++_currentEpoch);
            var key = logicalKeyName.Trim();
            _latestKeyFenceEpoch[key] = epoch;
            _entries.Add(new ProfileRecoveryFenceEntry(
                epoch,
                _timeProvider.GetUtcNow(),
                ProfileProviderLifecycleEventKind.CredentialRotated,
                key,
                rotationMarker.Trim(),
                PreservesUnknownRemoteEffect: false));
            return epoch;
        }
    }

    public long RecordIntentionalSignOutOrDeletion(string logicalKeyName, bool isDraftKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(logicalKeyName);
        RejectSecretMaterial(nameof(logicalKeyName), logicalKeyName);

        lock (_gate)
        {
            var epoch = checked(++_currentEpoch);
            var key = logicalKeyName.Trim();
            _latestKeyFenceEpoch[key] = epoch;
            _entries.Add(new ProfileRecoveryFenceEntry(
                epoch,
                _timeProvider.GetUtcNow(),
                isDraftKey
                    ? ProfileProviderLifecycleEventKind.DraftKeyIntentionallyDeleted
                    : ProfileProviderLifecycleEventKind.CredentialIntentionallyDeleted,
                key,
                "intentionally-deleted",
                PreservesUnknownRemoteEffect: false));
            return epoch;
        }
    }

    public long RecordUnknownRemoteEffect(string logicalOperation, string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(logicalOperation);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        RejectSecretMaterial(nameof(logicalOperation), logicalOperation);
        RejectSecretMaterial(nameof(reason), reason);

        lock (_gate)
        {
            var epoch = checked(++_currentEpoch);
            _hasUnknownRemoteEffects = true;
            _entries.Add(new ProfileRecoveryFenceEntry(
                epoch,
                _timeProvider.GetUtcNow(),
                ProfileProviderLifecycleEventKind.UnknownRemoteEffectRecorded,
                logicalOperation.Trim(),
                reason.Trim(),
                PreservesUnknownRemoteEffect: true));
            return epoch;
        }
    }

    public bool CanApplyMetadataForKey(string logicalKeyName, long candidateEpoch)
    {
        if (string.IsNullOrWhiteSpace(logicalKeyName) || candidateEpoch < 1)
            return false;

        lock (_gate)
        {
            if (_latestKeyFenceEpoch.TryGetValue(logicalKeyName.Trim(), out var fencedAt))
                return candidateEpoch > fencedAt;
            return candidateEpoch >= 1;
        }
    }

    public ProfileRecoveryFenceSnapshot CaptureSnapshot()
    {
        lock (_gate)
        {
            return new ProfileRecoveryFenceSnapshot(
                Format,
                SchemaVersion,
                _bindingVersion,
                _credentialService,
                _currentEpoch,
                ColdBaselineRetained: true,
                _observedSchemaUserVersion,
                PortableArchiveScopePreserved: true,
                _entries.ToArray());
        }
    }

    public static string Serialize(ProfileRecoveryFenceSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ValidateSnapshot(snapshot);
        return JsonSerializer.Serialize(snapshot, WorkspaceArchiveJsonContext.Default.ProfileRecoveryFenceSnapshot);
    }

    public static ProfileRecoveryFenceSnapshot Deserialize(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        var snapshot = JsonSerializer.Deserialize(json, WorkspaceArchiveJsonContext.Default.ProfileRecoveryFenceSnapshot)
            ?? throw new InvalidDataException("Invalid profile recovery fence snapshot.");
        ValidateSnapshot(snapshot);
        return snapshot;
    }

    private static void ValidateSnapshot(ProfileRecoveryFenceSnapshot snapshot)
    {
        if (snapshot.Format != Format || snapshot.SchemaVersion != SchemaVersion
            || snapshot.BindingVersion == 0 || string.IsNullOrWhiteSpace(snapshot.CredentialService)
            || !snapshot.ColdBaselineRetained || !snapshot.PortableArchiveScopePreserved
            || snapshot.CurrentEpoch < 1 || snapshot.Entries is null || snapshot.Entries.Count == 0)
        {
            throw new InvalidDataException("Profile recovery fence metadata failed schema or invariant validation.");
        }

        RejectSecretMaterial(nameof(snapshot.CredentialService), snapshot.CredentialService);
        long previousEpoch = 0;
        foreach (var entry in snapshot.Entries)
        {
            if (entry.FenceEpoch <= previousEpoch || entry.FenceEpoch > snapshot.CurrentEpoch
                || string.IsNullOrWhiteSpace(entry.LogicalTarget))
            {
                throw new InvalidDataException("Profile recovery fence epochs must remain strictly monotonic and non-empty.");
            }
            previousEpoch = entry.FenceEpoch;
            RejectSecretMaterial(nameof(entry.LogicalTarget), entry.LogicalTarget);
            if (entry.VersionOrDigestMarker is not null)
                RejectSecretMaterial(nameof(entry.VersionOrDigestMarker), entry.VersionOrDigestMarker);
        }
    }

    private static void RejectSecretMaterial(string paramName, string value)
    {
        if (value.Contains('\0', StringComparison.Ordinal))
            throw new ArgumentException("Recovery metadata cannot contain null characters.", paramName);
        if (value.Contains("access_token", StringComparison.OrdinalIgnoreCase)
            || value.Contains("refresh_token", StringComparison.OrdinalIgnoreCase)
            || value.Contains("Bearer ", StringComparison.OrdinalIgnoreCase)
            || value.Contains("-----BEGIN", StringComparison.Ordinal)
            || value.Contains("password=", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Secret credentials and token payloads cannot enter recovery fence metadata.", paramName);
        }
        if (value.Length > 256)
            throw new ArgumentException("Recovery fence metadata marker exceeds bounded length.", paramName);
    }

    private static bool IsLowerHex(char ch) => ch is (>= '0' and <= '9') or (>= 'a' and <= 'f');
}
