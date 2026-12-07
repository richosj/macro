using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new LdManager());
    }
}

public sealed class Profile
{
    public int Version = 1;
    public string Template;
    public string ImageFile;
    public double[] Region;
    public int Threshold = 92;
    public int Interval = 750;
    public bool Multiscale = true;
}

internal sealed class MainWindow : Form
{
    private readonly ComboBox windows = new ComboBox();
    private readonly Preview preview = new Preview();
    private readonly Label status = new Label();
    private readonly Label templateLabel = new Label();
    private readonly PictureBox thumbnail = new PictureBox();
    private readonly NumericUpDown threshold = new NumericUpDown { Minimum = 50, Maximum = 100, Value = 92, Width = 57 };
    private readonly NumericUpDown interval = new NumericUpDown { Minimum = 250, Maximum = 5000, Increment = 250, Value = 750, Width = 66 };
    private readonly CheckBox multiscale = new CheckBox { Text = "여러 배율 비교", AutoSize = true, Checked = true, Padding = new Padding(0, 5, 0, 0) };
    private readonly CheckBox regionMode = new CheckBox { Text = "감시 영역 지정", AutoSize = true, Padding = new Padding(0, 5, 0, 0) };
    private readonly TextBox log = new TextBox();
    private readonly Button stop = new Button { Text = "중지 (F8)", AutoSize = true, Enabled = false };
    private readonly List<Control> editors = new List<Control>();
    private readonly System.Windows.Forms.Timer stopTimer = new System.Windows.Forms.Timer { Interval = 40 };
    private Bitmap template;
    private string templatePath;
    private RectangleF region;
    private CancellationTokenSource work;
    private bool? lastDetected;
    private string lastIssue;
    private bool closing;
    private LdPlan plan = new LdPlan();
    private readonly CheckBox pk = new CheckBox { Text = "PK 시 자동복귀", AutoSize = true, Padding = new Padding(0, 5, 0, 0) };
    private readonly CheckBox potion = new CheckBox { Text = "물약 소진 시 귀환", AutoSize = true, Padding = new Padding(0, 5, 0, 0) };
    private readonly CheckBox actual = new CheckBox { Text = "실제 입력 사용", AutoSize = true, Padding = new Padding(0, 5, 0, 0) };
    private readonly ComboBox huntingArea = new ComboBox { Width = 87, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly NumericUpDown routeLimit = new NumericUpDown { Minimum = 1, Maximum = LdPlan.RouteCount, Value = LdPlan.RouteCount, Width = 48 };
    private bool syncingPlan;

    public AdbDevice Device { get; private set; }
    public event Action<bool> ActivityChanged;

    public MainWindow(AdbDevice device = null)
    {
        Device = device;
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        Text = Device == null ? "ScreenRule — PC 창 테스트" : "ScreenRule — " + Device.Caption;
        WindowState = FormWindowState.Normal;
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(960, 645);
        ClientSize = new Size(1190, 765);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Malgun Gothic", 9F);
        BackColor = Color.FromArgb(245, 247, 250);

        var captureRow = Bar();
        windows.DropDownStyle = ComboBoxStyle.DropDownList;
        windows.Width = 390;
        windows.AccessibleName = "대상 창";
        if (Device == null)
            captureRow.Controls.AddRange(new Control[] { Caption("대상 창"), windows,
                ActionButton("새로 고침", RefreshWindows) });
        captureRow.Controls.AddRange(new Control[] { ActionButton(Device == null ? "화면 캡처" : "LD 화면 캡처", async () => await Run(false)),
            ActionButton("이미지 테스트", async () => await TestFrame()) });
        editors.Add(windows);
        stop.Click += (sender, args) => StopWork();
        windows.SelectedIndexChanged += (sender, args) => { preview.UpdateFrame(null); ClearHit(); };

        var imageInputs = Bar();
        imageInputs.Controls.AddRange(new Control[] { ActionButton("기준 PNG 열기", LoadTemplate),
            ActionButton("테스트 화면 열기", LoadFrame), regionMode,
            ActionButton("전체 영역", () => { region = RectangleF.Empty; UpdateOverlay(); ClearHit(); }) });
        var detectionSettings = Bar();
        detectionSettings.Controls.AddRange(new Control[] { Caption("간격 (ms)"), interval,
            Caption("이미지 테스트 최소 점수 (%)"), threshold, multiscale,
            ActionButton("프로필 저장", SaveProfile), ActionButton("프로필 열기", OpenProfile) });
        editors.AddRange(new Control[] { regionMode, threshold, multiscale, interval });
        regionMode.CheckedChanged += (sender, args) => { preview.RegionMode = regionMode.Checked; SetHelp(); };
        threshold.ValueChanged += (sender, args) => ClearHit();
        multiscale.CheckedChanged += (sender, args) => ClearHit();
        preview.AreaSelected += SelectArea;
        preview.Dock = DockStyle.Fill;
        if (Device != null) preview.EmptyMessage = "‘화면 캡처’를 누른 뒤 필요한 이미지를 드래그하세요.";
        preview.AllowDrop = true;
        preview.DragEnter += (sender, args) => { if (work == null && args.Data.GetDataPresent(DataFormats.FileDrop)) args.Effect = DragDropEffects.Copy; };
        preview.DragDrop += (sender, args) => {
            if (work != null) return;
            var paths = (string[])args.Data.GetData(DataFormats.FileDrop);
            if (paths != null && paths.Length == 1) Try(() => LoadNamedTemplate(paths[0]));
        };
        var imageRow = Bar();
        imageRow.Controls.AddRange(new Control[] { ActionButton("전체 화면 PNG 저장", SaveFrame),
            ActionButton("기준 이미지 PNG 저장 / 교체", SaveTemplateFile),
            ActionButton("기준 PNG 다시 읽기", ReloadTemplate),
            ActionButton("이미지 폴더", () => Process.Start(DataFolder("images"))) });

        if (Device != null)
        {
            for (int i = 1; i <= LdPlan.RouteCount; i++) huntingArea.Items.Add("사냥터 " + i);
            editors.AddRange(new Control[] { pk, potion, routeLimit, huntingArea, actual });
            routeLimit.ValueChanged += (s, e) => { if (!syncingPlan) { plan.AvailableRoutes = (int)routeLimit.Value;
                plan.Route = Math.Min(plan.Route, plan.AvailableRoutes); SyncQuickSettings(); Try(SavePlan); } };
            pk.CheckedChanged += (s, e) => UpdateQuickSettings();
            potion.CheckedChanged += (s, e) => UpdateQuickSettings();
            huntingArea.SelectedIndexChanged += (s, e) => UpdateQuickSettings();
        }
        var templateRow = Bar();
        thumbnail.Size = new Size(49, 28);
        thumbnail.SizeMode = PictureBoxSizeMode.Zoom;
        templateLabel.AutoSize = true;
        templateLabel.Padding = new Padding(0, 5, 0, 0);
        templateRow.Controls.AddRange(new Control[] { thumbnail, templateLabel });
        status.Dock = DockStyle.Fill;
        status.TextAlign = ContentAlignment.MiddleLeft;
        log.Dock = DockStyle.Fill;
        log.Multiline = true;
        log.ReadOnly = true;
        log.ScrollBars = ScrollBars.Vertical;
        log.BackColor = Color.White;
        var runRow = Bar();
        var start = ActionButton(Device == null ? "감시 시작" : "자동화 시작", async () => await Run(true));
        if (Device != null)
        {
            start.FlatStyle = FlatStyle.Flat;
            start.FlatAppearance.BorderSize = 0;
            start.BackColor = Color.FromArgb(37, 84, 177);
            start.ForeColor = Color.White;
        }
        runRow.Controls.AddRange(new Control[] { start, stop });
        if (Device != null) runRow.Controls.Add(actual);

        var captureLayout = Rows(39, 39, 39, -1, 34);
        captureLayout.Controls.Add(captureRow, 0, 0);
        captureLayout.Controls.Add(imageInputs, 0, 1);
        captureLayout.Controls.Add(imageRow, 0, 2);
        captureLayout.Controls.Add(preview, 0, 3);
        captureLayout.Controls.Add(templateRow, 0, 4);

        if (Device == null)
        {
            var layout = Rows(39, 39, -1, 30, 90);
            layout.Padding = new Padding(12);
            layout.Controls.Add(runRow, 0, 0);
            layout.Controls.Add(detectionSettings, 0, 1);
            layout.Controls.Add(captureLayout, 0, 2);
            layout.Controls.Add(status, 0, 3);
            layout.Controls.Add(log, 0, 4);
            Controls.Add(layout);
            stopTimer.Tick += (sender, args) => { if (work != null && Desktop.StopPressed) StopWork(); };
            stopTimer.Start();
            RefreshWindows();
        }
        else
        {
            var panel = Rows(87,48,59,56,47,35,-1,35);
            panel.Padding = new Padding(18);
            var header = Rows(-1,31);
            header.BackColor = Color.FromArgb(17,32,54);
            header.Padding = new Padding(18,5,10,6);
            header.Controls.Add(new Label { Text = "ScreenRule / " + Device.Caption, Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft, Font = new Font(Font.FontFamily,19F,FontStyle.Bold), ForeColor = Color.White },0,0);
            header.Controls.Add(new Label { Text = "LD 녹화 재생     ·     화면을 감지하고 등록한 키만 전송합니다.", Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft, ForeColor = Color.FromArgb(151,232,222) },0,1);
            panel.Controls.Add(header,0,0);
            panel.Controls.Add(GuideText("귀환   →   마을 확인   →   물약 구매   →   구매 확인   →   사냥터 복귀   →   감시"),0,1);
            panel.Controls.Add(DashboardRow("01   설정", Primary("이미지·동작 키 설정", () => EditCombat("이미지·동작 키 설정",true)),
                ActionButton("대상 LD 창 선택", SelectLdHost), ActionButton("빠진 설정 확인", () => EditCombat("이미지·동작 키 설정",true,true))),0,2);
            panel.Controls.Add(DashboardRow("02   사냥터", Caption("사용 개수"),routeLimit,Caption("고정 사냥터"),huntingArea),0,3);
            var runActions = runRow.Controls.Cast<Control>().ToArray();
            panel.Controls.Add(DashboardRow("03   실행",runActions),0,4);
            panel.Controls.Add(GuideText("실행 기록"),0,5);
            log.BorderStyle = BorderStyle.FixedSingle;
            log.BackColor = Color.FromArgb(252,253,255);
            panel.Controls.Add(log,0,6);
            status.Padding = new Padding(9,0,0,0);
            status.BackColor = Color.FromArgb(232,241,250);
            panel.Controls.Add(status,0,7);
            Controls.Add(panel);
        }
        SetHelp();
        SetStatus(Device == null ? "대상 창을 선택하세요." : "이 LD의 설정을 1단계부터 확인하세요. 설정한 항목은 그대로 남습니다.");
        if (Device != null)
        {
            Try(() => { LoadPlan(); LoadSharedImages(plan, true); });
            SyncQuickSettings();
        }
    }

    private string PlanPath()
    {
        return Path.Combine(DataFolder("rules"), FilePrefix + "-" + Device.Serial.Replace(':', '-') + ".json");
    }

    private void LoadPlan()
    {
        string path = PlanPath();
        if (!File.Exists(path)) return;
        if (new FileInfo(path).Length > 4 * 1024 * 1024) throw new InvalidDataException("규칙 설정이 너무 큽니다.");
        var loaded = LdPlan.Codec().Deserialize<LdPlan>(File.ReadAllText(path));
        if (loaded != null) loaded.NormalizeRoutes();
        if (loaded == null || loaded.Rules == null || loaded.Rules.Count < 2 || loaded.Routes == null ||
            loaded.Routes.Count != LdPlan.RouteCount || loaded.Route < 1 || loaded.Route > LdPlan.RouteCount)
            throw new InvalidDataException("LD 규칙 설정을 읽을 수 없습니다.");
        plan = loaded;
    }

    private string SharedImagePath() { return Path.Combine(DataFolder("rules"), "공통-판정-이미지.json"); }

    private void LoadSharedImages(LdPlan target, bool warn)
    {
        var common = SharedJudgmentImages.Load(SharedImagePath());
        common.Apply(target);
        if (warn && common.Conflicts.Count > 0)
            SetStatus("이전 LD별 이미지 중 서로 다른 항목 " + common.Conflicts.Count + "개가 있습니다. 해당 공통 이미지를 한 번 선택하세요.", true);
    }

    private void SaveSharedEdits(Dictionary<string,string> before, LdPlan target)
    {
        string path = SharedImagePath();
        var common = SharedJudgmentImages.Load(path);
        if (common.MergeChanges(before,target))
            WriteAtomically(path, file => File.WriteAllText(file,LdPlan.Codec().Serialize(common)));
    }

    private void SavePlan()
    {
        string sharedPath = SharedImagePath();
        if (!File.Exists(sharedPath))
        {
            var initial=SharedJudgmentImages.Load(sharedPath);
            WriteAtomically(sharedPath,file => File.WriteAllText(file,LdPlan.Codec().Serialize(initial)));
        }
        var serializer = LdPlan.Codec();
        var options = serializer.Deserialize<LdPlan>(serializer.Serialize(plan));
        new SharedJudgmentImages().Apply(options);
        WriteAtomically(PlanPath(), file => File.WriteAllText(file, serializer.Serialize(options)));
    }

    private DailyLedger LoadDailyLedger()
    {
        if (!actual.Checked || plan.Combat == null || plan.Combat.Daily == null || !plan.Combat.Daily.Active) return null;
        string path = Path.ChangeExtension(PlanPath(), ".daily.json");
        FileStream lease;
        try { lease = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException error) { throw new InvalidOperationException("이 LD의 일일 작업 기록을 열 수 없습니다. 다른 감시가 실행 중인지 확인하세요.", error); }
        try
        {
            return new DailyLedger(File.Exists(path) ? File.ReadAllText(path) : null,
                content => WriteAtomically(path, file => File.WriteAllText(file, content)), lease);
        }
        catch { lease.Dispose(); throw; }
    }

    private void SyncQuickSettings()
    {
        syncingPlan = true;
        pk.Checked = plan.Rules[0].Enabled;
        potion.Checked = plan.Rules[1].Enabled;
        routeLimit.Value = plan.AvailableRoutes;
        huntingArea.Items.Clear();
        for (int i = 1; i <= plan.AvailableRoutes; i++) huntingArea.Items.Add("사냥터 " + i);
        huntingArea.SelectedIndex = Math.Max(0, Math.Min(plan.Route, plan.AvailableRoutes) - 1);
        syncingPlan = false;
    }

    private void UpdateQuickSettings()
    {
        if (syncingPlan) return;
        plan.Rules[0].Enabled = pk.Checked;
        plan.Rules[1].Enabled = potion.Checked;
        plan.Route = Math.Max(1, huntingArea.SelectedIndex + 1);
        Try(SavePlan);
    }

    private void EditRules()
    {
        var codec = LdPlan.Codec();
        var editing = codec.Deserialize<LdPlan>(codec.Serialize(plan));
        LoadSharedImages(editing, true);
        var before = SharedJudgmentImages.Snapshot(editing);
        using (var dialog = new RuleEditor(editing, preview.Frame, DataFolder("images"), templatePath))
        {
            if (dialog.ShowDialog(TopLevelControl) != DialogResult.OK) return;
            SaveSharedEdits(before,editing);
            plan = editing;
            SavePlan();
            SyncQuickSettings();
            SetStatus("공통 감지 이미지와 이 LD의 규칙·사냥터를 저장했습니다.", true);
        }
    }

    private void EditCombat() { EditCombat("자동 귀환"); }

    private void EditCombat(string startPage, bool focused = false, bool checkWorkbench = false)
    {
        var codec = LdPlan.Codec();
        var editing = codec.Deserialize<LdPlan>(codec.Serialize(plan));
        LoadSharedImages(editing, true);
        var before = SharedJudgmentImages.Snapshot(editing);
        using (var dialog = new CombatEditor(editing, preview.Frame, DataFolder("images"), bitmap =>
        {
            using (var validation = new TemplateMatcher(bitmap, false)) { }
            string path = Path.Combine(DataFolder("images"), "공통-" + Guid.NewGuid().ToString("N") + ".png");
            WritePng(bitmap, path);
            return Path.Combine("images", Path.GetFileName(path));
        }, Device == null ? null : new Func<CancellationToken, Task<Bitmap>>(Device.Capture), startPage == "판정 이미지 등록", startPage, focused, Device == null ? null : new Func<string,Task>(TestOneLdKey), checkWorkbench))
        {
            if (dialog.ShowDialog(TopLevelControl) != DialogResult.OK) return;
            SaveSharedEdits(before,editing);
            plan = editing;
            SavePlan();
            SyncQuickSettings();
            SetStatus("공통 판정 이미지와 이 LD의 옵션을 저장했습니다.", true);
        }
    }

    private static string ImageState(string reference)
    {
        return !String.IsNullOrWhiteSpace(reference) && File.Exists(CombatOptions.ImagePath(reference)) ? "등록됨" : "미등록";
    }

    private static Label GuideText(string text) { return new Label { Text = text, Dock = DockStyle.Fill,
        TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true }; }

    private static Control DashboardRow(string title,params Control[] controls)
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1,
            BackColor = Color.White, Margin = new Padding(3,2,3,4), Padding = new Padding(10,4,8,0) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,106));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        layout.Controls.Add(new Label { Text = title, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = Color.FromArgb(29,58,86) },0,0);
        var buttons = GuideButtons(controls);
        buttons.Padding = new Padding(0,1,0,0);
        layout.Controls.Add(buttons,1,0);
        return layout;
    }

    private static FlowLayoutPanel GuideButtons(params Control[] controls)
    {
        var row = Bar();
        row.Controls.AddRange(controls);
        return row;
    }

    private Button Primary(string text, Action action)
    {
        var button = ActionButton(text, action);
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = 0;
        button.BackColor = Color.FromArgb(37, 84, 177);
        button.ForeColor = Color.White;
        button.Padding = new Padding(9, 4, 9, 4);
        return button;
    }

    private void CheckGuide()
    {
        LoadSharedImages(plan, false);
        using (var review = new Automation(plan, null, true, message => { })) { }
        SetStatus("현재 켜진 옵션의 필수 설정을 확인했어요. 실제 감지는 LD 화면에서 확인하세요.", true);
    }

    private void OpenCaptureTools(Control settings, Control tools)
    {
        using (var window = new Form { Text = "이미지 비교 도구", StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(890, 600), Font = Font })
        {
            var pane = Rows(39, -1);
            pane.Padding = new Padding(10);
            pane.Controls.Add(settings, 0, 0);
            pane.Controls.Add(tools, 0, 1);
            window.Controls.Add(pane);
            try { window.ShowDialog(TopLevelControl); }
            finally { pane.Controls.Remove(settings); pane.Controls.Remove(tools); }
        }
    }

    private Label SectionTitle(string title) { return new Label { Text = title, Dock = DockStyle.Fill,
        TextAlign = ContentAlignment.MiddleLeft, Font = new Font(Font.FontFamily, 13F, FontStyle.Bold),
        ForeColor = Color.FromArgb(27, 45, 78) }; }

    private static FlowLayoutPanel Bar() { return new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, AutoScroll = true }; }
    private static Label Caption(string text) { return new Label { Text = text, AutoSize = true, Padding = new Padding(0, 6, 0, 0) }; }
    private static TableLayoutPanel Rows(params int[] heights)
    {
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = heights.Length };
        foreach (int height in heights)
            panel.RowStyles.Add(height < 0 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.Absolute, height));
        return panel;
    }

    private Button ActionButton(string text, Action action)
    {
        var button = new Button { Text = text, AutoSize = true };
        button.Click += (sender, args) => Try(action);
        editors.Add(button);
        return button;
    }

    private void Try(Action action)
    {
        try { action(); }
        catch (Exception error) { SetStatus(error.Message, true); }
    }

    private void RefreshWindows()
    {
        var old = windows.SelectedItem as Desktop.Target;
        windows.Items.Clear();
        foreach (var candidate in Desktop.Windows(Handle))
        {
            windows.Items.Add(candidate);
            if (old != null && old.Handle == candidate.Handle) windows.SelectedItem = candidate;
        }
        if (windows.SelectedIndex < 0 && windows.Items.Count > 0) windows.SelectedIndex = 0;
    }

    private void SetHelp()
    {
        string description = template == null ? "등록 이미지 없음" : String.Format("기준 이미지 {0} × {1}", template.Width, template.Height);
        if (templatePath != null) description += "  |  " + Path.GetFileName(templatePath);
        templateLabel.Text = description + (regionMode.Checked ? "  |  화면에서 감시 영역을 드래그하세요." : "  |  화면에서 비교할 이미지를 드래그하세요.");
    }

    private void SetStatus(string message, bool record = false)
    {
        if (closing) return;
        status.Text = message;
        if (!record) return;
        if (log.TextLength > 12000) log.Clear();
        log.AppendText(DateTime.Now.ToString("HH:mm:ss") + "  " + message + Environment.NewLine);
    }

    private void ClearHit()
    {
        preview.HitBounds = Rectangle.Empty;
        preview.Detected = false;
        preview.Invalidate();
    }

    private Rectangle SearchArea(Bitmap frame)
    {
        if (region.IsEmpty) return new Rectangle(Point.Empty, frame.Size);
        return Rectangle.FromLTRB((int)(region.Left * frame.Width), (int)(region.Top * frame.Height),
            (int)Math.Ceiling(region.Right * frame.Width), (int)Math.Ceiling(region.Bottom * frame.Height));
    }

    private void UpdateOverlay()
    {
        preview.SearchBounds = preview.Frame == null || region.IsEmpty ? Rectangle.Empty : SearchArea(preview.Frame);
        preview.Invalidate();
    }

    private void SelectArea(Rectangle bounds)
    {
        Try(() =>
        {
            var frame = preview.Frame;
            if (regionMode.Checked)
            {
                region = new RectangleF((float)bounds.X / frame.Width, (float)bounds.Y / frame.Height,
                    (float)bounds.Width / frame.Width, (float)bounds.Height / frame.Height);
                regionMode.Checked = false;
                UpdateOverlay();
                ClearHit();
                SetStatus("감시 영역을 변경했습니다.", true);
                return;
            }
            SetTemplate(frame.Clone(bounds, PixelFormat.Format32bppArgb));
            templatePath = NewImagePath("images", "reference");
            try { WritePng(template, templatePath); }
            catch { templatePath = null; SetHelp(); throw; }
            SetHelp();
            SetStatus("기준 PNG 저장 · " + Path.GetFileName(templatePath) +
                (Device == null ? "" : "  |  규칙에서 ‘최근 기준 PNG 추가’를 사용할 수 있습니다."), true);
        });
    }

    private void SetTemplate(Bitmap source, string sourcePath = null)
    {
        using (source)
        using (var validation = new TemplateMatcher(source, false))
        {
            var next = new Bitmap(source);
            thumbnail.Image = next;
            if (template != null) template.Dispose();
            template = next;
            templatePath = sourcePath;
        }
        ClearHit();
        SetHelp();
        SetStatus("기준 이미지를 등록했습니다.", true);
    }

    private void LoadTemplate()
    {
        using (var dialog = new OpenFileDialog { Filter = "PNG 이미지|*.png", InitialDirectory = DataFolder("images") })
            if (dialog.ShowDialog(this) == DialogResult.OK) LoadNamedTemplate(dialog.FileName);
    }

    private void LoadNamedTemplate(string path)
    {
        if (!String.Equals(Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("기준 이미지는 PNG 파일을 선택하세요.");
        using (var source = new Bitmap(path))
            SetTemplate(new Bitmap(source), Path.GetFullPath(path));
    }

    private void ReloadTemplate()
    {
        if (templatePath == null) throw new InvalidOperationException("먼저 기준 이미지를 PNG로 저장하거나 불러오세요.");
        LoadNamedTemplate(templatePath);
        SetStatus("현재 인스턴스의 기준 PNG를 다시 읽었습니다.", true);
    }

    private static string DataFolder(string name)
    {
        string folder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, name);
        Directory.CreateDirectory(folder);
        return folder;
    }

    private string FilePrefix { get { return Device == null ? "Browser" : "LD-" + Device.Index; } }

    private string NewImagePath(string folder, string kind)
    {
        return Path.Combine(DataFolder(folder), FilePrefix + "-" + kind + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fffffff") + ".png");
    }

    private void SaveFrame()
    {
        if (preview.Frame == null) throw new InvalidOperationException("먼저 화면을 캡처하거나 이미지 파일을 여세요.");
        SavePngWithDialog(preview.Frame, NewImagePath("captures", "capture"), false);
    }

    private void SaveTemplateFile()
    {
        if (template == null) throw new InvalidOperationException("먼저 기준 이미지를 등록하세요.");
        SavePngWithDialog(template, templatePath ?? NewImagePath("images", "reference"), true);
    }

    private void SavePngWithDialog(Bitmap image, string suggestedPath, bool reference)
    {
        using (var dialog = new SaveFileDialog { Filter = "PNG 이미지|*.png", DefaultExt = "png",
            InitialDirectory = Path.GetDirectoryName(suggestedPath), FileName = Path.GetFileName(suggestedPath) })
        {
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            WritePng(image, dialog.FileName);
            if (reference) { templatePath = dialog.FileName; SetHelp(); }
            SetStatus("PNG를 저장했습니다. " + Path.GetFileName(dialog.FileName), true);
        }
    }

    private static void WritePng(Bitmap image, string path)
    {
        WriteAtomically(path, file => image.Save(file, ImageFormat.Png));
    }

    private static void WriteAtomically(string path, Action<string> write)
    {
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            write(temporary);
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private void LoadFrame()
    {
        using (var dialog = new OpenFileDialog { Filter = "캡처 이미지|*.png;*.jpg;*.jpeg;*.bmp" })
        {
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            using (var source = new Bitmap(dialog.FileName))
            {
                if (source.Width > 7680 || source.Height > 4320 || source.Width < 12 || source.Height < 12)
                    throw new InvalidDataException("테스트 화면 크기는 최소 12×12, 최대 7680×4320입니다.");
                preview.UpdateFrame(new Bitmap(source));
            }
            ClearHit();
            UpdateOverlay();
            SetStatus("테스트 화면을 열었습니다. 기준 이미지를 지정하거나 현재 이미지 테스트를 실행하세요.", true);
        }
    }

    private void SaveProfile()
    {
        if (template == null) throw new InvalidOperationException("기준 이미지를 먼저 등록하세요.");
        string folder = DataFolder("profiles");
        using (var dialog = new SaveFileDialog { Filter = "ScreenRule 프로필|*.json", InitialDirectory = folder, FileName = FilePrefix + ".json" })
        using (var imageData = new MemoryStream())
        {
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            template.Save(imageData, ImageFormat.Png);
            var profile = new Profile { Template = Convert.ToBase64String(imageData.ToArray()),
                Region = region.IsEmpty ? null : new double[] { region.Left, region.Top, region.Width, region.Height },
                Threshold = (int)threshold.Value, Interval = (int)interval.Value, Multiscale = multiscale.Checked };
            if (templatePath != null && String.Equals(Path.GetDirectoryName(templatePath),
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "images"), StringComparison.OrdinalIgnoreCase))
                profile.ImageFile = Path.GetFileName(templatePath);
            var serializer = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 };
            WriteAtomically(dialog.FileName, file => File.WriteAllText(file, serializer.Serialize(profile)));
            SetStatus("프로필을 저장했습니다.", true);
        }
    }

    private void OpenProfile()
    {
        using (var dialog = new OpenFileDialog { Filter = "ScreenRule 프로필|*.json", InitialDirectory = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "profiles") })
        {
            if (dialog.ShowDialog(this) == DialogResult.OK) ReadProfile(dialog.FileName);
        }
    }

    public void LoadDefaultProfile()
    {
        if (Device == null) return;
        string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "profiles", FilePrefix + ".json");
        if (File.Exists(path)) Try(() => ReadProfile(path));
    }

    private void ReadProfile(string path)
    {
            if (new FileInfo(path).Length > 8 * 1024 * 1024) throw new InvalidDataException("프로필이 너무 큽니다.");
            var serializer = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 };
            var profile = serializer.Deserialize<Profile>(File.ReadAllText(path));
            if (profile == null || profile.Version != 1 || String.IsNullOrEmpty(profile.Template) ||
                profile.Threshold < threshold.Minimum || profile.Threshold > threshold.Maximum ||
                profile.Interval < interval.Minimum || profile.Interval > interval.Maximum)
                throw new InvalidDataException("지원하지 않는 프로필입니다.");
            RectangleF loadedRegion = RectangleF.Empty;
            var r = profile.Region;
            if (r != null)
            {
                if (r.Length != 4 || !(r[0] >= 0 && r[1] >= 0 && r[2] > 0 && r[3] > 0 && r[0] + r[2] <= 1.000001 && r[1] + r[3] <= 1.000001))
                    throw new InvalidDataException("프로필의 감시 영역이 올바르지 않습니다.");
                loadedRegion = new RectangleF((float)r[0], (float)r[1], (float)r[2], (float)r[3]);
            }
            string imagePath = !String.IsNullOrEmpty(profile.ImageFile) && profile.ImageFile == Path.GetFileName(profile.ImageFile)
                && String.Equals(Path.GetExtension(profile.ImageFile), ".png", StringComparison.OrdinalIgnoreCase)
                ? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "images", profile.ImageFile) : null;
            if (File.Exists(imagePath)) LoadNamedTemplate(imagePath);
            else
                using (var imageData = new MemoryStream(Convert.FromBase64String(profile.Template)))
                    SetTemplate(new Bitmap(imageData));
            region = loadedRegion;
            threshold.Value = profile.Threshold;
            interval.Value = profile.Interval;
            multiscale.Checked = profile.Multiscale;
            UpdateOverlay();
            SetStatus("프로필을 불러왔습니다.", true);
    }

    private CancellationToken BeginWork()
    {
        work = new CancellationTokenSource();
        foreach (var editor in editors) editor.Enabled = false;
        stop.Enabled = true;
        preview.SelectionAllowed = false;
        return work.Token;
    }

    private void EndWork()
    {
        work.Dispose();
        work = null;
        if (closing) return;
        foreach (var editor in editors) editor.Enabled = true;
        stop.Enabled = false;
        preview.SelectionAllowed = true;
    }

    public void StopWork()
    {
        if (work == null || work.IsCancellationRequested) return;
        work.Cancel();
        SetStatus("중지했습니다.", true);
    }

    private async Task TestFrame()
    {
        if (template == null || preview.Frame == null) { SetStatus("기준 이미지와 캡처 화면이 필요합니다.", true); return; }
        var token = BeginWork();
        lastDetected = null;
        try
        {
            using (var matcher = new TemplateMatcher(template, multiscale.Checked))
            using (var frame = (Bitmap)preview.Frame.Clone())
                await Compare(matcher, frame, token);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { SetStatus(error.Message, true); }
        finally { EndWork(); }
    }

    private static readonly HashSet<IntPtr> ActiveLdWindows = new HashSet<IntPtr>();
    private IntPtr ldWindow;
    private uint ldPid;
    private async Task TestOneLdKey(string key)
    {
        if (work != null || ActiveLdWindows.Contains(ldWindow))
            throw new InvalidOperationException("자동 실행을 중지한 뒤 키를 시험하세요.");
        if (ldPid == 0 || LdHostKey.VerifiedProcess(ldWindow) != ldPid)
            throw new InvalidOperationException("메인 화면에서 ‘대상 LD 창 선택’을 먼저 하세요.");
        var target = ldWindow;
        if (!ActiveLdWindows.Add(target)) throw new InvalidOperationException("이 LD에서 다른 작업이 실행 중이에요.");
        try { await LdHostKey.Send(target,ldPid,key,CancellationToken.None); }
        finally { ActiveLdWindows.Remove(target); }
    }

    private void SelectLdHost()
    {
        var choices = Desktop.Windows(Handle).Where(w => LdHostKey.VerifiedProcess(w.Handle) != 0).ToArray();
        if (choices.Length == 0) { SetStatus("열려 있는 LD 창을 찾지 못했어요.",true); return; }
        using (var picker = new Form { Text = Device.Caption + "에 대응하는 LD 창을 선택하세요", Font = Font,
            ClientSize = new Size(560,300), StartPosition = FormStartPosition.CenterParent })
        {
            var list = new ListBox { Dock = DockStyle.Fill };
            list.Items.AddRange(choices);
            var ok = new Button { Text = "이 창에만 신호 보내기", Dock = DockStyle.Bottom, Height = 40 };
            ok.Click += (s,e) => { if(list.SelectedItem != null) picker.DialogResult = DialogResult.OK; };
            picker.Controls.Add(list);
            picker.Controls.Add(ok);
            if (picker.ShowDialog(TopLevelControl) != DialogResult.OK) return;
            var chosen = (Desktop.Target)list.SelectedItem;
            ldWindow = chosen.Handle;
            ldPid = LdHostKey.VerifiedProcess(ldWindow);
            SetStatus("신호 대상: " + chosen.Title + " · 창을 다시 열면 재선택하세요.",true);
        }
    }

    private async Task RunLdSignals()
    {
        CancellationToken token = default(CancellationToken);
        bool started = false, claimed = false;
        LdSignalWatcher watcher = null;
        bool dry = !actual.Checked;
        IntPtr target = ldWindow;
        uint pid = ldPid;
        try
        {
            LoadSharedImages(plan,true);
            watcher = new LdSignalWatcher(plan);
            if (!dry)
            {
                if (pid == 0 || LdHostKey.VerifiedProcess(target) != pid)
                    throw new InvalidOperationException("실제 신호를 보내기 전에 이 LD의 창을 선택하세요.");
                if (!ActiveLdWindows.Add(target)) throw new InvalidOperationException("이미 다른 탭이 이 LD 창에 신호를 보내고 있어요.");
                claimed = true;
            }
            token = BeginWork();
            started = true;
            if (ActivityChanged != null) ActivityChanged(true);
            Func<string,Task> send = async key =>
            {
                if (!dry) await LdHostKey.Send(target,pid,key,token);
                SetStatus((dry ? "미리보기 · 신호 미전송: " : "LD 키 신호 요청: ") + key,true);
                await Task.Delay(180,token);
            };
            if (dry)
            {
                SetStatus("설정 확인 완료. 실제 키를 보내거나 녹화를 실행하지 않았어요.",true);
                }
            int misses = 0;
            while (!dry && !token.IsCancellationRequested && watcher.Cycle.State != LdSignalCycle.Stage.Halt)
            {
                await watcher.WaitForNextFrame(token);
                Bitmap shot = null;
                var frameAge = Stopwatch.StartNew();
                try { shot = await Device.Capture(token); }
                catch (InvalidOperationException error)
                {
                    watcher.Cycle.LostFrame();
                    if (++misses >= 3) throw new InvalidOperationException("연속 캡처 실패로 중지: " + error.Message);
                }
                if (shot == null) { await Task.Delay(750,token); continue; }
                var before = watcher.Cycle.State;
                bool fresh;
                using (shot) fresh = await watcher.Tick(shot, frameAge, token, send);
                if (!fresh)
                {
                    if (++misses >= 3) throw new InvalidOperationException("연속 캡처 또는 판정 지연으로 중지: 8초 넘은 화면은 사용하지 않습니다.");
                    SetStatus("오래된 화면을 버렸어요. 새 화면을 기다립니다.", true);
                    await Task.Delay(750, token);
                    continue;
                }
                misses = 0;
                if (before != watcher.Cycle.State)
                {
                    var steps = new[] { "시작", "마을 도착 확인 중", "물약 구매 완료 확인 중", "사냥터 이동 중 · PK 감시", "사냥 중 · 설정한 조건 감시", "마을 대기 후 이동만 재시도", "중지", "도착 확인 · 자동사냥 진행 확인 중" };
                    SetStatus(steps[(int)watcher.Cycle.State],true);
                }
                if (watcher.Cycle.State != LdSignalCycle.Stage.Halt) await Task.Delay(750,token);
            }
            if (watcher.Cycle.Error != null) SetStatus(watcher.Cycle.Error,true);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { SetStatus(error.Message,true); }
        try
        {
            if (watcher != null)
            {
                if (!dry && claimed && watcher.Cycle.RunningRecording != null && LdHostKey.Supported(plan.SignalKeys.Stop))
                {
                    try { await LdHostKey.Send(target,pid,plan.SignalKeys.Stop,CancellationToken.None); }
                    catch (Exception error) { SetStatus("LD 녹화 중지도 확인하세요: " + error.Message,true); }
                }
                watcher.Dispose();
            }
        }
        finally
        {
            if (claimed) ActiveLdWindows.Remove(target);
            if (started) { EndWork(); if (!closing && ActivityChanged != null) ActivityChanged(false); }
        }
    }

    private async Task Run(bool monitor)
    {
        if (Device != null && monitor) { await RunLdSignals(); return; }
        var target = windows.SelectedItem as Desktop.Target;
        if (Device != null && monitor)
        {
            try { LoadSharedImages(plan, true); }
            catch (Exception error) { SetStatus(error.Message, true); return; }
        }
        bool hasRules = Device != null && (plan.Rules.Any(rule => rule.Enabled) || (plan.Combat != null && plan.Combat.Active));
        if ((Device == null && target == null) || (monitor && template == null && !hasRules)) { SetStatus("대상과 기준 이미지를 선택하거나 LD 감지 규칙을 설정하세요.", true); return; }
        var token = BeginWork();
        if (monitor && ActivityChanged != null) ActivityChanged(true);
        lastDetected = null;
        lastIssue = null;
        try
        {
            if (Device == null)
            {
                Desktop.Activate(target.Handle);
                SetStatus("대상 창을 캡처합니다.");
                await Task.Delay(450, token);
            }
            else SetStatus(Device.Caption + " 화면에 연결합니다.");
            if (!monitor)
            {
                var frame = Device == null ? Desktop.Capture(target.Handle) : await Device.Capture(token);
                if (closing || token.IsCancellationRequested) { frame.Dispose(); token.ThrowIfCancellationRequested(); return; }
                ClearHit();
                preview.UpdateFrame(frame);
                UpdateOverlay();
                if (Device == null) Activate();
                string capturePath = NewImagePath("captures", "capture");
                WritePng(frame, capturePath);
                SetStatus("캡처를 PNG로 저장했습니다. " + Path.GetFileName(capturePath), true);
                return;
            }
            bool connected = false;
            using (var dailyLedger = hasRules ? LoadDailyLedger() : null)
            using (var automation = hasRules ? new Automation(plan, Device, !actual.Checked, message => SetStatus(message, true),
                dailyLedger: dailyLedger) : null)
            using (var matcher = template == null ? null : new TemplateMatcher(template, multiscale.Checked))
                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        using (var frame = Device == null ? Desktop.Capture(target.Handle)
                            : await Device.Capture(token))
                        {
                            connected = true;
                            var pixels = new Lazy<TemplateMatcher.Pixels>(() => new TemplateMatcher.Pixels(frame));
                            if (matcher != null) await Compare(matcher, frame, token, Device == null, pixels);
                            if (Device == null)
                            {
                                preview.UpdateFrame((Bitmap)frame.Clone());
                                UpdateOverlay();
                            }
                            if (automation != null)
                            {
                                HuntState? before = automation.State;
                                await automation.Step(frame, token, pixels);
                                if (before != automation.State && (automation.State == HuntState.Unknown || automation.IsPaused))
                                    Try(() => SaveFailure(frame));
                            }
                            if (automation != null && automation.IsPaused) break;
                        }
                        lastIssue = null;
                    }
                    catch (InvalidOperationException error)
                    {
                        connected = false;
                        if (automation != null) automation.BreakStreak();
                        if (Device == null) ClearHit();
                        SetStatus(error.Message, lastIssue != error.Message);
                        lastDetected = null;
                        lastIssue = error.Message;
                    }
                    await Task.Delay(connected || Device == null ? (int)interval.Value : Math.Max(1500, (int)interval.Value), token);
                }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { SetStatus(error.Message, true); }
        finally
        {
            EndWork();
            if (!closing && monitor && ActivityChanged != null) ActivityChanged(false);
        }
    }

    private void SaveFailure(Bitmap frame)
    {
        string path = NewImagePath("failures", "state");
        WritePng(frame, path);
        WriteAtomically(Path.ChangeExtension(path, ".txt"), file => File.WriteAllText(file, log.Text));
    }

    private async Task Compare(TemplateMatcher matcher, Bitmap frame, CancellationToken token, bool showPreviewResult = true,
        Lazy<TemplateMatcher.Pixels> pixels = null)
    {
        var bounds = SearchArea(frame);
        var timer = Stopwatch.StartNew();
        var result = await Task.Run(() => pixels == null ? matcher.Find(frame, bounds, () => token.IsCancellationRequested)
            : matcher.Find(pixels.Value, bounds, () => token.IsCancellationRequested), token);
        token.ThrowIfCancellationRequested();
        if (closing) return;
        bool detected = result.Score >= (int)threshold.Value;
        if (showPreviewResult)
        {
            preview.HitBounds = result.Bounds;
            preview.Detected = detected;
            preview.Invalidate();
        }
        string message = result.Score < 0 ? "미감지  |  감시 영역에 기준 이미지가 들어가지 않습니다." : String.Format(
            "{0}  |  점수 {1:F1}% / 기준 {2}%  |  배율 ×{3:F2}  |  {4} ms{5}", detected ? "감지" : "미감지",
            result.Score, threshold.Value, result.Scale, timer.ElapsedMilliseconds,
            detected ? String.Format("  |  위치 ({0}, {1})", result.Bounds.X, result.Bounds.Y) : "");
        SetStatus(message, lastDetected != detected);
        lastDetected = detected;
    }

    public void Shutdown()
    {
        if (closing) return;
        closing = true;
        if (work != null) work.Cancel();
        stopTimer.Dispose();
        if (template != null) { thumbnail.Image = null; template.Dispose(); }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        Shutdown();
        base.OnFormClosing(e);
    }
}
