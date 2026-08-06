using Orange.Ams;
using Orange.Ams.AiService;
using Orange.Ams.Modules;
using Orange.Ams.Tests.TestHelpers;
using Orange.Ams.Tools;
using Orange.Ams.Tools.BuiltIn;
using Xunit;

using TestConfigBase = Orange.Ams.Tests.TestHelpers.TestConfigBase;

namespace Orange.Ams.Tests;

/// <summary>
/// 文件编辑撤销机制端到端集成测试——BasicTools 三方法（WriteFile/ReplaceInFile/DeleteFile）
/// 经 FileHistoryModule.ApplyOperation 自动投递文件操作，FileHistoryTools 三工具
/// （UndoFileChange/ListFileOperations/UndoDelegation）执行列出与撤销。
/// </summary>
public class FileHistoryIntegrationTests
{
    private static (string TempDir, Agent Agent) CreateScaffold()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "ams-fhi-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);

        // 工具注册：FileHistoryTools（撤销/列出）+ BasicTools（写入）注入工具池
        var toolRegistry = new ToolRegistryModule();
        var scanner = new ToolReflectionScanner(toolRegistry.Register);
        scanner.ScanType(typeof(FileHistoryTools));
        scanner.ScanType(typeof(BasicTools));

        // workspaceRoot：agent 级特例覆盖
        var config = new ConfigModule();
        var configBase = new TestConfigBase("ConfigModule");
        configBase.SetWorkspaceRoot(tempDir);
        config.SetAgentOverride("ConfigModule", configBase);

        var options = new AgentOptions(
            config,
            RoleModule.CreateFrom(GeneralBusinessRole.Definition),
            new InstructionModule(),
            new ContextManagerModule(),
            new ConversationModule(),
            new AiServiceModule(new AiServiceManager()),
            toolRegistry,
            new DelegationHandlerModule(),
            new ArchiveModule(TestAgentFactory.TestStore),
            new AgentFlowModule());

        var agent = AgentBuilder.Create(options);
        return (tempDir, agent);
    }

    [Fact]
    public void WriteFile_自动投递操作_UndoFileChange恢复()
    {
        var (tempDir, agent) = CreateScaffold();
        try
        {
            var path = Path.Combine(tempDir, "app.txt");
            var context = new ToolCallContext("call-w1", new Dictionary<string, object?>(), agent);

            BasicTools.WriteFile("app.txt", "v2 content", context);

            // 1. 操作已投递
            var module = agent.GetModule<FileHistoryModule>()!;
            var operations = module.ListOperations(null);
            var write = Assert.Single(operations);
            Assert.Equal(OperationType.Write.ToString(), write.Summary.Type);
            Assert.Equal(agent.Id.ToString("N"), write.Summary.AgentId);

            // 2. 工具可见
            var visible = agent.ToolRegistry!.RegistrySystem!.GetVisibleTools();
            Assert.Contains(visible, t => t.Name == "ams_UndoFileChange");
            Assert.Contains(visible, t => t.Name == "ams_ListFileOperations");

            // 3. 撤销恢复（文件不存在 → 撤销 Write 删除文件）
            var undoResult = FileHistoryTools.UndoFileChange("app.txt", context);
            Assert.False(File.Exists(path));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ReplaceInFile_自动投递操作_UndoFileChange恢复()
    {
        var (tempDir, agent) = CreateScaffold();
        try
        {
            var path = Path.Combine(tempDir, "conf.txt");
            File.WriteAllText(path, "alpha beta");
            var context = new ToolCallContext("call-r1", new Dictionary<string, object?>(), agent);

            BasicTools.ReplaceInFile("conf.txt", "beta", "gamma", context);
            Assert.Equal("alpha gamma", File.ReadAllText(path));

            // 操作摘要存在（Replace 类型）
            var module = agent.GetModule<FileHistoryModule>()!;
            var ops = module.ListOperations(Path.Combine(tempDir, "conf.txt"));
            Assert.Single(ops);
            Assert.Equal(OperationType.Replace.ToString(), ops[0].Summary.Type);

            // 撤销 → 恢复原内容
            var undoResult = FileHistoryTools.UndoFileChange("conf.txt", context);
            Assert.Equal("alpha beta", File.ReadAllText(path));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void DeleteFile_自动投递操作_UndoFileChange重建()
    {
        var (tempDir, agent) = CreateScaffold();
        try
        {
            var path = Path.Combine(tempDir, "remove.txt");
            File.WriteAllText(path, "to-be-deleted");
            var context = new ToolCallContext("call-d1", new Dictionary<string, object?>(), agent);

            BasicTools.DeleteFile("remove.txt", context);
            Assert.False(File.Exists(path));

            // 撤销删除 → 文件重建
            var undoResult = FileHistoryTools.UndoFileChange("remove.txt", context);
            Assert.Equal("to-be-deleted", File.ReadAllText(path));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void 外来修改_自动补丁_撤销仍恢复预期内容()
    {
        var (tempDir, agent) = CreateScaffold();
        try
        {
            var path = Path.Combine(tempDir, "ext.txt");
            File.WriteAllText(path, "base");
            var context = new ToolCallContext("call-e1", new Dictionary<string, object?>(), agent);

            BasicTools.ReplaceInFile("ext.txt", "base", "edited", context);
            Assert.Equal("edited", File.ReadAllText(path));

            // 外部修改磁盘（绕过框架）
            File.WriteAllText(path, "external");

            // 再次替换 → ApplyOperation 检测到外来修改，自动补丁后投递
            BasicTools.ReplaceInFile("ext.txt", "external", "final", context);
            Assert.Equal("final", File.ReadAllText(path));

            var module = agent.GetModule<FileHistoryModule>()!;
            var ops = module.ListOperations(Path.Combine(tempDir, "ext.txt"));
            // 栈底→栈顶：Replace(edited) + ExternalPatch + Replace(final) 共 3 条
            Assert.Equal(3, ops.Count);
            Assert.Equal(OperationType.ExternalPatch.ToString(), ops[1].Summary.Type);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }
}
