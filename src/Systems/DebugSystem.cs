using Orange.Ams.AiService;
using Orange.Ams.Context;
using Orange.Ams.Context.Records;
using Orange.Ams.Tools;

namespace Orange.Ams.Systems;

/// <summary>
/// 测试专用旁路机制（P5 职责边界）——附着在 AgentFlowModule 上（与 RunFlowSystem 同宿主）。
/// 仅供测试/程序直接访问主循环的旁路入口（转发 RunAsync/SubmitUserInput/TriggerToolCallsDirectly）。
/// 生产路径一律经 RunFlowSystem（主循环）+ AgentFlowModule（输入门户）走正规流程，不依赖本机制。
/// 职责边界：本类不承担流程编排（归 RunFlowSystem），不承担输入守卫（归 AgentFlowModule 门户方法）。
/// </summary>
public sealed class DebugSystem(AgentFlowModule host, Agent owner) : SystemBase(host, owner)
{
    private volatile bool _isRunning;

    /// <summary>提交用户输入——转接门户（步骤机下用户输入经门户注入 WaitInputStep）。</summary>
    public void SubmitUserInput(string content)
    {
        host.SubmitUserInput(content);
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
