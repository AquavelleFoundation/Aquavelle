// SPDX-License-Identifier: MPL-2.0
// Copyright Aquavelle contributors
// Generated from the exact canonical SVG; source SHA-256 c8db4ff9e15dd42f8b576161d801a9a92fec914d309c9b1869b12ed8aa50a506.
#nullable enable
namespace Aquavelle.Presentation.Design;

public sealed record BrandGradientStop(double Offset, string Colour);
public sealed record BrandLinearGradient(string Id, double X1, double Y1, double X2, double Y2,
    IReadOnlyList<BrandGradientStop> Stops);
public sealed record BrandPolygon(string Data, string GradientId);

public static class BrandMarkGeometry
{
    public const string SourceSha256 = "c8db4ff9e15dd42f8b576161d801a9a92fec914d309c9b1869b12ed8aa50a506";
    public const double ViewBoxX = 57;
    public const double ViewBoxY = 272;
    public const double Width = 1140;
    public const double Height = 790;

    public static IReadOnlyList<BrandLinearGradient> Gradients { get; }
        = Array.AsReadOnly(new BrandLinearGradient[]
    {
        new("wingDarkL", 360, 350, 95, 430,
            Array.AsReadOnly(new BrandGradientStop[] { new(0, "#0A6AC4"), new(1, "#013D88") })),
        new("wingDarkR", 894, 350, 1159, 430,
            Array.AsReadOnly(new BrandGradientStop[] { new(0, "#0A6AC4"), new(1, "#013D88") })),
        new("cyanWL", 455, 295, 345, 495,
            Array.AsReadOnly(new BrandGradientStop[] { new(0, "#67E2F1"), new(0.5, "#3DD0DF"), new(1, "#28C6DC") })),
        new("cyanWR", 799, 295, 909, 495,
            Array.AsReadOnly(new BrandGradientStop[] { new(0, "#67E2F1"), new(0.5, "#3DD0DF"), new(1, "#28C6DC") })),
        new("peak", 627, 333, 627, 409,
            Array.AsReadOnly(new BrandGradientStop[] { new(0, "#0CADF6"), new(1, "#0596DC") })),
        new("cyanC", 627, 407, 627, 835,
            Array.AsReadOnly(new BrandGradientStop[] { new(0, "#28C7E5"), new(0.55, "#52D3DF"), new(1, "#48DCEC") })),
        new("bodyL", 430, 460, 545, 795,
            Array.AsReadOnly(new BrandGradientStop[] { new(0, "#0458A8"), new(1, "#023E82") })),
        new("bodyR", 824, 460, 709, 795,
            Array.AsReadOnly(new BrandGradientStop[] { new(0, "#0863BA"), new(1, "#02448C") })),
        new("tail", 627, 800, 627, 1062,
            Array.AsReadOnly(new BrandGradientStop[] { new(0, "#034C9B"), new(1, "#013B7C") })),
    });

    public static IReadOnlyList<BrandPolygon> Polygons { get; }
        = Array.AsReadOnly(new BrandPolygon[]
    {
        new("M 57,417 L 469,272 L 304,510 Z", "wingDarkL"),
        new("M 1197,417 L 785,272 L 950,510 Z", "wingDarkR"),
        new("M 469,272 L 524,407 L 304,510 Z", "cyanWL"),
        new("M 785,272 L 730,407 L 950,510 Z", "cyanWR"),
        new("M 524,407 L 304,510 L 578,800 L 627,835 Z", "bodyL"),
        new("M 730,407 L 950,510 L 676,800 L 627,835 Z", "bodyR"),
        new("M 578,800 L 627,835 L 676,800 L 627,1062 Z", "tail"),
        new("M 627,333 L 524,407 L 730,407 Z", "peak"),
        new("M 524,407 L 730,407 L 627,835 Z", "cyanC"),
    });
}
