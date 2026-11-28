namespace LaboPc.Core;

public sealed record LocalTestPlan(string Id, string Component, string Title, string Role,
    bool Infrared, bool AnalyzeAxes, string Setup, int? ExpectedCycles, string ExpectedSignals,
    IReadOnlyList<TestCue> Cues)
{
    public int DurationSeconds => Cues.Sum(c => c.DurationMs) / 1000 + 5;
    public override string ToString() => $"{Title}（约{DurationSeconds}秒）";
}

public static class TestPlanCatalog
{
    public static IReadOnlyList<LocalTestPlan> All { get; } = Create();
    public static IReadOnlyList<LocalTestPlan> IrResearch { get; } =
        All.Where(p => p.Id is "car-pull" or "car-turn-only" or "car-turn-pull" or "car-ir-idle").ToArray();
    private static LocalTestPlan[] Create()
    {
        var plans = new List<LocalTestPlan>();
        var steps = new List<TestCue>();
        void Cue(string target, string phase, string text, int seconds, int repeat = 0) =>
            steps.Add(new(target, phase, text, seconds * 1000, repeat));
        void Pose(string target, string text, int hold = 8, int repeat = 0)
        {
            Cue(target, "move", text, 2, repeat);
            Cue(target, "hold", "保持：" + text, hold, repeat);
        }
        void Save(string id, string component, string title, string role, bool ir, bool axes,
            string setup, int? cycles, string expected)
        {
            plans.Add(new(id, component, title, role, ir, axes, setup, cycles, expected, steps.ToArray()));
            steps.Clear();
        }
        const string PlaneSetup = "右Joy-Con装原钥匙及飞机原槽。底座固定、自然后端松开。始终托着杆慢放，禁止放手让底座倾倒。";
        const string WheelSetup = "右Joy-Con装原钥匙及汽车原槽。固定汽车外壳，轮面在你选定的参考中心。没有机械止点。";
        const string PedalSetup = "左Joy-Con装踏板原槽，底座平放，踏板完全松开。";

        Pose("plane-center", "手动扶到设计中心，前后左右居中");
        Pose("plane-forward", "从中心只向前轻推到正常行程末端");
        Pose("plane-left", "先回设计中心，再只向左到正常行程末端");
        Pose("plane-right", "先回设计中心，再只向右到正常行程末端");
        Pose("plane-released", "手托慢回自然后端，完全松开并固定底座");
        Save("plane-poses", "飞机", "1 安装方向与五姿态记录", "aux", false, false, PlaneSetup, null,
            "只采集方向/标定证据；不在同一批自动修改已有参数。A、B两面分别执行。");

        for (var r = 1; r <= 3; r++)
        {
            Pose("plane-left", "按正常手感回中，再向左到底", 2, r);
            Pose("plane-center", "回到你认为的设计中心", 2, r);
            Pose("plane-right", "向右到底，前后保持居中", 2, r);
            Pose("plane-center", "回设计中心", 2, r);
        }
        Pose("plane-released", "手托慢回自然后端，完全松开", 5);
        Save("plane-lateral", "飞机", "2 纯左右换挡三轮", "aux", false, true, PlaneSetup, 3,
            "升/降挡各3次；全段零刹车，保持不重复。");
        for (var r = 1; r <= 3; r++)
        {
            Pose("plane-forward", "向前轻推到正常行程末端", 2, r);
            Pose("plane-released", "手托着慢放回自然后端，松开", 2, r);
        }
        Cue("plane-released", "rest", "结束动作，保持完全松开", 5);
        Save("plane-brake", "飞机", "3 前推刹车三次", "aux", false, true, PlaneSetup, 3,
            "3次满量/有效释放，无误换挡，最终零刹车。");
        for (var r = 1; r <= 2; r++)
        {
            Pose("plane-forward", "左右居中，前推接通刹车", 3, r);
            Pose("plane-forward-left", "保持前推，同时向左", 2, r);
            Pose("plane-forward-center", "保持前推，左右回中", 2, r);
            Pose("plane-forward-right", "保持前推，同时向右", 2, r);
            Pose("plane-forward-center", "保持前推，左右回中", 2, r);
            Pose("plane-released", "手托慢回自然后端，完全松开", 3, r);
        }
        Save("plane-combined", "飞机", "4 刹车与换挡组合两轮", "aux", false, true,
            PlaneSetup + "若原机构无法同时偏转，点击“跳过”并说明；不要硬推。", 2,
            "已接通刹车与左右换挡共存，回位释放。");
        Cue("plane-released", "rest", "保持自然后端，不操作", 30);
        Save("plane-rest", "飞机", "5 自然后端静止", "aux", false, false, PlaneSetup, null, "无断流，记录静止姿态。");
        ButtonSteps("key-r", "按钥匙顶部纸板按钮", 3);
        Save("plane-key", "飞机", "6 钥匙R键三次", "aux", false, false, PlaneSetup, 3, "识别R按下/松开，保持不连发。");
        ButtonSteps("plane-trigger", "按飞机上方扳机", 3);
        Save("plane-trigger", "飞机", "7 上方IR扳机三次", "aux", true, false, PlaneSetup, 3,
            "结构诊断：比较IR按下/松开，不能当作已可绑定。");
        for (var r = 1; r <= 20; r++)
        {
            Pose("pedal-full", "正常踩到底", 1, r);
            Pose("pedal-released", "缓慢松开，让踏板自行回位", 1, r);
        }
        Cue("pedal-released", "rest", "完全松开，不操作", 5);
        Save("pedal-cycles", "踏板", "1 踩满松开20次", "pedal", false, true, PedalSetup, 20, "满量/释放20次，回位零油门。");
        for (var r = 1; r <= 2; r++)
            foreach (var (target, text) in new[] { ("quarter", "约四分之一"), ("half", "约半程"), ("three-quarter", "约四分之三") })
            {
                Pose("pedal-" + target, "踩到" + text + "行程，按感觉即可", 5, r);
                Pose("pedal-released", "完全松开", 3, r);
            }
        Save("pedal-levels", "踏板", "2 中间行程与回位", "pedal", false, true, PedalSetup, null,
            "连续、单调、保持稳定；手动比例不是精密真值。");
        Pose("wheel-ccw90", "从参考中心逆时针转约90度", 6);
        Pose("wheel-center", "顺时针回参考中心", 6);
        Pose("wheel-cw90", "顺时针转约90度", 6);
        Pose("wheel-center", "逆时针回参考中心", 6);
        Save("wheel-positions", "汽车", "1 中心与左右90度", "wheel", false, true, WheelSetup, null,
            "方向与人工参考位置一致。A、B两面分别执行。");
        for (var r = 1; r <= 2; r++)
        {
            Cue("wheel-cw720", "move", "用约8秒顺时针转两整圈", 8, r);
            Cue("wheel-cw720", "hold", "保持当前位置", 3, r);
            Cue("wheel-center", "move", "用约8秒逆时针两圈回起点", 8, r);
            Cue("wheel-center", "hold", "保持参考中心", 4, r);
        }
        Save("wheel-turns", "汽车", "2 多圈往返两轮", "wheel", false, true, WheelSetup, 2,
            "展开圈数、900度软件饱和、回中。");
        for (var r = 1; r <= 3; r++)
        {
            Cue("wheel-cw360", "move", "可控地用约2秒顺时针转一整圈", 2, r);
            Cue("wheel-cw360", "hold", "保持", 2, r);
            Cue("wheel-center", "move", "用约2秒逆时针一整圈回起点", 2, r);
            Cue("wheel-center", "hold", "保持参考中心", 3, r);
        }
        Save("wheel-fast", "汽车", "3 较快往返三轮", "wheel", false, true, WheelSetup, 3, "无角度突跳/漏圈，回中。");
        ButtonSteps("key-r", "按钥匙顶部纸板按钮", 3);
        Save("wheel-key", "汽车", "4 钥匙R键三次", "wheel", false, false, WheelSetup, 3, "R键按下/松开，保持不连发。");

        foreach (var (target, text) in new[] {
            ("car-side-lever", "只将左侧独立拨杆向下拨"),
            ("car-pull", "只将右侧拉手正常拉满"),
            ("car-left-paddle", "只拨左上拨杆"),
            ("car-right-paddle", "只拨右上拨杆") })
        {
            ButtonSteps(target, text, 3);
            Save(target, "汽车IR机关", text + "（三次）", "wheel", true, false,
                WheelSetup + "其他机关复位；本项仅采集图像结构。", 3, "独立IR状态、回位与串扰，待离线分析。");
        }
        foreach (var combined in new[] { false, true })
        {
            Cue("car-pull-released", "released", "轮面回参考中心，拉手和其他机关松开，保持静止", 6);
            for (var r = 1; r <= 3; r++)
            {
                Cue(combined ? "wheel-turn-pulling" : "wheel-turn-released", "move",
                    combined ? "用8秒缓慢顺时针转约90度，同时逐渐拉满右侧拉手" : "拉手保持松开，用8秒缓慢顺时针转约90度", 8, r);
                Cue(combined ? "car-pull" : "car-pull-released", "hold", combined ? "保持轮角和拉满的拉手" : "保持轮角，拉手松开", 5, r);
                Cue(combined ? "wheel-return-releasing" : "wheel-return-released", "move",
                    combined ? "用8秒缓慢逆时针回中心，同时逐渐松回右侧拉手" : "拉手保持松开，用8秒缓慢逆时针回中心", 8, r);
                Cue("car-pull-released", "hold", "保持参考中心，拉手完全松开", 5, r);
            }
            Save(combined ? "car-turn-pull" : "car-turn-only", "汽车IR组合",
                combined ? "转向同时拉放右拉手（三轮）" : "只转向，拉手不动（三轮）", "wheel", true, false,
                WheelSetup + "完全退出Steam。不要按钥匙按钮；跟随慢速提示，其他机关不动。", 3,
                "同步记录IMU与IR，核对转向串扰及同时操作；离线诊断，不输出游戏输入。");
        }
        for (var r = 1; r <= 6; r++)
        {
            Cue("idle-no-buttons", "rest", "不按任何手柄按钮，保持安装不动；可暂时离开，等待下一提示", 160, r);
            Cue("idle-motion", "move", "仍不按按钮：慢转轮面并拉放拉手，最后回参考中心、松开", 20, r);
        }
        Save("car-ir-idle", "汽车IR通信", "无按键持续采集（18分钟）", "wheel", true, false,
            WheelSetup + "完全退出Steam。声音开启；每约3分钟提示20秒轻缓操作，中间不需操作。全程不按实体按钮。", 6,
            "观察无按键时是否仍断开；任何断流立即停止，保存异常；六段动作完成次数据实填写。");

        foreach (var side in new[] { "left", "right" })
        {
            var name = side == "left" ? "左上" : "右上";
            Cue("car-" + side + "-knob-start", "hold", name + "旋钮保持当前起点，其他机关不动", 6);
            for (var r = 1; r <= 4; r++) Pose("car-" + side + "-knob-cw-" + r, name + "旋钮顺时针转一个约90度档位", 5, r);
            for (var r = 1; r <= 4; r++) Pose("car-" + side + "-knob-ccw-" + r, name + "旋钮逆时针转一个约90度档位", 5, r);
            Save("car-" + side + "-knob", "汽车IR机关", name + "旋钮正反转", "wheel", true, false,
                WheelSetup + "固定轮面。疑似右旋钮贴纸不准，不强行修改机构。", null,
                "一圈4步及反转回起点；判别状态/方向，不先假定已可观测。");
        }
        foreach (var side in new[] { "left", "right" })
        {
            var name = side == "left" ? "左" : "右";
            Cue("sub-" + side + "-start", "hold", "保持潜艇" + name + "转轮当前起点", 6);
            for (var r = 1; r <= 4; r++) Pose("sub-" + side + "-forward-" + r, "潜艇" + name + "转轮向前转约四分之一圈，另一轮不动", 5, r);
            for (var r = 1; r <= 4; r++) Pose("sub-" + side + "-backward-" + r, "潜艇" + name + "转轮向后转约四分之一圈，另一轮不动", 5, r);
            Save("sub-" + side + "-wheel", "潜艇", name + "转轮正反转", "aux", true, false,
                "右Joy-Con装原钥匙及潜艇原槽，固定底座；两个转轮独立无限转动，不找止点。", null,
                "IR位置/周期/方向与另一轮串扰，待分析。");
        }
        ButtonSteps("sub-button", "按潜艇按钮", 3);
        Save("sub-button", "潜艇", "潜艇IR按钮三次", "aux", true, false,
            "右Joy-Con装原钥匙及潜艇原槽。固定底座、两个转轮不动。", 3, "独立IR按下/松开，与钥匙R键分开。");
        return plans.ToArray();

        void ButtonSteps(string target, string text, int count)
        {
            Cue(target, "released", "保持该机关松开，其他部件不动", 6);
            for (var r = 1; r <= count; r++)
            {
                Pose(target, text, 5, r);
                Pose(target + "-released", "该机关完全复位或松开，其他部件不动", 5, r);
            }
        }
    }
}
