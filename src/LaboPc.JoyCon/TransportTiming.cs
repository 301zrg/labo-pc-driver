namespace LaboPc.JoyCon;

/// <summary>Host-side timing only; read completion is not sensor exposure time.</summary>
public readonly record struct TransportTiming(long ReadStartedUs, long ReadCompletedUs,
    long DispatchCompletedUs, int ReportLength, byte ReportId, byte? DeviceTimer, bool TimedOut);
