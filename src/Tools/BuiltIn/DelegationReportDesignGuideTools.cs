using Orange.Ams;

namespace Orange.Ams.Tools.BuiltIn;

/// <summary>
/// 委托与汇报设计指南注入工具集——硬编码完整设计规范，供委托/汇报设计师在设计阶段注入上下文。
/// 归 ams 包；白名单授权由资产包开发者体系后续任务完成。
/// 本工具只承载规范文本（命名、字段全集、依赖规则、最小模板），不承载 Tool 设计规范扩展（归属 T2 Tool 设计师委托）。
/// </summary>
[ToolPackage("dev-guide")]
public static class DelegationReportDesignGuideTools
{
    /// <summary>
    /// 委托与汇报设计规范文本（硬编码，与 src/Definitions/DelegationDefinition.cs / ReportDefinition.cs POCO 及
    /// src/Assets/BuiltinVersion/1.0/ 快照对齐）。
    /// </summary>
    public const string DelegationReportDesignGuideText = """
        # 委托与汇报设计规范（Delegation/Report Designer 专用）

        本规范供委托/汇报设计师在设计阶段注入使用：定义委托类型（delegations/*.json）与汇报类型（reports/*.json）时的命名、字段、依赖与示例准则。
        规范依据：src/Definitions/DelegationDefinition.cs、ReportDefinition.cs（POCO 字段全集）+ src/Assets/BuiltinVersion/1.0/ 快照（最小必填集与惯例）。

        ## 1. 委托设计（delegations/*.json）

        ### 1.1 TypeId 命名
        - PascalCase（如 GenericDelivery、ToolCreator、ProjectPlanning）；框架级全局唯一（DelegationTypeRegistry 注册，重复会覆盖）
        - 语义唯一：TypeId 表达"该委托负责什么责任边界"，不与其他委托语义重叠
        - 不携带类型后缀；后端类型才用 Backend 后缀（如 ProjectPlannerBackend）

        ### 1.2 Name / Description 编写准则
        - name：简短名词短语（中文），如"工具创建委托"、"通用交付委托"
        - description：一句话说明「做什么 + 何时用 + 边界」，让委托发现工具可据此判断适配性；体现「要什么/要怎么做」的类别语义

        ### 1.3 DelegationCategory 选择
        - **Delivery（交付型）**：描述「要什么」，产出交付物（快照例：GenericDelivery、ProjectPlanning、TestProjectPlanning）
        - **Operation（操作型）**：描述「要怎么做」，执行操作并回报结果（快照例：GenericOperation、ToolCreator）
        - 判定：委托的产出是"交付物"还是"操作结果"？前者 Delivery，后者 Operation

        ### 1.4 字段全集清单（camelCase JSON 名 = POCO 属性，逐字段标注）

        | JSON 字段 | POCO 属性 | 必填 | 默认 | 说明 |
        |---|---|---|---|---|
        | typeId | TypeId | 必填 | - | 委托类型唯一标识，PascalCase |
        | name | Name | 必填 | - | 委托类型名称 |
        | description | Description | 必填 | - | 委托类型描述 |
        | delegationCategory | DelegationCategory | 必填 | Delivery | Delivery / Operation |
        | jsonSchema | JsonSchema | 必填（与 formType 二选一） | null | 委托表单 JSON Schema（内联对象） |
        | formType | FormType | 仅引擎内置代码定义用 | null | [JsonIgnore]；JSON 资产一律用 jsonSchema |
        | reportDefinitionIds | ReportDefinitionIds | 设计准则：≥1 个专有汇报 | 空列表 | 专有汇报 TypeId 列表 |
        | backendDefinitionId | BackendDefinitionId | 必填 | "SubAgentBackend" | 后端类型标识 |
        | backendConfigJson | BackendConfigJson | 必填 | null | 后端配置原始 JSON（随后端类型变化） |
        | workflowPrompt | WorkflowPrompt | 可选 | null | 工作流程提示词文本（内联） |
        | workflowPromptFragmentId | WorkflowPromptFragmentId | 可选 | null | 提示词片段 ID（prompts/ 目录文件 id） |
        | hooks | Hooks | 可选 | null | hook 点 → 脚本相对路径 |
        | dynamicPromptScript | DynamicPromptScript | 可选 | null | 动态提示词脚本相对路径（子 agent 初始化 hook 读取） |

        **最小必填集**（快照中所有委托文件实际出现的字段）：typeId / name / description / delegationCategory / jsonSchema / reportDefinitionIds / backendDefinitionId / backendConfigJson。

        ### 1.5 委托表单 JsonSchema 设计准则（与 SchemaNotationRenderer 渲染约定一致）
        - 结构：{"type":"object","properties":{...},"required":[...]}
        - 每个属性**必须写 description**：渲染中间态时无描述显示为空字符串，子 agent 无法理解字段含义
        - required 列表声明必填字段：渲染时必填字段描述末尾自动加 `*`，子 agent 据此判断必须提供
        - 字段类型映射（渲染器支持全集）：
          | JSON Schema | 渲染形态 | 说明 |
          |---|---|---|
          | string | string | 文本 |
          | integer | integer | 整数 |
          | number | number | 浮点 |
          | boolean | boolean | 布尔 |
          | {"type":"string","enum":[...]} | enum + 值列表 | 枚举 |
          | {"type":"array","items":{...}} | array + 第三元素 | items 可为简单类型声明或含 properties 的对象 |
          | {"type":"object","properties":{...}} | object | 复杂对象 |
          | 其他/缺失 type | string（降级） | 避免使用 |
        - 第三元素扩展规则：数组 items 为 enum → 第三元素 = 枚举值列表；items 为简单类型声明 → 第三元素 = 元素类型；items 为对象（含 properties）→ 第三元素 = 子字段对象
        - 表单字段命名 PascalCase（快照惯例：Task/Context/Constraints/Requirements/AcceptanceCriteria 等）
        - 内容取舍：只放委托者需要提供的决策信息；子 agent 自己能查/能定的信息不进表单

        ### 1.6 ReportDefinitionIds 关联（设计准则（强））
        - 每个委托至少关联一个专属汇报：reportDefinitionIds 非空（快照中全部委托遵循）
        - 通用汇报 **Success / Failure / Impossible / CapabilityGap** 框架常驻自动可用、不占 reportDefinitionIds——不要重复定义
        - POCO 层允许空列表（仅通用汇报可用），但设计新委托应遵循"至少一个专属汇报"准则
        - 专属汇报 TypeId 必须在 reports/ 目录有对应 JSON 文件且已注册

        ### 1.7 BackendDefinitionId 选择
        - **SubAgentBackend**（默认）：单子 agent 委托。backendConfigJson = SubAgentBackendConfig：
          ```json
          {
            "boundRoleId": "XxxRole",
            "delegationConfigs": null,
            "timeoutSeconds": null,
            "grillTimeoutSeconds": null
          }
          ```
          boundRoleId **必填**（绑定的 RoleId，框架据此构造子 agent）；delegationConfigs 可选（黑板覆盖）；timeoutSeconds 可选（null = 默认 1200s）；grillTimeoutSeconds 可选
        - **PhasedPlanningBackend 家族**（多阶段委托，需已注册 BackendDefinitionRegistry）：
          - ProjectPlannerBackend：线性三阶段 PlannerPlanning→PlannerExecution→PlannerVerification（快照例 ProjectPlanning.json）
          - TestProjectPlannerBackend：线性三阶段 TestPlannerAnalysis→Building→Verification（快照例 TestProjectPlanning.json）
          - backendConfigJson = PhasedPlanningBackendConfig：{"phaseManagement":{...},"timeoutSeconds":null,"grillTimeoutSeconds":null}
        - **PhaseManagement 结构**（PhaseManagementConfig）：
          - phaseRoleIds **必填**：各阶段 RoleId 数组，按阶段顺序
          - maxLoopCount / exitPhaseIndex / isolatedPhaseIndices / hiddenPhaseIndices / dailyPhaseIndex / reviewPhaseIndex 均**可选**（null 默认）
          - 线性三阶段只需 phaseRoleIds（各阶段 Role 用 advanceTargetRoleId 串联）；循环/日常维护/验收场景（根 Agent 型）才用 maxLoopCount / exitPhaseIndex / dailyPhaseIndex / reviewPhaseIndex / isolatedPhaseIndices / hiddenPhaseIndices
        - 新多阶段后端类型需注册 BackendDefinitionRegistry 才能被委托引用（本规范不涵盖后端开发）

        ### 1.8 WorkflowPrompt 编写准则（单独成节）
        - workflowPrompt 是**委托定义字段**（不同于 Role 的 PromptText），描述子 agent 执行该委托的工作流程
        - 用编号步骤列出：需求分析 → 设计 → 正式执行（调用什么工具）→ 完成 → 调用 SubmitReport("XxxResult", {...}) 回报
        - 明确阶段划分与关键工具调用时机；需要规范注入的工具（如 dev-guide_GetToolDevGuide）在对应步骤显式提及
        - 与 workflowPromptFragmentId 可并存（快照惯例两者同现，如 ToolCreator.json）；加载时 fragmentId 优先（从 prompts/ 填充），无片段时内联 workflowPrompt 兜底
        - 引用一致性：workflowPromptFragmentId 必须等于 prompts/ 目录某文件 id（通常 = TypeId），被引用文件必须存在

        ### 1.9 最小可用模板（完整可复制，SubAgentBackend + BoundRoleId 结构）
        ```json
        {
          "typeId": "XxxOperation",
          "name": "XXX 操作委托",
          "description": "描述「要怎么做」……",
          "delegationCategory": "Operation",
          "jsonSchema": {
            "type": "object",
            "properties": {
              "Task": { "type": "string", "description": "实现任务描述" },
              "AcceptanceCriteria": { "type": "string", "description": "验收标准" }
            },
            "required": [ "Task", "AcceptanceCriteria" ]
          },
          "reportDefinitionIds": [ "XxxResult" ],
          "backendDefinitionId": "SubAgentBackend",
          "backendConfigJson": {
            "boundRoleId": "XxxRole",
            "delegationConfigs": null,
            "timeoutSeconds": null,
            "grillTimeoutSeconds": null
          },
          "workflowPrompt": "## XXX 工作流程\n1. 需求分析\n2. 执行\n3. SubmitReport(\"XxxResult\", {...})",
          "workflowPromptFragmentId": "XxxOperation",
          "hooks": null
        }
        ```
        （workflowPrompt 与 workflowPromptFragmentId 可按需置 null）

        ### 1.10 多阶段结构差异片段（PhasedPlanningBackend）
        ```json
        "backendDefinitionId": "ProjectPlannerBackend",
        "backendConfigJson": {
          "phaseManagement": {
            "phaseRoleIds": [ "XxxPlanningRole", "XxxExecutionRole", "XxxVerificationRole" ],
            "maxLoopCount": null,
            "exitPhaseIndex": null,
            "isolatedPhaseIndices": null,
            "hiddenPhaseIndices": null,
            "dailyPhaseIndex": null,
            "reviewPhaseIndex": null
          },
          "timeoutSeconds": 18000,
          "grillTimeoutSeconds": null
        }
        ```

        ## 2. 汇报设计（reports/*.json）

        ### 2.1 TypeId 命名
        - PascalCase；框架级全局唯一（ReportDefinitionRegistry）
        - 风格：XxxResult（专有成功汇报，与委托名对应，如 ToolCreator → ToolCreatorResult、GenericDelivery → GenericDeliveryResult）；通用汇报名（Success/Failure/Impossible/CapabilityGap）不得占用

        ### 2.2 字段全集清单

        | JSON 字段 | POCO 属性 | 必填 | 说明 |
        |---|---|---|---|
        | typeId | TypeId | 必填 | 汇报类型唯一标识 |
        | name | Name | 必填 | 汇报类型名称 |
        | description | Description | 必填 | 汇报类型描述 |
        | jsonSchema | JsonSchema | 必填 | 汇报表单 JSON Schema |
        | formType | FormType | 仅引擎内置代码定义用 | [JsonIgnore]；JSON 资产一律用 jsonSchema |

        ### 2.3 设计准则
        - 每个委托至少一个专属成功汇报，命名与委托对应
        - 表单应包含：执行摘要（Summary）+ 交付物/结果信息（按委托类型）+ 验证方式（VerificationMethod，操作型汇报必带：只描述如何验证、不给结论，最终验收由委托者负责）
        - required 最小化：只列委托者验收必需字段
        - 属性 description 必填（同委托表单准则）；类型映射同 1.5

        ### 2.4 最小可用模板
        ```json
        {
          "typeId": "XxxResult",
          "name": "XXX 结果",
          "description": "XXX 委托的专属成功汇报",
          "jsonSchema": {
            "type": "object",
            "properties": {
              "Summary": { "type": "string", "description": "执行摘要" },
              "VerificationMethod": { "type": "string", "description": "验证方式" }
            },
            "required": [ "Summary", "VerificationMethod" ]
          }
        }
        ```

        ### 2.5 通用汇报（框架预置，无需设计）
        Success / Failure / Impossible / CapabilityGap 随引擎初始化注册（BuiltInDefinitions.RegisterAll），所有委托类型自动可用、不占 reportDefinitionIds。

        ## 3. 引用一致性总则
        - reportDefinitionIds 中的每个 TypeId 必须在 reports/ 目录存在对应 JSON 且已注册
        - workflowPromptFragmentId 必须等于 prompts/ 目录某文件 id（通常 = TypeId），文件必须存在
        - 所有 ID（typeId / report TypeId / boundRoleId / phaseRoleIds）必须与对应资产文件实际 id 一致
        """;

    /// <summary>
    /// 获取委托与汇报设计完整规范（TypeId/Name/Description 准则、DelegationCategory 选择、JsonSchema 设计、
    /// ReportDefinitionIds 关联、BackendDefinitionId 选择、WorkflowPrompt 准则、字段全集清单与最小模板）。
    /// 仅供设计阶段调用；正式开发阶段不要调用（节省上下文）。
    /// </summary>
    [ToolFunction("获取委托与汇报设计完整规范（含 TypeId/Name/Description 命名准则、DelegationCategory 选择、委托表单 JsonSchema 设计、ReportDefinitionIds 关联、BackendDefinitionId 选择、WorkflowPrompt 编写准则、delegations/*.json 与 reports/*.json 字段全集清单及最小模板）。仅供设计阶段调用，正式开发阶段不要调用（节省上下文）。")]
    public static string GetDelegationReportDesignGuide()
    {
        return DelegationReportDesignGuideText;
    }
}
