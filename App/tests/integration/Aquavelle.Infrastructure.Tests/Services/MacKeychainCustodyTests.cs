// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.Services;
using Aquavelle.Platform.Desktop.Services;
using Innvt.Framework.Abstractions.Lifecycle;
using Innvt.Framework.Abstractions.Security;
using Innvt.Framework.Core.Protection;
using Innvt.Framework.Profile.Desktop.Security;

namespace Aquavelle.Infrastructure.Tests.Services;

public sealed class MacKeychainCustodyTests : IDisposable
{
    private readonly string _tempRoot;

    public MacKeychainCustodyTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "aq-mac-custody-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        if (!Directory.Exists(_tempRoot))
            return;
        try { Directory.Delete(_tempRoot, recursive: true); }
        catch { }
    }

    [Theory]
    [InlineData(true, null, "com.innvt.aquavelle", false, nameof(MacSecureStorageCustodyMode.LocalEnvelope0600))]
    [InlineData(true, "TEAM123456", "com.innvt.aquavelle", true, nameof(MacSecureStorageCustodyMode.LocalEnvelope0600))]
    [InlineData(false, null, "com.innvt.aquavelle", true, nameof(MacSecureStorageCustodyMode.LocalEnvelope0600))]
    [InlineData(false, "", "com.innvt.aquavelle", true, nameof(MacSecureStorageCustodyMode.LocalEnvelope0600))]
    [InlineData(false, "TEAM123456", "com.innvt.aquavelle", false, nameof(MacSecureStorageCustodyMode.LocalEnvelope0600))]
    [InlineData(false, "TEAM123456", "com.innvt.aquavelle", true, nameof(MacSecureStorageCustodyMode.DataProtectionKeychain))]
    [InlineData(false, "UBF8T346G9", "com.microsoft.dotnet.dotnet", false, nameof(MacSecureStorageCustodyMode.LegacyKeychainOptIn))]
    [InlineData(false, "UBF8T346G9", "dotnet-55554944a0d520f1074f351083ee213d52bee083", false, nameof(MacSecureStorageCustodyMode.LegacyKeychainOptIn))]
    [InlineData(false, "TEAM123456", "dotnet-55554944a0d520f1074f351083ee213d52bee083", false, nameof(MacSecureStorageCustodyMode.LocalEnvelope0600))]
    public void ResolveCustodyMode_EnforcesOrgPolicy(
        bool isAdhoc,
        string? teamId,
        string? signingId,
        bool hasEntitlement,
        string expectedMode)
    {
        var actual = DesktopSecureStorageService.ResolveCustodyMode(
            new MacCodeSignatureInfo(isAdhoc, teamId, signingId, hasEntitlement));
        Assert.Equal(Enum.Parse<MacSecureStorageCustodyMode>(expectedMode), actual);
    }

    [Fact]
    public async Task LocalEnvelope0600Mode_Uses0600FilesAndNeverTouchesMacKeychain()
    {
        if (!OperatingSystem.IsMacOS())
            return;

        var identity = LocalStorageIdentity.DefaultAtRoot(Path.Combine(_tempRoot, "adhoc-profile"));
        var key = "cloud-session.v1." + new string('A', 64);
        const string payload = "{\"accessToken\":\"adhoc-local-tok\",\"refreshToken\":\"ref-1\"}";

        static InvalidOperationException KeychainForbidden() =>
            new("Ad-hoc/LocalEnvelope0600 mode must never invoke macOS Keychain.");

        var forbiddingBackend = new MacKeychainBackend(
            read: (_, _, _) => throw KeychainForbidden(),
            write: (_, _, _, _) => throw KeychainForbidden(),
            remove: (_, _, _) => throw KeychainForbidden(),
            listAccounts: (_, _) => throw KeychainForbidden(),
            ensureLegacySearchList: () => throw KeychainForbidden());

        await using var writer = new DesktopSecureStorageService(
            identity,
            MacSecureStorageCustodyMode.LocalEnvelope0600,
            forbiddingBackend);

        Assert.Null(await writer.GetAsync(key));
        await writer.SetAsync(key, payload);
        Assert.Equal(payload, await writer.GetAsync(key));
        Assert.Equal(key, Assert.Single(writer.EnumerateValidatedKeychainAccountsNonInteractive()));

        var owner = new object();
        writer.CheckOriginalContinuingResources(owner, writer);
        writer.RequireOriginalExistingReadAccess(owner, writer);

        var envelopePath = Path.Combine(identity.CloudCredentialsDirectory, key + ".envelope");
        Assert.True(File.Exists(envelopePath));
        Assert.Empty(Directory.GetFiles(identity.CloudCredentialsDirectory, "*.tmp"));

        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
                File.GetUnixFileMode(identity.CloudCredentialsDirectory));
            Assert.Equal(
                UnixFileMode.UserRead | UnixFileMode.UserWrite,
                File.GetUnixFileMode(envelopePath));
        }

        // Fresh instance with empty in-memory cache recovers the persisted 0600 envelope without touching Keychain.
        await using var freshReader = new DesktopSecureStorageService(
            identity,
            MacSecureStorageCustodyMode.LocalEnvelope0600,
            forbiddingBackend);
        Assert.Equal(payload, await freshReader.GetAsync(key));
        Assert.Equal(key, Assert.Single(freshReader.EnumerateValidatedKeychainAccountsNonInteractive()));
        Assert.True(await freshReader.RemoveAsync(key));
        Assert.Null(await freshReader.GetAsync(key));
        Assert.False(File.Exists(envelopePath));
    }

    [Fact]
    public async Task DataProtectionKeychainMode_OffloadsFromCallerThreadCachesInMemoryAndSkipsLegacySearchList()
    {
        if (!OperatingSystem.IsMacOS())
            return;

        var identity = LocalStorageIdentity.DefaultAtRoot(Path.Combine(_tempRoot, "dpk-profile"));
        var key = "cloud-session.v1." + new string('B', 64);
        const string payload = "{\"accessToken\":\"dpk-tok\",\"refreshToken\":\"ref-2\"}";
        var backing = new Dictionary<string, string>(StringComparer.Ordinal);
        var readCalls = 0;
        var writeCalls = 0;
        var removeCalls = 0;
        var listCalls = 0;
        var legacySearchListCalls = 0;
        var sawDataProtectionOnAllCalls = true;
        var allMutationsRanOnThreadPool = true;

        var spyBackend = new MacKeychainBackend(
            read: (service, account, useDpk) =>
            {
                readCalls++;
                sawDataProtectionOnAllCalls &= useDpk;
                allMutationsRanOnThreadPool &= Thread.CurrentThread.IsThreadPoolThread;
                return backing.TryGetValue($"{service}|{account}", out var existing) ? existing : null;
            },
            write: (service, account, value, useDpk) =>
            {
                writeCalls++;
                sawDataProtectionOnAllCalls &= useDpk;
                allMutationsRanOnThreadPool &= Thread.CurrentThread.IsThreadPoolThread;
                backing[$"{service}|{account}"] = value;
            },
            remove: (service, account, useDpk) =>
            {
                removeCalls++;
                sawDataProtectionOnAllCalls &= useDpk;
                allMutationsRanOnThreadPool &= Thread.CurrentThread.IsThreadPoolThread;
                return backing.Remove($"{service}|{account}");
            },
            listAccounts: (service, useDpk) =>
            {
                listCalls++;
                sawDataProtectionOnAllCalls &= useDpk;
                var prefix = service + "|";
                return backing.Keys
                    .Where(k => k.StartsWith(prefix, StringComparison.Ordinal))
                    .Select(k => k[prefix.Length..])
                    .ToArray();
            },
            ensureLegacySearchList: () => legacySearchListCalls++);

        await using var writer = new DesktopSecureStorageService(
            identity,
            MacSecureStorageCustodyMode.DataProtectionKeychain,
            spyBackend);
        await writer.SetAsync(key, payload);
        Assert.Equal(1, writeCalls);
        Assert.Equal(payload, await writer.GetAsync(key));
        Assert.Equal(0, readCalls); // Served from in-memory cache after SetAsync.

        await using var reader = new DesktopSecureStorageService(
            identity,
            MacSecureStorageCustodyMode.DataProtectionKeychain,
            spyBackend);
        Assert.Equal(payload, await reader.GetAsync(key));
        Assert.Equal(1, readCalls);
        Assert.Equal(payload, await reader.GetAsync(key));
        Assert.Equal(1, readCalls); // Subsequent reads served from in-memory cache.

        Assert.Equal(key, Assert.Single(reader.EnumerateValidatedKeychainAccountsNonInteractive()));
        Assert.Equal(1, listCalls);

        var owner = new object();
        reader.CheckOriginalContinuingResources(owner, reader);
        reader.RequireOriginalExistingReadAccess(owner, reader);
        Assert.Equal(0, legacySearchListCalls);

        Assert.True(await reader.RemoveAsync(key));
        Assert.Equal(1, removeCalls);
        Assert.Null(await reader.GetAsync(key));
        Assert.Equal(2, readCalls);
        Assert.True(sawDataProtectionOnAllCalls);
        Assert.True(allMutationsRanOnThreadPool);
    }

    [Theory]
    [InlineData(-25293)]
    [InlineData(-25308)]
    [InlineData(-128)]
    public async Task KeychainAccessDenied_LatchesStopOnDenyAndBlocksFurtherKeychainCalls(int deniedStatus)
    {
        if (!OperatingSystem.IsMacOS())
            return;

        var identity = LocalStorageIdentity.DefaultAtRoot(Path.Combine(_tempRoot, $"deny-{Math.Abs(deniedStatus)}"));
        var key = "cloud-session.v1." + new string('C', 64);
        var backendCalls = 0;

        MacKeychainAccessDeniedException ThrowDenied()
        {
            backendCalls++;
            return new MacKeychainAccessDeniedException(deniedStatus, $"Denied ({deniedStatus}).");
        }

        var denyingBackend = new MacKeychainBackend(
            read: (_, _, _) => throw ThrowDenied(),
            write: (_, _, _, _) => throw ThrowDenied(),
            remove: (_, _, _) => throw ThrowDenied(),
            listAccounts: (_, _) => throw ThrowDenied(),
            ensureLegacySearchList: () => throw ThrowDenied());

        await using var provider = new DesktopSecureStorageService(
            identity,
            MacSecureStorageCustodyMode.DataProtectionKeychain,
            denyingBackend);

        var initial = await Assert.ThrowsAsync<MacKeychainAccessDeniedException>(() => provider.GetAsync(key));
        Assert.Equal(deniedStatus, initial.Status);
        Assert.True(provider.IsKeychainAccessDenied);
        Assert.Equal(deniedStatus, provider.KeychainDeniedStatus);
        Assert.Equal(1, backendCalls);

        var secondRead = await Assert.ThrowsAsync<MacKeychainAccessDeniedException>(() => provider.GetAsync(key));
        Assert.Equal(deniedStatus, secondRead.Status);
        var writeDenied = await Assert.ThrowsAsync<MacKeychainAccessDeniedException>(() => provider.SetAsync(key, "{\"a\":1}"));
        Assert.Equal(deniedStatus, writeDenied.Status);
        var removeDenied = await Assert.ThrowsAsync<MacKeychainAccessDeniedException>(() => provider.RemoveAsync(key));
        Assert.Equal(deniedStatus, removeDenied.Status);
        Assert.Throws<MacKeychainAccessDeniedException>(() => provider.EnumerateValidatedKeychainAccountsNonInteractive());
        Assert.Throws<InvalidOperationException>(() => provider.RequireOriginalExistingReadAccess(new object(), provider));

        Assert.Equal(1, backendCalls);
    }

    [Fact]
    public async Task SharedInnvtSecureStorageSeam_RoundTripsCanonicalKeysEnforcesRejectionListsAccountsAndSuppressesShutdownReads()
    {
        var identity = LocalStorageIdentity.DefaultAtRoot(Path.Combine(_tempRoot, "shared-seam"));
        var options = DesktopSecureStorageService.CreateSharedOptions(identity);
        var masterKeyProvider = new Local0600MasterKeyProvider(
            options.VaultDirectory,
            InnvtSecureStorageCustodyMode.MacOsAdHocLocal0600);
        var shared = InnvtSecureStorage.Create(options, overrideMasterKeyProvider: masterKeyProvider);
        await using var provider = new DesktopSecureStorageService(identity, shared);

        Assert.Same(shared, provider.SharedStorage);
        await Assert.ThrowsAsync<ArgumentException>(() => provider.SetAsync("aquavelle.db.key", "forbidden"));

        var key = "cloud-session.v1." + new string('D', 64);
        const string payload = "{\"accessToken\":\"shared-tok\",\"refreshToken\":\"ref-shared\"}";

        Assert.Null(await provider.GetAsync(key));
        await provider.SetAsync(key, payload);
        Assert.Equal(payload, await provider.GetAsync(key));
        Assert.Equal(key, Assert.Single(provider.EnumerateValidatedKeychainAccountsNonInteractive()));

        var owner = new object();
        provider.CheckOriginalContinuingResources(owner, provider);
        provider.RequireOriginalExistingReadAccess(owner, provider);

        Assert.True(await provider.RemoveAsync(key));
        Assert.Null(await provider.GetAsync(key));

        await provider.SetAsync(key, payload);
        provider.NotifyShuttingDown();
        Assert.True(shared.IsShuttingDown);
        Assert.Null(await provider.GetAsync(key));
    }

    [Fact]
    public async Task SharedInnvtSecureStorageSeam_Safeguard1_MissingEntitlementFallback_And_UserDeniedLatch()
    {
        var fallbackIdentity = LocalStorageIdentity.DefaultAtRoot(Path.Combine(_tempRoot, "shared-safeguard1"));
        var fallbackOptions = DesktopSecureStorageService.CreateSharedOptions(fallbackIdentity);
        var unavailablePrimary = new FakeSharedMasterKeyProvider(
            InnvtSecureStorageCustodyMode.MacOsDataProtectionKeychain,
            () => MasterKeyOutcome.Unavailable(
                InnvtSecureStorageCustodyMode.MacOsDataProtectionKeychain,
                "errSecMissingEntitlement",
                -34018),
            MasterKeyCustodyStatus.Unavailable,
            -34018);
        var wrapped = InnvtSecureStorage.WrapUnavailableFallback(
            unavailablePrimary,
            new Local0600MasterKeyProvider(
                fallbackOptions.VaultDirectory,
                InnvtSecureStorageCustodyMode.MacOsAdHocLocal0600));
        var fallbackShared = InnvtSecureStorage.Create(fallbackOptions, overrideMasterKeyProvider: wrapped);

        await using (var provider = new DesktopSecureStorageService(fallbackIdentity, fallbackShared))
        {
            var key = "cloud-session.v1." + new string('E', 64);
            const string payload = "{\"accessToken\":\"fallback-tok\",\"refreshToken\":\"ref-fallback\"}";
            await provider.SetAsync(key, payload);
            Assert.Equal(InnvtSecureStorageCustodyMode.MacOsAdHocLocal0600, fallbackShared.CustodyMode);
            Assert.Equal(payload, await provider.GetAsync(key));
            Assert.Equal(key, Assert.Single(provider.EnumerateValidatedKeychainAccountsNonInteractive()));
        }

        var deniedIdentity = LocalStorageIdentity.DefaultAtRoot(Path.Combine(_tempRoot, "shared-denied"));
        var deniedOptions = DesktopSecureStorageService.CreateSharedOptions(deniedIdentity);
        var denyingPrimary = new FakeSharedMasterKeyProvider(
            InnvtSecureStorageCustodyMode.MacOsDataProtectionKeychain,
            () => MasterKeyOutcome.Denied(
                InnvtSecureStorageCustodyMode.MacOsDataProtectionKeychain,
                MasterKeyCustodyStatus.UserDenied,
                -128),
            MasterKeyCustodyStatus.UserDenied,
            -128);
        var deniedShared = InnvtSecureStorage.Create(deniedOptions, overrideMasterKeyProvider: denyingPrimary);

        await using (var deniedProvider = new DesktopSecureStorageService(deniedIdentity, deniedShared))
        {
            var key = "cloud-session.v1." + new string('F', 64);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => deniedProvider.SetAsync(key, "{\"a\":1}"));
            Assert.True(deniedProvider.IsKeychainAccessDenied);
            Assert.Throws<InvalidOperationException>(() => deniedProvider.RequireOriginalExistingReadAccess(new object(), deniedProvider));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => deniedProvider.SetAsync(key, "{\"a\":2}"));
            Assert.Equal(1, denyingPrimary.Calls);
        }
    }

    private sealed class FakeSharedMasterKeyProvider(
        InnvtSecureStorageCustodyMode custodyMode,
        Func<MasterKeyOutcome> outcomeFactory,
        MasterKeyCustodyStatus deleteStatus,
        int deleteOsStatus) : IMasterKeyProvider
    {
        public int Calls { get; private set; }
        public InnvtSecureStorageCustodyMode CustodyMode => custodyMode;

        public MasterKeyOutcome GetOrCreateMasterKey(InnvtAppIdentity identity, string accountName)
        {
            Calls++;
            return outcomeFactory();
        }

        public MasterKeyOutcome TryReadMasterKey(InnvtAppIdentity identity, string accountName)
        {
            Calls++;
            return outcomeFactory();
        }

        public bool TryDeleteMasterKey(
            InnvtAppIdentity identity,
            string accountName,
            out MasterKeyCustodyStatus status,
            out int osStatus)
        {
            status = deleteStatus;
            osStatus = deleteOsStatus;
            return false;
        }
    }
}
