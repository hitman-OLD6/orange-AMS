using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Orange.Ams;

/// <summary>
/// 定义类 JSON 序列化共享选项（System.Text.Json）。
/// camelCase 字段名 + 枚举字符串转换 + 大小写不敏感读取 + 缩进写出。
/// 全项目 POCO 定义（Role/Delegation/Report/AssetManifest/BackendConfig）统一引用。
/// </summary>
public static class DefinitionsJsonOptions
{
    /// <summary>共享 JsonSerializerOptions（线程安全只读）。</summary>
    public static JsonSerializerOptions Options { get; } = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        // 不转义非 ASCII：资产 JSON 写盘输出可读汉字（而非 \uXXXX），方便用户直接阅读/修改。
        // 副作用：同时放开 HTML 敏感字符转义——写盘文件非 HTML 上下文，无风险（先例：PackageTools/AttachmentTools）。
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}
