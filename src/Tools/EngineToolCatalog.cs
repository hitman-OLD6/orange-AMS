using Orange.Ams.Tools.BuiltIn;

namespace Orange.Ams.Tools;

/// <summary>
/// 引擎业务工具目录——包 ID → 静态工具类列表（工具代码留引擎程序集，注册随版本声明启用）。
/// 与 <see cref="ToolPackageRegistry"/> 层1元数据对应：此目录提供"按包 ID 找到引擎内置业务工具类"的能力。
/// 机制必需工具（DelegationTools/InternalDelegationTriggerTools）不在此目录——由引擎无条件注册（不随版本）。
/// 包 ID 与实际 <c>[ToolPackage]</c> 特性一致（包区分 = 功能区分；包内部后续可拆，本部分不拆）。
/// </summary>
public static class EngineToolCatalog
{
    /// <summary>内置业务工具包清单（包 ID → 工具类）。</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<Type>> Packages { get; } = new Dictionary<string, IReadOnlyList<Type>>
    {
        ["basis"] = new[]
        {
            typeof(BasicTools),          // 基础工具集（含 GetCurrentTime）
            typeof(AttachmentTools),     // 附件处理（压缩包/PDF/电子表格）
            typeof(WebTools),            // 联网搜索（WebSearch/FetchWebPage/SearchAndFetch）
            typeof(CompressionTools),    // 压缩写入工具
            typeof(ModalityTools),       // 模态工具（LoadImage/CloseImage/LoadAudio/CloseAudio）
            typeof(UITesterTools),       // UI 测试员工具
            typeof(WorkspaceDocTools),   // 工作区文档编辑工具（项目模式，非项目模式不注册）
            typeof(LintTools),           // 静态语法检查工具（LintCode/LintDirectory）
        },
        ["ams"] = new[]
        {
            typeof(McpTools),                       // MCP 连接工具
            typeof(SkillTools),                     // Skill 工具
            typeof(PackageTools),                   // 工具包管理工具
            typeof(PhasedPlanningTools),            // 分阶段规划工具
            typeof(GrillFlowTools),                 // grill 流程工具
            typeof(FileHistoryTools),               // 文件历史工具
            typeof(ToolDevGuideTools),              // 工具开发指南注入
            typeof(DelegationReportDesignGuideTools), // 委托/汇报设计规范注入
            typeof(RoleDesignGuideTools),           // Role 设计规范注入
            typeof(ContextCompressionRequestTools), // 上下文压缩请求工具
        },
    };

    /// <summary>包是否存在于引擎目录。</summary>
    public static bool Contains(string packageId)
        => Packages.ContainsKey(packageId);

    /// <summary>取包内工具类（不存在返回空）。</summary>
    public static IReadOnlyList<Type> GetClasses(string packageId)
        => Packages.TryGetValue(packageId, out var types) ? types : Array.Empty<Type>();

    /// <summary>全部业务工具类（跨包，供层1元数据注册）。</summary>
    public static IReadOnlyList<Type> GetAllClasses()
        => Packages.Values.SelectMany(t => t).ToList().AsReadOnly();

    /// <summary>按包 ID 反射扫描注册为 ToolFunction（复用 ToolReflectionScanner），返回注册列表。</summary>
    /// <param name="packageId">包 ID。</param>
    /// <param name="types">可选：限定扫描的工具类列表（null = 包内全部类）。供条件注册（如非项目模式过滤工作区文档工具）。</param>
    public static IReadOnlyList<ToolFunction> ScanAndCreate(string packageId, IReadOnlyList<Type>? types = null)
    {
        var created = new List<ToolFunction>();
        var scanner = new ToolReflectionScanner(created.Add);
        foreach (var type in types ?? GetClasses(packageId))
            scanner.ScanType(type);
        return created;
    }
}
