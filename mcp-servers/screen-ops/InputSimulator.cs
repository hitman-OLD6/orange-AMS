using System.Runtime.InteropServices;

namespace ScreenOpsServer;

/// <summary>
/// Win32 输入模拟器 -- 封装 SendInput API，提供鼠标和键盘操作。
/// </summary>
internal static class InputSimulator
{
    // ═══════════════════════════════════════════
    //  P/Invoke 声明
    // ═══════════════════════════════════════════

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    // ═══════════════════════════════════════════
    //  常量
    // ═══════════════════════════════════════════

    private const int INPUT_MOUSE = 0;
    private const int INPUT_KEYBOARD = 1;

    // Mouse flags
    private const uint MOUSEEVENTF_MOVE = 0x0001;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    private const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
    private const uint MOUSEEVENTF_MIDDLEUP = 0x0040;
    private const uint MOUSEEVENTF_WHEEL = 0x0800;
    private const uint MOUSEEVENTF_HWHEEL = 0x1000;
    private const uint WHEEL_DELTA = 120;

    // Keyboard flags
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint KEYEVENTF_UNICODE = 0x0004;

    // System metrics
    private const int SM_CXSCREEN = 0;
    private const int SM_CYSCREEN = 1;

    // Modifier virtual key codes
    private static readonly Dictionary<string, ushort> ModifierMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ctrl"] = 0x11,
        ["control"] = 0x11,
        ["shift"] = 0x10,
        ["alt"] = 0x12,
        ["menu"] = 0x12,
        ["win"] = 0x5B,
        ["super"] = 0x5B,
        ["meta"] = 0x5B,
    };

    // Named key -> virtual key code
    private static readonly Dictionary<string, ushort> NamedKeyMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["enter"] = 0x0D, ["return"] = 0x0D,
        ["tab"] = 0x09,
        ["escape"] = 0x1B, ["esc"] = 0x1B,
        ["backspace"] = 0x08, ["back"] = 0x08,
        ["delete"] = 0x2E, ["del"] = 0x2E,
        ["insert"] = 0x2D, ["ins"] = 0x2D,
        ["space"] = 0x20, ["spacebar"] = 0x20,
        ["left"] = 0x25, ["up"] = 0x26, ["right"] = 0x27, ["down"] = 0x28,
        ["home"] = 0x24, ["end"] = 0x23,
        ["pageup"] = 0x21, ["pgup"] = 0x21,
        ["pagedown"] = 0x22, ["pgdn"] = 0x22,
        ["printscreen"] = 0x2A, ["prtsc"] = 0x2A,
        ["scrolllock"] = 0x46,
        ["pause"] = 0x13,
        ["capslock"] = 0x14,
        ["numlock"] = 0x90,
        ["f1"] = 0x70, ["f2"] = 0x71, ["f3"] = 0x72, ["f4"] = 0x73,
        ["f5"] = 0x74, ["f6"] = 0x75, ["f7"] = 0x76, ["f8"] = 0x77,
        ["f9"] = 0x78, ["f10"] = 0x79, ["f11"] = 0x7A, ["f12"] = 0x7B,
    };

    // ═══════════════════════════════════════════
    //  结构体
    // ═══════════════════════════════════════════

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion u;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    // ═══════════════════════════════════════════
    //  鼠标操作
    // ═══════════════════════════════════════════

    /// <summary>移动鼠标到指定坐标。</summary>
    public static void MoveTo(int x, int y) => SetCursorPos(x, y);

    /// <summary>单击（按下+释放）。button: left/right/middle。modifiers 按下后释放。</summary>
    public static void Click(int x, int y, string button = "left", string[]? modifiers = null)
    {
        SetCursorPos(x, y);
        Thread.Sleep(10);

        var (downFlag, upFlag) = button.ToLowerInvariant() switch
        {
            "right" => (MOUSEEVENTF_RIGHTDOWN, MOUSEEVENTF_RIGHTUP),
            "middle" => (MOUSEEVENTF_MIDDLEDOWN, MOUSEEVENTF_MIDDLEUP),
            _ => (MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP),
        };

        PressModifiers(modifiers);
        SendMouse(downFlag);
        Thread.Sleep(10);
        SendMouse(upFlag);
        ReleaseModifiers(modifiers);
    }

    /// <summary>双击（两次快速单击）。</summary>
    public static void DoubleClick(int x, int y)
    {
        SetCursorPos(x, y);
        Thread.Sleep(10);

        SendMouse(MOUSEEVENTF_LEFTDOWN);
        Thread.Sleep(10);
        SendMouse(MOUSEEVENTF_LEFTUP);
        Thread.Sleep(50);
        SendMouse(MOUSEEVENTF_LEFTDOWN);
        Thread.Sleep(10);
        SendMouse(MOUSEEVENTF_LEFTUP);
    }

    /// <summary>拖动（按下->移动->释放）。</summary>
    public static async Task DragAsync(int fromX, int fromY, int toX, int toY)
    {
        SetCursorPos(fromX, fromY);
        Thread.Sleep(50);

        SendMouse(MOUSEEVENTF_LEFTDOWN);
        Thread.Sleep(50);

        // 平滑移动
        const int steps = 10;
        for (var i = 1; i <= steps; i++)
        {
            var x = fromX + (toX - fromX) * i / steps;
            var y = fromY + (toY - fromY) * i / steps;
            SetCursorPos(x, y);
            await Task.Delay(20);
        }

        Thread.Sleep(50);
        SendMouse(MOUSEEVENTF_LEFTUP);
    }

    /// <summary>长按（按下->等待->释放）。</summary>
    public static async Task LongPressAsync(int x, int y, int durationMs)
    {
        SetCursorPos(x, y);
        Thread.Sleep(10);

        SendMouse(MOUSEEVENTF_LEFTDOWN);
        await Task.Delay(durationMs);
        SendMouse(MOUSEEVENTF_LEFTUP);
    }

    /// <summary>鼠标滚动。direction: up/down/left/right。amount: 滚动行数（默认 3）。</summary>
    public static void Scroll(int x, int y, string direction, int amount = 3)
    {
        SetCursorPos(x, y);
        Thread.Sleep(10);

        var delta = (uint)(amount * WHEEL_DELTA);

        switch (direction.ToLowerInvariant())
        {
            case "up":
                SendMouse(MOUSEEVENTF_WHEEL, delta);
                break;
            case "down":
                SendMouse(MOUSEEVENTF_WHEEL, (uint)(-(int)delta));
                break;
            case "right":
                SendMouse(MOUSEEVENTF_HWHEEL, delta);
                break;
            case "left":
                SendMouse(MOUSEEVENTF_HWHEEL, (uint)(-(int)delta));
                break;
        }
    }

    // ═══════════════════════════════════════════
    //  键盘操作
    // ═══════════════════════════════════════════

    /// <summary>输入文本（Unicode 字符逐个发送）。</summary>
    public static void TypeText(string text)
    {
        foreach (var c in text)
        {
            SendUnicodeChar(c, down: true);
            SendUnicodeChar(c, down: false);
            Thread.Sleep(5);
        }
    }

    /// <summary>按单个键。key 可以是键名（enter/tab/esc...）或单字符。</summary>
    public static void KeyPress(string key, string[]? modifiers = null)
    {
        var vk = ParseVirtualKey(key);

        PressModifiers(modifiers);
        SendKey(vk, down: true);
        Thread.Sleep(10);
        SendKey(vk, down: false);
        ReleaseModifiers(modifiers);
    }

    // ═══════════════════════════════════════════
    //  辅助方法
    // ═══════════════════════════════════════════

    private static void SendMouse(uint flags, uint mouseData = 0)
    {
        var input = new INPUT
        {
            type = INPUT_MOUSE,
            u = new InputUnion
            {
                mi = new MOUSEINPUT
                {
                    dx = 0, dy = 0,
                    mouseData = mouseData,
                    dwFlags = flags,
                    time = 0,
                    dwExtraInfo = IntPtr.Zero
                }
            }
        };
        SendInput(1, new[] { input }, Marshal.SizeOf<INPUT>());
    }

    private static void SendKey(ushort vk, bool down)
    {
        var input = new INPUT
        {
            type = INPUT_KEYBOARD,
            u = new InputUnion
            {
                ki = new KEYBDINPUT
                {
                    wVk = vk,
                    wScan = 0,
                    dwFlags = down ? 0 : KEYEVENTF_KEYUP,
                    time = 0,
                    dwExtraInfo = IntPtr.Zero
                }
            }
        };
        SendInput(1, new[] { input }, Marshal.SizeOf<INPUT>());
    }

    private static void SendUnicodeChar(char c, bool down)
    {
        var input = new INPUT
        {
            type = INPUT_KEYBOARD,
            u = new InputUnion
            {
                ki = new KEYBDINPUT
                {
                    wVk = 0,
                    wScan = (ushort)c,
                    dwFlags = KEYEVENTF_UNICODE | (down ? 0 : KEYEVENTF_KEYUP),
                    time = 0,
                    dwExtraInfo = IntPtr.Zero
                }
            }
        };
        SendInput(1, new[] { input }, Marshal.SizeOf<INPUT>());
    }

    private static void PressModifiers(string[]? modifiers)
    {
        if (modifiers is null) return;
        foreach (var mod in modifiers)
        {
            if (ModifierMap.TryGetValue(mod, out var vk))
                SendKey(vk, down: true);
        }
    }

    private static void ReleaseModifiers(string[]? modifiers)
    {
        if (modifiers is null) return;
        // 逆序释放
        for (var i = modifiers.Length - 1; i >= 0; i--)
        {
            if (ModifierMap.TryGetValue(modifiers[i], out var vk))
                SendKey(vk, down: false);
        }
    }

    private static ushort ParseVirtualKey(string key) => ParseVirtualKeyPublic(key);

    /// <summary>解析键名为虚拟键码（供 WindowTools 调用）。</summary>
    public static ushort ParseVirtualKeyPublic(string key)
    {
        if (string.IsNullOrEmpty(key))
            throw new ArgumentException("key cannot be empty");

        // 命名键
        if (NamedKeyMap.TryGetValue(key, out var vk))
            return vk;

        // 单字符 -> 虚拟键码
        if (key.Length == 1)
        {
            var c = key[0];
            if (c is >= 'a' and <= 'z') return (ushort)(c - 'a' + 0x41);
            if (c is >= 'A' and <= 'Z') return (ushort)(c - 'A' + 0x41);
            if (c is >= '0' and <= '9') return (ushort)(c - '0' + 0x30);
        }

        throw new ArgumentException($"Unknown key: '{key}'. Use key names (enter/tab/esc/f1...) or single characters (a/1/...)");
    }
}
