using Orange.Ams;
using Orange.Ams.Context;

namespace Orange.Ams.Tests.TestHelpers;

/// <summary>
/// 测试用上下文贡献者模块——注入系统提示词。
/// </summary>
[ContextContributor(100)]
public sealed class TestContextContributorModule : ModuleBase, IContextContributor
{
    private readonly string _systemPrompt;

    public TestContextContributorModule(string systemPrompt)
    {
        _systemPrompt = systemPrompt;
    }

    public ContextOperationContainer Build(ContextOperationContainer operations, BuildContext context)
    {
        var fragment = new Fragment(Guid.NewGuid().ToString(), _systemPrompt);
        var message = new Message(Guid.NewGuid().ToString(), AuthorRole.System, new[] { fragment });
        var entry = new SingleMessageEntry(Guid.NewGuid().ToString(), message);
        operations.Add(new InjectOperation("system", entry));
        return operations;
    }
}
