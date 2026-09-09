#if false
// ═══════════════════════════════════════════
//  封存：async_exec 异步执行声明工具（简化模型已移除）
//  原逻辑：LLM 调用 async_exec(layer) 把指定 layer 标记为异步，异步 layer 完成不投递 LayerCompleteSignal。
//  简化后：同一次回复的所有 tool_call 共享同一 auto layer，全部完成后再启动流程，无需异步声明。
//  注：LayerState.IsAsync / SetLayerAsync / LayerIdleSignal 基础设施保留，供 grill 模式 AnswerComplete 内部使用。
// ═══════════════════════════════════════════

using System.Text.Json;

using Orange.Ams.Tools;

namespace Orange.Ams.Tools.BuiltIn;

/// <summary>
/// 异步执行声明工具（ADR 0026）——内置框架工具。
/// async_exec(layer) 把指定 layer 标记为异步：异步 layer 完成不投递 LayerCompleteSignal，结果下轮可见。
/// **解析阶段处理**——ReplyParseSystem 按 FunctionName=="async_exec" 识别，不创建 Handle、不注册 layer、
/// 不写 pending ToolResultRecord，直接调 ApplyAsyncMark 内联处理并写 final ToolResultRecord。
/// 此方法的 [ToolFunction] 签名仅用于 schema 生成；正常执行路径不会调用 InvokeAsync（被解析阶段拦截）。
/// 不注入协议 layer 参数（ToolRegistrySystem.InjectProtocolParams 按工具名跳过）。
/// 不纳入 Role 白名单——可见性由 ConversationModule（IToolVisibilityContributor）控制：有 ToolResultRecord 时可见。
/// </summary>
[ToolPackage("ams")]
public static class AsyncExecTool
{
    /// <summary>
    /// 把指定 layer 标记为异步执行。异步 layer 完成不触发流程唤醒，结果下轮可见。
    /// layer 必须已存在（本轮已调用的工具所属 layer）；不存在返回 Error；已完成返回 ignored（幂等）。
    /// </summary>
    [ToolFunction("把指定 layer 标记为异步执行。异步 layer 完成不触发流程唤醒，结果下轮可见。layer 必须是本轮已调用的工具所属 layer。")]
    public static ToolResult async_exec(
        [ToolParameter("要标记为异步的 layer 名称（本轮工具调用时指定的 layer）")] string layer,
        ToolCallContext context = null!)
    {
        // 此方法体在正常工具执行路径下不会被调用——ReplyParseSystem 解析阶段拦截 async_exec，
        // 直接调 ApplyAsyncMark 内联处理（不创建 Handle）。保留此方法体用于 schema 生成 + 逻辑复用 + 防御性兜底。
        return ApplyAsyncMark(layer, context.Agent);
    }

    /// <summary>
    /// 异步标记逻辑（ReplyParseSystem 解析阶段直接调用，绕过 Handle 创建）。
    /// layer 不存在 → Error；已完成（CompletedCount==TotalCount）→ Success（ignored，幂等）；
    /// 未完成 → 置 IsAsync=true，返回 Success（{marked:true, layer}）。
    /// </summary>
    internal static ToolResult ApplyAsyncMark(string layer, Agent agent)
    {
        ArgumentNullException.ThrowIfNull(agent);
        if (string.IsNullOrEmpty(layer))
            return ToolResult.Error("async_exec", "layer 参数不能为空");

        var layerState = agent.ToolRegistry!.GetLayerState(layer);
        if (layerState is null)
            return ToolResult.Error("async_exec", $"layer '{layer}' 不存在");

        // 已完成 → 幂等 ignored
        if (layerState.CompletedCount == layerState.TotalCount)
            return ToolResult.Success("async_exec",
                $$"""{"marked":false,"layer":"{{layer}}","reason":"already complete"}""");

        layerState.IsAsync = true;
        return ToolResult.Success("async_exec",
            $$"""{"marked":true,"layer":"{{layer}}"}""");
    }
}
#endif
