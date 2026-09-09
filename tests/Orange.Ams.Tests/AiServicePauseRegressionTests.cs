using System.Runtime.CompilerServices;
using System.Text.Json;

using Orange.Ams.AiService;
using AiServiceSvc = Orange.Ams.AiService.AiService;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 暂停逻辑回归测试（2026-08-18 排查结论）：
/// 根因——<see cref="AiService.StreamWithRetryAsync"/> 在取消时 writer.Complete() 静默完成 Channel，
/// 消费端（ApiRequestSystem.ExecuteStreamingAsync）foreach 正常结束后因缺 Done chunk 抛
/// InvalidOperationException（普通异常）→ RunFlowSystem 的 catch(Exception) 分支 → EnterIdle(waitInput)，
/// PausePending 分支永不触发，暂停失效表现为「按下后直接中止流程进入 waitInput」。
/// 修复：取消时 writer.Complete(ex) 传播 OCE。本文件守护该行为不回归。
/// </summary>
public class AiServicePauseRegressionTests
{
    [Fact]
    public async Task 流式取消_传播OCE_而非静默结束()
    {
        var client = new CancellingStreamClient();
        var service = new AiServiceSvc("svc-1", client, 1.0, 0.2);
        using var cts = new CancellationTokenSource();

        var stream = service.SendStreamAsync(
            new AiRequest([], AiRequestOptions.Default), AiRetryPolicy.Default, cts.Token);
        await using var enumerator = stream.GetAsyncEnumerator(cts.Token);

        // 第一块正常产出
        Assert.True(await enumerator.MoveNextAsync());
        Assert.Equal(AiStreamChunkType.Content, enumerator.Current.Type);

        // 取消（模拟暂停/硬终止的请求级 CT 取消）
        cts.Cancel();

        // 回归点：取消必须传播 OCE（RunFlowSystem.PausePending 分支依赖执行者感知取消），
        // 不能静默正常结束枚举（否则流式缺 Done chunk → InvalidOperationException → 打回 waitInput）。
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => enumerator.MoveNextAsync().AsTask());
    }

    [Fact]
    public async Task 流式正常完成_产出Done_不受影响()
    {
        var client = new NormalStreamClient();
        var service = new AiServiceSvc("svc-1", client, 1.0, 0.2);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        var stream = service.SendStreamAsync(
            new AiRequest([], AiRequestOptions.Default), AiRetryPolicy.Default, cts.Token);

        var types = new List<AiStreamChunkType>();
        await foreach (var chunk in stream)
            types.Add(chunk.Type);

        Assert.Contains(AiStreamChunkType.Done, types);
    }

    /// <summary>取消感知的流式 client：产出 1 块后挂起，ct 取消时抛 OCE（模拟在途请求被暂停/停止取消）。</summary>
    private sealed class CancellingStreamClient : IAiServiceClient
    {
        public string ProviderName => "mock";
        public void Initialize(JsonElement config, string apiKey) { }
        public Task<AiResponse> SendAsync(AiRequest request, CancellationToken ct)
            => Task.FromResult(new AiResponse("ok", null, null, null));
        public async IAsyncEnumerable<AiStreamChunk> SendStreamAsync(
            AiRequest request, [EnumeratorCancellation] CancellationToken ct)
        {
            yield return AiStreamChunk.Content("x");
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
        }
    }

    /// <summary>正常结束的流式 client：产出 Content + Done。</summary>
    private sealed class NormalStreamClient : IAiServiceClient
    {
        public string ProviderName => "mock";
        public void Initialize(JsonElement config, string apiKey) { }
        public Task<AiResponse> SendAsync(AiRequest request, CancellationToken ct)
            => Task.FromResult(new AiResponse("ok", null, null, null));
        public async IAsyncEnumerable<AiStreamChunk> SendStreamAsync(
            AiRequest request, [EnumeratorCancellation] CancellationToken ct)
        {
            yield return AiStreamChunk.Content("x");
            yield return AiStreamChunk.Done(new AiResponse("ok", null, null, null));
        }
    }
}
