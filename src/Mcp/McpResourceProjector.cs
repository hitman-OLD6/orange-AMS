namespace Orange.Ams.Mcp;

/// <summary>
/// MCP Resources 投影器——将 MCP Server 的 Resources 投影为本地目录文件。
/// Agent 通过 OpenFileWindow 读取，如同普通文件。
/// </summary>
public static class McpResourceProjector
{
    private const string McpResourcesDirName = "mcp-resources";

    /// <summary>获取指定 Server 的 Resource 投影目录路径。</summary>
    public static string GetProjectionDir(string workspaceRoot, string serverId)
    {
        return Path.Combine(workspaceRoot, ".ams", McpResourcesDirName, serverId);
    }

    /// <summary>
    /// 投影 MCP Server 的 Resources 到本地目录。
    /// </summary>
    public static async Task ProjectResourcesAsync(
        ModelContextProtocol.Client.McpClient mcpClient,
        string serverId,
        string workspaceRoot,
        CancellationToken ct = default)
    {
        var targetDir = GetProjectionDir(workspaceRoot, serverId);
        if (Directory.Exists(targetDir))
            Directory.Delete(targetDir, true);
        Directory.CreateDirectory(targetDir);

        var resources = await mcpClient.ListResourcesAsync(cancellationToken: ct).ConfigureAwait(false);

        foreach (var resource in resources)
        {
            try
            {
                // URI 映射为文件名
                var fileName = SanitizeFileName(resource.Name ?? resource.Uri ?? $"resource_{Guid.NewGuid():N}");
                var filePath = Path.Combine(targetDir, fileName);

                var result = await mcpClient.ReadResourceAsync(resource.Uri!, cancellationToken: ct).ConfigureAwait(false);

                // 提取文本内容
                var text = ExtractResourceText(result);
                await File.WriteAllTextAsync(filePath, text, ct).ConfigureAwait(false);
            }
            catch
            {
                // 跳过无法投影的资源
            }
        }
    }

    /// <summary>清理指定 Server 的 Resource 投影目录。</summary>
    public static void ClearResources(string workspaceRoot, string serverId)
    {
        var targetDir = GetProjectionDir(workspaceRoot, serverId);
        if (Directory.Exists(targetDir))
        {
            try { Directory.Delete(targetDir, true); } catch { }
        }
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sanitized = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
        return string.IsNullOrWhiteSpace(sanitized) ? "resource" : sanitized;
    }

    private static string ExtractResourceText(ModelContextProtocol.Protocol.ReadResourceResult result)
    {
        if (result.Contents is null || result.Contents.Count == 0)
            return "";

        var parts = new List<string>();
        foreach (var content in result.Contents)
        {
            try
            {
                var text = content.GetType().GetProperty("Text")?.GetValue(content) as string;
                if (!string.IsNullOrEmpty(text))
                    parts.Add(text);
            }
            catch { }
        }
        return string.Join("\n", parts);
    }
}
