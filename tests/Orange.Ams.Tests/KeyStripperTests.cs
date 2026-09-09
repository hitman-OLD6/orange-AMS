using System.Text.Json;
using System.Text.Json.Nodes;

using Orange.Ams.Serialization;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// KeyStripper 键名剥离 helper 单元测试。
/// 覆盖：全部剥离（≤4 字段）/ 部分剥离（&gt;4 字段，最长 3 键前置）/ 多组合并 / 边界情况 / 类型判定 / 不递归。
/// </summary>
public class KeyStripperTests
{
    private static JsonArray Parse(string json)
        => JsonNode.Parse(json) as JsonArray ?? throw new InvalidOperationException("输入应为 JSON 数组");

    /// <summary>把 JsonArray 序列化为紧凑 JSON 文本，便于断言。</summary>
    private static string ToJson(JsonNode node)
        => node.ToJsonString(new JsonSerializerOptions { WriteIndented = false });

    // ── 用例 1：5 个 ≤4 字段同结构 → 全部剥离 ─────────────────────────

    [Fact]
    public void Strip_5个三字段对象_全部剥离为keys加纯值数组()
    {
        var array = Parse("""
            [
              {"name":"Alice","age":30,"city":"NYC"},
              {"name":"Bob","age":25,"city":"LA"},
              {"name":"Carol","age":35,"city":"SF"},
              {"name":"Dave","age":40,"city":"Seattle"},
              {"name":"Eve","age":28,"city":"Boston"}
            ]
            """);

        var result = KeyStripper.Strip(array);

        Assert.Same(array, result); // 原地修改
        var merged = Assert.Single(result.OfType<JsonObject>());
        Assert.Equal("[\"name\",\"age\",\"city\"]", ToJson(merged["keys"]!));
        Assert.Equal(
            """[["Alice",30,"NYC"],["Bob",25,"LA"],["Carol",35,"SF"],["Dave",40,"Seattle"],["Eve",28,"Boston"]]""",
            ToJson(merged["values"]!));
    }

    // ── 用例 2：6 个 >4 字段同结构 → 部分剥离 ─────────────────────────

    [Fact]
    public void Strip_6个六字段对象_剥离最长三键前置且元素单值加键值对()
    {
        var array = Parse("""
            [
              {"a":1,"bb":"x","ccc":"y","dddd":"z","eeeee":"w","ffffff":"v"},
              {"a":2,"bb":"x","ccc":"y","dddd":"z","eeeee":"w","ffffff":"v"},
              {"a":3,"bb":"x","ccc":"y","dddd":"z","eeeee":"w","ffffff":"v"},
              {"a":4,"bb":"x","ccc":"y","dddd":"z","eeeee":"w","ffffff":"v"},
              {"a":5,"bb":"x","ccc":"y","dddd":"z","eeeee":"w","ffffff":"v"},
              {"a":6,"bb":"x","ccc":"y","dddd":"z","eeeee":"w","ffffff":"v"}
            ]
            """);

        var result = KeyStripper.Strip(array);

        var merged = Assert.Single(result.OfType<JsonObject>());
        // 最长 3 键：ffffff(6)/eeeee(5)/dddd(4) 前置，其余按第一个对象键序 a/bb/ccc
        Assert.Equal("[\"ffffff\",\"eeeee\",\"dddd\",\"a\",\"bb\",\"ccc\"]", ToJson(merged["keys"]!));
        // 元素：前 3 个单值对应被剥离键，末尾为剩余键值对对象
        var values = Assert.IsType<JsonArray>(merged["values"]!);
        Assert.Equal(6, values.Count);
        Assert.Equal(
            """["v","w","z",{"a":1,"bb":"x","ccc":"y"}]""",
            ToJson(values[0]!));
        Assert.Equal(
            """["v","w","z",{"a":6,"bb":"x","ccc":"y"}]""",
            ToJson(values[5]!));
    }

    // ── 用例 3：4 个同结构（未达 5）→ 原样 ─────────────────────────

    [Fact]
    public void Strip_4个同结构对象_不合并原样返回()
    {
        var array = Parse("""
            [
              {"name":"Alice","age":30},
              {"name":"Bob","age":25},
              {"name":"Carol","age":35},
              {"name":"Dave","age":40}
            ]
            """);

        var result = KeyStripper.Strip(array);

        Assert.Same(array, result);
        Assert.Equal(4, result.Count);
        Assert.All(result, n => Assert.IsType<JsonObject>(n));
    }

    // ── 用例 4：多组结构各自合并 ─────────────────────────

    [Fact]
    public void Strip_两组结构各5个_各自合并为两个大对象()
    {
        var array = Parse("""
            [
              {"type":"a","v":1},
              {"type":"a","v":2},
              {"type":"a","v":3},
              {"type":"a","v":4},
              {"type":"a","v":5},
              {"type":"b","w":10},
              {"type":"b","w":20},
              {"type":"b","w":30},
              {"type":"b","w":40},
              {"type":"b","w":50}
            ]
            """);

        var result = KeyStripper.Strip(array);

        Assert.Equal(2, result.Count);
        var first = Assert.IsType<JsonObject>(result[0]);
        var second = Assert.IsType<JsonObject>(result[1]);
        Assert.Equal("[\"type\",\"v\"]", ToJson(first["keys"]!));
        Assert.Equal("[\"type\",\"w\"]", ToJson(second["keys"]!));
        Assert.Equal(5, Assert.IsType<JsonArray>(first["values"]!).Count);
        Assert.Equal(5, Assert.IsType<JsonArray>(second["values"]!).Count);
    }

    // ── 用例 5：裸字段/数组混入 → 原样保留 ─────────────────────────

    [Fact]
    public void Strip_裸字段和数组混入_原样保留位置不变()
    {
        var array = Parse("""
            [
              "bare",
              {"name":"Alice","age":30,"city":"NYC"},
              {"name":"Bob","age":25,"city":"LA"},
              {"name":"Carol","age":35,"city":"SF"},
              {"name":"Dave","age":40,"city":"Seattle"},
              {"name":"Eve","age":28,"city":"Boston"},
              [1,2,3]
            ]
            """);

        var result = KeyStripper.Strip(array);

        Assert.Equal(3, result.Count); // 裸字段 + 大对象 + 数组
        Assert.Equal("bare", Assert.IsType<JsonValue>(result[0], exactMatch: false).GetValue<string>());
        Assert.IsType<JsonObject>(result[1]);
        var lastArray = Assert.IsType<JsonArray>(result[2]);
        Assert.Equal("[1,2,3]", ToJson(lastArray));
    }

    // ── 用例 6：键序不同 → 合并 ─────────────────────────

    [Fact]
    public void Strip_键序不同的同结构对象_合并且keys按首个对象键序()
    {
        var array = Parse("""
            [
              {"name":"Alice","age":30},
              {"age":25,"name":"Bob"},
              {"name":"Carol","age":35},
              {"age":40,"name":"Dave"},
              {"name":"Eve","age":28}
            ]
            """);

        var result = KeyStripper.Strip(array);

        var merged = Assert.Single(result.OfType<JsonObject>());
        // keys 按第一个对象键序：name/age
        Assert.Equal("[\"name\",\"age\"]", ToJson(merged["keys"]!));
        var values = Assert.IsType<JsonArray>(merged["values"]!);
        Assert.Equal("[\"Alice\",30]", ToJson(values[0]!));
        Assert.Equal("[\"Bob\",25]", ToJson(values[1]!));
    }

    // ── 用例 7：值类型不同 → 不合并 ─────────────────────────

    [Fact]
    public void Strip_某键值类型不同_不合并()
    {
        var array = Parse("""
            [
              {"name":"Alice","age":30},
              {"name":"Bob","age":"25"},
              {"name":"Carol","age":35},
              {"name":"Dave","age":40},
              {"name":"Eve","age":28}
            ]
            """);

        var result = KeyStripper.Strip(array);

        // age 有 number 也有 string → 签名不同 → 两组都 <5，不合并
        Assert.Equal(5, result.Count);
    }

    // ── 用例 8：bool true/false 混合 → 合并 ─────────────────────────

    [Fact]
    public void Strip_bool值true和false混合_合并为同结构()
    {
        var array = Parse("""
            [
              {"active":true,"v":1},
              {"active":false,"v":2},
              {"active":true,"v":3},
              {"active":false,"v":4},
              {"active":true,"v":5}
            ]
            """);

        var result = KeyStripper.Strip(array);

        var merged = Assert.Single(result.OfType<JsonObject>());
        Assert.Equal("[\"active\",\"v\"]", ToJson(merged["keys"]!));
        Assert.Equal(5, Assert.IsType<JsonArray>(merged["values"]!).Count);
    }

    // ── 用例 9：空数组 → 原样 ─────────────────────────

    [Fact]
    public void Strip_空数组_原样返回()
    {
        var array = new JsonArray();

        var result = KeyStripper.Strip(array);

        Assert.Same(array, result);
        Assert.Empty(result);
    }

    // ── 用例 10：嵌套数组/对象 → 不递归 ─────────────────────────

    [Fact]
    public void Strip_嵌套数组字段内部对象_不递归处理()
    {
        var array = Parse("""
            [
              {"name":"A","rows":[{"x":1,"y":2}]},
              {"name":"B","rows":[{"x":1,"y":2}]},
              {"name":"C","rows":[{"x":1,"y":2}]},
              {"name":"D","rows":[{"x":1,"y":2}]},
              {"name":"E","rows":[{"x":1,"y":2}]}
            ]
            """);

        var result = KeyStripper.Strip(array);

        // 顶层 5 个同结构合并
        var merged = Assert.Single(result.OfType<JsonObject>());
        var values = Assert.IsType<JsonArray>(merged["values"]!);
        // 嵌套 rows 数组内部对象不被剥离
        Assert.Equal("""["A",[{"x":1,"y":2}]]""", ToJson(values[0]!));
    }

    // ── 补充：并列键长按出现顺序 ─────────────────────────

    [Fact]
    public void Strip_最长键名并列_按出现顺序取前3()
    {
        // 五个键长度：ab(2)/cd(2)/ef(2)/g(1)/h(1)，>4 字段触发部分剥离，
        // 并列长度 2 的三个键都取（前 3 名恰好是 ab/cd/ef）
        var array = Parse("""
            [
              {"g":1,"h":2,"ab":"a","cd":"c","ef":"e"},
              {"g":1,"h":2,"ab":"a","cd":"c","ef":"e"},
              {"g":1,"h":2,"ab":"a","cd":"c","ef":"e"},
              {"g":1,"h":2,"ab":"a","cd":"c","ef":"e"},
              {"g":1,"h":2,"ab":"a","cd":"c","ef":"e"}
            ]
            """);

        var result = KeyStripper.Strip(array);

        var merged = Assert.IsType<JsonObject>(result[0]);
        Assert.Equal("[\"ab\",\"cd\",\"ef\",\"g\",\"h\"]", ToJson(merged["keys"]!));
    }
}
