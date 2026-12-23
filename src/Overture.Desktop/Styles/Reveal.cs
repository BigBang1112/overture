using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;

namespace Overture.Desktop.Styles;

/// <summary>
/// Slides its child open and shut by animating the height it takes, so what follows moves along. A child that is fully
/// shut is hidden, which keeps it out of the tab order.
/// </summary>
public sealed class Reveal : Decorator
{
    public static readonly StyledProperty<bool> IsOpenProperty = AvaloniaProperty.Register<Reveal, bool>(nameof(IsOpen));

    /// <summary>How much of the child shows, from 0 to 1.</summary>
    internal static readonly StyledProperty<double> ProgressProperty = AvaloniaProperty.Register<Reveal, double>("Progress");

    /// <summary>The expander's arrow turns for as long; see Workspace.axaml.</summary>
    internal static readonly TimeSpan Duration = TimeSpan.FromMilliseconds(200);

    static Reveal()
    {
        AffectsMeasure<Reveal>(ProgressProperty);
        ClipToBoundsProperty.OverrideDefaultValue<Reveal>(true);
    }

    public Reveal()
    {
        // A transition starts from the current value, so toggling halfway turns around smoothly.
        Transitions =
        [
            new DoubleTransition { Property = ProgressProperty, Duration = Duration, Easing = new CubicEaseOut() }
        ];
    }

    public bool IsOpen
    {
        get => GetValue(IsOpenProperty);
        set => SetValue(IsOpenProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsOpenProperty)
        {
            // Not SetCurrentValue, whose value is gone once the transition ends.
            SetValue(ProgressProperty, IsOpen ? 1 : 0);
            ShowChild();
        }
        else if (change.Property == ProgressProperty || change.Property == ChildProperty)
        {
            ShowChild();
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var child = Child;
        if (child is null)
        {
            return default;
        }

        child.Measure(availableSize.WithHeight(double.PositiveInfinity));
        return child.DesiredSize.WithHeight(child.DesiredSize.Height * GetValue(ProgressProperty));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        // The child keeps its full height, and clipping shows the part that is open.
        Child?.Arrange(new Rect(0, 0, finalSize.Width, Math.Max(finalSize.Height, Child.DesiredSize.Height)));
        return finalSize;
    }

    private void ShowChild()
    {
        var child = Child;
        if (child is not null)
        {
            child.IsVisible = IsOpen || GetValue(ProgressProperty) > 0;
        }
    }
}
