namespace Orange.Ams.Steps;

/// <summary>
/// 步骤运行结果--仅表达控制流（下一步 + 终止），不携带数据载荷。
/// 数据经共享状态（执行者持有的模块）传递。见 src/Systems/CONTEXT.md「StepResult」。
/// </summary>
public sealed class StepResult
{
    /// <summary>下一步步骤标识（string id，步骤间零类型耦合）。null 表示流程终止。</summary>
    public string? NextStepId { get; }

    /// <summary>是否终止（NextStepId 为空 = 流程结束，执行者回空闲）。</summary>
    public bool Terminated => NextStepId is null;

    private StepResult(string? nextStepId) => NextStepId = nextStepId;

    /// <summary>前往指定下一步。</summary>
    /// <param name="stepId">目标步骤标识（不得为空）。</param>
    public static StepResult Next(string stepId)
        => new(stepId ?? throw new ArgumentNullException(nameof(stepId)));

    /// <summary>流程终止（NextStepId == null，执行者投 FlowIdleEvent 后回空闲）。</summary>
    public static StepResult Done { get; } = new(null);
}
