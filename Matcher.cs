using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

public sealed class MatchResult
{
    public Rectangle Bounds;
    public double Score = -1;
    public double Scale;
}

public sealed class TemplateMatcher : IDisposable
{
    internal sealed class Pixels
    {
        public readonly int Width, Height;
        public readonly byte[] Data;

        public Pixels(Bitmap bitmap)
        {
            Width = bitmap.Width;
            Height = bitmap.Height;
            var bits = bitmap.LockBits(new Rectangle(0, 0, Width, Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                Data = new byte[Width * Height * 4];
                for (int y = 0; y < Height; y++)
                    Marshal.Copy(IntPtr.Add(bits.Scan0, y * bits.Stride), Data, y * Width * 4, Width * 4);
            }
            finally { bitmap.UnlockBits(bits); }
        }
    }

    private sealed class Sample
    {
        public int X, Y, Offset;
        public int Contrast;
    }

    private sealed class Pattern
    {
        public double Scale;
        public Pixels Image;
        public Sample[] Coarse, Fine;
    }

    private readonly List<Pattern> patterns = new List<Pattern>();

    public TemplateMatcher(Bitmap template, bool multiscale)
    {
        if (template.Width < 12 || template.Height < 12 || template.Width > 1000 || template.Height > 700)
            throw new ArgumentException("기준 이미지 크기는 최소 12×12, 최대 1000×700입니다.");
        double[] scales = multiscale ? new[] { 1.0, .9, 1.10, .8, 1.25, .75, 1.50 } : new[] { 1.0 };
        foreach (double scale in scales)
        {
            int width = (int)Math.Round(template.Width * scale), height = (int)Math.Round(template.Height * scale);
            using (var resized = new Bitmap(width, height, PixelFormat.Format32bppArgb))
            using (var graphics = Graphics.FromImage(resized))
            {
                graphics.Clear(Color.White);
                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                graphics.DrawImage(template, new Rectangle(0, 0, width, height), new Rectangle(0, 0, template.Width, template.Height), GraphicsUnit.Pixel);
                var pixels = new Pixels(resized);
                patterns.Add(new Pattern { Scale = scale, Image = pixels, Coarse = MakeSamples(pixels, 4), Fine = MakeSamples(pixels, 12) });
            }
        }
        var samples = patterns[0].Fine;
        int maximumContrast = 0;
        foreach (var sample in samples) maximumContrast = Math.Max(maximumContrast, sample.Contrast);
        if (maximumContrast < 24)
            throw new ArgumentException("이미지에 뚜렷한 색상 차이가 없습니다. 로고나 테두리를 포함해 다시 지정하세요.");
    }

    private static int Distance(byte[] left, int a, byte[] right, int b)
    {
        return Math.Abs(left[a] - right[b]) + Math.Abs(left[a + 1] - right[b + 1]) + Math.Abs(left[a + 2] - right[b + 2]);
    }

    private static Sample[] MakeSamples(Pixels pixels, int grid)
    {
        var data = pixels.Data;
        int red = 0, green = 0, blue = 0;
        for (int i = 0; i < data.Length; i += 4)
        {
            blue += data[i];
            green += data[i + 1];
            red += data[i + 2];
        }
        int count = data.Length / 4;
        red /= count; green /= count; blue /= count;
        var samples = new List<Sample>();
        grid = Math.Min(grid, Math.Min(pixels.Width, pixels.Height));
        for (int row = 0; row < grid; row++)
        for (int column = 0; column < grid; column++)
        {
            int x0 = column * pixels.Width / grid, x1 = (column + 1) * pixels.Width / grid;
            int y0 = row * pixels.Height / grid, y1 = (row + 1) * pixels.Height / grid;
            var best = new Sample { Contrast = -1 };
            for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
            {
                int offset = (y * pixels.Width + x) * 4;
                int contrast = Math.Abs(data[offset] - blue) + Math.Abs(data[offset + 1] - green) + Math.Abs(data[offset + 2] - red);
                if (contrast > best.Contrast)
                    best = new Sample { X = x, Y = y, Offset = offset, Contrast = contrast };
            }
            samples.Add(best);
        }
        samples.Sort((a, b) => b.Contrast.CompareTo(a.Contrast));
        return samples.ToArray();
    }

    public MatchResult Find(Bitmap frame, Rectangle region, Func<bool> canceled)
    {
        return Find(new Pixels(frame), region, canceled);
    }

    internal MatchResult Find(Pixels image, Rectangle region, Func<bool> canceled)
    {
        region.Intersect(new Rectangle(0, 0, image.Width, image.Height));
        var best = new MatchResult();
        foreach (var pattern in patterns)
        {
            var target = pattern.Image;
            if (target.Width > region.Width || target.Height > region.Height) continue;
            int cutoff = pattern.Fine.Length * 765 + 1;
            int bestX = 0, bestY = 0;
            bool found = false;
            for (int y = region.Top; y <= region.Bottom - target.Height; y++)
            {
                if (canceled()) return best;
                for (int x = region.Left; x <= region.Right - target.Width; x++)
                {
                    int begin = (y * image.Width + x) * 4;
                    // A low coarse score prunes weak candidates once a plausible hit exists.
                    int coarse = 0;
                    foreach (var sample in pattern.Coarse)
                        coarse += Distance(image.Data, begin + (sample.Y * image.Width + sample.X) * 4, target.Data, sample.Offset);
                    if (found && coarse * pattern.Fine.Length > (cutoff + pattern.Fine.Length * 60) * pattern.Coarse.Length)
                        continue;
                    int error = 0;
                    foreach (var sample in pattern.Fine)
                    {
                        error += Distance(image.Data, begin + (sample.Y * image.Width + sample.X) * 4, target.Data, sample.Offset);
                        if (error >= cutoff) break;
                    }
                    if (error >= cutoff) continue;
                    cutoff = error; bestX = x; bestY = y; found = true;
                    if (error == 0) break;
                }
                if (found && cutoff == 0) break;
            }
            if (!found) continue;
            var bounds = new Rectangle(bestX, bestY, target.Width, target.Height);
            double score = 100 * (1 - (double)cutoff / (pattern.Fine.Length * 765));
            // Include all pixels when reporting confidence for the strongest candidate.
            long fullError = 0;
            for (int y = 0; y < target.Height; y++)
            for (int x = 0; x < target.Width; x++)
                fullError += Distance(image.Data, ((bestY + y) * image.Width + bestX + x) * 4, target.Data, (y * target.Width + x) * 4);
            score = Math.Min(score, 100 * (1 - (double)fullError / (target.Width * target.Height * 765)));
            if (score > best.Score) best = new MatchResult { Bounds = bounds, Scale = pattern.Scale, Score = score };
            if (best.Score >= 99.995) break;
        }
        return best;
    }

    public void Dispose() { patterns.Clear(); }
}
