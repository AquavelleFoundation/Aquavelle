// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Innvt.Framework.Platform.iOS.Storage;

namespace Aquavelle.Platform.iOS.Services;

/// <summary>
/// Availability and ABI 1 contract report for the statically linked iOS profile I/O archive
/// (<c>libinnvt_profile_ios.a</c>).
/// </summary>
public sealed record IosProfileNativeProbeReport(
    bool IsEnabledByDefault,
    bool IsSupportedPlatform,
    bool AbiContractValid,
    bool NativeProbeInvoked,
    bool Succeeded,
    uint? ProcessUid,
    uint? EffectiveUid,
    string? Detail);

/// <summary>
/// Fail-closed, disabled-by-default iOS ABI 1 profile admission wrapper over
/// <see cref="IosProfileNativeSupplier"/> for <c>ios-arm64</c> and <c>iossimulator-arm64</c>.
/// </summary>
public static class IosProfileNativeAdmission
{
    public const bool DefaultEnabled = false;

    public delegate int NativeProfileOperation(out IosProfileNativeResult result);

    private static readonly string[] ExpectedExportNames =
    [
        "innvt_ios_profile_getuid_v1",
        "innvt_ios_profile_geteuid_v1",
        "innvt_ios_profile_open_root_directory_v1",
        "innvt_ios_profile_open_child_directory_v1",
        "innvt_ios_profile_fstat_v1",
        "innvt_ios_profile_child_nofollow_stat_v1",
        "innvt_ios_profile_open_existing_readonly_v1",
        "innvt_ios_profile_open_existing_sentinel_v1",
        "innvt_ios_profile_create_sentinel_exclusive_v1",
        "innvt_ios_profile_try_exclusive_lock_v1",
        "innvt_ios_profile_close_once_v1",
        "innvt_ios_profile_fsync_parent_v1",
    ];

    public static bool IsSupportedIosRuntime =>
        OperatingSystem.IsIOS() &&
        !OperatingSystem.IsMacCatalyst() &&
        RuntimeInformation.ProcessArchitecture == Architecture.Arm64;

    /// <summary>
    /// Verifies that the referenced <see cref="IosProfileNativeSupplier"/> and wire struct
    /// <see cref="IosProfileNativeResult"/> match the frozen 512-byte, 12-export ABI 1 contract.
    /// </summary>
    public static bool ValidateAbi1Contract(out string? errorMessage)
    {
        var expectedAbiVersion = IosProfileNativeSupplier.ExpectedAbiVersion;
        if (expectedAbiVersion != 1u)
        {
            errorMessage = $"Expected iOS profile ABI version 1, observed {expectedAbiVersion}.";
            return false;
        }

        var expectedWireResultBytes = IosProfileNativeSupplier.ExpectedWireResultBytes;
        if (expectedWireResultBytes != 512)
        {
            errorMessage = $"Expected iOS profile wire result size 512 bytes, observed {expectedWireResultBytes}.";
            return false;
        }

        var managedSize = Unsafe.SizeOf<IosProfileNativeResult>();
        if (managedSize != IosProfileNativeSupplier.ExpectedWireResultBytes)
        {
            errorMessage = $"IosProfileNativeResult size mismatch: expected {IosProfileNativeSupplier.ExpectedWireResultBytes} bytes, observed {managedSize}.";
            return false;
        }

        if (!string.Equals(IosProfileNativeSupplier.ExpectedLibraryFileName, "libinnvt_profile_ios.a", StringComparison.Ordinal) ||
            !string.Equals(IosProfileNativeSupplier.NativeLibraryName, "__Internal", StringComparison.Ordinal) ||
            !string.Equals(IosProfileNativeSupplier.TargetDeviceRid, "ios-arm64", StringComparison.Ordinal) ||
            !string.Equals(IosProfileNativeSupplier.TargetSimulatorRid, "iossimulator-arm64", StringComparison.Ordinal) ||
            !string.Equals(IosProfileNativeSupplier.ExpectedMinimumOs, "15.0", StringComparison.Ordinal) ||
            IosProfileNativeSupplier.MaxLeafBytes != 256)
        {
            errorMessage = "iOS profile supplier metadata constants do not match frozen ABI 1 specification.";
            return false;
        }

        var exports = IosProfileNativeSupplier.ExpectedExports;
        if (IosProfileNativeSupplier.ExpectedExportCount != ExpectedExportNames.Length ||
            exports.Count != ExpectedExportNames.Length)
        {
            errorMessage = $"Expected {ExpectedExportNames.Length} iOS profile exports, observed {exports.Count}.";
            return false;
        }

        var unique = new HashSet<string>(exports, StringComparer.Ordinal);
        if (unique.Count != ExpectedExportNames.Length)
        {
            errorMessage = "iOS profile supplier ExpectedExports contains duplicate export names.";
            return false;
        }

        foreach (var required in ExpectedExportNames)
        {
            if (!unique.Contains(required))
            {
                errorMessage = $"iOS profile supplier ExpectedExports is missing required export '{required}'.";
                return false;
            }
        }

        errorMessage = null;
        return true;
    }

    /// <summary>
    /// Validates a staged <c>libinnvt_profile_ios.a</c> path fail-closed after checking ABI 1 contract invariants.
    /// </summary>
    public static bool TryValidateStagedLibraryPath(
        string candidateLibraryPath,
        [NotNullWhen(true)] out string? exactLibraryPath,
        out string? errorMessage)
    {
        exactLibraryPath = null;
        if (!ValidateAbi1Contract(out errorMessage))
            return false;

        return IosProfileNativeSupplier.TryValidateStagedLibraryPath(
            candidateLibraryPath,
            out exactLibraryPath,
            out errorMessage);
    }

    /// <summary>
    /// Executes a single <see cref="IosProfileNativeSupplier"/> ABI 1 P/Invoke operation fail-closed,
    /// checking runtime eligibility, ABI contract, control status, wire record header, and zero-filled reserved bytes.
    /// </summary>
    public static bool TryExecuteOperation(
        NativeProfileOperation operation,
        out IosProfileNativeResult result,
        out string? errorMessage)
    {
        ArgumentNullException.ThrowIfNull(operation);
        result = default;

        if (!IsSupportedIosRuntime)
        {
            errorMessage = "iOS native profile admission requires ios-arm64 or iossimulator-arm64.";
            return false;
        }

        if (!ValidateAbi1Contract(out errorMessage))
            return false;

        int controlStatus;
        try
        {
            controlStatus = operation(out result);
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException or BadImageFormatException or InvalidOperationException or ArgumentException)
        {
            result = default;
            errorMessage = ex.Message;
            return false;
        }

        if (controlStatus != IosProfileNativeSupplier.ControlCompleted)
        {
            errorMessage = controlStatus switch
            {
                IosProfileNativeSupplier.ControlOutputInvalid => "iOS native profile call rejected output buffer (ControlOutputInvalid).",
                IosProfileNativeSupplier.ControlInputInvalid => "iOS native profile call rejected input parameters (ControlInputInvalid).",
                IosProfileNativeSupplier.ControlAbiUnsupported => "iOS native profile call reported unsupported ABI version (ControlAbiUnsupported).",
                _ => $"iOS native profile call returned unexpected control status {controlStatus}."
            };
            return false;
        }

        if (result.Version != IosProfileNativeSupplier.ExpectedAbiVersion ||
            result.Bytes != (uint)IosProfileNativeSupplier.ExpectedWireResultBytes ||
            !result.ReservedHeaderFieldsAreZero)
        {
            errorMessage = $"iOS native profile wire record failed ABI 1 header/reserved validation (version={result.Version}, bytes={result.Bytes}).";
            return false;
        }

        errorMessage = null;
        return true;
    }

    /// <summary>
    /// Disabled-by-default diagnostic availability probe. Never enters <c>__Internal</c> P/Invoke unless
    /// <paramref name="allowNativeProbe"/> is explicitly <c>true</c> on a supported iOS arm64 runtime.
    /// </summary>
    public static IosProfileNativeProbeReport ProbeAvailability(bool allowNativeProbe = DefaultEnabled)
    {
        var supported = IsSupportedIosRuntime;
        var contractValid = ValidateAbi1Contract(out var contractError);

        if (!allowNativeProbe)
        {
            return new(
                IsEnabledByDefault: DefaultEnabled,
                IsSupportedPlatform: supported,
                AbiContractValid: contractValid,
                NativeProbeInvoked: false,
                Succeeded: false,
                ProcessUid: null,
                EffectiveUid: null,
                Detail: contractValid
                    ? "iOS native profile probe is disabled by default until explicitly enabled."
                    : contractError);
        }

        if (!supported)
        {
            return new(
                IsEnabledByDefault: DefaultEnabled,
                IsSupportedPlatform: false,
                AbiContractValid: contractValid,
                NativeProbeInvoked: false,
                Succeeded: false,
                ProcessUid: null,
                EffectiveUid: null,
                Detail: "iOS native profile admission requires ios-arm64 or iossimulator-arm64.");
        }

        if (!contractValid)
        {
            return new(
                IsEnabledByDefault: DefaultEnabled,
                IsSupportedPlatform: true,
                AbiContractValid: false,
                NativeProbeInvoked: false,
                Succeeded: false,
                ProcessUid: null,
                EffectiveUid: null,
                Detail: contractError);
        }

        if (!TryExecuteOperation(IosProfileNativeSupplier.GetUid, out var uidResult, out var uidError))
        {
            return new(
                IsEnabledByDefault: DefaultEnabled,
                IsSupportedPlatform: true,
                AbiContractValid: true,
                NativeProbeInvoked: true,
                Succeeded: false,
                ProcessUid: null,
                EffectiveUid: null,
                Detail: uidError);
        }

        if (!TryExecuteOperation(IosProfileNativeSupplier.GetEffectiveUid, out var euidResult, out var euidError))
        {
            return new(
                IsEnabledByDefault: DefaultEnabled,
                IsSupportedPlatform: true,
                AbiContractValid: true,
                NativeProbeInvoked: true,
                Succeeded: false,
                ProcessUid: uidResult.LibraryReturn >= 0 ? (uint)uidResult.LibraryReturn : null,
                EffectiveUid: null,
                Detail: euidError);
        }

        if (uidResult.Attempted != 1 || uidResult.Returned != 1 || uidResult.ErrnoValid != 0 || uidResult.LibraryReturn < 0 ||
            euidResult.Attempted != 1 || euidResult.Returned != 1 || euidResult.ErrnoValid != 0 || euidResult.LibraryReturn < 0)
        {
            return new(
                IsEnabledByDefault: DefaultEnabled,
                IsSupportedPlatform: true,
                AbiContractValid: true,
                NativeProbeInvoked: true,
                Succeeded: false,
                ProcessUid: null,
                EffectiveUid: null,
                Detail: "iOS native profile identity probe did not return coherent uid/euid observations.");
        }

        return new(
            IsEnabledByDefault: DefaultEnabled,
            IsSupportedPlatform: true,
            AbiContractValid: true,
            NativeProbeInvoked: true,
            Succeeded: true,
            ProcessUid: (uint)uidResult.LibraryReturn,
            EffectiveUid: (uint)euidResult.LibraryReturn,
            Detail: "iOS ABI 1 static profile archive availability verified.");
    }
}
