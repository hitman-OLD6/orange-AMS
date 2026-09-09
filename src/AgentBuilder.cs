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
    /// 读档不触发恢复编排（BuildAgentFromArchive 尾部已迁除，Q6:b）——恢复由根句柄
    /// <c>AgentHandle.Restore(bool recursive, AgentArchiveMetadata? meta = null)</c> 承担（宿主经 <c>Start</c> 触发，
    /// R9/Q3a:b）。故此处保持默认 skipRestore=false（设为 true 会触发展示模式 + 跳过 MCP/动态包恢复，P5 裁定）。
    /// </summary>
    /// <param name="archiveId">完整存档 ID（{agentId}#{version}）。</param>
    /// <param name="store">存档存储后端。</param>
    /// <returns>重建的 Agent（恢复编排由宿主经根句柄触发，含递归读档的运行时中断子 agent）。</returns>
    public static Agent Load(string archiveId, IArchiveStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        var data = store.Load(archiveId)
            ?? throw new InvalidOperationException($"存档 '{archiveId}' 不存在");
        return Systems.ArchiveSystem.BuildAgentFromArchive(store, data, toolSourceAgent: null);
    }
}
