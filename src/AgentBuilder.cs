using Orange.Ams.Serialization;

namespace Orange.Ams;

/// <summary>
/// Agent 构建器——负责 Agent 生成流程编排的统一入口。
/// </summary>
public static class AgentBuilder
{
    /// <summary>
    /// 根据 AgentOptions 创建 Agent。参数校验后转发到 Agent 构造函数。
    /// </summary>
    public static Agent Create(AgentOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new Agent(options);
    }

    /// <summary>
    /// 从存档读档重建 Agent（顶层入口）。
    /// 工具 + AiServiceManager 不在此注入（宿主程序在读档后注入）。
    /// </summary>
    /// <param name="archiveId">完整存档 ID（{agentId}#{version}）。</param>
    /// <param name="store">存档存储后端。</param>
    /// <returns>重建的 Agent（含递归读档的运行时中断子 agent）。</returns>
    public static Agent Load(string archiveId, IArchiveStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        var data = store.Load(archiveId)
            ?? throw new InvalidOperationException($"存档 '{archiveId}' 不存在");
        return Systems.ArchiveSystem.BuildAgentFromArchive(store, data, toolSourceAgent: null);
    }
}
