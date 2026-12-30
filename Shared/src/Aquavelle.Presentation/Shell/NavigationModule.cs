namespace Aquavelle.Presentation.Shell;

/// <summary>A real host-owned feature instance. Selection never recreates its draft state.</summary>
public sealed record NavigationModule(string Id, string Label, string Description, object ViewModel, string IconId,
    string? CompactDestinationId = null)
{
    public bool UsesCompanionMark { get; init; }
}
