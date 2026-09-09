using System.Text;
using System.Text.Json;

using Orange.Ams.Context;
using Orange.Ams.Tests.TestHelpers;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// DocManagerModule 递归自愈测试（2026-08-16 裁定）：
/// 主 agent Build() 递归扫描 `.ams-docs/` 全量同步标题 + 补注册缺失条目 + 空壳（`# 待定`/`# 未撰写`）自愈迁移。
/// 占位标题"待定"改为"未撰写"（Q3=b），旧数据自愈迁移（Q5=a）。
/// </summary>
public class DocManagerModuleTests
{
    private const string DocFileName = "需求文档.md";
    private const string UnwrittenPlaceholder = "未撰写";
    private const string LegacyPlaceholder = "待定";

    private static string CreateTempWorkspace()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ams-docmgr-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static (Agent Agent, DocManagerModule DocMgr, string MainId) CreateMainAgent(string workspaceRoot)
    {
        var agent = TestAgentFactory.CreateWithWorkspaceRoot(workspaceRoot);
        var mainId = agent.Id.ToString("N");
        var docMgr = DocManagerModule.CreateForMainAgent(workspaceRoot, mainId);
        docMgr.Register(agent);
        agent.ContextManager!.RegisterContributor(docMgr);
        return (agent, docMgr, mainId);
    }

    private static void Build(DocManagerModule docMgr)
        => docMgr.Build(new ContextOperationContainer(), new BuildContext());

    private static void WriteDoc(string docPath, string content)
        => File.WriteAllText(docPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

    private static string ReadDoc(string docPath)
        => File.ReadAllText(docPath, Encoding.UTF8);

    private static JsonElement GetRegistryJson(string workspaceRoot)
    {
        var json = File.ReadAllText(Path.Combine(workspaceRoot, ".ams-docs", "registry.json"), Encoding.UTF8);
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private static string? GetRegistryTitle(string workspaceRoot, string agentId)
    {
        var root = GetRegistryJson(workspaceRoot);
        foreach (var e in root.EnumerateArray())
        {
            if (e.GetProperty("agentId").GetString() == agentId)
                return e.GetProperty("title").GetString();
        }
        return null;
    }

    private static string? GetRegistryParent(string workspaceRoot, string agentId)
    {
        var root = GetRegistryJson(workspaceRoot);
        foreach (var e in root.EnumerateArray())
        {
            if (e.GetProperty("agentId").GetString() == agentId)
                return e.GetProperty("parentAgentId").GetString();
        }
        return null;
    }

    [Fact]
    public void MainAgent_Build_SyncsAndRegistersTitlesRecursively()
    {
        var ws = CreateTempWorkspace();
        try
        {
            var (_, docMgr, mainId) = CreateMainAgent(ws);
            var docsRoot = Path.Combine(ws, ".ams-docs");

            // 子 agent A：registry 无条目（遗留文档）→ 首次 Build 补注册 + 标题同步
            var childA = Guid.NewGuid().ToString("N");
            var dirA = Path.Combine(docsRoot, mainId, childA);
            Directory.CreateDirectory(dirA);
            WriteDoc(Path.Combine(dirA, DocFileName), "# 测试任务 A\n\n需求阐明内容");

            // 子 agent B：registry 无条目 → 补注册
            var childB = Guid.NewGuid().ToString("N");
            var dirB = Path.Combine(docsRoot, mainId, childB);
            Directory.CreateDirectory(dirB);
            WriteDoc(Path.Combine(dirB, DocFileName), "# 测试任务 B\n\n需求阐明内容");

            // 首次 Build：补注册 A/B
            Build(docMgr);
            Assert.Equal("测试任务 A", GetRegistryTitle(ws, childA));
            Assert.Equal("测试任务 B", GetRegistryTitle(ws, childB));
            Assert.Equal(mainId, GetRegistryParent(ws, childA));

            // 修改 A 标题，再次 Build：同步更新（R1）
            WriteDoc(Path.Combine(dirA, DocFileName), "# 测试任务 A2\n\n需求阐明内容");
            Build(docMgr);
            Assert.Equal("测试任务 A2", GetRegistryTitle(ws, childA));
        }
        finally
        {
            Directory.Delete(ws, recursive: true);
        }
    }

    [Fact]
    public void MainAgent_Build_MigratesLegacyPlaceholderToUnwritten()
    {
        var ws = CreateTempWorkspace();
        try
        {
            var (_, docMgr, mainId) = CreateMainAgent(ws);
            var docsRoot = Path.Combine(ws, ".ams-docs");

            // 旧 `# 待定` 空壳（模拟历史遗留数据）
            var legacyId = Guid.NewGuid().ToString("N");
            var legacyDir = Path.Combine(docsRoot, mainId, legacyId);
            Directory.CreateDirectory(legacyDir);
            var legacyDoc = Path.Combine(legacyDir, DocFileName);
            WriteDoc(legacyDoc, $"# {LegacyPlaceholder}\n");

            // 首次 Build：自愈为 `# 未撰写` + registry 标题"未撰写"
            Build(docMgr);
            Assert.Equal($"# {UnwrittenPlaceholder}", ReadDoc(legacyDoc).Trim());
            Assert.Equal(UnwrittenPlaceholder, GetRegistryTitle(ws, legacyId));

            // 再次 Build：幂等，无变化
            Build(docMgr);
            Assert.Equal($"# {UnwrittenPlaceholder}", ReadDoc(legacyDoc).Trim());
            Assert.Equal(UnwrittenPlaceholder, GetRegistryTitle(ws, legacyId));
        }
        finally
        {
            Directory.Delete(ws, recursive: true);
        }
    }

    [Fact]
    public void CreateForChildAgent_WritesUnwrittenPlaceholder()
    {
        var ws = CreateTempWorkspace();
        try
        {
            var (_, mainDocMgr, mainId) = CreateMainAgent(ws);
            var childId = Guid.NewGuid().ToString("N");

            var childDocMgr = DocManagerModule.CreateForChildAgent(mainDocMgr, childId);

            // 文档首行为 `# 未撰写`
            var docPath = Path.Combine(ws, ".ams-docs", mainId, childId, DocFileName);
            Assert.Equal($"# {UnwrittenPlaceholder}", ReadDoc(docPath).Trim());
            // registry 标题为"未撰写"，parent 为主 agent
            Assert.Equal(UnwrittenPlaceholder, GetRegistryTitle(ws, childId));
            Assert.Equal(mainId, GetRegistryParent(ws, childId));
            // 子模块非主 agent
            Assert.False(childDocMgr.IsMainAgent);
        }
        finally
        {
            Directory.Delete(ws, recursive: true);
        }
    }

    [Fact]
    public void ChildAgent_Build_DoesNotTriggerGlobalHeal()
    {
        var ws = CreateTempWorkspace();
        try
        {
            var (_, mainDocMgr, mainId) = CreateMainAgent(ws);
            var docsRoot = Path.Combine(ws, ".ams-docs");

            // 主 agent 首次 Build：补注册一个标题为"旧标题"的子 agent A
            var childA = Guid.NewGuid().ToString("N");
            var dirA = Path.Combine(docsRoot, mainId, childA);
            Directory.CreateDirectory(dirA);
            WriteDoc(Path.Combine(dirA, DocFileName), "# 旧标题\n\n内容");
            Build(mainDocMgr);
            Assert.Equal("旧标题", GetRegistryTitle(ws, childA));

            // 模拟子 agent B（已注册，文档首行"未撰写"），注册到独立子 agent 实例
            var childB = Guid.NewGuid().ToString("N");
            var childBAgent = TestAgentFactory.CreateWithWorkspaceRoot(ws);
            var childBDocMgr = DocManagerModule.CreateForChildAgent(mainDocMgr, childB);
            childBDocMgr.Register(childBAgent);
            childBAgent.ContextManager!.RegisterContributor(childBDocMgr);
            var dirB = Path.Combine(docsRoot, mainId, childB);
            WriteDoc(Path.Combine(dirB, DocFileName), "# 已更新的标题\n\n内容");

            // 子 agent B 自身 Build（IsMainAgent=false）只同步自身标题，不触发全局扫描
            Build(childBDocMgr);
            Assert.Equal("已更新的标题", GetRegistryTitle(ws, childB));
            // A 的标题不受影响（子 agent 不触发递归自愈）
            Assert.Equal("旧标题", GetRegistryTitle(ws, childA));
        }
        finally
        {
            Directory.Delete(ws, recursive: true);
        }
    }
}
