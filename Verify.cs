using System;
using System.Drawing;
using System.Diagnostics;
using System.Globalization;
using System.Windows.Forms;

internal static class Verify
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--capture")
        {
            using (var target = new Form { Text = "ScreenRule capture fixture", BackColor = Color.MediumSeaGreen, Width = 370, Height = 230 })
            {
                target.Shown += (sender, e) =>
                {
                    var timer = new Timer { Interval = 400 };
                    timer.Tick += (sender2, e2) =>
                    {
                        timer.Stop();
                        try { using (var frame = Desktop.Capture(target.Handle)) frame.Save(args[1]); }
                        catch (Exception error) { Console.WriteLine(error.Message); }
                        target.Close();
                    };
                    timer.Start();
                };
                Application.Run(target);
                return System.IO.File.Exists(args[1]) ? 0 : 1;
            }
        }
        using (var template = new Bitmap(args[0]))
        using (var matcher = new TemplateMatcher(template, true))
            for (int i = 1; i < args.Length; i++)
                using (var frame = new Bitmap(args[i]))
                {
                    var timer = Stopwatch.StartNew();
                    var result = matcher.Find(frame, new Rectangle(Point.Empty, frame.Size), () => false);
                    Console.WriteLine(String.Format(CultureInfo.InvariantCulture, "{0} | {1:F2} | {2:F2} | {3} | {4} | {5} ms",
                        System.IO.Path.GetFileName(args[i]), result.Score, result.Scale, result.Bounds.X, result.Bounds.Y, timer.ElapsedMilliseconds));
                }
        return 0;
    }
}
