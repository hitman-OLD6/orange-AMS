using System.Text.Json.Serialization;

namespace Orange.Ams;

/// <summary>
/// 内部委托后端配置--InternalDelegationBackend 的特有配置。
/// 持有 TargetRoleId（内部委托的目标 RoleId，发起时切换到此 Role）。
/// 经 BackendConfigResolver 从 BackendConfigJson 反序列化（[JsonConstructor] 兼容 getter-only 属性）。
/// </summary>
public sealed class InternalDelegationBackendConfig : BackendConfig
{
    /// <summary>内部委托的目标 RoleId--发起内部委托时切换到此 Role 执行。</summary>
    public string TargetRoleId { get; }

    [JsonConstructor]
    public InternalDelegationBackendConfig(string targetRoleId)
    {
        TargetRoleId = targetRoleId ?? throw new ArgumentNullException(nameof(targetRoleId));
    }
}
