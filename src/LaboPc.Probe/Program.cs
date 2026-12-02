using System.Text.Json;
using System.Globalization;
using LaboPc.Core;
using LaboPc.JoyCon;
using LaboPc.Output;
using LaboPc.Recording;
using LaboPc.Probe;

Console.OutputEncoding = System.Text.Encoding.UTF8;
try
{
    var command = args.FirstOrDefault() ?? "help";
    switch (command)
    {
        case "list":
            var devices = HidTransport.Enumerate();
            Console.WriteLine(JsonSerializer.Serialize(devices.Select((d, i) => new { index = i, d.Name, d.Side, d.InputLength, d.OutputLength, d.Path }),
                new JsonSerializerOptions { WriteIndented = true }));
            if (devices.Length == 0) Console.WriteLine("未发现已连接的初代 Joy-Con。请先蓝牙配对并按键唤醒，再重新扫描。");
            break;
        case "vjoy-info":
            Console.WriteLine(JsonSerializer.Serialize(VJoyDevice.Inspect(uint.Parse(Value("--device") ?? "1")), new JsonSerializerOptions { WriteIndented = true }));
            break;
        case "vigem-info":
            Console.WriteLine(JsonSerializer.Serialize(ViGEmXboxDevice.Inspect(), new JsonSerializerOptions { WriteIndented = true }));
            break;
        case "apply-ets2":
            var gameKind = string.Equals(Value("--game"), "ats", StringComparison.OrdinalIgnoreCase)
                ? GameIntegrationKind.Ats
                : GameIntegrationKind.Ets2;
            var mapPath = Value("--mapping") ?? Path.Combine("profiles", gameKind == GameIntegrationKind.Ats ? "user/ats.json" : "ets2-mapping.json");
            var mapping = ControllerMappingProfile.LoadOrDefault(mapPath, gameKind == GameIntegrationKind.Ats ? "ats" : "ets2");
            var applied = Ets2ConfigInstaller.BackupAndApplyAll(mapping, gameKind, enableSteeringCamera: !args.Contains("--no-steer-cam"), Value("--ets2-root") ?? Value("--game-root"));
            Console.WriteLine(JsonSerializer.Serialize(applied, new JsonSerializerOptions { WriteIndented = true }));
            break;
        case "vjoy-test":
            if (!args.Contains("--allow-axis-test")) throw new ArgumentException("此命令会移动虚拟轴。暂停或退出驾驶游戏后，加 --allow-axis-test 执行。");
            using (var vjoy = new VJoyDevice(uint.Parse(Value("--device") ?? "1")))
            {
                Console.WriteLine("请在 joy.cpl 查看：中立 → 左 → 右 → 油门 → 刹车 → 按钮1/2 → 中立。");
                var states = new[] { OutputState.Neutral, new(-1, 0, 0, 0), new(1, 0, 0, 0),
                    new(0, 0.5, 0, 0), new(0, 1, 0, 0), new(0, 0, 0.5, 0), new(0, 0, 1, 0),
                    new(0, 0, 0, 1), OutputState.Neutral, new(0, 0, 0, 2), OutputState.Neutral };
                foreach (var state in states) { vjoy.Write(state); await Task.Delay(1000); }
            }
            break;
        case "capture":
            await CaptureAsync();
            break;
        case "ir-cluster-probe":
            await IrClusterProbeAsync();
            break;
        case "ir-geometry":
            var geometry = IrGeometryReplay.Analyze(
                Value("--recording") ?? throw new ArgumentException("请用 --recording 指定 IR 记录目录。"),
                Value("--out") ?? throw new ArgumentException("请用 --out 指定新的分析结果目录。"),
                byte.Parse(Value("--threshold") ?? "40", CultureInfo.InvariantCulture), args.Contains("--align-imu"));
            Console.WriteLine(JsonSerializer.Serialize(new { geometry.Algorithm, geometry.Threshold, geometry.Frames,
                geometry.References, geometry.PullCandidates, geometry.FreshAtCompletion, geometry.StatusCounts,
                geometry.Holds, geometry.Note }, new JsonSerializerOptions { WriteIndented = true }));
            break;
        case "pedal-calibrate":
            var releasedRecording = Value("--released") ?? throw new ArgumentException("请用 --released 指定松开记录。");
            var pressedRecording = Value("--pressed") ?? throw new ArgumentException("请用 --pressed 指定满踩记录。");
            var releasedReference = PedalReplay.ObserveReference(releasedRecording, "pedal-released");
            var pressedReference = PedalReplay.ObserveReference(pressedRecording, "pedal-full");
            var pedalCalibration = new PedalCalibration(releasedReference.Gravity(), pressedReference.Gravity(),
                double.Parse(Value("--release-deadzone") ?? "0.02", CultureInfo.InvariantCulture),
                double.Parse(Value("--pressed-deadzone") ?? "0.02", CultureInfo.InvariantCulture));
            var profilePath = Value("--profile") ?? "profiles/pedal.json";
            PedalProfileStore.Save(profilePath, pedalCalibration);
            Console.WriteLine(JsonSerializer.Serialize(new { profilePath, pedalCalibration.SpanDegrees, pedalCalibration.Deadzone, pedalCalibration.PressedDeadzone, releasedReference, pressedReference },
                new JsonSerializerOptions { WriteIndented = true }));
            break;
        case "pedal-replay":
            var pedalProfile = PedalProfileStore.Load(Value("--profile") ?? "profiles/pedal.json")
                ?? throw new InvalidDataException("请先生成踏板配置。");
            var pedalRecording = Value("--recording") ?? throw new ArgumentException("请用 --recording 指定踏板记录。");
            Console.WriteLine(JsonSerializer.Serialize(PedalReplay.Analyze(pedalRecording, pedalProfile, Value("--trace"), Value("--start-label") ?? "pedal-released"),
                new JsonSerializerOptions { WriteIndented = true }));
            break;
        case "aux-replay":
            var auxReplayRecording = Value("--recording") ?? throw new ArgumentException("请用 --recording 指定辅助动作记录。");
            var auxReplayProfile = AuxProfileStore.Load(Value("--profile") ?? "profiles/aux-plane-candidate.json")
                ?? throw new InvalidDataException("请先生成辅助候选标定档。");
            Console.WriteLine(JsonSerializer.Serialize(AuxReplay.Track(auxReplayRecording, auxReplayProfile,
                Value("--start-label") ?? "plane-released-natural", Value("--trace")),
                new JsonSerializerOptions { WriteIndented = true }));
            break;

        case "aux-calibrate":
            var auxCalibrationRecording = Value("--recording") ?? throw new ArgumentException("请用 --recording 指定完整的辅助标定记录。");
            var auxCalibrationLabels = new[] { Value("--center-label") ?? "plane-center-manual",
                Value("--forward-label") ?? "plane-forward-full", Value("--left-label") ?? "plane-left-full",
                Value("--right-label") ?? "plane-right-full", Value("--released-label") ?? "plane-released-natural" };
            var auxReferences = AuxReplay.Analyze(auxCalibrationRecording, auxCalibrationLabels, auxCalibrationLabels[0]);
            var historicalWindowSelection = args.Contains("--use-last-valid-window");
            if (auxReferences.Holds.Any(h => h.LastAcceptedWindow is null || !historicalWindowSelection && !h.StationaryAtEnd))
                throw new InvalidDataException("参考保持段没有所需的合格静止窗口；默认要求段末稳定。历史窗口只能显式用于待验证候选几何，不能当作当前新鲜输入。");
            var vectors = auxReferences.Holds.Select(h => h.LastAcceptedWindow!.Gravity)
                .Select(g => new System.Numerics.Vector3(g[0], g[1], g[2])).ToArray();
            var auxCalibration = new AuxTiltCalibration(vectors[0], vectors[1], vectors[2], vectors[3], vectors[4],
                double.Parse(Value("--brake-deadzone") ?? "0.05", CultureInfo.InvariantCulture),
                double.Parse(Value("--full-brake-deadzone") ?? "0.02", CultureInfo.InvariantCulture),
                double.Parse(Value("--forward-overtravel") ?? "10", CultureInfo.InvariantCulture),
                double.Parse(Value("--lateral-overtravel") ?? "10", CultureInfo.InvariantCulture), args.Contains("--filter-brake-onset"));
            var auxProfilePath = Value("--profile") ?? "profiles/aux-plane-candidate.json";
            AuxProfileStore.Save(auxProfilePath, auxCalibration);
            Console.WriteLine(JsonSerializer.Serialize(new { auxProfilePath, auxCalibrationRecording, historicalWindowSelection, auxCalibration.ForwardSpanDegrees,
                auxCalibration.LeftSpanDegrees, auxCalibration.RightSpanDegrees, auxCalibration.ReleasedForwardDegrees,
                auxCalibration.LeftForwardDegrees, auxCalibration.RightForwardDegrees, auxCalibration.ForwardOvertravelDegrees, auxCalibration.LateralOvertravelDegrees, auxCalibration.FilterBrakeOnset, auxReferences,
                status = "candidate geometry only; independent mapping validation required" },
                new JsonSerializerOptions { WriteIndented = true }));
            break;

        case "aux-poses":
            var auxRecording = Value("--recording") ?? throw new ArgumentException("请用 --recording 指定辅助组件记录。");
            var auxLabels = (Value("--labels") ?? throw new ArgumentException("请用 --labels 指定逗号分隔的保持标签。"))
                .Split(',', StringSplitOptions.TrimEntries);
            Console.WriteLine(JsonSerializer.Serialize(AuxReplay.Analyze(auxRecording, auxLabels, Value("--reference"),
                double.Parse(Value("--hold-seconds") ?? "10", CultureInfo.InvariantCulture)),
                new JsonSerializerOptions { WriteIndented = true }));
            break;

        case "wheel-replay":
            var recording = Value("--recording") ?? throw new ArgumentException("请用 --recording 指定一整个记录目录。");
            Console.WriteLine(JsonSerializer.Serialize(WheelReplay.Analyze(recording), new JsonSerializerOptions { WriteIndented = true }));
            break;
        case "replay":
            var path = Value("--file") ?? throw new ArgumentException("请用 --file 指定 hid.bin。");
            var side = ParseSide(Value("--side") ?? "right");
            Console.WriteLine(JsonSerializer.Serialize(RawReplay.Summarize(path, side, args.Contains("--ir") ? Settings() : null),
                new JsonSerializerOptions { WriteIndented = true }));
            break;
        default:
            Console.WriteLine("""
                Labo PC Driver — P0采集工具
                list
                vjoy-info [--device 1]
                capture --side right --role wheel --ir [--width 40] [--exposure 100] [--duration 60]
                capture --side left --role pedal [--duration 60]
                capture --index N --role aux --ir
                replay --file recordings/.../hid.bin --side right --ir [--width 40]
                aux-replay --recording 辅助动作记录目录 [--profile profiles/aux-plane-candidate.json] [--start-label plane-released-natural] [--trace 轨迹.csv]
                aux-calibrate --recording 完整辅助记录目录 [--profile profiles/aux-plane-candidate.json] [--brake-deadzone 0.05] [--full-brake-deadzone 0.02] [--forward-overtravel 10] [--lateral-overtravel 10] [--filter-brake-onset] [--use-last-valid-window]
                aux-poses --recording 辅助记录目录 --labels plane-neutral-natural,plane-forward [--reference plane-neutral-natural] [--hold-seconds 10]
                wheel-replay --recording recordings/实际目录
                ir-geometry --recording IR记录目录 --out 新分析目录 [--threshold 40] [--align-imu 原槽汽车同步姿态假设]
                pedal-calibrate --released 松开记录目录 --pressed 满踩记录目录 [--profile profiles/pedal.json]
                pedal-replay --recording 踏板记录目录 [--profile profiles/pedal.json] [--trace 轨迹.csv] [--start-label pedal-sweep-start]
                vjoy-test --allow-axis-test
                采集时按1/2/3标记逆时针参考/中心/顺时针参考，4/5标记踏板松开/踩满，Q停止。
                可选 --wait-device 秒数 等待唤醒；--control-file 新文件路径；追加 label:动作名 或 stop 一行控制连续采集。
                aux采集可加 --aux-profile profiles/aux-plane-candidate.json 实时预览；静止自然松开时显式追加 resume-aux，不自动恢复，不发送游戏输入。
                本工具只采集与回放，不把手柄动作自动发送给游戏。
                """);
            break;
    }
}
catch (Exception e) { Console.Error.WriteLine(e.GetBaseException().Message); Environment.ExitCode = 1; }

async Task CaptureAsync()
{
    var side = ParseSide(Value("--side") ?? "right");
    var role = Value("--role") ?? "probe";
    AuxCapturePreview? auxPreview = null;
    if (Value("--aux-profile") is { } auxPreviewProfilePath)
    {
        if (role != "aux" || side != JoyConSide.Right)
            throw new ArgumentException("--aux-profile 只用于右手柄 aux 角色的候选预览。");
        if (Value("--control-file") is null)
            throw new ArgumentException("实时辅助预览需要 --control-file，以便显式恢复。");
        var calibration = AuxProfileStore.Load(auxPreviewProfilePath)
            ?? throw new InvalidDataException("未找到辅助候选档。");
        auxPreview = new(calibration);
    }
    var available = HidTransport.Enumerate();
    var candidates = available.Where(d => d.Side == side).ToArray();
    JoyConDevice selected;
    var index = Value("--index");
    var waitSeconds = int.Parse(Value("--wait-device") ?? "0");
    if (waitSeconds is < 0 or > 300) throw new ArgumentException("wait-device 需在0–300秒。");
    var discoveryStarted = MonotonicClock.NowUs;
    if (waitSeconds > 0 && candidates.Length == 0 && index is null) Console.WriteLine($"等待 {side} Joy-Con，最长 {waitSeconds} 秒…");
    while (candidates.Length == 0 && index is null && MonotonicClock.NowUs - discoveryStarted < waitSeconds * 1_000_000L)
    {
        await Task.Delay(500);
        available = HidTransport.Enumerate();
        candidates = available.Where(d => d.Side == side).ToArray();
    }
    if (index is not null)
    {
        var number = int.Parse(index);
        if (number < 0 || number >= available.Length) throw new ArgumentException("设备索引不在 list 输出范围内。");
        selected = available[number];
    }
    else
    {
        if (candidates.Length != 1) throw new ArgumentException($"发现 {candidates.Length} 只 {side} Joy-Con，请运行 list 并用 --index 指定设备。");
        selected = candidates[0];
    }
    var duration = int.Parse(Value("--duration") ?? "60");
    if (duration is < 1 or > 3600) throw new ArgumentException("duration 需在1–3600秒。");
    if (auxPreview is not null && selected.Side != JoyConSide.Right)
        throw new ArgumentException("辅助候选预览必须选择右 Joy-Con。");
    await using var session = new JoyConSession(selected);
    await using var recorder = new SessionRecorder(Value("--out") ?? "recordings", role, session);
    if (auxPreview is not null)
        AuxProfileStore.Save(Path.Combine(recorder.DirectoryPath, "aux-candidate-profile.json"), auxPreview.Calibration);
    using var cancellation = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancellation.Cancel(); };
    InputReport? latest = null; IrFrame? frame = null;
    session.Input += (r, receivedUs) =>
    {
        Volatile.Write(ref latest, r);
        if (auxPreview is not null && session.Ready && r.Imu.Length > 0)
            auxPreview.Add(session.Calibration.Apply(r.Imu[^1]), receivedUs, r.Timer);
    };
    session.Infrared += f => Volatile.Write(ref frame, f);
    session.Fault += e => Console.Error.WriteLine($"采集故障：{e}");
    Console.WriteLine($"记录目录：{recorder.DirectoryPath}");
    await session.InitializeAsync(args.Contains("--ir") ? Settings() : null, cancellation.Token);
    Console.WriteLine($"连接成功：{session.Identity?.Side}，固件 {session.Identity?.Firmware}，校准 {session.Calibration.Source}");
    if (auxPreview is not null)
    {
        if (session.Calibration.Source is not ("factory" or "user"))
            throw new InvalidDataException("辅助预览需要已验证的IMU校准。");
        Console.WriteLine("辅助候选预览未启用：确认自然松开并静止后，向控制文件追加 resume-aux 一行；不发送游戏输入。");
    }
    recorder.Label(Value("--label") ?? "capture-start");
    var controlPath = Value("--control-file");
    if (controlPath is not null)
    {
        controlPath = Path.GetFullPath(controlPath);
        if (File.Exists(controlPath)) throw new ArgumentException("控制文件已经存在，请使用新的文件名。");
        Directory.CreateDirectory(Path.GetDirectoryName(controlPath)!);
        File.WriteAllText(controlPath, "");
        Console.WriteLine($"动作控制文件：{controlPath}");
    }
    var consumedControlLines = 0;
    var start = MonotonicClock.NowUs;
    var nextStatus = start;
    try
    {
        while (MonotonicClock.NowUs - start < duration * 1_000_000L && session.LastError is null)
        {
            if (controlPath is not null)
            {
                string commands;
                try { commands = File.ReadAllText(controlPath); }
                catch (IOException) { commands = ""; }
                if (commands.Length > 65_536) throw new InvalidDataException("控制文件过大。");
                var lines = commands.Split('\n');
                var stop = false;
                // Only consume completed lines; a writer may still be appending the last line.
                for (; consumedControlLines < lines.Length - 1; consumedControlLines++)
                {
                    var line = lines[consumedControlLines].TrimEnd('\r');
                    if (line.Length == 0) continue;
                    if (line == "stop") { stop = true; break; }
                    if (line == "resume-aux")
                    {
                        if (auxPreview is null) throw new InvalidDataException("resume-aux 需要 --aux-profile。");
                        if (auxPreview.Resume(out var resumeReason))
                        {
                            recorder.Label("aux-preview-resumed");
                            Console.WriteLine("辅助预览已显式恢复，计数清零。");
                        }
                        else Console.WriteLine($"辅助预览恢复失败：{resumeReason}");
                        continue;
                    }
                    if (!line.StartsWith("label:", StringComparison.Ordinal)) throw new InvalidDataException("未知采集控制命令。");
                    var action = line[6..]; recorder.Label(action); Console.WriteLine($"标记：{action}");
                }
                if (stop) break;
            }
            if (!Console.IsInputRedirected && Console.KeyAvailable)
            {
                var key = Console.ReadKey(true).Key;
                if (key == ConsoleKey.Q) break;
                var label = key switch { ConsoleKey.D1 => "wheel-left", ConsoleKey.D2 => "wheel-center",
                    ConsoleKey.D3 => "wheel-right", ConsoleKey.D4 => "pedal-released", ConsoleKey.D5 => "pedal-full", _ => null };
                if (label is not null) { recorder.Label(label); Console.WriteLine($"标记：{label}"); }
            }
            var now = MonotonicClock.NowUs;
            if (now >= nextStatus)
            {
                nextStatus = now + 1_000_000;
                var current = Volatile.Read(ref latest);
                var currentFrame = Volatile.Read(ref frame);
                if (current?.Imu.Length > 0)
                {
                    var imu = session.Calibration.Apply(current.Imu[^1]);
                    Console.WriteLine(FormattableString.Invariant($"加速度(g) {imu.AccelerationG.X:F3}/{imu.AccelerationG.Y:F3}/{imu.AccelerationG.Z:F3} | 角速度(°/s) {imu.GyroDps.X:F2}/{imu.GyroDps.Y:F2}/{imu.GyroDps.Z:F2} | IR帧 {currentFrame?.Sequence ?? 0} | 丢帧 {session.DroppedIrFrames}"));
                }
                if (auxPreview is not null) Console.WriteLine(auxPreview.Status());
            }
            await Task.Delay(50, cancellation.Token);
        }
    }
    catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
    recorder.Label("capture-stop");
    await session.DisposeAsync();
    await recorder.DisposeAsync();
    if (session.LastError is not null) throw new IOException(session.LastError);
    Console.WriteLine("采集完成，记录已保存。");
}

static JoyConSide ParseSide(string side) => side.ToLowerInvariant() switch
{
    "left" or "l" => JoyConSide.Left, "right" or "r" => JoyConSide.Right,
    _ => throw new ArgumentException("side 必须为 left 或 right。")
};

async Task IrClusterProbeAsync()
{
    var available = HidTransport.Enumerate();
    var rightDevices = available.Where(d => d.Side == JoyConSide.Right).ToArray();
    if (rightDevices.Length == 0)
        throw new InvalidOperationException("未发现已连接的右 Joy-Con (R)。请先关闭占用手柄的程序并按键唤醒。");
    var idxStr = Value("--index");
    var selected = idxStr is not null
        ? available[int.Parse(idxStr, CultureInfo.InvariantCulture)]
        : rightDevices[0];
    if (selected.Side != JoyConSide.Right)
        throw new ArgumentException("ir-cluster-probe 必须使用右 Joy-Con (R)。");

    var durationSec = double.Parse(Value("--duration") ?? "3", CultureInfo.InvariantCulture);
    var exposureUs = int.Parse(Value("--exposure") ?? "85", CultureInfo.InvariantCulture);
    var gain = int.Parse(Value("--gain") ?? "1", CultureInfo.InvariantCulture);
    var led = int.Parse(Value("--led") ?? "9", CultureInfo.InvariantCulture);
    var exFilter = byte.Parse(Value("--ex-filter") ?? "0", CultureInfo.InvariantCulture);
    var minInt = byte.Parse(Value("--min-intensity") ?? "80", CultureInfo.InvariantCulture);
    var minPx = ushort.Parse(Value("--min-pixels") ?? "24", CultureInfo.InvariantCulture);
    var maxPx = int.Parse(Value("--max-pixels") ?? "4000", CultureInfo.InvariantCulture);
    var pollUs = int.Parse(Value("--poll-us") ?? "0", CultureInfo.InvariantCulture);

    var settings = IrSettings.CarClustering320x240(exposureUs, gain, led, exFilter, minInt, minPx, maxPx, pollUs);
    await using var session = new JoyConSession(selected);
    var frames = new List<IrClusterFrame>();
    var imuSamples = new List<(long Us, CalibratedImu Imu)>();
    var rawTypeCounts = new Dictionary<byte, int>();
    byte[]? firstRawDataPacket = null;

    session.Raw += r =>
    {
        if (!r.Output && r.Data.Length >= 50 && r.Data[0] == 0x31)
        {
            lock (rawTypeCounts)
            {
                var t = r.Data[49];
                rawTypeCounts[t] = rawTypeCounts.GetValueOrDefault(t) + 1;
                if (t == 0x03 && firstRawDataPacket is null)
                    firstRawDataPacket = (byte[])r.Data.Clone();
            }
        }
    };
    session.Input += (rep, us) =>
    {
        if (session.Ready && rep.Imu.Length > 0)
            lock (imuSamples) imuSamples.Add((us, session.Calibration.Apply(rep.Imu[^1])));
    };
    session.ClusterInfrared += cf =>
    {
        lock (frames) frames.Add(cf);
    };

    await session.InitializeAsync(settings);
    Dictionary<byte, byte[]>? regPages = null;
    if (args.Contains("--dump-regs"))
    {
        regPages = await session.ReadIrRegisterPagesAsync(0, 4);
        // Re-kick streaming ACK after register dump
        await Task.Delay(20);
    }

    await Task.Delay(TimeSpan.FromSeconds(durationSec));
    await session.DisposeAsync();

    IrClusterFrame[] snapshot;
    lock (frames) snapshot = frames.ToArray();
    var intervalsMs = new List<double>();
    for (var i = 1; i < snapshot.Length; i++)
        intervalsMs.Add((snapshot[i].ReceivedUs - snapshot[i - 1].ReceivedUs) / 1000.0);
    intervalsMs.Sort();
    double Percentile(double p) => intervalsMs.Count == 0 ? 0 : intervalsMs[Math.Clamp((int)Math.Ceiling(intervalsMs.Count * p) - 1, 0, intervalsMs.Count - 1)];

    CalibratedImu? latestImu = null;
    lock (imuSamples) if (imuSamples.Count > 0) latestImu = imuSamples[^1].Imu;
    double? phaseDeg = null;
    if (latestImu is { } m && CarMechanismDecoder.TryComputeGravityPhaseDegrees(m.AccelerationG, out var ph))
        phaseDeg = ph;

    var sampleFrame = snapshot.LastOrDefault();
    var output = new
    {
        device = new { selected.Name, session.Identity?.Mac, session.Identity?.Firmware, calibration = session.Calibration.Source },
        settings,
        durationSec,
        totalClusterFrames = snapshot.Length,
        measuredFps = snapshot.Length > 1 ? (snapshot.Length - 1) / ((snapshot[^1].ReceivedUs - snapshot[0].ReceivedUs) / 1_000_000.0) : 0,
        intervalP50Ms = Percentile(0.50),
        intervalP95Ms = Percentile(0.95),
        intervalMaxMs = intervalsMs.Count > 0 ? intervalsMs[^1] : 0,
        imuPackets = imuSamples.Count,
        gravityPhaseDegrees = phaseDeg,
        report31SubtypeCounts = rawTypeCounts.ToDictionary(kv => $"0x{kv.Key:X2}", kv => kv.Value),
        firstPacketBytes49To140Hex = firstRawDataPacket is null ? null
            : Convert.ToHexString(firstRawDataPacket.AsSpan(49, Math.Min(92, firstRawDataPacket.Length - 49))),
        registerPagesHex = regPages?.ToDictionary(kv => $"page_{kv.Key}", kv => Convert.ToHexString(kv.Value)),
        sampleFrame = sampleFrame is null ? null : new
        {
            sampleFrame.Sequence,
            sampleFrame.PacketCounter,
            headerModeHex = $"0x{sampleFrame.HeaderMode:X2}",
            sampleFrame.AvgFrameIntensity,
            sampleFrame.WhitePixels,
            sampleFrame.AmbientNoisePixels,
            objectCountHeader = sampleFrame.ObjectCountHeader,
            clusterCount = sampleFrame.Clusters.Length,
            clusters = sampleFrame.Clusters
        }
    };

    var json = JsonSerializer.Serialize(output, new JsonSerializerOptions { WriteIndented = true });
    if (Value("--save") is { } savePath)
        File.WriteAllText(savePath, json, new System.Text.UTF8Encoding(false));
    Console.WriteLine(json);
}
IrSettings Settings()
{
    var width = int.Parse(Value("--width") ?? "40");
    var settings = new IrSettings(width, width * 3 / 4, int.Parse(Value("--exposure") ?? "100"), int.Parse(Value("--gain") ?? "1"));
    settings.Validate(); return settings;
}
string? Value(string key)
{
    var index = Array.IndexOf(args, key);
    if (index < 0) return null;
    if (index + 1 == args.Length) throw new ArgumentException($"Missing value for {key}");
    return args[index + 1];
}
