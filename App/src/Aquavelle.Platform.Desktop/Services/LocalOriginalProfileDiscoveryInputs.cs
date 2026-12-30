// SPDX-License-Identifier: MPL-2.0

using System.Runtime.ExceptionServices;
using Aquavelle.Application.Recovery;
using Aquavelle.Application.Services;
using Innvt.Framework.Abstractions.Lifecycle;
using Innvt.Framework.Abstractions.Security;
using Innvt.Framework.Platform.Desktop.Storage.Darwin;

namespace Aquavelle.Platform.Desktop.Services;

/// <summary>
/// Bounded original discovery inputs composing Aquavelle's fixed root members, connected-draft
/// rules, and settings-recovery rules over the same <see cref="LocalOriginalProfileSqlScope"/>.
/// </summary>
/// <remarks>
/// Constructing or binding this adapter performs no file IO, SQLite open, Keychain read, or
/// directory provisioning. The caller owns native admission, backend/core lifecycle, and cleanup.
/// </remarks>
internal sealed class LocalOriginalProfileDiscoveryInputs :
    IOriginalProfileBaselineInputs,
    IOriginalProfileBaselineDiscoveryInputs,
    IOriginalContinuingProfileChildInputs,
    IOriginalBaselineCopiedMemberFactsInputs
{
    internal const int DefaultDraftDirectoryRuleId = 1;
    internal const int DefaultCommittedDraftRuleId = 2;
    internal const int DefaultPendingDraftRuleId = 3;
    internal const int DefaultLanguageRecoveryRuleId = 4;
    internal const int DefaultLanguagePackRecoveryRuleId = 5;
    internal const int DefaultPresentationRecoveryRuleId = 6;
    internal const int DefaultGatewayRecoveryRuleId = 7;

    private readonly LocalStorageIdentity _identity;
    private readonly object _ownerFrame;
    private readonly object _instance;
    private readonly object _providerOwnerFrame;
    private readonly Func<object?> _readProvider;
    private readonly ulong _bindingVersion;
    private readonly LocalOriginalProfileSqlScope _sqlScope;
    private readonly IOriginalContinuingProfileChildInputs? _continuation;
    private readonly Func<IOriginalBaselineFailureReceiver, Task<IOriginalBaselineReferenceCensus>>? _startCensus;
    private readonly Action? _checkInputsCurrent;
    private readonly Action? _checkPrivateOutputPolicy;
    private readonly Func<StartupDisposition>? _observeNonMigratingSchema;
    private readonly Action<IOriginalBaselineReferenceCensus>? _checkKeyUsabilityAndRecovery;

    internal LocalOriginalProfileDiscoveryInputs(
        LocalStorageIdentity identity,
        object originalOwnerFrame,
        object originalInstance,
        object originalProviderOwnerFrame,
        Func<object?> readOriginalProvider,
        ulong originalBindingVersion,
        LocalOriginalProfileSqlScope sameSqlScope,
        OriginalBaselineLimits limits,
        OriginalBaselineDiscoveryLimits discoveryLimits,
        OriginalBaselineDestinationSelection originalDestination,
        IReadOnlyList<object> fixedMemberReferences,
        IReadOnlyList<int> fixedMemberOutputSlots,
        IOriginalBaselineProviderPlanBinder providerPlanBinder,
        IOriginalContinuingProfileChildInputs? continuationScope = null,
        IReadOnlyList<string>? explicitOtherProfileLeaves = null,
        OriginalBaselineCopiedMemberFactsLimits? copiedFactsLimits = null,
        Func<IOriginalBaselineFailureReceiver, Task<IOriginalBaselineReferenceCensus>>? startExistingReferenceCensus = null,
        Action? checkInputsCurrent = null,
        Action? checkPrivateOutputPolicy = null,
        Func<StartupDisposition>? observeNonMigratingSchema = null,
        Action<IOriginalBaselineReferenceCensus>? checkExistingKeyUsabilityAndRecovery = null,
        bool requireExistingDatabaseMember = false,
        int draftDirectoryRuleId = DefaultDraftDirectoryRuleId,
        int committedDraftRuleId = DefaultCommittedDraftRuleId,
        int pendingDraftRuleId = DefaultPendingDraftRuleId,
        int languageRecoveryRuleId = DefaultLanguageRecoveryRuleId,
        int languagePackRecoveryRuleId = DefaultLanguagePackRecoveryRuleId,
        int presentationRecoveryRuleId = DefaultPresentationRecoveryRuleId,
        int gatewayRecoveryRuleId = DefaultGatewayRecoveryRuleId)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(originalOwnerFrame);
        ArgumentNullException.ThrowIfNull(originalInstance);
        ArgumentNullException.ThrowIfNull(originalProviderOwnerFrame);
        ArgumentNullException.ThrowIfNull(readOriginalProvider);
        ArgumentNullException.ThrowIfNull(sameSqlScope);
        ArgumentNullException.ThrowIfNull(originalDestination);
        ArgumentNullException.ThrowIfNull(fixedMemberReferences);
        ArgumentNullException.ThrowIfNull(fixedMemberOutputSlots);
        ArgumentNullException.ThrowIfNull(providerPlanBinder);
        if (originalBindingVersion == 0)
            throw new ArgumentOutOfRangeException(nameof(originalBindingVersion));

        _identity = identity;
        _ownerFrame = originalOwnerFrame;
        _instance = originalInstance;
        _providerOwnerFrame = originalProviderOwnerFrame;
        _readProvider = readOriginalProvider;
        _bindingVersion = originalBindingVersion;
        _sqlScope = sameSqlScope;
        _continuation = continuationScope;
        _startCensus = startExistingReferenceCensus;
        _checkInputsCurrent = checkInputsCurrent;
        _checkPrivateOutputPolicy = checkPrivateOutputPolicy;
        _observeNonMigratingSchema = observeNonMigratingSchema;
        _checkKeyUsabilityAndRecovery = checkExistingKeyUsabilityAndRecovery;

        Limits = limits;
        DiscoveryLimits = discoveryLimits;
        OriginalDestination = originalDestination;
        OriginalCopiedMemberFactsLimits = copiedFactsLimits ?? default;
        ExplicitOtherProfileLeaves = explicitOtherProfileLeaves is null
            ? Array.Empty<string>()
            : Array.AsReadOnly(explicitOtherProfileLeaves.ToArray());

        DiscoverySelection = CreateAquavelleDiscoverySelection(
            originalOwnerFrame,
            originalDestination,
            fixedMemberReferences,
            fixedMemberOutputSlots,
            providerPlanBinder,
            requireExistingDatabaseMember,
            draftDirectoryRuleId,
            committedDraftRuleId,
            pendingDraftRuleId,
            languageRecoveryRuleId,
            languagePackRecoveryRuleId,
            presentationRecoveryRuleId,
            gatewayRecoveryRuleId);
    }

    internal LocalStorageIdentity Identity => _identity;

    public object OriginalOwnerFrame => _ownerFrame;
    public object OriginalInstance => _instance;
    public object OriginalProviderOwnerFrame => _providerOwnerFrame;
    public object? OriginalProvider => _readProvider();
    public ulong OriginalBindingVersion => _bindingVersion;
    public OriginalBaselineLimits Limits { get; }
    public OriginalBaselineDestinationSelection OriginalDestination { get; }
    public IReadOnlyList<OriginalBaselineStorageMember> OriginalStorageMembers => DiscoverySelection.FixedStorageMembers;
    public IReadOnlyList<string> ExplicitOtherProfileLeaves { get; }
    public IReadOnlyList<IOriginalBaselineContribution> OriginalContributions => Array.Empty<IOriginalBaselineContribution>();

    // Same exact SQL scope instance governs both baseline capture and bounded nested discovery.
    public IOriginalBaselineConsistencyScope OriginalConsistencyScope => _sqlScope;
    public IOriginalBaselineDiscoveryConsistencyScope OriginalDiscoveryConsistencyScope => _sqlScope;

    public OriginalBaselineDiscoveryLimits DiscoveryLimits { get; }
    public OriginalBaselineDiscoverySelection DiscoverySelection { get; }
    public OriginalBaselineCopiedMemberFactsLimits OriginalCopiedMemberFactsLimits { get; }

    public object OriginalContinuingRecoveryOwner => RequireContinuation().OriginalContinuingRecoveryOwner;
    public object OriginalContinuationOperation => RequireContinuation().OriginalContinuationOperation;
    public Task OriginalContinuationFullTask => RequireContinuation().OriginalContinuationFullTask;

    public Task<IOriginalBaselineReferenceCensus> StartOriginalExistingReferenceCensus(IOriginalBaselineFailureReceiver actualErrors)
    {
        ArgumentNullException.ThrowIfNull(actualErrors);
        return _startCensus is not null
            ? _startCensus(actualErrors)
            : StartAquavelleProviderReferenceCensusAsync(actualErrors);
    }

    public void CheckOriginalInputsCurrent()
    {
        if (!Path.IsPathFullyQualified(_identity.DatabasePath) ||
            !string.Equals(Path.GetFileName(_identity.DatabasePath), _sqlScope.SelectedCurrentDataMember.SingleLeaf, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The profile database path no longer matches the selected CurrentData member.");
        }

        if (_readProvider() is DesktopSecureStorageService secureStorage)
        {
            secureStorage.CheckOriginalSensitiveReader(_providerOwnerFrame, secureStorage);
        }

        CheckOriginalPrivateOutputPolicy();
        _checkInputsCurrent?.Invoke();
    }

    public void CheckOriginalPrivateOutputPolicy()
    {
        ValidateSingleRelativeLeaf(OriginalDestination.ExistingConfidentialChildLeaf, nameof(OriginalDestination));
        foreach (var output in OriginalDestination.Outputs)
        {
            ValidateSingleRelativeLeaf(output.TemporaryLeaf, nameof(OriginalDestination));
            ValidateSingleRelativeLeaf(output.PublishedLeaf, nameof(OriginalDestination));
        }

        _checkPrivateOutputPolicy?.Invoke();
    }

    public StartupDisposition ObserveOriginalNonMigratingSchema() =>
        _observeNonMigratingSchema is not null
            ? _observeNonMigratingSchema()
            : _sqlScope.ObserveOriginalNonMigratingSchema();

    public void CheckOriginalExistingKeyUsabilityAndRecovery(IOriginalBaselineReferenceCensus sameCensus)
    {
        ArgumentNullException.ThrowIfNull(sameCensus);
        sameCensus.CheckOriginalContinuingCensus();

        foreach (var reference in sameCensus.ReceivedDistinctReferences)
        {
            if (reference.OriginalReference is AquavelleKeychainReference entry)
            {
                if (!string.Equals(entry.Service, _identity.CredentialService, StringComparison.Ordinal) ||
                    !DesktopSecureStorageService.IsCanonicalAquavelleProviderAccount(entry.Account))
                {
                    throw new InvalidOperationException("Refusing Keychain reference that fails canonical Aquavelle service/account validation.");
                }
            }
            else if (reference.OriginalReference is string account &&
                     !DesktopSecureStorageService.IsCanonicalAquavelleProviderAccount(account))
            {
                throw new InvalidOperationException("Refusing non-canonical Keychain account reference.");
            }
        }

        if (_readProvider() is DesktopSecureStorageService secureStorage)
        {
            secureStorage.RequireOriginalExistingReadAccess(_providerOwnerFrame, secureStorage);
        }

        _checkKeyUsabilityAndRecovery?.Invoke(sameCensus);
    }

    private Task<IOriginalBaselineReferenceCensus> StartAquavelleProviderReferenceCensusAsync(
        IOriginalBaselineFailureReceiver actualErrors)
    {
        try
        {
            if (_readProvider() is not DesktopSecureStorageService secureStorage)
                throw new InvalidOperationException("A live DesktopSecureStorageService provider is required for the reference census.");

            secureStorage.RequireOriginalExistingReadAccess(_providerOwnerFrame, secureStorage);
            var accounts = secureStorage.EnumerateValidatedKeychainAccountsNonInteractive();
            var accountSet = new HashSet<string>(accounts, StringComparer.Ordinal);

            VerifyCommittedDraftKeysPresent(_identity.ConnectedDraftsDirectory, accountSet);

            var references = new List<OriginalBaselineReference>(accounts.Count);
            foreach (var account in accounts)
            {
                var kind = DesktopSecureStorageService.IsCanonicalCloudSessionAccount(account)
                    ? OriginalBaselineContributionKind.ExistingCredential
                    : OriginalBaselineContributionKind.ProviderState;
                references.Add(new OriginalBaselineReference(
                    _providerOwnerFrame,
                    new AquavelleKeychainReference(secureStorage.CredentialService, account),
                    kind));
            }

            IOriginalBaselineReferenceCensus census = new AquavelleKeychainReferenceCensus(
                _providerOwnerFrame,
                secureStorage,
                references);
            return Task.FromResult(census);
        }
        catch (Exception error)
        {
            try { actualErrors.ReceiveOriginalFailure(this, error, null); }
            catch (Exception recorderError)
            {
                return Task.FromException<IOriginalBaselineReferenceCensus>(
                    new AggregateException(error, recorderError));
            }

            return Task.FromException<IOriginalBaselineReferenceCensus>(error);
        }
    }

    private static void VerifyCommittedDraftKeysPresent(string connectedDraftsDirectory, HashSet<string> keychainAccounts)
    {
        if (string.IsNullOrWhiteSpace(connectedDraftsDirectory) || !Directory.Exists(connectedDraftsDirectory))
            return;

        foreach (var path in Directory.EnumerateFiles(connectedDraftsDirectory))
        {
            var leaf = Path.GetFileName(path);
            if (!TryExtractCommittedDraftAccountPartition(leaf, out var partition))
                continue;

            var expectedKey = DesktopSecureStorageService.CloudDraftKeyPrefix + partition;
            if (!keychainAccounts.Contains(expectedKey))
            {
                throw new InvalidDataException(
                    $"Committed connected draft '{leaf}' is missing its canonical macOS Keychain key '{expectedKey}'.");
            }
        }
    }

    private static bool TryExtractCommittedDraftAccountPartition(string fileName, out string partition)
    {
        // Committed draft leaf format: <64-lower-hex>-<64-lower-hex>.draft (exact lowercase hex only, no .tmp suffix).
        partition = string.Empty;
        if (fileName.Length != 64 + 1 + 64 + 6 ||
            fileName[64] != '-' ||
            !fileName.EndsWith(".draft", StringComparison.Ordinal))
        {
            return false;
        }

        var firstHex = fileName.AsSpan(0, 64);
        var secondHex = fileName.AsSpan(65, 64);
        if (firstHex.ContainsAnyExcept(DesktopSecureStorageService.LowercaseHexAlphabet) ||
            secondHex.ContainsAnyExcept(DesktopSecureStorageService.LowercaseHexAlphabet))
        {
            return false;
        }

        partition = fileName[..64];
        return true;
    }

    private static void ValidateSingleRelativeLeaf(string leaf, string paramName)
    {
        if (string.IsNullOrWhiteSpace(leaf) ||
            Path.IsPathRooted(leaf) ||
            leaf is "." or ".." ||
            leaf.Contains('/') ||
            leaf.Contains('\\'))
        {
            throw new InvalidOperationException($"The private output leaf '{leaf}' is invalid ({paramName}).");
        }
    }

    internal sealed record AquavelleKeychainReference(string Service, string Account);

    private sealed class AquavelleKeychainReferenceCensus(
        object originalOwnerFrame,
        DesktopSecureStorageService provider,
        IReadOnlyList<OriginalBaselineReference> references) : IOriginalBaselineReferenceCensus
    {
        private bool _returned;
        public object OriginalOwnerFrame { get; } = originalOwnerFrame;
        public IReadOnlyList<OriginalBaselineReference> ReceivedDistinctReferences { get; } =
            Array.AsReadOnly(references.ToArray());

        public void CheckOriginalContinuingCensus()
        {
            if (_returned)
                throw new InvalidOperationException("The Keychain reference census read use has already returned.");
            provider.RequireOriginalExistingReadAccess(OriginalOwnerFrame, provider);
        }

        public void ReturnOriginalCensusReadUseOnce()
        {
            if (_returned)
                throw new InvalidOperationException("The Keychain reference census read use cannot replay.");
            _returned = true;
        }
    }

    public void CheckOriginalMutableUse(object sameOriginalOwnerFrame, object sameOriginalInstance, ulong sameOriginalBindingVersion) =>
        RequireContinuation().CheckOriginalMutableUse(sameOriginalOwnerFrame, sameOriginalInstance, sameOriginalBindingVersion);

    public void CheckOriginalMutableDrain(object sameOriginalOwnerFrame, object sameOriginalInstance, ulong sameOriginalBindingVersion) =>
        RequireContinuation().CheckOriginalMutableDrain(sameOriginalOwnerFrame, sameOriginalInstance, sameOriginalBindingVersion);

    public void CheckOriginalMutableReturn(object sameOriginalOwnerFrame, object sameOriginalInstance, ulong sameOriginalBindingVersion) =>
        RequireContinuation().CheckOriginalMutableReturn(sameOriginalOwnerFrame, sameOriginalInstance, sameOriginalBindingVersion);

    public void CheckOriginalNonReenteringContinuation(
        object sameOwner,
        object sameInstance,
        ulong sameVersion,
        object sameOperation,
        Task sameFullTask) =>
        RequireContinuation().CheckOriginalNonReenteringContinuation(sameOwner, sameInstance, sameVersion, sameOperation, sameFullTask);

    public void CheckOriginalIndependentContinuationJoin(
        object sameOwner,
        object sameInstance,
        ulong sameVersion,
        object sameOperation,
        Task sameFullTask) =>
        RequireContinuation().CheckOriginalIndependentContinuationJoin(sameOwner, sameInstance, sameVersion, sameOperation, sameFullTask);

    public void CheckOriginalChildPreparationEntry(
        object sameOwner,
        object sameInstance,
        ulong sameVersion,
        object sameGlobalOperation,
        Task sameGlobalFullTask,
        OriginalContinuingChildRequest sameRequest,
        ulong issuedChildId) =>
        RequireContinuation().CheckOriginalChildPreparationEntry(sameOwner, sameInstance, sameVersion, sameGlobalOperation, sameGlobalFullTask, sameRequest, issuedChildId);

    public void CheckOriginalIndependentPreparationJoin(
        object sameOwner,
        object sameInstance,
        ulong sameVersion,
        object sameGlobalOperation,
        Task sameGlobalFullTask,
        OriginalContinuingChildRequest sameRequest,
        ulong issuedChildId,
        Task samePreparationFullTask) =>
        RequireContinuation().CheckOriginalIndependentPreparationJoin(sameOwner, sameInstance, sameVersion, sameGlobalOperation, sameGlobalFullTask, sameRequest, issuedChildId, samePreparationFullTask);

    public void CheckOriginalChildAttachment(
        object sameOwner,
        object sameInstance,
        ulong sameVersion,
        object sameGlobalOperation,
        Task sameGlobalFullTask,
        OriginalContinuingChildRequest sameRequest,
        ulong issuedChildId,
        object sameChildOperation,
        Task actualChildFullTask) =>
        RequireContinuation().CheckOriginalChildAttachment(sameOwner, sameInstance, sameVersion, sameGlobalOperation, sameGlobalFullTask, sameRequest, issuedChildId, sameChildOperation, actualChildFullTask);

    public void CheckOriginalChildUse(
        object sameOwner,
        object sameInstance,
        ulong sameVersion,
        object sameGlobalOperation,
        Task sameGlobalFullTask,
        OriginalContinuingChildRequest sameRequest,
        ulong issuedChildId,
        object sameChildOperation,
        Task actualChildFullTask,
        OriginalContinuingChildUsePhase phase) =>
        RequireContinuation().CheckOriginalChildUse(sameOwner, sameInstance, sameVersion, sameGlobalOperation, sameGlobalFullTask, sameRequest, issuedChildId, sameChildOperation, actualChildFullTask, phase);

    public void CheckOriginalIndependentChildEnd(
        object sameOwner,
        object sameInstance,
        ulong sameVersion,
        object sameGlobalOperation,
        Task sameGlobalFullTask,
        OriginalContinuingChildRequest sameRequest,
        ulong issuedChildId,
        object sameChildOperation,
        Task actualChildFullTask) =>
        RequireContinuation().CheckOriginalIndependentChildEnd(sameOwner, sameInstance, sameVersion, sameGlobalOperation, sameGlobalFullTask, sameRequest, issuedChildId, sameChildOperation, actualChildFullTask);

    public void CheckOriginalIndependentConsumerEnd(
        object sameOwner,
        object sameInstance,
        ulong sameVersion,
        object sameGlobalOperation,
        Task sameGlobalFullTask,
        OriginalContinuingChildRequest sameRequest,
        ulong issuedChildId,
        object actualConsumerOperation,
        Task actualConsumerFullTask) =>
        RequireContinuation().CheckOriginalIndependentConsumerEnd(sameOwner, sameInstance, sameVersion, sameGlobalOperation, sameGlobalFullTask, sameRequest, issuedChildId, actualConsumerOperation, actualConsumerFullTask);

    public void CheckOriginalFinalChildReceptionBarrier(
        object sameOwner,
        object sameInstance,
        ulong sameVersion,
        object sameGlobalOperation,
        Task sameGlobalFullTask,
        ulong closingIssuedThrough) =>
        RequireContinuation().CheckOriginalFinalChildReceptionBarrier(sameOwner, sameInstance, sameVersion, sameGlobalOperation, sameGlobalFullTask, closingIssuedThrough);

    public void CheckOriginalContinuingRecoveryUse(
        object sameRecoveryOwner,
        object sameOwner,
        object sameInstance,
        ulong sameBindingVersion,
        object sameGlobalOperation,
        Task sameGlobalFullTask,
        OriginalContinuingChildRequest sameRequest,
        ulong sameChildId,
        int actualLegOrdinal,
        OriginalCompoundLegKind actualLegKind,
        OriginalCompoundIntentKind actualIntent,
        OriginalContinuingTargetToken sameTarget,
        OriginalContinuingRecoveryPhase phase) =>
        RequireContinuation().CheckOriginalContinuingRecoveryUse(sameRecoveryOwner, sameOwner, sameInstance, sameBindingVersion, sameGlobalOperation, sameGlobalFullTask, sameRequest, sameChildId, actualLegOrdinal, actualLegKind, actualIntent, sameTarget, phase);

    public void CheckOriginalIndependentCurrentRecoveryReturn(
        object sameRecoveryOwner,
        object sameOwner,
        object sameInstance,
        ulong sameBindingVersion,
        object sameGlobalOperation,
        Task sameGlobalFullTask,
        ulong closingTargetIssuedThrough,
        ulong closingStateRevision) =>
        RequireContinuation().CheckOriginalIndependentCurrentRecoveryReturn(sameRecoveryOwner, sameOwner, sameInstance, sameBindingVersion, sameGlobalOperation, sameGlobalFullTask, closingTargetIssuedThrough, closingStateRevision);

    internal static object[] CreateDistinctFixedReferences() =>
        [new(), new(), new(), new(), new(), new(), new()];

    internal static OriginalBaselineDiscoverySelection CreateAquavelleDiscoverySelection(
        object originalOwnerFrame,
        OriginalBaselineDestinationSelection originalDestination,
        IReadOnlyList<object> fixedMemberReferences,
        IReadOnlyList<int> fixedMemberOutputSlots,
        IOriginalBaselineProviderPlanBinder providerPlanBinder,
        bool requireExistingDatabaseMember = false,
        int draftDirectoryRuleId = DefaultDraftDirectoryRuleId,
        int committedDraftRuleId = DefaultCommittedDraftRuleId,
        int pendingDraftRuleId = DefaultPendingDraftRuleId,
        int languageRecoveryRuleId = DefaultLanguageRecoveryRuleId,
        int languagePackRecoveryRuleId = DefaultLanguagePackRecoveryRuleId,
        int presentationRecoveryRuleId = DefaultPresentationRecoveryRuleId,
        int gatewayRecoveryRuleId = DefaultGatewayRecoveryRuleId)
    {
        ArgumentNullException.ThrowIfNull(originalOwnerFrame);
        ArgumentNullException.ThrowIfNull(originalDestination);
        ArgumentNullException.ThrowIfNull(fixedMemberReferences);
        ArgumentNullException.ThrowIfNull(fixedMemberOutputSlots);
        ArgumentNullException.ThrowIfNull(providerPlanBinder);

        var initial = new OriginalBaselineDiscoverySelection([], [], providerPlanBinder);
        var withFixed = LocalProfileBaselineFixedStorageSelection.AppendRequiredFixedMembers(
            initial,
            originalOwnerFrame,
            fixedMemberReferences,
            fixedMemberOutputSlots,
            originalDestination);
        var withDrafts = LocalProfileBaselineDraftDiscoverySelection.AppendConnectedDraftRules(
            withFixed,
            draftDirectoryRuleId,
            committedDraftRuleId,
            pendingDraftRuleId);
        var composed = LocalProfileBaselineSettingsRecoverySelection.AppendSettingsRecoveryRules(
            withDrafts,
            languageRecoveryRuleId,
            languagePackRecoveryRuleId,
            presentationRecoveryRuleId,
            gatewayRecoveryRuleId);

        if (!requireExistingDatabaseMember)
            return composed;

        var fixedMembers = composed.FixedStorageMembers.ToArray();
        var db = fixedMembers[0];
        if (!string.Equals(db.SingleLeaf, "aquavelle.db", StringComparison.Ordinal))
            throw new InvalidOperationException("Expected 'aquavelle.db' as the primary fixed storage member.");

        fixedMembers[0] = new OriginalBaselineStorageMember(
            db.OriginalOwnerFrame,
            db.OriginalReference,
            db.SingleLeaf,
            db.Kind,
            OriginalBaselineAbsencePolicy.RefuseMissing,
            db.OutputSlot);

        return new OriginalBaselineDiscoverySelection(
            fixedMembers,
            composed.Rules.ToArray(),
            composed.OriginalProviderBinder);
    }

    internal static DarwinEntrySelection[] CreateRosterEntries(
        string sentinelLeaf,
        IReadOnlyList<OriginalBaselineStorageMember> fixedMembers,
        DarwinEntryIntent sentinelIntent = DarwinEntryIntent.ExistingOnly)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sentinelLeaf);
        ArgumentNullException.ThrowIfNull(fixedMembers);

        var roster = new DarwinEntrySelection[fixedMembers.Count + 1];
        roster[0] = new DarwinEntrySelection(
            sentinelLeaf,
            DarwinEntryRole.PersistentSentinel,
            sentinelIntent,
            DarwinOwnerSelection.EffectiveUserOnly);

        for (var i = 0; i < fixedMembers.Count; i++)
        {
            var member = fixedMembers[i];
            var intent = member.AbsencePolicy == OriginalBaselineAbsencePolicy.RefuseMissing
                ? DarwinEntryIntent.ExistingOnly
                : DarwinEntryIntent.PreserveAbsent;
            roster[i + 1] = new DarwinEntrySelection(
                member.SingleLeaf,
                DarwinEntryRole.Data,
                intent,
                DarwinOwnerSelection.EffectiveUserOnly);
        }

        return roster;
    }

    private IOriginalContinuingProfileChildInputs RequireContinuation() =>
        _continuation ?? throw new InvalidOperationException("No original continuing child continuation scope was supplied.");
}
