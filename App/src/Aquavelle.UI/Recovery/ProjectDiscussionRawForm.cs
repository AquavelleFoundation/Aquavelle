// SPDX-License-Identifier: MPL-2.0
using System.Text.Json;
using Aquavelle.Platform.Contracts;
namespace Aquavelle.UI.Recovery;

// Product draft facts only. No permission, approval, media grant or replay capability.
public sealed class ProjectDiscussionRawForm
{
    private readonly ProjectDiscussionSourceDto source;
    private readonly Guid[] selected;
    public ProjectDiscussionRawForm(ProjectDiscussionSourceDto source, IEnumerable<Guid> selected, string? expiry)
    {
        if (!ProjectDiscussionFacts.Valid(source)) throw new InvalidDataException("Invalid saved project summary.");
        this.source = ProjectDiscussionFacts.Copy(source); this.selected = selected.ToArray();
        if (this.selected.Length > 20 || this.selected.Distinct().Count() != this.selected.Length
            || this.selected.Any(id => !source.Media.Any(row => row.Id == id))) throw new InvalidDataException("Invalid explicit attachment selection.");
        RawFormSnapshotLimits.Check(expiry, source.Name, source.Description, source.Language);
        ExpiresAtUtc = expiry;
    }
    public ProjectDiscussionSourceDto Source => ProjectDiscussionFacts.Copy(source);
    public IReadOnlyList<Guid> MediaIds => Array.AsReadOnly(selected);
    public string? ExpiresAtUtc { get; }
    public ProjectDiscussionRawForm Copy() => new(source, selected, ExpiresAtUtc);
    public ProjectDiscussionScopeDto Scope(DateTimeOffset expiry) => new(ProjectDiscussionFacts.Copy(source) with
        { Media = selected.Select(id => ProjectDiscussionFacts.CopyMedia(source.Media.Single(row => row.Id == id))).ToArray() }, expiry);
}
internal static class ProjectDiscussionFacts
{
    internal static bool Valid(ProjectDiscussionSourceDto? x) => x is not null && x.ProjectId != Guid.Empty
        && x.OwnerProfileId != Guid.Empty && x.Revision > 0 && !string.IsNullOrWhiteSpace(x.Name) && !x.Name.Contains('\0')
        && UnicodeLimits.Fits(x.Name, 200, 800) && x.Description is not null && !x.Description.Contains('\0')
        && UnicodeLimits.Fits(x.Description, 2000, 8000) && LocaleRules.IsWellFormedLanguageTag(x.Language)
        && x.Media is { Length: <= 20 } && x.Media.All(row => row is not null) && x.Media.Select(row => row.Id).Distinct().Count() == x.Media.Length
        && x.Media.All(row => row is not null && row.Id != Guid.Empty && row.Revision > 0 && row.ContentRevision > 0
            && !string.IsNullOrWhiteSpace(row.FileName) && !row.FileName.Contains('\0') && UnicodeLimits.Fits(row.FileName, 200, 800)
            && row.ContentType is "image/png" or "video/mp4"
            && row.Renditions is { Length: > 0 and <= 2 } && row.Renditions.All(r => r is not null && r.Kind is "image" or "mp4" or "hls" && r.ContentType is not null
                && r.Width is null or > 0 && r.Height is null or > 0 && r.Bitrate is null or > 0)
            && row.SizeBytes is > 0 and <= 20971520 && row.MetadataSha256 is { Length: 64 }
            && row.MetadataSha256.All(char.IsAsciiHexDigit) && row.Captions is { Length: <= 100 }
            && row.Captions.All(c => c is not null) && row.Captions.Select(c => c.Id).Distinct().Count() == row.Captions.Length
            && row.Captions.All(c => c is not null && c.Id != Guid.Empty && c.Revision > 0 && c.SourceRevision == row.ContentRevision
                && LocaleRules.IsWellFormedLanguageTag(c.Language) && c.Quality is "reviewed" or "unreviewed"));
    internal static ProjectDiscussionMediaDto CopyMedia(ProjectDiscussionMediaDto row) => row with { Captions = row.Captions.Select(c => c with { }).ToArray(), Renditions = row.Renditions.Select(r => r with { }).ToArray() };
    internal static ProjectDiscussionSourceDto Copy(ProjectDiscussionSourceDto x) => x with { Media = x.Media.Select(CopyMedia).ToArray() };
    internal static bool Same(ProjectDiscussionScopeDto? a, ProjectDiscussionScopeDto? z) => a is null ? z is null : z is not null
        && JsonSerializer.Serialize(a, PlatformJsonContext.Default.ProjectDiscussionScopeDto) == JsonSerializer.Serialize(z, PlatformJsonContext.Default.ProjectDiscussionScopeDto);
}
