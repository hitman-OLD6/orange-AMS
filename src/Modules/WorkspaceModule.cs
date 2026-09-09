using System.Text;

namespace Orange.Ams.Modules;

/// <summary>
/// 工作区模块（项目模式）——向 agent 注入工作区根目录信息，并按 role 的
/// 工作区文件声明表（主 agent 表 / 子 agent 表）注入工作区根目录下对应文档的内容。
/// 仅注入根目录信息与声明文档，不注入时间。
/// 开关由 Agent 构造统一控制（projectMode），模块自身不读取 projectMode。
/// </summary>
[ContextContributor(110)]
public sealed class WorkspaceModule : ModuleBase, IContextContributor
{
    /// <summary>工作区文档白名单（工作区根目录下的 .md 文件，大小写不敏感匹配）。</summary>
    public const string UserDocName = "USER";
    public const string ProjectDocName = "PROJECT";
    public const string CommunicationDocName = "COMMUNICATION";
    public const string RuleDocName = "RULE";

    /// <summary>工作区文档规范名列表（USER/PROJECT/COMMUNICATION/RULE）。</summary>
    public static readonly IReadOnlyList<string> WorkspaceDocNames = new[]
    {
        UserDocName, ProjectDocName, CommunicationDocName, RuleDocName,
    };

    /// <summary>注入的上下文 section（中间区：环境信息动态，不参与前缀缓存）。</summary>
    private const string InjectSection = "workspace";

    /// <summary>构建上下文：先注入根目录信息，再按声明表注入工作区文档内容。</summary>
    public ContextOperationContainer Build(ContextOperationContainer operations, BuildContext context)
    {
        if (Owner is not { } owner) return operations;
        if (owner.Role?.RoleDefinition is not { } roleDef) return operations;

        var workspaceRoot = owner.Config?.WorkspaceRoot;
        if (string.IsNullOrWhiteSpace(workspaceRoot)) return operations;

        // 1) 默认注入根目录信息
        operations.Add(CreateInject(BuildWorkspaceInfo(workspaceRoot)));

        // 2) 按 agent 身份选声明表，逐文档注入（缺失跳过）
        var declarations = owner.IsMainAgent ? roleDef.MainAgentWorkspaceDocs : roleDef.SubAgentWorkspaceDocs;
        foreach (var docName in declarations)
        {
            var canonicalName = ResolveDocName(docName);
            if (canonicalName is null) continue; // 非白名单名，忽略

            var filePath = Path.Combine(workspaceRoot, canonicalName + ".md");
            if (!File.Exists(filePath)) continue; // 缺失跳过

            string content;
            try
            {
                content = File.ReadAllText(filePath);
            }
            catch
            {
                continue; // 读取失败（权限等）跳过
            }

            operations.Add(CreateInject(BuildDocContent(canonicalName, content)));
        }

        return operations;
    }

    /// <summary>将文档名解析为规范名（大小写不敏感）。非白名单名返回 null。</summary>
    public static string? ResolveDocName(string docName)
    {
        if (string.IsNullOrWhiteSpace(docName)) return null;
        foreach (var name in WorkspaceDocNames)
        {
            if (string.Equals(name, docName, StringComparison.OrdinalIgnoreCase))
                return name;
        }
        return null;
    }

    /// <summary>解析工作区文档完整路径。非白名单名返回 null。</summary>
    public static string? ResolveDocFile(string workspaceRoot, string docName)
    {
        var canonical = ResolveDocName(docName);
        if (canonical is null) return null;
        return Path.Combine(workspaceRoot, canonical + ".md");
    }

    private static InjectOperation CreateInject(string text)
    {
        var id = Guid.NewGuid().ToString("N");
        // grill-context-section-ordering：非唯一 system 改 user role
        var msg = new Message(id, AuthorRole.User, new[] { new Fragment(id, text) });
        return new InjectOperation(InjectSection, new SingleMessageEntry(id, msg));
    }

    private static string BuildWorkspaceInfo(string workspaceRoot)
    {
        var absRoot = Path.GetFullPath(workspaceRoot).Replace('\\', '/');
        var sb = new StringBuilder();
        sb.AppendLine("<workspace-info>");
        sb.AppendLine($"工作区根目录: {absRoot}");
        sb.AppendLine($"顶层内容(排除 .ams 与 USER/PROJECT/COMMUNICATION/RULE): {ListTopEntries(workspaceRoot)}");
        sb.Append("</workspace-info>");
        return sb.ToString();
    }

    private static string BuildDocContent(string canonicalName, string content)
    {
        var sb = new StringBuilder();
        sb.Append("<workspace-doc name=\"");
        sb.Append(canonicalName);
        sb.Append("\">\n");
        sb.Append(content);
        sb.Append("\n</workspace-doc>");
        return sb.ToString();
    }

    /// <summary>枚举工作区根目录顶层条目（排除 .ams 与四个工作区文档），逗号分隔。</summary>
    private static string ListTopEntries(string workspaceRoot)
    {
        try
        {
            var entries = Directory.GetFileSystemEntries(Path.GetFullPath(workspaceRoot))
                .Select(Path.GetFileName)
                .Where(name => !string.Equals(name, ".ams", StringComparison.OrdinalIgnoreCase)
                    && !WorkspaceDocNames.Any(doc => string.Equals(doc + ".md", name, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            return entries.Length == 0 ? "(空)" : string.Join(", ", entries);
        }
        catch
        {
            return "(无法读取)";
        }
    }
}
