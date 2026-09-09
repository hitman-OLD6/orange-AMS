namespace Orange.Ams;

/// <summary>
/// 反思运行时回调——引擎侧反思工具与宿主（OrangeApp）之间的桥。
/// 反思 agent 的生成/启动/销毁是宿主职责（工具受 Destroy 调用点限制，不直接操作），
/// 故反思工具经此静态回调把请求转发给宿主：
/// - StartRequested(archiveId, questionPrompt)：反思者/顶层 agent 调 StartReflection 时触发，
///   宿主生成并启动反思 agent（questionPrompt 为问题提示文本，可 null）
/// - FinishRequested(agentId)：反思者调 FinishReflection 时触发，宿主销毁反思 agent（不归档）
/// 宿主在 Initialize 时注册回调；未注册时工具返回错误（宿主未接入反思功能）。
/// </summary>
public static class ReflectionRuntime
{
    /// <summary>反思启动请求回调（参数：archiveId, questionPrompt）。宿主订阅后生成并启动反思 agent。</summary>
    public static Action<string, string?>? StartRequested { get; set; }

    /// <summary>反思完成请求回调（参数：agentId）。宿主订阅后销毁反思 agent（不归档）。</summary>
    public static Action<Guid>? FinishRequested { get; set; }
}
