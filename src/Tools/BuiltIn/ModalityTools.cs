namespace Orange.Ams.Tools.BuiltIn;

/// <summary>
/// 模态工具集--静态类，提供图片/音频的加载与卸载工具。
/// LoadImage/LoadAudio 从文件路径读取数据，创建模态上下文模块，四处注册到 Agent 容器。
/// CloseImage/CloseAudio 按 GUID 查找模块，四处注销。
/// 通过 [ToolFunction] 特性标注反射注册，仿照 BasicTools 模式。
/// </summary>
[ToolPackage("basis")]
public static class ModalityTools
{
    // ═══════════════════════════════════════════
    //  图片工具（2 个）
    // ═══════════════════════════════════════════

    [ToolFunction("加载图片到上下文。从文件路径读取图片数据，创建图片模态上下文模块并注册到 Agent。支持 PNG/JPEG/GIF/WebP/BMP 格式。")]
    public static object LoadImage(
        [ToolParameter("图片文件路径")] string path,
        ToolCallContext context = null!)
    {
        try
        {
            var workspaceRoot = context.Agent.Config!.WorkspaceRoot;
            var resolved = ResolvePath(workspaceRoot, path);

            if (!File.Exists(resolved))
                return ToolResult.Error(context.ToolCallId, $"文件不存在: {path}");

            var data = File.ReadAllBytes(resolved);
            var mimeType = GetImageMimeType(resolved);
            var modalityGuid = Guid.NewGuid().ToString("N");

            var module = new ImageContextModule(modalityGuid, data, mimeType, resolved);

            if (context.ParseEntryBuildId is not null)
                module.UpdateLatestToolEntryBuildId(context.ParseEntryBuildId);

            // 四处注册
            module.Register(context.Agent);
            context.Agent.ContextManager!.RegisterContributor(module);
            context.Agent.ToolRegistry!.RegisterVisibilityContributor(module);
            context.Agent.ContextManager.RegisterExtendedModalityContributor(module);

            return new
            {
                success = true,
                message = $"图片已加载: {Path.GetFileName(resolved)} ({data.Length} bytes)",
                modalityGuid
            };
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"加载图片失败: {ex.Message}");
        }
    }

    [ToolFunction("卸载图片，从上下文中移除图片模态内容。按 modalityGuid 查找并注销对应模块。")]
    public static object CloseImage(
        [ToolParameter("图片模态 GUID（LoadImage 返回的 modalityGuid）")] string modalityGuid,
        ToolCallContext context = null!)
    {
        try
        {
            var module = context.Agent.GetModules<ImageContextModule>()
                .FirstOrDefault(m => m.ModalityGuid == modalityGuid);
            if (module is null)
                return ToolResult.Error(context.ToolCallId, $"图片模态不存在: {modalityGuid}");

            // 四处注销
            context.Agent.ToolRegistry!.UnregisterVisibilityContributor(module);
            context.Agent.ContextManager!.UnregisterContributor(module);
            context.Agent.ContextManager.UnregisterExtendedModalityContributor(module);
            context.Agent.RemoveModule(module);

            return new
            {
                success = true,
                message = "图片已卸载"
            };
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"卸载图片失败: {ex.Message}");
        }
    }

    // ═══════════════════════════════════════════
    //  音频工具（2 个）
    // ═══════════════════════════════════════════

    [ToolFunction("加载音频到上下文。从文件路径读取音频数据，创建音频模态上下文模块并注册到 Agent。支持 MP3/WAV/OGG/FLAC/M4A/AAC 格式。")]
    public static object LoadAudio(
        [ToolParameter("音频文件路径")] string path,
        ToolCallContext context = null!)
    {
        try
        {
            var workspaceRoot = context.Agent.Config!.WorkspaceRoot;
            var resolved = ResolvePath(workspaceRoot, path);

            if (!File.Exists(resolved))
                return ToolResult.Error(context.ToolCallId, $"文件不存在: {path}");

            var data = File.ReadAllBytes(resolved);
            var mimeType = GetAudioMimeType(resolved);
            var modalityGuid = Guid.NewGuid().ToString("N");

            var module = new AudioContextModule(modalityGuid, data, mimeType, resolved);

            if (context.ParseEntryBuildId is not null)
                module.UpdateLatestToolEntryBuildId(context.ParseEntryBuildId);

            // 四处注册
            module.Register(context.Agent);
            context.Agent.ContextManager!.RegisterContributor(module);
            context.Agent.ToolRegistry!.RegisterVisibilityContributor(module);
            context.Agent.ContextManager.RegisterExtendedModalityContributor(module);

            return new
            {
                success = true,
                message = $"音频已加载: {Path.GetFileName(resolved)} ({data.Length} bytes)",
                modalityGuid
            };
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"加载音频失败: {ex.Message}");
        }
    }

    [ToolFunction("卸载音频，从上下文中移除音频模态内容。按 modalityGuid 查找并注销对应模块。")]
    public static object CloseAudio(
        [ToolParameter("音频模态 GUID（LoadAudio 返回的 modalityGuid）")] string modalityGuid,
        ToolCallContext context = null!)
    {
        try
        {
            var module = context.Agent.GetModules<AudioContextModule>()
                .FirstOrDefault(m => m.ModalityGuid == modalityGuid);
            if (module is null)
                return ToolResult.Error(context.ToolCallId, $"音频模态不存在: {modalityGuid}");

            // 四处注销
            context.Agent.ToolRegistry!.UnregisterVisibilityContributor(module);
            context.Agent.ContextManager!.UnregisterContributor(module);
            context.Agent.ContextManager.UnregisterExtendedModalityContributor(module);
            context.Agent.RemoveModule(module);

            return new
            {
                success = true,
                message = "音频已卸载"
            };
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"卸载音频失败: {ex.Message}");
        }
    }

    // ═══════════════════════════════════════════
    //  通用辅助方法
    // ═══════════════════════════════════════════

    private static string ResolvePath(string workspaceRoot, string path)
    {
        if (Path.IsPathRooted(path))
            return Path.GetFullPath(path);
        return Path.GetFullPath(Path.Combine(workspaceRoot, path));
    }

    private static string GetImageMimeType(string filePath)
    {
        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        return ext switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".bmp" => "image/bmp",
            _ => "image/png"
        };
    }

    private static string GetAudioMimeType(string filePath)
    {
        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        return ext switch
        {
            ".mp3" => "audio/mpeg",
            ".wav" => "audio/wav",
            ".ogg" => "audio/ogg",
            ".flac" => "audio/flac",
            ".m4a" => "audio/mp4",
            ".aac" => "audio/aac",
            _ => "audio/mpeg"
        };
    }
}
