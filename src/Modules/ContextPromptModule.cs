using Orange.Ams.Context;

namespace Orange.Ams;

/// <summary>
/// CONTEXT 提示词模块--储存所有 CONTEXT 相关提示词，通过 IContextContributor 注入。
/// 注册条件：agent 的 Role 白名单包含 CONTEXT 工具（不限于 grill 模式）。
/// 不使用 CONTEXT 工具的 Role 不注册，提示词不出现。
/// </summary>
[ContextContributor(135)]
public sealed class ContextPromptModule : ModuleBase, IContextContributor
{
    /// <summary>CONTEXT 工具名集合--用于检测 Role 白名单是否包含 CONTEXT 工具。</summary>
    private static readonly HashSet<string> s_contextToolNames = new()
    {
        "context_WriteContext", "context_WriteContextMap", "context_AppendContext", "context_AppendContextMap",
        "context_ReplaceInContext", "context_ReplaceInContextMap"
    };

    /// <summary>
    /// 检测 agent Role 白名单是否包含 CONTEXT 工具，包含则注册 ContextPromptModule。
    /// 供 SubAgentBackendSystem / GrillBackendSystem / PhasedPlanningBackendSystem 调用。
    /// </summary>
    public static void RegisterIfNeeded(Agent agent)
    {
        var allowedTools = agent.Role?.RoleDefinition?.AllowedToolNames;
        if (allowedTools is null)
            return;

        foreach (var tool in s_contextToolNames)
        {
            if (allowedTools.Contains(tool))
            {
                var promptModule = new ContextPromptModule();
                promptModule.Register(agent);
                agent.ContextManager!.RegisterContributor(promptModule);
                return;
            }
        }
    }

    public ContextOperationContainer Build(ContextOperationContainer operations, BuildContext context)
    {
        if (Owner is null)
            return operations;

        var prompt = """
            ## CONTEXT 维护指南

            ### 读取 CONTEXT
            1. 使用 OpenFileWindow 读取 `{workspaceRoot}/.ams/context/CONTEXT-MAP.md`
            2. 根据 MAP 中 `## Contexts` 下的条目描述，判断哪些领域 CONTEXT 与当前任务相关
            3. 使用 OpenFileWindow 读取相关领域的 `CONTEXT.md`（路径：`{workspaceRoot}/.ams/context/{dirName}/CONTEXT.md`）
            - 每次只读取与当前任务相关的 CONTEXT，不要全量读取

            ### 编辑 CONTEXT
            - WriteContext(dirName, content)：全写领域 CONTEXT.md，目录不存在时自动创建
            - AppendContext(dirName, content)：追加内容到 CONTEXT.md 末尾
            - ReplaceInContext(dirName, oldText, newText)：补丁替换 CONTEXT.md 中的文本（oldText 必须唯一匹配）
            - WriteContextMap(content)：全写 CONTEXT-MAP.md（仅 PlannerPlanningRole 可用）
            - AppendContextMap(content)：追加内容到 CONTEXT-MAP.md
            - ReplaceInContextMap(oldText, newText)：补丁替换 CONTEXT-MAP.md 中的文本

            ### CONTEXT.md 格式规范
            照抄 grill-with-docs skill 的 CONTEXT-FORMAT.md：
            - 结构：`# {Context Name}` + 一两句描述 + `## Language` + 术语定义
            - 术语格式：
              ```
              **术语名**：
              一两句定义。
              _Avoid_: 避免词1, 避免词2
              ```
            - 规则：
              - 择优命名，同一概念多个词时选最佳者，其余列为避免词
              - 定义精炼，1-2 句，说"是什么"而非"做什么"
              - 只含项目特有术语，通用编程概念不入表
              - 可按子标题分组

            ### CONTEXT-MAP 格式
            - 仅有 `## Contexts` section
            - 条目格式：`- [dirName](./dirName/CONTEXT.md) - 领域描述`

            ### CONTEXT 与文档的区别
            - CONTEXT：维护全局一致性和让任务收敛，只记录术语定义和决策摘要
            - 需求/实现文档：委托的拓展，维持委托质量，记录需求阐明（功能职责、约束、验收标准）
            - 两者正交，不混用
            """;

        var fragmentId = Guid.NewGuid().ToString();
        var fragment = new Fragment(fragmentId, prompt);
        // grill-context-section-ordering：非唯一 system 改 user role（系统提示词唯一来源为指令模块基础指令）
        var message = new Message(fragmentId + "#context-prompt", AuthorRole.User, new[] { fragment });
        message.Tags.Add("context-prompt");
        var entry = new SingleMessageEntry(fragmentId + "#context-prompt-entry", message);
        operations.Add(new InjectOperation("context-prompt", entry));

        return operations;
    }
}
