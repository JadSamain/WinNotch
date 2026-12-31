using System.Windows.Media.Animation;

namespace WinNotch;

/// <summary>Damped spring: starts fast, slightly overshoots, settles without a visible end.</summary>
/// <param name="Damping">From 0.4, bouncy, to 0.99, no bounce.</param>
public record Spring(double Damping) : IEasingFunction
{
    public double Ease(double time)
    {
        if (time >= 1) return 1;
        const double decay = 7; // 0.1 % left at the end
        var speed = decay / Damping * Math.Sqrt(1 - Damping * Damping);
        return 1 - Math.Exp(-decay * time) * (Math.Cos(speed * time) + decay / speed * Math.Sin(speed * time));
    }
}
