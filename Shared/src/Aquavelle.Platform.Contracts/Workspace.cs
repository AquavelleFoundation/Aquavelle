// SPDX-License-Identifier: MPL-2.0
namespace Aquavelle.Platform.Contracts;

public sealed record ProjectTaskDto(Guid Id, string Title, bool Completed, long? ExpectedRevision = null);
public sealed record ManualObservationDto(Guid Id, string Subject, double? Value,
    string Unit, string Notes, DateTimeOffset ObservedAtUtc);
public sealed record ProjectDto(Guid Id, Guid OwnerProfileId, string Name,
    string Description, string Notes, string Plan, string Language, long Revision,
    DateTimeOffset UpdatedAtUtc, ProjectTaskDto[] Tasks,
    ManualObservationDto[] Observations, MediaDto[] Media)
{
    public bool Equals(ProjectDto? other) =>
        other is not null
        && Id == other.Id
        && OwnerProfileId == other.OwnerProfileId
        && EqualityComparer<string>.Default.Equals(Name, other.Name)
        && EqualityComparer<string>.Default.Equals(Description, other.Description)
        && EqualityComparer<string>.Default.Equals(Notes, other.Notes)
        && EqualityComparer<string>.Default.Equals(Plan, other.Plan)
        && EqualityComparer<string>.Default.Equals(Language, other.Language)
        && Revision == other.Revision
        && UpdatedAtUtc == other.UpdatedAtUtc
        && ContractEquality.SequenceEquals(Tasks, other.Tasks)
        && ContractEquality.SequenceEquals(Observations, other.Observations)
        && ContractEquality.SequenceEquals(Media, other.Media);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Id);
        hash.Add(OwnerProfileId);
        hash.Add(Name);
        hash.Add(Description);
        hash.Add(Notes);
        hash.Add(Plan);
        hash.Add(Language);
        hash.Add(Revision);
        hash.Add(UpdatedAtUtc);
        hash.Add(ContractEquality.SequenceHashCode(Tasks));
        hash.Add(ContractEquality.SequenceHashCode(Observations));
        hash.Add(ContractEquality.SequenceHashCode(Media));
        return hash.ToHashCode();
    }
}
/// <summary>Read-only coverage at one received saved revision; not a protected archive or a save receipt.</summary>
public sealed record ProjectExportPreviewDto(Guid OwnerProfileId, Guid ProjectId, long Revision,
    DateTimeOffset UpdatedAtUtc, int TaskCount, int ObservationCount, ProjectExportMediaDto[] Media,
    bool ProtectedDownloadAvailable);
/// <summary>Attachment identity only. No bytes, storage keys, signed URLs, tokens or evidence are included.</summary>
public sealed record ProjectExportMediaDto(Guid Id, long Revision, long ContentRevision, string FileName,
    string ContentType, long SizeBytes, string Status);
/// <summary>Plain saved values from one authorized read snapshot; not an encrypted file or restore format.</summary>
public sealed record ProjectExportSnapshotDto(string Format, int SchemaVersion, Guid AccountId,
    Guid OwnerProfileId, Guid ProjectId, long Revision, DateTimeOffset UpdatedAtUtc,
    DateTimeOffset CapturedAtUtc, ProjectExportDataDto Project, ProjectExportCoverageDto Coverage)
{
    public const int MaximumPlaintextUtf8Bytes = 2 * 1024 * 1024;
}
public sealed record ProjectExportDataDto(string Name, string Description, string Notes, string Plan,
    string Language, ProjectTaskDto[] Tasks, ManualObservationDto[] Observations, ProjectExportMediaDto[] Media);
/// <summary>Coverage is explicit in the plaintext body; attachment bytes and other histories are absent.</summary>
public sealed record ProjectExportCoverageDto(bool SavedProjectIncluded, bool TasksIncluded,
    bool ManualObservationsIncluded, bool AttachmentMetadataIncluded, bool AttachmentBytesIncluded,
    bool UnsavedDraftsIncluded, bool PublicationsIncluded, bool ConversationAndAccountHistoryIncluded);
public sealed record ProjectInput(string Name, string Description, string Notes,
    string Plan, string Language, long? ExpectedRevision = null);
public sealed record InvitationInput(Guid RecipientProfileId, string Role);
public sealed record MessageConsentInput(Guid SenderProfileId, bool Granted);
public sealed record ModerationInput(string Decision, string Reason, long ExpectedRevision);
public sealed record TranslationInput(string Language, string Title, string Summary,
    string Body, long SourceRevision, string Quality);
public sealed record EmailConfirmationInput(Guid AccountId, string Token);
public sealed record PasswordForgotInput(string Email);
public sealed record PasswordResetInput(Guid AccountId, string Token, string Password);
