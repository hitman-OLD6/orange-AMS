using System.IO;
using System.Text;

namespace Orange.Ams;

/// <summary>
/// CONTEXT 文件服务--项目级 CONTEXT 文件的底层 I/O 服务。
/// 6 个包装工具（WriteContext/WriteContextMap/AppendContext/AppendContextMap/ReplaceInContext/ReplaceInContextMap）的底层实现。
/// 路径限制到 contextRoot（{workspaceRoot}/.ams/context/），防止路径遍历。
/// </summary>
public sealed class ContextFileService
{
    // ═══════════════════════════════════════════
    //  路径解析与验证
    // ═══════════════════════════════════════════

    /// <summary>
    /// 将领域目录名解析为绝对路径。验证 dirName 不含路径分隔符或 .. 防止路径遍历。
    /// </summary>
    public string ResolveContextDirPath(string contextRoot, string dirName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(contextRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(dirName);

        if (dirName.Contains('/') || dirName.Contains('\\') || dirName.Contains(".."))
            throw new ArgumentException($"dirName 含非法字符: {dirName}");

        return Path.Combine(contextRoot, dirName);
    }

    /// <summary>获取 CONTEXT-MAP.md 的绝对路径。</summary>
    public string GetContextMapPath(string contextRoot)
    {
        return Path.Combine(contextRoot, "CONTEXT-MAP.md");
    }

    /// <summary>获取领域 CONTEXT.md 的绝对路径。</summary>
    public string GetContextMdPath(string contextRoot, string dirName)
    {
        return Path.Combine(ResolveContextDirPath(contextRoot, dirName), "CONTEXT.md");
    }

    // ═══════════════════════════════════════════
    //  启动引导
    // ═══════════════════════════════════════════

    /// <summary>
    /// 确保 contextRoot 目录 + 空 CONTEXT-MAP.md 存在（幂等）。
    /// 由 OrangeApp.CreateMainAgent 在 grill 模式启用时调用。
    /// </summary>
    public void EnsureContextRoot(string contextRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(contextRoot);
        Directory.CreateDirectory(contextRoot);

        var mapPath = GetContextMapPath(contextRoot);
        if (!File.Exists(mapPath))
            File.WriteAllText(mapPath, ContextMapTemplate, Encoding.UTF8);
    }

    /// <summary>
    /// 确保领域目录 + 空 CONTEXT.md 存在（懒创建，幂等）。
    /// </summary>
    public void EnsureContextDir(string contextRoot, string dirName)
    {
        var dirPath = ResolveContextDirPath(contextRoot, dirName);
        Directory.CreateDirectory(dirPath);

        var mdPath = Path.Combine(dirPath, "CONTEXT.md");
        if (!File.Exists(mdPath))
            File.WriteAllText(mdPath, ContextMdTemplate, Encoding.UTF8);
    }

    // ═══════════════════════════════════════════
    //  CONTEXT.md 文件操作
    // ═══════════════════════════════════════════

    /// <summary>读取领域 CONTEXT.md 全文。文件不存在返回空字符串。</summary>
    public string ReadContextMd(string contextRoot, string dirName)
    {
        var path = GetContextMdPath(contextRoot, dirName);
        return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : string.Empty;
    }

    /// <summary>全写领域 CONTEXT.md。目录不存在时懒创建。</summary>
    public void WriteContextMd(string contextRoot, string dirName, string content)
    {
        EnsureContextDir(contextRoot, dirName);
        var path = GetContextMdPath(contextRoot, dirName);
        File.WriteAllText(path, content, Encoding.UTF8);
    }

    /// <summary>追加内容到领域 CONTEXT.md 末尾。目录不存在时懒创建。</summary>
    public void AppendContextMd(string contextRoot, string dirName, string content)
    {
        EnsureContextDir(contextRoot, dirName);
        var path = GetContextMdPath(contextRoot, dirName);
        var existing = File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : string.Empty;
        var newContent = existing.TrimEnd() + "\n\n" + content;
        File.WriteAllText(path, newContent, Encoding.UTF8);
    }

    /// <summary>补丁替换领域 CONTEXT.md 中的文本。返回 (成功, 错误信息)。</summary>
    public (bool success, string? error) ReplaceInContextMd(string contextRoot, string dirName, string oldText, string newText)
    {
        var path = GetContextMdPath(contextRoot, dirName);
        if (!File.Exists(path))
            return (false, $"CONTEXT.md 不存在: {dirName}");

        var content = File.ReadAllText(path, Encoding.UTF8);
        if (!content.Contains(oldText))
            return (false, $"oldText 未在 {dirName}/CONTEXT.md 中找到匹配");

        var count = content.Split(oldText).Length - 1;
        if (count > 1)
            return (false, $"oldText 在 {dirName}/CONTEXT.md 中匹配 {count} 处，需唯一匹配");

        var newContent = content.Replace(oldText, newText);
        File.WriteAllText(path, newContent, Encoding.UTF8);
        return (true, null);
    }

    // ═══════════════════════════════════════════
    //  CONTEXT-MAP.md 文件操作
    // ═══════════════════════════════════════════

    /// <summary>读取 CONTEXT-MAP.md 全文。文件不存在返回空字符串。</summary>
    public string ReadContextMap(string contextRoot)
    {
        var path = GetContextMapPath(contextRoot);
        return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : string.Empty;
    }

    /// <summary>全写 CONTEXT-MAP.md。</summary>
    public void WriteContextMap(string contextRoot, string content)
    {
        EnsureContextRoot(contextRoot);
        var path = GetContextMapPath(contextRoot);
        File.WriteAllText(path, content, Encoding.UTF8);
    }

    /// <summary>追加内容到 CONTEXT-MAP.md 末尾。</summary>
    public void AppendContextMap(string contextRoot, string content)
    {
        EnsureContextRoot(contextRoot);
        var path = GetContextMapPath(contextRoot);
        var existing = File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : string.Empty;
        var newContent = existing.TrimEnd() + "\n\n" + content;
        File.WriteAllText(path, newContent, Encoding.UTF8);
    }

    /// <summary>补丁替换 CONTEXT-MAP.md 中的文本。返回 (成功, 错误信息)。</summary>
    public (bool success, string? error) ReplaceInContextMap(string contextRoot, string oldText, string newText)
    {
        var path = GetContextMapPath(contextRoot);
        if (!File.Exists(path))
            return (false, "CONTEXT-MAP.md 不存在");

        var content = File.ReadAllText(path, Encoding.UTF8);
        if (!content.Contains(oldText))
            return (false, "oldText 未在 CONTEXT-MAP.md 中找到匹配");

        var count = content.Split(oldText).Length - 1;
        if (count > 1)
            return (false, $"oldText 在 CONTEXT-MAP.md 中匹配 {count} 处，需唯一匹配");

        var newContent = content.Replace(oldText, newText);
        File.WriteAllText(path, newContent, Encoding.UTF8);
        return (true, null);
    }

    // ═══════════════════════════════════════════
    //  模板
    // ═══════════════════════════════════════════

    /// <summary>CONTEXT.md 空模板（照抄 grill-with-docs skill 的 CONTEXT-FORMAT.md）。</summary>
    private const string ContextMdTemplate = """
        # Context

        ## Language
        """;

    /// <summary>CONTEXT-MAP.md 空模板（仅有 ## Contexts section）。</summary>
    private const string ContextMapTemplate = """
        # Context Map

        ## Contexts
        """;
}
