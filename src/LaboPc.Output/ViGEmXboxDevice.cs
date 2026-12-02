using LaboPc.Core;
using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Targets;
using Nefarius.ViGEm.Client.Targets.Xbox360;

namespace LaboPc.Output;

public sealed record ViGEmDiagnostics(bool Available, string Message);

/// <summary>
/// Virtual Xbox 360 (XInput) output backend powered by ViGEmBus (separately installed by the user).
/// Maps Steering -> LeftThumbX, Throttle -> RightTrigger, Brake -> LeftTrigger,
/// optional Aux thumbstick -> RightThumbX/Y, and 15 standard Xbox buttons / D-Pad directions.
/// </summary>
public sealed class ViGEmXboxDevice : IOutputBackend
{
    private static readonly (XboxControlTarget Target, Xbox360Button Button)[] ButtonMap =
    [
        (XboxControlTarget.A, Xbox360Button.A),
        (XboxControlTarget.B, Xbox360Button.B),
        (XboxControlTarget.X, Xbox360Button.X),
        (XboxControlTarget.Y, Xbox360Button.Y),
        (XboxControlTarget.LeftShoulder, Xbox360Button.LeftShoulder),
        (XboxControlTarget.RightShoulder, Xbox360Button.RightShoulder),
        (XboxControlTarget.Back, Xbox360Button.Back),
        (XboxControlTarget.Start, Xbox360Button.Start),
        (XboxControlTarget.LeftThumb, Xbox360Button.LeftThumb),
        (XboxControlTarget.RightThumb, Xbox360Button.RightThumb),
        (XboxControlTarget.Guide, Xbox360Button.Guide),
        (XboxControlTarget.DPadUp, Xbox360Button.Up),
        (XboxControlTarget.DPadDown, Xbox360Button.Down),
        (XboxControlTarget.DPadLeft, Xbox360Button.Left),
        (XboxControlTarget.DPadRight, Xbox360Button.Right)
    ];

    private readonly ViGEmClient client;
    private readonly IXbox360Controller controller;
    private bool disposed;

    public string BackendName => "Xbox360 (ViGEmBus)";

    public static ViGEmDiagnostics Inspect()
    {
        try
        {
            using var probe = new ViGEmClient();
            return new(true, "ViGEmBus driver is installed and ready.");
        }
        catch (Exception ex)
        {
            return new(false, ex.GetBaseException().Message);
        }
    }

    public ViGEmXboxDevice()
    {
        try
        {
            client = new ViGEmClient();
        }
        catch (Exception ex)
        {
            throw new IOException(
                $"ViGEmBus driver is not available ({ex.GetBaseException().Message}). Install ViGEmBus to use Xbox 360 mode.",
                ex);
        }

        try
        {
            controller = client.CreateXbox360Controller();
            controller.AutoSubmitReport = false;
            controller.Connect();
            Write(OutputState.Neutral);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    public void Write(OutputState state)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!double.IsFinite(state.Steering) || !double.IsFinite(state.Throttle) || !double.IsFinite(state.Brake)
            || !double.IsFinite(state.RightStickX) || !double.IsFinite(state.RightStickY))
            throw new ArgumentException("Non-finite output.");

        controller.SetAxisValue(Xbox360Axis.LeftThumbX, ScaleSignedAxis(state.Steering));
        controller.SetAxisValue(Xbox360Axis.LeftThumbY, 0);
        controller.SetAxisValue(Xbox360Axis.RightThumbX, ScaleSignedAxis(state.RightStickX));
        controller.SetAxisValue(Xbox360Axis.RightThumbY, ScaleSignedAxis(state.RightStickY));
        controller.SetSliderValue(Xbox360Slider.RightTrigger, ScaleTrigger(state.Throttle));
        controller.SetSliderValue(Xbox360Slider.LeftTrigger, ScaleTrigger(state.Brake));

        foreach (var (target, button) in ButtonMap)
            controller.SetButtonState(button, XboxControlBits.Has(state.XboxButtons, target));

        controller.SubmitReport();
    }

    public static short ScaleSignedAxis(double unit)
    {
        var clamped = Math.Clamp(unit, -1.0, 1.0);
        return clamped >= 0
            ? (short)Math.Round(clamped * short.MaxValue)
            : (short)Math.Round(clamped * 32768.0);
    }

    public static byte ScaleTrigger(double unit) =>
        (byte)Math.Round(Math.Clamp(unit, 0.0, 1.0) * byte.MaxValue);

    public void Dispose()
    {
        if (disposed) return;
        try { Write(OutputState.Neutral); } catch { }
        disposed = true;
        try { controller.Disconnect(); } catch { }
        client.Dispose();
    }
}
