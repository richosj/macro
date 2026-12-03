using System;
using System.Collections.Generic;
using System.Globalization;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class CombatEditor : Form
{
    private readonly LdPlan plan;
    private readonly CombatOptions settings;
    private readonly Bitmap frame;
    private readonly string imageFolder;
    private readonly Func<Bitmap, string> storeImage;
    private readonly Func<CancellationToken, Task<Bitmap>> captureLd;
    private readonly Label status = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };

    public CombatEditor(LdPlan plan, Bitmap frame, string imageFolder, Func<Bitmap, string> storeImage,
        Func<CancellationToken, Task<Bitmap>> captureLd = null, bool openImages = false, string startPage = null)
    {
        this.plan = plan;
        this.frame = frame;
        this.imageFolder = imageFolder;
        this.storeImage = storeImage;
        this.captureLd = captureLd;
        plan.NormalizeRoutes();
        settings = plan.Combat;
        if (settings.Slots == null || settings.Slots.Length != 8) settings.Slots = new ScreenPoint[8];
        Text = "자동사냥 상세 설정";
        Font = new Font("Malgun Gothic", 9F);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(1000, 675);
        MinimumSize = new Size(730, 495);
        StartPosition = FormStartPosition.CenterParent;

        var body = new TableLayoutPanel { ColumnCount = 1, RowCount = 3, Dock = DockStyle.Fill, Padding = new Padding(10) };
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 31));
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 39));
        var sections = new TabControl { Dock = DockStyle.Fill };
        body.Controls.Add(sections, 0, 0);
        body.Controls.Add(status, 0, 1);
        var buttons = Row();
        var save = Button("저장", () => DialogResult = DialogResult.OK);
        var cancel = new Button { Text = "취소", DialogResult = DialogResult.Cancel, AutoSize = true };
        buttons.Controls.AddRange(new Control[] { save, cancel });
        CancelButton = cancel;
        body.Controls.Add(buttons, 0, 2);
        Controls.Add(body);

        var capture = Page(sections, "판정 이미지 등록");
        Add(capture, LabelFor("등록한 판정 이미지는 모든 LD가 공유합니다. 현재 LD는 캡처 화면만 제공해요."));
        Add(capture, LabelFor("마우스를 놓으면 그 항목에 바로 들어갑니다. 다른 화면은 LD에서 띄운 뒤 다시 캡처하고, 마지막에 ‘저장’을 누르세요."));
        ImageField(capture, "PK 감지", () => settings.PkImage, p => settings.PkImage = p);
        ImageField(capture, "마을 도착", () => settings.TownImage, p => settings.TownImage = p);
        ImageField(capture, "구매 완료", () => settings.BoughtImage, p => settings.BoughtImage = p);
        ImageField(capture, "물약 소진", () => settings.PotionImage, p => settings.PotionImage = p);
        ImageField(capture, "사망 감지", () => settings.DeathImage, p => settings.DeathImage = p);
        ImageField(capture, "부활 버튼", () => settings.ReviveButton, p => settings.ReviveButton = p);
        ImageField(capture, "사냥터 " + plan.Route + " 도착", () => settings.HuntImages[plan.Route - 1],
            p => settings.HuntImages[plan.Route - 1] = p);
        ImageField(capture, "자동사냥 시작 버튼", () => settings.StartHuntButton, p => settings.StartHuntButton = p);
        ImageField(capture, "자동사냥 진행 확인", () => settings.HuntingActiveImage, p => settings.HuntingActiveImage = p);

        var heal = Page(sections, "자동 힐·물약");
        if (!openImages) sections.SelectedIndex = 1;
        Add(heal, Toggle("자동 힐", settings.Heal, value => settings.Heal = value),
            LabelFor("스킬 퀵슬롯"), Number(settings.HealSlot, 1, 8, v => settings.HealSlot = v),
            LabelFor("발동 HP %"), Number(settings.HealHp, 1, 100, v => settings.HealHp = v));
        Add(heal, Toggle("물약 소진 시 귀환 후 구매", plan.Rules[1].Enabled, v => plan.Rules[1].Enabled = v),
            LabelFor("구매 후 대기(분)"), Number(settings.PotionMinutes, 0, 1440, v => settings.PotionMinutes = v));
        Add(heal, LabelFor("물약 소진 PNG를 지정하면 아래의 구매 절차를 사용합니다. 기존 규칙을 쓰려면 비워두세요."));
        ImageField(heal, "물약 소진", () => settings.PotionImage, p => settings.PotionImage = p);
        ImageField(heal, "상점 열기 버튼", () => settings.ShopButton, p => settings.ShopButton = p);
        ImageField(heal, "구매할 물약 항목", () => settings.PotionItem, p => settings.PotionItem = p);
        ImageField(heal, "구매 버튼", () => settings.BuyButton, p => settings.BuyButton = p);
        ImageField(heal, "추가 구매 확인 (선택)", () => settings.PurchaseConfirmButton, p => settings.PurchaseConfirmButton = p);
        ImageField(heal, "구매 완료 확인", () => settings.BoughtImage, p => settings.BoughtImage = p);

        var recording = Page(sections, "녹화로 구매·복귀");
        Add(recording, Toggle("PK·사망·물약 소진 후 녹화로 구매", settings.UsePurchaseRecording, v => settings.UsePurchaseRecording = v));
        Add(recording, LabelFor("마을 도착 확인 → 저장한 녹화 1회 재생 → 구매 완료 확인 → 선택 사냥터 복귀"));
        Add(recording, LabelFor("ScreenRule이 지정 좌표를 직접 누릅니다. 좌표 순서를 편집하거나 지원되는 LD 터치 녹화를 가져오세요."));
        Add(recording, LabelFor("상점·물약·구매 버튼 PNG는 녹화 모드에서는 필요 없습니다."));
        var recordingLabel = LabelFor(RecordingSummary());
        Add(recording, Button("물약 구매 녹화 가져오기", () => Try(() =>
        {
            string name;
            var actions = Recording.Pick(this, out name);
            if (actions == null) return;
            settings.PurchaseRecording = actions;
            settings.PurchaseRecordingName = name;
            recordingLabel.Text = RecordingSummary();
        })), Button("클릭 순서 편집", () => EditPurchaseClicks(recordingLabel)), Button("녹화 지우기", () =>
        {
            settings.PurchaseRecording = new System.Collections.Generic.List<LdAction>();
            settings.PurchaseRecordingName = null;
            recordingLabel.Text = RecordingSummary();
        }));
        Add(recording, recordingLabel);
        Add(recording, LabelFor("구매 완료 대기(초)"), Number(settings.PurchaseConfirmSeconds, 5, 180, v => settings.PurchaseConfirmSeconds = v));
        Add(recording, LabelFor("마을 도착 PNG는 ‘자동 귀환’, 구매 완료 PNG는 ‘자동 힐·물약’에서 등록하세요."));
        Add(recording, LabelFor("확인이 안 되면 재구매·사냥터 복귀 없이 해당 LD를 멈춥니다."));

        var back = Page(sections, "자동 귀환");
        var slider = new TrackBar { Minimum = 1, Maximum = 100, Value = Clamp(settings.ReturnHp, 1, 100), TickFrequency = 10, Width = 250 };
        var sliderValue = LabelFor(slider.Value + "% 이하");
        slider.ValueChanged += (s, e) => { settings.ReturnHp = slider.Value; sliderValue.Text = slider.Value + "% 이하"; };
        Add(back, Toggle("HP 자동 귀환", settings.HpReturn, v => settings.HpReturn = v), slider, sliderValue);
        var method = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 144 };
        method.Items.AddRange(new object[] { "귀환 주문서", "순간이동 주문서" });
        method.SelectedItem = settings.ReturnType;
        if (method.SelectedIndex < 0) method.SelectedIndex = 0;
        method.SelectedIndexChanged += (s, e) => settings.ReturnType = (string)method.SelectedItem;
        Add(back, LabelFor("귀환 수단"), method, LabelFor("퀵슬롯"), Number(settings.ReturnSlot, 1, 8, v => settings.ReturnSlot = v),
            LabelFor("귀환 후 대기(분)"), Number(settings.ReturnMinutes, 0, 60, v => settings.ReturnMinutes = v));
        ImageField(back, "귀환 확인 버튼 (선택)", () => settings.ReturnConfirmButton, p => settings.ReturnConfirmButton = p);
        ImageField(back, "귀환 완료 확인", () => settings.TownImage, p => settings.TownImage = p);
        Add(back, LabelFor("퀵슬롯 좌표는 ‘화면 기준·퀵슬롯’에서 지정합니다. 귀환 완료 PNG는 물약 구매에 필요합니다."));

        var danger = Page(sections, "PK·사망·스턱");
        Add(danger, Toggle("PK 감지 → 귀환", plan.Rules[0].Enabled, v => plan.Rules[0].Enabled = v),
            LabelFor("PK PNG를 비우면 저장된 기존 PK 규칙을 사용합니다."));
        ImageField(danger, "PK 감지", () => settings.PkImage, p => settings.PkImage = p);
        Add(danger, Toggle("사망 시 부활 후 사냥터 복귀", settings.Death, v => settings.Death = v));
        ImageField(danger, "사망 감지", () => settings.DeathImage, p => settings.DeathImage = p);
        ImageField(danger, "부활 버튼", () => settings.ReviveButton, p => settings.ReviveButton = p);
        ImageField(danger, "부활 완료 확인", () => settings.RevivedImage, p => settings.RevivedImage = p);
        Add(danger, Toggle("스턱 감지 → 귀환", settings.Stuck, v => settings.Stuck = v), LabelFor("변화 없는 시간(분)"),
            Number(settings.StuckMinutes, 1, 60, v => settings.StuckMinutes = v));
        AreaField(danger, "위치 표시 영역", () => settings.Location, value => settings.Location = value, new Size(4, 2));
        AreaField(danger, "경험치 표시 영역", () => settings.Experience, value => settings.Experience = value, new Size(4, 2));

        var layout = Page(sections, "화면 기준·퀵슬롯");
        Add(layout, LabelFor("이미지 일치 점수 (%)"), Number(settings.ImageThreshold, 50, 100, v => settings.ImageThreshold = v),
            Toggle("자동화 이미지 여러 배율 비교", settings.MatchMultipleScales, v => settings.MatchMultipleScales = v));
        ImageField(layout, "사냥 화면 확인", () => settings.HudImage, p => settings.HudImage = p);
        AreaField(layout, "HP 바 안쪽 전체 영역", () => settings.HpBar, value => settings.HpBar = value, new Size(12, 3));
        ColorField(layout, "HP 바 채움색", () => settings.HpFilled, value => settings.HpFilled = value);
        ColorField(layout, "HP 바 빈색", () => settings.HpEmpty, value => settings.HpEmpty = value);
        Add(layout, Button("캡처에서 HP 읽기 테스트", () =>
        {
            if (frame == null) { status.Text = "캡처 도구에서 LD 화면을 먼저 캡처하세요."; return; }
            int? result = CombatSignals.ReadHealth(frame, settings);
            status.Text = result.HasValue ? "이 캡처에서 읽은 HP: " + result + "%" : "HP를 읽지 못했습니다. 영역과 색을 다시 지정하세요.";
        }));
        for (int i = 0; i < 8; i++) SlotField(layout, i);

        var supplies = Page(sections, "소모품·슬롯");
        Add(supplies, LabelFor("슬롯 번호는 LD마다 저장합니다. 0은 위치 미지정이며 소모품을 자동으로 사용하지 않습니다."));
        Add(supplies, LabelFor("소진 확인을 켠 품목만 검사합니다. 감지하면 설정한 귀환 버튼 → 공통 구매 순서를 실행합니다."));
        Add(supplies, LabelFor("확인을 켜기 전 ‘녹화로 구매·복귀’에 해당 품목 구매 동작을 넣어두세요."));
        Add(supplies, LabelFor("귀환 주문서 실행 슬롯은 ‘자동 귀환’에서 설정합니다."));
        if (settings.TransformScroll == null) settings.TransformScroll = new SupplyCheck();
        if (settings.Arrows == null) settings.Arrows = new SupplyCheck();
        if (settings.OtherSupply == null) settings.OtherSupply = new SupplyCheck();
        foreach (var item in settings.SupplyItems()) AddSupply(supplies, item.Key, item.Value);

        var destinations = Page(sections, "사냥터 1~10");
        Add(destinations, LabelFor("사냥터 목록 화면을 캡처한 뒤 번호별 버튼 위치를 찍으세요. 좌표 간격은 자동 계산하지 않습니다."));
        Add(destinations, LabelFor("버튼이 다른 화면에 있으면 ‘규칙·사냥터 설정’의 기존 이동 순서를 사용하세요."));
        for (int i = 0; i < plan.AvailableRoutes; i++)
        {
            int route = i;
            RoutePointField(destinations, route);
            ImageField(destinations, "사냥터 " + (route + 1) + " 도착 (선택)",
                () => settings.HuntImages[route], p => settings.HuntImages[route] = p);
        }
        var flow = Page(sections, "상태 머신·복구");
        Add(flow, Toggle("사냥·구매·복귀 상태 머신 사용", settings.UseStateMachine, v => settings.UseStateMachine = v));
        Add(flow, LabelFor("선택 사냥터 도착 PNG와 아래 첫 두 PNG를 연결하면 실제 화면에 적용할 수 있습니다."));
        ImageField(flow, "자동사냥 진행 확인", () => settings.HuntingActiveImage, p => settings.HuntingActiveImage = p);
        ImageField(flow, "자동사냥 시작 버튼", () => settings.StartHuntButton, p => settings.StartHuntButton = p);
        ImageField(flow, "닫을 팝업 버튼 (선택)", () => settings.RecoveryPopup, p => settings.RecoveryPopup = p);
        ImageField(flow, "접속 끊김 화면 (선택)", () => settings.DisconnectImage, p => settings.DisconnectImage = p);
        ImageField(flow, "재접속 버튼 (선택)", () => settings.ReconnectButton, p => settings.ReconnectButton = p);
        var daily = Page(sections, "일일 작업");
        var work = settings.Daily ?? (settings.Daily = new DailyWork());
        if (work.Attendance == null) work.Attendance = new DailyTask();
        if (work.Donation == null) work.Donation = new DailyTask();
        Add(daily, LabelFor("일일 초기화 시각 (Windows 현지 시각)"), Number(work.ResetHour, 0, 23, h => work.ResetHour = h));
        Add(daily, LabelFor("상태 머신이 사냥 중일 때 실행합니다. 각 작업의 완료 표시를 기준으로 하루 한 번 처리합니다."));
        AddDailyTask(daily, "출석체크", "출석 보상 수령 버튼", work.Attendance);
        AddDailyTask(daily, "혈맹기부", "아덴 기부 버튼", work.Donation);
        Add(daily, LabelFor("예정: 일일 던전 · 일일 퀘스트 (분류만, 실행 기능 없음)"));
        var tests = Page(sections, "테스트");
        Add(tests, LabelFor("설정 점검과 모의 검증은 LD에 입력을 보내지 않습니다."));
        Add(tests, Button("설정 점검", CheckSettings), Button("흐름 미리보기", ShowFlow),
            Button("이미지 없이 모의 검증", () => { using (var simulator = new HuntSimulation()) simulator.ShowDialog(this); }));
        if (startPage != null)
        {
            var chosen = sections.TabPages.Cast<TabPage>().FirstOrDefault(tab => tab.Text == startPage);
            if (chosen != null) sections.SelectedTab = chosen;
        }
        status.Text = "선택한 항목을 설정한 뒤 ‘저장’을 누르세요.";
    }

    private void EditPurchaseClicks(Label summary)
    {
        var steps = (settings.PurchaseRecording ?? new List<LdAction>()).Select(action =>
            new LdAction { Kind = action.Kind, Value = action.Value }).ToList();
        using (var dialog = new Form { Text = "물약 구매 클릭 순서", Font = Font, ClientSize = new Size(760, 390),
            StartPosition = FormStartPosition.CenterParent, MinimizeBox = false })
        {
            var list = new ListBox { Dock = DockStyle.Fill };
            var controls = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 74, AutoScroll = true };
            var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 40 };
            var x = new NumericUpDown { Minimum = 0, Maximum = 100, DecimalPlaces = 2, Width = 64 };
            var y = new NumericUpDown { Minimum = 0, Maximum = 100, DecimalPlaces = 2, Width = 64 };
            var delay = new NumericUpDown { Minimum = 0, Maximum = 60000, Value = 700, Width = 70 };
            Action<int> refresh = index =>
            {
                list.Items.Clear();
                for (int i = 0; i < steps.Count; i++)
                {
                    var step = steps[i];
                    list.Items.Add((i + 1) + ". " + (step.Kind == "wait" ? "대기 " + step.Value + "ms" :
                        step.Kind == "tap" ? "클릭 " + step.Value + " (%)" : "길게 누르기 " + step.Value));
                }
                if (index >= 0 && index < list.Items.Count) list.SelectedIndex = index;
            };
            Action<LdAction> add = step => { if (steps.Count < 3000) { steps.Add(step); refresh(steps.Count - 1); } };
            Action<int> move = offset =>
            {
                int index = list.SelectedIndex, next = index + offset;
                if (index < 0 || next < 0 || next >= steps.Count) return;
                var step = steps[index];
                steps.RemoveAt(index);
                steps.Insert(next, step);
                refresh(next);
            };
            controls.Controls.AddRange(new Control[] { LabelFor("X %"), x, LabelFor("Y %"), y,
                Button("좌표 추가", () => add(HuntFlow.ActionOf("tap", String.Format(CultureInfo.InvariantCulture, "{0}, {1}", x.Value, y.Value)))),
                Button("캡처에서 클릭 추가", () => Pick("물약 구매 동작 위치를 클릭하세요", Size.Empty, null,
                    position => add(HuntFlow.ActionOf("tap", CapturePoint(position).Percentages)), dialog)),
                LabelFor("대기 ms"), delay, Button("대기 추가", () => add(HuntFlow.ActionOf("wait", delay.Value.ToString(CultureInfo.InvariantCulture)))),
                Button("위로", () => move(-1)), Button("아래로", () => move(1)), Button("제거", () =>
                {
                    int index = list.SelectedIndex;
                    if (index < 0) return;
                    steps.RemoveAt(index);
                    refresh(Math.Min(index, steps.Count - 1));
                }) });
            if (frame == null) controls.Controls[5].Enabled = false;
            footer.Controls.Add(Button("이 순서 사용", () => dialog.DialogResult = DialogResult.OK));
            var cancel = new Button { Text = "취소", AutoSize = true, DialogResult = DialogResult.Cancel };
            footer.Controls.Add(cancel);
            dialog.CancelButton = cancel;
            dialog.Controls.Add(list);
            dialog.Controls.Add(footer);
            dialog.Controls.Add(controls);
            refresh(-1);
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            settings.PurchaseRecording = steps;
            settings.PurchaseRecordingName = "직접 편집한 클릭 순서";
            summary.Text = RecordingSummary();
        }
    }

    private string RecordingSummary()
    {
        return settings.PurchaseRecording == null || settings.PurchaseRecording.Count == 0 ? "등록된 녹화 없음" :
            (settings.PurchaseRecordingName ?? "저장한 녹화") + " · " + settings.PurchaseRecording.Count + "개 동작";
    }

    private void ShowFlow()
    {
        var summary = new StringBuilder("실제 게임 입력을 보내지 않는 설정 미리보기입니다.\r\n\r\n");
        try
        {
            var rules = CombatRules.For(plan).Where(r => r.Enabled && r.ManagedSignal.HasValue &&
                (r.ManagedSignal.Value == HuntSignal.Pk || r.ManagedSignal.Value == HuntSignal.Potion ||
                 r.ManagedSignal.Value == HuntSignal.Dead)).ToList();
            if (rules.Count == 0) summary.AppendLine("켜진 PK·사망·물약 복귀 흐름이 없습니다.");
            foreach (var rule in rules)
            {
                summary.AppendLine(rule.Name);
                int step = 1;
                foreach (var action in rule.Actions)
                {
                    string value = action.Value;
                    if (action.Kind == "recording") value = "물약 구매 녹화 1회 · " + RecordingSummary();
                    else if (action.Kind == "purchaseDone") value = "구매 완료 이미지 · " + Path.GetFileName(value) + " · 최대 " + settings.PurchaseConfirmSeconds + "초";
                    else if (action.Kind == "waitImage") value = "이미지 확인 · " + Path.GetFileName(value);
                    else if (action.Kind == "imageTap") value = "이미지 찾아 누름 · " + Path.GetFileName(value);
                    else if (action.Kind == "tap") value = "설정한 버튼 누름 · " + value;
                    else if (action.Kind == "wait") value = "대기 · " + value + "ms";
                    else if (action.Kind == "route" && (settings.UseStateMachine || settings.RecordingRecovery ||
                        (settings.Daily != null && settings.Daily.Active))) break;
                    else value = action.Kind + " · " + value;
                    summary.AppendLine("  " + step++ + ". " + value);
                }
                if (settings.UseStateMachine || settings.RecordingRecovery || (settings.Daily != null && settings.Daily.Active))
                {
                    var point = settings.HuntTargets[plan.Route - 1];
                    var routeActions = plan.RouteActions(plan.Route);
                    summary.AppendLine("  " + step++ + ". 사냥터 " + plan.Route + " 이동 · " +
                        (point == null ? "등록한 이동 순서 " + routeActions.Count + "개" : "지정 좌표 " + point.Percentages) + " → 도착 이미지 확인");
                    summary.AppendLine("  " + step + ". 필요하면 자동사냥 시작 → 진행 이미지 확인");
                }
                summary.AppendLine();
            }
            using (var review = new Automation(plan, null, true, m => { })) { }
            summary.AppendLine("설정 점검: 통과 (실제 화면 일치 여부는 별도 확인)");
        }
        catch (Exception error) { summary.AppendLine("설정 점검: " + error.Message); }
        using (var dialog = new Form { Text = "ScreenRule 흐름 미리보기", StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(740, 495), MinimizeBox = false })
        {
            var display = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
                Text = summary.ToString(), Font = Font };
            var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44 };
            actions.Controls.Add(Button("이미지 없이 모의 검증", () =>
            {
                using (var simulation = new HuntSimulation()) simulation.ShowDialog(dialog);
            }));
            actions.Controls.Add(Button("닫기", () => dialog.Close()));
            dialog.Controls.Add(display);
            dialog.Controls.Add(actions);
            dialog.ShowDialog(this);
        }
    }

    private void AddSupply(FlowLayoutPanel page, string title, SupplyCheck item)
    {
        Add(page, LabelFor(title), LabelFor("퀵슬롯 (0~8)"), Number(item.Slot, 0, 8, v => item.Slot = v),
            Toggle("소진 확인", item.Enabled, v => item.Enabled = v));
        ImageField(page, title + " 소진", () => item.EmptyImage, p => item.EmptyImage = p);
    }

    private void AddDailyTask(FlowLayoutPanel page, string title, string actionLabel, DailyTask task)
    {
        Add(page, Toggle(title, task.Enabled, v => task.Enabled = v));
        ImageField(page, title + " 메뉴", () => task.Menu, p => task.Menu = p);
        ImageField(page, actionLabel, () => task.Action, p => task.Action = p);
        ImageField(page, "확인 버튼 (선택)", () => task.Confirm, p => task.Confirm = p);
        ImageField(page, title + " 완료 표시", () => task.Done, p => task.Done = p);
        ImageField(page, "메뉴 닫기 버튼", () => task.Close, p => task.Close = p);
    }

    private void CheckSettings()
    {
        Try(() =>
        {
            using (var review = new Automation(plan, null, true, m => { })) { }
            status.Text = "현재 켜진 옵션의 필수 항목이 준비되었습니다.";
        });
    }

    private void ImageField(FlowLayoutPanel parent, string title, Func<string> get, Action<string> set)
    {
        var picture = new PictureBox { Size = new Size(48, 28), SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.Gainsboro, AllowDrop = true };
        picture.Disposed += (s, e) => { if (picture.Image != null) picture.Image.Dispose(); };
        var value = new Label { Width = 177, Height = 28, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, AllowDrop = true };
        Action refresh = () =>
        {
            string path = CombatOptions.ImagePath(get());
            value.Text = String.IsNullOrWhiteSpace(path) ? "등록 안 됨" : Path.GetFileName(path);
            if (picture.Image != null) { picture.Image.Dispose(); picture.Image = null; }
            if (!File.Exists(path)) return;
            try { using (var original = new Bitmap(path)) picture.Image = new Bitmap(original, 96, 56); }
            catch (ArgumentException) { value.Text = "이미지를 열 수 없음"; }
        };
        Action<Bitmap> apply = bitmap =>
        {
            set(storeImage(bitmap));
            refresh();
            status.Text = title + " PNG를 등록했습니다.";
        };
        Action<string> open = file => Try(() =>
        {
            if (!String.Equals(Path.GetExtension(file), ".png", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("PNG 파일을 선택하세요.");
            using (var loaded = new Bitmap(file)) apply(loaded);
        });
        foreach (Control control in new Control[] { picture, value })
        {
            control.DragEnter += (s, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; };
            control.DragDrop += (s, e) =>
            {
                var files = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (files != null && files.Length == 1) open(files[0]);
            };
        }
        var live = new Button { Text = "LD 캡처·자르기", AutoSize = true, AccessibleName = title + " LD 캡처·자르기" };
        live.Enabled = captureLd != null;
        live.Click += async (sender, args) =>
        {
            if (captureLd == null) return;
            // A capture freezes the chosen instance only. It never sends taps or keys.
            Enabled = false;
            status.Text = title + "에 사용할 LD 화면을 캡처하고 있습니다…";
            Bitmap captured = null;
            try
            {
                using (var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(12)))
                    captured = await captureLd(cancel.Token);
                if (IsDisposed || Disposing) return;
                if (captured == null) throw new InvalidOperationException("LD 화면을 가져오지 못했습니다.");
            }
            catch (OperationCanceledException) { if (!IsDisposed) status.Text = "LD 캡처 시간이 초과됐습니다. LD 연결을 확인하고 다시 누르세요."; }
            catch (Exception error) { if (!IsDisposed) status.Text = "LD 캡처 실패: " + error.Message; }
            finally { if (!IsDisposed && !Disposing) Enabled = true; if (IsDisposed && captured != null) captured.Dispose(); }

            if (captured == null || IsDisposed || Disposing) return;
            using (captured)
                Pick(title + " 이미지 등록 · 원하는 부분을 드래그하세요", new Size(12, 12),
                    rectangle => { using (var cropped = captured.Clone(rectangle, PixelFormat.Format32bppArgb)) apply(cropped); },
                    null, this, captured);
        };
        parent.VisibleChanged += (s, e) => { if (parent.Visible && !picture.IsDisposed) refresh(); };
        Add(parent, LabelFor(title, 156), picture, value, live, Button("PNG 열기", () =>
        {
            using (var picker = new OpenFileDialog { Filter = "PNG 이미지|*.png", InitialDirectory = imageFolder })
                if (picker.ShowDialog(this) == DialogResult.OK) open(picker.FileName);
        }), Button("기존 캡처에서 자르기", () => Pick(title + " 이미지 영역을 드래그하세요", new Size(12, 12),
            rectangle => { using (var cropped = frame.Clone(rectangle, PixelFormat.Format32bppArgb)) apply(cropped); }, null)),
            Button("지우기", () => { set(null); refresh(); status.Text = title + " 연결을 지웠습니다."; }));
        refresh();
    }

    private void AreaField(FlowLayoutPanel parent, string title, Func<ScreenArea> get, Action<ScreenArea> set, Size minimum)
    {
        var value = LabelFor(get() == null ? "지정 안 됨" : "지정됨", 85);
        Add(parent, LabelFor(title, 156), value, Button("캡처에서 영역 지정", () => Pick(title + " 선택", minimum, rectangle =>
        {
            set(new ScreenArea { X = (double)rectangle.X / frame.Width, Y = (double)rectangle.Y / frame.Height,
                Width = (double)rectangle.Width / frame.Width, Height = (double)rectangle.Height / frame.Height });
            value.Text = "지정됨";
        }, null)));
    }

    private void ColorField(FlowLayoutPanel parent, string title, Func<int?> get, Action<int?> set)
    {
        var value = LabelFor("선택 안 됨", 85);
        var sample = new Panel { Width = 26, Height = 26, BorderStyle = BorderStyle.FixedSingle };
        Action refresh = () =>
        {
            if (!get().HasValue) return;
            sample.BackColor = Color.FromArgb(get().Value);
            value.Text = "#" + (get().Value & 0xffffff).ToString("X6");
        };
        Add(parent, LabelFor(title, 156), sample, value, Button("캡처에서 색 선택", () => Pick(title + " 선택", Size.Empty, null, point =>
        {
            set(frame.GetPixel(point.X, point.Y).ToArgb());
            refresh();
        })));
        refresh();
    }

    private void RoutePointField(FlowLayoutPanel parent, int index)
    {
        var label = LabelFor("", 220);
        Action refresh = () =>
        {
            var point = settings.HuntTargets[index];
            label.Text = point == null ? "기존 이동 순서 사용" : point.Percentages + " (%)";
        };
        Add(parent, LabelFor("사냥터 " + (index + 1) + " 클릭 위치", 156), label,
            Button("캡처에서 클릭", () => Pick("사냥터 " + (index + 1) + " 버튼을 클릭하세요", Size.Empty, null, position =>
            {
                settings.HuntTargets[index] = CapturePoint(position);
                refresh();
            })), Button("좌표 지우기", () => { settings.HuntTargets[index] = null; refresh(); }));
        refresh();
    }

    private ScreenPoint CapturePoint(Point position)
    {
        return new ScreenPoint { X = (double)position.X / Math.Max(1, frame.Width - 1),
            Y = (double)position.Y / Math.Max(1, frame.Height - 1) };
    }

    private void SlotField(FlowLayoutPanel parent, int index)
    {
        var value = LabelFor("", 145);
        Action refresh = () =>
        {
            var point = settings.Slots[index];
            value.Text = point == null ? "지정 안 됨" : String.Format("{0:F1}%, {1:F1}%", point.X * 100, point.Y * 100);
        };
        Add(parent, LabelFor("퀵슬롯 " + (index + 1), 156), value, Button("캡처에서 위치 클릭", () =>
            Pick("퀵슬롯 " + (index + 1) + "의 중심을 클릭하세요", Size.Empty, null, position =>
            {
                settings.Slots[index] = new ScreenPoint { X = (double)position.X / Math.Max(1, frame.Width - 1), Y = (double)position.Y / Math.Max(1, frame.Height - 1) };
                refresh();
            })));
        refresh();
    }

    private void Pick(string title, Size minimum, Action<Rectangle> area, Action<Point> point, IWin32Window owner = null, Bitmap source = null)
    {
        source = source ?? frame;
        if (source == null) { status.Text = "이 항목의 ‘LD 캡처·자르기’를 사용하거나 기존 캡처를 먼저 여세요."; return; }
        using (var dialog = new Form { Text = title, ClientSize = new Size(880, 620), StartPosition = FormStartPosition.CenterParent, KeyPreview = true })
        {
            var view = new Preview { Dock = DockStyle.Fill, PointMode = point != null, MinimumSelection = minimum };
            view.UpdateFrame(new Bitmap(source));
            view.AreaSelected += rectangle => { dialog.Close(); Try(() => area(rectangle)); };
            view.PointSelected += pixel => { dialog.Close(); Try(() => point(pixel)); };
            dialog.KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) dialog.Close(); };
            dialog.Controls.Add(view);
            dialog.ShowDialog(owner ?? this);
        }
    }

    private void Try(Action action)
    {
        try { action(); }
        catch (Exception error) { status.Text = error.Message; }
    }

    private static FlowLayoutPanel Page(TabControl tabs, string name)
    {
        var page = new TabPage(name);
        var list = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false,
            AutoScroll = true, Padding = new Padding(9) };
        page.Controls.Add(list);
        tabs.TabPages.Add(page);
        return list;
    }

    private static FlowLayoutPanel Row()
    {
        return new FlowLayoutPanel { AutoSize = true, WrapContents = false, MinimumSize = new Size(1, 32) };
    }

    private static void Add(FlowLayoutPanel parent, params Control[] controls)
    {
        var row = Row();
        row.Controls.AddRange(controls);
        parent.Controls.Add(row);
    }

    private static Label LabelFor(string text, int width = 0)
    {
        return new Label { Text = text, AutoSize = width == 0, Width = width, Height = 28,
            TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(0, 4, 0, 0) };
    }

    private static Button Button(string text, Action action)
    {
        var control = new Button { Text = text, AutoSize = true };
        control.Click += (s, e) => action();
        return control;
    }

    private static CheckBox Toggle(string text, bool state, Action<bool> changed)
    {
        var control = new CheckBox { Text = text, Checked = state, AutoSize = true, Padding = new Padding(0, 4, 0, 0) };
        control.CheckedChanged += (s, e) => changed(control.Checked);
        return control;
    }

    private static NumericUpDown Number(int value, int min, int max, Action<int> changed)
    {
        var control = new NumericUpDown { Width = 68, Minimum = min, Maximum = max, Value = Clamp(value, min, max) };
        control.ValueChanged += (s, e) => changed((int)control.Value);
        return control;
    }

    private static int Clamp(int value, int min, int max) { return Math.Max(min, Math.Min(max, value)); }
}
