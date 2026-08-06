using System.Text.Json;

using Orange.Ams.Modules;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 文件操作数据模型单元测试（T1）：逆操作推导、预期状态计算、容量滚动、双栈行为、JSON 序列化。
/// </summary>
public class FileOperationTests
{
    // ═══════════════════════════════════════════
    //  逆操作推导（GetInverse）
    // ═══════════════════════════════════════════

    [Fact]
    public void GetInverse_Replace_参数互换生成UndoReplace()
    {
        var op = new FileOperation
        {
            Type = OperationType.Replace,
            OldText = "old",
            NewText = "new",
            AgentId = "agent-1",
            DelegationId = "11111111-1111-1111-1111-111111111111",
        };

        var (inverse, reason) = op.GetInverse();

        Assert.Null(reason);
        Assert.NotNull(inverse);
        Assert.Equal(OperationType.UndoReplace, inverse.Type);
        Assert.Equal("new", inverse.OldText);
        Assert.Equal("old", inverse.NewText);
        Assert.Null(inverse.Patch);
        Assert.True(inverse.IsInverse);
    }

    [Fact]
    public void GetInverse_逆操作元数据_新OpId继承归属新时间戳()
    {
        var op = new FileOperation
        {
            Type = OperationType.Replace,
            OldText = "old",
            NewText = "new",
            AgentId = "agent-1",
            DelegationId = "11111111-1111-1111-1111-111111111111",
        };

        var (inverse, _) = op.GetInverse();

        Assert.NotNull(inverse);
        Assert.NotEqual(op.OpId, inverse.OpId);
        Assert.Equal(op.AgentId, inverse.AgentId);
        Assert.Equal(op.DelegationId, inverse.DelegationId);
        Assert.True(inverse.Timestamp >= op.Timestamp);
    }

    [Fact]
    public void GetInverse_Write覆盖_恢复旧内容()
    {
        var op = new FileOperation
        {
            Type = OperationType.Write,
            Content = "new-content",
            Patch = "old-content",
        };

        var (inverse, reason) = op.GetInverse();

        Assert.Null(reason);
        Assert.NotNull(inverse);
        Assert.Equal(OperationType.UndoWrite, inverse.Type);
        Assert.Equal("old-content", inverse.Content);
        Assert.Equal("new-content", inverse.Patch);
    }

    [Fact]
    public void GetInverse_Write新建_生成删除文件语义()
    {
        var op = new FileOperation
        {
            Type = OperationType.Write,
            Content = "brand-new",
            Patch = null, // 新建文件
        };

        var (inverse, reason) = op.GetInverse();

        Assert.Null(reason);
        Assert.NotNull(inverse);
        Assert.Equal(OperationType.UndoWrite, inverse.Type);
        Assert.Null(inverse.Content); // Content=null 表示删除文件
        Assert.Equal("brand-new", inverse.Patch);
    }

    [Fact]
    public void GetInverse_Delete_恢复文件内容()
    {
        var op = new FileOperation
        {
            Type = OperationType.Delete,
            Patch = "deleted-content",
        };

        var (inverse, reason) = op.GetInverse();

        Assert.Null(reason);
        Assert.NotNull(inverse);
        Assert.Equal(OperationType.UndoDelete, inverse.Type);
        Assert.Equal("deleted-content", inverse.Content);
    }

    [Fact]
    public void GetInverse_Delete无patch_返回MissingPatch()
    {
        var op = new FileOperation { Type = OperationType.Delete, Patch = null };

        var (inverse, reason) = op.GetInverse();

        Assert.Null(inverse);
        Assert.Equal(InverseUnavailableReason.MissingPatch, reason);
    }

    [Fact]
    public void GetInverse_ExternalPatch_恢复检测前文本()
    {
        var op = new FileOperation
        {
            Type = OperationType.ExternalPatch,
            Content = "disk-latest",
            Patch = "expected-before",
        };

        var (inverse, reason) = op.GetInverse();

        Assert.Null(reason);
        Assert.NotNull(inverse);
        Assert.Equal(OperationType.UndoExternalPatch, inverse.Type);
        Assert.Equal("expected-before", inverse.Content);
        Assert.Equal("disk-latest", inverse.Patch);
    }

    [Fact]
    public void GetInverse_ExternalPatch无patch_返回MissingPatch()
    {
        var op = new FileOperation { Type = OperationType.ExternalPatch, Content = "disk-latest", Patch = null };

        var (inverse, reason) = op.GetInverse();

        Assert.Null(inverse);
        Assert.Equal(InverseUnavailableReason.MissingPatch, reason);
    }

    [Fact]
    public void GetInverse_逆操作再取逆_还原原操作()
    {
        var write = new FileOperation { Type = OperationType.Write, Content = "new", Patch = "old" };

        var (undo, reason1) = write.GetInverse();
        Assert.NotNull(undo);
        Assert.Null(reason1);

        var (redo, reason2) = undo!.GetInverse();
        Assert.NotNull(redo);
        Assert.Null(reason2);
        Assert.Equal(OperationType.Write, redo!.Type);
        Assert.Equal("new", redo.Content);
        Assert.Equal("old", redo.Patch);
    }

    [Fact]
    public void GetInverse_新建Write的逆操作再取逆_还原新建语义()
    {
        var write = new FileOperation { Type = OperationType.Write, Content = "brand-new", Patch = null };

        var (undo, _) = write.GetInverse();
        var (redo, _) = undo!.GetInverse();

        Assert.Equal(OperationType.Write, redo!.Type);
        Assert.Equal("brand-new", redo.Content);
        Assert.Null(redo.Patch);
    }

    [Fact]
    public void GetInverse_Delete逆操作再取逆_还原删除()
    {
        var delete = new FileOperation { Type = OperationType.Delete, Patch = "content" };

        var (undo, _) = delete.GetInverse();
        var (redo, _) = undo!.GetInverse();

        Assert.Equal(OperationType.Delete, redo!.Type);
        Assert.Equal("content", redo.Patch);
        Assert.Null(redo.Content);
    }

    // ═══════════════════════════════════════════
    //  预期状态计算（Push 自动更新 LastKnownState）
    // ═══════════════════════════════════════════

    [Fact]
    public void Push_Write_LastKnownState更新为Content()
    {
        var stack = new FileOperationStack("/x.txt", "old");

        Assert.True(stack.Push(new FileOperation { Type = OperationType.Write, Content = "new" }));

        Assert.Equal("new", stack.LastKnownState);
    }

    [Fact]
    public void Push_Replace_LastKnownState为替换后全文()
    {
        var stack = new FileOperationStack("/x.txt", "aa-aa");

        Assert.True(stack.Push(new FileOperation { Type = OperationType.Replace, OldText = "aa", NewText = "b" }));

        Assert.Equal("b-b", stack.LastKnownState);
    }

    [Fact]
    public void Push_Delete_LastKnownState为null()
    {
        var stack = new FileOperationStack("/x.txt", "content");

        Assert.True(stack.Push(new FileOperation { Type = OperationType.Delete, Patch = "content" }));

        Assert.Null(stack.LastKnownState);
    }

    [Fact]
    public void Push_ExternalPatch_LastKnownState为磁盘最新文本()
    {
        var stack = new FileOperationStack("/x.txt", "expected-before");

        Assert.True(stack.Push(new FileOperation { Type = OperationType.ExternalPatch, Content = "disk-latest", Patch = "expected-before" }));

        Assert.Equal("disk-latest", stack.LastKnownState);
    }

    [Fact]
    public void Push_Replace在未跟踪栈_拒绝且状态不变()
    {
        var stack = new FileOperationStack("/x.txt"); // LastKnownState=null

        Assert.False(stack.Push(new FileOperation { Type = OperationType.Replace, OldText = "a", NewText = "b" }));
        Assert.Null(stack.LastKnownState);
        Assert.Empty(stack.UndoStack);
    }

    [Fact]
    public void PushRedo_逆操作_同步更新LastKnownState()
    {
        var stack = new FileOperationStack("/x.txt", "old-content");
        var write = new FileOperation { Type = OperationType.Write, Content = "new-content", Patch = "old-content" };
        Assert.True(stack.Push(write));

        // 撤销：弹出原操作，逆操作入 redo 栈
        var popped = stack.Pop();
        Assert.Same(write, popped);
        var (inverse, _) = write.GetInverse();
        Assert.True(stack.PushRedo(inverse!));

        Assert.Equal("old-content", stack.LastKnownState);
        Assert.Empty(stack.UndoStack);
        Assert.Single(stack.RedoStack);
    }

    [Fact]
    public void 撤销重做往返_状态正确还原()
    {
        var stack = new FileOperationStack("/x.txt", "old-content");
        var write = new FileOperation { Type = OperationType.Write, Content = "new-content", Patch = "old-content" };
        Assert.True(stack.Push(write));

        // 撤销
        var popped = stack.Pop();
        var (inverse, _) = popped!.GetInverse();
        Assert.True(stack.PushRedo(inverse!));
        Assert.Equal("old-content", stack.LastKnownState);

        // 重做：redo 弹出逆操作，再取逆还原原操作，重新入 undo
        var redoOp = stack.PopRedo();
        var (replay, _) = redoOp!.GetInverse();
        Assert.Equal(OperationType.Write, replay!.Type);
        Assert.Equal("new-content", replay.Content);
        Assert.True(stack.Push(replay));

        Assert.Equal("new-content", stack.LastKnownState);
        Assert.Single(stack.UndoStack);
        Assert.Empty(stack.RedoStack);
    }

    [Fact]
    public void TryComputeNextState_Replace基于current替换全文()
    {
        Assert.True(FileOperationStack.TryComputeNextState(
            new FileOperation { Type = OperationType.Replace, OldText = "aa", NewText = "b" }, "aa-aa", out var next));
        Assert.Equal("b-b", next);
    }

    // ═══════════════════════════════════════════
    //  容量常量与滚动清理
    // ═══════════════════════════════════════════

    [Fact]
    public void MaxStackSize_等于20()
    {
        Assert.Equal(20, FileOperationStack.MaxStackSize);
    }

    [Fact]
    public void Push超过容量_自动丢弃最旧条目()
    {
        var stack = new FileOperationStack("/x.txt", "seed");
        for (var i = 0; i < FileOperationStack.MaxStackSize + 1; i++)
        {
            Assert.True(stack.Push(new FileOperation { Type = OperationType.Write, Content = $"content-{i}" }));
        }

        Assert.Equal(FileOperationStack.MaxStackSize, stack.UndoStack.Count);
        Assert.Equal("content-1", stack.UndoStack[0].Content); // 最旧的 content-0 被丢弃
        Assert.Equal($"content-{FileOperationStack.MaxStackSize}", stack.UndoStack[^1].Content);
    }

    [Fact]
    public void Trim_不破坏容量内的栈()
    {
        var stack = new FileOperationStack("/x.txt", "seed");
        for (var i = 0; i < 5; i++)
        {
            stack.Push(new FileOperation { Type = OperationType.Write, Content = $"content-{i}" });
        }

        stack.Trim();

        Assert.Equal(5, stack.UndoStack.Count);
    }

    // ═══════════════════════════════════════════
    //  双栈 API 行为
    // ═══════════════════════════════════════════

    [Fact]
    public void UndoStack_栈顶在末尾()
    {
        var stack = new FileOperationStack("/x.txt", "seed");
        var a = new FileOperation { Type = OperationType.Write, Content = "a" };
        var b = new FileOperation { Type = OperationType.Write, Content = "b" };
        stack.Push(a);
        stack.Push(b);

        Assert.Equal(2, stack.UndoStack.Count);
        Assert.Same(b, stack.UndoStack[^1]);
        Assert.Same(a, stack.UndoStack[0]);
    }

    [Fact]
    public void TryPeek_查看栈顶不出栈()
    {
        var stack = new FileOperationStack("/x.txt");

        Assert.False(stack.TryPeek(out var empty));
        Assert.Null(empty);

        var a = new FileOperation { Type = OperationType.Write, Content = "a" };
        stack.Push(a);

        Assert.True(stack.TryPeek(out var peeked));
        Assert.Same(a, peeked);
        Assert.Single(stack.UndoStack);
    }

    [Fact]
    public void Pop_空栈返回null()
    {
        var stack = new FileOperationStack("/x.txt");

        Assert.Null(stack.Pop());
        Assert.Null(stack.PopRedo());
    }

    [Fact]
    public void EnumerateFromTop_栈顶到栈底()
    {
        var stack = new FileOperationStack("/x.txt", "seed");
        stack.Push(new FileOperation { Type = OperationType.Write, Content = "a" });
        stack.Push(new FileOperation { Type = OperationType.Write, Content = "b" });
        stack.Push(new FileOperation { Type = OperationType.Write, Content = "c" });

        var fromTop = stack.EnumerateFromTop().Select(o => o.Content).ToArray();

        Assert.Equal(new[] { "c", "b", "a" }, fromTop);
    }

    [Fact]
    public void Clear_清空双栈保留LastKnownState()
    {
        var stack = new FileOperationStack("/x.txt", "old");
        stack.Push(new FileOperation { Type = OperationType.Write, Content = "new" });
        stack.PushRedo(new FileOperation { Type = OperationType.UndoWrite, Content = "old", Patch = "new" });

        stack.Clear();

        Assert.Empty(stack.UndoStack);
        Assert.Empty(stack.RedoStack);
        Assert.Equal("old", stack.LastKnownState); // PushRedo 后预期状态已变为撤销后内容
    }

    // ═══════════════════════════════════════════
    //  JSON 序列化（FileOperationJson.DefaultOptions）
    // ═══════════════════════════════════════════

    [Fact]
    public void Json序列化_枚举字符串camelCase_roundtrip()
    {
        var op = new FileOperation
        {
            Type = OperationType.UndoReplace,
            OldText = "old",
            NewText = "new",
            AgentId = "agent-1",
            DelegationId = "11111111-1111-1111-1111-111111111111",
            Timestamp = new DateTime(2026, 8, 1, 12, 0, 0, DateTimeKind.Utc),
        };

        var json = JsonSerializer.Serialize(op, FileOperationJson.DefaultOptions);

        Assert.Contains("\"type\":\"undoReplace\"", json);
        Assert.Contains("\"oldText\":\"old\"", json);
        Assert.Contains("\"delegationId\":\"11111111-1111-1111-1111-111111111111\"", json);

        var back = JsonSerializer.Deserialize<FileOperation>(json, FileOperationJson.DefaultOptions);
        Assert.NotNull(back);
        Assert.Equal(OperationType.UndoReplace, back.Type);
        Assert.Equal("new", back.NewText);
        Assert.Equal(op.OpId, back.OpId);
        Assert.Equal(op.AgentId, back.AgentId);
        Assert.Equal(op.DelegationId, back.DelegationId);
        Assert.Equal(op.Timestamp, back.Timestamp);
        Assert.True(back.IsInverse);
    }
}
