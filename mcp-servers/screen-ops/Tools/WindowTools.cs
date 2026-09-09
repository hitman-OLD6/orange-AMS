using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using ModelContextProtocol.Server;

namespace ScreenOpsServer.Tools;

/// <summary>
/// 窗口管理 MCP 工具集 -- list_windows/focus_window/release_focus/screenshot_window/query_client_rect/window_click/window_scroll。
/// 截图用 PrintWindow（系统级，不需要前台），输入用 PostMessage（窗口级，不需要前台）+ SetForegroundWindow 降级。
/// </summary>
[McpServerToolType]
public static class WindowTools
{
    // ═══════════════════════════════════════════
    //  P/Invoke 声明
    // ═══════════════════════════════════════════

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, System.Text.StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    private const int SW_RESTORE = 9;

    // PostMessage for window-level input
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, IntPtr lpParameter);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern short VkKeyScan(char ch);

    // Window messages
    private const uint WM_LBUTTONDOWN = 0x0201;
    private const uint WM_LBUTTONUP = 0x0202;
    private const uint WM_RBUTTONDOWN = 0x0204;
    private const uint WM_RBUTTONUP = 0x0205;
    private const uint WM_MBUTTONDOWN = 0x0207;
    private const uint WM_MBUTTONUP = 0x0208;
    private const uint WM_MOUSEWHEEL = 0x020A;
    private const uint WM_MOUSEHWHEEL = 0x020E;
    private const uint WM_KEYDOWN = 0x0100;
    private const uint WM_KEYUP = 0x0101;
    private const uint WM_CHAR = 0x0102;

    private const uint MK_LBUTTON = 0x0001;
    private const uint MK_RBUTTON = 0x0002;
    private const uint MK_MBUTTON = 0x0010;
    private const uint WHEEL_DELTA = 120;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    // ═══════════════════════════════════════════
    //  工具方法
    // ═══════════════════════════════════════════

    [McpServerTool, Description("列出所有可见顶层窗口，返回窗口句柄、标题、进程名")]
    public static string List_windows()
    {
        try
        {
            var windows = new List<object>();
            EnumWindows((hWnd, _) =>
            {
                if (!IsWindowVisible(hWnd))
                    return true;

                var title = GetWindowTitle(hWnd);
                if (string.IsNullOrEmpty(title))
                    return true;

                GetWindowThreadProcessId(hWnd, out var pid);
                string processName;
                try
                {
                    processName = Process.GetProcessById((int)pid).ProcessName;
                }
                catch
                {
                    processName = "unknown";
                }

                windows.Add(new
                {
                    windowId = hWnd.ToInt64(),
                    title,
                    processName
                });
                return true;
            }, IntPtr.Zero);

            return JsonSerializer.Serialize(new { success = true, windows });
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { success = false, error = ex.Message });
        }
    }

    [McpServerTool, Description("聚焦指定窗口 -- 仅选择目标窗口（存储句柄），不强制前置。截图和输入操作不需要窗口在前台。")]
    public static string Focus_window(
        [Description("窗口句柄 ID（来自 list_windows）")] long windowId)
    {
        try
        {
            var hwnd = new IntPtr(windowId);

            // 最小化状态下先恢复（否则 PrintWindow 截不到）
            ShowWindow(hwnd, SW_RESTORE);
            Thread.Sleep(50);

            // 尝试前台化但不依赖成功 -- 截图和输入都不需要前台
            TrySetForeground(hwnd);

            return JsonSerializer.Serialize(new { success = true, windowId });
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { success = false, error = ex.Message });
        }
    }

    [McpServerTool, Description("释放窗口聚焦（停止实时截图循环）")]
    public static string Release_focus()
    {
        return JsonSerializer.Serialize(new { success = true });
    }

    [McpServerTool, Description("使用 PrintWindow 系统级截取指定窗口的客户区（不含标题栏），返回 PNG base64。不需要窗口在前台。")]
    public static string Screenshot_window(
        [Description("窗口句柄 ID")] long windowId)
    {
        try
        {
            var hwnd = new IntPtr(windowId);
            var pngBytes = ScreenCapture.CaptureWindowClientArea(hwnd);

            if (pngBytes is null || pngBytes.Length == 0)
                return JsonSerializer.Serialize(new { success = false, error = "窗口截图失败，可能窗口已最小化" });

            var base64 = Convert.ToBase64String(pngBytes);
            return JsonSerializer.Serialize(new
            {
                success = true,
                imageBase64 = base64,
                mimeType = "image/png",
                sizeBytes = pngBytes.Length
            });
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { success = false, error = ex.Message });
        }
    }

    [McpServerTool, Description("查询指定窗口客户区（不含标题栏）的宽度和高度。坐标 0-1000 映射到此区域。")]
    public static string Query_client_rect(
        [Description("窗口句柄 ID")] long windowId)
    {
        try
        {
            var hwnd = new IntPtr(windowId);

            if (!GetClientRect(hwnd, out var rect))
                return JsonSerializer.Serialize(new { success = false, error = "GetClientRect 失败" });

            var width = rect.Right - rect.Left;
            var height = rect.Bottom - rect.Top;

            return JsonSerializer.Serialize(new
            {
                success = true,
                width,
                height
            });
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { success = false, error = ex.Message });
        }
    }

    [McpServerTool, Description("窗口级鼠标点击 -- 优先 PostMessage（不需要前台），降级 SetForegroundWindow+SendInput。坐标为客户区相对像素（0-1000 归一化换算后）。")]
    public static string Window_click(
        [Description("窗口句柄 ID")] long windowId,
        [Description("客户区 X 坐标（像素）")] int x,
        [Description("客户区 Y 坐标（像素）")] int y,
        [Description("鼠标按钮: left/right/middle（默认 left）")] string? button = null,
        [Description("修饰符列表: ctrl/shift/alt/win")] string[]? modifiers = null)
    {
        try
        {
            var hwnd = new IntPtr(windowId);
            var btn = (button ?? "left").ToLowerInvariant();
            var lParam = (IntPtr)((y << 16) | (x & 0xFFFF));

            var (downMsg, upMsg, mkFlag) = btn switch
            {
                "right" => (WM_RBUTTONDOWN, WM_RBUTTONUP, MK_RBUTTON),
                "middle" => (WM_MBUTTONDOWN, WM_MBUTTONUP, MK_MBUTTON),
                _ => (WM_LBUTTONDOWN, WM_LBUTTONUP, MK_LBUTTON),
            };

            // 发送修饰符按下
            SendModifiers(modifiers, hwnd, down: true);

            // 尝试 PostMessage
            var posted = PostMessage(hwnd, downMsg, (IntPtr)mkFlag, lParam);
            Thread.Sleep(10);
            PostMessage(hwnd, upMsg, IntPtr.Zero, lParam);

            // 如果 PostMessage 失败，降级到 SendInput（需要前台）
            if (!posted)
            {
                ForceForegroundAndClick(hwnd, x, y, btn, modifiers);
            }

            Thread.Sleep(50);

            // 发送修饰符释放
            SendModifiers(modifiers, hwnd, down: false);

            return JsonSerializer.Serialize(new { success = true, action = "window_click", x, y, button = btn });
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { success = false, error = ex.Message });
        }
    }

    [McpServerTool, Description("窗口级鼠标滚动 -- PostMessage WM_MOUSEWHEEL。坐标为客户区相对像素。")]
    public static string Window_scroll(
        [Description("窗口句柄 ID")] long windowId,
        [Description("客户区 X 坐标（像素）")] int x,
        [Description("客户区 Y 坐标（像素）")] int y,
        [Description("滚动方向: up/down/left/right")] string direction,
        [Description("滚动量（行数，默认 3）")] int amount = 3)
    {
        try
        {
            var hwnd = new IntPtr(windowId);
            var delta = (uint)(amount * WHEEL_DELTA);
            var lParam = (IntPtr)((y << 16) | (x & 0xFFFF));

            switch (direction.ToLowerInvariant())
            {
                case "up":
                    PostMessage(hwnd, WM_MOUSEWHEEL, (IntPtr)((delta << 16)), lParam);
                    break;
                case "down":
                    PostMessage(hwnd, WM_MOUSEWHEEL, (IntPtr)(((uint)(-(int)delta)) << 16), lParam);
                    break;
                case "right":
                    PostMessage(hwnd, WM_MOUSEHWHEEL, (IntPtr)(delta << 16), lParam);
                    break;
                case "left":
                    PostMessage(hwnd, WM_MOUSEHWHEEL, (IntPtr)(((uint)(-(int)delta)) << 16), lParam);
                    break;
            }

            Thread.Sleep(50);
            return JsonSerializer.Serialize(new { success = true, action = "window_scroll", x, y, direction, amount });
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { success = false, error = ex.Message });
        }
    }

    [McpServerTool, Description("窗口级双击 -- 两次 PostMessage click。坐标为客户区相对像素。")]
    public static string Window_double_click(
        [Description("窗口句柄 ID")] long windowId,
        [Description("客户区 X 坐标（像素）")] int x,
        [Description("客户区 Y 坐标（像素）")] int y)
    {
        try
        {
            var hwnd = new IntPtr(windowId);
            var lParam = (IntPtr)((y << 16) | (x & 0xFFFF));

            PostMessage(hwnd, WM_LBUTTONDOWN, (IntPtr)MK_LBUTTON, lParam);
            Thread.Sleep(10);
            PostMessage(hwnd, WM_LBUTTONUP, IntPtr.Zero, lParam);
            Thread.Sleep(50);
            PostMessage(hwnd, WM_LBUTTONDOWN, (IntPtr)MK_LBUTTON, lParam);
            Thread.Sleep(10);
            PostMessage(hwnd, WM_LBUTTONUP, IntPtr.Zero, lParam);
            Thread.Sleep(50);

            return JsonSerializer.Serialize(new { success = true, action = "window_double_click", x, y });
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { success = false, error = ex.Message });
        }
    }

    [McpServerTool, Description("窗口级拖动 -- PostMessage 按下->移动->释放。坐标为客户区相对像素。")]
    public static async Task<string> Window_drag(
        [Description("窗口句柄 ID")] long windowId,
        [Description("起点 X 坐标（像素）")] int fromX,
        [Description("起点 Y 坐标（像素）")] int fromY,
        [Description("终点 X 坐标（像素）")] int toX,
        [Description("终点 Y 坐标（像素）")] int toY)
    {
        try
        {
            var hwnd = new IntPtr(windowId);

            var fromLParam = (IntPtr)((fromY << 16) | (fromX & 0xFFFF));
            PostMessage(hwnd, WM_LBUTTONDOWN, (IntPtr)MK_LBUTTON, fromLParam);
            Thread.Sleep(50);

            // 平滑移动
            const int steps = 10;
            for (var i = 1; i <= steps; i++)
            {
                var x = fromX + (toX - fromX) * i / steps;
                var y = fromY + (toY - fromY) * i / steps;
                var moveLParam = (IntPtr)((y << 16) | (x & 0xFFFF));
                PostMessage(hwnd, 0x0200, (IntPtr)MK_LBUTTON, moveLParam); // WM_MOUSEMOVE
                await Task.Delay(20);
            }

            Thread.Sleep(50);
            var toLParam = (IntPtr)((toY << 16) | (toX & 0xFFFF));
            PostMessage(hwnd, WM_LBUTTONUP, IntPtr.Zero, toLParam);
            Thread.Sleep(50);

            return JsonSerializer.Serialize(new { success = true, action = "window_drag", fromX, fromY, toX, toY });
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { success = false, error = ex.Message });
        }
    }

    [McpServerTool, Description("窗口级长按 -- PostMessage 按下->等待->释放。坐标为客户区相对像素。")]
    public static async Task<string> Window_long_press(
        [Description("窗口句柄 ID")] long windowId,
        [Description("客户区 X 坐标（像素）")] int x,
        [Description("客户区 Y 坐标（像素）")] int y,
        [Description("按住时长（毫秒）")] int duration)
    {
        try
        {
            var hwnd = new IntPtr(windowId);
            var lParam = (IntPtr)((y << 16) | (x & 0xFFFF));

            PostMessage(hwnd, WM_LBUTTONDOWN, (IntPtr)MK_LBUTTON, lParam);
            await Task.Delay(duration);
            PostMessage(hwnd, WM_LBUTTONUP, IntPtr.Zero, lParam);
            Thread.Sleep(50);

            return JsonSerializer.Serialize(new { success = true, action = "window_long_press", x, y, duration });
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { success = false, error = ex.Message });
        }
    }

    [McpServerTool, Description("窗口级文本输入 -- PostMessage WM_CHAR 逐字符发送。")]
    public static string Window_type_text(
        [Description("窗口句柄 ID")] long windowId,
        [Description("要输入的文本")] string text)
    {
        try
        {
            var hwnd = new IntPtr(windowId);

            foreach (var c in text)
            {
                PostMessage(hwnd, WM_CHAR, (IntPtr)c, IntPtr.Zero);
                Thread.Sleep(5);
            }

            Thread.Sleep(50);
            return JsonSerializer.Serialize(new { success = true, action = "window_type_text", length = text.Length });
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { success = false, error = ex.Message });
        }
    }

    [McpServerTool, Description("窗口级按键 -- PostMessage WM_KEYDOWN/UP。支持键名和单字符。")]
    public static string Window_key_press(
        [Description("窗口句柄 ID")] long windowId,
        [Description("键名（enter/tab/esc/f1.../a/1...）或单字符")] string key,
        [Description("修饰符列表: ctrl/shift/alt/win")] string[]? modifiers = null)
    {
        try
        {
            var hwnd = new IntPtr(windowId);
            var vk = InputSimulator.ParseVirtualKeyPublic(key);

            // 修饰符按下
            SendModifiers(modifiers, hwnd, down: true);

            PostMessage(hwnd, WM_KEYDOWN, (IntPtr)vk, IntPtr.Zero);
            Thread.Sleep(10);
            PostMessage(hwnd, WM_KEYUP, (IntPtr)vk, IntPtr.Zero);

            // 修饰符释放
            SendModifiers(modifiers, hwnd, down: false);

            Thread.Sleep(50);
            return JsonSerializer.Serialize(new { success = true, action = "window_key_press", key, modifiers });
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { success = false, error = ex.Message });
        }
    }

    // ═══════════════════════════════════════════
    //  辅助方法
    // ═══════════════════════════════════════════

    private static string GetWindowTitle(IntPtr hWnd)
    {
        var length = GetWindowTextLength(hWnd);
        if (length <= 0)
            return "";
        var sb = new System.Text.StringBuilder(length + 1);
        GetWindowText(hWnd, sb, sb.Capacity);
        return sb.ToString();
    }

    /// <summary>尝试前台化窗口（带 AttachThreadInput 技巧），不保证成功。</summary>
    private static void TrySetForeground(IntPtr hwnd)
    {
        var foreground = GetForegroundWindow();
        if (foreground == hwnd)
            return;

        var foregroundThreadId = GetWindowThreadProcessId(foreground, IntPtr.Zero);
        var currentThreadId = GetCurrentThreadId();

        // AttachThreadInput 技巧：绕过 SetForegroundWindow 限制
        if (foregroundThreadId != currentThreadId)
        {
            AttachThreadInput(foregroundThreadId, currentThreadId, true);
            try
            {
                SetForegroundWindow(hwnd);
                BringWindowToTop(hwnd);
            }
            finally
            {
                AttachThreadInput(foregroundThreadId, currentThreadId, false);
            }
        }
        else
        {
            SetForegroundWindow(hwnd);
        }
    }

    /// <summary>强制前台化 + SendInput 点击（降级方案）。</summary>
    private static void ForceForegroundAndClick(IntPtr hwnd, int clientX, int clientY, string button, string[]? modifiers)
    {
        TrySetForeground(hwnd);
        Thread.Sleep(100);

        // 客户区坐标 -> 屏幕坐标
        var point = new POINT { X = clientX, Y = clientY };
        ClientToScreen(hwnd, ref point);

        // 用 InputSimulator 发送屏幕级点击
        InputSimulator.Click(point.X, point.Y, button, modifiers);
    }

    /// <summary>发送修饰键（PostMessage WM_KEYDOWN/UP）。</summary>
    private static void SendModifiers(string[]? modifiers, IntPtr hwnd, bool down)
    {
        if (modifiers is null) return;

        var modKeys = new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase)
        {
            ["ctrl"] = 0x11, ["control"] = 0x11,
            ["shift"] = 0x10,
            ["alt"] = 0x12, ["menu"] = 0x12,
            ["win"] = 0x5B, ["super"] = 0x5B, ["meta"] = 0x5B,
        };

        var list = down ? modifiers : modifiers.Reverse().ToArray();
        foreach (var mod in list)
        {
            if (modKeys.TryGetValue(mod, out var vk))
            {
                PostMessage(hwnd, down ? WM_KEYDOWN : WM_KEYUP, (IntPtr)vk, IntPtr.Zero);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);
}
