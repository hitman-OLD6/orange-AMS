using Orange.Ams.Handles;

namespace Orange.Ams.Bridges;

/// <summary>
/// 命令行桥接模块——继承 BridgeModuleBase，agent 句柄 + 外部程序接口。
/// 双重身份：对内是 agent 的桥接模块（注册到 agent 容器），对外是外部程序操作 agent 的句柄。
/// IOutputRenderer 通过构造函数注入（fail-fast）。
/// ADR 0029：从内核迁移到 app 层（具体实现在 app，抽象 BridgeModuleBase 留内核）。
/// </summary>
public sealed class BridgeModule : BridgeModuleBase
{
    private readonly IOutputRenderer _renderer;
    private BridgeSystem? _bridgeSystem;
    private Task? _runFlowTask;
    private AgentHandle? _rootHandle;

    /// <summary>输出渲染器（同程序集内 BridgeSystem 访问）。</summary>
    internal IOutputRenderer Renderer => _renderer;

    /// <summary>桥接 System（同程序集内测试访问）。</summary>
    internal BridgeSystem? System => _bridgeSystem;

    public BridgeModule(IOutputRenderer renderer)
    {
        _renderer = renderer ?? throw new ArgumentNullException(nameof(renderer));
    }

    /// <summary>
    /// 创建附着的 System：BridgeSystem，并建立 Dataflow 链接。
    /// SetupLink 在 yield 前调用，确保链接在 AttachSystem 之前建立。
    /// </summary>
    public override IEnumerable<ISystem> CreateSystems(Agent owner)
    {
        _bridgeSystem = new BridgeSystem(this, owner);
        _bridgeSystem.SetupLink(owner.AgentFlow!);
        yield return _bridgeSystem;
    }

    // === 公开 API ===

    /// <summary>
    /// 非阻塞启动核心流程 + 事件循环（后台任务），立即返回。
    /// 经根 agent 句柄启动（QB7-a）：宿主创建根句柄（不入管理器，句柄树根 Q10b），
    /// Initialize 链接宿主 ct（Q9a：ct 包装——取消传播等价于直接转发），经 AgentFlow.RunAsync 启动主循环。
    /// 注意：与 DebugSystem.RunAsync 互斥——两者都会启动 RunFlowSystem.RunAsync，
    /// 同时调用会导致 SingleReader Channel 抛异常。
    /// </summary>
    public override void Start(CancellationToken ct)
    {
        _bridgeSystem!.ResetIdle();
        _rootHandle = new AgentHandle("root-agent");
        _rootHandle.Initialize(ct);
        _runFlowTask = Owner!.AgentFlow!.RunAsync(_rootHandle);
    }

    /// <summary>
    /// 投递用户输入 + 等待 FlowIdleEvent（一次完整流程含自循环结束）。
    /// 正常流程错误不抛异常（FlowErrorEvent 已由 renderer 处理，FlowIdleEvent 完成 TCS）。
    /// ct 取消时抛 OperationCanceledException。
    /// </summary>
    public override async Task SubmitAndWaitAsync(string input, CancellationToken ct)
    {
        _bridgeSystem!.ResetIdle();
        Owner!.AgentFlow!.SubmitUserInput(input);
        await _bridgeSystem.WaitForIdleAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 等待所有后台任务结束：先等核心流程结束，再 Complete ActionBlock，再等事件处理完。
    /// </summary>
    public override async Task WaitForCompletionAsync(CancellationToken ct)
    {
        if (_runFlowTask != null)
        {
            await _runFlowTask.ConfigureAwait(false);
        }
        _bridgeSystem!.Complete();
        await _bridgeSystem.Completion.ConfigureAwait(false);
    }

    /// <summary>便捷方法 = Start(ct) + await WaitForCompletionAsync(ct)。阻塞直到 ct 取消或 Channel 关闭。</summary>
    public override async Task RunAsync(CancellationToken ct)
    {
        Start(ct);
        await WaitForCompletionAsync(ct).ConfigureAwait(false);
    }
}
