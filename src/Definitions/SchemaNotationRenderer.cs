using System.ComponentModel;
using System.Reflection;
using System.Text.Json;

namespace Orange.Ams.Definitions;

/// <summary>
/// 中间态描述渲染器--将委托/汇报表单渲染为紧凑的中间态 JSON 格式，供 agent 阅读。
/// 支持两种来源：POCO <see cref="Type"/>（内置）和 JSON Schema 字符串（外部扩展），统一输出。
/// 语法：{"字段名": ["类型", "描述*"]}，必填字段描述末尾加 *。
/// 第三元素扩展：数组=enum 值，字符串=array 元素类型，对象=array&lt;object&gt; 子字段。
/// </summary>
public static class SchemaNotationRenderer
{
    /// <summary>渲染委托定义的表单为中间态描述 JSON 字符串。</summary>
    public static string Render(DelegationDefinition def)
    {
        if (def.FormType is not null)
            return RenderFromPoco(def.FormType);
        if (def.JsonSchema is not null)
            return RenderFromJsonSchema(def.JsonSchema.ToJsonString());
        return "{}";
    }

    /// <summary>渲染汇报定义的表单为中间态描述 JSON 字符串。</summary>
    public static string Render(ReportDefinition def)
    {
        if (def.FormType is not null)
            return RenderFromPoco(def.FormType);
        if (def.JsonSchema is not null)
            return RenderFromJsonSchema(def.JsonSchema.ToJsonString());
        return "{}";
    }

    // ═══════════════════════════════════════════
    //  POCO 适配器
    // ═══════════════════════════════════════════

    /// <summary>从 POCO Type 反射生成中间态描述。</summary>
    public static string RenderFromPoco(Type formType)
    {
        var nullabilityCtx = new NullabilityInfoContext();
        var fields = new Dictionary<string, object?>();

        foreach (var prop in formType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            var desc = prop.GetCustomAttribute<DescriptionAttribute>()?.Description ?? prop.Name;
            var isRequired = IsRequiredProperty(prop, nullabilityCtx);
            fields[prop.Name] = BuildFieldEntry(prop.PropertyType, desc, isRequired);
        }

        return JsonSerializer.Serialize(fields);
    }

    /// <summary>判定 POCO 属性是否必填（非可空=必填）。</summary>
    private static bool IsRequiredProperty(PropertyInfo prop, NullabilityInfoContext ctx)
    {
        var nullInfo = ctx.Create(prop);
        return nullInfo.WriteState == NullabilityState.NotNull;
    }

    /// <summary>构建单个字段的中间态条目。</summary>
    private static object BuildFieldEntry(Type propType, string description, bool isRequired)
    {
        var descWithMarker = isRequired ? description + "*" : description;
        var kind = TypeSchemaHelper.GetKind(propType);

        return kind switch
        {
            TypeSchemaHelper.SchemaKind.String => new object[] { "string", descWithMarker },
            TypeSchemaHelper.SchemaKind.Integer => new object[] { "integer", descWithMarker },
            TypeSchemaHelper.SchemaKind.Number => new object[] { "number", descWithMarker },
            TypeSchemaHelper.SchemaKind.Boolean => new object[] { "boolean", descWithMarker },
            TypeSchemaHelper.SchemaKind.Enum => new object[] { "enum", descWithMarker, TypeSchemaHelper.GetEnumNames(propType).ToArray() },
            TypeSchemaHelper.SchemaKind.Array => BuildArrayEntry(propType, descWithMarker),
            TypeSchemaHelper.SchemaKind.Dictionary => new object[] { "object", descWithMarker },
            TypeSchemaHelper.SchemaKind.Object => new object[] { "object", descWithMarker },
            _ => new object[] { "string", descWithMarker },
        };
    }

    /// <summary>构建 array 字段条目：第三元素为元素类型描述。</summary>
    private static object BuildArrayEntry(Type arrayType, string descWithMarker)
    {
        if (!TypeSchemaHelper.IsListType(arrayType, out var elementType) || elementType is null)
            return new object[] { "array", descWithMarker, "string" };

        var elemKind = TypeSchemaHelper.GetKind(elementType);
        // 标量元素：第三元素为类型名字符串
        var elemTypeName = elemKind switch
        {
            TypeSchemaHelper.SchemaKind.String => "string",
            TypeSchemaHelper.SchemaKind.Integer => "integer",
            TypeSchemaHelper.SchemaKind.Number => "number",
            TypeSchemaHelper.SchemaKind.Boolean => "boolean",
            TypeSchemaHelper.SchemaKind.Enum => "enum",
            _ => null,
        };
        if (elemTypeName is not null)
        {
            // enum 元素额外附值列表
            if (elemKind == TypeSchemaHelper.SchemaKind.Enum)
                return new object[] { "array", descWithMarker, TypeSchemaHelper.GetEnumNames(elementType).ToArray() };
            return new object[] { "array", descWithMarker, elemTypeName };
        }

        // 对象元素：第三元素为子字段对象
        if (elemKind == TypeSchemaHelper.SchemaKind.Object)
        {
            var subFields = BuildSubFields(elementType);
            return new object[] { "array", descWithMarker, subFields };
        }

        return new object[] { "array", descWithMarker, "string" };
    }

    /// <summary>构建嵌套对象的子字段映射（不含可空性判定，子字段各自判）。</summary>
    private static Dictionary<string, object?> BuildSubFields(Type objectType)
    {
        var nullabilityCtx = new NullabilityInfoContext();
        var sub = new Dictionary<string, object?>();

        foreach (var prop in objectType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            var desc = prop.GetCustomAttribute<DescriptionAttribute>()?.Description ?? prop.Name;
            var isRequired = IsRequiredProperty(prop, nullabilityCtx);
            sub[prop.Name] = BuildFieldEntry(prop.PropertyType, desc, isRequired);
        }

        return sub;
    }

    // ═══════════════════════════════════════════
    //  JSON Schema 适配器
    // ═══════════════════════════════════════════

    /// <summary>从 JSON Schema 字符串解析生成中间态描述。</summary>
    public static string RenderFromJsonSchema(string jsonSchema)
    {
        using var doc = JsonDocument.Parse(jsonSchema);
        var root = doc.RootElement;

        // 空 schema 或非 object
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("properties", out var properties))
            return "{}";

        var requiredSet = new HashSet<string>(StringComparer.Ordinal);
        if (root.TryGetProperty("required", out var requiredArr) && requiredArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in requiredArr.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                    requiredSet.Add(item.GetString()!);
            }
        }

        var fields = new Dictionary<string, object?>();
        foreach (var prop in properties.EnumerateObject())
        {
            var isRequired = requiredSet.Contains(prop.Name);
            fields[prop.Name] = BuildJsonSchemaFieldEntry(prop.Value, isRequired);
        }

        return JsonSerializer.Serialize(fields);
    }

    /// <summary>从 JSON Schema 字段节点构建中间态条目。</summary>
    private static object BuildJsonSchemaFieldEntry(JsonElement fieldSchema, bool isRequired)
    {
        var desc = fieldSchema.TryGetProperty("description", out var descElem) && descElem.ValueKind == JsonValueKind.String
            ? descElem.GetString()! : "";
        var descWithMarker = isRequired ? desc + "*" : desc;

        var typeStr = fieldSchema.TryGetProperty("type", out var typeElem) && typeElem.ValueKind == JsonValueKind.String
            ? typeElem.GetString()! : "string";

        // enum
        if (fieldSchema.TryGetProperty("enum", out var enumElem) && enumElem.ValueKind == JsonValueKind.Array)
        {
            var enumValues = enumElem.EnumerateArray()
                .Where(v => v.ValueKind == JsonValueKind.String)
                .Select(v => v.GetString()!)
                .ToArray();
            return new object[] { "enum", descWithMarker, enumValues };
        }

        // array
        if (typeStr == "array")
        {
            if (fieldSchema.TryGetProperty("items", out var itemsElem))
                return new object[] { "array", descWithMarker, BuildArrayItemEntry(itemsElem) };
            return new object[] { "array", descWithMarker, "string" };
        }

        // 标量类型名直接用
        var notationType = typeStr switch
        {
            "string" => "string",
            "integer" => "integer",
            "number" => "number",
            "boolean" => "boolean",
            "object" => "object",
            _ => "string", // 不支持的类型降级
        };
        return new object[] { notationType, descWithMarker };
    }

    /// <summary>构建 array 的 items 元素描述（第三元素）。</summary>
    private static object BuildArrayItemEntry(JsonElement itemsElem)
    {
        var itemKind = itemsElem.ValueKind;

        // items 是 object（含 properties）-> 子字段对象
        if (itemKind == JsonValueKind.Object && itemsElem.TryGetProperty("properties", out var subProps))
        {
            var subRequired = new HashSet<string>(StringComparer.Ordinal);
            if (itemsElem.TryGetProperty("required", out var reqArr) && reqArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in reqArr.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String)
                        subRequired.Add(item.GetString()!);
                }
            }

            var sub = new Dictionary<string, object?>();
            foreach (var prop in subProps.EnumerateObject())
            {
                var isReq = subRequired.Contains(prop.Name);
                sub[prop.Name] = BuildJsonSchemaFieldEntry(prop.Value, isReq);
            }
            return sub;
        }

        // items 是简单类型声明
        var itemType = itemsElem.TryGetProperty("type", out var it) && it.ValueKind == JsonValueKind.String
            ? it.GetString()! : "string";

        // items 含 enum
        if (itemsElem.TryGetProperty("enum", out var enumElem) && enumElem.ValueKind == JsonValueKind.Array)
        {
            var enumValues = enumElem.EnumerateArray()
                .Where(v => v.ValueKind == JsonValueKind.String)
                .Select(v => v.GetString()!)
                .ToArray();
            return enumValues;
        }

        return itemType switch
        {
            "string" => "string",
            "integer" => "integer",
            "number" => "number",
            "boolean" => "boolean",
            _ => "string",
        };
    }
}
