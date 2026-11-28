namespace LaboPc.Core;

public sealed record AxisCalibration(double Left, double Center, double Right, double Deadzone = 0.01, double Gamma = 1)
{
    public double Map(double value)
    {
        if (!double.IsFinite(value) || !double.IsFinite(Left) || !double.IsFinite(Center) || !double.IsFinite(Right)
            || Center - Left < 1e-6 || Right - Center < 1e-6 || Deadzone < 0 || Deadzone >= 1
            || !double.IsFinite(Deadzone) || !double.IsFinite(Gamma) || Gamma <= 0)
            throw new ArgumentException("Invalid calibration or sample.");
        var axis = Math.Clamp((value - Center) / (value >= Center ? Right - Center : Center - Left), -1, 1);
        return Math.Abs(axis) <= Deadzone ? 0 : Math.Sign(axis) * Math.Pow((Math.Abs(axis) - Deadzone) / (1 - Deadzone), Gamma);
    }

    public static double MapPedal(double value, double released, double pressed)
    {
        if (!double.IsFinite(value) || !double.IsFinite(released) || !double.IsFinite(pressed) || Math.Abs(pressed - released) < 1e-6)
            throw new ArgumentException("Pedal endpoints are not valid.");
        return Math.Clamp((value - released) / (pressed - released), 0, 1);
    }
}
