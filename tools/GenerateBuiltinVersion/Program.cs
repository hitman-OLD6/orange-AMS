using System.Text.Json;
using System.Text.Json.Nodes;
using Orange.Ams;
using Orange.Ams.Assets;
using Orange.Ams.Definitions;
using Orange.Ams.Tools;

namespace Orange.Ams.GenerateBuiltinVersion;

/// <summary>
/// 一次性生成器：从 <see cref="BuiltInDefinitions"/> 生成内置版本 1.0 资产到 src/Assets/BuiltinVersion/1.0/。
/// 产物作为 EmbeddedResource 随 Orange.Ams 编译；生成范围见需求 Q15（排除通用汇报）。
/// 幂等（P17 裁决 b）：目标目录已存在时不整体跳过，按文件缺失补齐 prompts/ + manifest.prompts + fragmentId 引用（保留已有产物）。
/// 无 --force 参数：如需整体重新生成（含定义 JSON），先删除目标目录（src/Assets/BuiltinVersion/1.0/）再重跑。
/// </summary>
internal static class Program
{
    private static void Main(string[] args)
    {
        // workspace 定位优先级（路径边界裁定 2026-08-09，不再仅依赖进程 CWD）：
        // 1. 命令行参数 --workspace <path>
        // 2. 环境变量 AMS_WORKSPACE_ROOT
        // 3. 从进程 CWD 向上查找 Orange.Ams.csproj（兜底）
        var workspace = args is { Length: >= 2 } && args[0] == "--workspace"
            ? Path.GetFullPath(args[1])
            : Environment.GetEnvironmentVariable("AMS_WORKSPACE_ROOT") is { Length: > 0 } envRoot
                ? Path.GetFullPath(envRoot)
                : FindWorkspaceRoot(Directory.GetCurrentDirectory());
        const string versionId = "1.0";
        var targetRoot = Path.Combine(workspace, "src", "Assets", "BuiltinVersion", versionId);

        var roles = BuiltInDefinitions.GetAllRoles();
        var delegations = BuiltInDefinitions.GetAllDelegations();
        var reports = BuiltInDefinitions.GetAllReports()
            .Where(r => !ReportDefinitionRegistry.CommonReportTypeIds.Contains(r.TypeId))
            .ToList();

        if (Directory.Exists(targetRoot))
        {
            // 幂等补齐：补 prompts/ + patch manifest.prompts + 定义 JSON fragmentId 引用（部分 4）
            EnsureFragmentPrompts(targetRoot, roles, delegations);
            Console.WriteLine($"目标目录已存在，按文件缺失补齐（prompts/ + fragmentId 引用）：{targetRoot}");
            return;
        }

        var manifest = new AssetManifest
        {
            Id = $"builtin-{versionId}",
            Kind = "version",
            Name = $"内置版本 {versionId}",
            Version = versionId,
            EntryRoles = new List<string> { "AdapterRole", "PlannerPlanningRole", "TestPlannerAnalysisRole", "LppDailyRole", "CodeFacetManagerRole" },
            Roles = roles.Select(r => r.RoleId).ToList(),
            Delegations = delegations.Select(d => d.TypeId).ToList(),
            Reports = reports.Select(r => r.TypeId).ToList(),
            Prompts = CollectPromptIds(roles, delegations),
            Tools = EngineToolCatalog.Packages.Keys.ToList(), // ADR 0041：basis/ams 拆分后的细粒度包清单
        };

        Directory.CreateDirectory(targetRoot);
        WriteJson(Path.Combine(targetRoot, "manifest.json"), manifest);

        foreach (var role in roles)
        {
            var node = SerializeToNode(role) ?? throw new InvalidOperationException($"角色序列化失败：{role.RoleId}");
            if (!string.IsNullOrWhiteSpace(role.PromptText))
                node["promptFragmentId"] = role.RoleId; // 保留 promptText 内联兜底
            WriteJson(Path.Combine(targetRoot, "roles", role.RoleId + ".json"), node);
        }
        foreach (var del in delegations)
        {
            var node = SerializeToNode(del) ?? throw new InvalidOperationException($"委托序列化失败：{del.TypeId}");
            node["jsonSchema"] = del.FormType is not null ? PocoJsonSchemaBuilder.Build(del.FormType) : null;
            if (!string.IsNullOrWhiteSpace(del.WorkflowPrompt))
                node["workflowPromptFragmentId"] = del.TypeId; // 保留 workflowPrompt 内联兜底
            WriteJson(Path.Combine(targetRoot, "delegations", del.TypeId + ".json"), node);
        }
        foreach (var report in reports)
            WriteDefinition(Path.Combine(targetRoot, "reports", report.TypeId + ".json"), report, report.FormType);

        GenerateFragmentPrompts(targetRoot, roles, delegations);
        Console.WriteLine($"内置版本 {versionId} 已生成：{targetRoot}（roles={roles.Count}，delegations={delegations.Count}，reports={reports.Count}，prompts={manifest.Prompts.Count}）");
    }

    /// <summary>收集有非空提示词的片段 ID（Role → RoleId；委托 → TypeId，仅 WorkflowPrompt 非空）。</summary>
    private static List<string> CollectPromptIds(IReadOnlyList<RoleDefinition> roles, IReadOnlyList<DelegationDefinition> delegations)
    {
        var ids = new List<string>();
        ids.AddRange(roles.Where(r => !string.IsNullOrWhiteSpace(r.PromptText)).Select(r => r.RoleId));
        ids.AddRange(delegations.Where(d => !string.IsNullOrWhiteSpace(d.WorkflowPrompt)).Select(d => d.TypeId));
        return ids;
    }

    /// <summary>生成 prompts/&lt;id&gt;.json（版本 1.0.1：X.Y 与内置版本 1.0 一致，Z=1；文件已存在跳过）。</summary>
    private static void GenerateFragmentPrompts(string targetRoot, IReadOnlyList<RoleDefinition> roles, IReadOnlyList<DelegationDefinition> delegations)
    {
        var promptsDir = Path.Combine(targetRoot, "prompts");
        foreach (var role in roles)
        {
            if (string.IsNullOrWhiteSpace(role.PromptText))
                continue;
            WriteFragmentFile(promptsDir, role.RoleId, $"{role.Name}角色提示词", role.PromptText);
        }
        foreach (var del in delegations)
        {
            if (string.IsNullOrWhiteSpace(del.WorkflowPrompt))
                continue;
            WriteFragmentFile(promptsDir, del.TypeId, $"{del.Name}委托工作流程提示词", del.WorkflowPrompt);
        }
    }

    private static void WriteFragmentFile(string promptsDir, string id, string name, string content)
    {
        var path = Path.Combine(promptsDir, id + ".json");
        if (File.Exists(path))
            return; // 幂等：文件已存在跳过（保留用户修改）
        var file = new PromptFragmentFile
        {
            Id = id,
            Name = name,
            Versions = { new FragmentVersion { Version = "1.0.1", Content = content } },
        };
        WriteJson(path, file);
    }

    /// <summary>目标目录已存在时按文件缺失补齐（P17 裁决 b）：补 prompts/ + manifest.prompts + 定义 JSON fragmentId 引用。</summary>
    private static void EnsureFragmentPrompts(string targetRoot, IReadOnlyList<RoleDefinition> roles, IReadOnlyList<DelegationDefinition> delegations)
    {
        // 1. 补 prompts/（文件缺失才写）
        GenerateFragmentPrompts(targetRoot, roles, delegations);

        // 2. patch manifest.json：prompts 列表合并（保留已有 + 追加缺失）
        var manifestPath = Path.Combine(targetRoot, "manifest.json");
        if (File.Exists(manifestPath))
        {
            try
            {
                var manifest = JsonSerializer.Deserialize<AssetManifest>(File.ReadAllText(manifestPath), DefinitionsJsonOptions.Options);
                if (manifest is not null)
                {
                    var merged = new List<string>(manifest.Prompts ?? new List<string>());
                    foreach (var id in CollectPromptIds(roles, delegations))
                    {
                        if (!merged.Contains(id))
                            merged.Add(id);
                    }
                    manifest.Prompts = merged;
                    WriteJson(manifestPath, manifest);
                }
            }
            catch
            {
                // 损坏清单不阻断补齐
            }
        }

        // 3. patch 角色/委托定义 JSON：设置 fragmentId 引用（缺失或 null 时补齐，保留内联兜底）
        foreach (var role in roles)
        {
            if (string.IsNullOrWhiteSpace(role.PromptText))
                continue;
            PatchFragmentId(Path.Combine(targetRoot, "roles", role.RoleId + ".json"), "promptFragmentId", role.RoleId);
        }
        foreach (var del in delegations)
        {
            if (string.IsNullOrWhiteSpace(del.WorkflowPrompt))
                continue;
            PatchFragmentId(Path.Combine(targetRoot, "delegations", del.TypeId + ".json"), "workflowPromptFragmentId", del.TypeId);
        }
    }

    /// <summary>定义 JSON 缺失/为 null 的 fragmentId 字段时补齐（仅增不删，保留已有字段与内联文本）。</summary>
    private static void PatchFragmentId(string path, string field, string value)
    {
        if (!File.Exists(path))
            return;
        try
        {
            var node = JsonSerializer.Deserialize<JsonObject>(File.ReadAllText(path), DefinitionsJsonOptions.Options);
            if (node is null)
                return;
            if (node[field] is not null)
                return; // 已有值跳过
            node[field] = value;
            WriteJson(path, node);
        }
        catch
        {
            // 损坏定义不阻断补齐
        }
    }

    /// <summary>序列化定义；FormType 存在时用 PocoJsonSchemaBuilder 填充 jsonSchema（与内置 POCO 渲染等价）。</summary>
    private static void WriteDefinition<T>(string path, T definition, Type? formType) where T : class
    {
        var node = SerializeToNode(definition) ?? throw new InvalidOperationException($"定义序列化失败：{path}");
        var obj = node.AsObject();
        obj["jsonSchema"] = formType is not null ? PocoJsonSchemaBuilder.Build(formType) : null;
        WriteJson(path, obj);
    }

    private static JsonObject? SerializeToNode(object value)
        => JsonSerializer.SerializeToNode(value, DefinitionsJsonOptions.Options) as JsonObject;

    private static void WriteJson(string path, object value)
    {
        var dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        File.WriteAllText(path, JsonSerializer.Serialize(value, DefinitionsJsonOptions.Options));
    }

    /// <summary>从当前目录向上查找含 Orange.Ams.csproj 的 workspace 根。</summary>
    private static string FindWorkspaceRoot(string start)
    {
        var dir = new DirectoryInfo(start);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Orange.Ams.csproj")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("找不到 Orange.Ams.csproj（workspace 根目录）");
    }
}
