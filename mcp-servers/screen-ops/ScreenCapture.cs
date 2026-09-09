using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace ScreenOpsServer;

/// <summary>
/// 屏幕截图工具 -- 使用 Win32 API + System.Drawing 捕获全屏或指定窗口客户区。
/// DPI 感知由 Program.cs 设置为 per-monitor V2，所有坐标均为物理像素。
/// </summary>
internal static class ScreenCapture
{
    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr hWnd, IntPtr hdcBlt, int nFlags);

    private const int PW_RENDERFULLCONTENT = 0x00000002;

    [StructLayout(LayoutKind.Sequential)]
    internal struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct POINT
    {
        public int X;
        public int Y;
    }

    private const int SM_XVIRTUALSCREEN = 76;
    private const int SM_YVIRTUALSCREEN = 77;
    private const int SM_CXVIRTUALSCREEN = 78;
    private const int SM_CYVIRTUALSCREEN = 79;

    /// <summary>
    /// 捕获整个虚拟屏幕（所有显示器）为 PNG 字节数组。
    /// </summary>
    public static byte[] CaptureScreen()
    {
        var x = GetSystemMetrics(SM_XVIRTUALSCREEN);
        var y = GetSystemMetrics(SM_YVIRTUALSCREEN);
        var width = GetSystemMetrics(SM_CXVIRTUALSCREEN);
        var height = GetSystemMetrics(SM_CYVIRTUALSCREEN);

        if (width <= 0 || height <= 0)
        {
            width = GetSystemMetrics(0);  // SM_CXSCREEN
            height = GetSystemMetrics(1); // SM_CYSCREEN
            x = 0;
            y = 0;
        }

        using var bitmap = new Bitmap(width, height);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.CopyFromScreen(x, y, 0, 0, new Size(width, height));

        using var ms = new MemoryStream();
        bitmap.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }

    /// <summary>
    /// 截取指定窗口的客户区（不含标题栏）。
    /// 策略：CopyFromScreen 优先（内容可靠），黑屏/失败时降级 PrintWindow（不需可见）。
    /// DPI 感知已设置，所有坐标为物理像素。
    /// </summary>
    public static byte[]? CaptureWindowClientArea(IntPtr hwnd)
    {
        if (!GetClientRect(hwnd, out var clientRect))
            return null;

        var clientWidth = clientRect.Right - clientRect.Left;
        var clientHeight = clientRect.Bottom - clientRect.Top;

        if (clientWidth <= 0 || clientHeight <= 0)
            return null;

        // 客户区左上角的屏幕坐标（物理像素）
        var clientOrigin = new POINT { X = 0, Y = 0 };
        ClientToScreen(hwnd, ref clientOrigin);

        // 方案1：CopyFromScreen -- 直接截取客户区在屏幕上的区域
        // 内容最可靠（Chrome/Edge 等 DWM 渲染窗口也能截到真实内容）
        // 要求窗口可见（不被完全遮挡），但不需要在前台
        var screenResult = TryCopyFromScreen(clientOrigin.X, clientOrigin.Y, clientWidth, clientHeight);
        if (screenResult is not null && !IsBlankImage(screenResult))
            return screenResult;

        // 方案2：PrintWindow -- 系统级截图，窗口不需要可见
        // 对传统 Win32 应用有效，Chrome 等可能返回黑屏
        var printResult = TryPrintWindow(hwnd, clientWidth, clientHeight, clientOrigin);
        if (printResult is not null && !IsBlankImage(printResult))
            return printResult;

        // 方案3：返回任意非 null 结果（总比 null 好）
        return screenResult ?? printResult;
    }

    /// <summary>
    /// CopyFromScreen 截取指定屏幕坐标区域。
    /// </summary>
    private static byte[]? TryCopyFromScreen(int screenX, int screenY, int width, int height)
    {
        if (width <= 0 || height <= 0)
            return null;

        try
        {
            using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            using var graphics = Graphics.FromImage(bitmap);
            graphics.CopyFromScreen(screenX, screenY, 0, 0, new Size(width, height), CopyPixelOperation.SourceCopy);

            using var ms = new MemoryStream();
            bitmap.Save(ms, ImageFormat.Png);
            return ms.ToArray();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// PrintWindow 截取窗口全图，裁剪到客户区。
    /// </summary>
    private static byte[]? TryPrintWindow(IntPtr hwnd, int clientWidth, int clientHeight, POINT clientOrigin)
    {
        if (!GetWindowRect(hwnd, out var windowRect))
            return null;

        var windowWidth = windowRect.Right - windowRect.Left;
        var windowHeight = windowRect.Bottom - windowRect.Top;

        if (windowWidth <= 0 || windowHeight <= 0)
            return null;

        try
        {
            using var fullBitmap = new Bitmap(windowWidth, windowHeight, PixelFormat.Format32bppArgb);
            using (var graphics = Graphics.FromImage(fullBitmap))
            {
                var hdc = graphics.GetHdc();
                try
                {
                    PrintWindow(hwnd, hdc, PW_RENDERFULLCONTENT);
                }
                finally
                {
                    graphics.ReleaseHdc(hdc);
                }
            }

            // 客户区在窗口 bitmap 中的偏移
            var offsetX = clientOrigin.X - windowRect.Left;
            var offsetY = clientOrigin.Y - windowRect.Top;

            var cropX = Math.Max(0, Math.Min(offsetX, windowWidth - 1));
            var cropY = Math.Max(0, Math.Min(offsetY, windowHeight - 1));
            var cropW = Math.Min(clientWidth, windowWidth - cropX);
            var cropH = Math.Min(clientHeight, windowHeight - cropY);

            if (cropW <= 0 || cropH <= 0)
                return null;

            using var clientBitmap = new Bitmap(cropW, cropH, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(clientBitmap))
            {
                g.DrawImage(fullBitmap, new Rectangle(0, 0, cropW, cropH),
                    new Rectangle(cropX, cropY, cropW, cropH), GraphicsUnit.Pixel);
            }

            using var ms = new MemoryStream();
            clientBitmap.Save(ms, ImageFormat.Png);
            return ms.ToArray();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 检测图片是否为全黑或全透明（PrintWindow 对某些窗口返回黑屏/空图）。
    /// 采样网格像素点判断。
    /// </summary>
    private static bool IsBlankImage(byte[] pngBytes)
    {
        try
        {
            using var ms = new MemoryStream(pngBytes);
            using var bitmap = new Bitmap(ms);

            var stepX = Math.Max(1, bitmap.Width / 20);
            var stepY = Math.Max(1, bitmap.Height / 20);
            var sampleCount = 0;
            var blankCount = 0;

            for (var x = 0; x < bitmap.Width; x += stepX)
            {
                for (var y = 0; y < bitmap.Height; y += stepY)
                {
                    var pixel = bitmap.GetPixel(x, y);
                    sampleCount++;
                    // 黑色（RGB < 5）或全透明（A < 5）算空白
                    if (pixel.A < 5 || (pixel.R + pixel.G + pixel.B) / 3 < 5)
                        blankCount++;
                }
            }

            // 95% 以上采样点为空白 -> 判定无效
            return sampleCount > 0 && blankCount * 100 / sampleCount >= 95;
        }
        catch
        {
            return false;
        }
    }
}
