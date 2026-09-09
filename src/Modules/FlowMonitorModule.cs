using Orange.Ams.Systems;

namespace Orange.Ams;

/// <summary>
/// 流程监视器模块——由桥接层运行时注入主 agent。
/// 持 FlowMonitorSystem，维护后代 agent 的状态树。
/// 继承 ModuleBase（非 BridgeModuleBase），生命周期由注入方（AvaloniaBridgeModule）全权管理。
/// 桥接层通过模块的 System 拉取树快照，转换为 UI DTO。
/// </summary>
public sealed class FlowMonitorModule : ModuleBase
{
    /// <summary>流程监视器 System（CreateSystems 后可用）。</summary>
    internal FlowMonitorSystem? MonitorSystem { get; private set; }

    /// <summary>创建附着的 FlowMonitorSystem。</summary>
    public override IEnumerable<ISystem> CreateSystems(Agent owner)
    {
        MonitorSystem = new FlowMonitorSystem(this, owner);
        yield return MonitorSystem;
    }

    /// <summary>初始化：注册 AgentRegistry 事件 + 构建初始活跃树。</summary>
    internal void Initialize()
    {
        MonitorSystem?.Initialize();
    }

    /// <summary>拉取完整树快照。</summary>
    internal IReadOnlyList<MonitorNode> GetTreeSnapshot() => MonitorSystem?.GetTreeSnapshot() ?? Array.Empty<MonitorNode>();

    /// <summary>清理：取消订阅 AgentRegistry 事件。</summary>
    protected internal override void OnDestroy()
    {
        MonitorSystem?.Cleanup();
        base.OnDestroy();
    }
}
