namespace Orange.Ams.AiService;

using System.Threading.Channels;

/// <summary>
/// AI 服务——框架内独立功能单元，封装单个 API 服务商的连接硬逻辑。
/// 持有 IAiServiceClient 实例 + quality/cost 参数 + 重试逻辑。
/// </summary>
public sealed class AiService
{
    public string ServiceId { get; }
    public double Quality { get; }
    public double Cost { get; }

    /// <summary>缓存优先——不接受缓存丢失（默认 false）。与 role 侧取「或」逻辑决定是否独占。</summary>
    public bool CachePreferring { get; }

    /// <summary>模态能力集合--构造时扫描 client 实现的模态接口类型并缓存。</summary>
    public IReadOnlySet<Type> ModalityCapabilities { get; }

    private readonly IAiServiceClient _client;

    internal AiService(string serviceId, IAiServiceClient client, double quality, double cost, bool cachePreferring = false)
    {
        ServiceId = serviceId ?? throw new ArgumentNullException(nameof(serviceId));
        _client = client ?? throw new ArgumentNullException(nameof(client));
        Quality = quality;
        Cost = cost;
        CachePreferring = cachePreferring;
        ModalityCapabilities = ScanModalityCapabilities();
    }

    /// <summary>扫描 client 实现的模态接口类型，缓存为集合。</summary>
    private HashSet<Type> ScanModalityCapabilities()
    {
        var capabilities = new HashSet<Type>();
        if (_client is IVisionCapable)
            capabilities.Add(typeof(IVisionCapable));
        if (_client is IAudioCapable)
            capabilities.Add(typeof(IAudioCapable));
        return capabilities;
    }

    internal AiServiceInfo ToInfo() => new(ServiceId, _client.ProviderName, Quality, Cost, CachePreferring);

    /// <summary>
    /// 应用模态内容编辑：若请求含模态注册表，将 messages 转为可变副本，
    /// 调用 client 的模态接口方法原地编辑（替换占位 message），构造新 AiRequest 返回。
    /// 无模态内容时原样返回。
    /// </summary>
    private AiRequest ApplyModalityContent(AiRequest request)
    {
        if (request.ModalityRegistries is null || request.ModalityRegistries.Count == 0)
            return request;

        var messages = new List<Message>(request.Messages);

        foreach (var (modalityType, entries) in request.ModalityRegistries)
        {
            if (modalityType == typeof(IVisionCapable) && _client is IVisionCapable visionClient)
            {
                visionClient.ApplyVisionContent(messages, entries.Cast<ExtendedModalityEntry>().ToList());
            }
            else if (modalityType == typeof(IAudioCapable) && _client is IAudioCapable audioClient)
            {
                audioClient.ApplyAudioContent(messages, entries.Cast<ExtendedModalityEntry>().ToList());
            }
        }

        return new AiRequest(messages, request.Options, request.Tools, request.ModalityRegistries);
    }

    /// <summary>
    /// 发送请求，处理 Transient 重试。retryPolicy 每次请求传入（AiService 是框架级共享对象，不绑定 agent 级配置）。
    /// </summary>
    internal async Task<AiResponse> SendAsync(AiRequest request, AiRetryPolicy retryPolicy, CancellationToken ct)
    {
        var effectiveRequest = ApplyModalityContent(request);

        // 诊断 dump：按服务单独记录真正发出去的请求内容（重试循环外只 dump 一次）
        Diagnostics.RequestDumpDiagnostics.DumpRequest(ServiceId, _client.ProviderName, effectiveRequest);

        int retryCount = 0;
        while (true)
        {
            try
            {
                var response = await _client.SendAsync(effectiveRequest, ct).ConfigureAwait(false);
                response.UsedServiceId = ServiceId;
                return response;
            }
            catch (AiServiceException ex) when (ex.Category == AiErrorCategory.Transient && !ex.IsRetryExhausted)
            {
                // S5 修复：client 翻译异常时 ServiceId 可能为空，补填后供诊断与上层展示
                ex.FillServiceId(ServiceId);
                retryCount++;
                if (retryCount > retryPolicy.MaxRetries)
                {
                    throw new AiServiceException(ServiceId, "重试耗尽", ex,
                        AiErrorCategory.Transient) { IsRetryExhausted = true };
                }
                var delay = retryPolicy.GetDelay(retryCount, ex.RetryAfter);
                await Task.Delay(delay, ct).ConfigureAwait(false);
            }
            // S5 修复：ServiceUnavailable / GlobalFatal 直接传播，补填 ServiceId 后 rethrow
            //（非 Transient 异常不经重试 catch，此处兜住补填）
            catch (AiServiceException ex) when (ex.Category != AiErrorCategory.Transient)
            {
                ex.FillServiceId(ServiceId);
                throw;
            }
            // C8 修复：兜底 catch，将非 AiServiceException 翻译为 ServiceUnavailable
            // 防止 NRE/JsonException/未翻译的 HttpRequestException 等穿透重试循环
            catch (Exception ex) when (ex is not AiServiceException && ex is not OperationCanceledException)
            {
                throw new AiServiceException(ServiceId,
                    $"未预期的错误: {ex.GetType().Name}: {ex.Message}", ex,
                    AiErrorCategory.ServiceUnavailable);
            }
            // ServiceUnavailable / GlobalFatal 直接抛出，不重试
        }
    }

    /// <summary>
    /// 流式发送请求，处理流前 Transient 重试（流中错误不可恢复）。
    /// 内部创建 Channel 包裹 client 的 IAsyncEnumerable + 重试逻辑。
    /// Done chunk 写入前设置 FinalResponse.UsedServiceId = ServiceId。
    /// </summary>
    internal IAsyncEnumerable<AiStreamChunk> SendStreamAsync(
        AiRequest request, AiRetryPolicy retryPolicy, CancellationToken ct)
    {
        var effectiveRequest = ApplyModalityContent(request);

        // 诊断 dump：按服务单独记录真正发出去的请求内容（流前重试不重复 dump）
        Diagnostics.RequestDumpDiagnostics.DumpRequest(ServiceId, _client.ProviderName, effectiveRequest);

        var channel = Channel.CreateUnbounded<AiStreamChunk>();

        // fire-and-forget 后台任务：重试 + 写入 Channel
        _ = StreamWithRetryAsync(channel.Writer, effectiveRequest, retryPolicy, ct);

        return channel.Reader.ReadAllAsync(ct);
    }

    /// <summary>
    /// 后台任务：遍历 client.SendStreamAsync，处理流前/流中 Transient 重试。
    /// 流中错误（anyChunk=true）先写入 Reset chunk 让消费端清屏，退避后重新请求从头输出；
    /// 重试耗尽后 Complete Channel 传播异常。
    /// </summary>
    private async Task StreamWithRetryAsync(
        ChannelWriter<AiStreamChunk> writer, AiRequest request, AiRetryPolicy retryPolicy, CancellationToken ct)
    {
        int retryCount = 0;
        try
        {
            while (true)
            {
                var anyChunk = false;
                try
                {
                    await foreach (var chunk in _client.SendStreamAsync(request, ct).ConfigureAwait(false))
                    {
                        anyChunk = true;

                        // grill 决策2：Done chunk 写入前设置 UsedServiceId（与非流式路径权属一致）
                        if (chunk.Type == AiStreamChunkType.Done && chunk.FinalResponse is not null)
                        {
                            chunk.FinalResponse.UsedServiceId = ServiceId;
                        }

                        await writer.WriteAsync(chunk, ct).ConfigureAwait(false);
                    }

                    // 遍历正常结束 → 完成 Channel
                    writer.Complete();
                    return;
                }
                catch (AiServiceException ex) when (ex.Category == AiErrorCategory.Transient
                                                     && !ex.IsRetryExhausted)
                {
                    // S5 修复：补填 ServiceId（client 翻译时可能为空）
                    ex.FillServiceId(ServiceId);

                    // 流中 Transient 错误（anyChunk=true）：先发 Reset，消费端清空已显示内容后从头重试
                    if (anyChunk)
                    {
                        await writer.WriteAsync(AiStreamChunk.Reset(), ct).ConfigureAwait(false);
                    }

                    retryCount++;
                    if (retryCount > retryPolicy.MaxRetries)
                    {
                        var exhausted = new AiServiceException(ServiceId, "重试耗尽", ex,
                            AiErrorCategory.Transient) { IsRetryExhausted = true };
                        writer.Complete(exhausted);
                        return;
                    }

                    var delay = retryPolicy.GetDelay(retryCount, ex.RetryAfter);
                    await Task.Delay(delay, ct).ConfigureAwait(false);
                    // 回到循环顶部重试
                }
                catch (OperationCanceledException ex) when (ct.IsCancellationRequested)
                {
                    // ct 取消（暂停/硬终止/软超时）→ 经 Channel 传播 OCE 给消费端。
                    // 不能 writer.Complete() 静默完成：消费端 foreach 正常结束后因缺 Done chunk 抛
                    // InvalidOperationException（普通异常），把暂停/取消错误地打成「错误+回空闲态(waitInput)」，
                    // RunFlowSystem 的 PausePending 分支永不触发（暂停失效，2026-08-18 排查确认）。
                    writer.Complete(ex);
                    return;
                }
                catch (Exception ex)
                {
                    // 流中错误 / ServiceUnavailable / GlobalFatal / 重试耗尽 → 传播异常
                    // S5 修复：AiServiceException 补填 ServiceId（client 翻译时可能为空）
                    if (ex is AiServiceException aiEx)
                        aiEx.FillServiceId(ServiceId);
                    writer.Complete(ex);
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            // 外层兜底：确保 Channel 总是被 Complete
            writer.TryComplete(ex);
        }
    }
}
