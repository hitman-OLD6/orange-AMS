using System.Collections;

namespace Orange.Ams.Definitions;

/// <summary>
/// 共享类型映射辅助器--从 .NET Type 推导 JSON Schema 类型种类。
/// 供 <see cref="Tools.ToolSchemaBuilder"/>（标准 JSON Schema）和
/// <see cref="SchemaNotationRenderer"/>（中间态描述）共用，避免类型判定逻辑重复。
/// </summary>
public static class TypeSchemaHelper
{
    /// <summary>.NET Type 对应的 JSON Schema 类型种类。</summary>
    public enum SchemaKind
    {
        String,
        Integer,
        Number,
        Boolean,
        Enum,
        Array,
        Dictionary,
        Object,
        Unknown,
    }

    /// <summary>解包可空类型，返回底层类型。</summary>
    public static Type UnwrapNullable(Type type)
    {
        var underlying = Nullable.GetUnderlyingType(type);
        return underlying ?? type;
    }

    /// <summary>判定 .NET Type 的 Schema 种类。</summary>
    public static SchemaKind GetKind(Type type)
    {
        type = UnwrapNullable(type);

        if (type == typeof(string))
            return SchemaKind.String;

        if (type == typeof(int) || type == typeof(long) || type == typeof(short) || type == typeof(byte))
            return SchemaKind.Integer;

        if (type == typeof(float) || type == typeof(double) || type == typeof(decimal))
            return SchemaKind.Number;

        if (type == typeof(bool))
            return SchemaKind.Boolean;

        if (type.IsEnum)
            return SchemaKind.Enum;

        if (IsStringKeyDictionary(type, out _))
            return SchemaKind.Dictionary;

        if (IsListType(type, out _))
            return SchemaKind.Array;

        // 非标量、非集合的复杂类型（POCO）
        if (!type.IsPrimitive && !type.IsEnum && type != typeof(object))
            return SchemaKind.Object;

        return SchemaKind.Unknown;
    }

    /// <summary>判定是否为列表/数组类型，返回元素类型。</summary>
    public static bool IsListType(Type type, out Type? elementType)
    {
        elementType = null;
        type = UnwrapNullable(type);

        // 数组
        if (type.IsArray)
        {
            elementType = type.GetElementType();
            return true;
        }

        // List<T> / IList<T> / IEnumerable<T>
        if (type.IsGenericType)
        {
            var def = type.GetGenericTypeDefinition();
            if (def == typeof(List<>) || def == typeof(IList<>) || def == typeof(IEnumerable<>))
            {
                elementType = type.GetGenericArguments()[0];
                return true;
            }
        }

        // 实现了 IEnumerable<T> 的类型（排除 string，虽然 string 实现 IEnumerable<char>）
        if (type == typeof(string))
            return false;

        var enumInterface = type.GetInterfaces()
            .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>));
        if (enumInterface != null)
        {
            elementType = enumInterface.GetGenericArguments()[0];
            return true;
        }

        return false;
    }

    /// <summary>判定是否为 string key 字典类型，返回值类型。</summary>
    public static bool IsStringKeyDictionary(Type type, out Type? valueType)
    {
        valueType = null;
        type = UnwrapNullable(type);

        if (type.IsGenericType)
        {
            var def = type.GetGenericTypeDefinition();
            if (def == typeof(Dictionary<,>) || def == typeof(IDictionary<,>))
            {
                var args = type.GetGenericArguments();
                if (args[0] == typeof(string))
                {
                    valueType = args[1];
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>获取枚举类型的值名称列表。</summary>
    public static IReadOnlyList<string> GetEnumNames(Type enumType)
    {
        enumType = UnwrapNullable(enumType);
        return enumType.IsEnum ? Enum.GetNames(enumType) : Array.Empty<string>();
    }
}
