using System.Runtime.InteropServices;
using System.Text;
using System.Xml.Linq;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Orange.Ams.Tools.BuiltIn;

/// <summary>NuGet 包引用（PackageReference）。</summary>
public readonly record struct LintPackageReference(string Name, string Version);

/// <summary>
/// linter 编译级检查的项目上下文解析：csproj 发现与解析、编译单元枚举、引用集构建、global using 注入。
/// 目标：让编译级检查的编译选项与引用集对齐被检查项目的真实状态，消除"找不到类型/命名空间"误报。
/// </summary>
public static class LintProjectContext
{
    /// <summary>SDK <c>ImplicitUsings=enable</c> 的默认 global using 集（Microsoft.NET.Sdk，net6.0+）。</summary>
    private static readonly string[] DefaultImplicitUsings =
    {
        "System",
        "System.Collections.Generic",
        "System.IO",
        "System.Linq",
        "System.Net.Http",
        "System.Threading",
        "System.Threading.Tasks",
    };

    private static readonly Dictionary<string, string?> s_csprojCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object s_cacheLock = new();

    /// <summary>NuGet 全局缓存根目录（NUGET_PACKAGES 环境变量或默认 ~/.nuget/packages）。</summary>
    private static string NuGetRoot
    {
        get
        {
            var env = Environment.GetEnvironmentVariable("NUGET_PACKAGES");
            if (!string.IsNullOrWhiteSpace(env))
                return env;
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(profile, ".nuget", "packages");
        }
    }

    // ── csproj 发现 ──────────────────────────────────────────

    /// <summary>从文件向上查找最近的 .csproj。找不到返回 null。结果按目录缓存。</summary>
    public static string? FindProjectFile(string filePath)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(filePath));
        var searched = new List<string>();
        var cur = dir;
        while (cur is not null)
        {
            lock (s_cacheLock)
            {
                if (s_csprojCache.TryGetValue(cur, out var cached))
                {
                    foreach (var d in searched)
                        s_csprojCache[d] = cached;
                    return cached;
                }
            }
            searched.Add(cur);
            if (Directory.Exists(cur))
            {
                string? csproj = null;
                try { csproj = Directory.GetFiles(cur, "*.csproj").FirstOrDefault(); }
                catch { /* 权限等异常忽略 */ }
                if (csproj is not null)
                {
                    var full = Path.GetFullPath(csproj);
                    lock (s_cacheLock)
                    {
                        foreach (var d in searched)
                            s_csprojCache[d] = full;
                    }
                    return full;
                }
            }
            cur = Path.GetDirectoryName(cur);
        }
        lock (s_cacheLock)
        {
            foreach (var d in searched)
                s_csprojCache[d] = null;
        }
        return null;
    }

    // ── csproj 解析 ──────────────────────────────────────────

    /// <summary>解析 csproj，提取编译所需元数据。解析失败返回保守默认值（ImplicitUsings/Nullable 均按 enable）。</summary>
    public static LintProjectInfo ParseProject(string csprojPath)
    {
        var fullPath = Path.GetFullPath(csprojPath);
        var fallbackAsm = Path.GetFileNameWithoutExtension(fullPath);
        XDocument doc;
        try
        {
            doc = XDocument.Load(fullPath);
        }
        catch
        {
            return new LintProjectInfo(fullPath, "net10.0", fallbackAsm, true, true,
                Array.Empty<LintPackageReference>(), Array.Empty<string>(), Array.Empty<string>());
        }

        var tfm = doc.Descendants("TargetFramework").FirstOrDefault()?.Value?.Trim();
        var asm = doc.Descendants("AssemblyName").FirstOrDefault()?.Value?.Trim();
        var implicitUsings = doc.Descendants("ImplicitUsings").FirstOrDefault()?.Value?.Trim();
        var nullable = doc.Descendants("Nullable").FirstOrDefault()?.Value?.Trim();

        var packages = doc.Descendants("PackageReference")
            .Select(e => new LintPackageReference(
                e.Attribute("Include")?.Value ?? "",
                e.Attribute("Version")?.Value ?? "*"))
            .Where(p => !string.IsNullOrEmpty(p.Name))
            .ToList();

        var projDir = Path.GetDirectoryName(fullPath)!;
        var projRefs = doc.Descendants("ProjectReference")
            .Select(e => e.Attribute("Include")?.Value)
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Select(v => Path.GetFullPath(Path.Combine(projDir, v!)))
            .ToList();

        var usings = doc.Descendants("Using")
            .Select(e => e.Attribute("Include")?.Value)
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Select(v => v!.Trim())
            .ToList();

        return new LintProjectInfo(
            fullPath,
            string.IsNullOrWhiteSpace(tfm) ? "net10.0" : tfm,
            string.IsNullOrWhiteSpace(asm) ? fallbackAsm : asm,
            !string.Equals(implicitUsings, "disable", StringComparison.OrdinalIgnoreCase),
            string.Equals(nullable, "enable", StringComparison.OrdinalIgnoreCase),
            packages, projRefs, usings);
    }

    // ── 编译单元枚举 ─────────────────────────────────────────

    /// <summary>
    /// 枚举项目编译单元：csproj 目录下全部 .cs（排除 bin/obj），且仅包含"向上查找最近 csproj == 本项目"的文件，
    /// 从而天然排除嵌套子项目目录（等价于 SDK 项目常见的 <c>Compile Remove</c> 排除子项目）。
    /// </summary>
    public static List<string> EnumerateSources(string csprojPath)
    {
        var full = Path.GetFullPath(csprojPath);
        var root = Path.GetDirectoryName(full)!;
        var result = new List<string>();
        foreach (var f in SafeEnumerateCs(root))
        {
            var owner = FindProjectFile(f);
            if (owner is not null && Path.GetFullPath(owner) == full)
                result.Add(f);
        }
        return result;
    }

    private static IEnumerable<string> SafeEnumerateCs(string root)
    {
        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            IEnumerable<string> files;
            try { files = Directory.GetFiles(dir, "*.cs"); }
            catch { continue; }
            foreach (var f in files)
                yield return f;
            IEnumerable<string> subs;
            try { subs = Directory.GetDirectories(dir); }
            catch { continue; }
            foreach (var s in subs)
            {
                var name = Path.GetFileName(s);
                if (name is "bin" or "obj")
                    continue;
                stack.Push(s);
            }
        }
    }

    // ── global using 注入 ────────────────────────────────────

    /// <summary>构建 global using 语法树（SDK 默认集 + csproj <c>&lt;Using Include&gt;</c>）。无可注入内容返回 null。</summary>
    public static SyntaxTree? BuildGlobalUsingTree(LintProjectInfo project)
    {
        if (!project.ImplicitUsings && project.UsingIncludes.Count == 0)
            return null;

        var sb = new StringBuilder();
        if (project.ImplicitUsings)
        {
            foreach (var ns in DefaultImplicitUsings)
                sb.Append("global using ").Append(ns).AppendLine(";");
        }
        foreach (var u in project.UsingIncludes)
            sb.Append("global using ").Append(u).AppendLine(";");

        return CSharpSyntaxTree.ParseText(sb.ToString(), path: "GlobalUsings.g.cs");
    }

    // ── 引用集构建 ───────────────────────────────────────────

    /// <summary>
    /// 按项目真实引用构建引用集：①框架（运行时目录，仅 BCL，排除宿主进程 bin 依赖）②PackageReference → NuGet 缓存递归依赖
    /// ③ProjectReference → 目标项目编译产物 dll（递归其 NuGet 依赖与 ProjectReference 传递闭包）。天然排除被检查项目自身程序集。
    /// <paramref name="missingProjectSources"/>：ProjectReference 目标项目 dll 缺失（未构建）时收集其 csproj 路径，
    /// 由调用方补全其源码到编译单元（I-Q1 裁决：dll 优先，缺失时源码补全）。
    /// </summary>
    public static List<MetadataReference> BuildReferences(LintProjectInfo project, List<string>? missingProjectSources = null)
    {
        var refs = new List<MetadataReference>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);          // 已加载程序集路径
        var seenAsm = new HashSet<string>(StringComparer.OrdinalIgnoreCase);       // 已加载程序集简单名（跨源去重）
        var visitedPackages = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // "name/version"
        var visitedProjects = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // csproj 绝对路径

        // ① 框架：仅取运行时目录（dotnet\shared\Microsoft.NETCore.App\{ver}），不用整个 TPA（TPA 混入宿主 bin 依赖）
        try
        {
            var runtimeDir = RuntimeEnvironment.GetRuntimeDirectory();
            foreach (var f in Directory.GetFiles(runtimeDir, "*.dll"))
                if (seen.Add(f))
                {
                    seenAsm.Add(Path.GetFileNameWithoutExtension(f));
                    refs.Add(MetadataReference.CreateFromFile(f));
                }
        }
        catch { /* 框架引用加载失败则回退空集，由诊断透传 */ }

        // ② 自身 NuGet 依赖
        foreach (var pkg in project.Packages)
            AddNuGetPackageRecursive(refs, seen, seenAsm, visitedPackages, pkg.Name, pkg.Version);

        // ③ ProjectReference 目标（dll 优先，缺失收集源码补全）
        foreach (var projRef in project.ProjectReferences)
            AddProjectReferenceRecursive(refs, seen, seenAsm, visitedPackages, visitedProjects, projRef, missingProjectSources);

        return refs;
    }

    private static void AddProjectReferenceRecursive(
        List<MetadataReference> refs, HashSet<string> seen, HashSet<string> seenAsm,
        HashSet<string> visitedPackages, HashSet<string> visitedProjects, string projRefPath,
        List<string>? missingProjectSources)
    {
        if (!File.Exists(projRefPath))
            return;
        var full = Path.GetFullPath(projRefPath);
        if (!visitedProjects.Add(full))
            return; // 防环

        var info = ParseProject(full);
        var assembly = info.AssemblyName;
        if (string.IsNullOrEmpty(assembly))
            return;

        // 目标项目编译产物 dll（bin 下递归找，优先 Debug + 目标 TFM）
        var foundDll = false;
        var binDir = Path.Combine(Path.GetDirectoryName(full)!, "bin");
        if (Directory.Exists(binDir))
        {
            List<string> candidates;
            try { candidates = Directory.GetFiles(binDir, assembly + ".dll", SearchOption.AllDirectories).ToList(); }
            catch { candidates = new List<string>(); }
            if (candidates.Count > 0)
            {
                var best = candidates
                    .OrderByDescending(c =>
                    {
                        var rel = Path.GetRelativePath(binDir, c);
                        var score = 0;
                        if (rel.Contains("Debug", StringComparison.OrdinalIgnoreCase)) score += 10;
                        if (rel.Contains(info.TargetFramework, StringComparison.OrdinalIgnoreCase)) score += 5;
                        return score;
                    })
                    .First();
                if (seen.Add(best) && seenAsm.Add(Path.GetFileNameWithoutExtension(best)))
                {
                    refs.Add(MetadataReference.CreateFromFile(best));
                    foundDll = true;
                }
            }
        }

        // dll 缺失（项目未构建）→ 收集源码补全（I-Q1 裁决）；dll 与源码二选一，避免 CS0436
        if (!foundDll)
            missingProjectSources?.Add(full);

        // 目标项目的 NuGet 依赖也纳入（其公开类型签名可能引用这些包；源码补全时同样需要）
        foreach (var pkg in info.Packages)
            AddNuGetPackageRecursive(refs, seen, seenAsm, visitedPackages, pkg.Name, pkg.Version);

        // 递归其 ProjectReference（传递闭包，dll 或源码补全一致覆盖）
        foreach (var pr in info.ProjectReferences)
            AddProjectReferenceRecursive(refs, seen, seenAsm, visitedPackages, visitedProjects, pr, missingProjectSources);
    }

    /// <summary>
    /// 无 csproj 组目录补全（I-Q2 裁决）：文件所在目录及子目录全部 .cs（递归向下，排除 bin/obj），
    /// 排除归属某 csproj 的文件（避免与项目组重复编译/引用集污染）。
    /// </summary>
    public static List<string> EnumerateDirectorySources(string filePath)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(filePath));
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            return new List<string>();
        var result = new List<string>();
        foreach (var f in SafeEnumerateCs(dir))
        {
            if (FindProjectFile(f) is not null)
                continue; // 归属某 csproj → 排除
            result.Add(f);
        }
        return result;
    }

    private static void AddNuGetPackageRecursive(
        List<MetadataReference> refs, HashSet<string> seen, HashSet<string> seenAsm,
        HashSet<string> visitedPackages, string name, string version)
    {
        var queue = new Queue<LintPackageReference>();
        queue.Enqueue(new LintPackageReference(name, NormalizeVersionLower(version)));

        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            var key = cur.Name.ToLowerInvariant() + "/" + cur.Version;
            if (!visitedPackages.Add(key))
                continue;

            var pkgDir = ResolvePackageDir(cur.Name, cur.Version);
            if (pkgDir is null)
                continue;

            foreach (var dep in ReadNuspecDependencies(pkgDir))
                queue.Enqueue(dep);

            AddPackageDll(refs, seen, seenAsm, pkgDir);
        }
    }

    private static string? ResolvePackageDir(string name, string version)
    {
        var pkgDir = Path.Combine(NuGetRoot, name.ToLowerInvariant());
        if (!Directory.Exists(pkgDir))
            return null;

        if (version is "*" or "")
            return Directory.GetDirectories(pkgDir)
                .OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase).FirstOrDefault();

        var exact = Path.Combine(pkgDir, version);
        if (Directory.Exists(exact))
            return exact;

        if (version.EndsWith(".*", StringComparison.Ordinal))
        {
            var prefix = version[..^1];
            return Directory.GetDirectories(pkgDir)
                .Where(d => Path.GetFileName(d).StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
        }

        // 版本范围或未精确匹配 → 取最高版本目录
        return Directory.GetDirectories(pkgDir)
            .OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
    }

    private static List<LintPackageReference> ReadNuspecDependencies(string pkgDir)
    {
        string? nuspec = null;
        try { nuspec = Directory.GetFiles(pkgDir, "*.nuspec").FirstOrDefault(); }
        catch { return new List<LintPackageReference>(); }
        if (nuspec is null)
            return new List<LintPackageReference>();

        XDocument doc;
        try { doc = XDocument.Load(nuspec); }
        catch { return new List<LintPackageReference>(); }

        var result = new List<LintPackageReference>();
        foreach (var group in doc.Descendants().Where(e => e.Name.LocalName == "group"))
        {
            foreach (var dep in group.Elements().Where(e => e.Name.LocalName == "dependency"))
            {
                var id = dep.Attribute("id")?.Value;
                var ver = dep.Attribute("version")?.Value;
                if (string.IsNullOrEmpty(id))
                    continue;
                result.Add(new LintPackageReference(id, NormalizeVersionLower(ver ?? "*")));
            }
        }
        return result;
    }

    private static void AddPackageDll(List<MetadataReference> refs, HashSet<string> seen, HashSet<string> seenAsm, string pkgDir)
    {
        var lib = Path.Combine(pkgDir, "lib");
        if (!Directory.Exists(lib))
            return;

        List<string> tfmDirs;
        try { tfmDirs = Directory.GetDirectories(lib).ToList(); }
        catch { return; }

        var best = SelectBestTfm(tfmDirs.Select(Path.GetFileName).Where(n => n is not null).Select(n => n!).ToList());
        if (best is null)
            return;

        var dllDir = Path.Combine(lib, best);
        try
        {
            foreach (var f in Directory.GetFiles(dllDir, "*.dll"))
                if (seen.Add(f) && seenAsm.Add(Path.GetFileNameWithoutExtension(f)))
                    refs.Add(MetadataReference.CreateFromFile(f));
        }
        catch { /* 忽略 */ }
    }

    private static string? SelectBestTfm(List<string> candidates, string projectTfm = "net10.0")
    {
        if (candidates.Count == 0)
            return null;
        foreach (var p in BuildTfmPriorityList(projectTfm))
        {
            var match = candidates.FirstOrDefault(c => c.Equals(p, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
                return match;
        }
        return candidates.First();
    }

    private static List<string> BuildTfmPriorityList(string projectTfm)
    {
        var result = new List<string> { projectTfm };
        if (TryParseNetTfm(projectTfm, out var major))
        {
            for (var m = major; m >= 5; m--)
                result.Add($"net{m}.0");
        }
        result.AddRange(new[]
        {
            "netcoreapp3.1", "netcoreapp3.0", "netcoreapp2.2", "netcoreapp2.1", "netcoreapp2.0",
            "netstandard2.1", "netstandard2.0", "netstandard1.6", "netstandard1.5", "netstandard1.4",
            "netstandard1.3", "netstandard1.2", "netstandard1.1", "netstandard1.0",
            "net48", "net472", "net471", "net47", "net462", "net461", "net46", "net452",
            "net451", "net45", "net403", "net40", "net35", "net20", "net11",
        });
        return result;
    }

    private static bool TryParseNetTfm(string tfm, out int major)
    {
        major = 0;
        var s = tfm.Trim().ToLowerInvariant();
        if (!s.StartsWith("net", StringComparison.Ordinal))
            return false;
        s = s[3..];
        var dot = s.IndexOf('.');
        if (dot <= 0)
            return false;
        return int.TryParse(s[..dot], out major);
    }

    private static string NormalizeVersionLower(string version)
    {
        var v = version.Trim();
        v = v.TrimStart('[', '(');
        var comma = v.IndexOf(',');
        if (comma >= 0)
            v = v[..comma];
        return v.TrimEnd(']', ')', ' ');
    }
}

/// <summary>csproj 解析结果——编译级检查所需项目元数据。</summary>
public sealed class LintProjectInfo
{
    public string CsprojPath { get; }
    public string TargetFramework { get; }
    public string AssemblyName { get; }
    public bool ImplicitUsings { get; }
    public bool NullableEnable { get; }
    public IReadOnlyList<LintPackageReference> Packages { get; }
    public IReadOnlyList<string> ProjectReferences { get; }
    public IReadOnlyList<string> UsingIncludes { get; }

    public LintProjectInfo(
        string csprojPath, string targetFramework, string assemblyName,
        bool implicitUsings, bool nullableEnable,
        IReadOnlyList<LintPackageReference> packages,
        IReadOnlyList<string> projectReferences,
        IReadOnlyList<string> usingIncludes)
    {
        CsprojPath = csprojPath;
        TargetFramework = targetFramework;
        AssemblyName = assemblyName;
        ImplicitUsings = implicitUsings;
        NullableEnable = nullableEnable;
        Packages = packages;
        ProjectReferences = projectReferences;
        UsingIncludes = usingIncludes;
    }
}
