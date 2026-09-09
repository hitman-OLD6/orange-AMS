using System.Text.Json;

namespace Orange.Ams.Tools;

/// <summary>工具参数元数据。</summary>
public sealed class ToolParameter
{
    /// <summary>参数名。</summary>
    public string Name { get; }

    /// <summary>参数描述。</summary>
    public string Description { get; }

    /// <summary>参数的 .NET 类型。</summary>
    public Type Type { get; }

    /// <summary>是否必填。</summary>
    public bool IsRequired { get; }

    /// <summary>参数的 JSON Schema（由 ToolSchemaBuilder 推导）。</summary>
    public JsonElement JsonSchema { get; internal set; }

    public ToolParameter(string name, string description, Type type, bool isRequired = true)
    {
        Name = name ?? throw new ArgumentNullException(nameof(name));
        Description = description ?? throw new ArgumentNullException(nameof(description));
        Type = type ?? throw new ArgumentNullException(nameof(type));
        IsRequired = isRequired;
        JsonSchema = default;
    }
}
