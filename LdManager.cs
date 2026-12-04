using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class LdManager : Form
{
    private readonly TabControl tabs = new TabControl { Dock = DockStyle.Fill };
    private readonly Label empty = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
        Text = "LD를 실행한 뒤 기기를 선택하고 ‘LD 탭 추가’를 누르세요." };
    private readonly TextBox adb = new TextBox { ReadOnly = true, Width = 220 };
    private readonly NumericUpDown index = new NumericUpDown { Maximum = 499, Width = 52 };
    private readonly ComboBox devices = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 145 };
    private readonly Button refresh = new Button { Text = "기기 새로 고침", AutoSize = true };
    private readonly Button choose = new Button { Text = "adb.exe 선택", AutoSize = true };
    private readonly Button remove = new Button { Text = "선택 탭 닫기", AutoSize = true, Enabled = false };
    private readonly Label message = new Label { AutoSize = true, Dock = DockStyle.Fill, Padding = new Padding(8, 5, 0, 0) };
    private readonly string adbSetting = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "adb-path.txt");
    private CancellationTokenSource discovery;
    private MainWindow browserCapture;

    public LdManager()
    {
        Text = "ScreenRule — LD 자동화";
        StartPosition = FormStartPosition.CenterScreen;
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); BackColor = Color.FromArgb(244,248,252);
        ClientSize = new Size(1220, 810);
        MinimumSize = new Size(960, 675);
        Font = new Font("Malgun Gothic", 9F);
        AutoScaleMode = AutoScaleMode.Dpi;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Controls.Add(layout);
        var tools = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, AutoScroll = true, Padding = new Padding(6, 5, 0, 0) };
        choose.Click += async (sender, args) =>
        {
            using (var picker = new OpenFileDialog { FileName = "adb.exe", Filter = "Android Debug Bridge (adb.exe)|adb.exe" })
            {
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                adb.Text = picker.FileName;
                try { File.WriteAllText(adbSetting, adb.Text); }
                catch (IOException error) { message.Text = error.Message; }
                catch (UnauthorizedAccessException error) { message.Text = error.Message; }
            }
            await RefreshDevices();
        };
        var add = new Button { Text = "LD 탭 추가", AutoSize = true };
        add.Click += (sender, args) => AddInstance();
        refresh.Click += async (sender, args) => await RefreshDevices();
        devices.SelectedIndexChanged += (sender, args) =>
        {
            if (devices.SelectedItem != null)
                index.Value = new AdbDevice(adb.Text, 0, (string)devices.SelectedItem).DefaultIndex;
        };
        remove.Click += (sender, args) => RemoveSelected();
        tools.BackColor = Color.White;
        tools.Controls.AddRange(new Control[] { choose, adb, refresh, devices, Caption("LD 번호"), index, add, remove });
        layout.Controls.Add(tools, 0, 0);
        var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2 };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var browser = new Button { Text = "PC 창 캡처 (선택)", AutoSize = true, Anchor = AnchorStyles.Right };
        browser.Click += (sender, args) => OpenBrowserCapture();
        var simulation = new Button { Text = "이미지 없이 로직 테스트", AutoSize = true, Anchor = AnchorStyles.Right };
        simulation.Click += (sender, args) => { using (var tester = new HuntSimulation()) tester.ShowDialog(this); };
        var testTools = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Right };
        testTools.Controls.AddRange(new Control[] { simulation, browser });
        header.Controls.Add(message, 0, 0);
        header.Controls.Add(testTools, 1, 0);
        layout.Controls.Add(header, 0, 1);
        var body = new Panel { Dock = DockStyle.Fill };
        body.Controls.Add(tabs);
        body.Controls.Add(empty);
        layout.Controls.Add(body, 0, 2);
        UpdateWorkspace();
        message.Text = "LD 설치 폴더의 adb.exe를 선택하세요. 탭을 바꿔도 다른 LD는 계속 감지합니다.";
        Shown += async (sender, args) =>
        {
            try
            {
                if (!File.Exists(adbSetting)) return;
                string previous = File.ReadAllText(adbSetting).Trim();
                if (!File.Exists(previous)) return;
                adb.Text = previous;
                await RefreshDevices();
            }
            catch (IOException error) { message.Text = error.Message; }
            catch (UnauthorizedAccessException error) { message.Text = error.Message; }
        };
    }

    private static Label Caption(string text)
    {
        return new Label { Text = text, AutoSize = true, Padding = new Padding(0, 5, 0, 0) };
    }

    private void OpenBrowserCapture()
    {
        if (browserCapture == null || browserCapture.IsDisposed)
        {
            browserCapture = new MainWindow();
            browserCapture.Show(this);
        }
        else browserCapture.Activate();
    }

    private void UpdateWorkspace()
    {
        bool hasDevices = tabs.TabCount > 0;
        tabs.Visible = hasDevices;
        empty.Visible = !hasDevices;
        remove.Enabled = hasDevices;
    }

    private void AddInstance()
    {
        try
        {
            if (discovery != null) { message.Text = "기기 목록을 불러오는 중입니다."; return; }
            var device = new AdbDevice(adb.Text, (int)index.Value, devices.SelectedItem as string);
            foreach (TabPage existing in tabs.TabPages)
            {
                var other = (MainWindow)existing.Controls[0];
                if (other.Device.Index == device.Index || other.Device.Serial == device.Serial)
                {
                    tabs.SelectedTab = existing;
                    message.Text = "이미 추가한 인스턴스 번호 또는 포트입니다. 기존 탭으로 이동했습니다.";
                    return;
                }
            }
            var page = new TabPage(device.Caption);
            var panel = new MainWindow(device) { TopLevel = false, FormBorderStyle = FormBorderStyle.None,
                Dock = DockStyle.Fill, MinimumSize = Size.Empty };
            panel.ActivityChanged += active => page.Text = device.Caption + (active ? " ●" : "");
            page.Controls.Add(panel);
            tabs.TabPages.Add(page);
            UpdateWorkspace();
            tabs.SelectedTab = page;
            panel.Show();
            panel.LoadDefaultProfile();
            message.Text = device.Caption + " · " + device.Serial;
        }
        catch (Exception error) { message.Text = error.Message; }
    }

    private async Task RefreshDevices()
    {
        if (discovery != null) return;
        discovery = new CancellationTokenSource();
        refresh.Enabled = false;
        choose.Enabled = false;
        string previous = devices.SelectedItem as string;
        devices.Items.Clear();
        message.Text = "실행 중인 ADB 기기를 확인하고 있습니다.";
        try
        {
            var found = await AdbDevice.List(adb.Text, discovery.Token);
            if (IsDisposed) return;
            foreach (string serial in found) devices.Items.Add(serial);
            if (found.Contains(previous)) devices.SelectedItem = previous;
            else if (found.Count > 0) devices.SelectedIndex = 0;
            message.Text = found.Count == 0 ? "연결된 기기가 없습니다. LD를 실행하고 로컬 ADB 설정을 확인하세요."
                : "ADB 기기를 하나 선택해 LD 탭을 추가하세요.";
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (!IsDisposed) message.Text = error.Message; }
        finally
        {
            discovery.Dispose();
            discovery = null;
            if (!IsDisposed) { refresh.Enabled = true; choose.Enabled = true; }
        }
    }

    private void RemoveSelected()
    {
        var selected = tabs.SelectedTab;
        if (selected == null) return;
        ((MainWindow)selected.Controls[0]).Shutdown();
        tabs.TabPages.Remove(selected);
        selected.Dispose();
        UpdateWorkspace();
        message.Text = "선택한 인스턴스의 감지를 중지하고 탭을 닫았습니다.";
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.F8 && tabs.SelectedTab != null)
        {
            ((MainWindow)tabs.SelectedTab.Controls[0]).StopWork();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (discovery != null) discovery.Cancel();
        foreach (TabPage page in tabs.TabPages) ((MainWindow)page.Controls[0]).Shutdown();
        base.OnFormClosing(e);
    }
}
