// SPDX-License-Identifier: MPL-2.0
namespace Aquavelle.Assistant.Core;

public sealed class AssistantSnapshotChangedEventArgs : EventArgs
{
    internal AssistantSnapshotChangedEventArgs(AssistantSnapshot snapshot) => Snapshot = snapshot;
    public AssistantSnapshot Snapshot { get; }
}
