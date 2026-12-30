// SPDX-License-Identifier: MPL-2.0
namespace Aquavelle.UI.Recovery;

/// <summary>
/// Original unparsed profile bio/visibility and descriptive editor/actor facts. Strings keep
/// null, whitespace and invalid text. No live receiver, task, credential or authority is copied.
/// This memory-only payload is neither a saved profile nor permission to restore/publish it.
/// </summary>
public sealed class ConnectedProfileRawForm
{
    public const string Schema = "aquavelle.raw.connected-profile/1";
    public ConnectedProfileRawForm(string? bio, bool isPublic, Guid? editingProfileId,
        long? expectedRevision, bool isEditing, Guid? accountId, Guid? actingProfileId,
        string? gateway, long contextVersion, long editorVersion)
    {
        RawFormSnapshotLimits.Check(bio, gateway);
        Bio = bio; IsPublic = isPublic; EditingProfileId = editingProfileId;
        ExpectedRevision = expectedRevision; IsEditing = isEditing; AccountId = accountId;
        ActingProfileId = actingProfileId; Gateway = gateway;
        ContextVersion = contextVersion; EditorVersion = editorVersion;
    }
    public string? Bio { get; }
    public bool IsPublic { get; }
    public Guid? EditingProfileId { get; }
    public long? ExpectedRevision { get; }
    public bool IsEditing { get; }
    public Guid? AccountId { get; }
    public Guid? ActingProfileId { get; }
    public string? Gateway { get; }
    public long ContextVersion { get; }
    public long EditorVersion { get; }
}
