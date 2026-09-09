using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;

namespace ScreenOpsServer.Tools;

/// <summary>
/// 鼠标操作 MCP 工具集 -- click/double_click/drag/long_press/scroll。
/// </summary>
[McpServerToolType]
public static class MouseTools
{
    [McpServerTool, Description("单击指定屏幕坐标")]
    public static string Click(
        [Description("X 坐标")] int x,
        [Description("Y 坐标")] int y,
        [Description("鼠标按钮: left/right/middle（默认 left）")] string? button = null,
        [Description("修饰符列表: ctrl/shift/alt/win")] string[]? modifiers = null)
    {
        try
        {
            InputSimulator.Click(x, y, button ?? "left", modifiers);
            Thread.Sleep(50);
            return JsonSerializer.Serialize(new { success = true, action = "click", x, y, button = button ?? "left" });
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { success = false, error = ex.Message });
        }
    }

    [McpServerTool, Description("双击指定屏幕坐标")]
    public static string Double_click(
        [Description("X 坐标")] int x,
        [Description("Y 坐标")] int y)
    {
        try
        {
            InputSimulator.DoubleClick(x, y);
            Thread.Sleep(50);
            return JsonSerializer.Serialize(new { success = true, action = "double_click", x, y });
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { success = false, error = ex.Message });
        }
    }

    [McpServerTool, Description("拖动鼠标从起点到终点")]
    public static async Task<string> Drag(
        [Description("起点 X 坐标")] int fromX,
        [Description("起点 Y 坐标")] int fromY,
        [Description("终点 X 坐标")] int toX,
        [Description("终点 Y 坐标")] int toY)
    {
        try
        {
            await InputSimulator.DragAsync(fromX, fromY, toX, toY);
            Thread.Sleep(50);
            return JsonSerializer.Serialize(new { success = true, action = "drag", fromX, fromY, toX, toY });
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { success = false, error = ex.Message });
        }
    }

    [McpServerTool, Description("长按指定屏幕坐标")]
    public static async Task<string> Long_press(
        [Description("X 坐标")] int x,
        [Description("Y 坐标")] int y,
        [Description("按住时长（毫秒）")] int duration)
    {
        try
        {
            await InputSimulator.LongPressAsync(x, y, duration);
            Thread.Sleep(50);
            return JsonSerializer.Serialize(new { success = true, action = "long_press", x, y, duration });
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { success = false, error = ex.Message });
        }
    }

    [McpServerTool, Description("鼠标滚动")]
    public static string Scroll(
        [Description("X 坐标")] int x,
        [Description("Y 坐标")] int y,
        [Description("滚动方向: up/down/left/right")] string direction,
        [Description("滚动量（行数，默认 3）")] int amount = 3)
    {
        try
        {
            InputSimulator.Scroll(x, y, direction, amount);
            Thread.Sleep(50);
            return JsonSerializer.Serialize(new { success = true, action = "scroll", x, y, direction, amount });
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { success = false, error = ex.Message });
        }
    }
}
