// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Presentation.Design;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using SharedIcon = Innvt.Framework.Avalonia.Controls.IconView;

namespace Aquavelle.Presentation.Controls;

/// <summary>Product alias compatibility over the one shared decorative icon renderer.</summary>
public sealed class IconView : Decorator
{
    public static readonly StyledProperty<string?> IconIdProperty =
        AvaloniaProperty.Register<IconView, string?>(nameof(IconId));
    public static readonly StyledProperty<IBrush?> ForegroundProperty = TextElement.ForegroundProperty.AddOwner<IconView>();
    public string? IconId { get => GetValue(IconIdProperty); set => SetValue(IconIdProperty, value); }
    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    private readonly SharedIcon _icon = new() { IsDecorative = true };

    public IconView()
    {
        Width = IconGeometry.Width;
        Height = IconGeometry.Height;
        IsHitTestVisible = false;
        Focusable = false;
        Child = _icon;
        _icon.Foreground = Foreground;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ForegroundProperty) _icon.Foreground = Foreground;
        else if (change.Property == IconIdProperty)
        {
            var id = IconId;
            // Unknown/oversized host values use the shared neutral fallback; no geometry is parsed here.
            _icon.IconId = id is { Length: <= 128 }
                ? IconGeometry.Aliases.TryGetValue(id, out var canonical) ? canonical : id : null;
        }
    }
}
