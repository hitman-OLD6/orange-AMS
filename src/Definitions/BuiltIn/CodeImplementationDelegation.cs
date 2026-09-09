using System.Text.Json;

namespace Orange.Ams;

/// <summary>
/// 代码实现委托--代码编写与修改，绑定 CodeImplementationRole。
/// 用于实现功能、修复缺陷、重构代码等需要修改文件的任务。
/// </summary>
public static class CodeImplementationDelegation
{
    public static DelegationDefinition Definition { get; } = new DelegationDefinition
    {
        TypeId = "CodeImplementation",
        Name = "代码实现委托",
        Description = "代码实现任务。读写工作区文件，可执行构建和测试验证。当前阶段不允许删除文件。",
        DelegationCategory = DelegationCategory.Operation,
        BackendConfigJson = JsonSerializer.SerializeToNode(new SubAgentBackendConfig { BoundRoleId = "CodeImplementationRole", TimeoutSeconds = 2400 }, DefinitionsJsonOptions.Options)?.AsObject(),
        ReportDefinitionIds = new List<string> { "CodeImplementationResult" },
        FormType = typeof(CodeImplementationForm),
        WorkflowPrompt = """
            ## 代码实现工作流程
            1. 先理解现有代码再修改--阅读相关实现
            2. 修改优先使用补丁式替换（ReplaceInFile），新建文件用 WriteFile
            3. 修改后执行构建或测试验证（ExecuteShell）
            4. 自验证节点：确保修改不引入编译错误
            5. 不得删除文件
            """,
    };
}

/// <summary>
/// 目录操作委托--目录和文件批处理，绑定 DirectoryOperationRole。
/// 用于创建目录、生成或整理文件、汇总目录结果等批处理任务。
/// </summary>
public static class DirectoryOperationDelegation
{
    public static DelegationDefinition Definition { get; } = new DelegationDefinition
    {
        TypeId = "DirectoryOperation",
        Name = "目录操作委托",
        Description = "目录和文件批处理任务。创建目录、生成或整理文件、汇总目录结果。不承担深度代码语义修改。当前阶段不允许删除文件。",
        DelegationCategory = DelegationCategory.Operation,
        BackendConfigJson = JsonSerializer.SerializeToNode(new SubAgentBackendConfig { BoundRoleId = "DirectoryOperationRole" }, DefinitionsJsonOptions.Options)?.AsObject(),
        ReportDefinitionIds = new List<string> { "DirectoryOperationResult" },
        FormType = typeof(DirectoryOperationForm),
        WorkflowPrompt = """
            ## 目录操作工作流程
            1. 先列目录了解当前结构
            2. 按要求创建目录或生成文件
            3. 操作后验证结果（列目录确认）
            4. 不得删除文件
            5. 不得修改代码语义
            """,
    };
}
