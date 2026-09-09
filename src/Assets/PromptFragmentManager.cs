using System.Text.Json;

namespace Orange.Ams.Assets;

/// <summary>
/// 提示词片段管理器——连接版本/资产包 prompts/ 目录的 JSON 片段文件。
/// 提供：按片段 ID 取当前生效文本（最新正式版本，草稿优先；使用模式缓存）、写回/草稿/定稿、清空缓存、反思状态元数据。
/// 连接失败/片段缺失 → 回退内置版本兜底片段集（嵌入式资源）并记录警告，不抛异常；仍无 → null（调用方回退定义 JSON 内联）。
/// 框架级管理器，静态单例（P15 裁决，2026-08-04）。
/// </summary>
public sealed class PromptFragmentManager
{
    /// <summary>静态单例（框架级管理器；RoleModule/AssetManager 经此访问）。</summary>
    public static PromptFragmentManager Instance { get; } = new();

    private readonly object _gate = new();

    // fragmentId → 来源注册（所属资产 prompts 目录 + 资产版本 X.Y；每次 Reload 重建，后注册覆盖前）
    private readonly Dictionary<string, FragmentSource> _sources = new();

    // fragmentId → 缓存条目（文件数据 + 加载时来源版本 + 内存草稿）
    private readonly Dictionary<string, FragmentCacheEntry> _cache = new();

    private sealed class FragmentSource
    {
        public required string AssetId { get; init; }
        public required string PromptsDirectory { get; init; }
        public required AssetVersion Version { get; init; }
        public string FilePath(string fragmentId) => Path.Combine(PromptsDirectory, fragmentId + ".json");
    }

    private sealed class FragmentCacheEntry
    {
        public required AssetVersion SourceVersion { get; init; }
        // m-3：缓存条目的来源资产身份（加载时注册的资产）——OnAssetsReloaded 校验来源身份，
        // 避免"卸载包被同 X.Y 覆盖后旧片段仍被使用"。
        public required string SourceAssetId { get; init; }
        // m-2：加载时的文件最后写入时间——OnAssetsReloaded 对仍覆盖的缓存做磁盘变更检测，
        // 同 X.Y 提示词磁盘改动 Reload 后重新读取（而非继续用旧缓存）。
        public DateTime? FileLastWriteUtc { get; set; }
        public PromptFragmentFile? File { get; set; }
        public bool IsBuiltinFallback { get; set; }
        public string? Draft { get; set; }
    }

    private PromptFragmentManager() { }

    // ── 配置 ──

    /// <summary>配置：workspaceRoot（.ams/versions 根）+ 内置版本 ID（兜底片段集）。重置来源与缓存。</summary>
    public void Configure(string workspaceRoot, string builtinVersionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(builtinVersionId);
        lock (_gate)
        {
            _sources.Clear();
            _cache.Clear();
        }
    }

    /// <summary>清空来源注册（Reload 开头重建，避免引用残留）。</summary>
    public void ClearSources()
    {
        lock (_gate)
            _sources.Clear();
    }

    /// <summary>注册资产 prompts 目录声明的片段来源（Reload 预加载；后注册覆盖前，对齐后加载覆盖语义）。</summary>
    public void RegisterAssetPrompts(string assetId, string promptsDirectory, AssetVersion version, IReadOnlyList<string>? fragmentIds)
    {
        if (fragmentIds is not { Count: > 0 })
            return;
        lock (_gate)
        {
            foreach (var id in fragmentIds)
            {
                if (string.IsNullOrWhiteSpace(id))
                    continue;
                _sources[id] = new FragmentSource
                {
                    AssetId = assetId,
                    PromptsDirectory = promptsDirectory,
                    Version = version,
                };
            }
        }
    }

    // ── 使用模式（build 时）──

    /// <summary>
    /// 按片段 ID 取当前生效文本（最新正式版本，草稿存在时优先返回草稿；缓存命中直接返回，否则读文件+缓存）。
    /// 缺失 → 内置版本兜底片段（嵌入式资源）+ 记录警告；仍无 → null（调用方回退定义 JSON 内联 PromptText）。
    /// </summary>
    public string? GetText(string fragmentId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fragmentId);
        lock (_gate)
        {
            var entry = EnsureLoaded(fragmentId);
            if (entry is null)
                return null;
            if (!string.IsNullOrEmpty(entry.Draft))
                return entry.Draft;
            return LatestVersion(entry);
        }
    }

    /// <summary>取片段元数据（ID/当前版本/文件路径/可修改性，供反思状态注入 R9）。</summary>
    public PromptFragmentInfo? GetInfo(string fragmentId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fragmentId);
        lock (_gate)
        {
            var entry = EnsureLoaded(fragmentId);
            if (entry is null)
                return null;
            var versionNumber = LatestVersionNumber(entry);
            var hasSource = _sources.TryGetValue(fragmentId, out var source);
            var filePath = hasSource && File.Exists(source!.FilePath(fragmentId))
                ? source.FilePath(fragmentId)
                : null;
            return new PromptFragmentInfo
            {
                Id = fragmentId,
                Version = versionNumber?.ToString() ?? "0.0.0",
                FilePath = filePath,
                Editable = hasSource,
            };
        }
    }

    // ── 版本号校对（Reload 时，R1g）──

    /// <summary>
    /// 片段来源与本次加载校对：
    /// - m-3：缓存条目来源资产必须仍在本次加载的资产集合中（同 assetId + 版本覆盖规则），
    ///   否则失效——避免"卸载包被同 X.Y 覆盖后旧片段仍被使用"。
    /// - m-2：仍被覆盖的缓存做磁盘变更检测（文件最后写入时间变化 → 失效重读），
    ///   同 X.Y 提示词磁盘改动 Reload 后生效，不再"缓存跟随版本号永不重读"。
    /// 严格模式 SameRelease，非严格 SameMajor（X 相同即保留）。
    /// </summary>
    public void OnAssetsReloaded(bool strictAssetMode, IReadOnlyList<AssetVersion> loadedVersions)
    {
        lock (_gate)
        {
            if (loadedVersions is not { Count: > 0 })
            {
                _cache.Clear();
                return;
            }
            var stale = new List<string>();
            foreach (var (id, entry) in _cache)
            {
                if (!_sources.TryGetValue(id, out var source))
                {
                    // 来源已不存在（资产移除/未注册）→ 失效
                    stale.Add(id);
                    continue;
                }
                var covered = strictAssetMode
                    ? loadedVersions.Any(v => v.SameRelease(entry.SourceVersion))
                    : loadedVersions.Any(v => v.SameMajor(entry.SourceVersion));
                if (!covered || !string.Equals(source.AssetId, entry.SourceAssetId, StringComparison.Ordinal))
                {
                    // m-3：版本不覆盖或来源资产身份不一致 → 失效
                    stale.Add(id);
                    continue;
                }
                // m-2：来源仍在且版本覆盖，但磁盘文件已变更 → 失效重读
                if (entry.FileLastWriteUtc is { } lastWrite && !entry.IsBuiltinFallback)
                {
                    var path = source.FilePath(id);
                    if (File.Exists(path) && File.GetLastWriteTimeUtc(path) != lastWrite)
                    {
                        stale.Add(id);
                    }
                }
            }
            foreach (var id in stale)
                _cache.Remove(id);
        }
    }

    // ── 写回与定稿（R8）──

    /// <summary>创建草稿版本（内存，替换当前内容；GetText 草稿优先返回）。内置兜底片段不可编辑。</summary>
    public void WriteDraft(string fragmentId, string content)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fragmentId);
        ArgumentNullException.ThrowIfNull(content);
        lock (_gate)
        {
            var entry = EnsureLoaded(fragmentId);
            if (entry is null)
            {
                Warn($"写入草稿失败：片段 '{fragmentId}' 不存在（未注册且无兜底）");
                return;
            }
            if (entry.IsBuiltinFallback)
            {
                Warn($"写入草稿失败：片段 '{fragmentId}' 为内置兜底（不可编辑）");
                return;
            }
            entry.Draft = content;
        }
    }

    /// <summary>
    /// 定稿：草稿 → 正式版本链（Z 递增：来源资产 X.Y + 最新 Patch+1），写回版本目录 prompts/ 文件。
    /// 无草稿/无来源/写盘失败返回 false（失败时草稿保留）。
    /// </summary>
    public bool CommitDraft(string fragmentId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fragmentId);
        lock (_gate)
        {
            if (!_cache.TryGetValue(fragmentId, out var entry) || string.IsNullOrEmpty(entry.Draft))
                return false;
            if (!_sources.TryGetValue(fragmentId, out var source))
            {
                Warn($"定稿失败：片段 '{fragmentId}' 无来源目录");
                return false;
            }
            var file = entry.File ?? new PromptFragmentFile { Id = fragmentId };
            var latest = LatestVersionNumber(entry);
            // m-1：新版本号取片段历史最新版本的 X.Y + Patch+1——若片段历史已有更高 X.Y（如资产源 1.0、
            // 历史已定稿 1.2），用资产源 X.Y 会产生"永远不是最新版本"的定稿（内容永不生效）。
            // 无历史时回退资产源 X.Y（首次定稿）。
            var newVersion = latest is { } l
                ? new FragmentVersionNumber(l.Major, l.Minor, l.Patch + 1)
                : new FragmentVersionNumber(source.Version.Major, source.Version.Minor, 1);
            file.Versions.Add(new FragmentVersion { Version = newVersion.ToString(), Content = entry.Draft });

            var filePath = source.FilePath(fragmentId);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
                File.WriteAllText(filePath, JsonSerializer.Serialize(file, DefinitionsJsonOptions.Options));
            }
            catch (Exception ex)
            {
                Warn($"定稿写盘失败：{filePath}：{ex.Message}");
                return false; // 失败：不更新缓存，草稿保留
            }

            entry.File = file;
            entry.Draft = null;
            return true;
        }
    }

    // ── 阅读模式（R5，复用文件窗口机制）──

    /// <summary>片段文件绝对路径（OpenFileWindow 直连阅读；无磁盘来源返回 null）。</summary>
    public string? GetFilePath(string fragmentId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fragmentId);
        lock (_gate)
        {
            if (!_sources.TryGetValue(fragmentId, out var source))
                return null;
            var path = source.FilePath(fragmentId);
            return File.Exists(path) ? path : null;
        }
    }

    // ── 生命周期 ──

    /// <summary>显式清空缓存（下次 build 重载最新版）。</summary>
    public void ClearCache()
    {
        lock (_gate)
            _cache.Clear();
    }

    // ── 内部 ──

    /// <summary>确保片段已加载：来源文件 → 内置兜底（嵌入式资源）。失败返回 null（不抛异常）。</summary>
    private FragmentCacheEntry? EnsureLoaded(string fragmentId)
    {
        if (_cache.TryGetValue(fragmentId, out var cached))
            return cached;

        if (_sources.TryGetValue(fragmentId, out var source))
        {
            var filePath = source.FilePath(fragmentId);
            try
            {
                if (File.Exists(filePath))
                {
                    var file = JsonSerializer.Deserialize<PromptFragmentFile>(
                        File.ReadAllText(filePath), DefinitionsJsonOptions.Options);
                    if (file is not null)
                    {
                        var entry = new FragmentCacheEntry
                        {
                            SourceVersion = source.Version,
                            SourceAssetId = source.AssetId,
                            FileLastWriteUtc = File.GetLastWriteTimeUtc(filePath),
                            File = file,
                            IsBuiltinFallback = false,
                        };
                        _cache[fragmentId] = entry;
                        return entry;
                    }
                }
            }
            catch (Exception ex)
            {
                Warn($"片段 '{fragmentId}' 加载失败：{filePath}：{ex.Message}");
            }
        }

        var builtinText = LoadBuiltinFallback(fragmentId);
        if (builtinText is not null)
        {
            Warn($"片段 '{fragmentId}' 缺失，回退内置版本兜底片段");
            var entry = new FragmentCacheEntry
            {
                SourceVersion = default,
                SourceAssetId = "",
                IsBuiltinFallback = true,
                File = new PromptFragmentFile
                {
                    Id = fragmentId,
                    Versions = { new FragmentVersion { Version = "1.0.0", Content = builtinText } },
                },
            };
            _cache[fragmentId] = entry;
            return entry;
        }
        return null;
    }

    /// <summary>最新正式版本内容（版本号最大者；无有效版本返回 null）。</summary>
    private static string? LatestVersion(FragmentCacheEntry entry)
        => entry.File is not { Versions.Count: > 0 } ? null : LatestVersionNumber(entry) is { } num
            ? entry.File.Versions.FirstOrDefault(v => FragmentVersionNumber.TryParse(v.Version, out var n) && n == num)?.Content
            : null;

    /// <summary>最新正式版本号（按 Major/Minor/Patch 取最大；无有效版本返回 null）。</summary>
    private static FragmentVersionNumber? LatestVersionNumber(FragmentCacheEntry entry)
    {
        if (entry.File is not { Versions.Count: > 0 })
            return null;
        FragmentVersionNumber? best = null;
        foreach (var v in entry.File.Versions)
        {
            if (!FragmentVersionNumber.TryParse(v.Version, out var num))
                continue;
            if (best is null || Compare(num, best.Value) > 0)
                best = num;
        }
        return best;
    }

    private static int Compare(FragmentVersionNumber a, FragmentVersionNumber b)
    {
        var major = a.Major.CompareTo(b.Major);
        if (major != 0) return major;
        var minor = a.Minor.CompareTo(b.Minor);
        return minor != 0 ? minor : a.Patch.CompareTo(b.Patch);
    }

    /// <summary>从内置版本嵌入式资源读片段兜底文本（枚举资源名 + TryResolveBuiltinPath，不依赖逻辑名前缀）。</summary>
    private static string? LoadBuiltinFallback(string fragmentId)
    {
        var assembly = typeof(PromptFragmentManager).Assembly;
        foreach (var resourceName in assembly.GetManifestResourceNames())
        {
            if (!BuiltinVersionProvider.TryResolveBuiltinPath(resourceName, out var relativePath))
                continue;
            var dir = Path.GetDirectoryName(relativePath);
            var fileName = Path.GetFileName(relativePath);
            if (!string.Equals(fileName, fragmentId + ".json", StringComparison.OrdinalIgnoreCase))
                continue;
            if (!string.Equals(Path.GetFileName(dir), "prompts", StringComparison.OrdinalIgnoreCase))
                continue;
            try
            {
                using var stream = assembly.GetManifestResourceStream(resourceName);
                if (stream is null)
                    continue;
                var file = JsonSerializer.Deserialize<PromptFragmentFile>(stream, DefinitionsJsonOptions.Options);
                if (file is not { Versions.Count: > 0 })
                    continue;
                var entry = new FragmentCacheEntry { SourceVersion = default, SourceAssetId = "", IsBuiltinFallback = true, File = file };
                var text = LatestVersion(entry);
                if (text is not null)
                    return text;
            }
            catch
            {
                continue;
            }
        }
        return null;
    }

    private static void Warn(string message) => Console.Error.WriteLine($"[PromptFragmentManager] {message}");
}
