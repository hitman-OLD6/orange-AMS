using System.Text;

using Orange.Ams.Context;

namespace Orange.Ams;

/// <summary>
/// 询问投影模块——临时 Agent 侧普通模块，后处理层（优先度 300）。
/// 对临时 Agent 上下文中父 DelegationModule 的委托内容（goal section, tag "delegation-goal"）
/// 前插包装提示"这是父 agent 的委托任务，仅供理解背景，不是你的任务"，
/// 防止临时 Agent（AnswererRole）将父委托任务误认为自己的任务。
/// 无持久化状态（纯投影），WriteArchive/ReadArchive 空操作。
/// 注册：HandleInquirySignalAsync 创建临时 Agent 时注册（临时 Agent 持父 DelegationModule 时生效）。
/// </summary>
[ContextContributor(300)]
public sealed class InquiryProjectionModule : ModuleBase, IContextContributor
{
    /// <summary>公开无参构造。</summary>
    public InquiryProjectionModule() { }

    /// <summary>
    /// 构建上下文：在 "goal" section 的 "delegation-goal" tag 条目前插入包装提示。
    /// 若无 "delegation-goal" tag（父无 DelegationModule）则无操作（InsertBeforeByTag 找不到目标时忽略）。
    /// </summary>
    public ContextOperationContainer Build(ContextOperationContainer operations, BuildContext context)
    {
        var buildId = Guid.NewGuid().ToString();
        var sb = new StringBuilder();
        sb.AppendLine("## 注意：以下委托内容仅供理解背景");
        sb.AppendLine("这是父 Agent 的委托任务描述，仅供你理解询问的背景上下文。");
        sb.AppendLine("你的任务不是执行这个委托，而是解答 inquiry section 中的询问。");
        sb.AppendLine("请勿将委托任务当作你的工作目标。");

        var fragment = new Fragment(buildId + "#f0", sb.ToString());
        var message = new Message(buildId + "#projection", AuthorRole.User, new[] { fragment });
        message.Tags.Add("delegation-projection");
        message.Owner = this;
        var entry = new SingleMessageEntry(buildId + "#projection-entry", message);
        operations.Add(new InsertBeforeByTagOperation("goal", "delegation-goal", entry));
        return operations;
    }
}
