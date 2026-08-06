namespace Orange.Ams.Tests;

using System.Text.Json;
using Orange.Ams.Tools;
using Xunit;

/// <summary>
/// ArgumentTruncator 递归截断单元测试。
/// </summary>
public class ArgumentTruncatorTests
{
    [Fact]
    public void LimitZero_ReturnsOriginal()
    {
        var json = """{"content":"hello"}""";
        Assert.Equal(json, ArgumentTruncator.Truncate(json, 0));
    }

    [Fact]
    public void NegativeLimit_ReturnsOriginal()
    {
        var json = """{"content":"hello"}""";
        Assert.Equal(json, ArgumentTruncator.Truncate(json, -1));
    }

    [Fact]
    public void EmptyString_ReturnsOriginal()
    {
        Assert.Equal("", ArgumentTruncator.Truncate("", 10));
    }

    [Fact]
    public void ShortString_NotTruncated()
    {
        // limit=10, 2L=20, len=5 <= 20 不截断
        var json = """{"content":"short"}""";
        Assert.Equal(json, ArgumentTruncator.Truncate(json, 10));
    }

    [Fact]
    public void LongString_TruncatedHeadTail()
    {
        // limit=10, 2L=20, len=50 > 20 截断
        var content = new string('a', 50);
        var json = $$"""{"content":"{{content}}"}""";
        var result = ArgumentTruncator.Truncate(json, 10);
        using var doc = JsonDocument.Parse(result);
        var val = doc.RootElement.GetProperty("content").GetString();
        Assert.Equal(new string('a', 10) + "[框架对你看见的工具调用记录进行了自动压缩，这不是你工具调用的原文，省略了 30 字]" + new string('a', 10), val);
    }

    [Fact]
    public void Boundary_TwoTimesLimit_NotTruncated()
    {
        // limit=10, 2L=20, len=20 == 2L，> 2L 才截断 -> 不截断
        var content = new string('b', 20);
        var json = $$"""{"content":"{{content}}"}""";
        var result = ArgumentTruncator.Truncate(json, 10);
        using var doc = JsonDocument.Parse(result);
        Assert.Equal(content, doc.RootElement.GetProperty("content").GetString());
    }

    [Fact]
    public void NestedObject_RecursiveTruncate()
    {
        var content = new string('c', 50);
        var json = JsonSerializer.Serialize(new { outer = new { inner = content } });
        var result = ArgumentTruncator.Truncate(json, 10);
        using var doc = JsonDocument.Parse(result);
        var val = doc.RootElement.GetProperty("outer").GetProperty("inner").GetString();
        Assert.Contains("省略了 30 字", val);
        Assert.StartsWith(new string('c', 10), val);
        Assert.EndsWith(new string('c', 10), val);
    }

    [Fact]
    public void Array_RecursiveTruncate()
    {
        var content = new string('d', 50);
        var json = $$"""{"items":["{{content}}","short"]}""";
        var result = ArgumentTruncator.Truncate(json, 10);
        using var doc = JsonDocument.Parse(result);
        var arr = doc.RootElement.GetProperty("items");
        Assert.Contains("省略了 30 字", arr[0].GetString());
        Assert.Equal("short", arr[1].GetString());
    }

    [Fact]
    public void NumberBoolNull_NotTruncated()
    {
        var json = """{"n":12345,"b":true,"x":null}""";
        var result = ArgumentTruncator.Truncate(json, 1);
        using var doc = JsonDocument.Parse(result);
        Assert.Equal(12345, doc.RootElement.GetProperty("n").GetInt32());
        Assert.True(doc.RootElement.GetProperty("b").GetBoolean());
        Assert.Equal(JsonValueKind.Null, doc.RootElement.GetProperty("x").ValueKind);
    }

    [Fact]
    public void MultipleFields_OnlyLongOnesTruncated()
    {
        var longContent = new string('e', 50);
        var json = $$"""{"name":"short","data":"{{longContent}}"}""";
        var result = ArgumentTruncator.Truncate(json, 10);
        using var doc = JsonDocument.Parse(result);
        Assert.Equal("short", doc.RootElement.GetProperty("name").GetString());
        Assert.Contains("省略了 30 字", doc.RootElement.GetProperty("data").GetString());
    }

    [Fact]
    public void InvalidJson_ReturnsOriginal()
    {
        var bad = "not a json";
        Assert.Equal(bad, ArgumentTruncator.Truncate(bad, 10));
    }

    [Fact]
    public void Output_IsValidJson()
    {
        var content = new string('f', 100);
        var json = $$"""{"content":"{{content}}"}""";
        var result = ArgumentTruncator.Truncate(json, 10);
        using var doc = JsonDocument.Parse(result);
        Assert.Equal(JsonValueKind.Object, doc.RootElement.ValueKind);
    }

    [Fact]
    public void RealWorld_PlanText_Truncated()
    {
        // 模拟 UpdatePlan 的计划全文入参
        var plan = "# 计划\n\n## 任务1\n实现 A\n\n## 任务2\n实现 B\n" + new string('x', 200);
        var json = JsonSerializer.Serialize(new { content = plan });
        var result = ArgumentTruncator.Truncate(json, 10);
        using var doc = JsonDocument.Parse(result);
        var truncated = doc.RootElement.GetProperty("content").GetString();
        Assert.Contains("省略了", truncated);
        // 截断后长度远小于原文
        Assert.True(truncated!.Length < plan.Length);
    }
}
