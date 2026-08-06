using System.Text.RegularExpressions;

namespace Orange.Ams.Skills;

/// <summary>
/// Skill 轮询扫描器——后台定时扫描三层 Skill 目录，增量更新 SkillRegistry。
/// 跨平台稳定（不依赖 FileSystemWatcher）。
/// </summary>
public sealed class SkillScanner
{
    private readonly string[] _searchPaths;
    private readonly TimeSpan _interval;
    private readonly CancellationTokenSource _cts = new();
    private Task? _scanTask;
    private readonly HashSet<string> _knownFiles = new();

    /// <summary>
    /// 构造扫描器。
    /// </summary>
    /// <param name="workspaceRoot">工作空间根目录。</param>
    /// <param name="interval">扫描间隔（默认 30 秒）。</param>
    public SkillScanner(string workspaceRoot, TimeSpan? interval = null)
    {
        _interval = interval ?? TimeSpan.FromSeconds(30);

        _searchPaths = new[]
        {
            // 1. 工作空间（最高优先级）
            Path.Combine(workspaceRoot, ".ams", "skills"),
            // 2. 用户目录
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ams", "skills"),
            // 3. 内置（最低优先级）
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bundled", "skills")
        };
    }

    /// <summary>启动后台扫描。</summary>
    public void Start()
    {
        if (_scanTask is not null) return;
        _scanTask = ScanLoopAsync(_cts.Token);
    }

    /// <summary>停止扫描。</summary>
    public void Stop()
    {
        _cts.Cancel();
    }

    private async Task ScanLoopAsync(CancellationToken ct)
    {
        // 首次立即扫描
        await ScanAsync().ConfigureAwait(false);

        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(_interval, ct).ConfigureAwait(false);
                await ScanAsync().ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>执行一次全量扫描，增量更新注册表。</summary>
    public async Task ScanAsync()
    {
        var discovered = new Dictionary<string, string>(); // skillId -> filePath
        var priorityMap = new Dictionary<string, int>(); // skillId -> priority (lower = higher)

        // 从低优先级到高优先级遍历
        for (int i = _searchPaths.Length - 1; i >= 0; i--)
        {
            var dir = _searchPaths[i];
            if (!Directory.Exists(dir)) continue;

            // 每层：根平铺 md（文件名 = skillId）+ 递归 SKILL.md（目录相对路径 = skillId），高优先级覆盖低优先级
            foreach (var kv in CollectLayerSkills(dir))
            {
                discovered[kv.Key] = kv.Value;
                priorityMap[kv.Key] = i;
            }
        }

        // 注销已删除的 Skill
        var currentIds = new HashSet<string>(SkillRegistry.GetBySource(SkillSource.File).Select(s => s.SkillId));
        foreach (var id in currentIds)
        {
            if (!discovered.ContainsKey(id))
            {
                SkillRegistry.Unregister(id);
                _knownFiles.Remove(id);
            }
        }

        // 新增或更新
        foreach (var kv in discovered)
        {
            var skillId = kv.Key;
            var filePath = kv.Value;

            var existing = SkillRegistry.Get(skillId) as FileSkillEntry;
            if (existing is not null && existing.FilePath == filePath)
                continue; // 未变更

            try
            {
                var content = await File.ReadAllTextAsync(filePath).ConfigureAwait(false);
                var (name, description) = ParseFrontMatter(content);

                var entry = new FileSkillEntry(skillId, name, description, filePath)
                {
                    // 缓存去 front matter 后的全文（静态模式复活 + 委托注入共用）
                    Content = StripFrontMatter(content)
                };
                SkillRegistry.Register(entry);
                _knownFiles.Add(skillId);
            }
            catch
            {
                // 跳过无法解析的文件
            }
        }
    }

    /// <summary>
    /// 收集单层 skills 目录的 skill 条目（skillId -> filePath）：
    /// 1. 根目录平铺 `*.md` → skillId = 文件名（不含扩展名，兼容旧平铺结构）；
    /// 2. 递归检测 `SKILL.md` → skillId = 所在目录相对该层根的相对路径（统一 `/` 分隔符），
    ///    与本层平铺条目撞名时追加 `/SKILL` 段（完整相对路径，保证唯一）。
    /// 文件夹内除 SKILL.md 外的其他文件不注册为 skill。
    /// </summary>
    private static Dictionary<string, string> CollectLayerSkills(string root)
    {
        var layer = new Dictionary<string, string>(StringComparer.Ordinal);

        // 阶段 1：根目录平铺 md（不递归）
        foreach (var file in Directory.GetFiles(root, "*.md", SearchOption.TopDirectoryOnly))
        {
            layer[Path.GetFileNameWithoutExtension(file)] = file;
        }

        // 阶段 2：递归检测 SKILL.md（文件夹形态，无限递归）
        foreach (var file in Directory.GetFiles(root, "SKILL.md", SearchOption.AllDirectories))
        {
            var dir = Path.GetDirectoryName(file);
            if (dir is null) continue;

            var rel = Path.GetRelativePath(root, dir).Replace('\\', '/');
            if (rel is "." or "")
                continue; // 根目录自身的 SKILL.md 已由阶段 1 覆盖

            var skillId = rel;
            if (layer.ContainsKey(skillId))
                skillId = rel + "/SKILL"; // 与本层平铺撞名 → 完整相对路径（含 SKILL 段）
            layer[skillId] = file;
        }

        return layer;
    }

    /// <summary>
    /// 解析 Markdown 文件的 YAML front matter（name + description）。
    /// 格式：顶部 --- ... --- 块。
    /// </summary>
    private static (string name, string description) ParseFrontMatter(string content)
    {
        var name = "";
        var description = "";

        var match = Regex.Match(content, @"^---\s*\n(.*?)\n---", RegexOptions.Singleline);
        if (match.Success)
        {
            var yaml = match.Groups[1].Value;
            var nameMatch = Regex.Match(yaml, @"^name:\s*(.+)$", RegexOptions.Multiline);
            if (nameMatch.Success) name = nameMatch.Groups[1].Value.Trim();

            var descMatch = Regex.Match(yaml, @"^description:\s*(.+)$", RegexOptions.Multiline);
            if (descMatch.Success) description = descMatch.Groups[1].Value.Trim();
        }

        // 回退：用文件名
        if (string.IsNullOrEmpty(name)) name = "";

        return (name, description);
    }

    /// <summary>去掉顶部 YAML front matter，返回纯正文。</summary>
    private static string StripFrontMatter(string content)
    {
        var match = Regex.Match(content, @"^---\s*\n.*?\n---\s*\n?", RegexOptions.Singleline);
        return match.Success ? content[match.Length..] : content;
    }
}
