using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;

internal static class MeasureMatcher
{
    private static int Main(string[] args)
    {
        const int passes = 3;
        bool multiscale = args.Length == 0;
        using (var frame = new Bitmap(1280, 720, PixelFormat.Format32bppArgb))
        {
            var matchers = new TemplateMatcher[5];
            using (var g = Graphics.FromImage(frame)) g.Clear(Color.FromArgb(18, 28, 36));
            for (int i = 0; i < matchers.Length; i++)
            {
                using (var png = new Bitmap(55, 33, PixelFormat.Format32bppArgb))
                {
                    using (var g = Graphics.FromImage(png))
                    {
                        g.Clear(Color.FromArgb(18, 28, 36));
                        var colors = new[] { Brushes.Gold, Brushes.Cyan, Brushes.Violet, Brushes.Tomato, Brushes.GreenYellow };
                        g.FillEllipse(colors[i], 3 + i * 2, 3, 50 - i * 4, 26);
                        g.FillRectangle(Brushes.Crimson, 12, 14 + i, 9, 9);
                    }
                    if (i == 0)
                        using (var g = Graphics.FromImage(frame)) g.DrawImageUnscaled(png, 862, 505);
                    matchers[i] = new TemplateMatcher(png, multiscale);
                }
            }
            double total = 0;
            string detections = "";
            var watch = Stopwatch.StartNew();
            for (int pass = 0; pass < passes; pass++)
            {
#if REUSE
                var source = new TemplateMatcher.Pixels(frame);
#endif
                foreach (var matcher in matchers)
                {
#if REUSE
                    var result = matcher.Find(source, new Rectangle(Point.Empty, frame.Size), () => false);
#else
                    var result = matcher.Find(frame, new Rectangle(Point.Empty, frame.Size), () => false);
#endif
                    total += result.Score;
                    if (pass == 0) detections += result.Score >= 92 ? "1" : "0";
                }
            }
            foreach (var matcher in matchers) matcher.Dispose();
            Console.WriteLine("milliseconds={0} score_sum={1:F8} detections={2}", watch.ElapsedMilliseconds, total, detections);
        }
        return 0;
    }
}
