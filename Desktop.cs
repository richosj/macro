using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

internal static class Desktop
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    private delegate bool WindowCallback(IntPtr window, IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, IntPtr data);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr window, out Rect bounds);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr window, ref Point point);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, uint flag);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr window, int command);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr window, StringBuilder title, int size);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);

    internal sealed class Target
    {
        public IntPtr Handle;
        public string Title;
        public override string ToString() { return Title; }
    }

    public static List<Target> Windows(IntPtr exclude)
    {
        var windows = new List<Target>();
        EnumWindows((handle, data) =>
        {
            if (handle == exclude || !IsWindowVisible(handle)) return true;
            int cloaked;
            if (DwmGetWindowAttribute(handle, 14, out cloaked, 4) == 0 && cloaked != 0) return true;
            var text = new StringBuilder(1024);
            if (GetWindowText(handle, text, text.Capacity) > 0)
                windows.Add(new Target { Handle = handle, Title = text.ToString() });
            return true;
        }, IntPtr.Zero);
        return windows;
    }

    public static bool StopPressed { get { return (GetAsyncKeyState(0x77) & 0x8000) != 0; } }

    public static void Activate(IntPtr window)
    {
        if (IsIconic(window)) ShowWindowAsync(window, 9);
        SetForegroundWindow(window);
    }

    public static Bitmap Capture(IntPtr window)
    {
        Rect client;
        Point origin = Point.Empty;
        if (window == IntPtr.Zero || !IsWindowVisible(window) || IsIconic(window) ||
            !GetClientRect(window, out client) || !ClientToScreen(window, ref origin))
            throw new InvalidOperationException("대상 창을 복원하거나 다시 선택하세요.");
        if (GetForegroundWindow() != window)
            throw new InvalidOperationException("대상 창을 맨 앞으로 가져오면 감지를 재개합니다.");

        var bounds = new Rectangle(origin.X, origin.Y, client.Right, client.Bottom);
        if (bounds.Width < 12 || bounds.Height < 12 || !SystemInformation.VirtualScreen.Contains(bounds))
            throw new InvalidOperationException("대상 창 전체가 화면 안에 보이도록 이동하세요.");
        for (int row = 1; row <= 3; row++)
        for (int column = 1; column <= 3; column++)
        {
            var point = new Point(bounds.X + bounds.Width * column / 4, bounds.Y + bounds.Height * row / 4);
            if (GetAncestor(WindowFromPoint(point), 2) != window)
                throw new InvalidOperationException("대상 창을 가린 창을 치우면 감지를 재개합니다.");
        }
        var bitmap = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
        try
        {
            using (var graphics = Graphics.FromImage(bitmap))
                graphics.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size, CopyPixelOperation.SourceCopy);
            if (GetForegroundWindow() != window)
                throw new InvalidOperationException("캡처 중 창이 전환됐습니다. 다시 시도하세요.");
            return bitmap;
        }
        catch { bitmap.Dispose(); throw; }
    }
}
