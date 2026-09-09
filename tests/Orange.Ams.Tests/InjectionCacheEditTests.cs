using System.Text.Json.Nodes;

using Orange.Ams.Context;
using Orange.Ams.Editing;
using Orange.Ams.Modules;
using Orange.Ams.Skills;
using Orange.Ams.Tests.TestHelpers;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 注入缓存 + 外部可编辑测试——覆盖：
/// SkillModule（首次建缓存/失效重建/失败回退/缓存优先/旧存档迁移/快照）、
/// MemoryModule（建缓存/失效重建/编辑不回写源/快照）、
/// HardInfoTableModule（快照往返/身份保留/增删）、PlanDocumentModule（快照往返）。
/// </summary>
[Collection("ams-tests")]
public class InjectionCacheEditTests
{
    private readonly TestTempDirFixture _fixture;

    public InjectionCacheEditTests(TestTempDirFixture fixture)
    {
        _fixture = fixture;
    }

    // ═══════════════════════════════════════════
    //  SkillModule 注入缓存
    // ═══════════════════════════════════════════

    [Fact]
    public void SkillModule_首次Build_缓存为空_从源建立缓存()
    {
        try
        {
            SkillRegistry.Register(new FileSkillEntry("s1", "新名", "desc", "/x/s1.md") { Content = "新正文" });
            var module = new SkillModule("s1", "旧名", ""); // 空缓存 → 首次 build 从源拉取
            var ops = new ContextOperationContainer();

            module.Build(ops, new BuildContext());

            Assert.Equal("新正文", module.CachedContent);
            Assert.Equal("新名", module.SkillName);
            Assert.False(module.CacheInvalidated);
            Assert.Single(ops.Operations.OfType<InjectOperation>());
        }
        finally
        {
            SkillRegistry.Unregister("s1");
        }
    }

    [Fact]
    public void SkillModule_失效重建_文件型_刷新缓存并清除标记()
    {
        try
        {
            SkillRegistry.Register(new FileSkillEntry("s1", "名", "desc", "/x/s1.md") { Content = "正文v1" });
            var module = new SkillModule("s1", "名", "");
            module.Build(new ContextOperationContainer(), new BuildContext());
            Assert.Equal("正文v1", module.CachedContent);

            // 源更新 + 用户标记失效 → 下次 build 重建
            SkillRegistry.Register(new FileSkillEntry("s1", "名2", "desc", "/x/s1.md") { Content = "正文v2" });
            module.CacheInvalidated = true;
            module.Build(new ContextOperationContainer(), new BuildContext());

            Assert.Equal("正文v2", module.CachedContent);
            Assert.Equal("名2", module.SkillName);
            Assert.False(module.CacheInvalidated); // 重建后自动清除标记
        }
        finally
        {
            SkillRegistry.Unregister("s1");
        }
    }

    [Fact]
    public void SkillModule_失效重建失败_源不可用_保留旧缓存并清除标记()
    {
        try
        {
            SkillRegistry.Register(new FileSkillEntry("s1", "名", "desc", "/x/s1.md") { Content = "正文v1" });
            var module = new SkillModule("s1", "名", "正文v1");
            SkillRegistry.Unregister("s1"); // 源消失（注册表无该 skill）

            module.CacheInvalidated = true;
            module.Build(new ContextOperationContainer(), new BuildContext());

            Assert.Equal("正文v1", module.CachedContent); // 保留旧缓存注入
            Assert.False(module.CacheInvalidated);        // 清除标记避免重复尝试
        }
        finally
        {
            SkillRegistry.Unregister("s1");
        }
    }

    [Fact]
    public void SkillModule_缓存非空_不重建_不访问源()
    {
        try
        {
            SkillRegistry.Register(new FileSkillEntry("s1", "源名", "desc", "/x/s1.md") { Content = "源正文" });
            var module = new SkillModule("s1", "缓存名", "缓存正文"); // 缓存非空（如读档恢复/用户编辑）

            module.Build(new ContextOperationContainer(), new BuildContext());

            Assert.Equal("缓存正文", module.CachedContent); // 不访问源
            Assert.Equal("缓存名", module.SkillName);
        }
        finally
        {
            SkillRegistry.Unregister("s1");
        }
    }

    [Fact]
    public void SkillModule_旧存档迁移_formattedContent回填为缓存()
    {
        var oldArchive = new JsonObject
        {
            ["skillId"] = "s1",
            ["skillName"] = "名",
            ["formattedContent"] = "旧内容", // 旧存档键（无 cachedContent）
        };
        var module = new SkillModule();

        module.Deserialize(oldArchive);

        Assert.Equal("s1", module.SkillId);
        Assert.Equal("旧内容", module.CachedContent);
        Assert.False(module.CacheInvalidated);
    }

    [Fact]
    public void SkillModule_快照往返()
    {
        var module = new SkillModule("s1", "名", "缓存内容");
        var snap = module.WriteSnapshot().ToJsonObject();

        snap["skillName"] = "新名";
        snap["cachedContent"] = "新内容";
        snap["cacheInvalidated"] = true;
        module.ApplySnapshot(new EditSnapshotReader(snap));

        Assert.Equal("新名", module.SkillName);
        Assert.Equal("新内容", module.CachedContent);
        Assert.True(module.CacheInvalidated);
    }

    // ═══════════════════════════════════════════
    //  MemoryModule 注入缓存
    // ═══════════════════════════════════════════

    [Fact]
    public void MemoryModule_首次Build_从源建立缓存()
    {
        var ws = _fixture.CreateTempDir("memcache");
        var svc = MemoryFileService.FromWorkspace(ws);
        svc.WriteLogMemory("mem-1", "标题", "需求", "实现", "过程", "结果");
        svc.WriteWorkMemory("mem-1", "工作记忆全文");
        var module = new MemoryModule("mem-1", Path.Combine(ws, ".ams", "memory"), "标题");
        module.MarkCommitted();

        module.Build(new ContextOperationContainer(), new BuildContext());

        Assert.Contains("工作记忆全文", module.CachedContent);
        Assert.Contains("[Memory", module.CachedContent);
    }

    [Fact]
    public void MemoryModule_失效重建_重新读源并清除标记()
    {
        var ws = _fixture.CreateTempDir("memcache");
        var svc = MemoryFileService.FromWorkspace(ws);
        svc.WriteLogMemory("mem-1", "标题", "需求", "实现", "过程", "结果");
        svc.WriteWorkMemory("mem-1", "工作记忆v1");
        var module = new MemoryModule("mem-1", Path.Combine(ws, ".ams", "memory"), "标题");
        module.MarkCommitted();
        module.Build(new ContextOperationContainer(), new BuildContext());
        Assert.Contains("工作记忆v1", module.CachedContent);

        // 源更新 + 标记失效 → 下次 build 重建
        svc.WriteWorkMemory("mem-1", "工作记忆v2");
        module.CacheInvalidated = true;
        module.Build(new ContextOperationContainer(), new BuildContext());

        Assert.Contains("工作记忆v2", module.CachedContent);
        Assert.False(module.CacheInvalidated);
    }

    [Fact]
    public void MemoryModule_编辑缓存_不回写源文件()
    {
        var ws = _fixture.CreateTempDir("memcache");
        var svc = MemoryFileService.FromWorkspace(ws);
        svc.WriteLogMemory("mem-1", "标题", "需求", "实现", "过程", "结果");
        svc.WriteWorkMemory("mem-1", "工作记忆全文");
        var module = new MemoryModule("mem-1", Path.Combine(ws, ".ams", "memory"), "标题");
        module.MarkCommitted();
        module.Build(new ContextOperationContainer(), new BuildContext());

        // 外部编辑缓存（模拟 UI Apply）
        var snap = module.WriteSnapshot().ToJsonObject();
        snap["cachedContent"] = "编辑后的注入文本";
        module.ApplySnapshot(new EditSnapshotReader(snap));

        Assert.Equal("编辑后的注入文本", module.CachedContent);
        // 源文件不变（缓存是独立注入层副本）
        Assert.Equal("工作记忆全文", svc.ReadWorkMemory("mem-1"));
        var log = svc.ReadLogMemory("mem-1");
        Assert.NotNull(log);
        Assert.Equal("需求", log!.Requirement);
    }

    [Fact]
    public void MemoryModule_快照往返()
    {
        var module = new MemoryModule("mem-1", "/root/.ams/memory", "标题");
        var snap = module.WriteSnapshot().ToJsonObject();

        snap["title"] = "新标题";
        snap["cachedContent"] = "新缓存";
        snap["cacheInvalidated"] = true;
        module.ApplySnapshot(new EditSnapshotReader(snap));

        Assert.Equal("新标题", module.Title);
        Assert.Equal("新缓存", module.CachedContent);
        Assert.True(module.CacheInvalidated);
    }

    // ═══════════════════════════════════════════
    //  HardInfoTableModule 外部可编辑
    // ═══════════════════════════════════════════

    [Fact]
    public void HardInfoTableModule_快照往返_编辑保留身份字段()
    {
        var m = new HardInfoTableModule();
        var e1 = m.Upsert("h1", "内容1", "说明1", "kind1");
        var e2 = m.Upsert(null, "内容2", "说明2", null);
        Assert.NotNull(e2.HardInfoId);

        var snap = m.WriteSnapshot().ToJsonObject();
        // 双数组协议：entries 与 entriesMutable 均为索引包装（grill/ui-array-formalize）
        Assert.True(ArrayFormalizer.IsIndexPacked((JsonObject?)snap["entries"]));
        Assert.True(ArrayFormalizer.IsIndexPacked((JsonObject?)snap["entriesMutable"]));
        var mutablePacked = (JsonObject)snap["entriesMutable"]!;
        var mutableArr = (JsonArray)mutablePacked[ArrayFormalizer.ItemsKey]!;
        Assert.Equal(2, mutableArr.Count);
        // 编辑第一项的可变字段（content/desc）
        ((JsonObject)mutableArr[0]!)["content"] = "修改后内容";
        ((JsonObject)mutableArr[0]!)["desc"] = "修改后说明";

        // 保存流程：Deformalize 写回 entries（entriesMutable 保持原值）
        snap["entries"] = ArrayFormalizer.Deformalize((JsonObject)snap["entries"]!, mutablePacked);

        m.ApplySnapshot(new EditSnapshotReader(snap));

        var entries = m.Entries;
        Assert.Equal(2, entries.Count);
        Assert.Equal("修改后内容", entries[0].Content);
        Assert.Equal("修改后说明", entries[0].Desc);
        Assert.Equal("kind1", entries[0].Kind);
        Assert.Equal(e1.HardInfoId, entries[0].HardInfoId); // 身份字段保留
        Assert.Equal(e1.CreatedAt, entries[0].CreatedAt);   // createdAt 保留
        Assert.Equal(e2.HardInfoId, entries[1].HardInfoId);
    }

    [Fact]
    public void HardInfoTableModule_新增与删除条目()
    {
        var m = new HardInfoTableModule();
        m.Upsert("h1", "内容1", "说明1", null);
        m.Upsert("h2", "内容2", "说明2", null);

        var snap = m.WriteSnapshot().ToJsonObject();
        var fullPacked = (JsonObject)snap["entries"]!;
        var mutablePacked = (JsonObject)snap["entriesMutable"]!;
        var mutableArr = (JsonArray)mutablePacked[ArrayFormalizer.ItemsKey]!;
        // 删除 h2（移除可变数组第二项，带 _index 一起删）
        mutableArr.RemoveAt(1);
        mutablePacked[ArrayFormalizer.CountKey] = mutableArr.Count;
        // 新增（分配新 _index = max+1 = 2）
        mutableArr.Add(new JsonObject
        {
            [ArrayFormalizer.IndexKey] = 2,
            ["content"] = "新增内容",
            ["desc"] = "新增说明",
        });
        mutablePacked[ArrayFormalizer.CountKey] = mutableArr.Count;

        snap["entries"] = ArrayFormalizer.Deformalize(fullPacked, mutablePacked);

        m.ApplySnapshot(new EditSnapshotReader(snap));

        var entries = m.Entries;
        Assert.Equal(2, entries.Count);
        Assert.Equal("新增内容", entries[1].Content);
        Assert.DoesNotContain(entries, e => e.HardInfoId == "h2");
        Assert.False(string.IsNullOrEmpty(entries[1].HardInfoId));
    }

    [Fact]
    public void HardInfoTableModule_空内容条目_Apply跳过()
    {
        var m = new HardInfoTableModule();
        m.Upsert("h1", "内容1", "说明1", null);

        var snap = m.WriteSnapshot().ToJsonObject();
        var fullPacked = (JsonObject)snap["entries"]!;
        var mutablePacked = (JsonObject)snap["entriesMutable"]!;
        var mutableArr = (JsonArray)mutablePacked[ArrayFormalizer.ItemsKey]!;
        mutableArr.Add(new JsonObject
        {
            [ArrayFormalizer.IndexKey] = 1,
            ["content"] = "",
            ["desc"] = "",
        });
        mutablePacked[ArrayFormalizer.CountKey] = mutableArr.Count;

        snap["entries"] = ArrayFormalizer.Deformalize(fullPacked, mutablePacked);

        m.ApplySnapshot(new EditSnapshotReader(snap));

        Assert.Single(m.Entries); // 空 content 条目被跳过
    }

    // ═══════════════════════════════════════════
    //  PlanDocumentModule 外部可编辑
    // ═══════════════════════════════════════════

    [Fact]
    public void PlanDocumentModule_快照往返()
    {
        var m = new PlanDocumentModule();
        m.SetPlan("计划全文");

        var snap = m.WriteSnapshot().ToJsonObject();
        snap["planText"] = "修改后计划";
        m.ApplySnapshot(new EditSnapshotReader(snap));

        Assert.Equal("修改后计划", m.GetPlan());
    }
}
