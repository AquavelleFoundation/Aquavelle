// SPDX-License-Identifier: MPL-2.0
namespace Aquavelle.Platform.Contracts.Media;

public sealed record MediaPlaybackRequest(Guid MediaId, Uri Source,
    string ContentType, TimeSpan ResumePosition, CaptionDto[] Captions);

public sealed record MediaPlaybackAvailability(bool Available, string? Reason,
    bool UsesExternalBrowser = false)
{
    public bool SupportsHls { get; init; } = true;
    public bool SupportsSidecarCaptions { get; init; }
}

/// <summary>Platform player ownership; no native view or commercial UI dependency leaks into contracts.</summary>
public interface IMediaPlayback : IAsyncDisposable
{
    MediaPlaybackAvailability Availability { get; }
    Task OpenAsync(MediaPlaybackRequest request, CancellationToken cancellationToken = default);
    Task PauseAsync(CancellationToken cancellationToken = default);
    Task CloseAsync(CancellationToken cancellationToken = default);
}
