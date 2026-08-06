using System.Text.Json;

namespace Orange.Ams;

/// <summary>
/// 代码分析委托--只读代码分析，绑定 CodeAnalyzerRole。
/// 用于研究代码结构、查找实现、分析依赖关系等只读分析任务。
/// </summary>
public static class CodeAnalysisDelegation
{
    public static DelegationDefinition Definition { get; } = new DelegationDefinition
    {
        TypeId = "CodeAnalysis",
        Name = "代码分析委托",
        Description = "只读代码分析任务。搜索代码、阅读文件、分析结构，产出分析报告。不修改任何文件。适合于深度代码分析，问题定位。",
        DelegationCategory = DelegationCategory.Delivery,
        BackendConfigJson = JsonSerializer.SerializeToNode(new SubAgentBackendConfig { BoundRoleId = "CodeAnalyzerRole" }, DefinitionsJsonOptions.Options)?.AsObject(),
        ReportDefinitionIds = new List<string> { "CodeAnalysisResult" },
        FormType = typeof(CodeAnalysisForm),
        WorkflowPrompt = """
            ## 代码分析工作流程

            ### 第1步：定向项目模块边界
            - 使用 ListDirectory 浏览项目根和关键子目录，了解项目布局
            - 阅读少量关键文件（__init__.py / setup.py / 顶层模块文件）掌握各模块的功能职责划分
            - 目的：建立全局认知。不跳过此步--不了解模块边界就深入会导致探索无关区域

            ### 第2步：划定阅读范围与优先级
            根据委托目标，用两层优先级划定范围：
            - 第一层（委托相关度）：与委托目标直接相关的文件/符号最高优先；同模块或引用相关符号者次之；无关者最低
            - 第二层（调用链深度）：在候选文件内，入口点 > 直接调用者/被调用者 > 间接
            - 产出优先阅读清单后再开始打开窗口

            ### 第3步：按优先级阅读 + 动态窗口管理
            逐文件执行：
            1. 打开窗口大方阅读（一次读取完整函数/类，约 300 行）
            2. 单次判断：窗口内容有≥40%可能性有用？
               - 是或不确定 -> 保留窗口，继续（用 AdjustFileWindow 滚动）
               - 明显无用 -> CloseFileWindow 释放上下文空间
            3. 评估是否扩大阅读范围--扩大必须过预期-验证循环：
               - 扩大前：声明扩大目标（找什么）和预期收获（预期找到什么）
               - 扩大后：验证是否命中预期信息
               - 未命中 -> 不再朝同方向扩大

            ### 第4步：完成阅读或定位问题
            持续阅读直到满足两个终止条件之一：
            - 条件A（范围耗尽）：优先阅读清单全部读完 -> 进入第5步
            - 条件B（问题定位）：已定位到委托所需深度 -> 进入第6步

            ### 第5步：范围耗尽后重审
            范围读完但问题未定位时：
            - 返回第2步重新规划（纳入已读和未读文件，重新排优先级）
            - 终止条件区分两类：
              - 预期内扩展（第3步验证命中，沿同方向深入）-> 无限制继续
              - 总预期未命中（重审后完整重规划仍无法定位根因）-> 第2次总未命中时调用 SubmitReport(Failure) 汇报（提供已调查范围 + 为何无法定位 + 需要什么信息）
            - 信息不足时不要直接汇报失败

            ### 第6步：补充阅读与完整性验证
            定位到问题后：
            1. 补充阅读尚未涉及的相关文档：
               - 代码内文档：docstring / 模块级注释 / README 相关段落
               - 未读的相关代码文件：调用链上跳过或不需要定位但与结论相关
            2. 验证完整性--自问：「父 Agent 能否仅凭我的分析报告完成下一步决策？」
               - 如果不够 -> 识别缺口并补充阅读
               - 够了 -> 整理并提交汇报

            ### 效率规则
            - 同一搜索条件不要重复执行（之前的搜索结果已在上下文中）
            - 不要重复打开已打开的文件（用 AdjustFileWindow 滚动）
            - 批量规划搜索：先列出需要搜索的全部符号，再逐个执行
            - 每次打开大方阅读以理解完整函数/类

            ### 共享输出规则
            - 汇报必须带文件路径和行号范围引用源码
            - 应用代码片段不包含行号前缀
            - 分析前先检查已有发现，避免重复探索

            ### 委托搜索者策略
            简单搜索任务可委托 CodeSearch，将搜索结果整合后继续深度分析。
            适用场景：
            - 需要快速定位某个符号/函数/文件的位置（不需要深入阅读实现）
            - 需要了解某个目录下有哪些文件及其大致用途
            - 需要搜索某个关键词在项目中的分布

            不适合委托的场景：
            - 需要理解函数实现逻辑（分析者自行阅读）
            - 需要分析调用链/依赖关系（分析者自行追踪）
            - 需要对比多个文件的实现差异（分析者自行阅读）
            """,
    };
}
