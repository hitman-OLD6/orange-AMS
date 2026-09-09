using System.ComponentModel;
using System.Reflection;
using System.Text.Json.Nodes;

namespace Orange.Ams.Definitions;

/// <summary>
/// POCO → 标准 JSON Schema 转换器——从 FormType POCO 生成 JSON Schema（type/properties/required/description/items/enum）。
/// 供内置版本生成器填充 DelegationDefinition.JsonSchema / ReportDefinition.JsonSchema。
/// 输出与 <see cref="SchemaNotationRenderer.RenderFromJsonSchema"/> 解析输入对齐（描述默认 = 属性名，required 判定同
/// <see cref="SchemaNotationRenderer.RenderFromPoco"/>），保证加载后渲染与内置 POCO 路径等价。
/// </summary>
public static class PocoJsonSchemaBuilder
{
    /// <summary>构建 FormType 的标准 JSON Schema；formType 为 null 返回空对象 schema（type=object）。</summary>
    public static JsonObject Build(Type? formType)
    {
        if (formType is null)
            return EmptyObjectSchema();
        return BuildObjectSchema(formType, new NullabilityInfoContext());
    }

    private static JsonObject EmptyObjectSchema()
        => new() { ["type"] = "object", ["properties"] = new JsonObject() };

    private static bool IsRequiredProperty(PropertyInfo prop, NullabilityInfoContext ctx)
    {
        var nullInfo = ctx.Create(prop);
        return nullInfo.WriteState == NullabilityState.NotNull;
    }

    private static JsonObject BuildPropertySchema(Type propType, PropertyInfo prop, NullabilityInfoContext ctx)
    {
        var description = prop.GetCustomAttribute<DescriptionAttribute>()?.Description ?? prop.Name;
        var kind = TypeSchemaHelper.GetKind(propType);
        var schema = kind switch
        {
            TypeSchemaHelper.SchemaKind.String => new JsonObject { ["type"] = "string" },
            TypeSchemaHelper.SchemaKind.Integer => new JsonObject { ["type"] = "integer" },
            TypeSchemaHelper.SchemaKind.Number => new JsonObject { ["type"] = "number" },
            TypeSchemaHelper.SchemaKind.Boolean => new JsonObject { ["type"] = "boolean" },
            TypeSchemaHelper.SchemaKind.Enum => BuildEnumSchema(propType),
            TypeSchemaHelper.SchemaKind.Array => BuildArraySchema(propType, ctx),
            TypeSchemaHelper.SchemaKind.Dictionary => new JsonObject { ["type"] = "object" },
            TypeSchemaHelper.SchemaKind.Object => BuildObjectSchema(propType, ctx),
            _ => new JsonObject { ["type"] = "string" },
        };
        schema["description"] = description;
        return schema;
    }

    private static JsonObject BuildEnumSchema(Type enumType)
    {
        var values = new JsonArray();
        foreach (var name in TypeSchemaHelper.GetEnumNames(enumType))
            values.Add(name);
        return new JsonObject { ["type"] = "string", ["enum"] = values };
    }

    private static JsonObject BuildArraySchema(Type arrayType, NullabilityInfoContext ctx)
    {
        if (!TypeSchemaHelper.IsListType(arrayType, out var elementType) || elementType is null)
            return new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" } };
        return new JsonObject { ["type"] = "array", ["items"] = BuildElementSchema(elementType, ctx) };
    }

    private static JsonObject BuildElementSchema(Type elementType, NullabilityInfoContext ctx)
    {
        var kind = TypeSchemaHelper.GetKind(elementType);
        return kind switch
        {
            TypeSchemaHelper.SchemaKind.String => new JsonObject { ["type"] = "string" },
            TypeSchemaHelper.SchemaKind.Integer => new JsonObject { ["type"] = "integer" },
            TypeSchemaHelper.SchemaKind.Number => new JsonObject { ["type"] = "number" },
            TypeSchemaHelper.SchemaKind.Boolean => new JsonObject { ["type"] = "boolean" },
            TypeSchemaHelper.SchemaKind.Enum => BuildEnumSchema(elementType),
            TypeSchemaHelper.SchemaKind.Object => BuildObjectSchema(elementType, ctx),
            _ => new JsonObject { ["type"] = "string" },
        };
    }

    private static JsonObject BuildObjectSchema(Type objectType, NullabilityInfoContext ctx)
    {
        var properties = new JsonObject();
        var required = new JsonArray();
        foreach (var prop in objectType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            properties[prop.Name] = BuildPropertySchema(prop.PropertyType, prop, ctx);
            if (IsRequiredProperty(prop, ctx))
                required.Add(prop.Name);
        }
        var schema = new JsonObject { ["type"] = "object", ["properties"] = properties };
        if (required.Count > 0)
            schema["required"] = required;
        return schema;
    }
}
