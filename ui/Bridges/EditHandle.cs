using System.Text.Json.Nodes;

using Orange.Ams.Editing;

namespace Orange.Ams.UI.Bridges;

/// <summary>
/// 编辑结果（ADR 0033）-- EditHandle.Apply 的返回值，反馈成功/失败 + 错误信息。
/// </summary>
public sealed record EditResult(bool Success, string? Error)
{
    public static EditResult Ok() => new(true, null);
    public static EditResult Fail(string msg) => new(false, msg);
}

/// <summary>
/// 编辑句柄（ADR 0033 IQ2 方案 b）-- 桥接层 sealed class，持有编辑目标引用 + agentId + 有效性标志。
/// 桥接层构造并管理生命周期，VM 持有引用。切换选中时桥接层置旧句柄 IsValid=false。
/// VM 不感知内核定位细节，仅经 Apply/OriginalSnapshot 操作。
/// </summary>
public sealed class EditHandle
{
    private readonly IExternallyEditable _target;
    private readonly Guid _agentId;
    private bool _isValid;
    private readonly JsonObject _originalSnapshot;

    /// <summary>是否为孤儿 agent 编辑句柄（S5：孤儿 agent 不在 AgentRegistry，Apply 跳过 Registry 检查）。</summary>
    public bool IsOrphan { get; }

    internal EditHandle(IExternallyEditable target, Guid agentId, bool isOrphan = false)
    {
        _target = target;
        _agentId = agentId;
        _isValid = true;
        IsOrphan = isOrphan;
        _originalSnapshot = target.WriteSnapshot().ToJsonObject();
    }

    /// <summary>句柄是否仍有效（切换选中时被 Invalidate）。</summary>
    public bool IsValid => _isValid;

    /// <summary>构造时缓存的原快照（供 GetSnapshot 直接返回，避免重复序列化）。</summary>
    public JsonObject OriginalSnapshot => _originalSnapshot;

    /// <summary>关联的 Agent Id（供 RefreshAfterEdit 使用）。</summary>
    internal Guid AgentId => _agentId;

    /// <summary>置失效（切换选中时由桥接层调用）。</summary>
    internal void Invalidate() => _isValid = false;

    /// <summary>
    /// 应用修改后的 JSON 到内核目标。
    /// 校验：句柄有效 + agent 未销毁 + 键集一致。通过后调 target.ApplySnapshot。
    /// </summary>
    public EditResult Apply(JsonObject modifiedJson)
    {
        if (!_isValid)
            return EditResult.Fail("句柄已失效");

        // S5：孤儿 agent 不在 AgentRegistry，跳过 Registry 检查
        if (!IsOrphan)
        {
            var agent = AgentRegistry.Get(_agentId);
            if (agent is null || agent.IsDestroyed)
                return EditResult.Fail("Agent 已销毁");
        }

        // 校验键集一致（不允许删键/加键）
        var originalKeys = new HashSet<string>(((System.Collections.Generic.IDictionary<string, JsonNode?>)_originalSnapshot).Keys);
        var modifiedKeys = new HashSet<string>(((System.Collections.Generic.IDictionary<string, JsonNode?>)modifiedJson).Keys);
        if (!originalKeys.SetEquals(modifiedKeys))
            return EditResult.Fail("键集不一致");

        try
        {
            var reader = new EditSnapshotReader(modifiedJson);
            _target.ApplySnapshot(reader);
            return EditResult.Ok();
        }
        catch (Exception ex)
        {
            return EditResult.Fail(ex.Message);
        }
    }
}
