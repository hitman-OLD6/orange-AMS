namespace Orange.Ams;

/// <summary>
/// 委托后端工厂——app 级单例类（非静态）。
/// 提供通用后端创建方法，两条路径复用（agent 发起 + 嵌套委托）。
/// 流程：解析后端定义 → 生成 DelegationId → 调 CreateBackendModule → RegisterBackendModule → 创建句柄 → 启动 ExecuteAsync。
/// </summary>
public sealed class DelegationBackendFactory
{
    /// <summary>单例实例。</summary>
    public static DelegationBackendFactory Instance { get; } = new();

    private DelegationBackendFactory() { }

    /// <summary>
    /// 创建委托后端——产生后端模块 + 句柄，启动后端 System 执行。
    /// 返回句柄供发起者 await ReportTask 获取汇报。
    /// </summary>
    /// <param name="agent">所属 Agent（后端模块注册到的容器）。</param>
    /// <param name="def">委托类型定义。</param>
    /// <param name="delegationJson">委托 JSON 内容。</param>
    /// <param name="layerId">委托所属 layer 标识（ADR 0027，可选）。</param>
    /// <param name="useGrill">是否启用 grill 对齐流程（默认 false）。</param>
    /// <param name="toolCallId">发起委托的工具调用 ID（SubmitDelegation/LoadAgentArchive），用于汇报定位注入。可选。</param>
    /// <param name="skillIds">要预装到子 Agent 的 Skill ID 列表（可选，仅 SubAgent 类后端生效）。</param>
    /// <returns>(委托句柄, 后端模块)。</returns>
    public static (DelegationHandle Handle, DelegationBackendModule Backend) CreateBackend(
        Agent agent,
        DelegationDefinition def,
        string delegationJson,
        string? layerId,
        bool useGrill = false,
        string? toolCallId = null,
        string[]? skillIds = null)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(def);
        ArgumentNullException.ThrowIfNull(delegationJson);

        // 1. 解析后端定义
        var backendDef = BackendDefinitionRegistry.Get(def.BackendDefinitionId)
            ?? throw new InvalidOperationException($"后端定义 '{def.BackendDefinitionId}' 未注册");

        // 2. 生成 DelegationId
        var delegationId = Guid.NewGuid().ToString("N");

        // 3. 调 BackendDefinition 创建后端模块（未注册状态）——BackendConfigJson 经 Resolver 反序列化
        var backendConfig = BackendConfigResolver.Resolve(def.BackendDefinitionId, def.BackendConfigJson);
        var backendModule = backendDef.CreateBackendModule(agent, delegationId, def.TypeId, backendConfig);

        // 设置原始委托 JSON（供后端 System 格式化委托内容）
        backendModule.DelegationJson = delegationJson;

        // 设置 layerId
        if (layerId is not null)
            backendModule.LayerId = layerId;

        // 设置 useGrill
        backendModule.UseGrill = useGrill;

        // 设置 toolCallId（汇报定位注入用）
        backendModule.ToolCallId = toolCallId;

        // 设置 SkillIds（预装 Skill 到子 Agent，仅 SubAgent 类后端生效；MCP 增强后端走自身 PreloadedSkillIds 通道）
        if (skillIds is { Length: > 0 } && backendModule is SubAgentBackendModule subBackend)
        {
            subBackend.SkillIds = skillIds;
        }

        // 4. 注册后端模块到 Agent
        agent.RegisterBackendModule(backendModule);

        // 4b. 注册为上下文贡献者 + 工具可见性贡献者（合并原 ReportModule 职责）
        agent.ContextManager!.RegisterContributor(backendModule);
        agent.ToolRegistry!.RegisterVisibilityContributor(backendModule);

        // 5. 获取后端 System
        var backendSystem = backendModule.BackendSystem
            ?? throw new InvalidOperationException($"后端模块 '{backendModule.GetType().Name}' 未创建 BackendSystem");

        // 6. 创建句柄（带 Abort/Archive 回调）
        var handle = new DelegationHandle(
            delegationId,
            onAbort: () => backendSystem.Abort(),
            onArchive: () => backendSystem.Archive());

        // 7. 建立双向引用
        backendModule.SetHandle(handle);

        // 8. 启动后端 System 执行（fire-and-forget，发起者通过 handle.ReportTask 等待）
        _ = Task.Run(async () =>
        {
            try
            {
                await backendSystem.ExecuteAsync(handle).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // ExecuteAsync 内部已 catch 设置 FailureReport，此处兜底
                if (!handle.ReportTask.IsCompleted)
                {
                    var errorJson = System.Text.Json.JsonSerializer.Serialize(new { error = ex.Message });
                    backendModule.WriteReport("Failure", errorJson);
                    handle.SetReport(new Report("Failure", errorJson));
                }
            }
        });

        return (handle, backendModule);
    }
}
