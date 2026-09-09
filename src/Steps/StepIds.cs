namespace Orange.Ams.Steps;

/// <summary>主干步骤标识常量（步骤配置表注册用，避免字符串魔法值）。需求 R13。</summary>
public static class StepIds
{
    /// <summary>挂起步骤--显式空闲态，等用户输入/异步汇报（WhenAny 多事件等待）。</summary>
    public const string WaitInput = "wait-input";

    /// <summary>构建上下文（含空闲态预记录）。</summary>
    public const string BuildContext = "build-context";

    /// <summary>发请求（组装请求级 CT + StreamStartedEvent）。</summary>
    public const string Request = "request";

    /// <summary>解析回复（ReplyReadyEvent + 句柄登记 + 下一步决策）。</summary>
    public const string Parse = "parse";

    /// <summary>句柄等待步骤--等活跃句柄名单完成（tool TCS / agent 汇报）。</summary>
    public const string WaitHandles = "wait-handles";

    /// <summary>暂停步骤（动态创建，非主干注册步骤）——PausedStep 快照的步骤位置标记（归档重构 2.7）。</summary>
    public const string PausedStep = "paused";
}
