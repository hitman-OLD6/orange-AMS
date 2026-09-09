using Orange.Ams;
using Orange.Ams.Context;

namespace Orange.Ams.Tests.TestHelpers;

/// <summary>
/// 测试用上下文贡献者模块——注入角色提示词（role-prompt section，User role）。
/// grill-context-section-ordering：系统提示词唯一来源为指令模块基础指令（system section），
/// 测试贡献者注入 role-prompt section 避免产生第二条 system 消息。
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
        var message = new Message(Guid.NewGuid().ToString(), AuthorRole.User, new[] { fragment });
        var entry = new SingleMessageEntry(Guid.NewGuid().ToString(), message);
        operations.Add(new InjectOperation("role-prompt", entry));
        return operations;
    }
}
