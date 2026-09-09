using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Text.Encodings.Web;

using Orange.Ams;

namespace Orange.Ams.Tools.BuiltIn;

/// <summary>
/// 工具包管理工具集（I6）——承载 LoadToolPackage（加载/重载）与 CreateTool（元工具：生成 tool）。
/// 归 ams 包（框架机制专有）。不自动贡献可见性：由需要它的 Role 白名单显式授权（默认不可见，Q18-b）。
/// 加载权限 = 使用权限（I7）：无 LoadToolPackage/CreateTool 授权的 agent 无法加载 → 无法使用。
/// </summary>
[ToolPackage("package")]
public static class PackageTools
{
    /// <summary>结果序列化选项：不转义非 ASCII（错误/统计信息原文透传 agent 可读，Q13-c）。</summary>
    private static readonly JsonSerializerOptions s_resultOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// 加载工具包（事务性重载，Q16 定稿）：从磁盘读取包 → 预加载全部工具（编译/加载）→
    /// 全部成功才提交（同步注册表 + 替换 DynamicToolModule）；任一失败整体中止、保留旧版，
    /// 返回统计 + 失败项错误原文（单次最多 5 条）透传调用 agent。
    /// </summary>
    [ToolFunction("加载工具包：从磁盘读取包并编译注册全部工具到当前 agent 的动态工具模块（支持重新加载，事务性：任一工具失败则整体中止并保留旧版）")]
    public static ToolResult LoadToolPackage(ToolCallContext context, string packageId)
    {
        var agent = context.Agent;
        ArgumentNullException.ThrowIfNull(agent);

        var module = agent.GetModule<DynamicToolModule>();
        if (module is null)
        {
            module = new DynamicToolModule();
            module.Register(agent);
            agent.ToolRegistry!.RegisterProvider(module);
            agent.ToolRegistry!.RegisterVisibilityContributor(module);
        }

        // 事务第一阶段：预加载（不触碰模块）
        var session = ToolPackageService.LoadPackage(packageId, out var errors);
        if (session is null)
        {
            // 事务中止：模块/注册表不变（保留旧版），错误原文透传（≤5 条）
            var aborted = JsonSerializer.Serialize(new
            {
                packageId,
                status = "aborted",
                total = 0,
                loaded = 0,
                errors,
            }, s_resultOptions);
            return ToolResult.Error(context.ToolCallId, aborted);
        }

        // 事务第二阶段：全部成功 → 提交
        var manifest = ToolPackageService.LoadManifest(packageId)
            ?? throw new InvalidOperationException($"工具包 '{packageId}' manifest 在预加载后丢失");
        ToolPackageService.CommitPackage(packageId, manifest, session, module);

        var result = JsonSerializer.Serialize(new
        {
            packageId,
            status = "loaded",
            total = session.Tools.Count,
            loaded = session.Tools.Count,
        }, s_resultOptions);
        return ToolResult.Success(context.ToolCallId, result);
    }

    /// <summary>
    /// 创建工具（元工具，Q12-c/Q19 定稿）：接收 .csx 源码 → 先编译校验（解决编译基本问题，错误回传）→
    /// 校验源码 toolId 与参数一致（一个 .csx = 一个 tool）→ 落盘 {toolId}.csx + 更新 package.json（元数据）→
    /// 同步 ToolPackageRegistry 元数据层（不注册执行逻辑——注册由 LoadToolPackage 完成）。
    /// 只在新建 tool 时调用一次；后续编辑/删除直接在硬盘进行（改 .csx / 删文件+移除 manifest 条目）。
    /// </summary>
    /// <param name="packageId">目标包名（不存在自动建包；禁止含 '_'）。</param>
    /// <param name="toolId">工具 ID（脚本中 [ToolFunction] 的 ID 必须与之一致）。</param>
    /// <param name="source">.csx 源码全文（须含恰一个 [ToolFunction] 方法）。</param>
    /// <param name="tags">新建包时的标签（可选，须在 FrameworkTagRegistry 限定表内；已有包忽略）。</param>
    [ToolFunction("创建新工具：编译校验 .csx 源码并生成脚本文件+元数据追加到工具包（包不存在自动创建）。只在新建 tool 时调用一次，后续编辑/删除在硬盘直接进行")]
    public static ToolResult CreateTool(ToolCallContext context, string packageId, string toolId, string source, string? tags = null)
    {
        // 1. 参数校验
        if (string.IsNullOrWhiteSpace(packageId))
            return ToolResult.Error(context.ToolCallId, "packageId 不能为空");
        if (packageId.Contains('_'))
            return ToolResult.Error(context.ToolCallId, "packageId 不能包含 '_'（全名 = 包名_toolID，下划线为分隔符）");
        if (string.IsNullOrWhiteSpace(toolId))
            return ToolResult.Error(context.ToolCallId, "toolId 不能为空");
        if (string.IsNullOrWhiteSpace(source))
            return ToolResult.Error(context.ToolCallId, "source 不能为空");

        // 2. 磁盘冲突检查（包已存在且 toolId 已存在 → 引导走硬盘编辑路径）
        var manifest = ToolPackageStore.Load(packageId);
        if (manifest is not null && manifest.Tools.Any(t => t.ToolId == toolId))
            return ToolResult.Error(context.ToolCallId,
                $"工具 '{toolId}' 已存在于包 '{packageId}'：CreateTool 只在新建 tool 时调用，请直接编辑 {ToolPackageStore.GetPackageDir(packageId)}/{toolId}.csx 或移除 manifest 条目后重新加载");

        // 3. 编译校验（先编译后落盘，失败零残留）
        var references = ScriptCompiler.CollectReferences();
        var diagnostics = ScriptCompiler.GetDiagnostics(source, references);
        if (diagnostics.Count > 0)
            return ToolResult.Error(context.ToolCallId, $"编译错误：{ScriptCompiler.FormatDiagnostics(diagnostics)}");

        // 4. toolId 一致性校验 + 描述提取（I1-c：脚本 ID 由 CreateTool 参数决定，须一致；恰一个 [ToolFunction]）
        string description;
        {
            var bytes = ScriptCompiler.CompileToBytes(source, references, out var emitErrors);
            if (bytes is null)
                return ToolResult.Error(context.ToolCallId, $"编译错误：{ScriptCompiler.FormatDiagnostics(emitErrors)}");

            var checkAlc = new AssemblyLoadContext($"ams-create-check-{packageId}-{toolId}", isCollectible: true);
            Assembly assembly;
            using (var ms = new MemoryStream(bytes))
                assembly = checkAlc.LoadFromStream(ms);

            var ids = ToolReflectionHelper.GetToolIds(assembly);
            if (ids.Count != 1)
                return ToolResult.Error(context.ToolCallId, $"源码须含恰一个 [ToolFunction] 方法（当前 {ids.Count} 个，一个 .csx = 一个 tool）");
            if (ids[0].ToolId != toolId)
                return ToolResult.Error(context.ToolCallId, $"源码中工具 ID '{ids[0].ToolId}' 与参数 toolId '{toolId}' 不一致");
            description = ids[0].Description;
        }

        // 5. 落盘（建目录 + 写 .csx + 更新 manifest）
        var isNewPackage = manifest is null;
        manifest ??= new ToolPackageManifest { PackageId = packageId };
        if (isNewPackage && !string.IsNullOrWhiteSpace(tags))
        {
            var tagList = SplitTags(tags);
            foreach (var tag in tagList)
            {
                if (!FrameworkTagRegistry.IsValidTag(tag))
                    return ToolResult.Error(context.ToolCallId, $"标签 '{tag}' 未注册（请先 FrameworkTagRegistry.RegisterTag(\"{tag}\")）");
            }
            manifest.Tags = tagList;
        }
        var fileName = $"{toolId}.csx";
        var packageDir = ToolPackageStore.GetPackageDir(packageId);
        Directory.CreateDirectory(packageDir);
        File.WriteAllText(Path.Combine(packageDir, fileName), source);
        manifest.Tools.Add(new ToolManifestEntry
        {
            ToolId = toolId,
            Description = description,
            SourceType = ToolSourceType.Script,
            Path = fileName,
        });
        ToolPackageStore.Save(packageId, manifest);

        // 6. 同步 ToolPackageRegistry（元数据层；执行逻辑由 LoadToolPackage 加载时注册，I5-c）
        var metadata = new ToolMetadata(packageId, toolId, description, schema: null, ToolSourceType.Script, fileName);
        if (ToolPackageRegistry.IsPackageRegistered(packageId))
            ToolPackageRegistry.AddToolToPackage(packageId, metadata);
        else
            ToolPackageRegistry.RegisterPackage(packageId, manifest.Tags, new[] { metadata });

        // 7. 返回
        var result = JsonSerializer.Serialize(new
        {
            packageId,
            toolId,
            path = fileName,
            status = "created",
            compile = "ok",
        });
        return ToolResult.Success(context.ToolCallId, result);
    }

    /// <summary>
    /// 列出框架内已注册元数据的全部工具包（Q21 定稿）——只读 ToolPackageRegistry 元数据层，
    /// 返回包名 + 标签 + 包内工具全名列表。不触发加载/编译（区别于 LoadToolPackage）。
    /// 授权与加载权限一致（Q21-c=A）：仅 Adapter/PlannerExecution/LppExecution/ToolCreator 角色白名单可见。
    /// </summary>
    [ToolFunction("列出框架内已注册元数据的全部工具包（含包标签与包内工具全名）。只读元数据层，不触发加载或编译")]
    public static ToolResult ListToolPackages(ToolCallContext context)
    {
        var packages = ToolPackageRegistry.GetAllPackageIds()
            .Select(packageId => new
            {
                packageId,
                tags = ToolPackageRegistry.GetPackageTags(packageId) ?? new HashSet<string>(),
                tools = ToolPackageRegistry.GetPackageToolNames(packageId),
            })
            .ToList();

        var result = JsonSerializer.Serialize(new { total = packages.Count, packages }, s_resultOptions);
        return ToolResult.Success(context.ToolCallId, result);
    }

    /// <summary>拆分 tags 字符串（逗号分隔）。</summary>
    private static List<string> SplitTags(string? tags)
    {
        if (string.IsNullOrWhiteSpace(tags))
            return new List<string>();
        return tags.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
    }
}
