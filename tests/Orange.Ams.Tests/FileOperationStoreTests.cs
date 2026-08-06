using System.Text.Json;

using Orange.Ams.Modules;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// FileOperationStore 单元测试（T2）：镜像目录映射、JSON 往返、per-file 锁并发原子性、滚动清理持久化、枚举与删除、workspace 外拒绝、损坏容错。
/// 固定测试模式（D38）：临时目录模拟 workspaceRoot，Dispose 时清理。
/// </summary>
public class FileOperationStoreTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly FileOperationStore _store;

    public FileOperationStoreTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "ams-fileops-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_tempRoot);
        _store = new FileOperationStore(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static FileOperation WriteOp(string content, string agentId = "agent-1") =>
        new() { Type = OperationType.Write, Content = content, AgentId = agentId };

    // ═══════════════════════════════════════════
    //  镜像目录映射与 JSON 形状
    // ═══════════════════════════════════════════

    [Fact]
    public void Save_首次写入_生成镜像目录与json()
    {
        var file = Path.Combine(_tempRoot, "a.cs");
        var stack = new FileOperationStack(file, "hello");
        Assert.True(stack.Push(WriteOp("hello-v2")));

        Assert.True(_store.Save(stack));

        var mirror = Path.Combine(_tempRoot, ".ams", "file-ops", "a.cs.json");
        Assert.True(File.Exists(mirror));
        var json = File.ReadAllText(mirror);
        Assert.Contains("\"filePath\":", json);
        Assert.Contains("\"lastKnownState\":\"hello-v2\"", json);
        Assert.Contains("\"undo\":", json);
        Assert.Contains("\"redo\":[]", json);
        Assert.Contains("\"type\":\"write\"", json); // camelCase 字符串枚举
        Assert.Contains("\"agentId\":\"agent-1\"", json);
    }

    [Fact]
    public void Save_子目录文件_镜像保持相对目录结构()
    {
        var file = Path.Combine(_tempRoot, "src", "Modules", "FileSnapshotModule.cs");
        var stack = new FileOperationStack(file);
        Assert.True(stack.Push(WriteOp("v1")));

        Assert.True(_store.Save(stack));

        var mirror = Path.Combine(_tempRoot, ".ams", "file-ops", "src", "Modules", "FileSnapshotModule.cs.json");
        Assert.True(File.Exists(mirror));
    }

    // ═══════════════════════════════════════════
    //  往返恢复 / Load 语义
    // ═══════════════════════════════════════════

    [Fact]
    public void SaveThenLoad_往返恢复完整状态()
    {
        var file = Path.Combine(_tempRoot, "src", "Modules", "FileSnapshotModule.cs");
        var delegation = "11111111-1111-1111-1111-111111111111";
        var stack = new FileOperationStack(file, "initial");
        var write = new FileOperation
        {
            Type = OperationType.Write,
            Content = "content-v1",
            Patch = "initial",
            AgentId = "agent-main",
            DelegationId = delegation,
            Timestamp = new DateTime(2026, 8, 1, 12, 0, 0, DateTimeKind.Utc),
        };
        Assert.True(stack.Push(write));
        var replace = new FileOperation
        {
            Type = OperationType.Replace,
            OldText = "v1",
            NewText = "v2",
            AgentId = "agent-sub",
            Timestamp = new DateTime(2026, 8, 1, 12, 1, 0, DateTimeKind.Utc),
        };
        Assert.True(stack.Push(replace));
        var (inverse, reason) = replace.GetInverse();
        Assert.Null(reason);
        Assert.NotNull(inverse);
        Assert.True(stack.PushRedo(inverse!));

        Assert.True(_store.Save(stack));

        var loaded = _store.Load(file);
        Assert.NotNull(loaded);
        Assert.Equal(Path.GetFullPath(file), loaded.FilePath);
        Assert.Equal(stack.LastKnownState, loaded.LastKnownState);
        Assert.Equal(2, loaded.UndoStack.Count);
        Assert.Single(loaded.RedoStack);

        var w = loaded.UndoStack[0];
        Assert.Equal(OperationType.Write, w.Type);
        Assert.Equal("content-v1", w.Content);
        Assert.Equal("initial", w.Patch);
        Assert.Equal("agent-main", w.AgentId);
        Assert.Equal(delegation, w.DelegationId);
        Assert.Equal(write.Timestamp, w.Timestamp);

        var r = loaded.UndoStack[1];
        Assert.Equal(OperationType.Replace, r.Type);
        Assert.Equal("v1", r.OldText);
        Assert.Equal("v2", r.NewText);
        Assert.Equal("agent-sub", r.AgentId);

        var rd = loaded.RedoStack[0];
        Assert.Equal(OperationType.UndoReplace, rd.Type);
        Assert.Equal("v2", rd.OldText);
        Assert.Equal("v1", rd.NewText);
    }

    [Fact]
    public void Load_不存在返回null_GetOrCreateStack返回空栈且不落盘()
    {
        var file = Path.Combine(_tempRoot, "missing.cs");
        Assert.Null(_store.Load(file));

        var stack = _store.GetOrCreateStack(file);
        Assert.Equal(Path.GetFullPath(file), stack.FilePath);
        Assert.Empty(stack.UndoStack);
        Assert.Empty(stack.RedoStack);
        Assert.Null(stack.LastKnownState);

        Assert.False(Directory.Exists(Path.Combine(_tempRoot, ".ams"))); // 未显式 Save 不生成镜像
    }

    [Fact]
    public void Execute_锁内读改写_落盘()
    {
        var file = Path.Combine(_tempRoot, "exec.cs");

        Assert.True(_store.Execute(file, s =>
        {
            s.Push(WriteOp("v1", "a1"));
            s.Push(new FileOperation { Type = OperationType.Replace, OldText = "v1", NewText = "v2", AgentId = "a2" });
        }));

        var loaded = _store.Load(file);
        Assert.NotNull(loaded);
        Assert.Equal(2, loaded.UndoStack.Count);
        Assert.Equal("v2", loaded.LastKnownState);
        Assert.Equal("a2", loaded.UndoStack[1].AgentId);
    }

    // ═══════════════════════════════════════════
    //  并发原子性 / 滚动清理持久化
    // ═══════════════════════════════════════════

    [Fact]
    public async Task 并发Execute_同一文件_不丢失不损坏()
    {
        var file = Path.Combine(_tempRoot, "concurrent.cs");
        const int taskCount = 16; // 总条数 ≤ MaxStackSize，验证读-改-写原子性不丢失更新
        using var startGate = new ManualResetEventSlim(false);
        var tasks = new Task[taskCount];
        for (var i = 0; i < taskCount; i++)
        {
            var content = "v" + i;
            tasks[i] = Task.Run(() =>
            {
                startGate.Wait();
                _store.Execute(file, s => s.Push(WriteOp(content, "agent-" + content)));
            });
        }

        startGate.Set();
        await Task.WhenAll(tasks);

        var loaded = _store.Load(file);
        Assert.NotNull(loaded);
        Assert.Equal(taskCount, loaded.UndoStack.Count); // 无丢失
        Assert.All(loaded.UndoStack, op => Assert.Equal(OperationType.Write, op.Type));
        var contents = loaded.UndoStack.Select(op => op.Content).ToHashSet();
        for (var i = 0; i < taskCount; i++)
        {
            Assert.Contains("v" + i, contents);
        }

        Assert.Contains(loaded.LastKnownState, contents);

        // json 不损坏：再次完整读回仍一致
        var reloaded = _store.Load(file);
        Assert.NotNull(reloaded);
        Assert.Equal(taskCount, reloaded.UndoStack.Count);
        Assert.Equal(loaded.LastKnownState, reloaded.LastKnownState);
    }

    [Fact]
    public void 超量操作_持久化滚动清理至20条()
    {
        var file = Path.Combine(_tempRoot, "roll.cs");
        var stack = _store.GetOrCreateStack(file);
        for (var i = 0; i < 25; i++)
        {
            Assert.True(stack.Push(WriteOp("v" + i, "agent")));
        }

        Assert.True(_store.Save(stack));

        var loaded = _store.Load(file);
        Assert.NotNull(loaded);
        Assert.Equal(FileOperationStack.MaxStackSize, loaded.UndoStack.Count); // 双栈各最多 20 条
        Assert.Equal("v5", loaded.UndoStack[0].Content); // 最旧 5 条被丢弃
        Assert.Equal("v24", loaded.UndoStack[^1].Content);
        Assert.Equal("v24", loaded.LastKnownState);
        Assert.Empty(loaded.RedoStack);

        var mirror = Path.Combine(_tempRoot, ".ams", "file-ops", "roll.cs.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(mirror));
        Assert.Equal(20, doc.RootElement.GetProperty("undo").GetArrayLength());
        Assert.Equal(0, doc.RootElement.GetProperty("redo").GetArrayLength());
    }

    // ═══════════════════════════════════════════
    //  枚举 / 删除
    // ═══════════════════════════════════════════

    [Fact]
    public void Enumerate_列出全部操作栈()
    {
        var fileA = Path.Combine(_tempRoot, "a.cs");
        var fileB = Path.Combine(_tempRoot, "sub", "b.cs");
        _store.Execute(fileA, s => s.Push(WriteOp("A", "a")));
        _store.Execute(fileB, s => s.Push(WriteOp("B", "b")));

        var paths = _store.EnumeratePaths().ToList();
        Assert.Equal(2, paths.Count);
        Assert.Contains(Path.GetFullPath(fileA), paths);
        Assert.Contains(Path.GetFullPath(fileB), paths);

        var all = _store.EnumerateAll().ToList();
        Assert.Equal(2, all.Count);
        Assert.Contains(all, s => s.FilePath == Path.GetFullPath(fileA) && s.UndoStack.Count == 1);
        Assert.Contains(all, s => s.FilePath == Path.GetFullPath(fileB) && s.UndoStack.Count == 1);
    }

    [Fact]
    public void Delete_删除记录并清理空镜像目录()
    {
        var file = Path.Combine(_tempRoot, "sub", "del.cs");
        _store.Execute(file, s => s.Push(WriteOp("v")));
        var subDir = Path.Combine(_tempRoot, ".ams", "file-ops", "sub");
        Assert.True(File.Exists(Path.Combine(subDir, "del.cs.json")));

        Assert.True(_store.Delete(file));
        Assert.Null(_store.Load(file));
        Assert.Empty(_store.EnumeratePaths());
        Assert.False(Directory.Exists(subDir)); // 空镜像目录已清理

        Assert.False(_store.Delete(file)); // 记录不存在
    }

    [Fact]
    public void Delete_删除后重新提交_记录重建()
    {
        var file = Path.Combine(_tempRoot, "rebuild.cs");
        _store.Execute(file, s => s.Push(WriteOp("v1")));
        Assert.True(_store.Delete(file));

        _store.Execute(file, s => s.Push(WriteOp("v2")));

        var loaded = _store.Load(file);
        Assert.NotNull(loaded);
        Assert.Equal("v2", loaded.LastKnownState);
    }

    // ═══════════════════════════════════════════
    //  路径契约 / 容错 / 锁
    // ═══════════════════════════════════════════

    [Fact]
    public void workspace外路径_Load返回null_SaveDeleteExecute返回false()
    {
        var outsideDir = Path.Combine(Path.GetTempPath(), "ams-outside-" + Guid.NewGuid().ToString("N")[..8]);
        var outside = Path.Combine(outsideDir, "x.cs");
        try
        {
            Assert.Null(_store.Load(outside));
            Assert.False(_store.Save(new FileOperationStack(outside)));
            Assert.False(_store.Delete(outside));
            Assert.False(_store.Execute(outside, s => s.Push(WriteOp("x"))));
            Assert.False(Directory.Exists(Path.Combine(_tempRoot, ".ams"))); // 未落盘
        }
        finally
        {
            if (Directory.Exists(outsideDir))
            {
                Directory.Delete(outsideDir, recursive: true);
            }
        }
    }

    [Fact]
    public void 损坏json_Load返回null_枚举跳过_不影响其他文件()
    {
        var bad = Path.Combine(_tempRoot, "bad.cs");
        var mirror = Path.Combine(_tempRoot, ".ams", "file-ops", "bad.cs.json");
        Directory.CreateDirectory(Path.GetDirectoryName(mirror)!);
        File.WriteAllText(mirror, "{ not valid json !!!");

        Assert.Null(_store.Load(bad));
        Assert.Contains(Path.GetFullPath(bad), _store.EnumeratePaths()); // 路径枚举不受 json 内容影响

        var good = Path.Combine(_tempRoot, "good.cs");
        _store.Execute(good, s => s.Push(WriteOp("ok")));

        var all = _store.EnumerateAll().ToList(); // 损坏文件被跳过
        Assert.Single(all);
        Assert.Equal(Path.GetFullPath(good), all[0].FilePath);
    }

    [Fact]
    public void GetOrCreateLock_同路径同锁对象_大小写不敏感()
    {
        var file = Path.Combine(_tempRoot, "lock.cs");
        var lock1 = _store.GetOrCreateLock(file);
        var lock2 = _store.GetOrCreateLock(Path.GetFullPath(file).ToUpperInvariant());
        Assert.Same(lock1, lock2);
        var other = _store.GetOrCreateLock(Path.Combine(_tempRoot, "other.cs"));
        Assert.NotSame(lock1, other);
    }
}
