using System.Text;

namespace Orange.Ams;

/// <summary>
/// 委托内容格式化器——纯函数式文本格式化。
/// 从 DelegationHandlerSystem.FormatDelegation 搬迁。
/// </summary>
public static class DelegationFormatter
{
    /// <summary>
    /// 格式化委托内容为自然语言：委托类型 + 描述 + delegationJson。
    /// grill-context-section-ordering（S5）：工作流程提示词（WorkflowPrompt）从本方法移除，
    /// 由 DelegationModule 独立注入 delegation-workflow section（前缀区）——委托内容变化、工作流程稳定，
    /// 分离后稳定内容可参与前缀缓存。
    /// </summary>
    public static string Format(DelegationDefinition definition, string delegationJson)
    {
        var sb = new StringBuilder();
        sb.AppendLine("你被委托执行以下任务：");
        sb.AppendLine();
        sb.AppendLine("## 委托类型");
        sb.AppendLine(definition.Name);
        sb.AppendLine(definition.Description);
        sb.AppendLine();
        sb.AppendLine("## 委托内容");
        sb.AppendLine(delegationJson);

        return sb.ToString();
    }
}
