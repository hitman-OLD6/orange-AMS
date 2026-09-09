namespace Orange.Ams.Systems;

using System.Threading.Channels;
using Orange.Ams.AiService;

/// <summary>
/// API 请求机制--附着在 AiServiceModule 上。
/// 承载"调用 manager 分配服务->发送->处理硬错误降级"的发送硬逻辑。
/// 接收 AiRequestContext（选择参数：roleId, agentId, textVolume, keyword, cachePreferring）+ AiRequest（请求内容），
/// 循环申请/复用路由令牌获取服务并尝试发送。
/// </summary>
public sealed class ApiRequestSystem(AiServiceModule host, Agent owner) : SystemBase(host, owner)
{
    /// <summary>按 manager 分配服务发送请求，处理重试/降级/终止。EnableStreaming=true 时走流式路径。</summary>
    public async Task<AiResponse> ExecuteAsync(AiRequestContext context, AiRequest request, CancellationToken ct)
    {
        if (host.EnableStreaming)
            return await ExecuteStreamingAsync(context, request, ct).ConfigureAwait(false);

        var manager = host.Manager;
        var retryPolicy = host.RetryPolicy;
        var errors = new List<Exception>();

        while (true)
        {
            // token 申请/复用（无 token 或已删除则申请）
            var token = Owner.Role!.RoutingToken;
            if (token is null)
            {
                token = manager.AcquireToken(context.RoleId, context.AgentId, context.Keyword, context.CachePreferring, context.RequiredModalities);
                if (token is null)
                    break; // 无可用服务
                Owner.Role!.RoutingToken = token;
            }

            var service = manager.GetServiceByToken(token.Value);
            if (service is null)
            {
                // 映射已被 30 分钟惰性释放 / 接管，清空后重新申请
                Owner.Role!.RoutingToken = null;
                continue;
            }

            try
            {
                var response = await service.SendAsync(request, retryPolicy, ct).ConfigureAwait(false);
                // 成功 -> 滑动窗口重置计时
                manager.TouchToken(token.Value);
                return response;
            }
            catch (AiServiceException ex)
            {
                if (ex.Category == AiErrorCategory.Transient)
                {
                    manager.SetCooldown(service.ServiceId, TimeSpan.FromSeconds(60));
                }
                else if (ex.Category == AiErrorCategory.ServiceUnavailable)
                {
                    manager.SetPermanentlyUnavailable(service.ServiceId);
                }
                else // GlobalFatal
                {
                    throw;
                }

                // Q7：服务出错 -> 删 token，循环重申请
                manager.RemoveToken(token.Value);
                Owner.Role!.RoutingToken = null;
                errors.Add(ex);
            }
        }

        throw new InvalidOperationException(
            errors.Count > 0
                ? $"所有 AI 服务均已尝试并失败。{FormatModalityHint(context)}"
                : $"无可用 AI 服务。{FormatModalityHint(context)}",
            errors.Count > 0 ? new AggregateException(errors) : null);
    }

    /// <summary>
    /// 流式执行路径：创建 bridgeChannel 旁路投递给桥接层，同时从 Done chunk 提取完整 AiResponse 返回核心流程。
    /// 流前失败可降级到下一服务，流中错误不可恢复。
    /// </summary>
    private async Task<AiResponse> ExecuteStreamingAsync(
        AiRequestContext context, AiRequest request, CancellationToken ct)
    {
        var manager = host.Manager;
        var retryPolicy = host.RetryPolicy;

        // 创建桥接 Channel + 发 StreamStartedEvent
        var bridgeChannel = Channel.CreateUnbounded<AiStreamChunk>();
        Owner.AgentFlow!.PostFlowEvent(new StreamStartedEvent(bridgeChannel.Reader));

        var errors = new List<Exception>();

        while (true)
        {
            // token 申请/复用
            var token = Owner.Role!.RoutingToken;
            if (token is null)
            {
                token = manager.AcquireToken(context.RoleId, context.AgentId, context.Keyword, context.CachePreferring, context.RequiredModalities);
                if (token is null)
                    break; // 无可用服务
                Owner.Role!.RoutingToken = token;
            }

            var service = manager.GetServiceByToken(token.Value);
            if (service is null)
            {
                Owner.Role!.RoutingToken = null;
                continue;
            }

            AiResponse? finalResponse = null;
            var anyChunkWritten = false;

            try
            {
                await foreach (var chunk in service.SendStreamAsync(request, retryPolicy, ct)
                    .ConfigureAwait(false))
                {
                    anyChunkWritten = true;
                    await bridgeChannel.Writer.WriteAsync(chunk, ct).ConfigureAwait(false);

                    if (chunk.Type == AiStreamChunkType.Done)
                        finalResponse = chunk.FinalResponse;
                }

                // 流正常结束 -> 完成 Channel，滑动窗口重置计时，返回完整响应
                bridgeChannel.Writer.Complete();
                manager.TouchToken(token.Value);
                return finalResponse
                    ?? throw new InvalidOperationException("流式响应缺少 Done chunk");
            }
            catch (AiServiceException ex)
            {
                if (anyChunkWritten)
                {
                    // 流中错误 -> 不可恢复，传播异常
                    bridgeChannel.Writer.Complete(ex);
                    throw;
                }

                // 流前错误 -> 按 Category 处理
                if (ex.Category == AiErrorCategory.Transient)
                {
                    manager.SetCooldown(service.ServiceId, TimeSpan.FromSeconds(60));
                }
                else if (ex.Category == AiErrorCategory.ServiceUnavailable)
                {
                    manager.SetPermanentlyUnavailable(service.ServiceId);
                }
                else // GlobalFatal
                {
                    bridgeChannel.Writer.Complete();
                    throw;
                }

                manager.RemoveToken(token.Value);
                Owner.Role!.RoutingToken = null;
                errors.Add(ex);
            }
            catch (OperationCanceledException)
            {
                bridgeChannel.Writer.Complete();
                throw;
            }
            catch (Exception ex)
            {
                if (anyChunkWritten)
                {
                    bridgeChannel.Writer.Complete(ex);
                    throw;
                }

                // 流前未知错误 -> 删 token 重选
                manager.RemoveToken(token.Value);
                Owner.Role!.RoutingToken = null;
                errors.Add(ex);
            }
        }

        // 全部服务流前失败
        bridgeChannel.Writer.Complete();
        throw new InvalidOperationException(
            errors.Count > 0
                ? $"所有 AI 服务均已尝试并失败。{FormatModalityHint(context)}"
                : $"无可用 AI 服务。{FormatModalityHint(context)}",
            errors.Count > 0 ? new AggregateException(errors) : null);
    }

    /// <summary>格式化模态提示信息（用于错误消息）。</summary>
    private static string FormatModalityHint(AiRequestContext context)
    {
        if (context.RequiredModalities is null or { Count: 0 })
            return "";
        return $" 所需模态: {string.Join(", ", context.RequiredModalities.Select(t => t.Name))}。";
    }
}
