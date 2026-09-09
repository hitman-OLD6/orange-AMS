using System.Text.Json;

namespace Orange.Ams.Assets;

/// <summary>资产管理器初始化选项（OrangeApp 从框架级配置读取后传入）。</summary>
public sealed class AssetManagerOptions
{
    /// <summary>工作区根目录。</summary>
    public string WorkspaceRoot { get; init; } = "";
    /// <summary>激活版本 ID（.ams/versions/ 下目录名）。空 = 未指定（取已安装列表首个）。</summary>
    public string ActiveVersion { get; init; } = "";
    /// <summary>严格资产模式：开启时资产 X.Y 与当前不同即要求重启；关闭时 X 相同即合并加载。</summary>
    public bool StrictAssetMode { get; init; }
    /// <summary>资产包注册表 JSON 路径（相对 workspaceRoot）。默认 ".ams/asset-registry.json"。</summary>
    public string AssetRegistryPath { get; init; } = ".ams/asset-registry.json";
}

/// <summary>
/// 资产管理器——统一管理所有资产（版本 + 资产包）的静态/运行时双注册表。
/// 加载顺序：引擎内置定义 → 激活版本 → 资产包（后加载覆盖同 ID）。
/// </summary>
public sealed class AssetManager
{
    // ── 静态资产注册表（声明集合，随时可变）──
    private readonly Dictionary<string, AssetDescriptor> _versions = new();
    private readonly Dictionary<string, AssetDescriptor> _packages = new();
    private readonly List<string> _packageOrder = new();
    private readonly Dictionary<string, AssetVersion> _lastLoadedVersions = new();
    private string? _activeVersionId;

    // ── 运行时状态 ──
    /// <summary>当前激活版本 ID（null = 未确定）。</summary>
    public string? ActiveVersionId { get; private set; }
    /// <summary>当前生效版本号 X.Y。</summary>
    public AssetVersion? ActiveVersion { get; private set; }
    /// <summary>激活版本入口 Role（UI 新建 agent 用）。</summary>
    public IReadOnlyList<RoleDefinition> EntryRoles { get; private set; } = Array.Empty<RoleDefinition>();
    /// <summary>无已安装版本（首次启动：由引擎生成内置版本落盘后提示重启）。</summary>
    public bool NeedsVersionGeneration { get; private set; }
    /// <summary>版本号冲突需重启。</summary>
    public bool NeedsRestart { get; private set; }
    /// <summary>启用工具包 ID 列表（激活版本 manifest.Tools + 资产包 Tools，保序去重；无版本时为空）。</summary>
    public IReadOnlyList<string> EnabledToolPackages { get; private set; } = Array.Empty<string>();
    /// <summary>提示词片段管理器（部分 4，暴露给 UI/工具；静态单例转发）。</summary>
    public PromptFragmentManager Fragments => PromptFragmentManager.Instance;
    /// <summary>重载完成（UI 刷新）。</summary>
    public event Action? AssetsReloaded;

    private AssetManagerOptions? _options;
    private string _versionsRoot = "";
    private string _packagesRoot = "";
    private string _registryFilePath = "";
    // M-1：Reload 入口锁——防止并发 Reload（AssetsReloaded 订阅者 + Rebind 与 Reload 交错）竞争运行时状态。
    private readonly object _reloadLock = new();

    /// <summary>引擎启动：扫描 versions + 读资产包注册表 → 加载。</summary>
    public void Initialize(AssetManagerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _versionsRoot = Path.Combine(options.WorkspaceRoot, ".ams", "versions");
        _packagesRoot = Path.Combine(options.WorkspaceRoot, ".ams", "packages");
        _registryFilePath = Path.IsPathRooted(options.AssetRegistryPath)
            ? options.AssetRegistryPath
            : Path.Combine(options.WorkspaceRoot, options.AssetRegistryPath);
        _activeVersionId = string.IsNullOrEmpty(options.ActiveVersion) ? null : options.ActiveVersion;
        // 片段管理器配置（部分 4：workspaceRoot + 内置版本 ID 兜底）
        Fragments.Configure(options.WorkspaceRoot, BuiltinVersionProvider.BuiltinVersionId);
        Reload();
    }

    /// <summary>UI 显式触发：重新加载（版本号校对 + 三级校验）。</summary>
    public AssetLoadResult Reload()
    {
        lock (_reloadLock)
        {
            return ReloadCore();
        }
    }

    /// <summary>Reload 实际逻辑（M-1：由 Reload 入口锁串行化）。</summary>
    private AssetLoadResult ReloadCore()
    {
        var result = new AssetLoadResult();
        try
        {
            var opts = _options ?? throw new InvalidOperationException("AssetManager 未初始化");
            NeedsRestart = false;
            result.NeedsRestart = false;
            // N-7：Reload 开头重置 NeedsVersionGeneration——早期失败路径提前返回时不残留上次标志
            NeedsVersionGeneration = false;
            // 重置运行时状态（成功加载后重新设置；失败/冲突分支保持未激活）
            ActiveVersionId = null;
            ActiveVersion = null;
            EntryRoles = Array.Empty<RoleDefinition>();
            // M-6：Reload 开头清空 _packages——避免损坏包旧描述符残留计入 EnabledToolPackages
            _packages.Clear();

            // 1. hook 编译缓存失效（版本变化 → 重新编译，P7b）
            ScriptHookRunner.ClearCache();
            // 1.1 片段来源清空（Reload 重建，P16）
            Fragments.ClearSources();

            // 2. 清空运行时注册表 + 重建引擎内置定义（P7h：先内置，后外部覆盖）
            RoleDefinitionRegistry.ReplaceAll(BuiltInDefinitions.GetAllRoles());
            DelegationTypeRegistry.ReplaceAll(BuiltInDefinitions.GetAllDelegations());
            ReportDefinitionRegistry.ReplaceAll(BuiltInDefinitions.GetAllReports());
            // 引擎机制必需角色（ReflectorRole 等）不随版本分发，ReplaceAll 后重新注册常驻
            BuiltInDefinitions.RegisterEngineEssentialRoles();

            // 3. 扫描 versions → _versions
            result.Issues.AddRange(ScanVersions());

            // 4. 无任何版本 → NeedsVersionGeneration（生成内置版本落盘 + 重启后加载）
            if (_versions.Count == 0)
            {
                NeedsVersionGeneration = true;
                result.Succeeded = true;
                AssetsReloaded?.Invoke();
                return result;
            }
            NeedsVersionGeneration = false;

            // 5. 确定激活版本（配置指定，否则取已安装列表首个）
            var activeDesc = ResolveActiveVersion();
            if (activeDesc is null)
            {
                result.Succeeded = false;
                AssetsReloaded?.Invoke();
                return result;
            }

            // 6. 版本号校对（P7c：首次 = 框架兼容校验；Reload = 与上次加载值对比）
            if (!ValidateAssetVersion(activeDesc, result))
            {
                // 激活版本不兼容/冲突 → 不加载该版本，需重启
                result.NeedsRestart = true;
                NeedsRestart = true;
                result.Succeeded = false;
                AssetsReloaded?.Invoke();
                return result;
            }

            // 7. 读资产包注册表 → _packageOrder；扫描并校验各资产包版本（收集本次有效版本）
            ReadPackageOrder();
            // M-9：注册表损坏记录 Fatal（备份已由 AssetRegistryFile.Load 完成）
            if (_lastRegistryCorruption is not null)
            {
                result.Issues.Add(new AssetIssue(AssetIssueLevel.Fatal,
                    $"资产包注册表损坏：{_lastRegistryCorruption}（已备份，加载按空注册表处理）", "", null));
            }
            var loadedVersions = new List<AssetVersion> { activeDesc.Version };
            var validPackages = new List<AssetDescriptor>();
            foreach (var pkgId in _packageOrder)
            {
                var pkgDesc = ScanPackage(pkgId, result);
                if (pkgDesc is null)
                    continue;
                if (!ValidateAssetVersion(pkgDesc, result))
                {
                    result.NeedsRestart = true;
                    NeedsRestart = true;
                    continue;
                }
                validPackages.Add(pkgDesc);
                loadedVersions.Add(pkgDesc.Version);
            }

            // 7.5 片段版本号校对（R1g）+ 片段来源预加载（片段先于角色，P4 裁决：片段 → 角色 → 委托 → 校验）
            Fragments.OnAssetsReloaded(opts.StrictAssetMode, loadedVersions);
            foreach (var desc in validPackages.Prepend(activeDesc))
                Fragments.RegisterAssetPrompts(desc.Manifest.Id, Path.Combine(desc.RootDirectory, "prompts"), desc.Version, desc.Manifest.Prompts);

            // 8. 逐层装载：激活版本 + 资产包（缓冲，校验在装载完成后统一执行）
            var buffer = new AssetLoadBuffer();
            // M-4：激活版本 LoadAsset 失败（定义 JSON 损坏）→ 中断加载 + 需重启，
            // 避免"仅内置定义但 ActiveVersionId 非空"的自相矛盾状态。
            if (!LoadAsset(activeDesc, buffer, result))
            {
                result.NeedsRestart = true;
                NeedsRestart = true;
                result.Succeeded = false;
                AssetsReloaded?.Invoke();
                return result;
            }
            foreach (var pkgDesc in validPackages)
                LoadAsset(pkgDesc, buffer, result);

            // 9. 三级校验 + 生成最终生效集合（合并内置 + 外部，后加载覆盖）
            ValidateAndApply(buffer, result);

            // 10. 填充运行时注册表（覆盖内置同 ID）
            RoleDefinitionRegistry.ReplaceAll(result.LoadedRoles);
            DelegationTypeRegistry.ReplaceAll(result.LoadedDelegations);
            ReportDefinitionRegistry.ReplaceAll(result.LoadedReports);
            // 引擎机制必需角色（ReflectorRole 等）不随版本分发，ReplaceAll 后重新注册常驻
            BuiltInDefinitions.RegisterEngineEssentialRoles();

            // 11. 运行时状态
            ActiveVersionId = activeDesc.Manifest.Id;
            ActiveVersion = activeDesc.Version;
            EntryRoles = ComputeEntryRoles(activeDesc);
            EnabledToolPackages = CollectEnabledTools(activeDesc);

            AssetsReloaded?.Invoke();
            return result;
        }
        catch (Exception ex)
        {
            result.Succeeded = false;
            result.Issues.Add(new AssetIssue(AssetIssueLevel.Fatal, $"资产重载异常：{ex.Message}", "", null));
            AssetsReloaded?.Invoke();
            return result;
        }
    }

    // ═══════════════════════════════════════════
    //  版本/资产包操作（阶段 6）
    // ═══════════════════════════════════════════

    /// <summary>
    /// 切换激活版本（要求重建 agent——调用方处理）。
    /// M-13：返回 Reload 结果——调用方（UI）可据此判断版本冲突/加载失败，不再盲报切换成功。
    /// </summary>
    public AssetLoadResult ActivateVersion(string versionId)
    {
        if (!_versions.TryGetValue(versionId, out _))
            throw new ArgumentException($"版本 '{versionId}' 未安装");
        _activeVersionId = versionId;
        return Reload();
    }

    /// <summary>热插拔加载（写注册表 + Reload）。包目录须存在（含 manifest.json）。</summary>
    public AssetLoadResult LoadPackage(string packageId)
    {
        if (!File.Exists(Path.Combine(_packagesRoot, packageId, "manifest.json")))
        {
            var err = new AssetLoadResult { Succeeded = false };
            err.Issues.Add(new AssetIssue(AssetIssueLevel.Error, $"资产包 '{packageId}' 不存在（缺少 manifest.json）", packageId, null));
            return err;
        }
        var registry = AssetRegistryFile.Load(_registryFilePath, out var corrupted);
        if (corrupted)
        {
            var err = new AssetLoadResult { Succeeded = false };
            err.Issues.Add(new AssetIssue(AssetIssueLevel.Fatal,
                $"资产包注册表损坏：{_registryFilePath}（已备份，未覆盖）", packageId, null));
            return err;
        }
        registry ??= new AssetRegistryFile();
        if (!registry.Packages.Contains(packageId))
            registry.Packages.Add(packageId);
        registry.Save(_registryFilePath);
        return Reload();
    }

    /// <summary>热插拔卸载（写注册表 + Reload）。</summary>
    public AssetLoadResult UnloadPackage(string packageId)
    {
        var registry = AssetRegistryFile.Load(_registryFilePath, out var corrupted);
        if (corrupted)
        {
            var err = new AssetLoadResult { Succeeded = false };
            err.Issues.Add(new AssetIssue(AssetIssueLevel.Fatal,
                $"资产包注册表损坏：{_registryFilePath}（已备份，未覆盖）", packageId, null));
            return err;
        }
        registry ??= new AssetRegistryFile();
        registry.Packages.RemoveAll(p => p == packageId);
        registry.Save(_registryFilePath);
        return Reload();
    }

    // ═══════════════════════════════════════════
    //  只读查询（部分 5 UI 资产包管理窗口）
    // ═══════════════════════════════════════════

    /// <summary>已安装版本描述列表（.ams/versions/ 扫描结果，UI 版本切换用）。</summary>
    public IReadOnlyList<AssetDescriptor> GetInstalledVersions()
        => _versions.Values.ToList();

    /// <summary>已加载资产包描述列表（按注册表 _packageOrder 保序，UI 顺序调整用）。</summary>
    public IReadOnlyList<AssetDescriptor> GetLoadedPackages()
    {
        var result = new List<AssetDescriptor>();
        foreach (var id in _packageOrder)
        {
            if (_packages.TryGetValue(id, out var desc))
                result.Add(desc);
        }
        return result;
    }

    /// <summary>可加载资产包 ID 列表（.ams/packages/ 下未注册目录名，UI 展示可装载项）。</summary>
    public IReadOnlyList<string> GetAvailablePackages()
    {
        var available = new List<string>();
        if (!Directory.Exists(_packagesRoot))
            return available;
        foreach (var dir in Directory.GetDirectories(_packagesRoot))
        {
            var id = Path.GetFileName(dir);
            if (string.IsNullOrWhiteSpace(id) || _packages.ContainsKey(id))
                continue;
            if (File.Exists(Path.Combine(dir, "manifest.json")))
                available.Add(id);
        }
        return available;
    }

    /// <summary>调整资产包加载顺序（delta = -1 上移 / +1 下移；写注册表 + Reload）。</summary>
    public AssetLoadResult MovePackage(string packageId, int delta)
    {
        if (!_packages.ContainsKey(packageId))
            return new AssetLoadResult { Succeeded = false };
        var index = _packageOrder.IndexOf(packageId);
        var target = index + delta;
        if (index < 0 || target < 0 || target >= _packageOrder.Count)
            return new AssetLoadResult { Succeeded = false };
        _packageOrder.RemoveAt(index);
        _packageOrder.Insert(target, packageId);
        var registry = AssetRegistryFile.Load(_registryFilePath, out var corrupted);
        if (corrupted)
        {
            var err = new AssetLoadResult { Succeeded = false };
            err.Issues.Add(new AssetIssue(AssetIssueLevel.Fatal,
                $"资产包注册表损坏：{_registryFilePath}（已备份，未覆盖）", packageId, null));
            return err;
        }
        registry ??= new AssetRegistryFile();
        registry.Packages = new List<string>(_packageOrder);
        registry.Save(_registryFilePath);
        return Reload();
    }

    // ═══════════════════════════════════════════
    //  内部
    // ═══════════════════════════════════════════

    /// <summary>扫描 .ams/versions/*/manifest.json（不扫描 packages）。损坏 manifest 记录 Fatal 并跳过。</summary>
    private List<AssetIssue> ScanVersions()
    {
        var issues = new List<AssetIssue>();
        _versions.Clear();
        if (!Directory.Exists(_versionsRoot))
            return issues;
        foreach (var dir in Directory.GetDirectories(_versionsRoot))
        {
            var manifestPath = Path.Combine(dir, "manifest.json");
            if (!File.Exists(manifestPath))
                continue;
            try
            {
                var manifest = LoadJson<AssetManifest>(manifestPath);
                if (manifest is null || string.IsNullOrEmpty(manifest.Id))
                {
                    issues.Add(new AssetIssue(AssetIssueLevel.Fatal, $"版本清单损坏：{manifestPath}", Path.GetFileName(dir), null));
                    continue;
                }
                _versions[manifest.Id] = new AssetDescriptor
                {
                    Manifest = manifest,
                    RootDirectory = dir,
                };
            }
            catch (Exception ex)
            {
                issues.Add(new AssetIssue(AssetIssueLevel.Fatal, $"版本清单解析失败：{manifestPath}：{ex.Message}", Path.GetFileName(dir), null));
            }
        }
        return issues;
    }

    /// <summary>按注册表声明的包 ID 读取包描述。包不存在/损坏 → Error 记录并返回 null。</summary>
    private AssetDescriptor? ScanPackage(string packageId, AssetLoadResult result)
    {
        var dir = Path.Combine(_packagesRoot, packageId);
        var manifestPath = Path.Combine(dir, "manifest.json");
        if (!File.Exists(manifestPath))
        {
            result.Issues.Add(new AssetIssue(AssetIssueLevel.Error, $"资产包 '{packageId}' 已声明但目录不存在", packageId, null));
            return null;
        }
        try
        {
            var manifest = LoadJson<AssetManifest>(manifestPath);
            if (manifest is null || string.IsNullOrEmpty(manifest.Id))
            {
                result.Issues.Add(new AssetIssue(AssetIssueLevel.Fatal, $"资产包清单损坏：{manifestPath}", packageId, null));
                return null;
            }
            var desc = new AssetDescriptor { Manifest = manifest, RootDirectory = dir };
            _packages[packageId] = desc;
            return desc;
        }
        catch (Exception ex)
        {
            result.Issues.Add(new AssetIssue(AssetIssueLevel.Fatal, $"资产包清单解析失败：{manifestPath}：{ex.Message}", packageId, null));
            return null;
        }
    }

    /// <summary>读资产包注册表 → _packageOrder（保持顺序 + 去重）。</summary>
    private void ReadPackageOrder()
    {
        _packageOrder.Clear();
        var registry = AssetRegistryFile.Load(_registryFilePath, out var corrupted);
        if (corrupted)
        {
            // M-9 + N-5：注册表损坏不再静默空——记录 Fatal（备份已由 AssetRegistryFile.Load 完成）
            _lastRegistryCorruption = _registryFilePath;
            return;
        }
        _lastRegistryCorruption = null;
        if (registry is null)
            return;
        foreach (var id in registry.Packages)
        {
            if (string.IsNullOrWhiteSpace(id) || _packageOrder.Contains(id))
                continue;
            _packageOrder.Add(id);
        }
    }

    /// <summary>最近一次 Reload 注册表损坏路径（null = 未损坏）。供 Reload 记录 Fatal 问题。</summary>
    private string? _lastRegistryCorruption;

    /// <summary>确定激活版本：配置指定（存在则用），否则取已安装列表首个。</summary>
    private AssetDescriptor? ResolveActiveVersion()
    {
        if (!string.IsNullOrEmpty(_activeVersionId) && _versions.TryGetValue(_activeVersionId, out var configured))
            return configured;
        if (_versions.Count > 0)
        {
            var first = _versions.Values.First();
            _activeVersionId = first.Manifest.Id;
            return first;
        }
        return null;
    }

    /// <summary>
    /// 版本号校对（P7c）：首次加载（无上次值）校验框架兼容（Major == AssetFramework.Version）；
    /// Reload 时与上次加载值对比——严格模式 SameRelease 保留、不同则需重启；非严格 SameMajor 合并、Major 不同需重启。
    /// </summary>
    private bool ValidateAssetVersion(AssetDescriptor desc, AssetLoadResult result)
    {
        if (_lastLoadedVersions.TryGetValue(desc.Manifest.Id, out var previous))
        {
            var opts = _options!;
            if (opts.StrictAssetMode)
            {
                if (!desc.Version.SameRelease(previous))
                {
                    result.Issues.Add(new AssetIssue(AssetIssueLevel.Fatal,
                        $"严格模式下资产 '{desc.Manifest.Id}' 版本 {desc.Version} 与上次 {previous} 不同，需重启", desc.Manifest.Id, null));
                    return false;
                }
            }
            else if (!desc.Version.SameMajor(previous))
            {
                result.Issues.Add(new AssetIssue(AssetIssueLevel.Fatal,
                    $"资产 '{desc.Manifest.Id}' 框架兼容版本 {desc.Version} 与上次 {previous} 不同（Major 不一致），需重启", desc.Manifest.Id, null));
                return false;
            }
        }
        else if (!desc.Version.IsFrameworkCompatible())
        {
            result.Issues.Add(new AssetIssue(AssetIssueLevel.Fatal,
                $"资产 '{desc.Manifest.Id}' 版本 {desc.Version} 与框架不兼容（需 Major == {AssetFramework.Version}）", desc.Manifest.Id, null));
            return false;
        }
        _lastLoadedVersions[desc.Manifest.Id] = desc.Version;
        return true;
    }

    /// <summary>
    /// 逐层装载：角色 → 汇报 → 委托（hook 路径解析 + 片段填充）。
    /// 片段优先（P4 裁决：片段 → 角色 → 委托 → 校验）：PromptFragmentId 非空 → GetText 填充，缺失回退内联。
    /// 定义 JSON 损坏 → Fatal 记录 + 中断该资产（整体不生效：已装载部分丢弃）。
    /// </summary>
    private bool LoadAsset(AssetDescriptor desc, AssetLoadBuffer global, AssetLoadResult result)
    {
        var local = new AssetLoadBuffer();
        var root = desc.RootDirectory;
        // 角色
        foreach (var roleId in desc.Manifest.Roles)
        {
            // m-8：id 未消毒可拼接出资产根外路径（如 "../x"）——非法 id 记 Fatal 中断，不读盘
            if (!IsSafeAssetId(roleId))
            {
                result.Issues.Add(new AssetIssue(AssetIssueLevel.Fatal,
                    $"角色 id 非法：'{roleId}'（仅允许字母数字 _ -），资产 {desc.Manifest.Id}", desc.Manifest.Id, roleId));
                return false;
            }
            var path = Path.Combine(root, "roles", roleId + ".json");
            var role = TryLoad<RoleDefinition>(path, desc, roleId, result);
            if (role is null)
                return false; // Fatal 已记录，中断该资产
            if (string.IsNullOrEmpty(role.RoleId))
                role.RoleId = roleId;
            // N-4：JSON 内 roleId 与 manifest 声明不一致时不再静默——Warning 提示（以 JSON 为准，保持现状行为）
            else if (!string.Equals(role.RoleId, roleId, StringComparison.Ordinal))
            {
                result.Issues.Add(new AssetIssue(AssetIssueLevel.Warning,
                    $"角色定义 JSON 内 RoleId '{role.RoleId}' 与 manifest 声明 '{roleId}' 不一致，已按 JSON 内值加载", desc.Manifest.Id, roleId));
            }
            if (!string.IsNullOrEmpty(role.PromptFragmentId))
                role.PromptText = Fragments.GetText(role.PromptFragmentId) ?? role.PromptText;
            local.Roles.Add(role);
        }
        // 汇报
        foreach (var reportId in desc.Manifest.Reports)
        {
            if (!IsSafeAssetId(reportId))
            {
                result.Issues.Add(new AssetIssue(AssetIssueLevel.Fatal,
                    $"汇报 id 非法：'{reportId}'（仅允许字母数字 _ -），资产 {desc.Manifest.Id}", desc.Manifest.Id, reportId));
                return false;
            }
            var path = Path.Combine(root, "reports", reportId + ".json");
            var report = TryLoad<ReportDefinition>(path, desc, reportId, result);
            if (report is null)
                return false;
            if (string.IsNullOrEmpty(report.TypeId))
                report.TypeId = reportId;
            // N-4：JSON 内 typeId 与 manifest 声明不一致时不再静默——Warning 提示（以 JSON 为准）
            else if (!string.Equals(report.TypeId, reportId, StringComparison.Ordinal))
            {
                result.Issues.Add(new AssetIssue(AssetIssueLevel.Warning,
                    $"汇报定义 JSON 内 TypeId '{report.TypeId}' 与 manifest 声明 '{reportId}' 不一致，已按 JSON 内值加载", desc.Manifest.Id, reportId));
            }
            local.Reports.Add(report);
        }
        // 委托
        foreach (var delId in desc.Manifest.Delegations)
        {
            if (!IsSafeAssetId(delId))
            {
                result.Issues.Add(new AssetIssue(AssetIssueLevel.Fatal,
                    $"委托 id 非法：'{delId}'（仅允许字母数字 _ -），资产 {desc.Manifest.Id}", desc.Manifest.Id, delId));
                return false;
            }
            var path = Path.Combine(root, "delegations", delId + ".json");
            var delegation = TryLoad<DelegationDefinition>(path, desc, delId, result);
            if (delegation is null)
                return false;
            if (string.IsNullOrEmpty(delegation.TypeId))
                delegation.TypeId = delId;
            // N-4：JSON 内 typeId 与 manifest 声明不一致时不再静默——Warning 提示（以 JSON 为准）
            else if (!string.Equals(delegation.TypeId, delId, StringComparison.Ordinal))
            {
                result.Issues.Add(new AssetIssue(AssetIssueLevel.Warning,
                    $"委托定义 JSON 内 TypeId '{delegation.TypeId}' 与 manifest 声明 '{delId}' 不一致，已按 JSON 内值加载", desc.Manifest.Id, delId));
            }
            ResolveHookPaths(delegation, root, desc.Manifest.Id, result);
            ResolveDynamicPromptScript(delegation, root, desc.Manifest.Id, result);
            if (!string.IsNullOrEmpty(delegation.WorkflowPromptFragmentId))
                delegation.WorkflowPrompt = Fragments.GetText(delegation.WorkflowPromptFragmentId) ?? delegation.WorkflowPrompt;
            local.Delegations.Add(delegation);
        }
        // 全部装载成功 → 合并到全局缓冲
        global.Roles.AddRange(local.Roles);
        global.Reports.AddRange(local.Reports);
        global.Delegations.AddRange(local.Delegations);
        return true;
    }

    /// <summary>m-8：资产子项 id 合法性（防路径穿越：仅字母数字 _ -，且不带路径分隔符/点段）。</summary>
    private static bool IsSafeAssetId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return false;
        if (id.IndexOfAny(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }) >= 0)
            return false;
        if (id.Contains("..", StringComparison.Ordinal))
            return false;
        foreach (var ch in id)
        {
            if (char.IsLetterOrDigit(ch) || ch is '_' or '-')
                continue;
            return false;
        }
        return true;
    }

    private static T? TryLoad<T>(string path, AssetDescriptor desc, string itemId, AssetLoadResult result) where T : class
    {
        try
        {
            return LoadJson<T>(path);
        }
        catch (Exception ex)
        {
            result.Succeeded = false;
            result.Issues.Add(new AssetIssue(AssetIssueLevel.Fatal,
                $"定义 JSON 损坏：{path}：{ex.Message}", desc.Manifest.Id, itemId));
            return null;
        }
    }

    /// <summary>hook 脚本相对路径 → 绝对路径（P7a）。缺失 → Warning + 移除该 hook 点。</summary>
    private static void ResolveHookPaths(DelegationDefinition def, string rootDirectory, string assetId, AssetLoadResult result)
    {
        if (def.Hooks is not { Count: > 0 })
            return;
        var resolved = new Dictionary<string, string>();
        // M-2：根目录标准化一次，供包含校验复用
        var rootFull = Path.GetFullPath(rootDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        foreach (var (hookPoint, relPath) in def.Hooks)
        {
            if (string.IsNullOrWhiteSpace(relPath))
                continue;
            var full = Path.GetFullPath(Path.Combine(rootDirectory, relPath));
            if (!IsWithinRoot(full, rootFull))
            {
                result.Issues.Add(new AssetIssue(AssetIssueLevel.Warning,
                    $"hook 脚本 '{hookPoint}' 路径越界资产根目录（已剔除）：{relPath}", assetId, def.TypeId));
                continue;
            }
            if (!File.Exists(full))
            {
                result.Issues.Add(new AssetIssue(AssetIssueLevel.Warning,
                    $"hook 脚本 '{hookPoint}' 缺失：{relPath}", assetId, def.TypeId));
                continue;
            }
            resolved[hookPoint] = full;
        }
        def.Hooks = resolved.Count > 0 ? resolved : null;
    }

    /// <summary>
    /// 动态提示词脚本相对路径 → 绝对路径（与 <see cref="ResolveHookPaths"/> 平行管理，I4）。
    /// 缺失/越界 → Warning + 置 null（hook 脚本读到 null 跳过加载，不报错）。
    /// </summary>
    private static void ResolveDynamicPromptScript(DelegationDefinition def, string rootDirectory, string assetId, AssetLoadResult result)
    {
        var relPath = def.DynamicPromptScript;
        if (string.IsNullOrWhiteSpace(relPath))
            return;
        // M-2：根目录标准化一次，供包含校验复用
        var rootFull = Path.GetFullPath(rootDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var full = Path.GetFullPath(Path.Combine(rootDirectory, relPath));
        if (!IsWithinRoot(full, rootFull))
        {
            result.Issues.Add(new AssetIssue(AssetIssueLevel.Warning,
                $"动态提示词脚本路径越界资产根目录（已置空）：{relPath}", assetId, def.TypeId));
            def.DynamicPromptScript = null;
            return;
        }
        if (!File.Exists(full))
        {
            result.Issues.Add(new AssetIssue(AssetIssueLevel.Warning,
                $"动态提示词脚本缺失（已置空）：{relPath}", assetId, def.TypeId));
            def.DynamicPromptScript = null;
            return;
        }
        def.DynamicPromptScript = full;
    }

    /// <summary>校验绝对路径 full 是否位于 root 之内（M-2：防目录穿越）。</summary>
    private static bool IsWithinRoot(string full, string rootFull)
    {
        if (full.Length < rootFull.Length)
            return false;
        if (!full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
            return false;
        // 路径恰好等于根目录，或紧随其后的字符是目录分隔符（防止 "C:\root2" 误判为 "C:\root" 内）
        return full.Length == rootFull.Length
            || full[rootFull.Length] == Path.DirectorySeparatorChar
            || full[rootFull.Length] == Path.AltDirectorySeparatorChar;
    }

    /// <summary>收集启用工具包 ID（激活版本 manifest.Tools + 各资产包 Tools，保序去重）。</summary>
    private IReadOnlyList<string> CollectEnabledTools(AssetDescriptor activeDesc)
    {
        var enabled = new List<string>();
        AddTools(enabled, activeDesc.Manifest.Tools);
        foreach (var pkgId in _packageOrder)
        {
            if (_packages.TryGetValue(pkgId, out var pkgDesc))
                AddTools(enabled, pkgDesc.Manifest.Tools);
        }
        return enabled;
    }

    private static void AddTools(List<string> list, IReadOnlyList<string>? tools)
    {
        if (tools is null)
            return;
        foreach (var id in tools)
        {
            if (!string.IsNullOrWhiteSpace(id) && !list.Contains(id))
                list.Add(id);
        }
    }

    /// <summary>入口 Role（P7d）：优先 manifest.EntryRoles（显式声明，保序）；未声明/为空回退激活版本内 IsEntryRole=true。</summary>
    private static IReadOnlyList<RoleDefinition> ComputeEntryRoles(AssetDescriptor activeDesc)
    {
        if (activeDesc.Manifest.EntryRoles is { Count: > 0 } entryIds)
        {
            var roles = new List<RoleDefinition>();
            foreach (var id in entryIds)
            {
                if (RoleDefinitionRegistry.Get(id) is { } r)
                    roles.Add(r);
            }
            return roles;
        }
        return RoleDefinitionRegistry.GetAll()
            .Where(r => activeDesc.Manifest.Roles.Contains(r.RoleId) && r.IsEntryRole)
            .ToList();
    }

    /// <summary>定义 JSON 最大字节数（m-5：超大 JSON 阻塞 UI/恶意文件 DoS 防护）。</summary>
    private const long MaxJsonBytes = 5 * 1024 * 1024;

    private static T? LoadJson<T>(string path) where T : class
    {
        var info = new FileInfo(path);
        // m-5：超限直接抛（TryLoad/Scan 会记录 Fatal，不读入内存）
        if (info.Length > MaxJsonBytes)
            throw new InvalidDataException($"JSON 文件超过大小上限（{MaxJsonBytes / 1024 / 1024}MB）：{path}（实际 {info.Length} 字节）");
        var json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<T>(json, DefinitionsJsonOptions.Options);
    }

    /// <summary>装载缓冲（单次 Reload 的中间集合）。</summary>
    private sealed class AssetLoadBuffer
    {
        public List<RoleDefinition> Roles { get; } = new();
        public List<ReportDefinition> Reports { get; } = new();
        public List<DelegationDefinition> Delegations { get; } = new();
    }

    /// <summary>
    /// 三级校验 + 生成最终生效集合：
    /// - Error：委托 BoundRoleId Role 缺失 / ReportDefinitionIds 汇报缺失 / BackendDefinitionId 后端未注册 → 禁用该委托
    /// - Warning：Role 白名单含缺失委托 → 剔除 + 警告
    /// </summary>
    private static void ValidateAndApply(AssetLoadBuffer buffer, AssetLoadResult result)
    {
        var roles = MergeByKey(BuiltInDefinitions.GetAllRoles(), buffer.Roles, r => r.RoleId);
        var reports = MergeByKey(BuiltInDefinitions.GetAllReports(), buffer.Reports, r => r.TypeId);
        var delegations = MergeByKey(BuiltInDefinitions.GetAllDelegations(), buffer.Delegations, d => d.TypeId);

        // 1. 委托依赖校验（角色/汇报/后端注册表含内置 + 外部）
        var validDelegations = new List<DelegationDefinition>();
        foreach (var del in delegations)
        {
            var boundRoleId = FindConfigValue(del.BackendConfigJson, "BoundRoleId");
            if (!string.IsNullOrEmpty(boundRoleId) && roles.All(r => r.RoleId != boundRoleId))
            {
                result.Issues.Add(new AssetIssue(AssetIssueLevel.Error,
                    $"委托 '{del.TypeId}' 的 BoundRoleId '{boundRoleId}' Role 缺失，委托禁用", "", del.TypeId));
                continue;
            }
            // M-7：按后端分型校验——InternalDelegation 校验 TargetRoleId；多阶段后端校验 PhaseRoleIds
            var backendConfig = BackendConfigResolver.Resolve(del.BackendDefinitionId, del.BackendConfigJson);
            switch (backendConfig)
            {
                case InternalDelegationBackendConfig internalConfig
                    when roles.All(r => r.RoleId != internalConfig.TargetRoleId):
                    result.Issues.Add(new AssetIssue(AssetIssueLevel.Error,
                        $"委托 '{del.TypeId}' 的 TargetRoleId '{internalConfig.TargetRoleId}' Role 缺失，委托禁用", "", del.TypeId));
                    continue;
                case PhasedPlanningBackendConfig phaseConfig:
                    var missingPhaseRoles = phaseConfig.PhaseManagement.PhaseRoleIds
                        .Where(pid => roles.All(r => r.RoleId != pid))
                        .ToList();
                    if (missingPhaseRoles.Count > 0)
                    {
                        result.Issues.Add(new AssetIssue(AssetIssueLevel.Error,
                            $"委托 '{del.TypeId}' 的 PhaseRoleIds 含缺失 Role [{string.Join(", ", missingPhaseRoles)}]，委托禁用", "", del.TypeId));
                        continue;
                    }
                    break;
            }
            if (del.ReportDefinitionIds is { Count: > 0 }
                && del.ReportDefinitionIds.Any(rid => reports.All(r => r.TypeId != rid)))
            {
                result.Issues.Add(new AssetIssue(AssetIssueLevel.Error,
                    $"委托 '{del.TypeId}' 引用缺失汇报，委托禁用", "", del.TypeId));
                continue;
            }
            if (BackendDefinitionRegistry.Get(del.BackendDefinitionId) is null)
            {
                result.Issues.Add(new AssetIssue(AssetIssueLevel.Error,
                    $"委托 '{del.TypeId}' 的后端 '{del.BackendDefinitionId}' 未注册，委托禁用", "", del.TypeId));
                continue;
            }
            validDelegations.Add(del);
        }

        // 2. 角色白名单校验（依赖最终有效委托集合）
        var knownDelegations = new HashSet<string>(validDelegations.Select(d => d.TypeId));
        for (var i = 0; i < roles.Count; i++)
        {
            var role = roles[i];
            if (role.AllowedDelegationTypes is not { Count: > 0 })
                continue;
            var removed = role.AllowedDelegationTypes.Where(t => !knownDelegations.Contains(t)).ToList();
            if (removed.Count == 0)
                continue;
            foreach (var typeId in removed)
            {
                result.Issues.Add(new AssetIssue(AssetIssueLevel.Warning,
                    $"Role '{role.RoleId}' 白名单含缺失委托 '{typeId}'，已剔除", "", role.RoleId));
            }
            // M-5：绝不原地修改——内置元素是静态单例（如 AdapterRole.Definition），
            // 修改其属性会持久化破坏共享定义。构造克隆副本 + 新列表再替换列表元素。
            roles[i] = CloneWithAllowedDelegations(role, knownDelegations);
        }

        // 3. 填充结果集合
        result.LoadedRoles.AddRange(roles);
        result.LoadedReports.AddRange(reports);
        result.LoadedDelegations.AddRange(validDelegations);
        result.Succeeded = result.Issues.All(i => i.Level != AssetIssueLevel.Fatal);
    }

    /// <summary>合并内置 + 外部定义（按 key 去重保序，后加载覆盖前）。</summary>
    private static List<T> MergeByKey<T>(IReadOnlyList<T> builtin, IReadOnlyList<T> external, Func<T, string> keySelector)
    {
        var order = new List<string>();
        var map = new Dictionary<string, T>();
        foreach (var item in builtin)
        {
            var key = keySelector(item);
            if (!string.IsNullOrEmpty(key) && !map.ContainsKey(key))
            {
                map[key] = item;
                order.Add(key);
            }
        }
        foreach (var item in external)
        {
            var key = keySelector(item);
            if (string.IsNullOrEmpty(key))
                continue;
            if (!map.ContainsKey(key))
                order.Add(key);
            map[key] = item;
        }
        return order.Select(k => map[k]).ToList();
    }

    /// <summary>从后端配置 JSON 读取字符串字段（大小写不敏感）。M-8：TryGetValue 容错，非字符串值返回 null 而非抛异常。</summary>
    private static string? FindConfigValue(System.Text.Json.Nodes.JsonObject? json, string name)
    {
        if (json is null)
            return null;
        var node = json.FirstOrDefault(kv => string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase)).Value;
        if (node is System.Text.Json.Nodes.JsonValue jsonValue && jsonValue.TryGetValue<string>(out var value))
            return value;
        return null;
    }

    /// <summary>
    /// 克隆角色副本并剔除白名单中缺失的委托（M-5）——不修改共享定义（内置静态单例）。
    /// </summary>
    private static RoleDefinition CloneWithAllowedDelegations(RoleDefinition source, HashSet<string> knownDelegations)
    {
        // 浅克隆后替换引用型属性（RoleDefinition 为 POCO，深拷贝非必需：白名单外其余属性不被校验流程修改）
        var clone = new RoleDefinition
        {
            RoleId = source.RoleId,
            Name = source.Name,
            PromptText = source.PromptText,
            PromptFragmentId = source.PromptFragmentId,
            AllowedToolNames = source.AllowedToolNames,
            AllowedPackages = source.AllowedPackages,
            AllowedTags = source.AllowedTags,
            AdvanceTargetRoleId = source.AdvanceTargetRoleId,
            RoleConfigs = source.RoleConfigs,
            RequiredModalities = source.RequiredModalities,
            Keyword = source.Keyword,
            CachePreferring = source.CachePreferring,
            PhaseConfig = source.PhaseConfig,
            IsEntryRole = source.IsEntryRole,
        };
        clone.AllowedDelegationTypes = source.AllowedDelegationTypes
            .Where(knownDelegations.Contains)
            .ToList();
        return clone;
    }
}
