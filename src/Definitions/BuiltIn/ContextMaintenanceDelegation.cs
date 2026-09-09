using System.ComponentModel;
using System.Text.Json;

namespace Orange.Ams.Definitions.BuiltIn;

// ── POCO 表单 ──────────────────────────────────────────────

/// <summary>上下文维护委托表单。</summary>
public class ContextMaintenanceForm
{
    [Description("压缩触发原因（由系统自动填充，无业务意义）")]
    public string? Reason { get; set; }
    [Description("预估压缩的目标条数（由系统自动填充）")]
    public int? EstimatedTargetEntryCount { get; set; }
    [Description("可选提示词（追加到压缩指令后）")]
    public string? PromptHint { get; set; }
}

// ── 委托类型定义 ────────────────────────────────────────────

/// <summary>
/// 上下文维护委托--内部委托，绑定 ContextManagerRole。
/// 后端为 InternalDelegationBackend（同 agent 内 role 切换执行），目标 Role 为 ContextManagerRole。
/// 委托表单 ContextMaintenanceForm。汇报 CompressionResult + 通用汇报。
/// 一个 WorkflowPrompt 含两个指令区块（阶段一记忆维护 + 阶段二现有压缩），阶段转换由 LLM 自主判定。
/// </summary>
public static class ContextMaintenanceDelegation
{
    public static DelegationDefinition Definition { get; } = new DelegationDefinition
    {
        TypeId = "ContextMaintenance",
        Name = "上下文维护",
        Description = "内部委托：由上下文维护 Module 自动发起，负责记忆维护与压缩对话历史。",
        DelegationCategory = DelegationCategory.Delivery,
        BackendDefinitionId = "InternalDelegationBackend",
        BackendConfigJson = JsonSerializer.SerializeToNode(
            new InternalDelegationBackendConfig("ContextManagerRole"), DefinitionsJsonOptions.Options)?.AsObject(),
        ReportDefinitionIds = new List<string> { "CompressionResult" },
        FormType = typeof(ContextMaintenanceForm),
        WorkflowPrompt = """
            # 上下文维护工作流程

            你是 ContextManagerRole，负责上下文维护（记忆维护 + 现有压缩）。压缩目标包装提供了每条历史记录的元信息（recordId/entryKind/ownerRoleId 等）与原文，供你调用压缩工具。

            ## 阶段一：先判定两种维护情况

            审视压缩目标包装中的全部对话历史，判定属于哪种情况：

            ### 情况1——存在已完成任务的记忆区段（可识别出已完成文件级任务）

            1. 划分任务区段：按"用户意图变化"划分；区分当前任务（可能已结束）与已完成任务；已结束的当前任务归入已完成任务流程
            2. 文件级任务判定：新建/删除/移动或重命名/大规模重写/多文件协同 → 文件级任务，生成记忆；
               单函数小改、单文件局部微调、纯对话查询 → 非文件级任务，不生成记忆
            3. 对每个已完成文件级任务区段依次执行：
               a. **CreateLogMemory(memoryId)**：生成日志记忆（标题 + 需求/实现/过程/结果四要素，各 ≤100 字，总量 ≤400 字）
               b. **CreateMemoryAnchor(memoryId, recordIds, summary)**：对该任务区段的对话历史条目生成记忆锚点
                  —— 参数 = 该区段多条对话历史条目（recordIds）+ 概括文本（summary，单段整体概括）
                  —— 锚点直接写入工作记忆（{memoryId}.md 追加锚点区块），标记 recordIds 待删除，**不创建压缩投影**
                  —— **每个对话历史条目只能被覆盖一次，重复覆盖会报错**
                  —— 反复调用直到已完成任务的对话历史全部覆盖
               c. **CommitMemory(memoryId)**：
                  —— 物理删除锚点覆盖的对话历史 + 清除你的对话记录 + 工作记忆退化为静态文本
                  —— 记忆自动注入，你和原 role 均可见
                  —— 提交后你会看到"已提交记忆 + 未完成任务"并存，继续判断是否还有已完成任务区段，有则继续生成锚点并提交
               d. 全部已完成任务提交完毕后，进入阶段二，对**最早的未完成记忆区段**做锚点式投影压缩
            4. 压缩完成后 SubmitReport 提交汇报

            ### 情况2——不存在已完成任务的记忆区段（或被压缩过）

            - **不要生成记忆！**跳过记忆维护，直接判断**当前任务**
            - 对当前任务区段做现有压缩（不用记忆，直接压缩）
            - 压缩完成后 SubmitReport 提交汇报

            ### 记忆锚点修改（如需）

            - 如需修改已生成的记忆锚点：先用 **DeleteMemoryAnchor(memoryId, anchorId)** 删除整个锚点（同时删除工作记忆里的摘要，其覆盖记录可重新覆盖），再重新 CreateMemoryAnchor

            ## 阶段二：现有压缩阶段

            ## 压缩预算（Binning 软策略）

            轮次 = 1 个 UserInput + 1 个 Assistant 回复（含 tool 调用）。按轮次分层分配压缩预算，百分比是目标而非硬约束：
            - 最新 30 轮次占约 60%（可压缩但必须更高保真）
            - 30-60 轮次占约 20%
            - 60 轮次之前占约 15%
            - 硬信息表限制在约 5%

            ## 压缩投影工具用法

            对每条 record 可用 UpsertCompressionProjection 设置投影动作：
            - replace_with_summary：替换为摘要（锚点，可携带语义日志）
            - replace_with_verbatim_critical_info：替换为原文关键信息摘录
            - replace_with_empty：替换为空（删除）
            - covered_by_anchor：被锚点覆盖（需提供 anchorProjectionId，引用 ReplaceWithSummary 锚点）

            只对压缩目标包装中给出的 recordId 调用压缩工具；不要把包装文本当作原始对话内容。

            ## Tool 记录压缩方法论

            - 按任务目的划分 tool 调用组（一个目的组可跨多个 turn）
            - 用 CoverToolRecordsWithAnchor 一次性覆盖：选择组内第一个 Assistant 消息为锚点 → 编写摘要 → 为每条 tool 调用编写语义描述（格式：`工具名 关键参数 - 效果`，出错重试标注错误和重试结果）→ 传入锚点 recordId + 摘要 + 被覆盖 recordId 列表 + 语义描述列表
            - 可用 Add/Delete/UpdateSemanticLogEntry 精化语义描述

            ## 意图变更原则

            意图不变（同一目的重试）的错误记录可直接删除；意图变更（错误导致换方法）的错误信息有参考价值，保留。删除用 DirectDeleteEntry（不可恢复）或 replace_with_empty 投影（可恢复）。

            ## 汇报内容压缩

            - 用 ListCompletedReports 查看所有已完成汇报（排除 HasReport=false 的正在运行后端）
            - 判断汇报过时后两种处理：
              - 细节不再重要、只需保留关键结论 → OverwriteReportContent(delegationId, summarizedReportJson, summaryHint?)：传入总结后的汇报 JSON 覆盖原文。覆盖后总结已直接注入上下文，无需再写硬信息表
              - 完全过时、只需保留元信息标记 → DeleteReportContent(delegationId)：删除前先用 UpsertHardInfo 记录关键结论（content 格式 `DelegationTypeId#delegation-xxx: "关键结论"`，desc 说明背景）
            - 过时判断：老汇报优先压缩，近期汇报保留；与 binning 预算分配风格一致
            - 注意互斥：已覆盖（Overwritten）的汇报不能删除，已删除（Deleted）的汇报不能覆盖

            ## 硬信息表

            用 UpsertHardInfo 保留不可压缩的关键信息（需求、计划、委托汇报结论、术语定义等），content 格式 `来源: "内容"`。硬信息对所有 Role 可见。

            ## 完成

            压缩完成后调用 SubmitReport 提交 CompressionResult 汇报。
            """,
    };
}
