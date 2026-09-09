using System.Text.Json;

using Orange.Ams.Definitions;

namespace Orange.Ams.Tools;

/// <summary>JSON Schema 推导器。仅支持简单字段 + 列表 + 字典。类型判定委托 <see cref="TypeSchemaHelper"/>。</summary>
public static class ToolSchemaBuilder
{
    /// <summary>从 ToolParameter 推导单个参数的 JSON Schema。</summary>
    public static JsonElement BuildParameterSchema(ToolParameter parameter)
    {
        var schema = BuildTypeSchema(parameter.Type);
        if (!string.IsNullOrEmpty(parameter.Description))
        {
            schema["description"] = parameter.Description;
        }
        return JsonSerializer.SerializeToElement(schema);
    }

    /// <summary>组装完整 OpenAI function schema。</summary>
    public static JsonElement BuildFunctionSchema(ToolFunction function)
    {
        var properties = new Dictionary<string, object?>();
        var required = new List<string>();

        foreach (var param in function.Parameters)
        {
            // 决策 76：直接赋值，不做二次反序列化
            properties[param.Name] = param.JsonSchema;
            if (param.IsRequired)
                required.Add(param.Name);
        }

        var parametersSchema = new Dictionary<string, object?>
        {
            ["type"] = "object",
            ["properties"] = properties,
        };

        if (required.Count > 0)
            parametersSchema["required"] = required;

        var functionSchema = new Dictionary<string, object?>
        {
            ["type"] = "function",
            ["function"] = new Dictionary<string, object?>
            {
                ["name"] = function.Name,
                ["description"] = function.Description,
                ["parameters"] = parametersSchema,
            }
        };

        return JsonSerializer.SerializeToElement(functionSchema);
    }

    /// <summary>从 .NET Type 推导 JSON Schema 片段（标准 JSON Schema 格式）。</summary>
    public static Dictionary<string, object?> BuildTypeSchema(Type type)
    {
        var kind = TypeSchemaHelper.GetKind(type);

        return kind switch
        {
            TypeSchemaHelper.SchemaKind.String => new() { ["type"] = "string" },
            TypeSchemaHelper.SchemaKind.Integer => new() { ["type"] = "integer" },
            TypeSchemaHelper.SchemaKind.Number => new() { ["type"] = "number" },
            TypeSchemaHelper.SchemaKind.Boolean => new() { ["type"] = "boolean" },
            TypeSchemaHelper.SchemaKind.Enum => new()
            {
                ["type"] = "string",
                ["enum"] = TypeSchemaHelper.GetEnumNames(type).ToList(),
            },
            TypeSchemaHelper.SchemaKind.Dictionary when TypeSchemaHelper.IsStringKeyDictionary(type, out var valueType) => new()
            {
                ["type"] = "object",
                ["additionalProperties"] = BuildTypeSchema(valueType!),
            },
            TypeSchemaHelper.SchemaKind.Array when TypeSchemaHelper.IsListType(type, out var elementType) => new()
            {
                ["type"] = "array",
                ["items"] = BuildTypeSchema(elementType!),
            },
            // 不支持的类型 -> 默认 string
            _ => new() { ["type"] = "string" },
        };
    }
}
