using System;
using System.Drawing;
using System.Windows.Forms;

internal sealed class Preview : Control
{
    private Bitmap frame;
    private Point? start;
    private Rectangle selection;
    public Rectangle SearchBounds, HitBounds;
    public bool RegionMode;
    public bool SelectionAllowed = true;
    public bool PointMode;
    public Size MinimumSelection = new Size(12, 12);
    public bool Detected;
    public string EmptyMessage = "대상 창을 선택하고 ‘화면 캡처’를 누르세요.";
    public event Action<Rectangle> AreaSelected;
    public event Action<Point> PointSelected;
    public Bitmap Frame { get { return frame; } }

    public Preview()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = Color.FromArgb(24, 33, 43);
        Cursor = Cursors.Cross;
    }

    public void UpdateFrame(Bitmap next)
    {
        if (frame != null) frame.Dispose();
        frame = next;
        Invalidate();
    }

    private Rectangle View()
    {
        if (frame == null || Width < 1 || Height < 1) return Rectangle.Empty;
        double scale = Math.Min((double)Width / frame.Width, (double)Height / frame.Height);
        int w = Math.Max(1, (int)(frame.Width * scale)), h = Math.Max(1, (int)(frame.Height * scale));
        return new Rectangle((Width - w) / 2, (Height - h) / 2, w, h);
    }

    private Rectangle ToView(Rectangle rect, Rectangle view)
    {
        return new Rectangle(view.X + rect.X * view.Width / frame.Width, view.Y + rect.Y * view.Height / frame.Height,
            rect.Width * view.Width / frame.Width, rect.Height * view.Height / frame.Height);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var view = View();
        if (frame == null)
        {
            TextRenderer.DrawText(e.Graphics, EmptyMessage, Font, ClientRectangle,
                Color.WhiteSmoke, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        e.Graphics.DrawImage(frame, view);
        using (var region = new Pen(Color.DeepSkyBlue, 2))
        using (var hit = new Pen(Detected ? Color.LimeGreen : Color.Orange, 2))
        using (var drag = new Pen(RegionMode ? Color.DeepSkyBlue : Color.White, 2))
        {
            if (!SearchBounds.IsEmpty) e.Graphics.DrawRectangle(region, ToView(SearchBounds, view));
            if (Detected && !HitBounds.IsEmpty) e.Graphics.DrawRectangle(hit, ToView(HitBounds, view));
            if (!selection.IsEmpty) e.Graphics.DrawRectangle(drag, selection);
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        var view = View();
        if (!SelectionAllowed || e.Button != MouseButtons.Left || !view.Contains(e.Location)) return;
        if (PointMode)
        {
            if (PointSelected != null) PointSelected(new Point((e.X - view.X) * frame.Width / view.Width,
                (e.Y - view.Y) * frame.Height / view.Height));
            return;
        }
        start = e.Location;
        Capture = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!start.HasValue) return;
        var v = View();
        int x = Math.Max(v.Left, Math.Min(v.Right, e.X)), y = Math.Max(v.Top, Math.Min(v.Bottom, e.Y));
        selection = Rectangle.FromLTRB(Math.Min(start.Value.X, x), Math.Min(start.Value.Y, y), Math.Max(start.Value.X, x), Math.Max(start.Value.Y, y));
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (!start.HasValue) return;
        OnMouseMove(e);
        var v = View();
        var imageRect = Rectangle.FromLTRB((selection.Left - v.Left) * frame.Width / v.Width,
            (selection.Top - v.Top) * frame.Height / v.Height, (selection.Right - v.Left) * frame.Width / v.Width,
            (selection.Bottom - v.Top) * frame.Height / v.Height);
        start = null;
        selection = Rectangle.Empty;
        Capture = false;
        Invalidate();
        if (imageRect.Width >= MinimumSelection.Width && imageRect.Height >= MinimumSelection.Height && AreaSelected != null)
            AreaSelected(imageRect);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && frame != null) frame.Dispose();
        base.Dispose(disposing);
    }
}
