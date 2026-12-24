using System.Runtime.InteropServices;
using LaboPc.Core;

namespace LaboPc.Output;

public sealed record VJoyDiagnostics(bool Enabled, ushort InterfaceVersion, bool DriverMatches, ushort DllVersion,
    ushort DriverVersion, int DeviceStatus, int Buttons, bool AxisX, bool AxisY, bool AxisRz, string DllPath);

public sealed class VJoyDevice : IOutputBackend
{
    private readonly uint id;
    private readonly int buttonCount;
    private readonly (int Min, int Max) x, y, rz;
    private uint previousButtons;
    private bool disposed;

    public string BackendName => "vJoy";
    public int ConfiguredButtons => buttonCount;

    public static VJoyDiagnostics Inspect(uint id = 1)
    {
        var enabled = Native.vJoyEnabled();
        var matches = Native.DriverMatch(out var dllVersion, out var driverVersion);
        return new(enabled, Native.GetvJoyVersion(), matches, dllVersion, driverVersion,
            (int)Native.GetVJDStatus(id), Native.GetVJDButtonNumber(id),
            Native.GetVJDAxisExist(id, 0x30), Native.GetVJDAxisExist(id, 0x31), Native.GetVJDAxisExist(id, 0x35), Native.DllPath);
    }

    public VJoyDevice(uint id = 1)
    {
        if (id is < 1 or > 16) throw new ArgumentOutOfRangeException(nameof(id));
        this.id = id;
        var info = Inspect(id);
        if (!info.Enabled) throw new IOException("vJoy driver is not enabled.");
        if (!info.DriverMatches) throw new IOException("vJoy DLL and driver versions do not match.");
        if (!info.AxisX || !info.AxisY || !info.AxisRz || info.Buttons < 8)
            throw new IOException("Configure vJoy device with X/Y/Rz and at least 8 buttons (32 recommended) before acquisition.");
        if (info.DeviceStatus != 1) throw new IOException($"vJoy device is not free (status {info.DeviceStatus}).");
        buttonCount = Math.Min(info.Buttons, 32);
        x = Range(0x30); y = Range(0x31); rz = Range(0x35);
        if (!Native.AcquireVJD(id)) throw new IOException("vJoy acquisition failed.");
        try { Write(OutputState.Neutral); for (var b = 1; b <= Math.Min(info.Buttons, 128); b++) Check(Native.SetBtn(false, id, (byte)b)); }
        catch { Native.RelinquishVJD(id); throw; }
    }

    public void Write(OutputState state)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!double.IsFinite(state.Steering) || !double.IsFinite(state.Throttle) || !double.IsFinite(state.Brake))
            throw new ArgumentException("Non-finite output.");
        // Zero throttle/brake is the minimum axis value, never the driver's reset midpoint.
        Check(Native.SetAxis(Scale((Math.Clamp(state.Steering, -1, 1) + 1) / 2, x), id, 0x30));
        Check(Native.SetAxis(Scale(state.Throttle, y), id, 0x31));
        Check(Native.SetAxis(Scale(state.Brake, rz), id, 0x35));
        var mask = buttonCount >= 32 ? uint.MaxValue : (1u << buttonCount) - 1u;
        var current = state.Buttons & mask;
        var changed = current ^ previousButtons;
        for (byte b = 1; b <= buttonCount; b++)
            if ((changed & (1u << (b - 1))) != 0) Check(Native.SetBtn((current & (1u << (b - 1))) != 0, id, b));
        previousButtons = current;
    }

    private (int, int) Range(uint axis)
    {
        if (!Native.GetVJDAxisMin(id, axis, out var min) || !Native.GetVJDAxisMax(id, axis, out var max) || max <= min)
            throw new IOException("Invalid vJoy axis range.");
        return (min, max);
    }
    private static int Scale(double unit, (int Min, int Max) range) =>
        (int)Math.Round(range.Min + Math.Clamp(unit, 0, 1) * (range.Max - range.Min));
    private static void Check(bool ok) { if (!ok) throw new IOException("vJoy output failed; pause the game and inspect device ownership."); }
    public void Dispose()
    {
        if (disposed) return;
        try { Write(OutputState.Neutral); } finally { disposed = true; Native.RelinquishVJD(id); }
    }

    private static class Native
    {
        public static readonly string DllPath;
        static Native()
        {
            var requested = Environment.GetEnvironmentVariable("VJOY_INTERFACE_DLL");
            DllPath = string.IsNullOrWhiteSpace(requested)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "vJoy", "x64", "vJoyInterface.dll")
                : Path.GetFullPath(requested);
            if (!File.Exists(DllPath)) throw new DllNotFoundException($"vJoy x64 interface was not found at {DllPath}.");
            NativeLibrary.SetDllImportResolver(typeof(VJoyDevice).Assembly,
                (name, _, _) => name == "vJoyInterface.dll" ? NativeLibrary.Load(DllPath) : IntPtr.Zero);
        }
        [DllImport("vJoyInterface.dll", CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.Bool)] public static extern bool vJoyEnabled();
        [DllImport("vJoyInterface.dll", CallingConvention = CallingConvention.Cdecl)] public static extern ushort GetvJoyVersion();
        [DllImport("vJoyInterface.dll", CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.Bool)] public static extern bool DriverMatch(out ushort dll, out ushort driver);
        [DllImport("vJoyInterface.dll", CallingConvention = CallingConvention.Cdecl)] public static extern int GetVJDStatus(uint id);
        [DllImport("vJoyInterface.dll", CallingConvention = CallingConvention.Cdecl)] public static extern int GetVJDButtonNumber(uint id);
        [DllImport("vJoyInterface.dll", CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.Bool)] public static extern bool GetVJDAxisExist(uint id, uint axis);
        [DllImport("vJoyInterface.dll", CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.Bool)] public static extern bool GetVJDAxisMin(uint id, uint axis, out int min);
        [DllImport("vJoyInterface.dll", CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.Bool)] public static extern bool GetVJDAxisMax(uint id, uint axis, out int max);
        [DllImport("vJoyInterface.dll", CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.Bool)] public static extern bool AcquireVJD(uint id);
        [DllImport("vJoyInterface.dll", CallingConvention = CallingConvention.Cdecl)] public static extern void RelinquishVJD(uint id);
        [DllImport("vJoyInterface.dll", CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.Bool)] public static extern bool SetAxis(int value, uint id, uint axis);
        [DllImport("vJoyInterface.dll", CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.Bool)] public static extern bool SetBtn([MarshalAs(UnmanagedType.Bool)] bool value, uint id, byte button);
    }
}
