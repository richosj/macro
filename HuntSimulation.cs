using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class HuntSimulation : Form
{
    private sealed class Frame : IHuntFrame
    {
        internal readonly HashSet<HuntSignal> Flags = new HashSet<HuntSignal>();
        internal readonly HashSet<string> Images = new HashSet<string>();
        internal readonly List<string> Inputs = new List<string>();
        internal Action<string> Report;
        public Task<bool> Signal(HuntSignal signal) { return Task.FromResult(Flags.Contains(signal)); }
        public Task<bool> Image(string reference) { return Task.FromResult(Images.Contains(reference)); }
        public Task Input(LdAction action)
        {
            string line = action.Kind + ":" + action.Value;
            Inputs.Add(line);
            if (Report != null) Report("[모의 입력] " + line);
            return Task.FromResult(0);
        }
    }

    private sealed class Scenario
    {
        internal readonly Frame Frame = new Frame();
        internal readonly HuntFlow Flow;
        internal TimeSpan Now;
        internal Scenario(Action<string> log, HuntFlow.Settings settings = null)
        {
            Flow = new HuntFlow(settings ?? Config(), log);
            Frame.Report = log;
        }
        internal async Task Tick(int seconds = 1)
        {
            Now = Now.Add(TimeSpan.FromSeconds(seconds));
            await Flow.Tick(Frame, Now, CancellationToken.None);
        }
        internal async Task Start()
        {
            Frame.Images.Add("사냥 중");
            await Tick();
            await Tick();
        }
    }

    private static HuntFlow.Settings Config()
    {
        var config = new HuntFlow.Settings {
            Hunting = "사냥 중", Arrival = "사냥터 도착", ResumeButton = "자동사냥 시작 버튼",
            Popup = "복구 팝업", Disconnect = "접속 끊김 화면", Reconnect = "재접속 버튼",
            Route = List("tap", "사냥터 이동")
        };
        config.Actions[HuntSignal.Dead] = List("imageTap", "부활 버튼", "waitImage", "부활 완료");
        config.Actions[HuntSignal.Pk] = List("tap", "귀환", "waitImage", "귀환 완료", "wait", "4000");
        config.Actions[HuntSignal.LowHp] = List("tap", "저HP 귀환", "waitImage", "귀환 완료");
        config.Actions[HuntSignal.Potion] = List("tap", "귀환", "waitImage", "귀환 완료", "imageTap", "상점 버튼",
            "imageTap", "물약 항목", "imageTap", "구매 버튼", "waitImage", "구매 완료", "wait", "3000");
        config.Actions[HuntSignal.Stuck] = List("tap", "스턱 귀환", "waitImage", "귀환 완료");
        config.Actions[HuntSignal.Heal] = List("tap", "힐");
        return config;
    }

    private static List<LdAction> List(params string[] pairs)
    {
        var list = new List<LdAction>();
        for (int i = 0; i < pairs.Length; i += 2) list.Add(HuntFlow.ActionOf(pairs[i], pairs[i + 1]));
        return list;
    }

    private Scenario current;
    private readonly TextBox log = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical };
    private readonly Label state = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
    private readonly CheckedListBox signals = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true };
    private readonly CheckedListBox images = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true };
    private readonly NumericUpDown seconds = new NumericUpDown { Minimum = 1, Maximum = 3600, Value = 1, Width = 65 };
    private readonly CheckBox transport = new CheckBox { Text = "ADB 연결 끊김", AutoSize = true };

    internal HuntSimulation()
    {
        Text = "ScreenRule — 이미지 없이 로직 테스트";
        ClientSize = new Size(875, 625); MinimumSize = new Size(690, 520);
        StartPosition = FormStartPosition.CenterParent;
        Font = new Font("Malgun Gothic", 9F);
        signals.Items.AddRange(new object[] { "사망", "PK", "저HP", "물약 소진", "스턱", "힐 조건" });
        images.Items.AddRange(new object[] { "사냥 중", "사냥터 도착", "자동사냥 시작 버튼", "복구 팝업", "접속 끊김 화면",
            "재접속 버튼", "부활 버튼", "부활 완료", "귀환 완료", "상점 버튼", "물약 항목", "구매 버튼", "구매 완료" });
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 4, Padding = new Padding(10) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 170));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var tools = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
        var tick = new Button { Text = "프레임 진행", AutoSize = true };
        var verify = new Button { Text = "전체 시나리오 검증", AutoSize = true };
        var reset = new Button { Text = "초기화", AutoSize = true };
        tools.Controls.AddRange(new Control[] { tick, seconds, new Label { Text = "초 경과", AutoSize = true }, transport, verify, reset });
        tick.Click += async (s, e) =>
        {
            tools.Enabled = false;
            try
            {
                current.Frame.Flags.Clear(); current.Frame.Images.Clear();
                foreach (int index in signals.CheckedIndices) current.Frame.Flags.Add((HuntSignal)index);
                foreach (string image in images.CheckedItems) current.Frame.Images.Add(image);
                if (transport.Checked) { current.Now = current.Now.Add(TimeSpan.FromSeconds((int)seconds.Value)); current.Flow.TransportLost(current.Now); }
                else await current.Tick((int)seconds.Value);
                ShowState();
            }
            catch (Exception error) { Write(error.Message); }
            finally { tools.Enabled = true; }
        };
        verify.Click += async (s, e) =>
        {
            tools.Enabled = false;
            try { await Verify(Write); }
            catch (Exception error) { Write(error.Message); }
            finally { tools.Enabled = true; }
        };
        reset.Click += (s, e) => Reset();
        layout.Controls.Add(tools, 0, 0); layout.SetColumnSpan(tools, 2);
        layout.Controls.Add(signals, 0, 1); layout.Controls.Add(images, 1, 1);
        layout.Controls.Add(state, 0, 2); layout.SetColumnSpan(state, 2);
        layout.Controls.Add(log, 0, 3); layout.SetColumnSpan(log, 2);
        Controls.Add(layout);
        Reset();
    }

    private void Reset()
    {
        current = new Scenario(Write);
        for (int i = 0; i < signals.Items.Count; i++) signals.SetItemChecked(i, false);
        for (int i = 0; i < images.Items.Count; i++) images.SetItemChecked(i, false);
        transport.Checked = false; log.Clear();
        Write("체크하면 true, 비워 두면 false입니다. 수동 프레임 또는 전체 시나리오를 실행하세요.");
        ShowState();
    }

    private void ShowState()
    {
        state.Text = String.Format("상태 {0}  |  시뮬레이션 {1:F0}초  |  완료 {2}회  |  현재 확인 {3}",
            current.Flow.State, current.Now.TotalSeconds, current.Flow.Completed, current.Flow.Expected ?? "없음");
    }

    private void Write(string text) { log.AppendText(text + Environment.NewLine); }

    internal static async Task Verify(Action<string> output)
    {
        Action<string> quiet = line => { };
        var purchase = new Scenario(quiet);
        await purchase.Start();
        purchase.Frame.Flags.Add(HuntSignal.Potion);
        await purchase.Tick();
        Require(purchase.Frame.Inputs.Count == 0, "한 프레임만 참이면 귀환하지 않음");
        await purchase.Tick();
        for (int i = 0; i < 3; i++) await purchase.Tick();
        Require(purchase.Frame.Inputs.SequenceEqual(new[] { "tap:귀환" }), "귀환 완료가 거짓이면 상점을 누르지 않음");
        purchase.Frame.Images.Remove("사냥 중");
        purchase.Frame.Images.UnionWith(new[] { "귀환 완료", "상점 버튼", "물약 항목", "구매 버튼", "구매 완료", "사냥터 도착", "자동사냥 시작 버튼" });
        for (int i = 0; i < 13; i++) await purchase.Tick();
        Require(purchase.Flow.Completed == 0 && purchase.Flow.State == HuntState.Resuming, "사냥 중 확인 전 완료 금지");
        purchase.Frame.Images.Add("사냥 중");
        await purchase.Tick(); await purchase.Tick();
        Require(purchase.Flow.Completed == 1 && purchase.Flow.State == HuntState.Hunting &&
            purchase.Frame.Inputs.SequenceEqual(new[] { "tap:귀환", "imageTap:상점 버튼", "imageTap:물약 항목", "imageTap:구매 버튼",
                "tap:사냥터 이동", "imageTap:자동사냥 시작 버튼" }), "구매·복귀·사냥 재개 완료");
        output("통과 · 물약 소진 → 귀환 → 구매 → 대기 → 이동 → 자동사냥 확인");

        foreach (var signal in new[] { HuntSignal.Pk, HuntSignal.LowHp, HuntSignal.Stuck, HuntSignal.Dead, HuntSignal.Heal })
        {
            var test = new Scenario(quiet);
            await test.Start();
            test.Frame.Flags.Add(signal);
            await test.Tick(); await test.Tick();
            if (signal == HuntSignal.Heal)
            {
                test.Frame.Flags.Clear();
                await test.Tick(4);
                Require(test.Frame.Inputs.SequenceEqual(new[] { "tap:힐" }) && test.Flow.State == HuntState.Hunting, "힐 후 사냥 유지");
                output("통과 · Heal");
                continue;
            }
            test.Frame.Images.Remove("사냥 중");
            test.Frame.Images.UnionWith(new[] { "귀환 완료", "부활 버튼", "부활 완료", "사냥터 도착", "자동사냥 시작 버튼" });
            for (int i = 0; i < 10; i++) await test.Tick();
            test.Frame.Images.Add("사냥 중");
            await test.Tick(); await test.Tick();
            Require(test.Flow.Completed == 1, signal + " 복귀");
            output("통과 · " + signal);
        }

        var interrupt = new Scenario(quiet);
        await interrupt.Start();
        interrupt.Frame.Flags.Add(HuntSignal.Potion);
        await interrupt.Tick(); await interrupt.Tick();
        interrupt.Frame.Flags.Add(HuntSignal.Dead);
        interrupt.Frame.Images.Add("부활 버튼");
        await interrupt.Tick(); await interrupt.Tick();
        Require(interrupt.Flow.State == HuntState.Dead && interrupt.Frame.Inputs.Last() == "imageTap:부활 버튼", "귀환 대기 중 사망 우선");
        interrupt.Flow.TransportLost(interrupt.Now);
        Require(interrupt.Flow.State == HuntState.Disconnected, "전송 단절");
        interrupt.Frame.Flags.Clear();
        await interrupt.Tick(); await interrupt.Tick();
        Require(interrupt.Flow.State == HuntState.Hunting, "연결 복구 후 표시 재확인");
        output("통과 · 대기 중 사망 인터럽트와 ADB 복구");

        var failure = new Scenario(quiet);
        await failure.Start();
        failure.Frame.Flags.Add(HuntSignal.Potion);
        await failure.Tick(); await failure.Tick();
        failure.Frame.Images.Remove("사냥 중");
        await failure.Tick();
        await failure.Tick(13);
        Require(failure.Flow.State == HuntState.Unknown, "귀환 완료 확인 실패");
        await failure.Tick(12); await failure.Tick(5); await failure.Tick(5);
        Require(failure.Flow.State == HuntState.Paused && failure.Flow.Completed == 0 &&
            failure.Frame.Inputs.All(s => !s.Contains("구매")), "화면 복구 실패 시 일시정지");
        output("통과 · 확인값 false 지속 → 복구 한도 → 정지 · 구매 입력 없음");

        var network = new Scenario(quiet);
        await network.Start();
        network.Frame.Images.Remove("사냥 중");
        network.Frame.Images.UnionWith(new[] { "접속 끊김 화면", "재접속 버튼" });
        await network.Tick(); await network.Tick();
        Require(network.Flow.State == HuntState.Disconnected && network.Frame.Inputs.Count == 1, "재접속 버튼 입력");
        network.Frame.Images.Remove("접속 끊김 화면");
        network.Frame.Images.Add("사냥 중");
        await network.Tick(); await network.Tick();
        Require(network.Flow.State == HuntState.Hunting, "게임 재접속 확인");
        output("통과 · 게임 연결 끊김 → 재접속 → 사냥 상태 재확인");
        VerifyRoutes(output);
        await VerifyRecording(output, quiet);
        await VerifyDaily(output, quiet);
    }

    private static void VerifyRoutes(Action<string> output)
    {
        var old = new LdPlan();
        old.Routes.RemoveRange(5, 5);
        old.Routes[4] = List("tap", "1, 1");
        old.Combat.HuntImages = new string[5];
        old.Combat.HuntImages[4] = "기존 5번 PNG";
        var codec = LdPlan.Codec();
        var updated = codec.Deserialize<LdPlan>(codec.Serialize(old));
        updated.NormalizeRoutes();
        Require(updated.Routes.Count == 10 && updated.Combat.HuntImages[4] == "기존 5번 PNG" &&
            updated.RouteActions(5).Single().Value == "1, 1", "기존 1~5번을 유지하고 6~10번 추가");
        updated.Combat.HuntTargets[4] = new ScreenPoint { X = 0.72, Y = 0.37 };
        updated.Combat.HuntTargets[9] = new ScreenPoint { X = 0.45, Y = 0.83 };
        Require(updated.RouteActions(5).Single().Value == "72.0000, 37.0000" &&
            updated.RouteActions(10).Single().Value == "45.0000, 83.0000" && updated.RouteActions(6).Count == 0,
            "사냥터 번호별 X/Y 독립 저장, 미등록 번호는 좌표 추정 금지");
        updated.Combat.HuntTargets[4] = null;
        Require(updated.RouteActions(5).Single().Value == "1, 1", "좌표 제거 시 기존 이동 순서 복원");
        output("통과 · 기존 1~5번 유지, 1~10번 각각의 좌표 선택");
    }

    private static async Task VerifyRecording(Action<string> output, Action<string> quiet)
    {
        var plan = new LdPlan();
        var options = plan.Combat;
        plan.Rules[0].Enabled = plan.Rules[1].Enabled = true;
        options.UsePurchaseRecording = options.Death = true;
        options.PkImage = "PK";
        options.PotionImage = "물약 소진";
        options.DeathImage = "사망";
        options.TownImage = "귀환 완료";
        options.BoughtImage = "구매 완료";
        options.ReviveButton = "부활 버튼";
        options.Slots[0] = new ScreenPoint { X = 0.2, Y = 0.4 };
        options.PurchaseConfirmSeconds = 5;
        options.PurchaseRecording = List("tap", "20, 30");
        var config = Config();
        config.PurchaseConfirmSeconds = options.PurchaseConfirmSeconds;
        foreach (var rule in CombatRules.For(plan).Where(r => r.Enabled && r.ManagedSignal.HasValue))
            config.Actions[rule.ManagedSignal.Value] = rule.Actions;
        foreach (var signal in new[] { HuntSignal.Pk, HuntSignal.Potion, HuntSignal.Dead })
        {
            var trial = new Scenario(quiet, config);
            await trial.Start();
            trial.Frame.Images.Remove("사냥 중");
            trial.Frame.Images.Add("부활 버튼");
            trial.Frame.Flags.Add(signal);
            await trial.Tick(); await trial.Tick(); await trial.Tick();
            bool hasReturn = signal == HuntSignal.Dead ? trial.Frame.Inputs.SequenceEqual(new[] { "imageTap:부활 버튼" }) :
                trial.Frame.Inputs.SequenceEqual(new[] { "tap:20.0000, 40.0000" });
            Require(hasReturn, signal + " · 마을 확인 전에는 귀환/부활만 실행");
            trial.Frame.Images.Add("귀환 완료");
            await trial.Tick(); await trial.Tick(); await trial.Tick();
            Require(trial.Frame.Inputs.Count == 2 && trial.Frame.Inputs.Last() == "recording:구매 완료",
                signal + " · 녹화는 마을 확인 뒤 한 번만 실행");
            trial.Frame.Images.UnionWith(new[] { "구매 완료", "사냥터 도착", "자동사냥 시작 버튼" });
            for (int i = 0; i < 5; i++) await trial.Tick();
            Require(trial.Flow.Completed == 0 && trial.Frame.Inputs.Contains("tap:사냥터 이동"),
                signal + " · 구매 확인 뒤 이동, 사냥 확인 전 미완료");
            trial.Frame.Images.Add("사냥 중");
            await trial.Tick(); await trial.Tick();
            Require(trial.Flow.Completed == 1 && trial.Frame.Inputs.Count(x => x.StartsWith("recording:")) == 1,
                signal + " · 자동사냥 확인 뒤 완료");
            output("통과 · " + signal + " 녹화 1회 → 구매 확인 → 사냥터 복귀");
        }

        foreach (int failure in new[] { 0, 1, 2, 3 })
        {
            var trial = new Scenario(quiet, config);
            await trial.Start();
            trial.Frame.Images.Remove("사냥 중");
            trial.Frame.Flags.Add(HuntSignal.Pk);
            await trial.Tick(); await trial.Tick(); await trial.Tick();
            if (failure != 3) trial.Frame.Images.Add("귀환 완료");
            if (failure == 1) trial.Frame.Images.Add("구매 완료");
            await trial.Tick(); await trial.Tick();
            if (failure == 2) trial.Flow.TransportLost(trial.Now);
            await trial.Tick(20); await trial.Tick(20);
            Require(trial.Flow.State == HuntState.Paused && trial.Flow.Completed == 0 &&
                !trial.Frame.Inputs.Contains("tap:사냥터 이동") &&
                trial.Frame.Inputs.Count(x => x.StartsWith("recording:")) == (failure == 0 || failure == 2 ? 1 : 0),
                "구매 미확인·기존 완료 이미지·연결 끊김·마을 미확인에서 재실행/복귀 금지");
        }
        output("통과 · 마을 미확인 / 구매 미확인 / 기존 완료 이미지 / 연결 끊김 시 정지");
    }

    private static async Task VerifyDaily(Action<string> output, Action<string> quiet)
    {
        var config = Config();
        config.Daily = new DailyWork {
            ResetHour = 5,
            Attendance = new DailyTask { Enabled = true, Menu = "출석 메뉴", Action = "보상", Done = "출석 완료", Close = "출석 닫기" },
            Donation = new DailyTask { Enabled = true, Menu = "혈맹 메뉴", Action = "아덴", Confirm = "기부 확인", Done = "기부 완료", Close = "혈맹 닫기" }
        };
        string saved = null;
        var local = new DateTime(2026, 12, 3, 4, 59, 0);
        config.LocalTime = () => local;
        config.Ledger = new DailyLedger(null, serialized => saved = serialized);
        var daily = new Scenario(quiet, config);
        daily.Frame.Images.UnionWith(new[] { "출석 메뉴", "보상", "출석 닫기", "혈맹 메뉴", "아덴", "기부 확인", "혈맹 닫기" });
        await daily.Start();
        await daily.Tick();
        await daily.Tick();
        Require(daily.Frame.Inputs.Contains("imageTap:보상"), "출석 보상 입력");
        Require(new DailyLedger(saved).Recorded("출석체크", "2026-12-02"), "완료 전 재시작도 출석 중복 방지");
        await daily.Tick();
        Require(!daily.Frame.Inputs.Contains("imageTap:출석 닫기"), "출석 완료 확인 전 닫지 않음");
        daily.Frame.Images.Add("출석 완료");
        for (int i = 0; i < 8; i++) await daily.Tick();
        Require(daily.Frame.Inputs.Contains("imageTap:아덴") && daily.Frame.Inputs.Contains("imageTap:기부 확인"), "혈맹 기부 및 확인");
        daily.Frame.Images.Add("기부 완료");
        for (int i = 0; i < 9; i++) await daily.Tick();
        Require(daily.Flow.State == HuntState.Hunting && daily.Frame.Inputs.Count(x => x == "imageTap:보상") == 1 &&
            daily.Frame.Inputs.Count(x => x == "imageTap:아덴") == 1, "일일 작업 정리 후 같은 날 반복하지 않음");
        config.Ledger = new DailyLedger(saved);
        var restart = new Scenario(quiet, config);
        await restart.Start();
        for (int i = 0; i < 4; i++) await restart.Tick();
        Require(restart.Frame.Inputs.Count == 0, "재시작 시 완료 기록 적용");
        local = local.AddMinutes(1);
        restart.Frame.Images.Add("출석 메뉴");
        restart.Frame.Images.Add("출석 완료");
        await restart.Tick(); await restart.Tick(); await restart.Tick();
        Require(restart.Frame.Inputs.SequenceEqual(new[] { "imageTap:출석 메뉴" }) &&
            config.Ledger.Recorded("출석체크", "2026-12-03"), "초기화 시간 이후 이미 완료된 화면에서는 수령 생략");
        output("통과 · 출석·아덴 기부 · 완료 확인 · 초기화 시각 · 재실행 중복 방지");
    }

    private static void Require(bool pass, string label)
    {
        if (!pass) throw new InvalidOperationException("실패 · " + label);
    }
}
