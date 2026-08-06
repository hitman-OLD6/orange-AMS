using Orange.Ams.AiService;
using Orange.Ams.Context;
using Orange.Ams.Context.Records;
using Orange.Ams.Tools;

namespace Orange.Ams.Systems;

/// <summary>
/// 验证用上帝机制——附着在 AgentFlowModule 上（与 RunFlowSystem 同宿主）。
/// 通过 internal PostSignal 投递信号。不考虑代码质量，作为功能原型和后续开发指导。
/// </summary>
public sealed class DebugSystem(AgentFlowModule host, Agent owner) : SystemBase(host, owner)
{
    private volatile bool _isRunning;

    /// <summary>提交用户输入（投递 UserInputSignal）。</summary>
    public void SubmitUserInput(string content)
    {
        host.PostSignal(new UserInputSignal(content));
    }

    /// <summary>上帝入口：投递任意信号。</summary>
    public void PostSignal(FlowSignal signal)
    {
        host.PostSignal(signal);
    }

    /// <summary>
    /// 直接触发工具调用链路（绕过 LLM）。
    /// 用构造的 AiResponse 调用 ReplyParseSystem.ParseAsync，
    /// 触发 Handle 创建 → ExecuteLayer（fire-and-forget）→ layer 完成投递 LayerCompleteSignal（ADR 0026）。
    /// 不启动 RunFlowSystem 也能调用——仅测试工具执行链路本身。
    /// </summary>
    public async Task<ParseResult> TriggerToolCallsDirectly(AiResponse fakeResponse, CancellationToken ct)
    {
        return await Owner.Conversation!.ParseSystem!.ParseAsync(fakeResponse, ct).ConfigureAwait(false);
    }

    /// <summary>转发到 RunFlowSystem，直接转发 ct（不包装内部 CTS）。</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        _isRunning = true;
        try
        {
            await host.FlowSystem!.RunAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _isRunning = false;
        }
    }

    // ===== 测试辅助方法 =====

    /// <summary>查询 RunAsync 是否在运行。</summary>
    public bool IsRunning => _isRunning;

    /// <summary>获取对话历史快照。</summary>
    public IReadOnlyList<ContainerEntry> GetConversationSnapshot()
    {
        return Owner.Conversation!.Entries;
    }

    /// <summary>轮询等待对话历史达到指定条目数（测试同步用）。</summary>
    public async Task WaitForEntriesAsync(int count, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            if (Owner.Conversation!.Entries.Count >= count)
                return;
            await Task.Delay(50, ct).ConfigureAwait(false);
        }
    }

    /// <summary>查看 layer 状态（Handle 列表、是否完成等，ADR 0024：SignalPosted 已移除）。</summary>
    internal LayerState? GetLayerState(string layerId)
    {
        return Owner.ToolRegistry!.GetLayerState(layerId);
    }
}
