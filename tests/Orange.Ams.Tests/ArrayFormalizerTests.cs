using System.Text.Json.Nodes;

using Orange.Ams.Editing;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 表单化静态 helper 测试（grill/ui-array-formalize）——覆盖：
/// Formalize（等长/不等长报错/非 JsonObject 报错/索引插入/顶层 _count）、
/// Deformalize（键级合并/新增/删除/输出顺序/去 _index）、IsIndexPacked 判定。
/// </summary>
[Collection("ams-tests")]
public class ArrayFormalizerTests
{
    // ═══════════════════════════════════════════
    //  Formalize（方法一）
    // ═══════════════════════════════════════════

    [Fact]
    public void Formalize_等长数组_每项插入索引且顶层记录count()
    {
        var full = new JsonArray
        {
            new JsonObject { ["id"] = "a", ["content"] = "x", ["createdAt"] = "t1" },
            new JsonObject { ["id"] = "b", ["content"] = "y", ["createdAt"] = "t2" },
        };
        var mutable = new JsonArray
        {
            new JsonObject { ["content"] = "x" },
            new JsonObject { ["content"] = "y" },
        };

        var (fullPacked, mutablePacked) = ArrayFormalizer.Formalize(full, mutable);

        // 顶层 count
        Assert.Equal(2, fullPacked[ArrayFormalizer.CountKey]!.GetValue<int>());
        Assert.Equal(2, mutablePacked[ArrayFormalizer.CountKey]!.GetValue<int>());

        // 每项插入 _index（0 递增），原字段保留
        var fullItems = (JsonArray)fullPacked[ArrayFormalizer.ItemsKey]!;
        Assert.Equal(0, fullItems[0]![ArrayFormalizer.IndexKey]!.GetValue<int>());
        Assert.Equal(1, fullItems[1]![ArrayFormalizer.IndexKey]!.GetValue<int>());
        Assert.Equal("a", fullItems[0]!["id"]!.GetValue<string>());

        var mutableItems = (JsonArray)mutablePacked[ArrayFormalizer.ItemsKey]!;
        Assert.Equal(0, mutableItems[0]![ArrayFormalizer.IndexKey]!.GetValue<int>());
        Assert.Equal("y", mutableItems[1]!["content"]!.GetValue<string>());
    }

    [Fact]
    public void Formalize_不等长_抛异常()
    {
        var full = new JsonArray { new JsonObject() };
        var mutable = new JsonArray { new JsonObject(), new JsonObject() };

        Assert.Throws<ArgumentException>(() => ArrayFormalizer.Formalize(full, mutable));
    }

    [Fact]
    public void Formalize_元素非JsonObject_抛异常()
    {
        var full = new JsonArray { "string-element" };
        var mutable = new JsonArray { new JsonObject() };

        Assert.Throws<ArgumentException>(() => ArrayFormalizer.Formalize(full, mutable));
    }

    [Fact]
    public void Formalize_深拷贝不共享引用()
    {
        var full = new JsonArray { new JsonObject { ["id"] = "a" } };
        var mutable = new JsonArray { new JsonObject { ["content"] = "x" } };

        var (fullPacked, _) = ArrayFormalizer.Formalize(full, mutable);
        var packedItem = (JsonObject)((JsonArray)fullPacked[ArrayFormalizer.ItemsKey]!)[0]!;
        packedItem["id"] = "改";

        Assert.Equal("a", full[0]!["id"]!.GetValue<string>()); // 原数组不受影响
    }

    // ═══════════════════════════════════════════
    //  Deformalize（方法二）
    // ═══════════════════════════════════════════

    [Fact]
    public void Deformalize_键级合并_不可变字段保留可变字段覆盖()
    {
        var fullPacked = Pack(
            new JsonObject { ["id"] = "a", ["content"] = "旧", ["desc"] = "旧说明", ["createdAt"] = "t1" },
            new JsonObject { ["id"] = "b", ["content"] = "B", ["createdAt"] = "t2" });
        var mutablePacked = Pack(
            new JsonObject { ["content"] = "新", ["desc"] = "新说明" },
            new JsonObject { ["content"] = "B改" });

        var result = ArrayFormalizer.Deformalize(fullPacked, mutablePacked);

        Assert.Equal(2, result.Count);
        var first = (JsonObject)result[0]!;
        Assert.Equal("a", first["id"]!.GetValue<string>());       // 不可变字段保留
        Assert.Equal("t1", first["createdAt"]!.GetValue<string>()); // 不可变字段保留
        Assert.Equal("新", first["content"]!.GetValue<string>());   // 可变字段被覆盖
        Assert.Equal("新说明", first["desc"]!.GetValue<string>());
        Assert.Equal("B改", result[1]!["content"]!.GetValue<string>());
    }

    [Fact]
    public void Deformalize_新增索引_仅可变字段()
    {
        var fullPacked = Pack(new JsonObject { ["id"] = "a", ["content"] = "A" });
        var mutablePacked = Pack(
            new JsonObject { ["content"] = "A" },
            new JsonObject { ["content"] = "新增" }); // _index=1 原数组没有 → 新增项

        var result = ArrayFormalizer.Deformalize(fullPacked, mutablePacked);

        Assert.Equal(2, result.Count);
        var added = (JsonObject)result[1]!;
        Assert.Equal("新增", added["content"]!.GetValue<string>());
        Assert.False(added.ContainsKey("id")); // 新增项仅可变字段
    }

    [Fact]
    public void Deformalize_原数组有而可变缺失_删除()
    {
        var fullPacked = Pack(
            new JsonObject { ["id"] = "a", ["content"] = "A" },
            new JsonObject { ["id"] = "b", ["content"] = "B" });
        var mutablePacked = Pack(new JsonObject { ["content"] = "A" }); // 仅保留 index=0

        var result = ArrayFormalizer.Deformalize(fullPacked, mutablePacked);

        Assert.Single(result); // index=1 的 b 被删除
        Assert.Equal("a", result[0]!["id"]!.GetValue<string>());
    }

    [Fact]
    public void Deformalize_输出顺序等于可变数组顺序_且无索引键()
    {
        var fullPacked = Pack(
            new JsonObject { ["id"] = "a", ["content"] = "A" },
            new JsonObject { ["id"] = "b", ["content"] = "B" },
            new JsonObject { ["id"] = "c", ["content"] = "C" });
        // 可变数组乱序排列：index=2, index=0（index=1 被删除）
        var mutableArr = new JsonArray();
        mutableArr.Add(new JsonObject { [ArrayFormalizer.IndexKey] = 2, ["content"] = "C改" });
        mutableArr.Add(new JsonObject { [ArrayFormalizer.IndexKey] = 0, ["content"] = "A改" });
        var mutablePacked = new JsonObject
        {
            [ArrayFormalizer.CountKey] = 2,
            [ArrayFormalizer.ItemsKey] = mutableArr,
        };

        var result = ArrayFormalizer.Deformalize(fullPacked, mutablePacked);

        Assert.Equal(2, result.Count);
        Assert.Equal("c", result[0]!["id"]!.GetValue<string>()); // 顺序按可变数组
        Assert.Equal("a", result[1]!["id"]!.GetValue<string>());
        foreach (var item in result)
        {
            Assert.False(((JsonObject)item!).ContainsKey(ArrayFormalizer.IndexKey));
        }
    }

    // ═══════════════════════════════════════════
    //  IsIndexPacked 判定
    // ═══════════════════════════════════════════

    [Fact]
    public void IsIndexPacked_正确识别与拒绝()
    {
        var packed = Pack(new JsonObject { ["x"] = 1 });
        Assert.True(ArrayFormalizer.IsIndexPacked(packed));

        Assert.False(ArrayFormalizer.IsIndexPacked(null));
        Assert.False(ArrayFormalizer.IsIndexPacked(new JsonObject { ["x"] = 1 }));
        Assert.False(ArrayFormalizer.IsIndexPacked(new JsonObject { ["_count"] = "not-number" }));
        Assert.False(ArrayFormalizer.IsIndexPacked(new JsonObject { ["_count"] = 1 }));
        // _items 存在但首项无 _index
        var bad = new JsonObject
        {
            [ArrayFormalizer.CountKey] = 1,
            [ArrayFormalizer.ItemsKey] = new JsonArray { new JsonObject { ["x"] = 1 } },
        };
        Assert.False(ArrayFormalizer.IsIndexPacked(bad));
    }

    /// <summary>构造索引包装：为 items 分配顺序 _index。</summary>
    private static JsonObject Pack(params JsonObject[] items)
    {
        var arr = new JsonArray();
        for (int i = 0; i < items.Length; i++)
        {
            var clone = items[i].DeepClone() as JsonObject ?? new JsonObject();
            clone[ArrayFormalizer.IndexKey] = i;
            arr.Add(clone);
        }
        return new JsonObject
        {
            [ArrayFormalizer.CountKey] = items.Length,
            [ArrayFormalizer.ItemsKey] = arr,
        };
    }
}
