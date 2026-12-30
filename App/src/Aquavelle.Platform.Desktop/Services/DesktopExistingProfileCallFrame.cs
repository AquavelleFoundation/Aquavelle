// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Infrastructure.Recovery;
using Innvt.Framework.Abstractions.Lifecycle;
using Innvt.Framework.Platform.Desktop.Storage.Darwin;
using Innvt.Framework.Profile.Desktop.Storage;

namespace Aquavelle.Platform.Desktop.Services;

/// <summary>Original Desktop caller retention for one selected existing-profile construction.</summary>
/// <remarks>
/// This is an opt-in call frame, not the normal Program startup route or a profile controller.
/// The original caller supplies genuinely qualified options, SQL/domain/writer owners and the
/// same inert Desktop provider. Actual Desktop uses ContinuingExistingUnkeyedStore with null
/// early-key selection and this explicit unkeyed SQL scope; no absent/empty/first-use route is
/// supplied. The real ordinary full Task is already owned by the supplied continuation scope:
/// it excludes independent bootstrap/final callers and cannot reacquire a held coordinator gate.
/// Call methods only from that original serialized independent owner, retaining this frame and
/// every original outcome/partial on failure. No method creates, starts or joins a substitute
/// ordinary body, reopens the old writer registry or separately disposes the borrowed lease.
/// </remarks>
internal sealed class DesktopExistingProfileCallFrame
{
    private readonly DarwinColdProfileConstructionOptions _options;
    private readonly IDarwinContinuingExistingUnkeyedReadOnlyStoreScope _sql;
    private readonly IDarwinColdProfileDomainPolicy _domain;
    private readonly CooperatingProfileWriterRegistry _writers;
    private readonly DesktopSecureStorageService _expectedProvider;
    private readonly LocalOriginalProfileSqlScope? _selectedSql;
    private readonly InitialProfileBaselineMetadataBinder? _metadataBinder;
    private bool _creationAttempted, _captureReceptionAttempted, _bootstrapAttempted;

    internal InitialProfileBaselineMetadataBinder? DomainMetadataBinder => _metadataBinder;

    internal DarwinColdProfileConstruction? Construction { get; private set; }
    internal Task<IOriginalBaselineCapture>? CaptureFullTask { get; private set; }
    internal object? CapturedOriginalProvider { get; private set; }
    internal IProcessProfileLease? CapturedOriginalLease { get; private set; }
    internal IOriginalBaselineCapture? CapturedOriginalBaseline { get; private set; }
    internal StartupDisposition? CapturedOriginalStartup { get; private set; }
    internal IOriginalContinuingCompoundProviderBinding? CapturedOriginalBinding { get; private set; }
    internal bool CompletedCaptureReceived { get; private set; }
    internal bool BootstrapReturned { get; private set; }
    internal Task? ReturnFullTask { get; private set; }
    internal Task? LifecycleFullTask { get; private set; }

    internal DesktopExistingProfileCallFrame(DarwinColdProfileConstructionOptions actualUnkeyedOptions,
        IDarwinContinuingExistingUnkeyedReadOnlyStoreScope sameSql,
        IDarwinColdProfileDomainPolicy actualDomain, CooperatingProfileWriterRegistry sameWriters,
        DesktopSecureStorageService sameOriginalProvider,
        InitialProfileBaselineMetadataBinder? domainMetadataBinder = null)
    {
        ArgumentNullException.ThrowIfNull(actualUnkeyedOptions); ArgumentNullException.ThrowIfNull(sameSql);
        ArgumentNullException.ThrowIfNull(actualDomain); ArgumentNullException.ThrowIfNull(sameWriters);
        ArgumentNullException.ThrowIfNull(sameOriginalProvider);
        _options = actualUnkeyedOptions; _sql = sameSql; _domain = actualDomain;
        _writers = sameWriters; _expectedProvider = sameOriginalProvider;
        _metadataBinder = domainMetadataBinder;
    }

    internal DesktopExistingProfileCallFrame(DarwinColdProfileConstructionOptions actualUnkeyedOptions,
        LocalOriginalProfileSqlScope sameOwnedSql, IDarwinColdProfileDomainPolicy actualDomain,
        CooperatingProfileWriterRegistry sameWriters, DesktopSecureStorageService sameOriginalProvider,
        InitialProfileBaselineMetadataBinder? domainMetadataBinder = null)
        : this(actualUnkeyedOptions, (IDarwinContinuingExistingUnkeyedReadOnlyStoreScope)sameOwnedSql,
            actualDomain, sameWriters, sameOriginalProvider, domainMetadataBinder)
    { _selectedSql = sameOwnedSql ?? throw new ArgumentNullException(nameof(sameOwnedSql)); }

    internal void ConstructOnce()
    {
        if (_creationAttempted) throw new InvalidOperationException("This Desktop construction was already attempted.");
        _creationAttempted = true; // An unreceived constructor is not permission to create another frame.
        var actual = _selectedSql is { } selected
            ? DarwinColdProfileConstruction.CreateContinuingExistingProfile(_options, _sql, _domain, _writers,
                selected.SelectedCurrentDataMember, selected.MaximumSqlCheckAttempts)
            : DarwinColdProfileConstruction.CreateContinuingExistingProfile(_options, _sql, _domain, _writers);
        Construction = actual; // Retain the returned receiver BEFORE original construction callbacks/effects.
        _selectedSql?.BindOriginalConstructionOnce(actual);
        actual.ConstructOnce();
    }

    internal Task<IOriginalBaselineCapture> CaptureOnceAsync()
    {
        var actual = RequireConstruction().CaptureOnceAsync();
        CaptureFullTask = actual; // Exact original full capture Task, not an observer or replacement body.
        return actual;
    }

    /// <summary>Receive completed capture outputs independently, before any bootstrap return.</summary>
    /// <remarks>The baseline remains a loan within its genuine original dynamic scope. Reception
    /// grants no migration, frozen-state rebase or permission to reopen the supplied SQL owner.</remarks>
    internal void ReceiveOriginalCompletedCaptureOnce()
    {
        if (_captureReceptionAttempted) throw new InvalidOperationException("This Desktop capture reception was already attempted.");
        _captureReceptionAttempted = true; // A partial receive never authorizes another original borrow.
        var construction = RequireConstruction();
        var captureTask = CaptureFullTask ?? throw new InvalidOperationException("Original capture was not received.");
        construction.BorrowOriginalCompletedContinuingCapture(captureTask,
            out var provider, out var lease, out var baseline, out var startup);
        // Store every received alias before identity checks or any later original callback.
        CapturedOriginalProvider = provider; CapturedOriginalLease = lease;
        CapturedOriginalBaseline = baseline; CapturedOriginalStartup = startup;
        var binding = construction.OriginalContinuingCompoundProviderBinding;
        CapturedOriginalBinding = binding;
        if (!ReferenceEquals(provider, _expectedProvider))
            throw new InvalidOperationException("The captured provider differs from this original Desktop provider.");
        CompletedCaptureReceived = true;
    }

    /// <summary>Independent original bootstrap return after successful original output reception.</summary>
    internal void CompleteOriginalBootstrapReturnOnce()
    {
        if (_bootstrapAttempted) throw new InvalidOperationException("This Desktop bootstrap return was already attempted.");
        _bootstrapAttempted = true; // Includes a refused or partial attempt; it is not replayed.
        if (!CompletedCaptureReceived || CapturedOriginalBinding is not { } binding)
            throw new InvalidOperationException("Completed original capture outputs were not received.");
        var construction = RequireConstruction();
        if (!ReferenceEquals(construction.OriginalContinuingCompoundProviderBinding, binding))
            throw new InvalidOperationException("The original continuing binding is no longer available.");
        binding.CompleteOriginalBootstrapReturnOnce();
        BootstrapReturned = true;
        // Only now can the real owner hand this SAME binding to its genuine ordinary C2 body.
        // Cold SQL/baseline readers have ended; no later migration may reuse their borrowed aliases.
    }

    /// <summary>The independent original final caller enters after actual body/child custody settles.</summary>
    internal Task ReturnOnceAsync()
    {
        var construction = RequireConstruction();
        var actual = construction.ReturnOnceAsync();
        ReturnFullTask = actual; // Retain BEFORE the separate lifecycle getter can fail.
        var lifecycle = construction.OriginalLifecycleFullTask;
        LifecycleFullTask = lifecycle;
        return actual;
    }

    // Exact common Tasks are exposed for original independent joins. Their normal terminal result
    // supplies no hidden caller, native close, current-recovery or physical-resource retirement proof.
    private DarwinColdProfileConstruction RequireConstruction() => Construction
        ?? throw new InvalidOperationException("Original Desktop construction was not received.");
}
