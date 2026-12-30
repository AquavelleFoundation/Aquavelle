// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Presentation.Design;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Aquavelle.Presentation.Companion;

/// <summary>The supplied SVG's original polygons and user-space gradients, uniformly fitted without artwork changes.</summary>
public sealed class BrandMarkView : Control
{
    private static readonly IReadOnlyList<(Geometry Geometry, IBrush Brush)> CachedPolygons = CreatePolygons();

    public BrandMarkView()
    {
        IsHitTestVisible = false;
        Focusable = false;
    }

    private static IReadOnlyList<(Geometry, IBrush)> CreatePolygons()
    {
        var brushes = BrandMarkGeometry.Gradients.ToDictionary(gradient => gradient.Id, gradient =>
        {
            var brush = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(gradient.X1, gradient.Y1, RelativeUnit.Absolute),
                EndPoint = new RelativePoint(gradient.X2, gradient.Y2, RelativeUnit.Absolute)
            };
            foreach (var stop in gradient.Stops)
                brush.GradientStops.Add(new GradientStop(Color.Parse(stop.Colour), stop.Offset));
            return (IBrush)brush.ToImmutable();
        });
        return BrandMarkGeometry.Polygons.Select(polygon =>
            (Geometry.Parse(polygon.Data), brushes[polygon.GradientId])).ToArray();
    }

    public override void Render(DrawingContext context)
    {
        var scale = Math.Min(Bounds.Width / BrandMarkGeometry.Width, Bounds.Height / BrandMarkGeometry.Height);
        if (scale <= 0) return;
        var offset = new Vector((Bounds.Width - BrandMarkGeometry.Width * scale) / 2,
            (Bounds.Height - BrandMarkGeometry.Height * scale) / 2);
        // Absolute gradient endpoints remain in SVG user space; translate the drawing, not each brush or polygon.
        using (context.PushTransform(Matrix.CreateTranslation(-BrandMarkGeometry.ViewBoxX, -BrandMarkGeometry.ViewBoxY)
            * Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(offset)))
            foreach (var (geometry, brush) in CachedPolygons) context.DrawGeometry(brush, null, geometry);
    }
}
