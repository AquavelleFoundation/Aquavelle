// SPDX-License-Identifier: MPL-2.0
using Innvt.Framework.Abstractions.Recovery;
using Innvt.Framework.Core.Recovery;

namespace Aquavelle.UI.Recovery;

internal static class OrderedFailureReaderCustody
{
    /// <summary>Returns a failed captured-input borrow only on exact FIRST and ordered-failure ACK.</summary>
    internal static bool TryAcknowledgeFailedBorrow<TInput>(
        FormRecoverySession<TInput>? recovery,
        object owner,
        object? borrower,
        FormRecoverySession<TInput>.SnapshotBorrow? borrow,
        bool inputReadReturned,
        bool inputReadKnownFailedReturned,
        Exception? inputReadFailure,
        Exception exactFirstFailure,
        FormRecoveryFailure[] exactOrderedFailures,
        Action markReturned)
        where TInput : class
    {
        if (recovery is null || borrower is null || exactFirstFailure is null
            || exactOrderedFailures is null || exactOrderedFailures.Length == 0
            || inputReadReturned || inputReadKnownFailedReturned || borrow is null
            || !ReferenceEquals(inputReadFailure, exactFirstFailure)
            || !ReferenceEquals(borrow.FirstFailure, exactFirstFailure))
            return false;
        if (!recovery.TryReturnSnapshotBorrow(borrow, owner, borrower, exactFirstFailure, exactOrderedFailures))
            return false;
        markReturned();
        return true;
    }
}
