using System.Text.Json;
using System.Text.Json.Nodes;

namespace Orange.Ams.Config;

/// <summary>
/// 配置文件读写静态工具——配置文件与 JsonObject 之间的文件 I/O（ADR 0029）。
/// </summary>
public static class ConfigJsonIO
{
    private static readonly JsonSerializerOptions s_options = new() { WriteIndented = true };

    /// <summary>读 JSON 文件解析为 JsonObject。文件不存在返回 null。</summary>
    public static JsonObject? LoadFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
            return null;

        var json = File.ReadAllText(path);
        if (string.IsNullOrWhiteSpace(json))
            return null;

        var node = JsonNode.Parse(json);
        return node as JsonObject;
    }

    /// <summary>序列化 JsonObject 写入文件（格式化缩进）。</summary>
    public static void SaveFile(string path, JsonObject data)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(data);

        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            Directory.CreateDirectory(directory);

        var json = data.ToJsonString(s_options);
        File.WriteAllText(path, json);
    }
}
