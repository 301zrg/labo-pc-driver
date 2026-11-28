namespace LaboPc.Core;

public sealed record TestCue(string Target, string Phase, string Text, int DurationMs, int Repetition = 0);
public sealed record CueNotice(int Index, int Total, TestCue Cue, long DisplayedUs);
public interface ITestClock
{
    long NowUs { get; }
    Task DelayAsync(int milliseconds, CancellationToken cancellationToken);
}
public sealed class LocalTestClock : ITestClock
{
    public long NowUs => MonotonicClock.NowUs;
    public Task DelayAsync(int milliseconds, CancellationToken cancellationToken) => Task.Delay(milliseconds, cancellationToken);
}

/// <summary>Every cue gets its full interval after local display; never catch up by rushing missed cues.</summary>
public sealed class LocalCueRunner(ITestClock clock)
{
    public async Task RunAsync(IReadOnlyList<TestCue> cues, Func<CueNotice, Task> display,
        Func<string?> fault, Func<CueNotice, long, Task> completed, CancellationToken cancellationToken)
    {
        if (cues.Count == 0 || cues.Any(c => c.DurationMs is < 100 or > 1_800_000
            || string.IsNullOrWhiteSpace(c.Target) || string.IsNullOrWhiteSpace(c.Text)))
            throw new ArgumentException("Invalid test cues.");
        for (var i = 0; i < cues.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CheckFault(fault);
            var beforeDisplay = clock.NowUs;
            var notice = new CueNotice(i, cues.Count, cues[i], beforeDisplay);
            await display(notice).WaitAsync(cancellationToken);
            var displayed = clock.NowUs;
            if (displayed < beforeDisplay || displayed - beforeDisplay > 500_000)
                throw new InvalidOperationException("本机提示显示延迟超过500毫秒，本项已停止；请勿追加动作。");
            notice = notice with { DisplayedUs = displayed };
            var end = checked(displayed + (long)notice.Cue.DurationMs * 1000);
            while (clock.NowUs < end)
            {
                cancellationToken.ThrowIfCancellationRequested();
                CheckFault(fault);
                if (clock.NowUs < displayed) throw new InvalidOperationException("Test clock moved backwards.");
                var remainingMs = (int)Math.Clamp((end - clock.NowUs + 999) / 1000, 1, 25);
                await clock.DelayAsync(remainingMs, cancellationToken);
            }
            cancellationToken.ThrowIfCancellationRequested();
            CheckFault(fault);
            await completed(notice, clock.NowUs).WaitAsync(cancellationToken);
        }
    }
    private static void CheckFault(Func<string?> fault)
    {
        if (fault() is string reason) throw new InvalidOperationException(reason);
    }
}

public sealed class InputFreshnessMonitor
{
    private readonly long expiryUs;
    private long receivedUs;
    private long advancedUs;
    private byte? timer;
    private string? latched;
    public bool Active { get; private set; }
    public double MaximumGapMs { get; private set; }
    public long Reports { get; private set; }
    public InputFreshnessMonitor(long expiryUs = 150_000)
    {
        if (expiryUs <= 0) throw new ArgumentOutOfRangeException(nameof(expiryUs));
        this.expiryUs = expiryUs;
    }
    public void Begin(long latestUs, byte latestTimer)
    {
        if (latestUs <= 0) throw new ArgumentOutOfRangeException(nameof(latestUs));
        receivedUs = advancedUs = latestUs; timer = latestTimer;
        latched = null; Reports = 0; MaximumGapMs = 0; Active = true;
    }
    public void End() => Active = false;
    public void Observe(long sourceUs, byte deviceTimer)
    {
        if (!Active) return;
        var gap = sourceUs - receivedUs;
        if (gap > 0) MaximumGapMs = Math.Max(MaximumGapMs, gap / 1000.0);
        if (sourceUs <= 0 || gap <= 0 || gap > expiryUs) latched ??= "实际输入间隔超过150毫秒或时间异常";
        var stepUs = timer.HasValue ? ((deviceTimer - timer.Value + 256) & 255) * 5000L : 0;
        if (stepUs > expiryUs) latched ??= "Joy-Con传感器计时器间隔过大";
        if (stepUs > 0) advancedUs = sourceUs;
        receivedUs = sourceUs; timer = deviceTimer; Reports++;
        if (sourceUs - advancedUs > expiryUs) latched ??= "Joy-Con传感器计时器停止推进";
    }
    public string? Check(long nowUs)
    {
        if (!Active) return null;
        if (nowUs < receivedUs || nowUs - receivedUs > expiryUs || nowUs - advancedUs > expiryUs)
            latched ??= "输入已过期，请停止动作、唤醒手柄后手动重试本项";
        return latched;
    }
}
