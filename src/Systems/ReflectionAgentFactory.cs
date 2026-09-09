using System.Text.Json.Nodes;

using Orange.Ams.Assets;
using Orange.Ams.Config;
using Orange.Ams.Serialization;
using Orange.Ams.Systems;

namespace Orange.Ams;

/// <summary>
/// 反思 agent 工厂（引擎侧）——从任务归档生成反思 agent（提示词优化闭环的启动点）。
/// 流程：
/// 1. 读档重建（BuildAgentFromArchive：skipRestore=true 不恢复旧 pending，skipRegistry=false 注册；
///    toolSourceAgent 注入工具/AiServiceManager）——保留任务对话上下文，委托后端以展示模式重建。
/// 2. 捕获原 Role 最新片段（RoleDefinitionRegistry 最新定义 + PromptFragmentManager 最新版）→
///    ReflectSubjectModule 注册（反思对象注入，非归档静态快照）。
/// 3. 切 ReflectorRole（数据 + 白名单 = 反思者工具集）。
/// 4. 反思模式开启（agent 级特例覆盖 reflectionMode=true + Remerge，非 role 级配置）。
/// 返回已注册、未启动的反思 agent；启动/销毁由宿主（OrangeApp）负责。
/// </summary>
public static class ReflectionAgentFactory
{
    /// <summary>
    /// 创建反思 agent。
    /// </summary>
    /// <param name="archiveId">完整存档 ID（{agentId}#{version}）。</param>
    /// <param name="store">存档存储后端。</param>
    /// <param name="toolSourceAgent">工具/AiServiceManager 来源 agent（宿主主 agent；null 时跳过注入，由宿主事后注入）。</param>
    /// <returns>已注册 AgentRegistry、Role=ReflectorRole、反思模式开启、未启动的反思 agent。</returns>
    public static Agent Create(string archiveId, IArchiveStore store, Agent? toolSourceAgent)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archiveId);
        ArgumentNullException.ThrowIfNull(store);

        var data = store.Load(archiveId)
            ?? throw new InvalidOperationException($"存档 '{archiveId}' 不存在");

        // 1. 读档重建（激活模式：注入工具 + 注册 AgentRegistry + 不恢复旧 pending 流程）。
        //    反思 agent 强制新 Agent.Id：保留任务上下文（对话/模块数据在存档中），但注册时与活跃主 agent
        //    （同归档 Id）不冲突；反思 agent 不参与委托恢复，新 Id 无副作用。注册后经 FlowMonitorSystem
        //    "未分配活跃 agent 作为根节点"逻辑自动显示在 agent 树（用户可选中查看/中断）。
        data["agentId"] = Guid.NewGuid().ToString();
        var agent = ArchiveSystem.BuildAgentFromArchive(
            store, data, toolSourceAgent, skipRestore: true, skipRegistry: false);

        // 2. 捕获原 Role 最新片段（反思对象）
        AttachReflectSubject(agent);

        // 3. 切 ReflectorRole（数据 + 白名单 = 反思者工具集）
        agent.Role?.SwitchRole("ReflectorRole");

        // 4. 反思模式开启（agent 级全局配置，非 role 级）
        EnableReflectionMode(agent);

        return agent;
    }

    /// <summary>捕获原 Role（读档恢复的 RoleId）最新片段，创建 ReflectSubjectModule 注册到 agent。</summary>
    private static void AttachReflectSubject(Agent agent)
    {
        var originalRoleId = agent.Role?.RoleId ?? "";
        if (string.IsNullOrEmpty(originalRoleId))
            return;

        var originalDef = RoleDefinitionRegistry.Get(originalRoleId);
        var fragmentId = originalDef?.PromptFragmentId ?? originalRoleId;
        var content = "";
        PromptFragmentInfo? info = null;

        if (originalDef?.PromptFragmentId is { } fid)
        {
            // 最新资产片段（非归档快照）——反思者优化的是最新版
            content = PromptFragmentManager.Instance.GetText(fid) ?? originalDef.PromptText;
            info = PromptFragmentManager.Instance.GetInfo(fid);
        }
        else
        {
            content = originalDef?.PromptText ?? "";
        }

        if (string.IsNullOrEmpty(content))
            content = $"(原任务 Role '{originalRoleId}' 无可用提示词片段)";

        var subject = new ReflectSubjectModule(originalRoleId, fragmentId, content, info);
        subject.Register(agent);
        agent.ContextManager?.RegisterContributor(subject);
    }

    /// <summary>开启反思模式：agent 级特例覆盖 reflectionMode=true（四层配置最高优先级，仅作用本 agent）。</summary>
    private static void EnableReflectionMode(Agent agent)
    {
        if (agent.Config is null)
            return;

        var cfgData = new JsonObject { ["reflectionMode"] = true };
        var cfg = ConfigBase.CreateFromJson("ConfigModule", cfgData);
        agent.Config.SetAgentOverride("ConfigModule", cfg);
        agent.Config.ConfigSystem?.Remerge();
    }
}
