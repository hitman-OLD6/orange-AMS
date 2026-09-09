using System.Text.Json;

using Orange.Ams.Tests.TestHelpers;
using Orange.Ams.Tools;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// ToolSchemaBuilder 单元测试——验证 Type → JSON Schema 映射。
/// </summary>
public class ToolSchemaBuilderTests
{
    [Fact]
    public void String_推导为_string类型()
    {
        var param = new ToolParameter("name", "描述", typeof(string));
        var schema = ToolSchemaBuilder.BuildParameterSchema(param);

        Assert.Equal("string", schema.GetProperty("type").GetString());
    }

    [Fact]
    public void Int_推导为_integer类型()
    {
        var param = new ToolParameter("count", "数量", typeof(int));
        var schema = ToolSchemaBuilder.BuildParameterSchema(param);

        Assert.Equal("integer", schema.GetProperty("type").GetString());
    }

    [Fact]
    public void Double_推导为_number类型()
    {
        var param = new ToolParameter("price", "价格", typeof(double));
        var schema = ToolSchemaBuilder.BuildParameterSchema(param);

        Assert.Equal("number", schema.GetProperty("type").GetString());
    }

    [Fact]
    public void Bool_推导为_boolean类型()
    {
        var param = new ToolParameter("flag", "标志", typeof(bool));
        var schema = ToolSchemaBuilder.BuildParameterSchema(param);

        Assert.Equal("boolean", schema.GetProperty("type").GetString());
    }

    [Fact]
    public void Enum_推导为_string加enum约束()
    {
        var param = new ToolParameter("color", "颜色", typeof(TestEnum));
        var schema = ToolSchemaBuilder.BuildParameterSchema(param);

        Assert.Equal("string", schema.GetProperty("type").GetString());
        var enumValues = schema.GetProperty("enum").EnumerateArray()
            .Select(v => v.GetString()).ToList();
        Assert.Contains("Red", enumValues);
        Assert.Contains("Green", enumValues);
        Assert.Contains("Blue", enumValues);
    }

    [Fact]
    public void List_String_推导为_array加items()
    {
        var param = new ToolParameter("items", "列表", typeof(List<string>));
        var schema = ToolSchemaBuilder.BuildParameterSchema(param);

        Assert.Equal("array", schema.GetProperty("type").GetString());
        Assert.Equal("string", schema.GetProperty("items").GetProperty("type").GetString());
    }

    [Fact]
    public void Array_Int_推导为_array加items()
    {
        var param = new ToolParameter("nums", "数组", typeof(int[]));
        var schema = ToolSchemaBuilder.BuildParameterSchema(param);

        Assert.Equal("array", schema.GetProperty("type").GetString());
        Assert.Equal("integer", schema.GetProperty("items").GetProperty("type").GetString());
    }

    [Fact]
    public void Dictionary_String_Int_推导为_object加additionalProperties()
    {
        var param = new ToolParameter("map", "字典", typeof(Dictionary<string, int>));
        var schema = ToolSchemaBuilder.BuildParameterSchema(param);

        Assert.Equal("object", schema.GetProperty("type").GetString());
        Assert.Equal("integer", schema.GetProperty("additionalProperties").GetProperty("type").GetString());
    }

    [Fact]
    public void BuildFunctionSchema_生成完整OpenAI格式()
    {
        var func = new ToolFunctionFromDelegate(
            "test",
            "test_func",
            "测试函数",
            new List<ToolParameter>
            {
                new("a", "参数A", typeof(int)),
                new("b", "参数B", typeof(string), isRequired: false),
            },
            typeof(string),
            (ctx, ct) => Task.FromResult(ToolResult.Success("id", "\"ok\"")));

        var schema = func.FunctionSchema;

        Assert.Equal("function", schema.GetProperty("type").GetString());
        var functionObj = schema.GetProperty("function");
        Assert.Equal("test_test_func", functionObj.GetProperty("name").GetString());
        Assert.Equal("测试函数", functionObj.GetProperty("description").GetString());

        var parameters = functionObj.GetProperty("parameters");
        Assert.Equal("object", parameters.GetProperty("type").GetString());
        Assert.True(parameters.GetProperty("properties").TryGetProperty("a", out _));
        Assert.True(parameters.GetProperty("properties").TryGetProperty("b", out _));
    }

    [Fact]
    public void IsRequired参数出现在required数组()
    {
        var func = new ToolFunctionFromDelegate(
            "test",
            "test_func",
            "测试",
            new List<ToolParameter>
            {
                new("required_param", "必填", typeof(int)),
                new("optional_param", "可选", typeof(string), isRequired: false),
            },
            typeof(string),
            (ctx, ct) => Task.FromResult(ToolResult.Success("id", "\"ok\"")));

        var parameters = func.FunctionSchema.GetProperty("function").GetProperty("parameters");
        var required = parameters.GetProperty("required").EnumerateArray()
            .Select(v => v.GetString()).ToList();

        Assert.Contains("required_param", required);
        Assert.DoesNotContain("optional_param", required);
    }

    [Fact]
    public void Description写入schema()
    {
        var param = new ToolParameter("name", "用户名描述", typeof(string));
        var schema = ToolSchemaBuilder.BuildParameterSchema(param);

        Assert.Equal("用户名描述", schema.GetProperty("description").GetString());
    }
}
