namespace Orange.Ams.Systems;

/// <summary>
/// Role 切换机制--附着于 RoleModule，编排 Role 切换：
/// 查找 RoleDefinition -> RoleModule.ApplyRole 换数据 -> ConfigSystem.Remerge 触发 Config 重新合并。
/// Remerge 内部 GetRoleConfig 读 Owner.Role?.RoleDefinition?.RoleConfigs，ApplyRole 后自动用新 RoleDefinition。
/// 异常不捕获（由 RunFlowSystem 的 try-catch 处理）。
/// </summary>
public sealed class RoleSwitchSystem(RoleModule host, Agent owner) : SystemBase(host, owner)
{
    /// <summary>
    /// 切换 Role：查找 RoleDefinition -> ApplyRole 换数据 -> ConfigSystem.Remerge。
    /// </summary>
    /// <param name="targetRoleId">目标 RoleId。</param>
    /// <exception cref="ArgumentException">RoleDefinition 未找到时抛出。</exception>
    internal void SwitchRole(string targetRoleId)
    {
        var definition = RoleDefinitionRegistry.Get(targetRoleId)
            ?? throw new ArgumentException($"RoleDefinition '{targetRoleId}' 未注册", nameof(targetRoleId));

        // I3：Role 切换前删除旧路由令牌映射（避免服务被幽灵 token 独占 30 分钟）
        var oldToken = Owner.Role!.RoutingToken;
        if (oldToken is not null)
        {
            Owner.AiService?.Manager.RemoveToken(oldToken.Value);
        }

        Owner.Role!.ApplyRole(definition);

        // 触发 Config 重新合并（GetRoleConfig 读新 RoleDefinition 的 RoleConfigs）
        Owner.Config?.ConfigSystem?.Remerge();
    }
}
