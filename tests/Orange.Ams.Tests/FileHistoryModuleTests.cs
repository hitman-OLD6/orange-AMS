using Orange.Ams.Modules;
using Orange.Ams.Tests.TestHelpers;
using Xunit;

using SubAgentBackendModule = Orange.Ams.SubAgentBackendModule;

namespace Orange.Ams.Tests;

/// <summary>
/// FileHistoryModule 测试——覆盖 ApplyOperation（首编基线/外来修改补丁）、
/// UndoFile（权限校验/逆操作写盘/redo 入栈）、UndoDelegation（权限/批量）、
/// ListOperations 与 GetVisibleTools 三态可见性。
/// </summary>
public class FileHistoryModuleTests : IDisposable
{
    private readonly string _tempRoot =
        Path.Combine(Path.GetTempPath(), "ams-fhm-" + Guid.NewGuid().ToString("N"));

    public FileHistoryModuleTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
            Directory.Delete(_tempRoot, recursive: true);
    }

    private Agent CreateAgent() => TestAgentFactory.CreateWithWorkspaceRoot(_tempRoot);

    private FileHistoryModule GetModule(Agent agent)
    {
        var module = agent.GetModule<FileHistoryModule>();
        Assert.NotNull(module);
        return module!;
    }

    /// <summary>覆盖写入操作：Patch=修改前内容（与 WriteFile 工具行为一致）。</summary>
    private static FileOperation WriteOp(string agentId, string? delegationId, string content, string? patch)
        => new()
        {
            Type = OperationType.Write,
            Content = content,
            Patch = patch,
            AgentId = agentId,
            DelegationId = delegationId,
        };

    private FileOperationStack LoadStack(string filePath)
        => FileOperationStore.GetInstance(_tempRoot).Load(filePath)!;

    // ═══════════════════════════════════════════
    //  ApplyOperation：首编基线 + 外来修改补丁
    // ═══════════════════════════════════════════

    [Fact]
    public void ApplyOperation_首编基线_未跟踪文件首次编辑直接Push()
    {
        var agent = CreateAgent();
        var module = GetModule(agent);
        var file = Path.Combine(_tempRoot, "a.txt");
        File.WriteAllText(file, "base");

        var ok = module.ApplyOperation(file, WriteOp(agent.Id.ToString("N"), null, "new", "base"), "base");

        Assert.True(ok);
        var stack = LoadStack(file);
        Assert.Single(stack.UndoStack);
        Assert.Equal(OperationType.Write, stack.UndoStack[0].Type);
        // 首编基线后 Push Write：预期状态 = 新内容
        Assert.Equal("new", stack.LastKnownState);
        // 无外来修改 → 不产生 ExternalPatch
        Assert.All(stack.UndoStack, op => Assert.NotEqual(OperationType.ExternalPatch, op.Type));
    }

    [Fact]
    public void ApplyOperation_外来修改_自动生成ExternalPatch()
    {
        var agent = CreateAgent();
        var module = GetModule(agent);
        var file = Path.Combine(_tempRoot, "b.txt");
        File.WriteAllText(file, "base");
        var agentId = agent.Id.ToString("N");

        // 第一次操作：基线 + Push Write("v1")
        Assert.True(module.ApplyOperation(file, WriteOp(agentId, null, "v1", "base"), "base"));
        // 外部修改磁盘（绕过框架）
        File.WriteAllText(file, "external");

        // 第二次操作：磁盘与预期不一致 → 自动 Push ExternalPatch 再 Push Write("v2")
        Assert.True(module.ApplyOperation(file, WriteOp(agentId, null, "v2", "external"), "external"));

        var stack = LoadStack(file);
        // 栈底→栈顶：Write(v1) → ExternalPatch(base→external) → Write(v2)
        Assert.Equal(3, stack.UndoStack.Count);
        Assert.Equal(OperationType.Write, stack.UndoStack[0].Type);
        Assert.Equal(OperationType.ExternalPatch, stack.UndoStack[1].Type);
        Assert.Equal(OperationType.Write, stack.UndoStack[2].Type);

        var patch = stack.UndoStack[1];
        Assert.Equal("v1", patch.Patch);        // 检测前文本（预期值 = 上次操作后的 LastKnownState）
        Assert.Equal("external", patch.Content); // 磁盘最新文本
        Assert.Equal(agentId, patch.AgentId);
        Assert.Null(patch.DelegationId); // ExternalPatch 不归属委托
        Assert.Equal("v2", stack.LastKnownState);
    }

    [Fact]
    public void ApplyOperation_磁盘与预期一致_不产生补丁()
    {
        var agent = CreateAgent();
        var module = GetModule(agent);
        var file = Path.Combine(_tempRoot, "c.txt");
        File.WriteAllText(file, "base");
        var agentId = agent.Id.ToString("N");

        Assert.True(module.ApplyOperation(file, WriteOp(agentId, null, "v1", "base"), "base"));
        // 磁盘仍为 "v1"（与预期一致）
        Assert.True(module.ApplyOperation(file, WriteOp(agentId, null, "v2", "v1"), "v1"));

        var stack = LoadStack(file);
        Assert.Equal(2, stack.UndoStack.Count);
        Assert.All(stack.UndoStack, op => Assert.NotEqual(OperationType.ExternalPatch, op.Type));
    }

    // ═══════════════════════════════════════════
    //  UndoFile：权限校验 + 逆操作写盘 + redo 入栈
    // ═══════════════════════════════════════════

    [Fact]
    public void UndoFile_无记录_返回错误()
    {
        var agent = CreateAgent();
        var module = GetModule(agent);
        var file = Path.Combine(_tempRoot, "norec.txt");
        File.WriteAllText(file, "content");

        var (restored, error) = module.UndoFile(file, agent.Id.ToString("N"));

        Assert.Null(restored);
        Assert.NotNull(error);
        Assert.Contains("没有可撤销", error);
    }

    [Fact]
    public void UndoFile_栈顶不属于当前agent_拒绝()
    {
        var agent = CreateAgent();
        var module = GetModule(agent);
        var file = Path.Combine(_tempRoot, "perm.txt");
        File.WriteAllText(file, "base");

        // 另一 agent 写入：模拟 WriteFile 已写磁盘 + 投递操作
        File.WriteAllText(file, "new");
        Assert.True(module.ApplyOperation(file, WriteOp("other-agent", null, "new", "base"), "base"));

        var (restored, error) = module.UndoFile(file, agent.Id.ToString("N"));

        Assert.Null(restored);
        Assert.NotNull(error);
        Assert.Contains("不属于当前 agent", error);
        // 磁盘未被改动
        Assert.Equal("new", File.ReadAllText(file));
        Assert.Single(LoadStack(file).UndoStack);
    }

    [Fact]
    public void UndoFile_撤销Write_磁盘恢复_出栈并入redo()
    {
        var agent = CreateAgent();
        var module = GetModule(agent);
        var file = Path.Combine(_tempRoot, "u.txt");
        File.WriteAllText(file, "base");
        var agentId = agent.Id.ToString("N");

        Assert.True(module.ApplyOperation(file, WriteOp(agentId, null, "new", "base"), "base"));
        File.WriteAllText(file, "new"); // 模拟 WriteFile 已写磁盘

        var (restored, error) = module.UndoFile(file, agentId);

        Assert.Null(error);
        Assert.NotNull(restored);
        Assert.Equal("base", File.ReadAllText(file));

        var stack = LoadStack(file);
        Assert.Empty(stack.UndoStack);
        Assert.Single(stack.RedoStack);
        Assert.Equal(OperationType.UndoWrite, stack.RedoStack[0].Type);
        // 逆操作后预期状态 = 恢复内容
        Assert.Equal("base", stack.LastKnownState);
    }

    [Fact]
    public void UndoFile_撤销Delete_重建文件()
    {
        var agent = CreateAgent();
        var module = GetModule(agent);
        var file = Path.Combine(_tempRoot, "del.txt");
        File.WriteAllText(file, "deleted-content");
        var agentId = agent.Id.ToString("N");

        var deleteOp = new FileOperation
        {
            Type = OperationType.Delete,
            Patch = "deleted-content",
            AgentId = agentId,
            DelegationId = null,
        };
        Assert.True(module.ApplyOperation(file, deleteOp, "deleted-content"));
        File.Delete(file); // 模拟 DeleteFile 已删除磁盘文件

        var (restored, error) = module.UndoFile(file, agentId);

        Assert.Null(error);
        Assert.Equal("deleted-content", File.ReadAllText(file));
        Assert.Equal(OperationType.UndoDelete, LoadStack(file).RedoStack[0].Type);
    }

    // ═══════════════════════════════════════════
    //  UndoDelegation：权限 + 批量撤销
    // ═══════════════════════════════════════════

    [Fact]
    public void UndoDelegation_无权限_拒绝()
    {
        var agent = CreateAgent(); // 无任何委托后端
        var module = GetModule(agent);

        var (count, messages) = module.UndoDelegation("nonexistent-del", agent);

        Assert.Equal(0, count);
        Assert.Contains(messages, m => m.StartsWith("无权限", StringComparison.Ordinal));
    }

    [Fact]
    public void UndoDelegation_父agent_批量撤销委托产生的操作()
    {
        var parent = CreateAgent();
        var module = GetModule(parent);

        // 注册委托后端（DelegationId = "del-1"）并重建映射（GetBackends 依赖 _backends）
        var backend = new SubAgentBackendModule("del-1", "CodeAnalysis", "CodeAnalyzerRole");
        parent.RegisterBackendModule(backend);
        parent.DelegationHandler!.RebuildMappings(parent);
        Assert.Contains(backend, parent.DelegationHandler!.GetBackends());

        var file1 = Path.Combine(_tempRoot, "f1.txt");
        var file2 = Path.Combine(_tempRoot, "f2.txt");
        File.WriteAllText(file1, "base1");
        File.WriteAllText(file2, "base2");

        // 子 agent（ChildAgentId 匹配）经委托修改两个文件：模拟 WriteFile 已写磁盘 + 投递操作
        var childAgentId = Guid.NewGuid();
        backend.ChildAgentId = childAgentId;
        var childId = childAgentId.ToString("N");
        File.WriteAllText(file1, "new1");
        File.WriteAllText(file2, "new2");
        Assert.True(module.ApplyOperation(file1, WriteOp(childId, "del-1", "new1", "base1"), "base1"));
        Assert.True(module.ApplyOperation(file2, WriteOp(childId, "del-1", "new2", "base2"), "base2"));

        // 父 agent 委托级撤销
        var (count, messages) = module.UndoDelegation("del-1", parent);

        Assert.Equal(2, count);
        Assert.Contains(messages, m => m.Contains("f1.txt"));
        Assert.Contains(messages, m => m.Contains("f2.txt"));
        Assert.Equal("base1", File.ReadAllText(file1));
        Assert.Equal("base2", File.ReadAllText(file2));
        Assert.Empty(LoadStack(file1).UndoStack);
        Assert.Empty(LoadStack(file2).UndoStack);
        Assert.Single(LoadStack(file1).RedoStack);
        Assert.Single(LoadStack(file2).RedoStack);
    }

    [Fact]
    public void UndoDelegation_栈顶不匹配的文件_跳过()
    {
        var parent = CreateAgent();
        var module = GetModule(parent);
        var backend = new SubAgentBackendModule("del-2", "CodeAnalysis", "CodeAnalyzerRole");
        parent.RegisterBackendModule(backend);
        parent.DelegationHandler!.RebuildMappings(parent);

        var file = Path.Combine(_tempRoot, "mixed.txt");
        File.WriteAllText(file, "base");
        var parentId = parent.Id.ToString("N");

        // 先 child 操作（委托 del-2），后 parent 自己的操作（栈顶无委托）→ 委托撤销应跳过
        File.WriteAllText(file, "parent-edit");
        Assert.True(module.ApplyOperation(file, WriteOp(parentId, "del-2", "child-edit", "base"), "base"));
        Assert.True(module.ApplyOperation(file, WriteOp(parentId, null, "parent-edit", "child-edit"), "child-edit"));

        var (count, messages) = module.UndoDelegation("del-2", parent);

        Assert.Equal(0, count);
        // 磁盘不变，操作保留
        Assert.Equal("parent-edit", File.ReadAllText(file));
        Assert.Equal(2, LoadStack(file).UndoStack.Count);
        Assert.Contains(messages, m => m.Contains("未找到", StringComparison.Ordinal));
    }

    // ═══════════════════════════════════════════
    //  ListOperations：摘要不含内容
    // ═══════════════════════════════════════════

    [Fact]
    public void ListOperations_列出全部与单文件_摘要不含内容()
    {
        var agent = CreateAgent();
        var module = GetModule(agent);
        var agentId = agent.Id.ToString("N");
        var file = Path.Combine(_tempRoot, "list.txt");
        File.WriteAllText(file, "base");

        Assert.True(module.ApplyOperation(file, WriteOp(agentId, "del-9", "new", "base"), "base"));

        var all = module.ListOperations(null);
        Assert.Single(all);
        Assert.Equal(OperationType.Write.ToString(), all[0].Summary.Type);
        Assert.Equal(agentId, all[0].Summary.AgentId);
        Assert.Equal("del-9", all[0].Summary.DelegationId);

        var single = module.ListOperations(file);
        Assert.Single(single);
        Assert.Equal(file, single[0].FilePath);

        var missing = module.ListOperations(Path.Combine(_tempRoot, "nope.txt"));
        Assert.Empty(missing);
    }

    // ═══════════════════════════════════════════
    //  GetVisibleTools：三态可见性
    // ═══════════════════════════════════════════

    [Fact]
    public void GetVisibleTools_无记录无委托_空集()
    {
        var agent = CreateAgent();
        var module = GetModule(agent);

        Assert.Empty(module.GetVisibleTools());
    }

    [Fact]
    public void GetVisibleTools_有记录_包含撤销与列出()
    {
        var agent = CreateAgent();
        var module = GetModule(agent);
        var file = Path.Combine(_tempRoot, "vis.txt");
        File.WriteAllText(file, "base");
        Assert.True(module.ApplyOperation(file, WriteOp(agent.Id.ToString("N"), null, "new", "base"), "base"));

        var tools = module.GetVisibleTools();

        Assert.Contains("ams_UndoFileChange", tools);
        Assert.Contains("ams_ListFileOperations", tools);
        Assert.DoesNotContain("UndoDelegation", tools);
    }

    [Fact]
    public void GetVisibleTools_有活跃委托_叠加UndoDelegation()
    {
        var agent = CreateAgent();
        var module = GetModule(agent);
        var backend = new SubAgentBackendModule("del-3", "CodeAnalysis", "CodeAnalyzerRole");
        agent.RegisterBackendModule(backend);
        agent.DelegationHandler!.RebuildMappings(agent);

        var tools = module.GetVisibleTools();

        Assert.Contains("ams_UndoDelegation", tools);
        // 无操作记录时仍不显示撤销/列出
        Assert.DoesNotContain("ams_UndoFileChange", tools);
        Assert.DoesNotContain("ams_ListFileOperations", tools);
    }
}
