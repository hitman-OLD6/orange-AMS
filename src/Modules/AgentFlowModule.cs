using System.Text.Json.Nodes;
using System.Threading.Channels;
using System.Threading.Tasks.Dataflow;

using Orange.Ams.Context;
using Orange.Ams.Serialization;
using Orange.Ams.Systems;
using Orange.Ams.Tools;

namespace Orange.Ams;

/// <summary>
/// Agent 流程模块——核心模块，管理事件驱动流程。
/// 持有流程信号 Channel，提供 PostSignal 写入 + Reader 读取。
/// ADR 0026：废弃等待层表。流程控制由 LayerCompleteSignal + RunFlowSystem.FlowState 驱动。
/// 归档序列化：提取 Channel 待处理信号（FlowSignal 快照）+ 阻塞执行表（阶段 7 重写为 blockingLayers）。
/// </summary>
public sealed class AgentFlowModule : CoreModuleBase
{
    // ===== Channel =====

    private Channel<FlowSignal> _channel = Channel.CreateUnbounded<FlowSignal>(
        new UnboundedChannelOptions { SingleReader = true });

    /// <summary>Channel 读取器（同程序集内 RunFlowSystem 访问）。</summary>
    internal ChannelReader<FlowSignal> Reader => _channel.Reader;

    /// <summary>投递流程信号（同程序集内 ToolExecutionSystem/DebugSystem 访问）。</summary>
    internal void PostSignal(FlowSignal signal)
    {
        ArgumentNullException.ThrowIfNull(signal);
        _channel.Writer.TryWrite(signal);
    }

    // ===== Dataflow 广播 =====

    // C5 修复：BroadcastBlock 使用 identity 克隆（FlowEvent 均为不可变引用类型）。
    // StreamStartedEvent 的多播支持由 Bridge 层自行调用 CreateMulticastReader() 实现，
    // 无需在此处额外包裹一层。
    private BroadcastBlock<FlowEvent> _eventBlock = new(null);

    /// <summary>投递流程事件（同程序集内 RunFlowSystem 访问）。</summary>
    internal void PostFlowEvent(FlowEvent evt)
    {
        ArgumentNullException.ThrowIfNull(evt);
        _eventBlock.Post(evt);
    }

    /// <summary>事件广播源（供桥接 System 建立 LinkTo 链接）。</summary>
    internal ISourceBlock<FlowEvent> EventBlock => _eventBlock;

    // ===== 公开输入门户 =====

    /// <summary>
    /// 提交用户输入——反腐蚀层入口，不暴露 FlowSignal 体系。
    /// 供桥接模块通过 Owner.AgentFlow!.SubmitUserInput 调用。
    /// 防卫：Flowsystem 忙碌时拒绝投递（/IsFlowIdle == false/），避免在活跃委托/工具执行期间污染上下文。
    /// </summary>
    public void SubmitUserInput(string content)
    {
        if (Owner?.IsDestroyed == true)
            throw new ObjectDisposedException(nameof(Agent));
        // 防卫：agent 繁忙时拒绝新用户输入（双重守卫——RunFlowSystem 收到也会拒绝，此处提前阻止信号入 Channel）
        if (FlowSystem is not null && !FlowSystem.IsFlowIdle)
        {
            return;
        }
        PostSignal(new UserInputSignal(content));

        // LPP 热重启：通知阶段管理模块（如果存在）检查是否需要重置循环计数器
        Owner?.GetModule<PhaseManagementModule>()?.NotifyUserInput();
    }

    /// <summary>
    /// 静默重试请求--投递 RetryRequestSignal 驱动 agent 重新发起 API 请求，不注入对话历史文本。
    /// 防卫：FlowSystem 忙碌时拒绝投递（同 SubmitUserInput 双重守卫）。
    /// 供 DelegationFlowMonitor 在 API 请求失败重试时调用。
    /// </summary>
    public void RequestRetry()
    {
        if (Owner?.IsDestroyed == true)
            throw new ObjectDisposedException(nameof(Agent));
        if (FlowSystem is not null && !FlowSystem.IsFlowIdle)
        {
            return;
        }
        PostSignal(new RetryRequestSignal());
    }

    // ===== 强类型 System 属性 =====

    /// <summary>流程编排机制（同程序集内 DebugSystem 访问）。</summary>
    internal RunFlowSystem? FlowSystem { get; private set; }

    /// <summary>当前流程状态——懒拉取自 RunFlowSystem。供 FlowMonitorSystem 等查询。</summary>
    internal FlowState FlowState => FlowSystem?.FlowState ?? FlowState.Idle;

    /// <summary>验证用上帝机制（测试/program 直接访问）。</summary>
    public DebugSystem? DebugSystem { get; private set; }

    // ===== System 注册 =====

    /// <summary>创建附着的 System：RunFlowSystem + DebugSystem。</summary>
    public override IEnumerable<ISystem> CreateSystems(Agent owner)
    {
        // 从其他模块取强类型 System 引用（fail-fast：null 则抛）
        var contextBuild = owner.ContextManager!.BuildSystem
            ?? throw new InvalidOperationException("ContextManagerModule.BuildSystem 未创建——AgentFlowModule 必须最后注册");
        var selection = owner.AiService!.SelectionSystem
            ?? throw new InvalidOperationException("AiServiceModule.SelectionSystem 未创建——AgentFlowModule 必须最后注册");
        var request = owner.AiService!.RequestSystem
            ?? throw new InvalidOperationException("AiServiceModule.RequestSystem 未创建——AgentFlowModule 必须最后注册");
        var replyParse = owner.Conversation!.ParseSystem
            ?? throw new InvalidOperationException("ConversationModule.ParseSystem 未创建——AgentFlowModule 必须最后注册");

        var roleSwitch = owner.Role!.RoleSwitchSystem
            ?? throw new InvalidOperationException("RoleModule.RoleSwitchSystem 未创建——AgentFlowModule 必须最后注册");

        FlowSystem = new RunFlowSystem(this, owner, contextBuild, selection, request, replyParse, roleSwitch);
        DebugSystem = new DebugSystem(this, owner);

        yield return FlowSystem;
        yield return DebugSystem;
    }

    // ===== 归档序列化（运行时对象内部记录）=====

    /// <summary>无参构造（反射创建空壳 + 外部直接构造）。</summary>
    public AgentFlowModule() { }

    /// <inheritdoc />
    protected override void WriteArchive(ArchiveWriter writer)
    {
        // 提取 Channel 待处理信号（非破坏性：读出后回填）
        var pendingSignals = new List<FlowSignal>();
        while (_channel.Reader.TryRead(out var signal))
            pendingSignals.Add(signal);
        // 回填到 Channel（保持原顺序）
        foreach (var s in pendingSignals)
            _channel.Writer.TryWrite(s);

        var signalsArray = new JsonArray();
        foreach (var s in pendingSignals)
            signalsArray.Add(SerializeSignal(s));
        writer.Write("pendingSignals", signalsArray);

        // 阶段 7 追加 blockingLayers 序列化（阻塞执行表快照）
        WriteBlockingLayers(writer);
    }

    /// <inheritdoc />
    protected override void ReadArchive(ArchiveReader reader)
    {
        // 重建 Channel（新建实例，供新 RunFlowSystem 读取）
        _channel = Channel.CreateUnbounded<FlowSignal>(
            new UnboundedChannelOptions { SingleReader = true });
        // F2: 不重建 _eventBlock——桥接层/DelegationFlowMonitor 已在 Agent 注册时链接原实例，
        // 重建会导致读档后 FlowEvent 全部丢失（事件断链）。原实例新建未 Complete，保留安全。

        // 回填待处理信号
        if (reader.ReadArray("pendingSignals") is { } sigArr)
        {
            foreach (var item in sigArr)
            {
                if (item is JsonObject sigObj)
                {
                    var signal = DeserializeSignal(sigObj);
                    if (signal is not null)
                        _channel.Writer.TryWrite(signal);
                }
            }
        }

        // 阶段 7 回填阻塞执行表
        ReadBlockingLayers(reader);
    }

    /// <summary>序列化单个 FlowSignal（按子类类型标记，ADR 0026：LayerCompleteSignal 取代 ToolUpdateSignal）。</summary>
    private static JsonObject SerializeSignal(FlowSignal signal)
    {
        return signal switch
        {
            UserInputSignal u => new JsonObject
            {
                ["type"] = "UserInput",
                ["content"] = u.Content,
            },
            LayerCompleteSignal l => new JsonObject
            {
                ["type"] = "LayerComplete",
                ["layerId"] = l.LayerId,
            },
            RoleSwitchSignal r => new JsonObject
            {
                ["type"] = "RoleSwitch",
                ["targetRoleId"] = r.TargetRoleId,
            },
            _ => new JsonObject { ["type"] = "Unknown" },
        };
    }

    /// <summary>反序列化单个 FlowSignal。</summary>
    private static FlowSignal? DeserializeSignal(JsonObject obj)
    {
        var type = obj.GetNullableString("type");
        return type switch
        {
            "UserInput" => new UserInputSignal(obj.GetString("content")),
            "LayerComplete" => new LayerCompleteSignal(obj.GetString("layerId")),
            "RoleSwitch" => new RoleSwitchSignal(obj.GetString("targetRoleId")),
            _ => null,
        };
    }

    /// <summary>销毁回调：关闭 Channel + Complete BroadcastBlock。</summary>
    protected internal override void OnDestroy()
    {
        _channel.Writer.TryComplete();
        _eventBlock.Complete();
    }

    // ===== 阻塞执行表归档（ADR 0027）=====

    /// <summary>读档回填的阻塞执行表条目（运行时不维护，仅读档后供 RestoreFlowStateAsync 使用）。</summary>
    private List<BlockingLayerEntry> _archivedBlockingLayers = new();

    /// <summary>读档回填的阻塞执行表（供 ArchiveSystem.RestoreFlowStateAsync 读取，ADR 0027）。</summary>
    internal IReadOnlyList<BlockingLayerEntry> ArchivedBlockingLayers => _archivedBlockingLayers;

    /// <summary>从 ToolRegistryModule.GetLayerSnapshots() 拉取阻塞执行表快照并写入存档。</summary>
    private void WriteBlockingLayers(ArchiveWriter writer)
    {
        var snapshots = Owner?.ToolRegistry?.GetLayerSnapshots() ?? Array.Empty<LayerSnapshot>();
        var arr = new JsonArray();
        foreach (var snap in snapshots)
        {
            var pending = new JsonArray();
            foreach (var id in snap.PendingToolCallIds)
                pending.Add(id);
            arr.Add(new JsonObject
            {
                ["layerId"] = snap.LayerId,
                ["isAsync"] = snap.IsAsync,
                ["pendingToolCallIds"] = pending,
            });
        }
        writer.Write("blockingLayers", arr);
    }

    /// <summary>从存档读回阻塞执行表到 _archivedBlockingLayers。</summary>
    private void ReadBlockingLayers(ArchiveReader reader)
    {
        _archivedBlockingLayers = new List<BlockingLayerEntry>();
        if (reader.ReadArray("blockingLayers") is { } arr)
        {
            foreach (var item in arr)
            {
                if (item is JsonObject obj)
                {
                    var layerId = obj.GetString("layerId");
                    var isAsync = obj.GetBool("isAsync", false);
                    var pending = new List<string>();
                    if (obj.GetArray("pendingToolCallIds") is { } pArr)
                    {
                        foreach (var p in pArr)
                        {
                            if (p?.GetValue<string>() is { } s)
                                pending.Add(s);
                        }
                    }
                    _archivedBlockingLayers.Add(new BlockingLayerEntry(layerId, isAsync, pending.AsReadOnly()));
                }
            }
        }
    }
}

/// <summary>阻塞执行表条目（ADR 0027，读档后供 RestoreFlowStateAsync 使用）。</summary>
internal sealed class BlockingLayerEntry
{
    /// <summary>layer 标识。</summary>
    public string LayerId { get; }
    /// <summary>是否异步 layer。</summary>
    public bool IsAsync { get; }
    /// <summary>该 layer 下 pending 的 ToolCallId 列表。</summary>
    public IReadOnlyList<string> PendingToolCallIds { get; }

    public BlockingLayerEntry(string layerId, bool isAsync, IReadOnlyList<string> pendingToolCallIds)
    {
        LayerId = layerId ?? throw new ArgumentNullException(nameof(layerId));
        IsAsync = isAsync;
        PendingToolCallIds = pendingToolCallIds ?? Array.Empty<string>();
    }
}
