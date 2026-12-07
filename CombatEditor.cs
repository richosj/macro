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
    private readonly bool focused;
    private readonly CombatOptions settings;
    private readonly Bitmap frame;
    private readonly string imageFolder;
    private readonly Func<Bitmap, string> storeImage;
    private readonly Func<CancellationToken, Task<Bitmap>> captureLd;
    private readonly Label status = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };

    public CombatEditor(LdPlan plan, Bitmap frame, string imageFolder, Func<Bitmap, string> storeImage,
        Func<CancellationToken, Task<Bitmap>> captureLd = null, bool openImages = false, string startPage = null, bool focused = false, Func<string,Task> testKey = null, bool checkWorkbench = false)
    {
        this.plan = plan;
        this.focused = focused;
        this.frame = frame;
        this.imageFolder = imageFolder;
        this.storeImage = storeImage;
        this.captureLd = captureLd;
        this.testKey = testKey;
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
        var save = Button(focused ? "저장하고 닫기" : "저장", () => DialogResult = DialogResult.OK);
        var cancel = new Button { Text = "취소", DialogResult = DialogResult.Cancel, AutoSize = true };
        buttons.Controls.AddRange(new Control[] { save, cancel });
        CancelButton = cancel;
        body.Controls.Add(buttons, 0, 2);
        Controls.Add(body);
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        BackColor = Color.FromArgb(244,248,252);
        save.FlatStyle = FlatStyle.Flat;
        save.FlatAppearance.BorderSize = 0;
        save.BackColor = Color.FromArgb(24,90,154);
        save.ForeColor = Color.White;
        save.Padding = new Padding(8,0,8,0);
        status.Padding = new Padding(8,0,0,0);
        if (focused && startPage == "이미지·동작 키 설정")
        {
            Text = startPage;
            ClientSize = new Size(1110,700);
            MinimumSize = new Size(930,560);
            workPreview = new Preview();
            var content = BuildSignalPage(sections);
            content.Parent.Controls.Remove(content);
            body.Controls.Remove(sections);
            sections.Dispose();
            content.BackColor = Color.White;
            body.Controls.Add(BuildWorkbench(content),0,0);
            if (checkWorkbench) Shown += (s,e) => CheckWorkbench();
            status.Text = "캡처한 이미지와 지정한 키는 저장 후 적용됩니다.";
            return;
        }

        var capture = Page(sections, "판정 이미지 등록");
        Add(capture, LabelFor("등록한 판정 이미지는 모든 LD가 공유합니다. 현재 LD는 캡처 화면만 제공해요."));
        Add(capture, LabelFor("LD에서 화면 띄우기 → 항목 옆 캡처·자르기 → 이미지 부분 드래그 → 저장"));

        ImageField(capture, "마을 도착", () => settings.TownImage, p => settings.TownImage = p);
        ImageField(capture, "PK 감지", () => settings.PkImage, p => settings.PkImage = p);
        ImageField(capture, "복귀 중 피격", () => settings.ReturnHitImage, p => settings.ReturnHitImage = p);
        if (!focused) ImageField(capture, "구매 완료", () => settings.BoughtImage, p => settings.BoughtImage = p);
        ImageField(capture, "물약 소진", () => settings.PotionImage, p => settings.PotionImage = p);
        ImageField(capture, "사망 감지", () => settings.DeathImage, p => settings.DeathImage = p);
        ImageField(capture, "부활 버튼", () => settings.ReviveButton, p => settings.ReviveButton = p);
        if (!focused) ImageField(capture, "사냥터 " + plan.Route + " 도착", () => settings.HuntImages[plan.Route - 1],
            p => settings.HuntImages[plan.Route - 1] = p);
        if (!focused) ImageField(capture, "자동사냥 시작 버튼", () => settings.StartHuntButton, p => settings.StartHuntButton = p);
        if (!focused) ImageField(capture, "자동사냥 진행 확인", () => settings.HuntingActiveImage, p => settings.HuntingActiveImage = p);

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
        if (focused) ImageField(recording, "구매 완료 표시", () => settings.BoughtImage, p => settings.BoughtImage = p);
        else Add(recording, LabelFor("마을 도착 PNG는 ‘자동 귀환’, 구매 완료 PNG는 ‘자동 힐·물약’에서 등록하세요."));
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

        var protect = Page(sections, "복귀 보호");
        Add(protect, LabelFor("사냥 중 사망 판정을 못 잡아도 마을 도착이 연속 확인되면 복귀합니다."));
        Add(protect, Toggle("마을 도착만으로 복구", settings.WatchUnexpectedTown, v => settings.WatchUnexpectedTown = v),
            LabelFor("마을 확인 최대 대기(분)"), Number(settings.UnexpectedTownMinutes, 1, 15, v => settings.UnexpectedTownMinutes = v));
        ImageField(protect, "마을 도착", () => settings.TownImage, p => settings.TownImage = p);
        Add(protect, Toggle("사냥터 복귀 중 피격되면 귀환", settings.GuardReturn, v => settings.GuardReturn = v),
            LabelFor("마을 대기(초)"), Number(settings.ReturnGuardSeconds, 60, 120, v => settings.ReturnGuardSeconds = v));
        Add(protect, LabelFor("남은 이동을 중단하고 설정된 귀환 슬롯을 누릅니다. 마을 확인 뒤 같은 사냥터 이동을 처음부터 재시도합니다."));
        ImageField(protect, "복귀 중 피격", () => settings.ReturnHitImage, p => settings.ReturnHitImage = p);
        ImageField(protect, "귀환 확인 버튼 (선택)", () => settings.ReturnConfirmButton, p => settings.ReturnConfirmButton = p);

        if (focused && startPage == "귀환 기준")
        {
            var basic = Page(sections, "귀환 기준");
            Add(basic, LabelFor("이 LD에서 쓸 감지만 켜세요. 감지 이미지는 1단계에서 등록합니다."));
            Add(basic, Toggle("PK 감지 시 귀환", plan.Rules[0].Enabled, v => plan.Rules[0].Enabled = v));
            Add(basic, Toggle("사망 시 부활 후 사냥터 복귀", settings.Death, v => settings.Death = v));
            ImageField(basic, "부활 완료 확인", () => settings.RevivedImage, p => settings.RevivedImage = p);
            var transport = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 144 };
            transport.Items.AddRange(new object[] { "귀환 주문서", "순간이동 주문서" });
            transport.SelectedIndex = settings.ReturnType == "순간이동 주문서" ? 1 : 0;
            transport.SelectedIndexChanged += (s, e) => settings.ReturnType = (string)transport.SelectedItem;
            var selectedSlot = Number(settings.ReturnSlot, 1, 8, v => settings.ReturnSlot = v);
            var slotSummary = LabelFor("", 115);
            Action refreshSlot = () => slotSummary.Text = settings.Slots[settings.ReturnSlot - 1] == null ? "미지정" : "지정됨";
            selectedSlot.ValueChanged += (s, e) => refreshSlot();
            refreshSlot();
            var setSlot = new Button { Text = "LD 화면에서 위치 찍기", AutoSize = true, Enabled = captureLd != null || frame != null };
            setSlot.Click += async (s, e) =>
            {
                using (var shot = await FreshScreenshot("귀환 주문서 위치"))
                {
                    if (shot == null) return;
                    int slot = settings.ReturnSlot - 1;
                    Pick("귀환 주문서 퀵슬롯을 한 번 누르세요", Size.Empty, null, point =>
                    {
                        settings.Slots[slot] = new ScreenPoint { X = (double)point.X / Math.Max(1, shot.Width - 1), Y = (double)point.Y / Math.Max(1, shot.Height - 1) };
                        refreshSlot();
                    }, this, shot);
                }
            };
            Add(basic, LabelFor("귀환 수단"), transport, LabelFor("퀵슬롯"), selectedSlot, setSlot, slotSummary);
            ImageField(basic, "귀환 확인 버튼 (선택)", () => settings.ReturnConfirmButton, p => settings.ReturnConfirmButton = p);
        }
        if (focused && startPage == "자동사냥")
        {
            var minimal = Page(sections, "자동사냥");
            Add(minimal, Toggle("사냥터 도착 후 자동사냥 시작·확인", settings.UseStateMachine, v => settings.UseStateMachine = v));
            Add(minimal, LabelFor("자동사냥을 켜는 버튼과, 이미 사냥 중임을 구분할 표시를 각각 등록하세요."));
            ImageField(minimal, "자동사냥 시작 버튼", () => settings.StartHuntButton, p => settings.StartHuntButton = p);
            ImageField(minimal, "자동사냥 진행 표시", () => settings.HuntingActiveImage, p => settings.HuntingActiveImage = p);
        }
        var destinations = Page(sections, "사냥터 1~10");
        var random = Toggle("이 LD에서 목록 이미지로 사냥터 랜덤 순환", settings.RotateHuntList, v => settings.RotateHuntList = v);
        Add(destinations, random);
        Add(destinations, LabelFor("이 LD 범위 안에서 이름표와 도착 PNG가 등록된 사냥터를 사용합니다. 직접 클릭 좌표는 필요 없습니다."));
        ImageField(destinations, "목록 여는 버튼 (선택)", () => settings.HuntListOpenImage, p => settings.HuntListOpenImage = p);
        ImageField(destinations, "사냥터 목록 표시", () => settings.HuntListVisibleImage, p => settings.HuntListVisibleImage = p);
        var listArea = LabelFor(settings.HuntListArea == null ? "목록 영역 미지정" : "목록 영역 지정됨");
        var pickList = new Button { Text = "LD 캡처로 목록 영역 지정", AutoSize = true, Enabled = captureLd != null };
        pickList.Click += async (s, e) =>
        {
            using (var shot = await FreshScreenshot("사냥터 목록 영역"))
            {
                if (shot == null) return;
                Pick("사냥터 이름이 뜨는 목록만 드래그하세요", new Size(24,24), area =>
                {
                    settings.HuntListArea = new ScreenArea { X = (double)area.X / shot.Width, Y = (double)area.Y / shot.Height,
                        Width = (double)area.Width / shot.Width, Height = (double)area.Height / shot.Height };
                    listArea.Text = "목록 영역 지정됨";
                }, null, this, shot);
            }
        };
        Add(destinations, pickList, listArea, Button("영역 지우기", () => { settings.HuntListArea = null; listArea.Text = "목록 영역 미지정"; }));
        Add(destinations, LabelFor("아래로 스크롤 횟수 (0이면 안 함)"), Number(settings.HuntListScrolls, 0, 8, v => settings.HuntListScrolls = v));
        var randomRows = destinations.Controls.Cast<Control>().Skip(1).ToList();
        Add(destinations, LabelFor("고정 복귀는 사냥터 버튼의 위치를 찍거나, 기존 이동 순서를 사용하세요."));
        var fixedRows = new List<Control> { destinations.Controls[destinations.Controls.Count - 1] };
        for (int i = 0; i < plan.AvailableRoutes; i++)
        {
            int route = i;
            RoutePointField(destinations, route);
            fixedRows.Add(destinations.Controls[destinations.Controls.Count - 1]);
            ImageField(destinations, "사냥터 " + (route + 1) + " 목록 이름표", () => settings.HuntListNames[route],
                p => settings.HuntListNames[route] = p, () => settings.HuntListArea);
            randomRows.Add(destinations.Controls[destinations.Controls.Count - 1]);
            ImageField(destinations, "사냥터 " + (route + 1) + " 도착 표시",
                () => settings.HuntImages[route], p => settings.HuntImages[route] = p);
            if (focused && route != plan.Route - 1)
                randomRows.Add(destinations.Controls[destinations.Controls.Count - 1]);
        }
        if (focused)
        {
            Action update = () =>
            {
                foreach (var row in randomRows) row.Visible = random.Checked;
                for (int i = 0; i < fixedRows.Count; i++)
                    fixedRows[i].Visible = !random.Checked && (i == 0 || i == plan.Route);
            };
            random.CheckedChanged += (s, e) => update();
            update();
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
            if (chosen != null)
            {
                sections.SelectedTab = chosen;
                if (focused)
                {
                    Text = startPage;
                    var content = chosen.Controls[0];
                    chosen.Controls.Remove(content);
                    body.Controls.Remove(sections);
                    body.Controls.Add(content, 0, 0);
                    sections.Dispose();
                    chosen.Dispose();
                }
            }
        }
        status.Text = "선택한 항목을 설정한 뒤 ‘저장’을 누르세요.";
    }

    private Preview workPreview;
    private Label workHeading, workResult;
    private Action<Rectangle> applyCrop;
    private Control selectedImageRow;
    private Func<string> selectedReference;
    private string selectedImageTitle;
    private readonly Dictionary<string,Control> workFields = new Dictionary<string,Control>();
    private readonly Func<string,Task> testKey;

    private Control BuildWorkbench(FlowLayoutPanel list)
    {
        var workbench = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Padding = new Padding(2) };
        workbench.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,445));
        workbench.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        list.BackColor = Color.White;
        workbench.Controls.Add(list,0,0);
        var right = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(8), BackColor = Color.White };
        right.RowStyles.Add(new RowStyle(SizeType.Absolute,36));
        right.RowStyles.Add(new RowStyle(SizeType.Absolute,40));
        right.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        right.RowStyles.Add(new RowStyle(SizeType.Absolute,35));
        workHeading = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Text = "오른쪽 화면에서 바로 자르기",
            ForeColor = Color.FromArgb(26,64,91), Font = new Font(Font.FontFamily,12F,FontStyle.Bold) };
        workResult = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, Text = "왼쪽에서 등록할 항목을 고르세요." };
        var tools = Row();
        var recapture = Button("새로 캡처", () => { });
        recapture.Name = "WorkbenchCapture";
        recapture.Click += async (s,e) => await CaptureWorkbench();
        var check = Button("현재 화면에서 찾아보기", () => { });
        check.Name = "WorkbenchFind";
        check.Click += async (s,e) => await FindWorkbenchImage();
        tools.Controls.AddRange(new Control[] { recapture,check });
        right.Controls.Add(workHeading,0,0);
        tools.Controls.Add(Button("빠진 설정 확인",CheckWorkbench));
        right.Controls.Add(tools,0,1);
        workPreview.Dock = DockStyle.Fill;
        workPreview.Name = "WorkbenchPreview";
        workPreview.EmptyMessage = "왼쪽에서 이미지 항목을 고르거나 새로 캡처하세요.";
        workPreview.SelectionAllowed = false;
        workPreview.AreaSelected += rect =>
        {
            if (applyCrop == null) return;
            Try(() => applyCrop(rect));
        };
        right.Controls.Add(workPreview,0,2);
        right.Controls.Add(workResult,0,3);
        workbench.Controls.Add(right,1,0);
        return workbench;
    }

    private async Task<bool> CaptureWorkbench()
    {
        if (workPreview == null) return false;
        var shot = await FreshScreenshot("LD 화면");
        if (shot == null) { if (!IsDisposed) workResult.Text = status.Text; return false; }
        if (IsDisposed || Disposing) { shot.Dispose(); return false; }
        workPreview.HitBounds = Rectangle.Empty;
        workPreview.Detected = false;
        workPreview.UpdateFrame(shot);
        workPreview.SelectionAllowed = applyCrop != null;
        workResult.Text = applyCrop == null ? "왼쪽에서 등록할 항목을 고르세요." : "필요한 부분을 드래그하세요. 같은 화면에서 다른 항목도 자를 수 있어요.";
        return true;
    }

    private async Task SelectWorkbenchImage(string title, Control row, Func<string> get, Action<Bitmap> apply)
    {
        if (selectedImageRow != null) selectedImageRow.BackColor = Color.FromArgb(244,248,252);
        selectedImageRow = row;
        row.BackColor = Color.FromArgb(223,243,249);
        selectedImageTitle = title;
        selectedReference = get;
        workHeading.Text = title + " · 화면에서 드래그";
        workPreview.HitBounds = Rectangle.Empty;
        workPreview.Detected = false;
        applyCrop = rect =>
        {
            using (var cropped = workPreview.Frame.Clone(rect,PixelFormat.Format32bppArgb)) apply(cropped);
            workPreview.HitBounds = Rectangle.Empty;
            workPreview.Invalidate();
            workResult.Text = title + " 이미지 연결됨 · 찾아보기로 감지를 확인하거나 저장하세요.";
        };
        if (workPreview.Frame == null) await CaptureWorkbench();
        else
        {
            workPreview.SelectionAllowed = true;
            workPreview.Invalidate();
            workResult.Text = "이 캡처에서 자르세요. 다른 장면이면 ‘새로 캡처’를 누르세요.";
        }
    }

    private async Task FindWorkbenchImage()
    {
        if (selectedReference == null) { workResult.Text = "먼저 왼쪽에서 판정 항목을 고르세요."; return; }
        string path = CombatOptions.ImagePath(selectedReference());
        if (!File.Exists(path)) { workResult.Text = selectedImageTitle + " 이미지를 먼저 등록하세요."; return; }
        if (!await CaptureWorkbench()) return;
        Enabled = false;
        try
        {
            using (var shot = new Bitmap(workPreview.Frame))
            using (var image = new Bitmap(path))
            using (var matcher = new TemplateMatcher(image,settings.MatchMultipleScales))
            {
                var area = new Rectangle(Point.Empty,shot.Size);
                var hit = await Task.Run(() => matcher.Find(shot,area,() => false));
                if (IsDisposed || Disposing) return;
                workPreview.HitBounds = hit.Bounds;
                workPreview.Detected = hit.Score >= settings.ImageThreshold;
                workPreview.Invalidate();
                workResult.Text = String.Format("{0}: {1} · {2:F1}% / 기준 {3}%", selectedImageTitle,
                    workPreview.Detected ? "찾았어요" : "못 찾았어요",hit.Score,settings.ImageThreshold);
            }
        }
        catch (Exception error) { if (!IsDisposed) workResult.Text = error.Message; }
        finally { if (!IsDisposed && !Disposing) Enabled = true; }
    }

    private void CheckWorkbench()
    {
        try
        {
            using (var watcher = new LdSignalWatcher(plan)) { }
            status.Text = "필수 설정이 등록됐어요. 실제 감지는 ‘현재 화면에서 찾아보기’로 확인하세요.";
        }
        catch (Exception error)
        {
            status.Text = error.Message;
            var field = workFields.OrderByDescending(item => item.Key.Length)
                .FirstOrDefault(item => error.Message.StartsWith(item.Key,StringComparison.Ordinal) && item.Value.Visible).Value;
            if (field != null) { field.Focus(); }
        }
    }

    private FlowLayoutPanel BuildSignalPage(TabControl sections)
    {
        var native = Page(sections, "이미지·동작 키 설정");
        var keys = plan.SignalKeys;
        if (settings.TransformScroll == null) settings.TransformScroll = new SupplyCheck(); if (settings.Arrows == null) settings.Arrows = new SupplyCheck(); if (settings.OtherSupply == null) settings.OtherSupply = new SupplyCheck();
        Add(native, LabelFor("항목 선택 → 오른쪽에서 드래그 → 저장"));
        Add(native, LabelFor("이미지는 공통 · 키는 현재 LD만"));
        Add(native, LabelFor("시작하면 마을로 귀환", 156), SignalKey("귀환 키", keys.Return, v => keys.Return = v));
        ImageField(native, "마을 도착", () => settings.TownImage, p => settings.TownImage = p, after:
            new Control[] { SignalKey("구매 재생 키", keys.Purchase, v => keys.Purchase = v) });
        Add(native, LabelFor("새 구매 완료 및 감시 중인 소모품 상태를 확인한 뒤 이동합니다."));
        ImageField(native, "물약 구매 완료", () => settings.BoughtImage, p => settings.BoughtImage = p);
        ImageField(native, "자동사냥 진행 확인", () => settings.HuntingActiveImage, p => settings.HuntingActiveImage = p);
        Add(native, LabelFor("이동 녹화에 자동사냥 시작을 포함하세요. 도착과 진행 확인은 각각 다른 PNG를 씁니다."));
        var signalRandom = Toggle("등록한 사냥터 랜덤 순환", keys.Random, v => keys.Random = v);
        Add(native, signalRandom, LabelFor("고정 선택: 사냥터 " + plan.Route + "번"));
        for (int i = 0; i < plan.AvailableRoutes; i++)
        {
            int n = i;
            ImageField(native, "사냥터 " + (n+1) + " 도착", () => settings.HuntImages[n], p => settings.HuntImages[n] = p,
                after: new Control[] { SignalKey("이동 재생 키", keys.Routes[n], v => keys.Routes[n] = v) });
            var row = native.Controls[native.Controls.Count - 1];
            if (n + 1 != plan.Route)
            {
                row.Visible = signalRandom.Checked;
                signalRandom.CheckedChanged += (s,e) => row.Visible = signalRandom.Checked;
            }
        }
        var watchPk = Toggle("사냥 중 PK면 귀환", keys.WatchPk, v => keys.WatchPk = v);
        Add(native, watchPk);
        var guard = Toggle("이동 중 PK면 녹화 중지 후 귀환", keys.Guard, v => keys.Guard = v);
        Add(native,guard);
        Add(native, SignalKey("녹화 중지 키", keys.Stop, v => keys.Stop = v));
        ImageField(native, "PK 판정", () => settings.PkImage, p => settings.PkImage = p);
        var pkRow = native.Controls[native.Controls.Count - 1];
        Action updatePk = () => pkRow.Visible = watchPk.Checked || guard.Checked; watchPk.CheckedChanged += (s,e) => updatePk(); guard.CheckedChanged += (s,e) => updatePk(); updatePk();
        Add(native, LabelFor("PK 귀환 후 이동 재시도"),
            LabelFor("대기(초)"), Number(keys.RetrySeconds, 60, 120, v => keys.RetrySeconds = v));
        var watchPotion = Toggle("물약 소진 감시 → 귀환", keys.WatchPotion, v => keys.WatchPotion = v);
        Add(native,watchPotion);
        ImageField(native, "물약 소진", () => settings.PotionImage, p => settings.PotionImage = p);
        var potionRow = native.Controls[native.Controls.Count - 1];
        watchPotion.CheckedChanged += (s,e) => potionRow.Visible = watchPotion.Checked; potionRow.Visible = watchPotion.Checked;

        foreach (var item in settings.SupplyItems())
        {
            var option = item.Value;
            var watch = Toggle(item.Key + " 소진 감시 → 귀환",option.Enabled,v => option.Enabled = v);
            Add(native,watch);
            ImageField(native,item.Key + " 소진",() => option.EmptyImage,p => option.EmptyImage = p);
            var row = native.Controls[native.Controls.Count - 1];
            watch.CheckedChanged += (s,e) => row.Visible = watch.Checked; row.Visible = watch.Checked;

        }
        return native;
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
                    else if (action.Kind == "route" && (settings.UseStateMachine || settings.RecordingRecovery || settings.AdvancedRecovery ||
                        (settings.Daily != null && settings.Daily.Active))) break;
                    else value = action.Kind + " · " + value;
                    summary.AppendLine("  " + step++ + ". " + value);
                }
                if (settings.UseStateMachine || settings.RecordingRecovery || settings.AdvancedRecovery || (settings.Daily != null && settings.Daily.Active))
                {
                    var point = settings.HuntTargets[plan.Route - 1];
                    if (settings.RotateHuntList)
                        summary.AppendLine("  " + step++ + ". 등록한 사냥터 이름표를 섞어서 목록에서 찾아 클릭 → 해당 도착 이미지 확인");
                    else
                        summary.AppendLine("  " + step++ + ". 사냥터 " + plan.Route + " 이동 · " +
                            (point == null ? "등록한 이동 순서 " + plan.RouteActions(plan.Route).Count + "개" : "지정 좌표 " + point.Percentages) + " → 도착 이미지 확인");
                    summary.AppendLine("  " + step + ". 필요하면 자동사냥 시작 → 진행 이미지 확인");
                }
                summary.AppendLine();
            }
            if (settings.WatchUnexpectedTown) summary.AppendLine("비상: 사망 판정 없이도 마을 도착 확인 → 보급/사냥터 복귀");
            if (settings.GuardReturn) summary.AppendLine("비상: 이동 중 피격 → 귀환 → 마을 확인 → " + settings.ReturnGuardSeconds + "초 대기 → 이동 처음부터");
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

    private static string SignalKeyName(Keys key)
    {
        if (key >= Keys.D0 && key <= Keys.D9) return ((int)key - (int)Keys.D0).ToString();
        if (key >= Keys.F1 && key <= Keys.F24 || key >= Keys.A && key <= Keys.Z) return key.ToString();
        return null;
    }

    private Control SignalKey(string title, string current, Action<string> save)
    {
        var box = new TextBox { Name = title, AccessibleName = title, ReadOnly = true, Width = 70,
            Text = current ?? "미지정", TextAlign = HorizontalAlignment.Center };
        box.PreviewKeyDown += (s,e) => { if (SignalKeyName(e.KeyCode) != null || e.KeyCode == Keys.Delete || e.KeyCode == Keys.Back) e.IsInputKey = true; };
        box.KeyDown += (s,e) =>
        {
            string name = e.Modifiers == Keys.None ? SignalKeyName(e.KeyCode) : null;
            if (name != null || e.KeyCode == Keys.Delete || e.KeyCode == Keys.Back)
            {
                box.Text = name ?? "미지정";
                save(name);
                status.Text = name == null ? title + "을 지웠어요." : title + ": " + name + " · 저장 후 적용됩니다.";
            }
            else if (e.KeyCode != Keys.Tab && e.KeyCode != Keys.Escape)
                status.Text = "F1~F24, 윗줄 숫자 0~9 또는 영문 한 글자를 누르세요. Delete로 지울 수 있어요.";
            if (e.KeyCode != Keys.Tab && e.KeyCode != Keys.Escape) e.SuppressKeyPress = true;
        };
        var group = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(5,0,0,0) };
        group.Controls.Add(LabelFor(title));
        group.Controls.Add(box);
        if (testKey != null && workPreview != null)
        {
            var send = Button("한 번 시험", () => { });
            send.AccessibleName = title + " 한 번 시험";
            send.Click += async (s,e) =>
            {
                if (!LdHostKey.Supported(box.Text)) { status.Text = title + "를 먼저 지정하세요."; box.Focus(); return; }
                var key = box.Text;
                Enabled = false;
                try { await testKey(key); if (!IsDisposed) status.Text = key + " 신호를 한 번 보냈어요. LD 동작을 확인하세요."; }
                catch (Exception error) { if (!IsDisposed) status.Text = error.Message; }
                finally { if (!IsDisposed && !Disposing) Enabled = true; }
            };
            group.Controls.Add(send);
        }
        workFields[title.Replace(" 키","")] = box; if (title == "구매 재생 키") workFields["물약 구매 재생"] = box;
        return group;
    }

    private void ImageField(FlowLayoutPanel parent, string title, Func<string> get, Action<string> set, Func<ScreenArea> area = null, Control[] after = null)
    {
        var picture = new PictureBox { Size = new Size(48, 28), SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.Gainsboro, AllowDrop = true };
        picture.Disposed += (s, e) => { if (picture.Image != null) picture.Image.Dispose(); };
        var value = new Label { Width = focused ? 104 : 177, Height = 28, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, AllowDrop = true };
        Action refresh = () =>
        {
            string path = CombatOptions.ImagePath(get());
            value.Text = String.IsNullOrWhiteSpace(path) ? "미등록" : File.Exists(path) ? "등록됨" : "파일 없음";
            if (picture.Image != null) { picture.Image.Dispose(); picture.Image = null; }
            value.ForeColor = File.Exists(path) ? Color.FromArgb(20,107,87) : Color.FromArgb(87,105,124);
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
        if (workPreview != null)
        {
            var select = new Button { Text = title, Name = title, Width = 138, Height = 29, TextAlign = ContentAlignment.MiddleLeft };
            var compact = new FlowLayoutPanel { Width = 404, AutoSize = true, FlowDirection = FlowDirection.TopDown,
                WrapContents = false, BackColor = Color.FromArgb(244,248,252), Padding = new Padding(5,1,5,1) };
            value.Width = 78;
            Add(compact, select,picture,value,Button("지우기",() => { set(null); refresh(); status.Text = title + " 연결을 지웠어요."; }));
            if (after != null && after.Length > 0) Add(compact,after);
            parent.Controls.Add(compact);
            workFields[title] = select; if (title == "물약 구매 완료") workFields["구매 완료"] = select;
            select.Click += async (s,e) =>
            {
                try { await SelectWorkbenchImage(title,compact,get,apply); }
                catch (Exception error) { if (!IsDisposed) status.Text = error.Message; }
            };
            refresh();
            return;
        }
        var live = new Button { Text = focused ? "캡처·자르기" : "LD 캡처·자르기", AutoSize = true, AccessibleName = title + " LD 캡처·자르기" };
        live.Enabled = captureLd != null;
        if (focused) { live.FlatStyle = FlatStyle.Flat; live.FlatAppearance.BorderColor = Color.FromArgb(173,208,223); live.BackColor = Color.FromArgb(239,250,252); }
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
        var test = new Button { Text = "현재 화면 확인", AutoSize = true, AccessibleName = title + " 현재 화면 확인" };
        test.Click += async (s, e) => await CompareImageNow(title, get(), area == null ? null : area());
        parent.VisibleChanged += (s, e) => { if (parent.Visible && !picture.IsDisposed) refresh(); };
        Add(parent, LabelFor(title, 156), picture, value, live, test, Button("PNG 열기", () =>
        {
            using (var picker = new OpenFileDialog { Filter = "PNG 이미지|*.png", InitialDirectory = imageFolder })
                if (picker.ShowDialog(this) == DialogResult.OK) open(picker.FileName);
        }), KeepAdvanced(Button("기존 캡처에서 자르기", () => Pick(title + " 이미지 영역을 드래그하세요", new Size(12, 12),
            rectangle => { using (var cropped = frame.Clone(rectangle, PixelFormat.Format32bppArgb)) apply(cropped); }, null))),
            Button("지우기", () => { set(null); refresh(); status.Text = title + " 연결을 지웠습니다."; }));
        var lastRow = parent.Controls[parent.Controls.Count - 1];
        if (focused) { lastRow.BackColor = Color.FromArgb(244,248,252); lastRow.Padding = new Padding(6,2,5,2); lastRow.Margin = new Padding(3,3,3,4); }
        if (after != null) lastRow.Controls.AddRange(after);
        refresh();
    }

    private Button KeepAdvanced(Button button) { button.Visible = !focused; return button; }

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
        var pick = new Button { Text = "화면에서 위치 찍기", AutoSize = true, Enabled = frame != null || captureLd != null };
        pick.Click += async (s, e) =>
        {
            using (var shot = await FreshScreenshot("사냥터 " + (index + 1) + " 클릭 위치"))
            {
                if (shot == null) return;
                Pick("사냥터 " + (index + 1) + " 버튼 위치를 누르세요", Size.Empty, null, position =>
                {
                    settings.HuntTargets[index] = new ScreenPoint {
                        X = (double)position.X / Math.Max(1, shot.Width - 1),
                        Y = (double)position.Y / Math.Max(1, shot.Height - 1) };
                    refresh();
                }, this, shot);
            }
        };
        Add(parent, LabelFor("사냥터 " + (index + 1) + " 클릭 위치", 156), label, pick,
            Button("좌표 지우기", () => { settings.HuntTargets[index] = null; refresh(); }));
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

    private async Task<Bitmap> FreshScreenshot(string title)
    {
        if (captureLd == null)
        {
            if (frame != null) return new Bitmap(frame);
            status.Text = "사용할 LD 화면이 없습니다.";
            return null;
        }
        Enabled = false;
        status.Text = title + " · LD 화면 캡처 중";
        try
        {
            using (var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(12)))
            {
                var result = await captureLd(cancel.Token);
                if (IsDisposed || Disposing) { if (result != null) result.Dispose(); return null; }
                return result;
            }
        }
        catch (Exception error) { if (!IsDisposed) status.Text = "LD 캡처 실패: " + error.Message; return null; }
        finally { if (!IsDisposed && !Disposing) Enabled = true; }
    }

    private async Task CompareImageNow(string title, string reference, ScreenArea region)
    {
        if (String.IsNullOrWhiteSpace(reference)) { status.Text = title + " 이미지를 먼저 등록하세요."; return; }
        using (var shot = await FreshScreenshot(title))
        {
            if (shot == null) return;
            Enabled = false;
            MatchResult result;
            int threshold = settings.ImageThreshold;
            try
            {
                using (var original = new Bitmap(CombatOptions.ImagePath(reference)))
                using (var matcher = new TemplateMatcher(original, settings.MatchMultipleScales))
                {
                    var area = region != null && region.Valid ? region.Pixels(shot.Size) : new Rectangle(Point.Empty,shot.Size);
                    result = await Task.Run(() => matcher.Find(shot,area,() => false));
                }
            }
            catch (Exception error) { if (!IsDisposed) status.Text = error.Message; return; }
            finally { if (!IsDisposed && !Disposing) Enabled = true; }
            if (IsDisposed || Disposing) return;
            bool matched = result.Score >= threshold;
            string detail = result.Score < 0 ? "비교할 수 있는 영역이 없습니다." :
                String.Format("{0} · 일치 {1:F1}% / 기준 {2}%",matched ? "감지됨" : "미감지",result.Score,threshold);
            if (matched) detail += String.Format(" · 위치 X {0}, Y {1}",result.Bounds.X,result.Bounds.Y);
            status.Text = title + " · " + detail;
            using (var dialog = new Form { Text = title + " · 현재 화면 확인", StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(880,600), MinimizeBox = false })
            {
                var view = new Preview { Dock = DockStyle.Fill, SelectionAllowed = false, Detected = matched, HitBounds = result.Bounds };
                view.UpdateFrame(new Bitmap(shot));
                var label = new Label { Dock = DockStyle.Top, Height = 32, Text = detail, TextAlign = ContentAlignment.MiddleLeft };
                dialog.Controls.Add(view);
                dialog.Controls.Add(label);
                dialog.ShowDialog(this);
            }
        }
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
