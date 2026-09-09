using Orange.Ams;

namespace Orange.Ams.Tools.BuiltIn;

/// <summary>
/// Role 设计指南注入工具集——硬编码完整设计规范，供 Role 设计师在设计阶段注入上下文。
/// 归 ams 包；白名单授权由资产包开发者体系后续任务完成。
/// 本工具只承载规范文本（命名、字段全集、白名单准则、阶段配置示例），不承载 Tool 设计规范扩展（归属 T2 Tool 设计师委托）。
/// </summary>
[ToolPackage("dev-guide")]
public static class RoleDesignGuideTools
{
    /// <summary>
    /// Role 设计规范文本（硬编码，与 src/Definitions/RoleDefinition.cs POCO 及
    /// src/Assets/BuiltinVersion/1.0/ 快照对齐）。
    /// </summary>
    public const string RoleDesignGuideText = """
        # Role 设计规范（Role Designer 专用）

        本规范供 Role 设计师在设计阶段注入使用：定义角色（roles/*.json）与提示词片段（prompts/*.json）时的命名、字段、白名单与示例准则。
        规范依据：src/Definitions/RoleDefinition.cs（POCO 字段全集）+ src/Assets/BuiltinVersion/1.0/ 快照（最小必填集与惯例）。

        ## 1. RoleId 命名
        - PascalCase；框架级全局唯一（RoleDefinitionRegistry）
        - 惯例以 Role 结尾（XxxRole）；阶段角色带阶段语义（PlannerPlanningRole / PlannerExecutionRole / PlannerVerificationRole）
        - 提示词片段 id 通常与 RoleId 相同

        ## 2. Name 准则
        - 简短名词短语（中文），如"工具创建者"、"项目规划助手"；阶段角色可标注阶段（"项目规划助手（Phase 1：规划）"）

        ## 3. 字段全集清单（camelCase JSON 名 = POCO 属性，逐字段标注）

        | JSON 字段 | POCO 属性 | 必填 | 默认 | 说明 |
        |---|---|---|---|---|
        | roleId | RoleId | 必填 | - | 角色唯一标识 |
        | name | Name | 必填 | - | 角色名称 |
        | promptText | PromptText | 必填（与 promptFragmentId 可并存） | "" | 角色提示词文本 |
        | promptFragmentId | PromptFragmentId | 可选 | null | 提示词片段 ID（prompts/ 目录文件 id） |
        | allowedDelegationTypes | AllowedDelegationTypes | 必填 | 空 | 委托白名单；空 = 不允许任何委托 |
        | allowedToolNames | AllowedToolNames | 必填 | 空 | 工具白名单；空 = 不允许任何工具 |
        | allowedTags | AllowedTags | 必填 | 空 | 标签声明；与包标签交集非空 → 自动获得该包全部工具可见性 |
        | mainAgentWorkspaceDocs | MainAgentWorkspaceDocs | 可选（主 agent 身份时用） | 空 | 作为主 agent（入口 Role）时注入的工作区文档名 |
        | subAgentWorkspaceDocs | SubAgentWorkspaceDocs | 必填 | 空 | 作为子 agent（被委托生成）时注入的工作区文档名 |
        | advanceTargetRoleId | AdvanceTargetRoleId | 可选 | null | 调用 AdvancePhase 后进入的目标阶段 RoleId |
        | roleConfigs | RoleConfigs | 可选 | null | 配置覆盖（黑板 JSON，按 ModuleTypeId 分节） |
        | requiredModalities | RequiredModalities | 必填 | 空 | 所需模态接口名列表（如 "IVisionCapable"） |
        | keyword | Keyword | 可选 | Value | 路由关键词（Max/HighQuality/Value/Cheapest，决定服务选择规则） |
        | cachePreferring | CachePreferring | 可选 | false | 缓存优先（不接受缓存丢失）；最强（Max）关键词强制 false |
        | phaseConfig | PhaseConfig | 可选（仅入口 Role） | null | 入口角色阶段配置（PhaseManagementConfig） |
        | isEntryRole | IsEntryRole | 必填 | false | 是否可用于生成主 agent（入口 Role） |

        **最小必填集**（快照 roles/*.json 均出现的字段）：roleId / name / promptText / promptFragmentId / allowedDelegationTypes / allowedToolNames / allowedTags / subAgentWorkspaceDocs / advanceTargetRoleId / roleConfigs / requiredModalities / keyword / cachePreferring / phaseConfig / isEntryRole；
        mainAgentWorkspaceDocs 按需出现（子角色快照无此字段）。

        ## 4. PromptText 结构（三段式为最低要求）
        - 最低要求：身份（## 身份）→ 职责范围（## 职责范围 / 工作流程）→ 约束（## 约束 / 非职责范围）
        - 可扩展其他章节对齐快照实际结构：触发场景 / 设计思路 / 阶段划分 / 工作流程 / 非职责范围 / 约束（如 ToolCreatorRole.json）
        - 身份：我是谁、任务是什么；职责范围：负责什么、不负责什么；约束：边界与必须遵守的规则
        - 与 promptFragmentId 可并存（快照惯例两者同现）；加载时 promptFragmentId 优先（从 prompts/ 填充），无片段时内联 promptText 兜底

        ## 5. 白名单准则（最小集原则）
        - 只授权任务必需能力：Role 是"最小权限"容器，白名单列出的能力即子 agent 可见的全部能力
        - allowedDelegationTypes：被委托者（子角色）通常不允许再发起委托 → 空列表；需要指挥子委托的角色才列入（如资产包开发者）
        - allowedToolNames：逐个列出所需工具名（含包前缀全名，如 delegation_SubmitReport / file-window_OpenFileWindow / dev-guide_GetToolDevGuide）；未列出的工具不可调用
        - allowedTags：仅当需要整包工具可见性时声明（I5：标签与包标签交集非空 → 自动获得该包全部工具）；避免用宽泛标签替代精确工具列表
        - 宁可少给：缺工具时子 agent 无法调用，可向上级请求补充；多给则扩大攻击面与上下文噪声

        ## 6. WorkspaceDocs 声明
        - mainAgentWorkspaceDocs：该 Role 作为主 agent（直接与用户交涉，仅入口 Role）时注入的工作区文档名集合（取 WORKSPACE_DOC_FILES 白名单内名字，大小写不敏感）；入口角色如 PlannerPlanningRole 声明 [USER, PROJECT, COMMUNICATION, RULE]
        - subAgentWorkspaceDocs：该 Role 作为子 agent（被委托生成）时注入的文档名集合；如 [PROJECT, RULE]
        - 空集合 = 该身份下不注入任何文档（仍注入根目录信息）

        ## 7. 路由关键词（Keyword）与缓存优先（CachePreferring）
        - keyword 四值（枚举名字符串）：Max（最强，全局质量最高，接受废弃缓存，强制缓存优先 false）/ HighQuality（高质量，可用池内质量最高，池内全 <5 等效最强）/ Value（性价比，quality−cost 最大）/ Cheapest（最低，cost 最低）
        - cachePreferring（bool）：不接受缓存丢失；与 AI 服务侧取「或」逻辑决定是否独占；默认 false
        - 用途：服务选择时按关键词路由；默认 Value 即可，特殊场景（如规划角色偏质量）才用 HighQuality，入口角色用 Max

        ## 8. AdvanceTargetRoleId / PhaseConfig / IsEntryRole 使用场景
        - 线性多阶段委托（配合 PhasedPlanningBackend）：每个阶段 Role 声明 advanceTargetRoleId = 下一阶段 RoleId；末阶段 Role 不声明（null）
          - 例：PlannerPlanningRole.advanceTargetRoleId = "PlannerExecutionRole"；PlannerExecutionRole → "PlannerVerificationRole"；PlannerVerificationRole = null（末阶段）
        - 入口角色（isEntryRole = true）：作为主 agent 生成入口；声明 phaseConfig（PhaseManagementConfig）管理整体阶段
          - phaseConfig.phaseRoleIds **必填**（全部阶段 RoleId，含自身）；maxLoopCount / exitPhaseIndex / isolatedPhaseIndices / hiddenPhaseIndices / dailyPhaseIndex / reviewPhaseIndex 可选（null 默认）
        - 子角色（isEntryRole = false）：不声明 phaseConfig；advanceTargetRoleId 用于阶段推进
        - 入口角色完整模板（参照 Planner 系列，PlannerPlanningRole.json）：
          ```json
          {
            "roleId": "XxxPlanningRole",
            "name": "XXX 规划助手",
            "promptText": "# XXX 规划助手\n\n## 身份\n...\n\n## 职责范围\n...\n\n## 约束\n...",
            "promptFragmentId": "XxxPlanningRole",
            "allowedDelegationTypes": [],
            "allowedToolNames": [ "file-window_OpenFileWindow", "context_WriteContext" ],
            "allowedTags": [],
            "mainAgentWorkspaceDocs": [ "USER", "PROJECT", "COMMUNICATION", "RULE" ],
            "subAgentWorkspaceDocs": [ "PROJECT", "RULE" ],
            "advanceTargetRoleId": "XxxExecutionRole",
            "roleConfigs": null,
            "requiredModalities": [],
            "keyword": "HighQuality",
            "cachePreferring": false,
            "phaseConfig": {
              "phaseRoleIds": [ "XxxPlanningRole", "XxxExecutionRole", "XxxVerificationRole" ],
              "maxLoopCount": null,
              "exitPhaseIndex": 2,
              "isolatedPhaseIndices": null,
              "hiddenPhaseIndices": null,
              "dailyPhaseIndex": null,
              "reviewPhaseIndex": null
            },
            "isEntryRole": true
          }
          ```
        - 简单子角色模板（SubAgentBackend 委托绑定，参照 ToolCreatorRole.json）：
          ```json
          {
            "roleId": "XxxRole",
            "name": "XXX 角色",
            "promptText": "# XXX 角色\n\n## 身份\n...\n\n## 职责范围\n...\n\n## 约束\n...",
            "promptFragmentId": "XxxRole",
            "allowedDelegationTypes": [],
            "allowedToolNames": [ "delegation_SubmitReport" ],
            "allowedTags": [],
            "subAgentWorkspaceDocs": [ "RULE" ],
            "advanceTargetRoleId": null,
            "roleConfigs": null,
            "requiredModalities": [],
            "keyword": "Value",
            "cachePreferring": false,
            "phaseConfig": null,
            "isEntryRole": false
          }
          ```

        ## 9. prompts/*.json 字段清单与引用一致性
        - 文件结构（快照实际）：
          ```json
          {
            "id": "XxxRole",
            "name": "XXX 角色提示词",
            "versions": [
              { "version": "1.0.0", "content": "# XXX 角色\n...", "isDraft": false }
            ]
          }
          ```
        - 字段：id（片段唯一标识）、name（片段名）、versions（版本数组：version 版本号、content 提示词内容、isDraft 是否草稿）
        - 引用一致性规则：roles/*.json 的 promptFragmentId 必须等于 prompts/ 目录某文件 id（通常 = RoleId）；delegations/*.json 的 workflowPromptFragmentId 同理（通常 = TypeId）；被引用片段文件必须存在
        - promptText 与 promptFragmentId 关系：可并存（快照惯例两者同现）；加载时 promptFragmentId 优先（从片段填充），无片段时内联 promptText 兜底

        ## 10. 检查清单（写 Role 前逐条检查）
        - [ ] roleId 全局唯一、PascalCase
        - [ ] promptText 至少含身份/职责/约束三段
        - [ ] 白名单最小集：只列任务必需工具/委托/标签
        - [ ] subAgentWorkspaceDocs 按需声明；入口角色声明 mainAgentWorkspaceDocs
        - [ ] 阶段角色 advanceTargetRoleId 正确串联；入口角色 phaseConfig.phaseRoleIds 完整、isEntryRole = true
        - [ ] promptFragmentId 对应 prompts/ 目录文件存在且 id 一致
        """;

    /// <summary>
    /// 获取 Role 设计完整规范（RoleId/Name 命名、PromptText 三段式结构、白名单最小集原则、WorkspaceDocs 声明、
    /// 路由关键词 Keyword/缓存优先 CachePreferring、AdvanceTargetRoleId/PhaseConfig/IsEntryRole 使用场景、roles/*.json 与 prompts/*.json 字段全集清单及模板）。
    /// 仅供设计阶段调用；正式开发阶段不要调用（节省上下文）。
    /// </summary>
    [ToolFunction("获取 Role 设计完整规范（含 RoleId/Name 命名准则、PromptText 三段式结构、白名单最小集原则、WorkspaceDocs 声明、路由关键词 Keyword/缓存优先 CachePreferring、AdvanceTargetRoleId/PhaseConfig/IsEntryRole 使用场景、roles/*.json 与 prompts/*.json 字段全集清单及最小模板）。仅供设计阶段调用，正式开发阶段不要调用（节省上下文）。")]
    public static string GetRoleDesignGuide()
    {
        return RoleDesignGuideText;
    }
}
