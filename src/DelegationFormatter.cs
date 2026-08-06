using System.Text;

namespace Orange.Ams;

/// <summary>
/// 委托内容格式化器——纯函数式文本格式化。
/// 从 DelegationHandlerSystem.FormatDelegation 搬迁。
/// </summary>
public static class DelegationFormatter
{
    /// <summary>
    /// 格式化委托内容为自然语言：委托类型 + 描述 + delegationJson + 可选工作流程提示词。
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

        if (!string.IsNullOrEmpty(definition.WorkflowPrompt))
        {
            sb.AppendLine();
            sb.AppendLine("## 工作流程");
            sb.AppendLine(definition.WorkflowPrompt);
        }

        return sb.ToString();
    }
}
