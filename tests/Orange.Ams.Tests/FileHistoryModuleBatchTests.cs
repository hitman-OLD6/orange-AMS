using Orange.Ams.Modules;
using Orange.Ams.Tests.TestHelpers;
using Xunit;

using SubAgentBackendModule = Orange.Ams.SubAgentBackendModule;

namespace Orange.Ams.Tests;

/// <summary>
/// FileHistoryModule 批量能力测试（S13）——覆盖撤销作用域收集（ResolveUndoScope）、
/// 批量撤销引擎（BatchUndo from/pathPrefix/越权挡路、UndoLast）、Redo（单文件/全局）、
/// 委托递归撤销（UndoDelegation recursive）、元信息展示（ToolName/Description/CanUndo、旧镜像容错）。
/// </summary>
public class FileHistoryModuleBatchTests : IDisposable
{
    private readonly string _tempRoot =
        Path.Combine(Path.GetTempPath(), "ams-fhmb-" + Guid.NewGuid().ToString("N"));

    public FileHistoryModuleBatchTests()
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

    private static FileOperation WriteOp(string agentId, string? delegationId, string content, string? patch,
        DateTime? timestamp = null, string? toolName = null)
        => new()
        {
            Type = OperationType.Write,
            Content = content,
            Patch = patch,
            AgentId = agentId,
            DelegationId = delegationId,
            ToolName = toolName ?? "WriteFile",
            Timestamp = timestamp ?? DateTime.UtcNow,
        };

    private FileOperationStack LoadStack(string filePath)
        => FileOperationStore.GetInstance(_tempRoot).Load(filePath)!;

    /// <summary>注册直接委托后端并重建映射（GetBackends 依赖 _backends）。</summary>
    private static SubAgentBackendModule RegisterBackend(Agent parent, string delegationId, Guid childAgentId)
    {
        var backend = new SubAgentBackendModule(delegationId, "CodeAnalysis", "CodeAnalyzerRole")
        {
            ChildAgentId = childAgentId,
        };
        parent.RegisterBackendModule(backend);
        parent.DelegationHandler!.RebuildMappings(parent);
        return backend;
    }

    // ═══════════════════════════════════════════
    //  ResolveUndoScope：委托子树 DFS
    // ═══════════════════════════════════════════

    [Fact]
    public void ResolveUndoScope_多级委托_收集全部agent与delegation()
    {
        var parent = CreateAgent();
        var child = CreateAgent();
        var grandchild = CreateAgent();

        RegisterBackend(parent, "del-1", child.Id);
        RegisterBackend(child, "del-2", grandchild.Id);

        var (agentIds, delegationIds) = FileHistoryModule.ResolveUndoScope(parent);

        Assert.Contains(parent.Id.ToString("N"), agentIds);
        Assert.Contains(child.Id.ToString("N"), agentIds);
        Assert.Contains(grandchild.Id.ToString("N"), agentIds);
        Assert.Contains("del-1", delegationIds);
        Assert.Contains("del-2", delegationIds);
    }

    [Fact]
    public void ResolveUndoScope_子agent_作用域不含父agent()
    {
        var parent = CreateAgent();
        var child = CreateAgent();
        RegisterBackend(parent, "del-1", child.Id);

        // 子 agent 作用域 = 自己 + 自己的后代；不含父
        var (agentIds, _) = FileHistoryModule.ResolveUndoScope(child);

        Assert.Contains(child.Id.ToString("N"), agentIds);
        Assert.DoesNotContain(parent.Id.ToString("N"), agentIds);
    }

    [Fact]
    public void ResolveUndoScope_已销毁子agent_委托链截断不崩溃()
    {
        var parent = CreateAgent();
        var phantomChild = Guid.NewGuid(); // 不在注册表
        RegisterBackend(parent, "del-1", phantomChild);

        var (agentIds, delegationIds) = FileHistoryModule.ResolveUndoScope(parent);

        // 活跃委托本身仍收集；phantom 后代不进入 agentIds，不抛异常
        Assert.Contains(parent.Id.ToString("N"), agentIds);
        Assert.Contains("del-1", delegationIds);
        Assert.DoesNotContain(phantomChild.ToString("N"), agentIds);
    }

    // ═══════════════════════════════════════════
    //  RunBatchUndo：from 边界 / pathPrefix / 越权挡路 / UndoLast
    // ═══════════════════════════════════════════

    [Fact]
    public void BatchUndo_from边界_仅撤销时间起点及之后的操作()
    {
        var agent = CreateAgent();
        var module = GetModule(agent);
        var agentId = agent.Id.ToString("N");
        var file1 = Path.Combine(_tempRoot, "a.txt");
        var file2 = Path.Combine(_tempRoot, "b.txt");
        File.WriteAllText(file1, "base1");
        File.WriteAllText(file2, "base2");

        var t0 = DateTime.UtcNow.AddMinutes(-10);
        var t1 = DateTime.UtcNow.AddMinutes(-5);
        var t2 = DateTime.UtcNow;

        Assert.True(module.ApplyOperation(file1, WriteOp(agentId, null, "v1", "base1", t0), "base1"));
        File.WriteAllText(file1, "v1");
        Assert.True(module.ApplyOperation(file1, WriteOp(agentId, null, "v2", "v1", t1), "v1"));
        File.WriteAllText(file1, "v2");
        Assert.True(module.ApplyOperation(file2, WriteOp(agentId, null, "w1", "base2", t2), "base2"));
        File.WriteAllText(file2, "w1");

        // from=t1（含边界）：撤销 v2(t1)、w1(t2)；v1(t0<t1) 保留
        var (undone, _) = module.RunBatchUndo(agent, null, t1, null);

        Assert.Equal(2, undone);
        Assert.Equal("v1", File.ReadAllText(file1));
        Assert.Equal("base2", File.ReadAllText(file2));
        Assert.Single(LoadStack(file1).UndoStack);
        Assert.Empty(LoadStack(file2).UndoStack);
    }

    [Fact]
    public void BatchUndo_pathPrefix_仅撤销前缀目录内文件()
    {
        var agent = CreateAgent();
        var module = GetModule(agent);
        var agentId = agent.Id.ToString("N");
        var inDir = Path.Combine(_tempRoot, "sub");
        Directory.CreateDirectory(inDir);
        var fileIn = Path.Combine(inDir, "a.txt");
        var fileOut = Path.Combine(_tempRoot, "b.txt");
        File.WriteAllText(fileIn, "base-in");
        File.WriteAllText(fileOut, "base-out");

        Assert.True(module.ApplyOperation(fileIn, WriteOp(agentId, null, "in1", "base-in"), "base-in"));
        File.WriteAllText(fileIn, "in1");
        Assert.True(module.ApplyOperation(fileOut, WriteOp(agentId, null, "out1", "base-out"), "base-out"));
        File.WriteAllText(fileOut, "out1");

        var (undone, _) = module.RunBatchUndo(agent, inDir, null, null);

        Assert.Equal(1, undone);
        Assert.Equal("base-in", File.ReadAllText(fileIn));
        Assert.Equal("out1", File.ReadAllText(fileOut)); // 前缀外文件不动
    }

    [Fact]
    public void BatchUndo_越权操作挡路_停止该文件不误撤()
    {
        var agent = CreateAgent();
        var module = GetModule(agent);
        var file = Path.Combine(_tempRoot, "perm.txt");
        File.WriteAllText(file, "base");

        // 其他 agent 的操作（作用域外）
        Assert.True(module.ApplyOperation(file, WriteOp("other-agent", null, "new", "base"), "base"));
        File.WriteAllText(file, "new");

        var (undone, _) = module.RunBatchUndo(agent, null, null, null);

        Assert.Equal(0, undone);
        Assert.Equal("new", File.ReadAllText(file)); // 未误撤
        Assert.Single(LoadStack(file).UndoStack);
    }

    [Fact]
    public void UndoLast_全局撤销最近n条()
    {
        var agent = CreateAgent();
        var module = GetModule(agent);
        var agentId = agent.Id.ToString("N");
        var file1 = Path.Combine(_tempRoot, "a.txt");
        var file2 = Path.Combine(_tempRoot, "b.txt");
        var file3 = Path.Combine(_tempRoot, "c.txt");
        File.WriteAllText(file1, "base1");
        File.WriteAllText(file2, "base2");
        File.WriteAllText(file3, "base3");

        Assert.True(module.ApplyOperation(file1, WriteOp(agentId, null, "v1", "base1"), "base1"));
        File.WriteAllText(file1, "v1");
        Assert.True(module.ApplyOperation(file2, WriteOp(agentId, null, "w1", "base2"), "base2"));
        File.WriteAllText(file2, "w1");
        Assert.True(module.ApplyOperation(file3, WriteOp(agentId, null, "x1", "base3"), "base3"));
        File.WriteAllText(file3, "x1");

        // 撤销最近 2 条：x1 与 w1（时间最新两条）
        var (undone, _) = module.RunBatchUndo(agent, null, null, 2);

        Assert.Equal(2, undone);
        Assert.Equal("v1", File.ReadAllText(file1));
        Assert.Equal("base2", File.ReadAllText(file2));
        Assert.Equal("base3", File.ReadAllText(file3));
    }

    // ═══════════════════════════════════════════
    //  Redo：单文件与全局
    // ═══════════════════════════════════════════

    [Fact]
    public void RedoFile_撤销后重做_恢复撤销前状态()
    {
        var agent = CreateAgent();
        var module = GetModule(agent);
        var agentId = agent.Id.ToString("N");
        var file = Path.Combine(_tempRoot, "r.txt");
        File.WriteAllText(file, "base");

        Assert.True(module.ApplyOperation(file, WriteOp(agentId, null, "new", "base"), "base"));
        File.WriteAllText(file, "new");

        var (_, error) = module.UndoFile(file, agentId);
        Assert.Null(error);
        Assert.Equal("base", File.ReadAllText(file));

        var (redone, redoError) = module.RedoFile(file, agent);
        Assert.Null(redoError);
        Assert.Equal("new", File.ReadAllText(file));

        var stack = LoadStack(file);
        Assert.Single(stack.UndoStack);
        Assert.Empty(stack.RedoStack);
    }

    [Fact]
    public void RedoFile_作用域外_拒绝()
    {
        var agent = CreateAgent();
        var module = GetModule(agent);
        var file = Path.Combine(_tempRoot, "r2.txt");
        File.WriteAllText(file, "base");

        // 其他 agent 操作 + 其他 agent 撤销 → redo 栈顶归属 other
        var otherId = "other-agent";
        Assert.True(module.ApplyOperation(file, WriteOp(otherId, null, "new", "base"), "base"));
        File.WriteAllText(file, "new");
        Assert.True(module.UndoFile(file, otherId).ErrorMessage is null);

        var (_, redoError) = module.RedoFile(file, agent);
        Assert.NotNull(redoError);
        Assert.Contains("撤销作用域", redoError);
        Assert.Equal("base", File.ReadAllText(file));
    }

    [Fact]
    public void RedoLast_全局重做最近n条()
    {
        var agent = CreateAgent();
        var module = GetModule(agent);
        var agentId = agent.Id.ToString("N");
        var file1 = Path.Combine(_tempRoot, "a.txt");
        var file2 = Path.Combine(_tempRoot, "b.txt");
        File.WriteAllText(file1, "base1");
        File.WriteAllText(file2, "base2");

        Assert.True(module.ApplyOperation(file1, WriteOp(agentId, null, "v1", "base1"), "base1"));
        File.WriteAllText(file1, "v1");
        Assert.True(module.ApplyOperation(file2, WriteOp(agentId, null, "w1", "base2"), "base2"));
        File.WriteAllText(file2, "w1");
        Assert.True(module.UndoFile(file1, agentId).ErrorMessage is null);
        Assert.True(module.UndoFile(file2, agentId).ErrorMessage is null);
        Assert.Equal("base1", File.ReadAllText(file1));
        Assert.Equal("base2", File.ReadAllText(file2));

        var (redone, _) = module.RedoLast(2, agent);

        Assert.Equal(2, redone);
        Assert.Equal("v1", File.ReadAllText(file1));
        Assert.Equal("w1", File.ReadAllText(file2));
    }

    // ═══════════════════════════════════════════
    //  UndoDelegation：recursive 递归到孙委托
    // ═══════════════════════════════════════════

    [Fact]
    public void UndoDelegation_recursive_撤销孙委托产生的操作()
    {
        var parent = CreateAgent();
        var module = GetModule(parent);
        var child = CreateAgent();
        var grandchild = CreateAgent();
        RegisterBackend(parent, "del-1", child.Id);
        RegisterBackend(child, "del-2", grandchild.Id);

        var file = Path.Combine(_tempRoot, "f.txt");
        File.WriteAllText(file, "base");
        var grandchildId = grandchild.Id.ToString("N");

        // 孙委托（del-2）产生操作
        Assert.True(module.ApplyOperation(file, WriteOp(grandchildId, "del-2", "new", "base"), "base"));
        File.WriteAllText(file, "new");

        // recursive=false：仅直接委托 del-1 → 撤不到孙委托
        var (countDirect, _) = module.UndoDelegation("del-1", parent, recursive: false);
        Assert.Equal(0, countDirect);
        Assert.Equal("new", File.ReadAllText(file));

        // recursive=true：连带撤销孙委托 del-2 的操作
        var (countRec, _) = module.UndoDelegation("del-1", parent, recursive: true);
        Assert.Equal(1, countRec);
        Assert.Equal("base", File.ReadAllText(file));
        Assert.Empty(LoadStack(file).UndoStack);
    }

    [Fact]
    public void UndoDelegation_recursive_子树外委托_拒绝()
    {
        var parent = CreateAgent();
        var module = GetModule(parent);
        var (count, messages) = module.UndoDelegation("del-999", parent, recursive: true);

        Assert.Equal(0, count);
        Assert.Contains(messages, m => m.StartsWith("无权限", StringComparison.Ordinal));
    }

    // ═══════════════════════════════════════════
    //  元信息展示：ToolName / Description / CanUndo / 旧镜像容错
    // ═══════════════════════════════════════════

    [Fact]
    public void ListOperations_输出工具名描述与可撤销性()
    {
        var agent = CreateAgent();
        var module = GetModule(agent);
        var agentId = agent.Id.ToString("N");
        var file = Path.Combine(_tempRoot, "meta.txt");
        File.WriteAllText(file, "base");

        Assert.True(module.ApplyOperation(file, WriteOp(agentId, "del-9", "new", "base"), "base"));

        var all = module.ListOperations(file);
        var summary = Assert.Single(all).Summary;

        Assert.Equal("WriteFile", summary.ToolName);
        Assert.Equal("del-9", summary.DelegationId);
        Assert.False(string.IsNullOrEmpty(summary.Description));
        Assert.True(summary.CanUndo);
        Assert.Null(summary.CanUndoReason);
    }

    [Fact]
    public void ListOperations_旧镜像无ToolName_降级推导()
    {
        var agent = CreateAgent();
        var module = GetModule(agent);
        var agentId = agent.Id.ToString("N");
        var file = Path.Combine(_tempRoot, "old.txt");
        File.WriteAllText(file, "base");

        // ToolName=null 模拟旧镜像
        Assert.True(module.ApplyOperation(file, WriteOp(agentId, null, "new", "base", toolName: null), "base"));

        var summary = Assert.Single(module.ListOperations(file)).Summary;

        Assert.Equal("WriteFile", summary.ToolName); // 降级推导
        Assert.False(string.IsNullOrEmpty(summary.Description));
    }

    // ═══════════════════════════════════════════
    //  GetVisibleTools：新工具门控
    // ═══════════════════════════════════════════

    [Fact]
    public void GetVisibleTools_批量工具与Redo门控()
    {
        var agent = CreateAgent();
        var module = GetModule(agent);
        var agentId = agent.Id.ToString("N");
        var file = Path.Combine(_tempRoot, "vis2.txt");
        File.WriteAllText(file, "base");

        Assert.True(module.ApplyOperation(file, WriteOp(agentId, null, "new", "base"), "base"));
        File.WriteAllText(file, "new");

        // 有记录：批量工具可见；无 redo：Redo 工具不可见
        var before = module.GetVisibleTools();
        Assert.Contains("ams_BatchUndo", before);
        Assert.Contains("ams_UndoLast", before);
        Assert.DoesNotContain("RedoFileChange", before);
        Assert.DoesNotContain("RedoLast", before);

        // 撤销后产生 redo：Redo 工具可见
        Assert.True(module.UndoFile(file, agentId).ErrorMessage is null);
        var after = module.GetVisibleTools();
        Assert.Contains("RedoFileChange", after);
        Assert.Contains("RedoLast", after);
    }
}
