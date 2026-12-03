using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;

internal sealed class RuleEditor : Form
{
    private readonly LdPlan plan;
    private readonly Bitmap frame;
    private readonly string imageFolder;
    private readonly ComboBox group = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 255 };
    private readonly TextBox name = new TextBox { Width = 130 };
    private readonly CheckBox enabled = new CheckBox { Text = "사용", AutoSize = true };
    private readonly CheckBox all = new CheckBox { Text = "모든 조건 일치", AutoSize = true };
    private readonly CheckBox repeat = new CheckBox { Text = "조건 유지 중 반복", AutoSize = true };
    private readonly NumericUpDown hits = new NumericUpDown { Minimum = 1, Maximum = 10, Width = 44 };
    private readonly NumericUpDown threshold = new NumericUpDown { Minimum = 50, Maximum = 100, Width = 52 };
    private readonly NumericUpDown cooldown = new NumericUpDown { Minimum = 1, Maximum = 3600, Width = 60 };
    private readonly ListBox images = new ListBox { Dock = DockStyle.Fill, HorizontalScrollbar = true };
    private readonly TextBox phrase = new TextBox { Width = 310 };
    private readonly DataGridView grid = new DataGridView { Dock = DockStyle.Fill, AllowUserToAddRows = false,
        AllowUserToDeleteRows = false, RowHeadersVisible = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        MultiSelect = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill };
    private readonly Label hint = new Label { Dock = DockStyle.Fill, AutoEllipsis = true };
    private readonly FlowLayoutPanel conditions = Bar();
    private readonly Button removeRule = Button("규칙 삭제");
    private readonly Button import = Button("LD 녹화 가져오기");
    private int active = -1;
    private bool syncing;

    private sealed class KindOption
    {
        public string Code { get; set; }
        public string Label { get; set; }
    }

    public RuleEditor(LdPlan plan, Bitmap frame, string imageFolder, string recentImage = null)
    {
        this.plan = plan; this.frame = frame; this.imageFolder = imageFolder;
        Text = "LD 규칙과 사냥터 설정";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(940, 610);
        MinimumSize = new Size(760, 530);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Malgun Gothic", 9);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 8, Padding = new Padding(10) };
        foreach (int height in new[] { 37, 38, 31, 83, 36 }) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 31));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        Controls.Add(layout);

        var groups = Bar();
        var add = Button("규칙 추가");
        add.Click += (s, e) =>
        {
            ReadActive();
            plan.Rules.Add(new LdRule { Name = "새 규칙" });
            Rebuild(plan.Rules.Count - 1);
        };
        removeRule.Click += (s, e) =>
        {
            if (active < 2 || active >= plan.Rules.Count) return;
            plan.Rules.RemoveAt(active);
            Rebuild(0);
        };
        groups.Controls.AddRange(new Control[] { group, add, removeRule });
        group.SelectedIndexChanged += (s, e) =>
        {
            if (syncing) return;
            ReadActive();
            LoadGroup(group.SelectedIndex);
        };
        conditions.Controls.AddRange(new Control[] { name, enabled, all, repeat, Caption("연속 감지"), hits,
            Caption("최소 점수"), threshold, Caption("대기(초)"), cooldown });

        var imageButtons = Bar();
        var addImage = Button("감지 PNG 추가");
        var useRecent = Button("최근 기준 PNG 추가");
        var deleteImage = Button("감지 PNG 제거");
        addImage.Click += (s, e) =>
        {
            string file = PickImage();
            if (file != null && !images.Items.Contains(file)) images.Items.Add(file);
        };
        deleteImage.Click += (s, e) => { if (images.SelectedIndex >= 0) images.Items.RemoveAt(images.SelectedIndex); };
        useRecent.Enabled = File.Exists(recentImage);
        useRecent.Click += (s, e) =>
        {
            if (File.Exists(recentImage) && !images.Items.Contains(recentImage))
                images.SelectedIndex = images.Items.Add(recentImage);
        };
        imageButtons.Controls.AddRange(new Control[] { addImage, useRecent, deleteImage, Caption("감지 문구 (OCR)"), phrase });
        group.SelectedIndexChanged += (s, e) => imageButtons.Enabled = IsRule;

        var actions = Bar();
        var addAction = Button("동작 추가");
        var removeAction = Button("동작 제거");
        var up = Button("↑");
        var down = Button("↓");
        var png = Button("동작 PNG 선택");
        var pick = Button("화면에서 좌표 찍기");
        addAction.Click += (s, e) => { int row = grid.Rows.Add("tap", "50, 50"); grid.CurrentCell = grid[0, row]; };
        removeAction.Click += (s, e) => { if (grid.CurrentRow != null) grid.Rows.RemoveAt(grid.CurrentRow.Index); };
        up.Click += (s, e) => MoveAction(-1);
        down.Click += (s, e) => MoveAction(1);
        png.Click += (s, e) =>
        {
            if (grid.CurrentRow == null) return;
            string kind = grid.CurrentRow.Cells[0].Value as string;
            if (kind != "waitImage" && kind != "imageTap") { hint.Text = "이미지 확인 또는 이미지 터치 동작을 선택하세요."; return; }
            string file = PickImage();
            if (file != null) grid.CurrentRow.Cells[1].Value = file;
        };
        pick.Click += (s, e) =>
        {
            if (grid.CurrentRow == null || (string)grid.CurrentRow.Cells[0].Value != "tap" || frame == null)
            { hint.Text = "LD 화면을 먼저 캡처하고 좌표 터치 동작을 선택하세요."; return; }
            using (var dialog = new Form { Text = "터치 위치를 클릭하세요", ClientSize = new Size(850, 560),
                StartPosition = FormStartPosition.CenterParent, KeyPreview = true })
            {
                var picture = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, Image = frame, Cursor = Cursors.Cross };
                dialog.Controls.Add(picture);
                picture.MouseClick += (p, m) =>
                {
                    double scale = Math.Min((double)picture.Width / frame.Width, (double)picture.Height / frame.Height);
                    double w = frame.Width * scale, h = frame.Height * scale;
                    double x = (m.X - (picture.Width - w) / 2) / w, y = (m.Y - (picture.Height - h) / 2) / h;
                    if (x < 0 || x > 1 || y < 0 || y > 1) return;
                    grid.CurrentRow.Cells[1].Value = String.Format(CultureInfo.InvariantCulture, "{0:F3}, {1:F3}", x * 100, y * 100);
                    dialog.Close();
                };
                dialog.KeyDown += (p, m) => { if (m.KeyCode == Keys.Escape) dialog.Close(); };
                dialog.ShowDialog(this);
                picture.Image = null;
            }
        };
        import.Click += (s, e) =>
        {
            try
            {
                var imported = Recording.Pick(this);
                if (imported == null) return;
                foreach (var action in imported) grid.Rows.Add(action.Kind, action.Value);
                hint.Text = imported.Count + "개 동작을 추가했습니다. 좌표를 확인하세요.";
            }
            catch (Exception error) { hint.Text = error.Message; }
        };
        actions.Controls.AddRange(new Control[] { addAction, removeAction, up, down, png, pick, import });
        grid.Columns.Add(new DataGridViewComboBoxColumn { HeaderText = "동작", DataSource = Automation.Kinds.Select((kind, i) =>
            new KindOption { Code = kind, Label = Automation.Labels[i] }).ToArray(), DisplayMember = "Label", ValueMember = "Code", FillWeight = 35 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "파일 · 좌표 · 시간 · 번호", FillWeight = 65 });
        grid.CurrentCellDirtyStateChanged += (s, e) =>
        { if (grid.IsCurrentCellDirty && grid.CurrentCell is DataGridViewComboBoxCell) grid.CommitEdit(DataGridViewDataErrorContexts.Commit); };
        grid.SelectionChanged += (s, e) => ShowHint();
        grid.CellValueChanged += (s, e) => ShowHint();

        var footer = Bar();
        var save = Button("저장");
        var cancel = Button("취소");
        cancel.DialogResult = DialogResult.Cancel;
        save.Click += (s, e) =>
        {
            ReadActive();
            try
            {
                using (var validator = new Automation(plan, null, true, m => { }, false)) { }
                DialogResult = DialogResult.OK;
            }
            catch (Exception error) { hint.Text = error.Message; }
        };
        footer.Controls.AddRange(new Control[] { save, cancel });
        CancelButton = cancel;
        layout.Controls.Add(groups, 0, 0); layout.Controls.Add(conditions, 0, 1);
        layout.Controls.Add(imageButtons, 0, 2); layout.Controls.Add(images, 0, 3);
        layout.Controls.Add(actions, 0, 4); layout.Controls.Add(grid, 0, 5);
        layout.Controls.Add(hint, 0, 6); layout.Controls.Add(footer, 0, 7);
        Rebuild(0);
    }

    private bool IsRule { get { return active >= 0 && active < plan.Rules.Count; } }
    private static FlowLayoutPanel Bar() { return new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, AutoScroll = true }; }
    private static Button Button(string text) { return new Button { Text = text, AutoSize = true }; }
    private static Label Caption(string text) { return new Label { Text = text, AutoSize = true, Padding = new Padding(0, 4, 0, 0) }; }

    private void Rebuild(int selected)
    {
        syncing = true;
        group.Items.Clear();
        foreach (var rule in plan.Rules) group.Items.Add(rule.Name);
        for (int i = 1; i <= plan.AvailableRoutes; i++) group.Items.Add("사냥터 " + i);
        group.SelectedIndex = selected;
        syncing = false;
        LoadGroup(selected);
    }

    private void LoadGroup(int index)
    {
        if (index < 0) return;
        active = index;
        conditions.Enabled = images.Enabled = IsRule;
        removeRule.Enabled = IsRule && active >= 2;
        import.Enabled = !IsRule;
        images.Items.Clear();
        phrase.Text = "";
        phrase.Enabled = IsRule;
        grid.Rows.Clear();
        if (IsRule)
        {
            var rule = plan.Rules[active];
            name.Text = rule.Name; name.ReadOnly = active < 2; enabled.Checked = rule.Enabled;
            all.Checked = rule.All; repeat.Checked = rule.Repeat;
            phrase.Text = rule.Text ?? "";
            hits.Value = rule.Consecutive; threshold.Value = rule.Threshold; cooldown.Value = rule.Cooldown;
            images.Items.AddRange(rule.Images.Cast<object>().ToArray());
        }
        foreach (var action in CurrentActions()) grid.Rows.Add(action.Kind, action.Value);
        ShowHint();
    }

    private System.Collections.Generic.List<LdAction> CurrentActions()
    {
        return IsRule ? plan.Rules[active].Actions : plan.Routes[active - plan.Rules.Count];
    }

    private void ReadActive()
    {
        if (active < 0) return;
        grid.EndEdit();
        if (IsRule)
        {
            var rule = plan.Rules[active];
            rule.Name = name.Text.Trim(); rule.Enabled = enabled.Checked; rule.All = all.Checked; rule.Repeat = repeat.Checked;
            rule.Consecutive = (int)hits.Value; rule.Threshold = (int)threshold.Value; rule.Cooldown = (int)cooldown.Value;
            rule.Images = images.Items.Cast<string>().ToList();
            rule.Text = phrase.Text.Trim();
        }
        var actions = CurrentActions();
        actions.Clear();
        foreach (DataGridViewRow row in grid.Rows)
            actions.Add(new LdAction { Kind = (string)row.Cells[0].Value, Value = Convert.ToString(row.Cells[1].Value).Trim() });
    }

    private void MoveAction(int delta)
    {
        if (grid.CurrentRow == null) return;
        grid.EndEdit();
        int from = grid.CurrentRow.Index, to = from + delta;
        if (to < 0 || to >= grid.Rows.Count) return;
        var row = grid.Rows[from];
        grid.Rows.RemoveAt(from);
        grid.Rows.Insert(to, row);
        grid.CurrentCell = grid[0, to];
    }

    private void ShowHint()
    {
        string kind = grid.CurrentRow == null ? null : grid.CurrentRow.Cells[0].Value as string;
        switch (kind)
        {
            case "tap": hint.Text = "X%, Y%  |  또는 ‘화면에서 좌표 찍기’"; break;
            case "swipe": hint.Text = "시작 X%, 시작 Y%, 끝 X%, 끝 Y%, 시간(ms)"; break;
            case "key": hint.Text = "Android 키 번호  |  예: 뒤로 4, 엔터 66"; break;
            case "wait": hint.Text = "대기 시간(ms)  |  예: 1초 = 1000"; break;
            case "route": hint.Text = "1~" + plan.AvailableRoutes + " 또는 ‘선택 사냥터’를 입력하세요."; break;
            case "imageTap":
            case "waitImage": hint.Text = "‘동작 PNG 선택’을 누르세요. 12초 안에 찾지 못하면 현재 규칙을 중단합니다."; break;
            default: hint.Text = IsRule ? "감지 이미지를 추가하고 실행할 동작을 순서대로 넣으세요." : "사냥터 동작을 추가하거나 LD 녹화를 가져오세요."; break;
        }
    }

    private string PickImage()
    {
        using (var dialog = new OpenFileDialog { Filter = "PNG 이미지|*.png", InitialDirectory = imageFolder })
            return dialog.ShowDialog(this) == DialogResult.OK ? dialog.FileName : null;
    }
}
