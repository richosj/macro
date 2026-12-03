using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

internal static class VerifyRules
{
    private static readonly string Exe = Assembly.GetExecutingAssembly().Location;
    private static readonly string Root = AppDomain.CurrentDomain.BaseDirectory;

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length != 0)
        {
            if (args[0] != "-s") return 2;
            if (args[2] == "exec-out")
            {
                using (var frame = Scene()) frame.Save(Console.OpenStandardOutput(), ImageFormat.Png);
            }
            else
                File.AppendAllLines(Path.Combine(Root, args[1] + ".log"), new[] { String.Join(" ", args.Skip(2)) });
            return 0;
        }
        try
        {
            using (var editor = new RuleEditor(new LdPlan(), null, Root))
            {
                var picker = (System.Windows.Forms.ComboBox)typeof(RuleEditor)
                    .GetField("group", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(editor);
                Require(picker.Items.Count == 7, "two rules and five hunting routes in the editor");
                picker.SelectedIndex = 4;
                Require((string)picker.SelectedItem == "사냥터 3", "select hunting route in editor");
            }
            SynchronizationContext.SetSynchronizationContext(null);
            Verify().GetAwaiter().GetResult();
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }

    private static Bitmap Scene()
    {
        var bitmap = new Bitmap(500, 240, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bitmap))
        using (var font = new Font("Malgun Gothic", 30, FontStyle.Bold))
        {
            g.Clear(Color.White);
            g.FillRectangle(Brushes.Crimson, 15, 20, 40, 30);
            g.FillRectangle(Brushes.Navy, 27, 25, 10, 16);
            g.DrawString("물약이 부족합니다", font, Brushes.Black, 65, 110);
        }
        return bitmap;
    }

    private static async Task Verify()
    {
        string png = Path.Combine(Root, "trigger.png");
        string path0 = Path.Combine(Root, "emulator-5554.log"), path1 = Path.Combine(Root, "emulator-5556.log");
        foreach (string file in new[] { path0, path1 }) if (File.Exists(file)) File.Delete(file);
        var d0 = new AdbDevice(Exe, 0, "emulator-5554");
        var d1 = new AdbDevice(Exe, 1, "emulator-5556");
        using (var sample = Scene())
        using (var otherSample = Scene())
        using (var crop = sample.Clone(new Rectangle(10, 15, 52, 42), PixelFormat.Format32bppArgb))
        {
            crop.Save(png);
            var plan = new LdPlan { Route = 3 };
            plan.Rules[0].Enabled = true;
            plan.Rules[0].Images.Add(png);
            plan.Rules[0].Actions.Add(new LdAction { Kind = "imageTap", Value = png });
            plan.Rules[0].Actions.Add(new LdAction { Kind = "waitImage", Value = png });
            plan.Rules[0].Actions.Add(new LdAction { Kind = "route", Value = "선택 사냥터" });
            plan.Routes[2].Add(new LdAction { Kind = "key", Value = "66" });
            plan.Rules[1].Enabled = true;
            plan.Rules[1].Images.Add(png);
            plan.Rules[1].Actions.Add(new LdAction { Kind = "tap", Value = "90, 90" });

            var dryMessages = new List<string>();
            using (var primary = new Automation(plan, d0, false, m => { }))
            using (var dry = new Automation(plan, d1, true, dryMessages.Add))
            {
                for (int i = 0; i < 4; i++) await Task.WhenAll(primary.Step(sample, CancellationToken.None), dry.Step(otherSample, CancellationToken.None));
            }
            string[] commands = File.ReadAllLines(path0);
            Require(commands.SequenceEqual(new[] { "shell input tap 36 36", "shell input keyevent 66", "shell input tap 449 215" }), "ordered action, selected route and one-shot");
            Require(!File.Exists(path1) && dryMessages.Any(m => m.Contains("[예정]")), "dry mode recorded steps without another device command");

            string output = await Ocr.Read(sample, CancellationToken.None);
            Console.WriteLine("OCR raw: " + output);
            Require(new string(output.Where(c => !Char.IsWhiteSpace(c)).ToArray()).Contains("물약이부족합니다"), "Korean OCR");
            var ocrPlan = new LdPlan();
            ocrPlan.Rules[1].Enabled = true;
            ocrPlan.Rules[1].Consecutive = 1;
            ocrPlan.Rules[1].Text = "물약이 부족합니다";
            ocrPlan.Rules[1].Actions.Add(new LdAction { Kind = "key", Value = "4" });
            using (var engine = new Automation(ocrPlan, d1, false, m => { })) await engine.Step(sample, CancellationToken.None);
            Require(File.ReadAllText(path1).Trim() == "shell input keyevent 4", "OCR-only rule routed to its assigned device");
        }
        string record = Path.Combine(Root, "example.record");
        File.WriteAllText(record, "{\"operations\":[{\"timing\":10,\"operationId\":\"PutMultiTouch\",\"points\":[{\"id\":1,\"x\":100,\"y\":50,\"state\":1}]},{\"timing\":100,\"operationId\":\"PutMultiTouch\",\"points\":[{\"id\":1,\"x\":100,\"y\":50,\"state\":0}]}]}");
        var imported = Recording.Import(record, 200, 200);
        Require(imported.Count == 2 && imported[0].Kind == "wait" && imported[1].Value == "50.0000, 25.0000", "record conversion");
        Console.WriteLine("PASS: LD routing, no dry-run input, PK priority, route 3, repeat suppression, Korean OCR, and LD record import");
    }

    private static void Require(bool assertion, string message)
    {
        if (!assertion) throw new Exception("Failed: " + message);
    }
}
