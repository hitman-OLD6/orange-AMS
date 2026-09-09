using Xunit;

// 禁用测试并行执行——AgentRegistry 为全局静态状态，所有测试类共享。
// 并行执行时 Dispose() 中的 AgentRegistry.Clear() 会跨类清除其他测试的 agent，
// 导致 AgentRegistry.Get() 返回 null。禁用并行后所有测试类串行执行，Clear() 仅影响当前测试。
[assembly: CollectionBehavior(DisableTestParallelization = true)]
