using Orange.Ams.Tools.BuiltIn;

namespace Orange.Ams.Tools;

/// <summary>
/// 引擎业务工具目录——包 ID → 静态工具类列表（工具代码留引擎程序集，注册随版本声明启用）。
/// 与 <see cref="ToolPackageRegistry"/> 层1元数据对应：此目录提供"按包 ID 找到引擎内置业务工具类"的能力。
/// 机制必需工具（DelegationTools/InternalDelegationTriggerTools）不在此目录——由引擎无条件注册（不随版本）。
/// 包 ID 与实际 <c>[ToolPackage]</c> 特性一致（2026-08-09 动态工具静态化 ADR 0041：basis/ams 大包拆分为细粒度包，全名 = 包名_工具ID）。
/// </summary>
public static class EngineToolCatalog
{
    /// <summary>内置业务工具包清单（包 ID → 工具类）。</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<Type>> Packages { get; } = new Dictionary<string, IReadOnlyList<Type>>
    {
        ["file-window"] = new[]
        {
            typeof(FileReadTools),       // 文件阅读窗口（OpenFileWindow/AdjustFileWindow/CloseFileWindow，enableFileWindow 可选）
        },
        ["file-read"] = new[]
        {
            typeof(ReadFileTools),       // 传统直接阅读（ReadFile，tool 返回值形式，默认启用）
        },
        ["file-find"] = new[]
        {
            typeof(FileFindTools),       // 文件搜索（SearchFiles/SearchContent）
        },
        ["file-op"] = new[]
        {
            typeof(FileOpTools),         // 文件编辑与目录操作（WriteFile/ReplaceInFile/ListDirectory/CreateDirectory/DeleteFile）
        },
        ["workspace"] = new[]
        {
            typeof(WorkspaceTools),      // 工作区信息与时间（GetWorkspaceInfo/GetCurrentTime）
        },
        ["shell"] = new[]
        {
            typeof(ShellTools),          // Shell 执行（ExecuteShell）
        },
        ["lint"] = new[]
        {
            typeof(LintTools),           // 静态语法检查工具（LintCode/LintDirectory）
        },
        ["modality"] = new[]
        {
            typeof(ModalityTools),       // 模态工具（LoadImage/CloseImage/LoadAudio/CloseAudio）
        },
        ["attachment"] = new[]
        {
            typeof(AttachmentTools),     // 附件处理（压缩包/PDF/电子表格）
        },
        ["workspace-doc"] = new[]
        {
            typeof(WorkspaceDocTools),   // 工作区文档编辑工具（项目模式，非项目模式不注册）
        },
        ["doc-write"] = new[]
        {
            typeof(DocWriteTools),       // 主 agent 文档写入（WriteDoc/ReplaceInDoc，主 agent 专用可见性）
        },
        ["web"] = new[]
        {
            typeof(WebTools),            // 联网搜索（WebSearch/FetchWebPage/SearchAndFetch）
        },
        ["uitest"] = new[]
        {
            typeof(UITesterTools),       // UI 测试员工具
        },
        ["compression"] = new[]
        {
            typeof(CompressionTools),            // 压缩写入工具
            typeof(ContextMaintenanceRequestTools), // 上下文维护请求工具
        },
        ["file-history"] = new[]
        {
            typeof(FileHistoryTools),    // 文件历史工具
        },
        ["memory"] = new[]
        {
            typeof(MemoryTools),         // 记忆工具（CreateLogMemory/CreateMemoryAnchor/DeleteMemoryAnchor/CommitMemory/ListMemories/ReadMemory/UnloadMemory）
        },
        ["grill"] = new[]
        {
            typeof(GrillFlowTools),      // grill 流程工具
        },
        ["context"] = new[]
        {
            typeof(ContextTools),        // CONTEXT 文档工具（WriteContext 等）
        },
        ["skill"] = new[]
        {
            typeof(SkillTools),                    // Skill 工具
            // SkillReflectionTools（CreateSkill 等）为机制必需，由引擎无条件注册（不随版本）
        },
        ["phased-planning"] = new[]
        {
            typeof(PhasedPlanningTools), // 分阶段规划工具
        },
        ["mcp"] = new[]
        {
            typeof(McpTools),            // MCP 连接工具
        },
        ["package"] = new[]
        {
            typeof(PackageTools),        // 工具包管理工具
        },
        // reflection 包：ReflectionTools（含 PromptFragment 窗口工具）为机制必需，由引擎无条件注册（不随版本）
        ["dev-guide"] = new[]
        {
            typeof(ToolDevGuideTools),              // 工具开发指南注入
            typeof(RoleDesignGuideTools),           // Role 设计规范注入
            typeof(DelegationReportDesignGuideTools), // 委托/汇报设计规范注入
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

    // ── ADR 0041：包 → 工具全名静态映射（缓存扫描结果） ──
    // RoleModule.AllowedPackages 展开优先走 ToolPackageRegistry（层1元数据，启动预注册）；
    // 元数据缺失时（测试/无资产环境）回退到本映射，保证内置包工具名可用。
    private static readonly Dictionary<string, IReadOnlyList<string>> s_packageToolNames = new();
    private static readonly object s_packageToolNamesLock = new();

    /// <summary>获取包内全部工具全名（基于 EngineToolCatalog 反射扫描，结果缓存）。包不存在返回空。</summary>
    public static IReadOnlyList<string> GetPackageToolNames(string packageId)
    {
        lock (s_packageToolNamesLock)
        {
            if (s_packageToolNames.TryGetValue(packageId, out var names))
                return names;

            if (!Packages.ContainsKey(packageId))
            {
                s_packageToolNames[packageId] = Array.Empty<string>();
                return s_packageToolNames[packageId];
            }

            var created = ScanAndCreate(packageId);
            var result = created.Select(t => t.Name).ToList().AsReadOnly();
            s_packageToolNames[packageId] = result;
            return result;
        }
    }
}
