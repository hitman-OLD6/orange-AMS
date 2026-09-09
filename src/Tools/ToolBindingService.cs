using Orange.Ams.Tools.BuiltIn;

namespace Orange.Ams.Tools;

/// <summary>
/// 工具声明绑定服务——按启用的工具包 ID 列表绑定业务工具执行逻辑，分两类：
/// - 引擎内置包（basis/ams）：从 <see cref="EngineToolCatalog"/> 反射扫描注册（工具代码留引擎程序集）。
/// - 动态工具包（.ams/packages 下含 package.json 的 csx/dll 包）：经 <see cref="ToolPackageService"/> 编译加载，
///   注册执行逻辑到 FrameworkToolRegistry + ToolPackageRegistry 层2 绑定；会话（collectible ALC）由本服务持有（G1-a）。
/// 机制必需工具由引擎无条件注册（不经过本服务）。
/// 绑定后 FrameworkToolRegistry 含启用包工具；未声明包工具不注册执行逻辑（agent 不可用）。
/// </summary>
public static class ToolBindingService
{
    // 动态工具包绑定会话持有（part6 G1-a）：包 ID → 已绑定会话（collectible ALC）。
    // 会话不可被 GC（否则 ALC 回收导致工具执行逻辑失效）；Reload 重绑定时由 UnloadDynamicSessions 释放不再启用的包。
    private static readonly Dictionary<string, PackageLoadSession> s_dynamicSessions = new();
    private static readonly Lock s_lock = new();

    /// <summary>
    /// 项目模式开关（由 OrangeApp.Initialize 在工具绑定前设置）。
    /// false 时跳过工作区文档编辑工具（WorkspaceDocTools）注册——非项目模式不注册。
    /// Rebind 复用同一标志（项目模式变更需重启生效，与工具包启用/版本切换机制一致）。
    /// </summary>
    public static bool ProjectModeEnabled { get; set; }

    /// <summary>
    /// 机制必需工具名集合（惰性扫描 DelegationTools + InternalDelegationTriggerTools + ReflectionTools + SkillReflectionTools，part6 RebindTools 判定用）。
    /// 注意：SkillReflectionTools（skill_CreateSkill 等）为机制必需、由引擎无条件注册，若此处不纳入，Rebind 时会因 Clear + 不重注册而丢失。
    /// </summary>
    private static readonly Lazy<HashSet<string>> s_essentialNames = new(() =>
    {
        var names = new HashSet<string>();
        var scanner = new ToolReflectionScanner(fn => names.Add(fn.Name));
        scanner.ScanType(typeof(DelegationTools));
        scanner.ScanType(typeof(InternalDelegationTriggerTools));
        scanner.ScanType(typeof(ReflectionTools));
        scanner.ScanType(typeof(SkillReflectionTools));
        return names;
    });

    /// <summary>
    /// 绑定指定包 ID 列表的工具执行逻辑到 FrameworkToolRegistry + ToolPackageRegistry（层2）。
    /// 引擎内置包（EngineToolCatalog）→ 反射扫描注册；动态工具包（磁盘 package.json 存在）→ 编译加载注册；
    /// 两者都不匹配 → 记录警告跳过（对齐三级校验 Warning）。返回绑定统计（引擎包数/动态包数/跳过数）。
    /// </summary>
    public static (int Engine, int Dynamic, int Skipped) BindEnabledPackages(
        IEnumerable<string> packageIds, List<string> warnings)
    {
        ArgumentNullException.ThrowIfNull(packageIds);
        ArgumentNullException.ThrowIfNull(warnings);

        int engineCount = 0, dynamicCount = 0, skippedCount = 0;
        foreach (var packageId in packageIds)
        {
            if (string.IsNullOrWhiteSpace(packageId))
            {
                skippedCount++;
                continue;
            }

            if (EngineToolCatalog.Contains(packageId))
            {
                BindEnginePackage(packageId, warnings);
                engineCount++;
                continue;
            }

            // 动态工具包判断：检查 package.json 存在（非目录存在，避免把资产包目录误判为工具包，part6 G3-a）
            var manifest = ToolPackageStore.Load(packageId);
            if (manifest is not null)
            {
                BindDynamicPackage(packageId, manifest, warnings);
                dynamicCount++;
                continue;
            }

            warnings.Add($"工具包 '{packageId}' 未在引擎目录且非磁盘工具包，跳过绑定");
            skippedCount++;
        }
        return (engineCount, dynamicCount, skippedCount);
    }

    /// <summary>
    /// 重绑定入口（OrangeApp.RebindTools 委托，part6 阶段 1）——清空业务工具 → 保留机制必需工具 →
    /// 释放不再启用的动态包会话 → 按启用包重绑。已创建 agent 不受影响（工具池创建时快照）；新 agent 用新绑定。
    /// </summary>
    public static void Rebind(IReadOnlyList<string> enabledPackageIds, List<string> warnings)
    {
        ArgumentNullException.ThrowIfNull(enabledPackageIds);
        ArgumentNullException.ThrowIfNull(warnings);

        // 1. 保留机制必需工具现有实例（层2 绑定继续有效）
        var essential = FrameworkToolRegistry.GetAll()
            .Where(t => IsEssentialToolName(t.Name))
            .ToList();
        FrameworkToolRegistry.Clear();
        foreach (var tool in essential)
            FrameworkToolRegistry.Register(tool);

        // 2. 释放不再启用的动态工具包会话（collectible ALC）
        UnloadDynamicSessions(enabledPackageIds);

        // 3. 按新 EnabledToolPackages 重新绑定（引擎包 + 动态包）
        BindEnabledPackages(enabledPackageIds, warnings);
    }

    /// <summary>判定是否为机制必需工具名（DelegationTools/InternalDelegationTriggerTools 扫描产物）。</summary>
    public static bool IsEssentialToolName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return s_essentialNames.Value.Contains(name);
    }

    /// <summary>卸载不再启用的动态工具包会话（幂等）。keepEnabled 中的包保留（供重绑定时替换）。</summary>
    public static void UnloadDynamicSessions(IEnumerable<string> keepEnabled)
    {
        var keep = new HashSet<string>(keepEnabled ?? Enumerable.Empty<string>(), StringComparer.Ordinal);
        lock (s_lock)
        {
            var stale = s_dynamicSessions.Keys.Where(id => !keep.Contains(id)).ToList();
            foreach (var id in stale)
            {
                if (s_dynamicSessions.Remove(id, out var session))
                {
                    // M-10：同时清理层2 绑定（IsExecutable 不再对已移除包误报 true）
                    foreach (var fullName in ToolPackageRegistry.GetPackageToolNames(id))
                        ToolPackageRegistry.UnbindExecutable(fullName);
                    session.Unload();
                }
            }
        }
    }

    // ── 内部 ──

    private static void BindEnginePackage(string packageId, List<string> warnings)
    {
        // 项目模式关闭时：过滤工作区文档编辑工具类（非项目模式不注册）
        IReadOnlyList<Type>? classes = null;
        if (!ProjectModeEnabled && EngineToolCatalog.GetClasses(packageId).Contains(typeof(WorkspaceDocTools)))
            classes = EngineToolCatalog.GetClasses(packageId).Where(t => t != typeof(WorkspaceDocTools)).ToList();

        var tools = EngineToolCatalog.ScanAndCreate(packageId, classes);
        FrameworkToolRegistry.RegisterRange(tools);
        foreach (var tool in tools)
        {
            if (ToolPackageRegistry.GetToolMetadata(tool.Name) is null)
            {
                warnings.Add($"工具 '{tool.Name}' 元数据未注册，跳过层2绑定");
                continue;
            }
            ToolPackageRegistry.BindExecutable(tool.Name, tool);
        }
    }

    private static void BindDynamicPackage(string packageId, ToolPackageManifest manifest, List<string> warnings)
    {
        // 层1 元数据保障（part6 G4-a）：包未注册 → 按磁盘 manifest 注册（避免 BindExecutable 抛"包未注册"）
        lock (s_lock)
        {
            if (!ToolPackageRegistry.IsPackageRegistered(packageId))
            {
                var metadata = manifest.Tools.Select(t => t.ToMetadata(packageId)).ToList();
                ToolPackageRegistry.RegisterPackage(packageId, manifest.Tags, metadata);
            }
        }

        // M-11：仍启用的包复用旧会话（Rebind 场景）——不重新编译、不卸载旧 ALC。
        // 否则 Rebind 对仍在启用包也 old.Unload()，已创建 agent 工具池快照引用旧 ALC 的 ToolFunction → TypeLoadException。
        // 因 Rebind 已 Clear FrameworkToolRegistry，这里需将旧会话工具重新注册到框架注册表 + 层2（同一 ToolFunction 实例）。
        lock (s_lock)
        {
            if (s_dynamicSessions.TryGetValue(packageId, out var existing))
            {
                FrameworkToolRegistry.RegisterRange(existing.Tools);
                foreach (var tool in existing.Tools)
                    ToolPackageRegistry.BindExecutable(tool.Name, tool);
                return;
            }
        }

        // 编译加载（事务第一段）
        var session = ToolPackageService.LoadPackage(packageId, out var errors);
        if (session is null)
        {
            warnings.Add($"动态工具包 '{packageId}' 加载失败：{string.Join("; ", errors)}");
            return;
        }

        // 注册执行逻辑到 FrameworkToolRegistry + 层2 绑定；失败 → 卸载会话并警告
        try
        {
            FrameworkToolRegistry.RegisterRange(session.Tools);
            foreach (var tool in session.Tools)
                ToolPackageRegistry.BindExecutable(tool.Name, tool);
        }
        catch (Exception ex)
        {
            session.Unload();
            warnings.Add($"动态工具包 '{packageId}' 绑定失败：{ex.GetType().Name}: {ex.Message}");
            return;
        }

        // 持有会话（G1-a）：替换旧会话（重绑定时旧包工具已被 Clear，旧会话需释放 ALC）
        lock (s_lock)
        {
            if (s_dynamicSessions.Remove(packageId, out var old))
                old.Unload();
            s_dynamicSessions[packageId] = session;
        }
    }
}
