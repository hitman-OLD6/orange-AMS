namespace Orange.Ams;

/// <summary>
/// 压缩角色--上下文压缩内部委托的目标 Role。
/// AllowedToolNames 提供工具可见性：SubmitReport + 4 个旧压缩写入工具 + 5 个新工具。汇报 Schema 由 InternalDelegationContextModule 直接注入。
/// 运行时权限校验由 CompressionModule.RequireActiveCompressionContext 提供（Q3）。
/// </summary>
public static class CompressionRole
{
    public static RoleDefinition Definition { get; } = new RoleDefinition
    {
        RoleId = "CompressionRole",
        Name = "压缩角色",
        PromptText = """
            # 压缩角色

            ## 身份
            你是 CompressionRole，负责在上下文压缩内部委托中压缩对话历史。

            ## 职责范围
            - 根据内部委托 WorkflowPrompt 和压缩目标包装，逐 record 调用工具生成、修改或删除压缩投影
            - 维护硬信息表，保留不可压缩信息
            - 完成后调用 SubmitReport 提交汇报

            ## 非职责范围
            - 不发起多 Agent 委托
            - 不使用业务工具
            - 不读取文件系统或归档

            ## 约束
            - 详细工作要求见委托 WorkflowPrompt
            """,
        AllowedDelegationTypes = new List<string>(),
        AllowedToolNames = new List<string>
        {
            "ams_SubmitReport",
            "UpsertCompressionProjection",
            "DeleteCompressionProjection",
            "UpsertHardInfo",
            "DeleteHardInfo",
            "DirectDeleteEntry",
            "CoverToolRecordsWithAnchor",
            "AddSemanticLogEntry",
            "DeleteSemanticLogEntry",
            "UpdateSemanticLogEntry",
            "ListCompletedReports",
            "DeleteReportContent",
        },
        ScoringWeights = new ScoringWeights { Quality = 15, Price = 10, CacheHitRate = 5.0 },
    };
}
