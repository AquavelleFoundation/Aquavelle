// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Assistant.Core;
using Aquavelle.Presentation.Design;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace Aquavelle.Presentation.Companion;

/// <summary>The original mark moves as one object. State changes start one finite motion; idle never schedules work.</summary>
public sealed class CompanionView : Viewbox
{
    public static readonly StyledProperty<AssistantState> StateProperty =
        AvaloniaProperty.Register<CompanionView, AssistantState>(nameof(State));
    public static readonly StyledProperty<bool> ReduceMotionProperty =
        AvaloniaProperty.Register<CompanionView, bool>(nameof(ReduceMotion));
    public static readonly StyledProperty<bool> IsActiveProperty =
        AvaloniaProperty.Register<CompanionView, bool>(nameof(IsActive), true);
    public static readonly StyledProperty<double> JourneyDistanceProperty =
        AvaloniaProperty.Register<CompanionView, double>(nameof(JourneyDistance));
    public AssistantState State { get => GetValue(StateProperty); set => SetValue(StateProperty, value); }
    public bool ReduceMotion { get => GetValue(ReduceMotionProperty); set => SetValue(ReduceMotionProperty, value); }
    public bool IsActive { get => GetValue(IsActiveProperty); set => SetValue(IsActiveProperty, value); }
    public double JourneyDistance { get => GetValue(JourneyDistanceProperty); set => SetValue(JourneyDistanceProperty, value); }

    private readonly RotateTransform _rotation = new();
    private readonly ScaleTransform _scale = new(1, 1);
    private readonly TranslateTransform _journey = new();
    private CancellationTokenSource? _motion;
    private bool _attached;

    public CompanionView()
    {
        IsHitTestVisible = false;
        Focusable = false;
        var mark = new BrandMarkView
        {
            Width = BrandMarkGeometry.Width, Height = BrandMarkGeometry.Height,
            RenderTransformOrigin = RelativePoint.Center,
            RenderTransform = new TransformGroup { Children = { _scale, _rotation, _journey } }
        };
        Child = mark;
        AttachedToVisualTree += (_, _) => _attached = true;
        DetachedFromVisualTree += (_, _) => { _attached = false; StopMotion(); };
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == StateProperty) Respond();
        else if (change.Property == ReduceMotionProperty || change.Property == IsActiveProperty || change.Property == IsVisibleProperty)
        {
            if (ReduceMotion || !IsActive || !IsVisible) StopMotion();
        }
    }

    public void Greet() => Respond();
    private void Respond()
    {
        StopMotion();
        if (!_attached || ReduceMotion || !IsActive || !IsVisible || State is AssistantState.Cancelled or AssistantState.Disposed)
            return;
        _motion = new CancellationTokenSource();
        _ = AnimateAsync(_motion.Token);
    }

    private async Task AnimateAsync(CancellationToken token)
    {
        try
        {
            var fittedScale = Math.Min(Bounds.Width / BrandMarkGeometry.Width, Bounds.Height / BrandMarkGeometry.Height);
            var distance = State == AssistantState.Succeeded && fittedScale > 0
                ? Math.Clamp(JourneyDistance, -12, 12) / fittedScale : 0;
            await Task.WhenAll(
                Motion(RotateTransform.AngleProperty, 0, State == AssistantState.Failed ? -4 : 6).RunAsync(_rotation, token),
                new Animation
                {
                    Duration = DesignMetrics.Motion.Swim, FillMode = FillMode.None,
                    Children =
                    {
                        ScaleFrame(0, 1), ScaleFrame(0.45, State == AssistantState.Failed ? 0.98 : 1.04), ScaleFrame(1, 1)
                    }
                }.RunAsync(_scale, token),
                Motion(TranslateTransform.XProperty, 0, distance).RunAsync(_journey, token));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (!token.IsCancellationRequested) ResetTransforms();
        }
    }

    private static Animation Motion(AvaloniaProperty property, double rest, double peak) => new()
    {
        Duration = DesignMetrics.Motion.Swim,
        FillMode = FillMode.None,
        Children =
        {
            new KeyFrame { Cue = new Cue(0), Setters = { new Setter(property, rest) } },
            new KeyFrame { Cue = new Cue(0.45), Setters = { new Setter(property, peak) } },
            new KeyFrame { Cue = new Cue(1), Setters = { new Setter(property, rest) } }
        }
    };

    private static KeyFrame ScaleFrame(double cue, double scale) => new()
    {
        Cue = new Cue(cue), Setters =
        {
            new Setter(ScaleTransform.ScaleXProperty, scale), new Setter(ScaleTransform.ScaleYProperty, scale)
        }
    };

    private void ResetTransforms()
    {
        _rotation.Angle = 0;
        _scale.ScaleX = _scale.ScaleY = 1;
        _journey.X = 0;
    }

    public void StopMotion()
    {
        _motion?.Cancel();
        _motion?.Dispose();
        _motion = null;
        ResetTransforms();
    }
}
