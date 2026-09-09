// 动态提示词 hook 脚本——子 agent 初始化时加载动态提示词模块。
// 委托定义资产配置：Hooks.onChildCreated → 本脚本；dynamicPromptScript → 动态提示词脚本路径。
using System;
using Orange.Ams;

public static class DynamicPromptHook
{
    public static void Run(Agent agent, string delegationTypeId, string delegationJson)
    {
        // 幂等守卫：模块已加载（读档恢复场景，模块由 ArchiveSystem 恢复）则跳过，避免重复注册
        if (agent.GetModule<DynamicPromptModule>() is not null)
            return;
        var def = DelegationTypeRegistry.Get(delegationTypeId);
        if (def is null || string.IsNullOrEmpty(def.DynamicPromptScript))
            return;
        var module = new DynamicPromptModule { ScriptPath = def.DynamicPromptScript };
        module.Register(agent);
        agent.ContextManager?.RegisterContributor(module);
    }
}
