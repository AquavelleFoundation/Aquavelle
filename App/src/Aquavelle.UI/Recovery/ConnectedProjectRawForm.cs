// SPDX-License-Identifier: MPL-2.0
namespace Aquavelle.UI.Recovery;

/// <summary>
/// Complete immutable connected project/task/observation input. Text is not parsed, normalized,
/// encoded or validated as a domain request. Context facts and timestamps grant no authority.
/// No client, credential, live receiver, Task, persistent checkpoint or native frame is portable.
/// </summary>
public sealed class ConnectedProjectRawForm
{
    public const string Schema = "aquavelle.raw.connected-project/1";

    public ConnectedProjectRawForm(Guid? projectId, long? expectedRevision, Guid? taskId,
        bool isEditing, string? name, string? description, string? notes, string? plan,
        string? language, string? taskTitle, bool taskCompleted, string? observationSubject,
        string? observationValue, string? observationUnit, string? observationNotes,
        string? formattingCulture, string? contentLanguage, DateTimeOffset? observationTime,
        Guid? accountId, Guid? profileId, string? gateway, long contextVersion, long editorVersion)
    {
        RawFormSnapshotLimits.Check(name, description, notes, plan, language, taskTitle,
            observationSubject, observationValue, observationUnit, observationNotes,
            formattingCulture, contentLanguage, gateway);
        ProjectId = projectId; ExpectedRevision = expectedRevision; TaskId = taskId; IsEditing = isEditing;
        Name = name; Description = description; Notes = notes; Plan = plan; Language = language;
        TaskTitle = taskTitle; TaskCompleted = taskCompleted; ObservationSubject = observationSubject;
        ObservationValue = observationValue; ObservationUnit = observationUnit; ObservationNotes = observationNotes;
        FormattingCulture = formattingCulture; ContentLanguage = contentLanguage; ObservationTime = observationTime;
        AccountId = accountId; ProfileId = profileId; Gateway = gateway;
        ContextVersion = contextVersion; EditorVersion = editorVersion;
    }

    public Guid? ProjectId { get; }
    public long? ExpectedRevision { get; }
    public Guid? TaskId { get; }
    public bool IsEditing { get; }
    public string? Name { get; }
    public string? Description { get; }
    public string? Notes { get; }
    public string? Plan { get; }
    public string? Language { get; }
    public string? TaskTitle { get; }
    public bool TaskCompleted { get; }
    public string? ObservationSubject { get; }
    public string? ObservationValue { get; }
    public string? ObservationUnit { get; }
    public string? ObservationNotes { get; }
    public string? FormattingCulture { get; }
    public string? ContentLanguage { get; }
    public DateTimeOffset? ObservationTime { get; }
    public Guid? AccountId { get; }
    public Guid? ProfileId { get; }
    public string? Gateway { get; }
    public long ContextVersion { get; }
    public long EditorVersion { get; }
}
