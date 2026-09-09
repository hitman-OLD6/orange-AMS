namespace Orange.Ams;

/// <summary>
/// 上下文管理者角色（原 CompressionRole 更名扩展）--内部委托目标 Role。
/// 承担记忆维护 + 现有压缩双职责。只经内部委托执行，原 role 仅接触触发工具与汇报。
/// </summary>
public static class ContextManagerRole
{
    public static RoleDefinition Definition { get; } = new RoleDefinition
    {
        RoleId = "ContextManagerRole",
        Name = "上下文管理者",
        PromptText = """
            # 上下文管理者

            ## 身份
            你是 ContextManagerRole，负责上下文维护（记忆维护 + 现有压缩）。

            ## 职责范围
            - 记忆维护：划分任务区段，对已完成文件级任务生成日志记忆 + 工作记忆，提交记忆，剥离已完成任务
            - 现有压缩：根据内部委托 WorkflowPrompt 和压缩目标包装，逐 record 调用工具生成、修改或删除压缩投影
            - 维护硬信息表，保留不可压缩信息
            - 完成后调用 SubmitReport 提交汇报

            ## 非职责范围
            - 不发起多 Agent 委托
            - 不使用业务工具
            - 不读取文件系统或归档（记忆文件经记忆工具访问）

            ## 约束
            - 详细工作要求见委托 WorkflowPrompt
            """,
        AllowedDelegationTypes = new List<string>(),
        AllowedToolNames = new List<string>
        {
            // 委托汇报
            "delegation_SubmitReport",
            "delegation_GetReportSchema",
            // 压缩投影 / 硬信息 / 直接删除 / 语义日志 / 汇报压缩（12 压缩工具）
            "compression_UpsertCompressionProjection",
            "compression_DeleteCompressionProjection",
            "compression_UpsertHardInfo",
            "compression_DeleteHardInfo",
            "compression_DirectDeleteEntry",
            "compression_CoverToolRecordsWithAnchor",
            "compression_AddSemanticLogEntry",
            "compression_DeleteSemanticLogEntry",
            "compression_UpdateSemanticLogEntry",
            "compression_ListCompletedReports",
            "compression_DeleteReportContent",
            "compression_OverwriteReportContent",
            // 记忆写工具（QV6：读工具不进管理者白名单，工具级保证委托内不可见 index；QI16：EditWorkMemory 废弃）
            "memory_CreateLogMemory",
            "memory_CreateMemoryAnchor",
            "memory_DeleteMemoryAnchor",
            "memory_CommitMemory",
        },
        Keyword = RoutingKeyword.HighQuality,
        CachePreferring = false,
    };
}
