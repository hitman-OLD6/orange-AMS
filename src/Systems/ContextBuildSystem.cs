namespace Orange.Ams.Systems;

using System.Reflection;
using Orange.Ams.AiService;
using Orange.Ams.Context;
using Orange.Ams.Diagnostics;

/// <summary>
/// 上下文构建机制——附着在 ContextManagerModule。
/// 构建上下文 → 产出 AiRequest。
/// </summary>
public sealed class ContextBuildSystem(ContextManagerModule host, Agent owner) : SystemBase(host, owner)
{
    /// <summary>构建上下文 → 产出 AiRequest。</summary>
    public AiRequest Execute()
    {
        // 1. 创建空白操作容器 + 构建上下文
        var operations = new ContextOperationContainer();
        var buildContext = new BuildContext();

        // 2. 从 ContextManagerModule 获取贡献者（决策 92），按优先度排序
        var contributors = host.GetContributors()
            .Select(m => (Module: m, Priority: GetPriority(m)))
            .OrderBy(x => x.Priority)
            .Select(x => x.Module)
            .ToList();

        // 3. 链式调用 Build
        foreach (var contributor in contributors)
        {
            operations = contributor.Build(operations, buildContext);
        }

        // 4. 应用操作类 → 生成上下文容器（决策 91：传 SectionOrder）
        var container = ContextContainerBuilder.Build(operations, buildContext);

        // 5. Phase 2：调用拓展模态贡献者，收集拓展模态条目
        var extendedContributors = host.GetExtendedModalityContributors();
        var extendedEntries = new List<ExtendedModalityEntry>();
        foreach (var contributor in extendedContributors)
        {
            var entries = contributor.Build(container, buildContext);
            if (entries is not null)
                extendedEntries.AddRange(entries);
        }

        // 6. 通过 ContextAdapter 静态方法转为 AiRequest（决策 93）
        var aiRequest = ContextAdapter.ToAiRequest(Owner, container, extendedEntries);

        // 诊断 dump：section 结构落盘（供外部分析定位 section 归属）
        RequestDumpDiagnostics.DumpSections(container);

        return aiRequest;
    }

    private static int GetPriority(IContextContributor contributor)
    {
        var attr = contributor.GetType().GetCustomAttribute<ContextContributorAttribute>();
        return attr?.Priority ?? int.MaxValue;
    }
}
