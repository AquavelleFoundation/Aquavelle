// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Aquavelle.Application.Interfaces.Platform;
using Aquavelle.Application.Services;
using Aquavelle.Infrastructure.Identity;
using Innvt.Framework.Abstractions.Lifecycle;
using Innvt.Framework.Abstractions.Security;
using Innvt.Framework.Abstractions.Transport;
using Innvt.Framework.Platform.Desktop.Storage.Darwin;
using Innvt.Framework.Profile.Desktop.Security;

namespace Aquavelle.Platform.Desktop.Services;

internal enum MacSecureStorageCustodyMode
{
    LocalEnvelope0600,
    DataProtectionKeychain,
    LegacyKeychainOptIn
}

internal readonly record struct MacCodeSignatureInfo(
    bool IsAdhoc,
    string? TeamIdentifier,
    string? SigningIdentifier,
    bool HasDataProtectionEntitlement);

internal sealed class MacKeychainAccessDeniedException(int status, string message)
    : InvalidOperationException(message)
{
    internal int Status { get; } = status;
}

internal sealed class MacKeychainBackend(
    Func<string, string, bool, string?> read,
    Action<string, string, string, bool> write,
    Func<string, string, bool, bool> remove,
    Func<string, bool, IReadOnlyList<string>> listAccounts,
    Action ensureLegacySearchList)
{
    internal static readonly MacKeychainBackend Live = new(
        static (service, account, useDataProtection) => MacKeychain.Read(service, account, useDataProtection),
        static (service, account, value, useDataProtection) => MacKeychain.Write(service, account, value, useDataProtection),
        static (service, account, useDataProtection) => MacKeychain.Remove(service, account, useDataProtection),
        static (service, useDataProtection) => MacKeychain.ListAccountsForServiceNonInteractive(service, useDataProtection),
        static () => MacKeychain.EnsureNonInteractiveSearchList());

    internal string? Read(string service, string account, bool useDataProtectionKeychain) =>
        read(service, account, useDataProtectionKeychain);

    internal void Write(string service, string account, string value, bool useDataProtectionKeychain) =>
        write(service, account, value, useDataProtectionKeychain);

    internal bool Remove(string service, string account, bool useDataProtectionKeychain) =>
        remove(service, account, useDataProtectionKeychain);

    internal IReadOnlyList<string> ListAccounts(string service, bool useDataProtectionKeychain) =>
        listAccounts(service, useDataProtectionKeychain);

    internal void EnsureLegacySearchList() => ensureLegacySearchList();
}

/// <summary>Cloud credentials only: macOS Keychain or 0600 ad-hoc local envelope, Windows DPAPI, or Linux Secret Service.</summary>
public sealed class DesktopSecureStorageService :
    Aquavelle.Application.Interfaces.Platform.ISecureStorageService,
    IAsyncDisposable,
    IOriginalContinuingProtectedProviderMutationScope,
    IOriginalProtectedProviderMutationScope
{
    internal const string CloudSessionKeyPrefix = "cloud-session.v1.";
    internal const string CloudDraftKeyPrefix = "cloud-drafts.v1.";
    internal const string LowercaseHexAlphabet = "0123456789abcdef";
    internal const string UppercaseHexAlphabet = "0123456789ABCDEF";
    private const int KeychainTokenHexLength = 64;

    private readonly LocalStorageIdentity storage;
    private readonly MacSecureStorageCustodyMode? _macCustodyModeOverride;
    private readonly MacKeychainBackend _macBackend;
    private readonly IInnvtSecureStorageController? _sharedStorage;
    private readonly Dictionary<string, string> _memoryCache = new(StringComparer.Ordinal);
    private int _keychainDeniedStatus;

    public DesktopSecureStorageService(LocalStorageIdentity storage)
    {
        ArgumentNullException.ThrowIfNull(storage);
        this.storage = storage;
        _macCustodyModeOverride = null;
        _macBackend = MacKeychainBackend.Live;
        if (!OperatingSystem.IsMacOS()
            || ResolveCustodyMode(MacKeychain.CurrentProcessSignature) != MacSecureStorageCustodyMode.LegacyKeychainOptIn)
        {
            _sharedStorage = InnvtSecureStorage.Create(CreateSharedOptions(storage));
        }
    }

    internal DesktopSecureStorageService(
        LocalStorageIdentity storage,
        MacSecureStorageCustodyMode? macCustodyModeOverride,
        MacKeychainBackend? macBackend = null)
    {
        ArgumentNullException.ThrowIfNull(storage);
        this.storage = storage;
        _macCustodyModeOverride = macCustodyModeOverride;
        _macBackend = macBackend ?? MacKeychainBackend.Live;
    }

    internal DesktopSecureStorageService(
        LocalStorageIdentity storage,
        IInnvtSecureStorageController sharedStorage)
    {
        ArgumentNullException.ThrowIfNull(storage);
        ArgumentNullException.ThrowIfNull(sharedStorage);
        this.storage = storage;
        _macCustodyModeOverride = null;
        _macBackend = MacKeychainBackend.Live;
        _sharedStorage = sharedStorage;
    }

    private string Service => storage.CredentialService;
    internal string CredentialService => storage.CredentialService;
    internal IInnvtSecureStorageController? SharedStorage => _sharedStorage;
    internal void NotifyShuttingDown() => _sharedStorage?.NotifyShuttingDown();
    internal bool IsKeychainAccessDenied =>
        Volatile.Read(ref _keychainDeniedStatus) != 0 || (_sharedStorage?.HasUserDeniedKeychain ?? false);
    internal int KeychainDeniedStatus => Volatile.Read(ref _keychainDeniedStatus);

    internal static InnvtSecureStorageOptions CreateSharedOptions(LocalStorageIdentity storage)
    {
        ArgumentNullException.ThrowIfNull(storage);
        var isDevelopment = string.Equals(storage.Channel, "development", StringComparison.Ordinal);
        var applicationId = isDevelopment
            ? $"com.innvt.aquavelle.development.{storage.Profile}"
            : "com.innvt.aquavelle";
        var identity = new InnvtAppIdentity(
            brandId: "aquavelle",
            displayName: "Aquavelle",
            applicationId: applicationId,
            keychainService: storage.CredentialService);
        return new InnvtSecureStorageOptions(
            AppIdentity: identity,
            VaultDirectory: storage.CloudCredentialsDirectory);
    }

    internal MacSecureStorageCustodyMode ResolveMacCustodyMode() =>
        _macCustodyModeOverride ?? ResolveCustodyMode(MacKeychain.CurrentProcessSignature);

    internal static MacSecureStorageCustodyMode ResolveCustodyMode(MacCodeSignatureInfo info)
    {
        if (info.IsAdhoc || string.IsNullOrWhiteSpace(info.TeamIdentifier))
            return MacSecureStorageCustodyMode.LocalEnvelope0600;
        if (info.HasDataProtectionEntitlement)
            return MacSecureStorageCustodyMode.DataProtectionKeychain;
        if (IsDotNetTestHostSignature(info))
            return MacSecureStorageCustodyMode.LegacyKeychainOptIn;
        return MacSecureStorageCustodyMode.LocalEnvelope0600;
    }

    private static bool IsDotNetTestHostSignature(MacCodeSignatureInfo info) =>
        string.Equals(info.TeamIdentifier, "UBF8T346G9", StringComparison.Ordinal)
        && (string.Equals(info.SigningIdentifier, "com.microsoft.dotnet.dotnet", StringComparison.Ordinal)
            || (info.SigningIdentifier is { } signingId
                && signingId.StartsWith("dotnet-", StringComparison.Ordinal)));
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private readonly ProtectedCredentialEnvelopeWriter _envelopeWriter = new();
    private readonly ProtectedCredentialEnvelopeReader _envelopeReader = new();
    private readonly SecretServiceCommand _secretCommand = new();
    private readonly object _disposeLock = new();
    private bool _stopping;
    private bool _denyNonInteractiveReadAccess;
    private string? _boundExistingAccount;
    private Task? _disposeTask;
    private Task? _disposeGateTask;
    private Task? _secretCloseTask;
    private Exception? _secretCloseFailure;
    private Task<(int Code, string Output)>? _secretTask;
    private Task? _firstSecretFailureTask;
    private Exception? _firstSecretFailure;
    private Exception? _unboundSecretFailure;
    private Process? _unboundSecretProcess;
    private ProcessStartInfo? _unboundSecretStart;

    internal static bool IsCanonicalCloudSessionAccount(string? account) =>
        account is { Length: 17 + KeychainTokenHexLength }
        && account.StartsWith(CloudSessionKeyPrefix, StringComparison.Ordinal)
        && !account.AsSpan(17).ContainsAnyExcept(UppercaseHexAlphabet);

    internal static bool IsCanonicalCloudDraftAccount(string? account) =>
        account is { Length: 16 + KeychainTokenHexLength }
        && account.StartsWith(CloudDraftKeyPrefix, StringComparison.Ordinal)
        && !account.AsSpan(16).ContainsAnyExcept(LowercaseHexAlphabet);

    internal static bool IsCanonicalAquavelleProviderAccount(string? account) =>
        IsCanonicalCloudSessionAccount(account) || IsCanonicalCloudDraftAccount(account);

    internal void BindExistingCanonicalAccount(string canonicalAccount)
    {
        if (!IsCanonicalAquavelleProviderAccount(canonicalAccount))
            throw new ArgumentException("Only canonical Aquavelle session/draft provider accounts may be bound.", nameof(canonicalAccount));
        _boundExistingAccount = canonicalAccount;
    }

    internal void SetDenyNonInteractiveReadAccessForTest(bool deny) =>
        _denyNonInteractiveReadAccess = deny;

    internal IReadOnlyList<string> EnumerateValidatedKeychainAccountsNonInteractive()
    {
        RequireAvailable();
        IReadOnlyList<string> accounts;
        if (_sharedStorage is { } shared)
        {
            accounts = shared.ListKeysAsync().GetAwaiter().GetResult();
        }
        else
        {
            if (!OperatingSystem.IsMacOS())
                return Array.Empty<string>();
            var mode = ResolveMacCustodyMode();
            if (mode == MacSecureStorageCustodyMode.LocalEnvelope0600)
            {
                if (!Directory.Exists(storage.CloudCredentialsDirectory))
                    return Array.Empty<string>();
                accounts = Directory.GetFiles(storage.CloudCredentialsDirectory, "*.envelope")
                    .Select(static path => Path.GetFileNameWithoutExtension(path))
                    .ToArray();
            }
            else
            {
                ThrowIfMacKeychainDenied();
                var useDataProtection = mode == MacSecureStorageCustodyMode.DataProtectionKeychain;
                accounts = RunWithDenyLatch(() => _macBackend.ListAccounts(Service, useDataProtection));
            }
        }
        var unique = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var account in accounts)
        {
            if (!IsCanonicalAquavelleProviderAccount(account))
                throw new InvalidOperationException(
                    $"Refusing unsupported or non-canonical Keychain account entry on service '{Service}'.");
            if (!unique.Add(account))
                throw new InvalidOperationException(
                    $"Duplicate Keychain account entry detected on service '{Service}'.");
        }
        return unique.ToArray();
    }

    internal DarwinProtectedProviderSelection CreateContinuingWithCloudFamilySelection(
        object originalProviderOwnerFrame,
        object originalGateOwnerFrame,
        object originalGateLoan,
        SemaphoreSlim originalGate,
        string[]? exactCloudAccounts = null,
        int[]? contributionOutputSlots = null,
        DarwinProtectedProviderContinuingSelection? exactContinuingSelection = null,
        int draftRuleId = 2,
        int maximumRows = 16,
        int maximumWorks = 1,
        int maximumReaders = 1,
        int maximumSearchListEntries = 16,
        int maximumValueBytes = 65536,
        int maximumStorageMembers = 12,
        int maximumAttributeKeys = 13,
        uint attributeMask = 8191u)
    {
        ArgumentNullException.ThrowIfNull(originalProviderOwnerFrame);
        ArgumentNullException.ThrowIfNull(originalGateOwnerFrame);
        ArgumentNullException.ThrowIfNull(originalGateLoan);
        ArgumentNullException.ThrowIfNull(originalGate);

        var accounts = exactCloudAccounts ?? Array.Empty<string>();
        foreach (var account in accounts)
        {
            if (!IsCanonicalCloudSessionAccount(account))
                throw new ArgumentException(
                    "Exact cloud accounts must use canonical uppercase 'cloud-session.v1.<64-HEX>' keys (database encryption keys are excluded).",
                    nameof(exactCloudAccounts));
        }

        var continuing = exactContinuingSelection ?? new DarwinProtectedProviderContinuingSelection(
            maximumOpenChildren: 4,
            maximumConcurrentPreparations: 1,
            maximumEpochsPerChild: 4,
            maximumConsumersPerChild: 2,
            maximumWorksPerChild: 2,
            maximumReadersPerChild: 2,
            maximumLegsPerCompound: 3,
            maximumParticipantsPerCompound: 2,
            maximumCurrentTargets: 8,
            maximumStatePayloads: 8,
            maximumValueBytes: maximumValueBytes,
            maximumNameBytes: 128,
            maximumAttributeKeys: maximumAttributeKeys,
            maximumSearchListEntries: maximumSearchListEntries,
            maximumIntentBytes: 64,
            maximumCreationApplications: 1,
            maximumCreationDescriptorBytes: 64,
            maximumCreationPathBytes: 1024,
            selectedKeychainIndex: 0);

        return DarwinProtectedProviderSelection.CreateContinuingWithCloudFamily(
            originalProviderOwnerFrame: originalProviderOwnerFrame,
            originalGateOwnerFrame: originalGateOwnerFrame,
            originalGateLoan: originalGateLoan,
            originalGate: originalGate,
            originalScope: this,
            exactService: Service,
            exactCloudAccounts: accounts,
            draftAccountPrefix: CloudDraftKeyPrefix,
            draftRuleId: draftRuleId,
            draftTokenBytes: KeychainTokenHexLength,
            draftTokenAlphabet: LowercaseHexAlphabet,
            contributionOutputSlots: contributionOutputSlots ?? new[] { 11 },
            maximumRows: maximumRows,
            maximumWorks: maximumWorks,
            maximumReaders: maximumReaders,
            maximumSearchListEntries: maximumSearchListEntries,
            maximumValueBytes: maximumValueBytes,
            maximumStorageMembers: maximumStorageMembers,
            maximumAttributeKeys: maximumAttributeKeys,
            attributeMask: attributeMask,
            cloudAccountPrefix: CloudSessionKeyPrefix,
            cloudTokenBytes: KeychainTokenHexLength,
            cloudTokenAlphabet: UppercaseHexAlphabet,
            exactContinuingSelection: continuing);
    }

    internal OriginalContinuingCompoundIntent CreateOptionalProviderReadThenDomainDecodeIntent(
        object originalOwnerFrame,
        object originalOperation,
        object targetOwner,
        string targetAccount,
        OriginalCompoundParticipant providerParticipant,
        OriginalCompoundParticipant decoderParticipant,
        ReadOnlySpan<byte> intentBytes,
        OriginalContinuingTargetToken? existingToken = null,
        int maximumIntentBytes = 64,
        int maximumNameBytes = 128)
    {
        ArgumentNullException.ThrowIfNull(originalOwnerFrame);
        ArgumentNullException.ThrowIfNull(originalOperation);
        ArgumentNullException.ThrowIfNull(targetOwner);
        if (!IsCanonicalAquavelleProviderAccount(targetAccount))
            throw new ArgumentException("Optional Keychain read target must be a canonical cloud-session or cloud-drafts account.", nameof(targetAccount));

        var strictUtf8 = new UTF8Encoding(false, true);
        var targetRequest = existingToken is null
            ? new OriginalContinuingTargetRequest(
                targetOwner,
                strictUtf8.GetBytes(Service),
                strictUtf8.GetBytes(targetAccount),
                maximumNameBytes)
            : new OriginalContinuingTargetRequest(targetOwner, existingToken);

        return OriginalContinuingCompoundIntent.CreateOptionalProviderReadThenDomainDecode(
            originalOwnerFrame,
            originalOperation,
            OriginalCompoundIntentKind.PreserveCapturedFeatures,
            maximumIntentBytes,
            intentBytes,
            providerParticipant,
            decoderParticipant,
            targetRequest);
    }

    public void CheckOriginalMaintenanceCallingContext(object actualOwner, object actualProvider)
    {
        ArgumentNullException.ThrowIfNull(actualOwner);
        if (!ReferenceEquals(actualProvider, this))
            throw new InvalidOperationException("Original Keychain maintenance context does not match the active provider.");
        RequireAvailable();
    }

    public void CheckOriginalContinuingResources(object actualOwner, object actualProvider)
    {
        ArgumentNullException.ThrowIfNull(actualOwner);
        if (!ReferenceEquals(actualProvider, this))
            throw new InvalidOperationException("Original Keychain resource check does not match the active provider.");
        RequireAvailable();
        if (_sharedStorage is null && OperatingSystem.IsMacOS() && ResolveMacCustodyMode() == MacSecureStorageCustodyMode.LegacyKeychainOptIn)
            _macBackend.EnsureLegacySearchList();
    }

    public void RequireOriginalExistingReadAccess(object actualOwner, object actualProvider)
    {
        ArgumentNullException.ThrowIfNull(actualOwner);
        if (!ReferenceEquals(actualProvider, this))
            throw new InvalidOperationException("Original Keychain read access check does not match the active provider.");
        RequireAvailable();
        if (_denyNonInteractiveReadAccess || IsKeychainAccessDenied)
            throw new InvalidOperationException("Non-interactive macOS Keychain read access is currently refused.");
        if (_sharedStorage is null && OperatingSystem.IsMacOS() && ResolveMacCustodyMode() == MacSecureStorageCustodyMode.LegacyKeychainOptIn)
            _macBackend.EnsureLegacySearchList();
    }

    public void CheckOriginalSensitiveReader(object actualOwner, object actualProvider)
    {
        ArgumentNullException.ThrowIfNull(actualOwner);
        if (!ReferenceEquals(actualProvider, this))
            throw new InvalidOperationException("Original Keychain sensitive reader check does not match the active provider.");
        RequireAvailable();
    }

    public string ReceiveOriginalExistingAccount(IOriginalHttpRequestBinding sameOriginalRequest)
    {
        ArgumentNullException.ThrowIfNull(sameOriginalRequest);
        RequireAvailable();
        sameOriginalRequest.OriginalRequest.VerifyBeforeScopeResolution();
        if (_boundExistingAccount is not { } account || !IsCanonicalAquavelleProviderAccount(account))
            throw new InvalidOperationException("No canonical Aquavelle provider account was bound for this original request.");
        return account;
    }

    public ExistingProviderObservation ProjectOriginalReceivedValue(
        object actualOwner,
        object actualProvider,
        IOriginalHttpRequestBinding sameOriginalRequest,
        ReadOnlySpan<byte> exactReceivedValue)
    {
        ArgumentNullException.ThrowIfNull(actualOwner);
        ArgumentNullException.ThrowIfNull(sameOriginalRequest);
        if (!ReferenceEquals(actualProvider, this))
            throw new InvalidOperationException("Original Keychain value projection does not match the active provider.");
        RequireAvailable();
        if (exactReceivedValue.IsEmpty || exactReceivedValue.Length > 65536)
            return new ExistingProviderObservation(ExistingProviderObservationKind.Unknown);

        try
        {
            var text = new UTF8Encoding(false, true).GetString(exactReceivedValue);
            using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 8 });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return new ExistingProviderObservation(ExistingProviderObservationKind.Unknown);
            if (document.RootElement.TryGetProperty("accessToken", out var tokenEl) &&
                tokenEl.ValueKind == JsonValueKind.String &&
                tokenEl.GetString() is { Length: > 0 } bearer &&
                !string.IsNullOrWhiteSpace(bearer))
            {
                return new ExistingProviderObservation(ExistingProviderObservationKind.ExistingUsable, bearer);
            }
            return new ExistingProviderObservation(ExistingProviderObservationKind.Unknown);
        }
        catch (DecoderFallbackException)
        {
            return new ExistingProviderObservation(ExistingProviderObservationKind.Unknown);
        }
        catch (JsonException)
        {
            return new ExistingProviderObservation(ExistingProviderObservationKind.Unknown);
        }
    }

    public void CheckOriginalProviderMutation(
        object actualProviderOwner,
        object actualProvider,
        object originalOperation,
        int providerLegIndex,
        OriginalProviderEpochRequest exactRequest)
    {
        ArgumentNullException.ThrowIfNull(actualProviderOwner);
        ArgumentNullException.ThrowIfNull(originalOperation);
        ArgumentNullException.ThrowIfNull(exactRequest);
        if (!ReferenceEquals(actualProvider, this))
            throw new InvalidOperationException("Original Keychain mutation check does not match the active provider.");
        RequireAvailable();
        if (exactRequest.OriginalInputOwner is string explicitKey && !IsCanonicalAquavelleProviderAccount(explicitKey))
            throw new InvalidOperationException("Refusing Keychain mutation for a non-canonical or disallowed account key.");
        if (exactRequest.ValueBytes.Length > 65536)
            throw new InvalidOperationException("Keychain secret value exceeds the maximum allowed payload size.");
    }

    public void CheckOriginalContinuingProviderMutation(
        object actualProviderOwner,
        object actualProvider,
        object originalOperation,
        int providerLegIndex,
        OriginalContinuingProviderEpochRequest exactRequest)
    {
        ArgumentNullException.ThrowIfNull(actualProviderOwner);
        ArgumentNullException.ThrowIfNull(originalOperation);
        ArgumentNullException.ThrowIfNull(exactRequest);
        if (!ReferenceEquals(actualProvider, this))
            throw new InvalidOperationException("Original continuing Keychain mutation check does not match the active provider.");
        RequireAvailable();
        if (_denyNonInteractiveReadAccess && exactRequest.Kind == OriginalProviderEpochKind.ReadExisting)
            throw new InvalidOperationException("Non-interactive macOS Keychain read access is currently refused.");
        if (exactRequest.OriginalInputOwner is string explicitKey && !IsCanonicalAquavelleProviderAccount(explicitKey))
            throw new InvalidOperationException("Refusing continuing Keychain operation for a non-canonical or disallowed account key.");
        if (exactRequest.ValueBytes.Length > 65536)
            throw new InvalidOperationException("Keychain secret value exceeds the maximum allowed payload size.");
        if (exactRequest.Kind is OriginalProviderEpochKind.CreateAbsentExplicit or OriginalProviderEpochKind.ReplaceCapturedExisting &&
            !exactRequest.ValueBytes.IsEmpty)
            _ = new UTF8Encoding(false, true).GetString(exactRequest.ValueBytes);
    }
    public async Task<string?> GetAsync(string key)
    {
        Validate(key); RequireAvailable(); await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            RequireAvailable();
            if (_sharedStorage is { } shared)
                return await shared.GetAsync(key).ConfigureAwait(false);
            if (OperatingSystem.IsMacOS())
            {
                if (_memoryCache.TryGetValue(key, out var cached))
                    return cached;
                var mode = ResolveMacCustodyMode();
                if (mode == MacSecureStorageCustodyMode.LocalEnvelope0600)
                {
                    var envelopePath = MacLocalEnvelopePath(key);
                    var envelopeBytes = await _envelopeReader.ReadAsync(envelopePath).ConfigureAwait(false);
                    if (envelopeBytes is null) return null;
                    try
                    {
                        if (envelopeBytes.Length > 128 * 1024)
                            throw new InvalidDataException("The protected session is invalid.");
                        var envelopeText = Encoding.UTF8.GetString(envelopeBytes);
                        _memoryCache[key] = envelopeText;
                        return envelopeText;
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(envelopeBytes);
                    }
                }

                ThrowIfMacKeychainDenied();
                var useDataProtection = mode == MacSecureStorageCustodyMode.DataProtectionKeychain;
                var value = await Task.Run(() => RunWithDenyLatch(() => _macBackend.Read(Service, key, useDataProtection))).ConfigureAwait(false);
                if (value is not null)
                    _memoryCache[key] = value;
                return value;
            }
            if (OperatingSystem.IsWindows())
            {
                var path = WindowsPath(key);
                var bytes = await _envelopeReader.ReadAsync(path); if (bytes is null) return null;
                if (bytes.Length > 128 * 1024) throw new InvalidDataException("The protected session is invalid.");
                return Encoding.UTF8.GetString(WindowsProtection.Transform(bytes, protect: false));
            }
            var result = await SecretToolAsync(["lookup", "service", Service, "account", key], null);
            return result.Code == 1 ? null : result.Code == 0 ? result.Output.TrimEnd('\r', '\n')
                : throw new NotSupportedException("Linux Secret Service could not read the cloud session.");
        }
        finally { Gate.Release(); }
    }
    public async Task SetAsync(string key, string value)
    {
        Validate(key); ArgumentNullException.ThrowIfNull(value);
        if (value.Length > 65536) throw new ArgumentException("The session exceeds secure storage limits.");
        RequireAvailable();
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            RequireAvailable();
            if (_sharedStorage is { } shared)
            {
                await shared.SetAsync(key, value).ConfigureAwait(false);
                return;
            }
            if (OperatingSystem.IsMacOS())
            {
                var mode = ResolveMacCustodyMode();
                if (mode == MacSecureStorageCustodyMode.LocalEnvelope0600)
                {
                    var envelopePath = MacLocalEnvelopePath(key);
                    PreparePrivateCredentialsDirectory(Path.GetDirectoryName(envelopePath)!);
                    var temporary = envelopePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    var utf8 = Encoding.UTF8.GetBytes(value);
                    try
                    {
                        await _envelopeWriter.WriteAsync(temporary, envelopePath, utf8).ConfigureAwait(false);
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(utf8);
                    }
                    EnforcePrivateFileMode(envelopePath);
                    _memoryCache[key] = value;
                    return;
                }

                ThrowIfMacKeychainDenied();
                var useDataProtection = mode == MacSecureStorageCustodyMode.DataProtectionKeychain;
                await Task.Run(() => RunWithDenyLatch(() => _macBackend.Write(Service, key, value, useDataProtection))).ConfigureAwait(false);
                _memoryCache[key] = value;
                return;
            }
            if (OperatingSystem.IsWindows())
            {
                var path = WindowsPath(key); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                await _envelopeWriter.WriteAsync(temporary, path, WindowsProtection.Transform(Encoding.UTF8.GetBytes(value), protect: true));
                return;
            }
            var result = await SecretToolAsync(["store", "--label=Aquavelle cloud session", "service", Service, "account", key], value);
            if (result.Code != 0) throw new NotSupportedException("Linux Secret Service could not save the cloud session.");
        }
        finally { Gate.Release(); }
    }
    public async Task<bool> RemoveAsync(string key)
    {
        Validate(key); RequireAvailable(); await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            RequireAvailable();
            if (_sharedStorage is { } shared)
                return await shared.RemoveAsync(key).ConfigureAwait(false);
            if (OperatingSystem.IsMacOS())
            {
                _memoryCache.Remove(key);
                var mode = ResolveMacCustodyMode();
                if (mode == MacSecureStorageCustodyMode.LocalEnvelope0600)
                    return _envelopeReader.RemoveExisting(MacLocalEnvelopePath(key));

                ThrowIfMacKeychainDenied();
                var useDataProtection = mode == MacSecureStorageCustodyMode.DataProtectionKeychain;
                return await Task.Run(() => RunWithDenyLatch(() => _macBackend.Remove(Service, key, useDataProtection))).ConfigureAwait(false);
            }
            if (OperatingSystem.IsWindows()) { var path = WindowsPath(key); return _envelopeReader.RemoveExisting(path); }
            var result = await SecretToolAsync(["clear", "service", Service, "account", key], null);
            if (result.Code is not (0 or 1)) throw new NotSupportedException("Linux Secret Service could not remove the cloud session.");
            return result.Code == 0;
        }
        finally { Gate.Release(); }
    }
    private static void Validate(string key)
    {
        var prefix = key.StartsWith("cloud-session.v1.", StringComparison.Ordinal) ? 17
            : key.StartsWith("cloud-drafts.v1.", StringComparison.Ordinal) ? 16 : 0;
        if (prefix == 0 || key.Length != prefix + 64 || key.AsSpan(prefix).ContainsAnyExcept("0123456789ABCDEFabcdef"))
            throw new ArgumentException("This adapter accepts only Aquavelle cloud credential and private-draft keys.", nameof(key));
    }
    private string WindowsPath(string key) => Path.Combine(storage.CloudCredentialsDirectory, key + ".dpapi");
    private string MacLocalEnvelopePath(string key) => Path.Combine(storage.CloudCredentialsDirectory, key + ".envelope");
    private static void PreparePrivateCredentialsDirectory(string directory)
    {
        if (!OperatingSystem.IsWindows())
        {
            const UnixFileMode OwnerDirectoryMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            Directory.CreateDirectory(directory, OwnerDirectoryMode);
            File.SetUnixFileMode(directory, OwnerDirectoryMode);
            return;
        }

        Directory.CreateDirectory(directory);
    }
    private static void EnforcePrivateFileMode(string path)
    {
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }
    private void ThrowIfMacKeychainDenied()
    {
        var deniedStatus = Volatile.Read(ref _keychainDeniedStatus);
        if (deniedStatus != 0)
        {
            throw new MacKeychainAccessDeniedException(
                deniedStatus,
                $"macOS Keychain access was previously denied for this session (status={deniedStatus}). Unlock it or sign in again.");
        }
    }
    private T RunWithDenyLatch<T>(Func<T> action)
    {
        try
        {
            return action();
        }
        catch (MacKeychainAccessDeniedException denied)
        {
            Volatile.Write(ref _keychainDeniedStatus, denied.Status);
            throw;
        }
    }
    private void RunWithDenyLatch(Action action)
    {
        try
        {
            action();
        }
        catch (MacKeychainAccessDeniedException denied)
        {
            Volatile.Write(ref _keychainDeniedStatus, denied.Status);
            throw;
        }
    }
    private void RequireAvailable()
    {
        if (_unboundSecretFailure is { } unbound)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(unbound).Throw();
        _secretCommand.RequireAvailable();
        if (Volatile.Read(ref _stopping)) throw new ObjectDisposedException(nameof(DesktopSecureStorageService));
    }
    private Task<(int Code, string Output)> SecretToolAsync(string[] arguments, string? input)
    {
        RequireAvailable();
        var originalArguments = arguments.ToArray();
        var kind = originalArguments[0] switch
        {
            "lookup" => SecretServiceCommandKind.Lookup, "store" => SecretServiceCommandKind.Store,
            "clear" => SecretServiceCommandKind.Clear, _ => throw new InvalidOperationException("Unsupported Secret Service command.")
        };
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var actual = SecretToolCoreAsync(originalArguments, kind, input, entered.Task);
        _secretTask = actual; // Retain the actual full producer before process/stream entry.
        entered.SetResult();
        return actual;
    }
    private async Task<(int Code, string Output)> SecretToolCoreAsync(string[] arguments,
        SecretServiceCommandKind kind, string? input, Task entered)
    {
        await entered.ConfigureAwait(false);
        var startAttempted = false; var graphBound = false;
        try
        {
            RequireAvailable();
            var tool = new[] { "/usr/bin/secret-tool", "/bin/secret-tool" }.FirstOrDefault(File.Exists)
                ?? throw new NotSupportedException("Install a Secret Service provider and secret-tool to use cloud sign-in on Linux. Local work remains available.");
            var start = new ProcessStartInfo(tool) { RedirectStandardInput = true, RedirectStandardOutput = true,
                RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            foreach (var argument in arguments) start.ArgumentList.Add(argument);
            _unboundSecretStart = start;
            startAttempted = true;
            var process = Process.Start(start) ?? throw new NotSupportedException("Linux secure storage could not start.");
            _unboundSecretProcess = process; // Original returned child before fallible stream/port setup.
            var stdin = process.StandardInput; var stdout = process.StandardOutput; var stderr = process.StandardError;
            var child = new SecretServiceCommandChild(process, stdin, stdout, stderr,
                () => stdout.ReadToEndAsync(), () => stderr.ReadToEndAsync(),
                () => process.WaitForExitAsync(CancellationToken.None), value => stdin.WriteAsync(value),
                stdin.Close, () => process.HasExited, () => process.ExitCode, () => process.Kill(), process.Dispose);
            var original = _secretCommand.RunAsync(kind, child, input);
            graphBound = true; _unboundSecretProcess = null; _unboundSecretStart = null;
            input = null; // The original writer may retain its input; immutable string erasure is not claimed.
            var result = await original.ConfigureAwait(false);
            return (result.Code, result.Output);
        }
        catch (Exception error)
        {
            _firstSecretFailure ??= error; _firstSecretFailureTask ??= _secretTask;
            if (startAttempted && !graphBound) _unboundSecretFailure ??= error;
            // Unreturned start/port setup retains the original receiver/child without inventing
            // readers, retrying or claiming retirement. The same provider stays unavailable.
            throw;
        }
        finally { input = null; }
    }
    public ValueTask DisposeAsync()
    {
        lock (_disposeLock)
        {
            if (_disposeTask is not null) return new(_disposeTask);
            Volatile.Write(ref _stopping, true);
            _sharedStorage?.NotifyShuttingDown();
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var actual = DisposeCoreAsync(entered.Task);
            _disposeTask = actual; entered.SetResult();
            return new(actual);
        }
    }
    private async Task DisposeCoreAsync(Task entered)
    {
        await entered.ConfigureAwait(false);
        _disposeGateTask = Gate.WaitAsync(); await _disposeGateTask.ConfigureAwait(false);
        try
        {
            _memoryCache.Clear();
            _sharedStorage?.Dispose();
            if (_secretTask is { } original)
                try { await original.ConfigureAwait(false); } catch { /* Original FIRST/frame retained. */ }
            _secretCloseTask = _secretCommand.CloseAsync();
            Exception? closeFailure = null;
            try { await _secretCloseTask.ConfigureAwait(false); } // Same child/readers; no new stop/exit/budget.
            catch (Exception error) { _secretCloseFailure ??= error; closeFailure = error; }
            if (_unboundSecretFailure is { } unbound)
            {
                if (closeFailure is not null && !ReferenceEquals(unbound, closeFailure))
                    throw new SecretServiceProviderCloseFailure(this, unbound, closeFailure);
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(unbound).Throw();
            }
            if (closeFailure is not null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(closeFailure).Throw();
        }
        finally { Gate.Release(); }
    }
}

/// <summary>Private original provider FIRST plus its later same-graph close failure.</summary>
internal sealed class SecretServiceProviderCloseFailure : Exception
{
    internal SecretServiceProviderCloseFailure(DesktopSecureStorageService provider, Exception primary, Exception close)
        : base("The original Secret Service provider could not close its retained work.", primary)
    { OriginalProvider = provider; ErrorsInOrder = Array.AsReadOnly(new[] { primary, close }); }
    internal DesktopSecureStorageService OriginalProvider { get; }
    internal IReadOnlyList<Exception> ErrorsInOrder { get; }
}

internal static class WindowsProtection
{
    [StructLayout(LayoutKind.Sequential)] private struct Blob { public int Length; public IntPtr Data; }
    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(ref Blob input, string? description, IntPtr entropy, IntPtr reserved, IntPtr prompt, uint flags, out Blob output);
    [DllImport("crypt32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(ref Blob input, IntPtr description, IntPtr entropy, IntPtr reserved, IntPtr prompt, uint flags, out Blob output);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr memory);
    public static byte[] Transform(byte[] bytes, bool protect)
    {
        var input = new Blob { Length = bytes.Length, Data = Marshal.AllocHGlobal(bytes.Length) };
        try
        {
            Marshal.Copy(bytes, 0, input.Data, bytes.Length);
            var ok = protect ? CryptProtectData(ref input, "Aquavelle cloud session", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, out var output)
                : CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, out output);
            if (!ok) throw new InvalidOperationException("Windows could not access this user-protected cloud session.");
            try { var result = new byte[output.Length]; Marshal.Copy(output.Data, result, 0, result.Length); return result; }
            finally { LocalFree(output.Data); }
        }
        finally { Marshal.FreeHGlobal(input.Data); System.Security.Cryptography.CryptographicOperations.ZeroMemory(bytes); }
    }
}

internal static class MacKeychain
{
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string Security = "/System/Library/Frameworks/Security.framework/Security";
    private const uint KCFStringEncodingUtf8 = 0x08000100;
    private const uint KSecCsSigningInformation = 2u;
    private const uint KSecCodeSignatureAdhoc = 0x0002u;
    private const nint KCFNumberSInt32Type = 3;
    private static readonly IntPtr SecurityLibrary = NativeLibrary.Load(Security);
    private static readonly IntPtr CoreFoundationLibrary = NativeLibrary.Load(CoreFoundation);
    private static readonly Lazy<MacCodeSignatureInfo> CachedSignature = new(InspectCurrentProcessSignature, LazyThreadSafetyMode.ExecutionAndPublication);
    internal static MacCodeSignatureInfo CurrentProcessSignature => CachedSignature.Value;
    private static IntPtr Constant(string name) => Marshal.ReadIntPtr(NativeLibrary.GetExport(SecurityLibrary, name));
    private static IntPtr CfConstant(string name) => Marshal.ReadIntPtr(NativeLibrary.GetExport(CoreFoundationLibrary, name));
    private static readonly IntPtr CfKeyCallbacks = NativeLibrary.GetExport(CoreFoundationLibrary, "kCFTypeDictionaryKeyCallBacks");
    private static readonly IntPtr CfValueCallbacks = NativeLibrary.GetExport(CoreFoundationLibrary, "kCFTypeDictionaryValueCallBacks");
    [DllImport(CoreFoundation)] private static extern IntPtr CFStringCreateWithCString(IntPtr allocator, string value, uint encoding);
    [DllImport(CoreFoundation)] private static extern bool CFStringGetCString(IntPtr theString, byte[] buffer, nint bufferSize, uint encoding);
    [DllImport(CoreFoundation)] private static extern nint CFStringGetLength(IntPtr theString);
    [DllImport(CoreFoundation)] private static extern nint CFStringGetMaximumSizeForEncoding(nint length, uint encoding);
    [DllImport(CoreFoundation)] private static extern IntPtr CFDictionaryCreateMutable(IntPtr allocator, nint capacity, IntPtr keys, IntPtr values);
    [DllImport(CoreFoundation)] private static extern void CFDictionarySetValue(IntPtr dictionary, IntPtr key, IntPtr value);
    [DllImport(CoreFoundation)] private static extern IntPtr CFDictionaryGetValue(IntPtr dictionary, IntPtr key);
    [DllImport(CoreFoundation)] private static extern nint CFArrayGetCount(IntPtr theArray);
    [DllImport(CoreFoundation)] private static extern IntPtr CFArrayGetValueAtIndex(IntPtr theArray, nint idx);
    [DllImport(CoreFoundation)] private static extern nuint CFGetTypeID(IntPtr cf);
    [DllImport(CoreFoundation)] private static extern nuint CFArrayGetTypeID();
    [DllImport(CoreFoundation)] private static extern nuint CFDictionaryGetTypeID();
    [DllImport(CoreFoundation)] private static extern nuint CFStringGetTypeID();
    [DllImport(CoreFoundation)] private static extern nuint CFNumberGetTypeID();
    [DllImport(CoreFoundation)] private static extern bool CFNumberGetValue(IntPtr number, nint theType, out int valuePtr);
    [DllImport(CoreFoundation)] private static extern nuint CFBooleanGetTypeID();
    [DllImport(CoreFoundation)] [return: MarshalAs(UnmanagedType.U1)] private static extern bool CFBooleanGetValue(IntPtr boolean);
    [DllImport(CoreFoundation)] private static extern IntPtr CFDataCreate(IntPtr allocator, byte[] bytes, nint length);
    [DllImport(CoreFoundation)] private static extern nint CFDataGetLength(IntPtr data);
    [DllImport(CoreFoundation)] private static extern IntPtr CFDataGetBytePtr(IntPtr data);
    [DllImport(CoreFoundation)] private static extern void CFRelease(IntPtr value);
    [DllImport(Security)] private static extern int SecCodeCopySelf(uint flags, out IntPtr self);
    [DllImport(Security)] private static extern int SecCodeCopySigningInformation(IntPtr code, uint flags, out IntPtr information);
    [DllImport(Security)] private static extern int SecKeychainCopySearchList(out IntPtr searchList);
    [DllImport(Security)] private static extern int SecItemCopyMatching(IntPtr query, out IntPtr result);
    [DllImport(Security)] private static extern int SecItemAdd(IntPtr query, IntPtr result);
    [DllImport(Security)] private static extern int SecItemUpdate(IntPtr query, IntPtr attributes);
    [DllImport(Security)] private static extern int SecItemDelete(IntPtr query);

    internal static bool IsDeniedStatus(int status) => status is -25293 or -25308 or -128;

    private static MacCodeSignatureInfo InspectCurrentProcessSignature()
    {
        if (!OperatingSystem.IsMacOS())
            return new MacCodeSignatureInfo(IsAdhoc: true, TeamIdentifier: null, SigningIdentifier: null, HasDataProtectionEntitlement: false);

        IntPtr code = IntPtr.Zero;
        IntPtr info = IntPtr.Zero;
        try
        {
            if (SecCodeCopySelf(0, out code) != 0 || code == IntPtr.Zero)
                return new MacCodeSignatureInfo(IsAdhoc: true, TeamIdentifier: null, SigningIdentifier: null, HasDataProtectionEntitlement: false);
            if (SecCodeCopySigningInformation(code, KSecCsSigningInformation, out info) != 0 || info == IntPtr.Zero)
                return new MacCodeSignatureInfo(IsAdhoc: true, TeamIdentifier: null, SigningIdentifier: null, HasDataProtectionEntitlement: false);
            if (CFGetTypeID(info) != CFDictionaryGetTypeID())
                return new MacCodeSignatureInfo(IsAdhoc: true, TeamIdentifier: null, SigningIdentifier: null, HasDataProtectionEntitlement: false);

            var isAdhoc = true;
            var flagsRef = CFDictionaryGetValue(info, Constant("kSecCodeInfoFlags"));
            if (flagsRef != IntPtr.Zero && CFGetTypeID(flagsRef) == CFNumberGetTypeID()
                && CFNumberGetValue(flagsRef, KCFNumberSInt32Type, out var flags))
            {
                isAdhoc = (unchecked((uint)flags) & KSecCodeSignatureAdhoc) != 0;
            }

            var teamId = TryReadCfString(CFDictionaryGetValue(info, Constant("kSecCodeInfoTeamIdentifier")));
            var signingId = TryReadCfString(CFDictionaryGetValue(info, Constant("kSecCodeInfoIdentifier")));
            var entitlements = CFDictionaryGetValue(info, Constant("kSecCodeInfoEntitlementsDict"));
            var hasDpk = HasDataProtectionEntitlementFromDict(entitlements);
            return new MacCodeSignatureInfo(isAdhoc, teamId, signingId, hasDpk);
        }
        finally
        {
            if (info != IntPtr.Zero) CFRelease(info);
            if (code != IntPtr.Zero) CFRelease(code);
        }
    }

    private static string? TryReadCfString(IntPtr cfValue)
    {
        if (cfValue == IntPtr.Zero || CFGetTypeID(cfValue) != CFStringGetTypeID())
            return null;
        var utf16Length = CFStringGetLength(cfValue);
        var maxBytes = CFStringGetMaximumSizeForEncoding(utf16Length, KCFStringEncodingUtf8) + 1;
        if (maxBytes <= 1 || maxBytes > 16384)
            return null;
        var buffer = new byte[maxBytes];
        if (!CFStringGetCString(cfValue, buffer, buffer.Length, KCFStringEncodingUtf8))
            return null;
        var nul = Array.IndexOf(buffer, (byte)0);
        return Encoding.UTF8.GetString(buffer, 0, nul >= 0 ? nul : buffer.Length);
    }

    private static IntPtr GetEntitlementValue(IntPtr entitlementsDict, string keyName)
    {
        var key = CFStringCreateWithCString(IntPtr.Zero, keyName, KCFStringEncodingUtf8);
        if (key == IntPtr.Zero)
            return IntPtr.Zero;
        try
        {
            return CFDictionaryGetValue(entitlementsDict, key);
        }
        finally
        {
            CFRelease(key);
        }
    }

    private static bool HasDataProtectionEntitlementFromDict(IntPtr entitlementsDict)
    {
        if (entitlementsDict == IntPtr.Zero || CFGetTypeID(entitlementsDict) != CFDictionaryGetTypeID())
            return false;

        var accessGroups = GetEntitlementValue(entitlementsDict, "keychain-access-groups");
        if (accessGroups != IntPtr.Zero && CFGetTypeID(accessGroups) == CFArrayGetTypeID() && CFArrayGetCount(accessGroups) > 0)
            return true;

        if (!string.IsNullOrWhiteSpace(TryReadCfString(GetEntitlementValue(entitlementsDict, "com.apple.application-identifier"))))
            return true;

        if (!string.IsNullOrWhiteSpace(TryReadCfString(GetEntitlementValue(entitlementsDict, "application-identifier"))))
            return true;

        var appSandbox = GetEntitlementValue(entitlementsDict, "com.apple.security.app-sandbox");
        if (appSandbox != IntPtr.Zero && CFGetTypeID(appSandbox) == CFBooleanGetTypeID() && CFBooleanGetValue(appSandbox))
            return true;

        return false;
    }

    internal static void EnsureNonInteractiveSearchList()
    {
        var status = SecKeychainCopySearchList(out var searchList);
        if (searchList != IntPtr.Zero)
            CFRelease(searchList);
        if (status != 0 || searchList == IntPtr.Zero)
            throw new InvalidOperationException("macOS Keychain search list is unavailable in non-interactive mode.");
    }

    private static IntPtr Query(string service, string? account, List<IntPtr> owned, bool includeSearchList,
        bool useDataProtectionKeychain = false)
    {
        var query = CFDictionaryCreateMutable(IntPtr.Zero, 0, CfKeyCallbacks, CfValueCallbacks); owned.Add(query);
        CFDictionarySetValue(query, Constant("kSecClass"), Constant("kSecClassGenericPassword"));
        var svcText = CFStringCreateWithCString(IntPtr.Zero, service, KCFStringEncodingUtf8);
        if (svcText == IntPtr.Zero) throw new InvalidOperationException("Unable to allocate Keychain service string.");
        owned.Add(svcText);
        CFDictionarySetValue(query, Constant("kSecAttrService"), svcText);
        if (account is not null)
        {
            var acctText = CFStringCreateWithCString(IntPtr.Zero, account, KCFStringEncodingUtf8);
            if (acctText == IntPtr.Zero) throw new InvalidOperationException("Unable to allocate Keychain account string.");
            owned.Add(acctText);
            CFDictionarySetValue(query, Constant("kSecAttrAccount"), acctText);
        }
        CFDictionarySetValue(query, Constant("kSecUseDataProtectionKeychain"),
            CfConstant(useDataProtectionKeychain ? "kCFBooleanTrue" : "kCFBooleanFalse"));
        CFDictionarySetValue(query, Constant("kSecUseAuthenticationUI"), Constant("kSecUseAuthenticationUIFail"));
        if (includeSearchList && !useDataProtectionKeychain)
        {
            var status = SecKeychainCopySearchList(out var searchList);
            if (status != 0 || searchList == IntPtr.Zero)
            {
                if (searchList != IntPtr.Zero) CFRelease(searchList);
                throw new InvalidOperationException("macOS Keychain search list could not be acquired.");
            }
            owned.Add(searchList);
            CFDictionarySetValue(query, Constant("kSecMatchSearchList"), searchList);
        }
        return query;
    }

    public static IReadOnlyList<string> ListAccountsForServiceNonInteractive(string service, bool useDataProtectionKeychain = false)
    {
        var owned = new List<IntPtr>();
        try
        {
            var query = Query(service, account: null, owned, includeSearchList: !useDataProtectionKeychain,
                useDataProtectionKeychain: useDataProtectionKeychain);
            CFDictionarySetValue(query, Constant("kSecMatchLimit"), Constant("kSecMatchLimitAll"));
            CFDictionarySetValue(query, Constant("kSecReturnAttributes"), CfConstant("kCFBooleanTrue"));
            var status = SecItemCopyMatching(query, out var result);
            if (status == -25300) return Array.Empty<string>();
            Require(status);
            if (result == IntPtr.Zero) return Array.Empty<string>();
            try
            {
                var arrayType = CFArrayGetTypeID();
                if (CFGetTypeID(result) != arrayType)
                    throw new InvalidDataException("macOS Keychain service enumeration returned an unexpected CoreFoundation object.");

                var count = CFArrayGetCount(result);
                if (count < 0 || count > 4096)
                    throw new InvalidDataException("macOS Keychain service enumeration exceeded safe bounds.");

                var dictType = CFDictionaryGetTypeID();
                var strType = CFStringGetTypeID();
                var attrAccountKey = Constant("kSecAttrAccount");
                var accounts = new List<string>((int)count);
                for (nint i = 0; i < count; i++)
                {
                    var row = CFArrayGetValueAtIndex(result, i);
                    if (row == IntPtr.Zero || CFGetTypeID(row) != dictType)
                        throw new InvalidDataException("macOS Keychain item attribute row is invalid.");
                    var acctRef = CFDictionaryGetValue(row, attrAccountKey);
                    if (acctRef == IntPtr.Zero || CFGetTypeID(acctRef) != strType)
                        throw new InvalidDataException("macOS Keychain item is missing its account attribute.");
                    var utf16Length = CFStringGetLength(acctRef);
                    var maxBytes = CFStringGetMaximumSizeForEncoding(utf16Length, KCFStringEncodingUtf8) + 1;
                    if (maxBytes <= 1 || maxBytes > 16384)
                        throw new InvalidDataException("macOS Keychain account attribute exceeds safe UTF-8 length.");
                    var buffer = new byte[maxBytes];
                    if (!CFStringGetCString(acctRef, buffer, buffer.Length, KCFStringEncodingUtf8))
                        throw new InvalidDataException("macOS Keychain account attribute could not be decoded as UTF-8.");
                    var nul = Array.IndexOf(buffer, (byte)0);
                    accounts.Add(Encoding.UTF8.GetString(buffer, 0, nul >= 0 ? nul : buffer.Length));
                }
                return accounts;
            }
            finally { CFRelease(result); }
        }
        finally { foreach (var item in owned.AsEnumerable().Reverse()) CFRelease(item); }
    }

    public static string? Read(string service, string account, bool useDataProtectionKeychain = false)
    {
        var owned = new List<IntPtr>();
        try
        {
            var query = Query(service, account, owned, includeSearchList: !useDataProtectionKeychain,
                useDataProtectionKeychain: useDataProtectionKeychain);
            CFDictionarySetValue(query, Constant("kSecReturnData"), CfConstant("kCFBooleanTrue"));
            var status = SecItemCopyMatching(query, out var data);
            if (status == -25300) return null; Require(status);
            try { var length = CFDataGetLength(data); if (length is < 0 or > 65536) throw new InvalidDataException("The saved session is invalid.");
                var bytes = new byte[(int)length]; Marshal.Copy(CFDataGetBytePtr(data), bytes, 0, bytes.Length); return Encoding.UTF8.GetString(bytes); }
            finally { if (data != IntPtr.Zero) CFRelease(data); }
        }
        finally { foreach (var item in owned.AsEnumerable().Reverse()) CFRelease(item); }
    }
    public static void Write(string service, string account, string value, bool useDataProtectionKeychain = false)
    {
        var owned = new List<IntPtr>();
        try
        {
            var query = Query(service, account, owned, includeSearchList: !useDataProtectionKeychain,
                useDataProtectionKeychain: useDataProtectionKeychain);
            var bytes = Encoding.UTF8.GetBytes(value);
            var data = CFDataCreate(IntPtr.Zero, bytes, bytes.Length); owned.Add(data);
            var attributes = CFDictionaryCreateMutable(IntPtr.Zero, 0, CfKeyCallbacks, CfValueCallbacks); owned.Add(attributes);
            CFDictionarySetValue(attributes, Constant("kSecValueData"), data);
            var status = SecItemUpdate(query, attributes);
            if (status == -25300)
            {
                var addQuery = Query(service, account, owned, includeSearchList: false,
                    useDataProtectionKeychain: useDataProtectionKeychain);
                CFDictionarySetValue(addQuery, Constant("kSecValueData"), data);
                status = SecItemAdd(addQuery, IntPtr.Zero);
            }
            Require(status);
        }
        finally { foreach (var item in owned.AsEnumerable().Reverse()) CFRelease(item); }
    }
    public static bool Remove(string service, string account, bool useDataProtectionKeychain = false)
    {
        var owned = new List<IntPtr>();
        try
        {
            var status = SecItemDelete(Query(service, account, owned, includeSearchList: !useDataProtectionKeychain,
                useDataProtectionKeychain: useDataProtectionKeychain));
            if (status == -25300) return false; Require(status); return true;
        }
        finally { foreach (var item in owned.AsEnumerable().Reverse()) CFRelease(item); }
    }
    private static void Require(int status)
    {
        if (status == 0)
            return;
        var message = $"macOS Keychain could not access the cloud session (status={status}). Unlock it or sign in again.";
        if (IsDeniedStatus(status))
            throw new MacKeychainAccessDeniedException(status, message);
        throw new InvalidOperationException(message);
    }
}
