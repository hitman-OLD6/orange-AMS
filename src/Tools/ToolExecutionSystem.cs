using System.Text.Json;

using Orange.Ams.Context.Records;
using Orange.Ams.Tools.BuiltIn;

namespace Orange.Ams.Tools;

/// <summary>工具执行机制--执行工具全流程 + 三段式错误处理 + fire-and-forget + layer 完成计数（QI12=a，信号投递已随步骤机移除）。</summary>
public sealed class ToolExecutionSystem(ToolRegistryModule registry, Agent owner) : SystemBase(registry, owner)
{
    /// <summary>
    /// 执行一个 layer 的所有工具调用（fire-and-forget，不 await）。
    /// 每个 Handle 完成后递增 layer 的 CompletedCount；唤醒由 WaitHandlesStep await 各句柄 Completion 承担（无信号投递）。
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
    /// 执行单个 Handle + layer 完成计数（fire-and-forget 异常安全，方案 B）。
    /// 第一段：ExecuteHandleAsync（三段式逻辑），后执行阶段异常记录不崩溃。
    /// 第二段（QI12=a）：Handle 完成后递增 layer 的 CompletedCount；CompletedCount == TotalCount 时调用 onCompleted 回调。
    /// 信号投递已随步骤机移除——唤醒由 WaitHandlesStep await 各句柄 Completion 承担。
    /// </summary>
    private async Task ExecuteHandleAndCheckWakeAsync(ToolCallHandle handle, Agent agent, string layerId)
    {
        // ===== 第一段：执行 Handle（不变）=====
        try
        {
            await ExecuteHandleAsync(handle, agent).ConfigureAwait(false);
        }
        catch
        {
            // 后执行阶段异常已记录到 TCS，不崩溃（fire-and-forget 安全）
        }

        // ===== 第二段：layer 计数（QI12=a 彻底简化）=====
        // 删除信号投递 + signalPosted/wasAsync 标志 + C2/B1 多层 catch（其意义即信号投递兜底）。
        // 保留 IncrementCompleted + onCompleted 回调（grill AnswerComplete 依赖，P5 迁移）。
        var (completed, total, _, onCompleted) = registry.IncrementCompleted(layerId);
        if (completed == total)
        {
            try
            {
                onCompleted?.Invoke();
            }
            catch
            {
                // QI12=a：外部 Action（AnswerSignal.TrySetResult）理论可抛，吞掉避免 fire-and-forget 未观察异常
            }
        }
    }

    /// <summary>执行单个 Handle（三段式错误处理 + 句柄状态机接入 B6/B7 + 超时两层停止 B8）。</summary>
    private async Task ExecuteHandleAsync(ToolCallHandle handle, Agent agent)
    {
        try
        {
            // ===== 流程激活（双层初始化阶段 2，QB7-a）：Initialize（链接 ct）→ OnStart → Running =====
            handle.Initialize(default); // ToolCallHandle 覆写：仅链接父 ct（阶段6 去时间化，超时由本执行系统包装）
            handle.OnStart();

            // ===== 前执行阶段 =====
            // 决策 88：从 handle 直接取，不再通过 CallRecord
            var function = registry.GetToolFromAnyProvider(handle.FunctionName);

            if (function == null)
            {
                // 工具不存在 -> 执行阶段错误（也是结果）
                handle.CaughtException = new InvalidOperationException($"工具 '{handle.FunctionName}' 未注册");
                handle.Result = ToolResult.Error(handle.ToolCallId, $"工具 '{handle.FunctionName}' 未注册");

                // 未注册 tool 必须写回 ToolResultRecord（pending->error）——否则 ParseResultEntry 中预写入的
                // Pending 记录永不更新：UI 永久 pending，下一轮 API 请求的 tool_result 也是 pending 占位，
                // agent 看不到"工具未注册"错误、无法自我纠正（读档后 shell/file-edit 失效根因）。
                // 与下方"参数反序列化失败"分支、正常路径的 SetToolResult 写法一致（S1-Q1=A 继承 OwnerRoleId）。
                var errCallPair = handle.OwnerEntry.GetToolRecords()
                    .FirstOrDefault(p => p.Call.ToolCallId == handle.ToolCallId);
                var errOwnerRoleId = errCallPair.Call?.OwnerRoleId ?? "";
                var errCreatedAt = errCallPair.Call?.CreatedAt ?? DateTime.UtcNow;
                var errResultRecord = handle.Result.ProduceResultRecord(handle.OwnerEntry.BuildId, errCreatedAt, errOwnerRoleId);
                handle.OwnerEntry.SetToolResult(handle.ToolCallId, errResultRecord);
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
                if (handle.FunctionName == "delegation_SubmitReport")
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

            // ===== 执行阶段（状态 = Running，由 OnStart 置）=====
            // 阶段6（2026-08-21，S26）：tool 超时上移执行系统——构造执行级 CTS（链接句柄 ct）后 CancelAfter(handle.Timeout)。
            // 句柄 ct 传「取消」（父 ct/外部取消），执行 CTS 额外承载「超时」；不再靠句柄基类注入超时。
            using var execCts = CancellationTokenSource.CreateLinkedTokenSource(handle.CancellationToken);
            if (handle.Timeout != Timeout.InfiniteTimeSpan && handle.Timeout > TimeSpan.Zero)
                execCts.CancelAfter(handle.Timeout);

            ToolResult result;
            try
            {
                // 执行工具，异常转为 ToolResult（不崩溃）
                result = await function.InvokeAsync(context, execCts.Token);
            }
            catch (OperationCanceledException) when (execCts.IsCancellationRequested && !handle.CancellationToken.IsCancellationRequested)
            {
                // 超时（执行 CTS CancelAfter 触发）——将超时呈现为 ToolResult.Timeout（TCS 独立承载，句柄销毁不影响结果）。
                handle.CaughtException = new OperationCanceledException("工具执行超时");
                result = ToolResult.Timeout(handle.ToolCallId);
            }
            catch (OperationCanceledException)
            {
                // 非超时取消（父 ct 取消/外部取消）——保持原行为：直接超时结果
                handle.CaughtException = new OperationCanceledException("工具执行被取消");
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
            handle.Tcs.SetException(ex);
            handle.FinalizeAndDispose();
        }
    }

    /// <summary>完成 Handle：设置 TCS 结果 + 销毁句柄（ADR 0024 + 句柄完成即销毁）。</summary>
    private void FinalizeHandle(ToolCallHandle handle)
    {
        handle.Tcs.SetResult(handle.Result!);
        handle.FinalizeAndDispose();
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
