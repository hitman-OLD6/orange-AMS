namespace Orange.Ams.Tools;

/// <summary>
/// 工具包注册表（层1 元数据注册）——框架级静态注册表，独立于 FrameworkToolRegistry。
/// 存包元数据（含标签）+ 工具元数据 + 绑定状态（I4=a：纯元数据 + 绑定状态层，不作为 IToolProvider）。
/// 两段式：RegisterPackage（注册包+工具元数据，工具不可用）→ BindExecutable（绑定执行逻辑，工具可用）。
/// 执行逻辑仍由现有载体持有（内置 → FrameworkToolRegistry，动态 → DynamicToolModule），载体注册由各路径负责。
/// </summary>
public static class ToolPackageRegistry
{
    /// <summary>包信息（内部）：包元数据 + 工具元数据 + 绑定状态。</summary>
    private sealed class PackageInfo
    {
        public string PackageId { get; init; } = "";
        public IReadOnlySet<string> Tags { get; init; } = new HashSet<string>();
        public Dictionary<string, ToolMetadata> Metadata { get; } = new();      // fullName -> metadata
        public Dictionary<string, ToolFunction> Executables { get; } = new();   // fullName -> ToolFunction（绑定后）
    }

    private static readonly Dictionary<string, PackageInfo> s_packages = new();
    private static readonly Lock s_lock = new();

    // ===== 层1：包注册（元数据）=====

    /// <summary>
    /// 注册工具包（层1）——注册包元数据（含标签）+ 全部工具元数据。此后工具仅"已注册元数据"（不可用），
    /// 经 BindExecutable 绑定执行逻辑后可用。
    /// </summary>
    /// <param name="packageId">包名（禁止含 '_'——下划线为工具全名分隔符）。</param>
    /// <param name="tags">包级标签（须已在 FrameworkTagRegistry 注册，未注册抛异常）。</param>
    /// <param name="tools">包内工具元数据（ToolId 须唯一，Package 须与 packageId 一致）。</param>
    public static void RegisterPackage(string packageId, IEnumerable<string> tags, IEnumerable<ToolMetadata> tools)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        if (packageId.Contains('_'))
            throw new ArgumentException($"包名不能包含 '_'（分隔符）：{packageId}", nameof(packageId));

        var tagSet = new HashSet<string>(tags ?? throw new ArgumentNullException(nameof(tags)));
        // 外部包标签校验：不在框架限定标签表内 → 拒绝注册包（I5）
        foreach (var tag in tagSet)
        {
            if (!FrameworkTagRegistry.IsValidTag(tag))
                throw new InvalidOperationException(
                    $"包 '{packageId}' 声明了未注册标签 '{tag}'：请先 FrameworkTagRegistry.RegisterTag(\"{tag}\")");
        }

        lock (s_lock)
        {
            if (s_packages.ContainsKey(packageId))
                throw new InvalidOperationException($"工具包 '{packageId}' 已注册");

            var info = new PackageInfo { PackageId = packageId, Tags = tagSet };
            foreach (var metadata in tools ?? throw new ArgumentNullException(nameof(tools)))
            {
                if (metadata.Package != packageId)
                    throw new InvalidOperationException(
                        $"工具 '{metadata.FullName}' 的包 '{metadata.Package}' 与注册包 '{packageId}' 不一致");
                if (info.Metadata.ContainsKey(metadata.FullName))
                    throw new InvalidOperationException($"工具 '{metadata.FullName}' 在包 '{packageId}' 中重复注册元数据");
                info.Metadata[metadata.FullName] = metadata;
            }
            s_packages[packageId] = info;
        }
    }

    /// <summary>
    /// 替换工具包（磁盘为准，I6-a）——以最新元数据整体替换包（含标签），并清理旧绑定状态。
    /// 包不存在时等价于 RegisterPackage。供 LoadToolPackage 重载时同步 ToolPackageRegistry 与磁盘 manifest。
    /// </summary>
    /// <param name="packageId">包名（禁止含 '_'——下划线为工具全名分隔符）。</param>
    /// <param name="tags">包级标签（须已在 FrameworkTagRegistry 注册，未注册抛异常）。</param>
    /// <param name="tools">包内工具元数据（ToolId 须唯一，Package 须与 packageId 一致）。</param>
    public static void ReplacePackage(string packageId, IEnumerable<string> tags, IEnumerable<ToolMetadata> tools)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        if (packageId.Contains('_'))
            throw new ArgumentException($"包名不能包含 '_'（分隔符）：{packageId}", nameof(packageId));

        var tagSet = new HashSet<string>(tags ?? throw new ArgumentNullException(nameof(tags)));
        foreach (var tag in tagSet)
        {
            if (!FrameworkTagRegistry.IsValidTag(tag))
                throw new InvalidOperationException(
                    $"包 '{packageId}' 声明了未注册标签 '{tag}'：请先 FrameworkTagRegistry.RegisterTag(\"{tag}\")");
        }

        lock (s_lock)
        {
            var info = new PackageInfo { PackageId = packageId, Tags = tagSet };
            foreach (var metadata in tools ?? throw new ArgumentNullException(nameof(tools)))
            {
                if (metadata.Package != packageId)
                    throw new InvalidOperationException(
                        $"工具 '{metadata.FullName}' 的包 '{metadata.Package}' 与注册包 '{packageId}' 不一致");
                if (info.Metadata.ContainsKey(metadata.FullName))
                    throw new InvalidOperationException($"工具 '{metadata.FullName}' 在包 '{packageId}' 中重复注册元数据");
                info.Metadata[metadata.FullName] = metadata;
            }
            // 覆盖旧包（重建 PackageInfo 丢弃旧 Executables = 清理旧绑定）
            s_packages[packageId] = info;
        }
    }

    /// <summary>
    /// 向已注册的包追加单个工具元数据（CreateTool 用，I5-b 定稿）。包未注册 / 全名重复抛异常。
    /// </summary>
    public static void AddToolToPackage(string packageId, ToolMetadata metadata)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        ArgumentNullException.ThrowIfNull(metadata);
        lock (s_lock)
        {
            if (!s_packages.TryGetValue(packageId, out var info))
                throw new InvalidOperationException($"工具包 '{packageId}' 未注册，无法追加工具 '{metadata.FullName}'");
            if (metadata.Package != packageId)
                throw new InvalidOperationException(
                    $"工具 '{metadata.FullName}' 的包 '{metadata.Package}' 与注册包 '{packageId}' 不一致");
            if (info.Metadata.ContainsKey(metadata.FullName))
                throw new InvalidOperationException($"工具 '{metadata.FullName}' 已在包 '{packageId}' 中注册");
            info.Metadata[metadata.FullName] = metadata;
        }
    }

    /// <summary>注销工具包（含元数据与绑定状态，幂等）。</summary>
    public static bool UnregisterPackage(string packageId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        lock (s_lock)
        {
            return s_packages.Remove(packageId);
        }
    }

    // ===== 层2：绑定执行逻辑 =====

    /// <summary>
    /// 绑定执行逻辑（层2）——元数据已注册的工具变为可用。
    /// 校验 ToolFunction.Name == fullName 且元数据已注册。载体注册（FrameworkToolRegistry / DynamicToolModule）由各路径负责。
    /// </summary>
    public static void BindExecutable(string fullName, ToolFunction function)
    {
        ArgumentNullException.ThrowIfNull(function);
        if (function.Name != fullName)
            throw new InvalidOperationException(
                $"绑定全名不匹配：BindExecutable('{fullName}') 但 ToolFunction.Name='{function.Name}'");

        lock (s_lock)
        {
            var packageId = function.Package;
            if (!s_packages.TryGetValue(packageId, out var info))
                throw new InvalidOperationException($"工具包 '{packageId}' 未注册，无法绑定工具 '{fullName}'");
            if (!info.Metadata.ContainsKey(fullName))
                throw new InvalidOperationException($"工具元数据未注册：'{fullName}'（先 RegisterPackage）");
            info.Executables[fullName] = function;
        }
    }

    /// <summary>解除绑定（幂等）。</summary>
    public static bool UnbindExecutable(string fullName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fullName);
        lock (s_lock)
        {
            foreach (var info in s_packages.Values)
            {
                if (info.Executables.Remove(fullName))
                    return true;
            }
            return false;
        }
    }

    // ===== 查询 =====

    /// <summary>包是否已注册（层1）。</summary>
    public static bool IsPackageRegistered(string packageId)
    {
        lock (s_lock)
        {
            return s_packages.ContainsKey(packageId);
        }
    }

    /// <summary>获取包标签集合；包未注册返回 null。</summary>
    public static IReadOnlySet<string>? GetPackageTags(string packageId)
    {
        lock (s_lock)
        {
            return s_packages.TryGetValue(packageId, out var info) ? info.Tags : null;
        }
    }

    /// <summary>获取工具元数据；未注册返回 null。</summary>
    public static ToolMetadata? GetToolMetadata(string fullName)
    {
        lock (s_lock)
        {
            var sep = fullName.IndexOf('_');
            if (sep <= 0)
                return null;
            var packageId = fullName[..sep];
            if (!s_packages.TryGetValue(packageId, out var info))
                return null;
            return info.Metadata.TryGetValue(fullName, out var metadata) ? metadata : null;
        }
    }

    /// <summary>工具执行逻辑是否已绑定（可用）。元数据未注册返回 false。</summary>
    public static bool IsExecutable(string fullName)
    {
        lock (s_lock)
        {
            var sep = fullName.IndexOf('_');
            if (sep <= 0)
                return false;
            var packageId = fullName[..sep];
            if (!s_packages.TryGetValue(packageId, out var info))
                return false;
            return info.Executables.ContainsKey(fullName);
        }
    }

    /// <summary>获取包内全部工具元数据；包未注册返回空列表。</summary>
    public static IReadOnlyList<ToolMetadata> GetPackageTools(string packageId)
    {
        lock (s_lock)
        {
            if (!s_packages.TryGetValue(packageId, out var info))
                return Array.Empty<ToolMetadata>();
            return info.Metadata.Values.ToList().AsReadOnly();
        }
    }

    /// <summary>获取包内全部工具全名；包未注册返回空列表。</summary>
    public static IReadOnlyList<string> GetPackageToolNames(string packageId)
    {
        lock (s_lock)
        {
            if (!s_packages.TryGetValue(packageId, out var info))
                return Array.Empty<string>();
            return info.Metadata.Keys.ToList().AsReadOnly();
        }
    }

    /// <summary>按标签查包（含标签的包集合）；无匹配返回空列表。</summary>
    public static IReadOnlyList<string> GetPackagesByTag(string tag)
    {
        lock (s_lock)
        {
            return s_packages.Values
                .Where(p => p.Tags.Contains(tag))
                .Select(p => p.PackageId)
                .ToList()
                .AsReadOnly();
        }
    }

    /// <summary>全部已注册包名快照。</summary>
    public static IReadOnlyList<string> GetAllPackageIds()
    {
        lock (s_lock)
        {
            return s_packages.Keys.ToList().AsReadOnly();
        }
    }

    /// <summary>清空注册表（测试隔离用）。</summary>
    public static void Clear()
    {
        lock (s_lock)
        {
            s_packages.Clear();
        }
    }
}
