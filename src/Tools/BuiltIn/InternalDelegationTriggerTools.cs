using System.Text.Json;

using Orange.Ams.Tools;

namespace Orange.Ams.Tools.BuiltIn;

/// <summary>
/// 内部委托触发工具集--内置静态工具类。
/// 经 ToolReflectionScanner.ScanType 注册。可见性经 AllowedToolNames 白名单授权（debug Role 配置触发 tool 名）。
/// </summary>
[ToolPackage("internal-delegation")]
public static class InternalDelegationTriggerTools
{
    /// <summary>
    /// 发起内部委托，切换到目标 role 执行。不阻塞（不 await handle.ReportTask）。
    /// 经 DelegationHandler.CreateBackend 创建后端 + 同步 SwitchRole 切目标 role。
    /// </summary>
    [ToolFunction("发起内部委托，切换到目标 role 执行。不阻塞。")]
    public static ToolResult RequestInternalDelegation(
        [ToolParameter("内部委托类型 TypeId")] string delegationType,
        [ToolParameter("按委托 Schema 填写的委托 JSON")] string delegationJson,
        ToolCallContext context = null!)
    {
        try
        {
            var definition = DelegationTypeRegistry.Get(delegationType)
                ?? throw new InvalidOperationException($"委托类型 '{delegationType}' 未注册");

            // JSON 合法性校验
            if (!TryParseJson(delegationJson))
                return ToolResult.Error(context.ToolCallId, "委托 JSON 格式非法");

            // 经 CreateBackend 创建后端（启动 ExecuteAsync，fire-and-forget）
            var (handle, backend) = context.Agent.DelegationHandler!.CreateBackend(
                definition, delegationJson, context.LayerId);

            // 取后端模块的 TargetRoleId
            if (backend is not InternalDelegationBackendModule ibm)
                return ToolResult.Error(context.ToolCallId,
                    $"委托类型 '{delegationType}' 的后端不是内部委托后端");

            // 同步设置 OriginRoleId（在切 role 之前，消除 Task.Run 竞态）
            ibm.OriginRoleId = context.Agent.Role?.RoleId ?? "";
            ibm.IsActive = true;

            // 工具内直接 SwitchRole（R9：role 切换是工具执行的同步副作用）
            context.Agent.Role!.RoleSwitchSystem!.SwitchRole(ibm.TargetRoleId);

            // 立即返回（不 await handle.ReportTask）
            var resultJson = JsonSerializer.Serialize(new
            {
                initiated = true,
                targetRoleId = ibm.TargetRoleId,
            });
            return ToolResult.Success(context.ToolCallId, resultJson);
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, ex.Message);
        }
    }

    /// <summary>JSON 合法性校验。合法返回 true，非法返回 false。</summary>
    private static bool TryParseJson(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
