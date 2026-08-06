using System.Text.Json;

using Orange.Ams.Context.Records;
using Orange.Ams.Tools.BuiltIn;

namespace Orange.Ams.Tools;

/// <summary>工具执行机制--执行工具全流程 + 三段式错误处理 + fire-and-forget + layer 完成信号投递（ADR 0026）。</summary>
public sealed class ToolExecutionSystem(ToolRegistryModule registry, Agent owner) : SystemBase(registry, owner)
{
    /// <summary>
    /// 执行一个 layer 的所有工具调用（fire-and-forget，不 await）。
    /// 每个 Handle 完成后递增 layer 的 CompletedCount；阻塞 layer 全部完成时投递 LayerCompleteSignal（ADR 0026）。
    /// </summary>
    public void ExecuteLayer(string layerId, Agent agent)
    {
        var handles = registry.GetLayerHandles(layerId);

        // fire-and-forget：每个 Handle 独立启动，不 await
        foreach (var handle in handles)
        {
            _ = ExecuteHandleAndCheckWakeAsync(handle, agent, layerId);
        }
    }

    /// <summary>
    /// 执行单个 Handle + layer 完成信号投递（fire-and-forget 异常安全，方案 B）。
    /// 第一段：ExecuteHandleAsync（三段式逻辑），后执行阶段异常记录不崩溃。
    /// 第二段（ADR 0026）：Handle 完成后递增 layer 的 CompletedCount；
    ///   CompletedCount == TotalCount 且 !IsAsync -> 投递 LayerCompleteSignal(layerId)；
    ///   异步 layer（IsAsync=true）完成不投递。
    /// </summary>
    private async Task ExecuteHandleAndCheckWakeAsync(ToolCallHandle handle, Agent agent, string layerId)
    {
        bool signalPosted = false;
        bool wasAsync = false; // B1 修复：记录层是否为异步，fallback 时投递正确信号
        try
        {
            // ===== 第一段：执行 Handle =====
            try
            {
                await ExecuteHandleAsync(handle, agent).ConfigureAwait(false);
            }
            catch
            {
                // 后执行阶段异常已记录到 TCS，不崩溃（fire-and-forget 安全）
            }

            // ===== 第二段：layer 完成信号投递（ADR 0026：layer 级，非 tool 级）=====
            try
            {
                var (completed, total, isAsync, onCompleted) = registry.IncrementCompleted(layerId);
                wasAsync = isAsync;
                if (completed == total)
                {
                    if (!isAsync)
                    {
                        Owner.AgentFlow!.PostSignal(new LayerCompleteSignal(layerId));
                    }
                    else
                    {
                        // 异步层完成：投递 LayerIdleSignal 让 agent 回到空闲态
                        Owner.AgentFlow!.PostSignal(new LayerIdleSignal(layerId));
                    }
                    signalPosted = true; // 信号投递成功后立即标记，确保 onCompleted 抛异常不重投
                    // 调用层完成回调（在信号投递后，确保 LayerIdleSignal 先入 Channel）
                    onCompleted?.Invoke();
                }
                else
                {
                    signalPosted = true; // 非最后一个 Handle，无需投递信号
                }
            }
            catch (Exception ex)
            {
                // C2 修复：信号投递/计数异常时，仍需尝试投递 LayerCompleteSignal/LayerIdleSignal
                // 否则 RunFlowSystem 的 await foreach 将永久等待 -> agent 卡死
                Owner.AgentFlow?.PostFlowEvent(new FlowErrorEvent(ex));
                if (!signalPosted && !Owner.IsDestroyed)
                {
                    try
                    {
                        // B1 修复：根据 wasAsync 投递正确的信号类型
                        if (!wasAsync)
                            Owner.AgentFlow?.PostSignal(new LayerCompleteSignal(layerId));
                        else
                            Owner.AgentFlow?.PostSignal(new LayerIdleSignal(layerId));
                    }
                    catch { /* 最后手段，吞没 */ }
                }
            }
        }
        catch (Exception ex)
        {
            // 整体安全网：fire-and-forget 下不产生未观察异常
            // C2 修复：即使整体 catch 也确保信号投递
            Owner.AgentFlow?.PostFlowEvent(new FlowErrorEvent(ex));
            if (!signalPosted && !Owner.IsDestroyed)
            {
                try
                {
                    // B1 修复：根据 wasAsync 投递正确的信号类型
                    if (!wasAsync)
                        Owner.AgentFlow?.PostSignal(new LayerCompleteSignal(layerId));
                    else
                        Owner.AgentFlow?.PostSignal(new LayerIdleSignal(layerId));
                }
                catch { }
            }
        }
    }

    /// <summary>执行单个 Handle（三段式错误处理）。</summary>
    private async Task ExecuteHandleAsync(ToolCallHandle handle, Agent agent)
    {
        try
        {
            // ===== 前执行阶段 =====
            handle.Phase = ToolCallPhase.PreExec;

            // 决策 88：从 handle 直接取，不再通过 CallRecord
            var function = registry.GetToolFromAnyProvider(handle.FunctionName);

            if (function == null)
            {
                // 工具不存在 -> 执行阶段错误（也是结果）
                handle.CaughtException = new InvalidOperationException($"工具 '{handle.FunctionName}' 未注册");
                handle.Result = ToolResult.Error(handle.ToolCallId, $"工具 '{handle.FunctionName}' 未注册");
                FinalizeHandle(handle);
                return;
            }

            // 反序列化参数（失败 -> 执行阶段错误）
            IReadOnlyDictionary<string, object?> arguments;
            try
            {
                arguments = DeserializeArguments(handle.ArgumentsJson);
            }
            catch (Exception ex)
            {
                handle.CaughtException = ex;

                // SubmitReport 参数解析失败恢复：reportJson 过长导致 AI 响应截断时，
                // 参数 JSON 不完整无法解析。若不恢复，SubmitReport 永不执行，
                // 委托无法完成（多 agent 路径 LinkedCts 不取消 / 内部委托路径 ReportTcs 不设置）-> 子 agent 卡死。
                if (handle.FunctionName == "ams_SubmitReport")
                {
                    try
                    {
                        handle.Result = DelegationTools.RecoverSubmitReportParseError(
                            agent, handle.ToolCallId, handle.ArgumentsJson, ex);
                    }
                    catch (Exception recoverEx)
                    {
                        System.Diagnostics.Debug.WriteLine(
                            $"[ToolExecutionSystem] SubmitReport 恢复失败: {recoverEx.GetType().Name}: {recoverEx.Message}");
                        handle.Result = ToolResult.Error(handle.ToolCallId, $"参数解析失败: {ex.Message}");
                    }
                }
                else
                {
                    handle.Result = ToolResult.Error(handle.ToolCallId, $"参数解析失败: {ex.Message}");
                }

                // 更新 ToolResultRecord（pending->error），与正常路径一致
                // S1-Q1=A: final record 继承 CallRecord 的 OwnerRoleId
                var errCallPair = handle.OwnerEntry.GetToolRecords()
                    .FirstOrDefault(p => p.Call.ToolCallId == handle.ToolCallId);
                var errOwnerRoleId = errCallPair.Call?.OwnerRoleId ?? "";
                var errCreatedAt = errCallPair.Call?.CreatedAt ?? DateTime.UtcNow;
                var errResultRecord = handle.Result.ProduceResultRecord(handle.OwnerEntry.BuildId, errCreatedAt, errOwnerRoleId);
                handle.OwnerEntry.SetToolResult(handle.ToolCallId, errResultRecord);
                FinalizeHandle(handle);
                return;
            }

            // 构造上下文（决策 80：纯快照；ADR 0027：从 handle.Layer 注入 LayerId）
            var context = new ToolCallContext(
                handle.ToolCallId,
                arguments,
                agent,
                layerId: handle.Layer,
                parseEntryBuildId: handle.OwnerEntry.BuildId);

            // ===== 执行阶段 =====
            handle.Phase = ToolCallPhase.Executing;

            ToolResult result;
            try
            {
                // 执行工具，异常转为 ToolResult（不崩溃）
                result = await function.InvokeAsync(context, handle.CancellationToken);
            }
            catch (OperationCanceledException) when (handle.TimeoutCts.IsCancellationRequested)
            {
                // ADR 0024：超时（TimeoutCts 触发取消）
                handle.CaughtException = new OperationCanceledException("工具执行超时");
                result = ToolResult.Timeout(handle.ToolCallId);
            }
            catch (Exception ex)
            {
                // 执行错误本身也是结果
                handle.CaughtException = ex;
                result = ToolResult.Error(handle.ToolCallId, $"工具执行异常: {ex.Message}");
            }

            handle.Result = result;

            // 确保 ToolCallId 与 Handle 一致--工具可能返回占位 ToolCallId
            // （如 DelegationHandlerSystem.StartDelegationAsync 用 "delegation" 而非 AI 生成的 id）。
            // ProduceResultRecord 用 result.ToolCallId 构造 ToolResultRecord，
            // 若与 handle.ToolCallId 不一致，API 请求中 tool_result 消息的 tool_call_id
            // 将与 assistant 消息的 tool_calls.id 不匹配，导致 400 错误。
            if (result.ToolCallId != handle.ToolCallId)
                result = new ToolResult(handle.ToolCallId, result.ResultJson, result.Status, result.ErrorMessage);
            handle.Result = result;

            // ===== 后执行阶段 =====
            handle.Phase = ToolCallPhase.PostExec;

            // 更新 ToolResultRecord（pending->final，ADR 0024--SetToolResult 幂等可更新）
            // 此阶段的错误是代码 bug -> 记录不崩溃（fire-and-forget 安全）
            // S1-Q1=A: final record 继承 CallRecord 的 OwnerRoleId，保证同一轮 call/result 一致
            var callPair = handle.OwnerEntry.GetToolRecords()
                .FirstOrDefault(p => p.Call.ToolCallId == handle.ToolCallId);
            var ownerRoleId = callPair.Call?.OwnerRoleId ?? "";
            var createdAt = callPair.Call?.CreatedAt ?? DateTime.UtcNow;
            var resultRecord = result.ProduceResultRecord(handle.OwnerEntry.BuildId, createdAt, ownerRoleId);
            handle.OwnerEntry.SetToolResult(handle.ToolCallId, resultRecord);

            // 完成
            FinalizeHandle(handle);
        }
        catch (Exception ex)
        {
            // 后执行阶段的异常 -> 记录到 TCS，不崩溃（fire-and-forget 安全）
            handle.Phase = ToolCallPhase.Completed;
            handle.Tcs.SetException(ex);
            handle.DisposeTimeoutCts();
        }
    }

    /// <summary>完成 Handle：设置 TCS 结果 + 释放超时 CTS（ADR 0024）。</summary>
    private void FinalizeHandle(ToolCallHandle handle)
    {
        handle.Phase = ToolCallPhase.Completed;
        handle.Tcs.SetResult(handle.Result!);
        handle.DisposeTimeoutCts();
    }

    /// <summary>反序列化参数 JSON 为字典。</summary>
    private IReadOnlyDictionary<string, object?> DeserializeArguments(string argumentsJson)
    {
        if (string.IsNullOrWhiteSpace(argumentsJson))
            return new Dictionary<string, object?>();

        var dict = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(argumentsJson);
        var result = new Dictionary<string, object?>();
        if (dict != null)
        {
            foreach (var kv in dict)
            {
                result[kv.Key] = kv.Value;
            }
        }
        return result;
    }
}
