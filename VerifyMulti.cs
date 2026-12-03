using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal static class VerifyMulti
{
    private static readonly string Exe = Assembly.GetExecutingAssembly().Location;
    private static readonly Rectangle Logo = new Rectangle(30, 25, 36, 35);

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length > 0) return FakeAdb(args);
        int result = 1;
        using (var driver = new Form { Text = "ScreenRule 0.2 verification" })
        {
            driver.Shown += async (sender, e) =>
            {
                try { await Verify(); result = 0; }
                catch (Exception error) { Console.Error.WriteLine(error); }
                finally { driver.Close(); }
            };
            Application.Run(driver);
        }
        return result;
    }

    private static int FakeAdb(string[] args)
    {
        if (args.SequenceEqual(new[] { "devices" }))
        {
            Console.WriteLine("List of devices attached\nemulator-5554\tdevice\nemulator-5556\tdevice\n127.0.0.1:5555\tdevice\nemulator-5558\toffline\n192.168.1.4:5555\tdevice");
            return 0;
        }
        if (args.Length != 5 || args[0] != "-s" || args[2] != "exec-out" || args[3] != "screencap" || args[4] != "-p")
        {
            Console.Error.WriteLine("Wrong capture arguments");
            return 2;
        }
        int id = args[1] == "emulator-5554" ? 0 : args[1] == "emulator-5556" ? 1 : 2;
        if (id == 2) { Thread.Sleep(8000); return 2; }
        File.AppendAllText(CountFile(id), "capture\n");
        using (var frame = Scene(id)) frame.Save(Console.OpenStandardOutput(), ImageFormat.Png);
        return 0;
    }

    private static Bitmap Scene(int id)
    {
        var frame = new Bitmap(200, 130, PixelFormat.Format32bppArgb);
        using (var gfx = Graphics.FromImage(frame))
        {
            gfx.Clear(id == 0 ? Color.White : Color.Navy);
            gfx.FillRectangle(id == 0 ? Brushes.LimeGreen : Brushes.Gold, 34, 27, 11, 26);
            gfx.FillRectangle(id == 0 ? Brushes.OrangeRed : Brushes.SkyBlue, 42, 40, 21, 16);
        }
        return frame;
    }

    private static async Task Verify()
    {
        var serials = await AdbDevice.List(Exe, CancellationToken.None);
        Require(serials.SequenceEqual(new[] { "emulator-5554", "emulator-5556" }), "device list and alias filtering");
        var first = new AdbDevice(Exe, 0, serials[0]);
        var second = new AdbDevice(Exe, 1, serials[1]);
        using (var manager = new LdManager())
        {
            var type = typeof(LdManager);
            const BindingFlags member = BindingFlags.NonPublic | BindingFlags.Instance;
            ((TextBox)type.GetField("adb", member).GetValue(manager)).Text = Exe;
            var devicePicker = (ComboBox)type.GetField("devices", member).GetValue(manager);
            var add = type.GetMethod("AddInstance", member);
            await (Task)type.GetMethod("RefreshDevices", member).Invoke(manager, null);
            add.Invoke(manager, null);
            add.Invoke(manager, null);
            devicePicker.SelectedIndex = 1;
            add.Invoke(manager, null);
            var tabs = (TabControl)type.GetField("tabs", member).GetValue(manager);
            Require(tabs.TabCount == 2, "one independent tab per device and duplicate exclusion");
            foreach (TabPage page in tabs.TabPages)
            {
                var panel = (MainWindow)page.Controls[0];
                var workspace = (TabControl)panel.Controls.Find("ldWorkspace", true).Single();
                Require(workspace.SelectedTab.Text == "자동화 옵션" && Frame(panel) == null, "LD tabs open on options without grabbing a frame");
                Require(workspace.TabPages[1].Text == "캡처 도구", "capture page is separate");
            }
            manager.Close();
        }
        using (var a = new MainWindow(first))
        using (var b = new MainWindow(second))
        {
            await Task.WhenAll(Run(a, false), Run(b, false));
            Require(Frame(a).GetPixel(0, 0).ToArgb() == Color.White.ToArgb(), "first instance frame");
            Require(Frame(b).GetPixel(0, 0).ToArgb() == Color.Navy.ToArgb(), "second instance frame");
            string folder = AppDomain.CurrentDomain.BaseDirectory;
            Require(Directory.GetFiles(Path.Combine(folder, "captures"), "LD-0-*.png").Length > 0, "LD 0 full PNG saved");
            Require(Directory.GetFiles(Path.Combine(folder, "captures"), "LD-1-*.png").Length > 0, "LD 1 full PNG saved");
            Call(a, "SelectArea", Logo);
            Call(b, "SelectArea", Logo);
            var images = Path.Combine(folder, "images");
            string aImage = Directory.GetFiles(images, "LD-0-*.png").OrderBy(p => p).Last();
            string bImage = Directory.GetFiles(images, "LD-1-*.png").OrderBy(p => p).Last();
            using (var template = new Bitmap(aImage)) Require(template.Size == Logo.Size, "crop dimensions");
            using (var template = new Bitmap(bImage)) Require(template.GetPixel(0, 0).ToArgb() == Color.Navy.ToArgb(), "independent stored binding");

            await (Task)Call(b, "TestFrame");
            Require(Detecting(b), "manual image test marks the captured frame");
            var aPrior = Frame(a);
            var bPrior = Frame(b);
            var monitorA = Run(a, true);
            var monitorB = Run(b, true);
            await Deadline(() => LastLog(a).Contains("  감지  |") && LastLog(b).Contains("  감지  |"), 6000);
            a.StopWork();
            await monitorA;
            long captures = CaptureCount(1);
            await Deadline(() => CaptureCount(1) > captures, 6000);
            Require(!monitorB.IsCompleted, "stopping first monitor leaves second running");
            Require(ReferenceEquals(aPrior, Frame(a)) && ReferenceEquals(bPrior, Frame(b)), "live monitoring preserves both manual previews");
            b.StopWork();
            await monitorB;

            File.Copy(bImage, aImage, true);
            Call(a, "ReloadTemplate");
            await (Task)Call(a, "TestFrame");
            Require(!Detecting(a) && Detecting(b), "replacing first reference does not change second reference or result");
            a.Shutdown();
            b.Shutdown();
        }
        using (var cancel = new CancellationTokenSource(350))
        {
            try
            {
                using (await new AdbDevice(Exe, 2, "emulator-5558").Capture(cancel.Token)) { }
                throw new Exception("Cancellation was skipped");
            }
            catch (OperationCanceledException) { }
        }
        Console.WriteLine("PASS: options-first tabs, separate capture tool, retained manual previews, independent monitors, PNG reuse, cancellation");
    }

    private static object Call(MainWindow form, string method, params object[] args)
    {
        return typeof(MainWindow).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(form, args);
    }

    private static Task Run(MainWindow form, bool monitor) { return (Task)Call(form, "Run", monitor); }

    private static Preview PreviewOf(MainWindow form)
    {
        return (Preview)typeof(MainWindow).GetField("preview", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(form);
    }

    private static Bitmap Frame(MainWindow form) { return PreviewOf(form).Frame; }
    private static bool Detecting(MainWindow form) { return PreviewOf(form).Detected; }
    private static string LastLog(MainWindow form)
    {
        return ((TextBox)typeof(MainWindow).GetField("log", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(form)).Text;
    }
    private static string CountFile(int id) { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fixture-captures-" + id + ".txt"); }
    private static long CaptureCount(int id) { return File.Exists(CountFile(id)) ? new FileInfo(CountFile(id)).Length : 0; }

    private static async Task Deadline(Func<bool> predicate, int milliseconds)
    {
        for (int elapsed = 0; elapsed < milliseconds; elapsed += 50)
        {
            if (predicate()) return;
            await Task.Delay(50);
        }
        throw new Exception("Timed out waiting for monitor state");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception("Failed: " + message);
    }
}
