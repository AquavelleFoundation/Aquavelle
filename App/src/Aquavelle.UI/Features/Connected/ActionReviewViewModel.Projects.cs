// SPDX-License-Identifier: MPL-2.0
using System.Text.Json;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Recovery;
namespace Aquavelle.UI.Features.Connected;
public partial class ActionReviewViewModel
{
    private static PreparedMessageReview? DescribeProjectMessage(PreparedActionDto preparation, Guid account, bool attempted)
    {
        if (preparation.Id == Guid.Empty || account == Guid.Empty || preparation.OwnerProfileId == Guid.Empty
            || preparation.PayloadSha256 is not { Length: 64 } || preparation.PayloadSha256.Any(c => !char.IsAsciiHexDigit(c))
            || !ExactKeys(preparation.Arguments, "recipientProfileId", "body", "language", "project")) return null;
        ProjectMessageArguments? args;
        try { args = preparation.Arguments.Deserialize(PlatformJsonContext.Default.ProjectMessageArguments); }
        catch (JsonException) { return null; }
        if (args?.Project is not { } project || !ProjectDiscussionFacts.Valid(project.Summary)
            || project.Summary.OwnerProfileId != preparation.OwnerProfileId || project.ExpiresAtUtc.Offset != TimeSpan.Zero
            || project.ExpiresAtUtc == default || preparation.ResourceId != project.Summary.ProjectId || preparation.ResourceRevision != project.Summary.Revision
            || args.RecipientProfileId == Guid.Empty || string.IsNullOrWhiteSpace(args.Body) || args.Body.Contains('\0')
            || !UnicodeLimits.Fits(args.Body, 5000, 20000) || !LocaleRules.IsWellFormedLanguageTag(args.Language)) return null;
        // Complete typed projection and exact key/type/null/array shape, no sparse/default metadata admission.
        var exact = JsonSerializer.Serialize(args, PlatformJsonContext.Default.ProjectMessageArguments);
        if (!JsonElement.DeepEquals(preparation.Arguments, JsonSerializer.Deserialize<JsonElement>(exact))) return null;
        return new(preparation.Id, account, preparation.OwnerProfileId, args.RecipientProfileId, args.Body, args.Language,
            preparation.PayloadSha256, preparation.ExpiresAtUtc, attempted)
        { ProjectDiscussion = project with { Summary = ProjectDiscussionFacts.Copy(project.Summary) } };
    }
}
