namespace Orange.Ams.Systems;

using Orange.Ams.AiService;

/// <summary>
/// AI 服务选择机制--附着在 AiServiceModule 上。
/// 从 RoleModule.RoleId + Agent.Id + AiRequest 消息文本量构造 AiRequestContext，交给 ApiRequestSystem。
/// </summary>
public sealed class AiServiceSelectionSystem(AiServiceModule host, Agent owner) : SystemBase(host, owner)
{
    /// <summary>从 Agent 的 Role/Id + AiRequest 消息文本量构造选择参数（含关键词 + 缓存优先）。</summary>
    public AiRequestContext BuildContext(AiRequest request)
    {
        var roleId = Owner.Role?.RoleId ?? throw new InvalidOperationException("RoleModule 未初始化");
        var agentId = Owner.Id.ToString();
        var textVolume = ComputeTextVolume(request);

        // 模态参数构造：有注册表时用注册表 Keys，无注册表时用 Role 声明
        IReadOnlySet<Type>? requiredModalities = null;
        if (request.ModalityRegistries is { Count: > 0 })
        {
            requiredModalities = new HashSet<Type>(request.ModalityRegistries.Keys);
        }
        else
        {
            var roleModalities = Owner.Role?.RequiredModalities;
            if (roleModalities is { Count: > 0 })
                requiredModalities = roleModalities;
        }

        // 关键词 + 缓存优先：来自 RoleDefinition（默认性价比 / false）
        var roleDef = Owner.Role?.RoleDefinition;
        var keyword = roleDef?.Keyword ?? RoutingKeyword.Value;
        var cachePreferring = roleDef?.CachePreferring ?? false;

        return new AiRequestContext(roleId, agentId, textVolume, requiredModalities, keyword, cachePreferring);
    }

    /// <summary>计算 AiRequest 中所有消息的所有 Fragment 内容字符数总和。</summary>
    private static int ComputeTextVolume(AiRequest request)
    {
        int total = 0;
        foreach (var message in request.Messages)
        {
            foreach (var fragment in message.Fragments)
            {
                total += fragment.Content?.Length ?? 0;
            }
        }
        return total;
    }
}
