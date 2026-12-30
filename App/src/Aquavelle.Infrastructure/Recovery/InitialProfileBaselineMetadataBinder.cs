// SPDX-License-Identifier: MPL-2.0
using System.Runtime.ExceptionServices;
using Innvt.Framework.Abstractions.Lifecycle;

namespace Aquavelle.Infrastructure.Recovery;

/// <summary>Appends one App initial metadata contribution at the actual additional-domain binder boundary.</summary>
/// <remarks>
/// The original public Desktop inputs invoke their provider binder first, then this adapter.
/// Select this exact instance as additionalDomainMetadataBinder and its exact selected copied-fact
/// limits in the same original options. The caller owns all native, SQL, provider, output, writer,
/// resource and eventual-return duties. This adapter creates no baseline, native source or discovery
/// proxy, and starts no capture or ordinary startup. No other contribution may follow its metadata.
/// </remarks>
public sealed class InitialProfileBaselineMetadataBinder : IOriginalBaselineProviderPlanBinder
{
    private readonly object _metadataOwner, _providerOwner;
    private readonly IOriginalBaselineConsistencyScope _scope;
    private readonly string _service;
    private readonly InitialProfileBaselineMetadataLimits _limits;
    private readonly int _outputSlot, _maximumRequests, _maximumPrefixBytes;
    private int _attempted;
    private Exception? _first, _later;

    public InitialProfileBaselineMetadataBinder(object originalMetadataOwnerFrame,
        object originalProviderOwnerFrame, IOriginalBaselineConsistencyScope sameOriginalConsistencyScope,
        string selectedCredentialService, InitialProfileBaselineMetadataLimits limits,
        int metadataOutputSlot, int maximumMemberRequests, int maximumPrefixBytes,
        OriginalBaselineCopiedMemberFactsLimits selectedCopiedMemberFactsLimits)
    {
        ArgumentNullException.ThrowIfNull(originalMetadataOwnerFrame);
        ArgumentNullException.ThrowIfNull(originalProviderOwnerFrame);
        ArgumentNullException.ThrowIfNull(sameOriginalConsistencyScope);
        ArgumentNullException.ThrowIfNull(selectedCredentialService);
        limits.Validate(); ArgumentOutOfRangeException.ThrowIfNegative(metadataOutputSlot);
        if (maximumMemberRequests < limits.MaximumMembers || maximumPrefixBytes is < 1 or > 65536
            || selectedCopiedMemberFactsLimits.MaximumMetadataPhases < 1
            || selectedCopiedMemberFactsLimits.MaximumRequestsPerMetadataPhase < maximumMemberRequests)
            throw new ArgumentOutOfRangeException(nameof(maximumMemberRequests), "Select and fund the actual same metadata phase and member-prefix request bounds.");
        _metadataOwner = originalMetadataOwnerFrame; _providerOwner = originalProviderOwnerFrame;
        _scope = sameOriginalConsistencyScope; _service = selectedCredentialService; _limits = limits;
        _outputSlot = metadataOutputSlot; _maximumRequests = maximumMemberRequests;
        _maximumPrefixBytes = maximumPrefixBytes; SelectedCopiedMemberFactsLimits = selectedCopiedMemberFactsLimits;
    }

    public OriginalBaselineCopiedMemberFactsLimits SelectedCopiedMemberFactsLimits { get; }
    public IOriginalBaselineReferenceCensus? OriginalCensus { get; private set; }
    public IOriginalBaselineDiscoveredStorageRoster? OriginalRoster { get; private set; }
    public IOriginalBaselineContributionPlanSink? OriginalSink { get; private set; }
    public object? OriginalBaselineOwner { get; private set; }
    public bool OriginalBaselineOwnerReceived { get; private set; }
    public ulong OriginalBindingVersion { get; private set; }
    public bool OriginalBindingVersionReceived { get; private set; }
    public int OriginalStorageMemberCount { get; private set; }
    public bool OriginalStorageMemberCountReceived { get; private set; }
    public bool ContributionConstructionEntered { get; private set; }
    public bool ContributionConstructionReturned { get; private set; }
    public InitialProfileBaselineMetadataContribution? Contribution { get; private set; }
    public bool ContributionReceptionEntered { get; private set; }
    public bool ContributionReceptionReturned { get; private set; }
    public Exception? FirstFailure => _first;
    public Exception? LaterFailure => _later;

    public void BindOriginalExistingContributions(IOriginalBaselineReferenceCensus sameCensus,
        IOriginalBaselineDiscoveredStorageRoster sameRoster, IOriginalBaselineContributionPlanSink fixedSink)
    {
        if (Interlocked.CompareExchange(ref _attempted, 1, 0) != 0)
        {
            var repeated = new InvalidOperationException("The original initial metadata bind cannot replay or reenter.");
            Interlocked.CompareExchange(ref _first, repeated, null); throw repeated;
        }
        // Retain every actually received callback receiver before a borrowed getter or allocation.
        OriginalCensus = sameCensus; OriginalRoster = sameRoster; OriginalSink = fixedSink;
        try
        {
            ArgumentNullException.ThrowIfNull(sameCensus); ArgumentNullException.ThrowIfNull(sameRoster);
            ArgumentNullException.ThrowIfNull(fixedSink);
            var owner = sameRoster.OriginalOwnerFrame;
            OriginalBaselineOwner = owner; OriginalBaselineOwnerReceived = true; ThrowFirst();
            OriginalBindingVersion = sameRoster.OriginalBindingVersion; OriginalBindingVersionReceived = true; ThrowFirst();
            OriginalStorageMemberCount = sameRoster.StorageMemberCount; OriginalStorageMemberCountReceived = true; ThrowFirst();
            if (owner is null || OriginalBindingVersion == 0
                || OriginalStorageMemberCount < 7 || OriginalStorageMemberCount > _limits.MaximumMembers) throw Invalid();
            ThrowFirst();
            ContributionConstructionEntered = true;
            var actual = new InitialProfileBaselineMetadataContribution(_metadataOwner, owner,
                _providerOwner, OriginalBindingVersion, _scope, _service, _limits,
                _outputSlot, _maximumRequests, _maximumPrefixBytes);
            Contribution = actual;
            ContributionConstructionReturned = true;
            // A changed/reentrant borrowed roster cannot silently become a new baseline.
            var currentOwner = sameRoster.OriginalOwnerFrame; ThrowFirst();
            if (!ReferenceEquals(currentOwner, OriginalBaselineOwner)) throw Invalid();
            var currentVersion = sameRoster.OriginalBindingVersion; ThrowFirst();
            if (currentVersion != OriginalBindingVersion) throw Invalid();
            var currentCount = sameRoster.StorageMemberCount; ThrowFirst();
            if (currentCount != OriginalStorageMemberCount) throw Invalid();
            ContributionReceptionEntered = true;
            fixedSink.ReceiveOriginalContribution(actual);
            ContributionReceptionReturned = true;
            ThrowFirst();
        }
        catch (Exception actual)
        {
            var earlier = Interlocked.CompareExchange(ref _first, actual, null);
            if (earlier is not null && !ReferenceEquals(earlier, actual)) Interlocked.CompareExchange(ref _later, actual, null);
            ExceptionDispatchInfo.Throw(_first!);
        }
    }

    private void ThrowFirst() { if (_first is { } first) ExceptionDispatchInfo.Throw(first); }
    private static InvalidOperationException Invalid() => new("The actual initial metadata roster owner, binding or bounded member count differs.");
}
