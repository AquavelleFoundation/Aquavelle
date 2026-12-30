// SPDX-License-Identifier: MPL-2.0
using System.Text.Json;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Community;

namespace Aquavelle.UI.Features.Connected;

public partial class ActionReviewViewModel
{
    private static PreparedMessageReview? DescribeContextMessage(PreparedActionDto preparation, Guid account, bool attempted)
    {
        if (preparation.Id == Guid.Empty || account == Guid.Empty || preparation.OwnerProfileId == Guid.Empty
            || preparation.PayloadSha256.Length != 64 || preparation.PayloadSha256.Any(value => !char.IsAsciiHexDigit(value))) return null;
        var args = preparation.Arguments;
        if (!ExactKeys(args, "recipientProfileId", "body", "language", "context")) return null;
        var context = args.GetProperty("context");
        if (!ExactKeys(context, "reference", "title", "language")
            || !ExactKeys(context.GetProperty("reference"), "kind", "resourceId", "sourceRevision")) return null;
        ContextMessageArguments? value;
        try { value = args.Deserialize(PlatformJsonContext.Default.ContextMessageArguments); }
        catch (JsonException) { return null; }
        if (value is null || value.RecipientProfileId == Guid.Empty || !CommunityViewModel.ValidDiscussionPreview(value.Context)
            || string.IsNullOrWhiteSpace(value.Body) || value.Body.Contains('\0') || !UnicodeLimits.Fits(value.Body, 5000, 20000)
            || !LocaleRules.IsWellFormedLanguageTag(value.Language)
            || preparation.ResourceId != value.Context.Reference.ResourceId
            || preparation.ResourceRevision != value.Context.Reference.SourceRevision) return null;
        return new(preparation.Id, account, preparation.OwnerProfileId, value.RecipientProfileId, value.Body, value.Language,
            preparation.PayloadSha256, preparation.ExpiresAtUtc, attempted) { DiscussionContext = value.Context };
    }
    private static bool ExactKeys(JsonElement value, params string[] names)
    {
        if (value.ValueKind != JsonValueKind.Object) return false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in value.EnumerateObject())
            if (!names.Contains(property.Name, StringComparer.Ordinal) || !seen.Add(property.Name)) return false;
        return seen.Count == names.Length;
    }
}
