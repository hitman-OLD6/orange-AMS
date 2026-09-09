using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;

namespace ScreenOpsServer.Tools;

/// <summary>
/// 键盘操作 MCP 工具集 -- type_text/key_press。
/// </summary>
[McpServerToolType]
public static class KeyboardTools
{
    [McpServerTool, Description("输入文本字符串")]
    public static string Type_text(
        [Description("要输入的文本")] string text)
    {
        try
        {
            InputSimulator.TypeText(text);
        Thread.Sleep(50);
        return JsonSerializer.Serialize(new { success = true, action = "type_text", length = text.Length });
    }
    catch (Exception ex)
    {
        return JsonSerializer.Serialize(new { success = false, error = ex.Message });
    }
    }

    [McpServerTool, Description("按单个键")]
    public static string Key_press(
        [Description("键名（enter/tab/esc/f1.../a/1...）或单字符")] string key,
        [Description("修饰符列表: ctrl/shift/alt/win")] string[]? modifiers = null)
    {
        try
        {
            InputSimulator.KeyPress(key, modifiers);
        Thread.Sleep(50);
        return JsonSerializer.Serialize(new { success = true, action = "key_press", key, modifiers });
    }
    catch (Exception ex)
    {
        return JsonSerializer.Serialize(new { success = false, error = ex.Message });
    }
    }
}
