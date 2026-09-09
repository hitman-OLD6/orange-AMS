using System.Text.Encodings.Web;
using System.Text.Json;

namespace Orange.Ams.Tools;

/// <summary>
/// 工具包磁盘存储（Q14/G2 定稿）——包持久化于 {WorkspaceRoot}/.ams/packages/{packageId}/：
/// package.json（包元数据 = tool 元数据列表 + 包元数据）+ 每 tool 源文件（.csx / .dll）。
/// 负责：读（损坏容错返回 null）、写（临时文件 + File.Move 原子写）、相对路径解析（防目录穿越）、
/// 启动扫描默认注册包元数据到 ToolPackageRegistry（I4）。
/// workspaceRoot 由 OrangeApp.Initialize 经 Configure 注入（内核不依赖 app 层 Environment）。
/// </summary>
public static class ToolPackageStore
{
    private static string? s_workspaceRoot;

    /// <summary>包根目录名（.ams/packages）。</summary>
    public const string PackagesDirName = "packages";

    /// <summary>manifest 文件名。</summary>
    public const string ManifestFileName = "package.json";

    private static readonly JsonSerializerOptions s_jsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        // 不转义非 ASCII：package.json 写盘输出可读汉字（而非 \uXXXX），方便用户直接阅读/修改
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>注入 workspace 根目录（框架初始化时调用）。</summary>
    public static void Configure(string workspaceRoot)
    {
        s_workspaceRoot = Path.GetFullPath(workspaceRoot);
    }

    /// <summary>当前 workspace 根（未配置时回退 exe 目录，与 Environment.ResolveWorkspaceRoot 回退基一致，路径边界裁定 2026-08-09）。</summary>
    public static string WorkspaceRoot => s_workspaceRoot ?? Path.GetFullPath(AppContext.BaseDirectory);

    /// <summary>包根目录（{workspace}/.ams/packages）。</summary>
    public static string PackagesRoot => Path.Combine(WorkspaceRoot, ".ams", PackagesDirName);

    /// <summary>指定包的目录。</summary>
    public static string GetPackageDir(string packageId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        return Path.Combine(PackagesRoot, packageId);
    }

    /// <summary>指定包的 manifest 文件路径。</summary>
    public static string GetManifestPath(string packageId) => Path.Combine(GetPackageDir(packageId), ManifestFileName);

    /// <summary>包目录是否存在（磁盘上包是否存在）。</summary>
    public static bool Exists(string packageId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        return Directory.Exists(GetPackageDir(packageId));
    }

    /// <summary>
    /// 读取包 manifest。包不存在 / manifest 损坏返回 null（不抛异常）。
    /// </summary>
    public static ToolPackageManifest? Load(string packageId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        var path = GetManifestPath(packageId);
        if (!File.Exists(path))
            return null;
        try
        {
            var json = File.ReadAllText(path);
            var manifest = JsonSerializer.Deserialize<ToolPackageManifest>(json, s_jsonOptions);
            if (manifest is null || string.IsNullOrWhiteSpace(manifest.PackageId))
                return null;
            return manifest;
        }
        catch (JsonException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>写入包 manifest（原子写：临时文件 + File.Move 覆盖）。</summary>
    public static void Save(string packageId, ToolPackageManifest manifest)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        ArgumentNullException.ThrowIfNull(manifest);
        var dir = GetPackageDir(packageId);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, ManifestFileName);
        var json = JsonSerializer.Serialize(manifest, s_jsonOptions);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, json);
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>
    /// 解析相对包目录的源文件路径为绝对路径（防目录穿越：解析后必须位于包目录内，否则抛异常）。
    /// </summary>
    public static string ResolveSourcePath(string packageId, string relativePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        var packageDir = Path.GetFullPath(GetPackageDir(packageId));
        var full = Path.GetFullPath(Path.Combine(packageDir, relativePath));
        var prefix = packageDir.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"源文件路径 '{relativePath}' 越出包目录 '{packageId}'");
        return full;
    }

    /// <summary>扫描包根目录下的全部包 ID（目录名即 packageId）。</summary>
    public static IReadOnlyList<string> ScanPackageIds()
    {
        if (!Directory.Exists(PackagesRoot))
            return Array.Empty<string>();
        return Directory.GetDirectories(PackagesRoot)
            .Select(Path.GetFileName)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Cast<string>()
            .ToList()
            .AsReadOnly();
    }

    /// <summary>
    /// 框架启动默认注册（I4/G2）——扫描 .ams/packages/*/package.json，
    /// 将包元数据注册到 ToolPackageRegistry（层1，仅元数据；执行逻辑由 LoadToolPackage 加载时绑定）。
    /// 损坏 manifest / 标签未注册等非法包：跳过 + 警告（不崩溃）。
    /// N-13：与 ToolBindingService.BindDynamicPackage 的层1 保障职责重叠（两者均幂等）——
    /// 本方法为"启动预注册"（未启用包也注册元数据），BindDynamicPackage 的 RegisterPackage 为"绑定兜底"
    /// （应对启动后新落盘包的场景）；保留双路径，靠 IsPackageRegistered 幂等互不冲突。
    /// </summary>
    public static void ScanAndRegisterAll()
    {
        foreach (var packageId in ScanPackageIds())
        {
            if (ToolPackageRegistry.IsPackageRegistered(packageId))
                continue;
            var manifest = Load(packageId);
            if (manifest is null || manifest.PackageId != packageId)
            {
                System.Diagnostics.Debug.WriteLine($"[ToolPackageStore] 跳过包 '{packageId}'：manifest 缺失或损坏");
                continue;
            }
            try
            {
                var metadata = manifest.Tools.Select(t => t.ToMetadata(packageId)).ToList();
                ToolPackageRegistry.RegisterPackage(packageId, manifest.Tags, metadata);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[ToolPackageStore] 跳过包 '{packageId}' 注册：{ex.GetType().Name}: {ex.Message}");
            }
        }
    }
}
