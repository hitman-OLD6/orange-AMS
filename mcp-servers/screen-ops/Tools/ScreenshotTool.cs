using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;

namespace ScreenOpsServer.Tools;

/// <summary>
/// 截图 MCP 工具 -- 捕获全屏并返回 PNG 图片数据（base64 编码）。
/// </summary>
[McpServerToolType]
public static class ScreenshotTool
{
    [McpServerTool, Description("截取当前全屏并返回 PNG 图片（base64 编码）")]
    public static string Screenshot()
    {
        var pngBytes = ScreenCapture.CaptureScreen();
        var base64 = Convert.ToBase64String(pngBytes);

        return JsonSerializer.Serialize(new
        {
            success = true,
            imageBase64 = base64,
            mimeType = "image/png",
            sizeBytes = pngBytes.Length
        });
    }
}
