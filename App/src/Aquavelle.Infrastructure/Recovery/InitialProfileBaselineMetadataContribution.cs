// SPDX-License-Identifier: MPL-2.0
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using Innvt.Framework.Abstractions.Lifecycle;

namespace Aquavelle.Infrastructure.Recovery;

/// <summary>Writes an initial snapshot from the same original late metadata callback.</summary>
/// <remarks>
/// Uses the public original metadata sink during its same active late callback.
/// The App's InitialProfileBaselineMetadataBinder appends this same contribution after the
/// common original provider binder. The real caller selects and funds the same metadata
/// phase/request capacities, and retains the original sealed-plan,
/// consistency, provider, namespace, writer, output and full-operation owners. No factory or
/// composition is supplied here. In particular, a sealed plan cannot be supplied at construction:
/// this contribution is itself part of that plan. It receives the plan only in its late callback.
/// Initial identifiers and copied bytes describe that sample only. They do not establish key
/// usability, later rotations/deletions, final publication, recovery or migration authority.
/// </remarks>
public sealed class InitialProfileBaselineMetadataContribution :
    IOriginalBaselineContribution, IOriginalBaselineContributionCapture
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private readonly object _baselineOwner, _providerOwner;
    private readonly ulong _bindingVersion;
    private readonly IOriginalBaselineConsistencyScope _scope;
    private readonly string _service;
    private readonly InitialProfileBaselineMetadataLimits _limits;
    private readonly int _maximumRequests;
    private readonly byte[] _prefix;
    private readonly OriginalBaselineDiscoveredStorageMember[] _members;
    private readonly OriginalBaselineCopiedMemberFacts[] _facts;
    private readonly string?[] _hashes;
    private readonly IOriginalBaselineContribution?[] _contributions;
    private readonly OriginalBaselineProviderLogicalMetadataReceiver[] _receivers;
    private readonly byte[][] _services, _accounts;
    private readonly OriginalBaselineProviderLogicalMetadataObservation[] _observations;
    private readonly int[] _actualSlots;
    private readonly TaskCompletionSource<IOriginalBaselineContributionCapture> _capture =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private IOriginalBaselineFailureReceiver? _errors;
    private byte[]? _metadata;
    private IncrementalHash? _actualHash;
    private Exception? _first, _later, _recorderFailure;
    private bool _started, _copyAttempted, _returned;
    private int _active, _requests, _memberCount, _providerCount, _slotCount, _phase = -1;

    public InitialProfileBaselineMetadataContribution(object originalOwnerFrame, object originalBaselineOwnerFrame,
        object originalProviderOwnerFrame, ulong originalBindingVersion,
        IOriginalBaselineConsistencyScope originalConsistencyScope, string selectedCredentialService,
        InitialProfileBaselineMetadataLimits limits, int outputSlot, int maximumMemberRequests, int maximumPrefixBytes)
    {
        OriginalOwnerFrame = originalOwnerFrame; _baselineOwner = originalBaselineOwnerFrame;
        _providerOwner = originalProviderOwnerFrame;
        _scope = originalConsistencyScope; _service = selectedCredentialService; _bindingVersion = originalBindingVersion;
        _limits = limits; OutputSlot = outputSlot; _maximumRequests = maximumMemberRequests;
        ArgumentNullException.ThrowIfNull(originalOwnerFrame); ArgumentNullException.ThrowIfNull(originalBaselineOwnerFrame);
        ArgumentNullException.ThrowIfNull(originalProviderOwnerFrame);
        ArgumentNullException.ThrowIfNull(originalConsistencyScope); ArgumentNullException.ThrowIfNull(selectedCredentialService);
        limits.Validate(); ArgumentOutOfRangeException.ThrowIfNegative(outputSlot);
        if (maximumMemberRequests < limits.MaximumMembers || maximumPrefixBytes is < 1 or > 65536)
            throw new ArgumentOutOfRangeException(nameof(maximumMemberRequests));
        // Explicit bounded own storage only; these allocations do not fund opaque original work.
        _prefix = new byte[maximumPrefixBytes];
        _members = new OriginalBaselineDiscoveredStorageMember[limits.MaximumMembers];
        _facts = new OriginalBaselineCopiedMemberFacts[limits.MaximumMembers]; _hashes = new string?[limits.MaximumMembers];
        _contributions = new IOriginalBaselineContribution?[limits.MaximumProviders];
        _receivers = new OriginalBaselineProviderLogicalMetadataReceiver[limits.MaximumProviders];
        _services = new byte[limits.MaximumProviders][]; _accounts = new byte[limits.MaximumProviders][];
        _observations = new OriginalBaselineProviderLogicalMetadataObservation[limits.MaximumProviders];
        _actualSlots = new int[checked(limits.MaximumMembers + limits.MaximumProviders + 1)];
        for (var i = 0; i < _receivers.Length; i++)
        {
            _receivers[i] = new(originalOwnerFrame);
            _services[i] = new byte[1024]; _accounts[i] = new byte[1024];
        }
    }

    public object OriginalOwnerFrame { get; }
    public object OriginalReference => this;
    public OriginalBaselineContributionKind Kind => OriginalBaselineContributionKind.RequiredMetadata;
    public OriginalBaselineContributionMode Mode => OriginalBaselineContributionMode.PrivateCopy;
    public int OutputSlot { get; }
    public Task<IOriginalBaselineContributionCapture> OriginalCaptureTask => _capture.Task;
    public IOriginalBaselineByteSink? OriginalOutput { get; private set; }
    public IOriginalBaselineSealedPlan? OriginalSealedPlan { get; private set; }
    public InitialProfileBaselineManifest? InitialSnapshot { get; private set; }
    public bool MetadataWriteReturned { get; private set; }
    public int MemberRequestAttempts => _requests;
    public Exception? FirstFailure => _first;
    public Exception? LaterFailure => _later;
    public Exception? FailureRecorderFailure => _recorderFailure;
    internal ReadOnlyMemory<byte> ActualPrefixDestination => _prefix;
    internal ReadOnlyMemory<byte> ActualServiceDestination(int index) => _services[index];
    internal ReadOnlyMemory<byte> ActualAccountDestination(int index) => _accounts[index];
    internal OriginalBaselineProviderLogicalMetadataObservation ActualProviderObservation(int index) => _observations[index];

    public Task<IOriginalBaselineContributionCapture> StartOriginalCapture(IOriginalBaselineFailureReceiver actualErrors)
    {
        ArgumentNullException.ThrowIfNull(actualErrors); Enter();
        try
        {
            if (_started) throw Invalid();
            _started = true; _errors = actualErrors;
            // Core starts the real contributions before its synchronous capture scope.
            // No final-plan read, provider projection, hash or serialization occurs here.
            _capture.SetResult(this); return _capture.Task;
        }
        finally { Leave(); }
    }

    public void CheckOriginalCurrentness()
    {
        Enter();
        try { RequireReadUse(); try { _scope.CheckOriginalContinuingScope(); RequireReadUse(); } catch (Exception error) { Retain(error); ExceptionDispatchInfo.Throw(_first!); } }
        finally { Leave(); }
    }

    public void InvokeOriginalConfidentialCopy(IOriginalBaselineByteSink exactOutput)
    {
        ArgumentNullException.ThrowIfNull(exactOutput); Enter();
        try
        {
            RequireReadUse(); if (_copyAttempted) throw Invalid();
            _copyAttempted = true; OriginalOutput = exactOutput; // Attempt and receiver before any opaque call.
            try
            {
                _scope.CheckOriginalContinuingScope(); RequireReadUse();
                if (exactOutput is not IOriginalBaselineCopiedMemberFacts copied) throw Invalid();
                // The public Desktop construction does not expose its internal discovery source.
                // Receive the actual sealed plan from the first same-sink fact and retain that
                // fact before reading the plan. The same row is validated below, never reread.
                ClaimRequest(); _facts[0] = copied.ReadOriginalCopiedMemberFacts(OriginalOwnerFrame, 0);
                var plan = _facts[0].SameSealedPlan; OriginalSealedPlan = plan;
                if (plan is null || !ReferenceEquals(plan.OriginalOwnerFrame, _baselineOwner)
                    || plan.OriginalBindingVersion != _bindingVersion) throw Invalid();
                _memberCount = plan.StorageMemberCount;
                var contributionCount = plan.ContributionCount;
                if (_memberCount < 7 || _memberCount > _limits.MaximumMembers || contributionCount < 1
                    || contributionCount > checked(_limits.MaximumProviders + 1)
                    || !ReferenceEquals(plan.ReadContribution(contributionCount - 1), this)) throw Invalid();
                _providerCount = contributionCount - 1;
                long total = 0;
                for (var i = 0; i < _memberCount; i++)
                {
                    _members[i] = plan.ReadStorageMember(i);
                    if (i != 0) { ClaimRequest(); _facts[i] = copied.ReadOriginalCopiedMemberFacts(OriginalOwnerFrame, i); }
                    ValidateFacts(plan, exactOutput, i);
                    var facts = _facts[i];
                    if (facts.Disposition == OriginalBaselineCopiedMemberDisposition.KnownAbsent) continue;
                    if (facts.KnownWrittenBytes > long.MaxValue || facts.KnownWrittenBytes > (ulong)(_limits.MaximumTotalFileBytes - total)) throw Invalid();
                    total += checked((long)facts.KnownWrittenBytes); AddSlot(facts.OutputSlot);
                    _hashes[i] = HashPrefixes(copied, i);
                }
                var providers = new InitialProfileBaselineProvider[_providerCount];
                for (var i = 0; i < _providerCount; i++)
                {
                    var contribution = plan.ReadContribution(i); _contributions[i] = contribution;
                    if (contribution is not IOriginalBaselineProviderLogicalMetadata metadata
                        || contribution.Kind != OriginalBaselineContributionKind.ExistingCredential
                        || contribution.Mode != OriginalBaselineContributionMode.PrivateCopy
                        || !ReferenceEquals(contribution.OriginalOwnerFrame, _providerOwner)) throw Invalid();
                    var observation = metadata.CopyOriginalReceivedLogicalMetadata(exactOutput, _receivers[i], _services[i], _accounts[i]);
                    _observations[i] = observation;
                    ValidateProvider(plan, exactOutput, contribution, observation, i);
                    AddSlot(observation.ProviderOutputSlot);
                    providers[i] = new(i, observation.ProviderOutputSlot,
                        StrictUtf8.GetString(_services[i], 0, observation.ServiceBytes),
                        StrictUtf8.GetString(_accounts[i], 0, observation.AccountBytes));
                }
                AddSlot(OutputSlot);
                if (plan.ActiveOutputCount != _slotCount) throw Invalid();
                for (var i = 0; i < _slotCount; i++)
                {
                    var slot = plan.ReadActiveOutputSlot(i);
                    if (Array.IndexOf(_actualSlots, slot, 0, _slotCount) < 0) throw Invalid();
                    for (var previous = 0; previous < i; previous++) if (plan.ReadActiveOutputSlot(previous) == slot) throw Invalid();
                }
                var members = new InitialProfileBaselineMember[_memberCount];
                for (var i = 0; i < _memberCount; i++)
                {
                    var member = _members[i]; var facts = _facts[i];
                    var path = StrictUtf8.GetString(member.RawRelativePathUtf8.Span);
                    var fileClass = InitialProfileBaselineManifestCodec.ClassifyPath(path);
                    ValidateMemberSpellingAndKind(member, path, fileClass);
                    var key = InitialProfileBaselineManifestCodec.GetDraftKeyName(path);
                    var present = facts.Disposition == OriginalBaselineCopiedMemberDisposition.CopiedPresent;
                    var association = key is null || !present ? InitialDraftKeyAssociation.NotApplicable
                        : providers.Any(provider => provider.Service == _service && provider.Name == key)
                            ? InitialDraftKeyAssociation.ExactKeyReceived : InitialDraftKeyAssociation.ExactKeyNotInInitialProviderRoster;
                    members[i] = new(i, path, fileClass,
                        present ? InitialProfileBaselinePresence.CopiedPresent : InitialProfileBaselinePresence.KnownAbsent,
                        member.OutputSlot, present ? facts.OutputSlot : null, member.ParentDirectoryIndex,
                        member.AbsenceAncestorDirectoryIndex, present ? checked((long)facts.KnownWrittenBytes) : null,
                        _hashes[i], association, key);
                }
                InitialSnapshot = InitialProfileBaselineManifestCodec.Create(_service, _bindingVersion, _phase, OutputSlot, members, providers, _limits);
                _metadata = InitialProfileBaselineManifestCodec.Serialize(InitialSnapshot, _limits);
                _scope.CheckOriginalContinuingScope(); RequireReadUse();
                exactOutput.WriteOriginalBytes(_metadata); MetadataWriteReturned = true;
                _scope.CheckOriginalContinuingScope(); RequireReadUse();
            }
            catch (Exception error) { Retain(error); ExceptionDispatchInfo.Throw(_first!); }
        }
        finally { Leave(); }
    }

    private void ValidateFacts(IOriginalBaselineSealedPlan plan, IOriginalBaselineByteSink sink, int index)
    {
        var member = _members[index]; var facts = _facts[index];
        if (!ReferenceEquals(member.OriginalOwnerFrame, facts.OriginalMemberOwner)
            || !ReferenceEquals(member.OriginalReference, facts.OriginalMemberReference)
            || !ReferenceEquals(facts.OriginalBaselineOwnerFrame, _baselineOwner) || !ReferenceEquals(facts.SameSealedPlan, plan)
            || !ReferenceEquals(facts.SameMetadataSink, sink) || facts.OriginalBindingVersion != _bindingVersion
            || facts.MemberIndex != index || facts.MetadataPhaseOrdinal < 0 || facts.AcceptedPrefixCount < 0) throw Invalid();
        if (_phase < 0) _phase = facts.MetadataPhaseOrdinal;
        if (_phase != facts.MetadataPhaseOrdinal) throw Invalid();
        if (member.ConfirmedAbsent)
        {
            if (member.AbsencePolicy != OriginalBaselineAbsencePolicy.PreserveConfirmedAbsent
                || facts.Disposition != OriginalBaselineCopiedMemberDisposition.KnownAbsent || facts.OutputSlot != -1
                || facts.KnownWrittenBytes != 0 || facts.AcceptedPrefixCount != 0) throw Invalid();
        }
        else if (facts.Disposition != OriginalBaselineCopiedMemberDisposition.CopiedPresent
            || facts.OutputSlot != member.OutputSlot || facts.OutputSlot < 0
            || (facts.KnownWrittenBytes == 0) != (facts.AcceptedPrefixCount == 0)) throw Invalid();
    }

    private string HashPrefixes(IOriginalBaselineCopiedMemberFacts copied, int memberIndex)
    {
        _actualHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Exception? failure = null; string? digest = null;
        try
        {
            var facts = _facts[memberIndex]; ulong total = 0;
            if (facts.AcceptedPrefixCount > _maximumRequests - _requests) throw Invalid();
            for (var prefix = 0; prefix < facts.AcceptedPrefixCount; prefix++)
            {
                ClaimRequest();
                var count = copied.CopyOriginalAcceptedMemberPrefix(OriginalOwnerFrame, memberIndex, prefix, _prefix, 0);
                if (count <= 0 || count > _prefix.Length || (ulong)count > facts.KnownWrittenBytes - total) throw Invalid();
                _actualHash.AppendData(_prefix, 0, count); total += checked((ulong)count);
            }
            if (total != facts.KnownWrittenBytes) throw Invalid();
            digest = Convert.ToHexStringLower(_actualHash.GetHashAndReset());
        }
        catch (Exception error) { failure = error; Retain(error); }
        try { _actualHash.Dispose(); }
        catch (Exception error) { Retain(error); failure ??= error; }
        if (failure is not null) ExceptionDispatchInfo.Throw(_first!);
        return digest!;
    }

    private void ValidateProvider(IOriginalBaselineSealedPlan plan, IOriginalBaselineByteSink sink,
        IOriginalBaselineContribution contribution, OriginalBaselineProviderLogicalMetadataObservation value, int ordinal)
    {
        if (!ReferenceEquals(value.OriginalBaselineOwnerFrame, _baselineOwner) || !ReferenceEquals(value.OriginalProviderOwnerFrame, _providerOwner)
            || !ReferenceEquals(value.SameSealedPlan, plan) || !ReferenceEquals(value.SameContribution, contribution)
            || !ReferenceEquals(value.SameOpaqueRowReference, contribution.OriginalReference)
            || !ReferenceEquals(value.ActualReceiver, _receivers[ordinal]) || !ReferenceEquals(value.SameMetadataSink, sink)
            || value.OriginalBindingVersion != _bindingVersion || value.ProviderOutputSlot != contribution.OutputSlot
            || value.ProviderOutputSlot < 0 || value.MetadataOutputSlot != OutputSlot || value.MetadataPhaseOrdinal != _phase
            || value.SampleKind != OriginalBaselineProviderMetadataSampleKind.InitialReceivedBaselineSample
            || value.ServiceBytes is < 1 or > 1024 || value.AccountBytes is < 1 or > 1024 || value.ProviderContributionIndex < 0) throw Invalid();
        // The returned provider-local index is retained, never relabelled as the sealed plan ordinal.
        for (var i = 0; i < ordinal; i++)
            if (_observations[i].ProviderContributionIndex == value.ProviderContributionIndex
                || ReferenceEquals(_contributions[i], contribution)
                || ReferenceEquals(_observations[i].SameOpaqueRowReference, value.SameOpaqueRowReference)) throw Invalid();
    }

    private static void ValidateMemberSpellingAndKind(OriginalBaselineDiscoveredStorageMember member, string path,
        InitialProfileBaselineFileClass fileClass)
    {
        var leaf = StrictUtf8.GetString(member.RawSingleLeafUtf8.Span);
        if (leaf != path[(path.LastIndexOf('/') + 1)..]) throw Invalid();
        var draft = fileClass is InitialProfileBaselineFileClass.CommittedDraft or InitialProfileBaselineFileClass.PendingDraft;
        if (draft ? member.CapturedTokenOffset != 0 || member.CapturedTokenBytes != 64
            : member.CapturedTokenBytes != 0) throw Invalid();
        var expected = fileClass switch
        {
            InitialProfileBaselineFileClass.DatabaseWal => OriginalBaselineMemberKind.Wal,
            InitialProfileBaselineFileClass.DatabaseShm => OriginalBaselineMemberKind.Shm,
            InitialProfileBaselineFileClass.PendingDraft or InitialProfileBaselineFileClass.PendingLanguage
                or InitialProfileBaselineFileClass.PendingLanguagePack or InitialProfileBaselineFileClass.PendingPresentation
                or InitialProfileBaselineFileClass.PendingGateway => OriginalBaselineMemberKind.RecoveryData,
            _ => OriginalBaselineMemberKind.CurrentData
        };
        if (member.Kind != expected) throw Invalid();
    }

    private void ClaimRequest() { if (_requests == _maximumRequests) throw Invalid(); _requests++; }
    private void AddSlot(int slot)
    {
        if (slot < 0 || _slotCount == _actualSlots.Length || Array.IndexOf(_actualSlots, slot, 0, _slotCount) >= 0) throw Invalid();
        _actualSlots[_slotCount++] = slot;
    }
    public void VerifyOriginalRetainedRecovery() => throw new NotSupportedException("An initial metadata copy supplies no retained-in-place recovery authority.");
    public void ReturnOriginalBaselineReadUseOnce()
    {
        Enter();
        try { if (!_started || !_capture.Task.IsCompletedSuccessfully || _returned) throw Invalid(); _returned = true; }
        finally { Leave(); }
    }
    private void RequireReadUse()
    {
        if (_first is not null) ExceptionDispatchInfo.Throw(_first);
        if (!_started || !_capture.Task.IsCompletedSuccessfully || _returned) throw Invalid();
    }
    private void Retain(Exception error)
    {
        var earlier = Interlocked.CompareExchange(ref _first, error, null);
        if (earlier is not null)
        {
            if (!ReferenceEquals(earlier, error)) Interlocked.CompareExchange(ref _later, error, null);
            return;
        }
        // FIRST is retained before the one optional recorder callback. An unreceived
        // recorder is not invoked; a recorder that reenters sees FIRST and cannot recurse.
        if (Volatile.Read(ref _errors) is not { } actualErrors) return;
        try { actualErrors.ReceiveOriginalFailure(this, error, null); }
        catch (Exception recorder) { Interlocked.CompareExchange(ref _recorderFailure, recorder, null); }
    }
    private void Enter()
    {
        if (Interlocked.CompareExchange(ref _active, 1, 0) == 0) return;
        var refusal = Invalid(); Retain(refusal); throw refusal;
        // The refused caller never owns or releases the outer active claim.
    }
    private void Leave() => Volatile.Write(ref _active, 0);
    private static InvalidOperationException Invalid() => new("The original initial metadata source is unsupported, spent, inconsistent or held.");
}
