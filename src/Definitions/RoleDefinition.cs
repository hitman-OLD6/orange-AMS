using System.Text.Json.Nodes;

namespace Orange.Ams;

/// <summary>
/// 角色定义——框架级纯静态数据（POCO），描述一个 Role 的完整身份。
/// 从 JSON 反序列化或代码构造。包含 RoleId + 名称 + 提示词 + 白名单 + 内联配置覆盖（RoleConfigs）。
/// RoleModule 实例由 <see cref="RoleModule.CreateFrom(RoleDefinition)"/> 工厂生成。
/// </summary>
public sealed class RoleDefinition
{
    /// <summary>角色唯一标识。</summary>
    public string RoleId { get; set; } = "";

    /// <summary>角色名称。</summary>
    public string Name { get; set; } = "";

    /// <summary>角色提示词文本。加载时从提示词片段填充（PromptFragmentId 解析）。</summary>
    public string PromptText { get; set; } = "";

    /// <summary>提示词片段 ID 引用（资产管理器注册 ID，如 RoleId）。null = 直接内联 PromptText。</summary>
    public string? PromptFragmentId { get; set; }

    /// <summary>委托白名单——该 Role 允许发起的委托类型 TypeId 集合。空集合表示不允许任何委托。</summary>
    public List<string> AllowedDelegationTypes { get; set; } = new();

    /// <summary>工具白名单——该 Role 允许使用的工具名集合。空集合表示不允许任何工具。</summary>
    public List<string> AllowedToolNames { get; set; } = new();

    /// <summary>
    /// 工具包白名单（ADR 0041 动态工具静态化）——该 Role 声明的可见工具包集合。
    /// 包内全部工具全名展开后并入可见集（与 AllowedToolNames 取并集）。
    /// </summary>
    public List<string> AllowedPackages { get; set; } = new();

    /// <summary>
    /// 标签声明（I5）——该 Role 声明的标签集合。标签匹配包标签（交集非空）→ 自动获得该包全部工具可见性。
    /// </summary>
    public List<string> AllowedTags { get; set; } = new();

    /// <summary>
    /// 工作区文件声明（主 agent 表，项目模式）——该 Role 作为主 agent（直接与用户交涉）时
    /// 注入的工作区文档名集合（取 WORKSPACE_DOC_FILES 白名单内的名字，大小写不敏感）。
    /// 空集合 = 主 agent 身份时不注入任何文档（仍注入根目录信息）。
    /// </summary>
    public List<string> MainAgentWorkspaceDocs { get; set; } = new();

    /// <summary>
    /// 工作区文件声明（子 agent 表，项目模式）——该 Role 作为子 agent（被委托生成）时
    /// 注入的工作区文档名集合。空集合 = 子 agent 身份时不注入任何文档（仍注入根目录信息）。
    /// </summary>
    public List<string> SubAgentWorkspaceDocs { get; set; } = new();

    /// <summary>
    /// 调用 AdvancePhase 后进入的目标阶段 RoleId。null = 无 AdvancePhase 目标（该阶段不可推进）。
    /// 由 PhaseManagementModule 读取，用于确定阶段转换目标。
    /// </summary>
    public string? AdvanceTargetRoleId { get; set; }

    /// <summary>
    /// 该 Role 的配置覆盖（黑板 JSON，ADR 0029）——按 ModuleTypeId 分节的多模块覆盖字典。
    /// ConfigSystem 合并时按 moduleTypeId 取 Role 级覆盖（经 ConfigBase.CreateFromJson 转换）。
    /// null = 无 Role 级配置覆盖。
    /// </summary>
    public Dictionary<string, JsonObject>? RoleConfigs { get; set; }

    /// <summary>所需模态接口名列表（字符串化，如 "IVisionCapable"）。经 ModalityTypeResolver 映射回 Type。</summary>
    public List<string> RequiredModalities { get; set; } = new();

    /// <summary>路由关键词——决定服务选择的匹配规则（默认性价比）。最强关键词强制缓存优先=false（运行时处理）。</summary>
    public RoutingKeyword Keyword { get; set; } = RoutingKeyword.Value;

    /// <summary>缓存优先——不接受缓存丢失（默认 false）。与 AI 服务侧取「或」逻辑决定是否独占。</summary>
    public bool CachePreferring { get; set; }

    /// <summary>入口 Role 阶段配置（仅入口 Role 声明；PhaseManagementModule 读取）。null = 非阶段管理 Role。</summary>
    public PhaseManagementConfig? PhaseConfig { get; set; }

    /// <summary>是否可用于生成主 agent（入口 Role）。</summary>
    public bool IsEntryRole { get; set; }

    // ── 辅助只读方法（不参与序列化语义，读数据字段）──

    /// <summary>解析所需模态接口 Type 集合（字符串 → Type）。</summary>
    public IReadOnlySet<Type> ResolveRequiredModalities()
        => RequiredModalities.Select(ModalityTypeResolver.Resolve)
            .Where(t => t is not null).Cast<Type>().ToHashSet();
}
