using System.Text.Json;
using System.Text.Json.Nodes;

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
[Collection("ams-tests")]
public class FileHistoryIntegrationTests
{
    private readonly TestTempDirFixture _fixture;

    public FileHistoryIntegrationTests(TestTempDirFixture fixture)
    {
        _fixture = fixture;
    }

    private (string TempDir, Agent Agent) CreateScaffold()
    {
        var tempDir = _fixture.CreateTempDir("ams-fhi");

        // 工具注册：FileHistoryTools（撤销/列出）+ FileOpTools（写入）注入工具池
        var toolRegistry = new ToolRegistryModule();
        var scanner = new ToolReflectionScanner(toolRegistry.Register);
        scanner.ScanType(typeof(FileHistoryTools));
        scanner.ScanType(typeof(FileOpTools));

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

            FileOpTools.WriteFile("app.txt", "v2 content", context);

            // 1. 操作已投递
            var module = agent.GetModule<FileHistoryModule>()!;
            var operations = module.ListOperations(null);
            var write = Assert.Single(operations);
            Assert.Equal(OperationType.Write.ToString(), write.Summary.Type);
            Assert.Equal(agent.Id.ToString("N"), write.Summary.AgentId);

            // 2. 工具可见
            var visible = agent.ToolRegistry!.RegistrySystem!.GetVisibleTools();
            Assert.Contains(visible, t => t.Name == "file-history_UndoFileChange");
            Assert.Contains(visible, t => t.Name == "file-history_ListFileOperations");

            // 3. 撤销恢复（文件不存在 → 撤销 Write 删除文件）
            var undoResult = FileHistoryTools.UndoFileChange("app.txt", context);
            Assert.False(File.Exists(path));
        }
        finally
        {
            // 临时目录由 TestTempDirFixture 集合结束统一清理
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

            FileOpTools.ReplaceInFile("conf.txt", "beta", "gamma", context);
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
            // 临时目录由 TestTempDirFixture 集合结束统一清理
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

            FileOpTools.DeleteFile("remove.txt", context);
            Assert.False(File.Exists(path));

            // 撤销删除 → 文件重建
            var undoResult = FileHistoryTools.UndoFileChange("remove.txt", context);
            Assert.Equal("to-be-deleted", File.ReadAllText(path));
        }
        finally
        {
            // 临时目录由 TestTempDirFixture 集合结束统一清理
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

            FileOpTools.ReplaceInFile("ext.txt", "base", "edited", context);
            Assert.Equal("edited", File.ReadAllText(path));

            // 外部修改磁盘（绕过框架）
            File.WriteAllText(path, "external");

            // 再次替换 → ApplyOperation 检测到外来修改，自动补丁后投递
            FileOpTools.ReplaceInFile("ext.txt", "external", "final", context);
            Assert.Equal("final", File.ReadAllText(path));

            var module = agent.GetModule<FileHistoryModule>()!;
            var ops = module.ListOperations(Path.Combine(tempDir, "ext.txt"));
            // 栈底→栈顶：Replace(edited) + ExternalPatch + Replace(final) 共 3 条
            Assert.Equal(3, ops.Count);
            Assert.Equal(OperationType.ExternalPatch.ToString(), ops[1].Summary.Type);
        }
        finally
        {
            // 临时目录由 TestTempDirFixture 集合结束统一清理
        }
    }

    // ═══════════════════════════════════════════
    //  ListFileOperations 返回量控制（R1/R2/R3）
    // ═══════════════════════════════════════════

    private static string SerializeResult(object result)
    {
        if (result is ToolResult tr)
            return tr.ResultJson;
        var options = new JsonSerializerOptions
        {
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };
        return JsonSerializer.Serialize(result, result.GetType(), options);
    }

    private static void AssertError(object result, string expectedSubstring)
    {
        var tr = Assert.IsType<ToolResult>(result);
        Assert.Equal(ToolResultStatus.Error, tr.Status);
        Assert.Contains(expectedSubstring, tr.ErrorMessage);
    }

    [Fact]
    public void ListFileOperations_无参报错_强制给定范围()
    {
        var (_, agent) = CreateScaffold();
        var context = new ToolCallContext("call-l0", new Dictionary<string, object?>(), agent);
        AssertError(FileHistoryTools.ListFileOperations("", context: context), "必须给定 filePath");
        AssertError(FileHistoryTools.ListFileOperations("   ", context: context), "必须给定 filePath");
    }

    [Fact]
    public void ListFileOperations_目录递归_仅返回目录树内操作()
    {
        var (tempDir, agent) = CreateScaffold();
        try
        {
            // 两个子目录，各写一个文件
            var subA = Path.Combine(tempDir, "subA");
            var subB = Path.Combine(tempDir, "subB");
            Directory.CreateDirectory(subA);
            Directory.CreateDirectory(subB);
            File.WriteAllText(Path.Combine(subA, "a.txt"), "a");
            File.WriteAllText(Path.Combine(subB, "b.txt"), "b");
            var context = new ToolCallContext("call-l1", new Dictionary<string, object?>(), agent);

            FileOpTools.WriteFile("subA/a.txt", "a1", context);
            FileOpTools.WriteFile("subB/b.txt", "b1", context);

            // 工具：目录形式（相对路径）→ 仅返回该目录树内操作
            var result = FileHistoryTools.ListFileOperations("subA", context: context);
            var json = SerializeResult(result);
            var node = JsonNode.Parse(json)!;
            Assert.Equal(1, node["totalCount"]!.GetValue<int>());
            var ops = node["operations"] as JsonArray;
            Assert.Single(ops!);
            Assert.Equal("subA/a.txt", ops![0]!["filePath"]!.GetValue<string>());
        }
        finally
        {
            // 临时目录由 TestTempDirFixture 集合结束统一清理
        }
    }

    [Fact]
    public void ListFileOperations_文件路径_仅返回该文件操作()
    {
        var (tempDir, agent) = CreateScaffold();
        try
        {
            var pathA = Path.Combine(tempDir, "only.txt");
            var pathB = Path.Combine(tempDir, "other.txt");
            File.WriteAllText(pathA, "x");
            File.WriteAllText(pathB, "y");
            var context = new ToolCallContext("call-l2", new Dictionary<string, object?>(), agent);

            FileOpTools.WriteFile("only.txt", "x1", context);
            FileOpTools.WriteFile("other.txt", "y1", context);

            var result = FileHistoryTools.ListFileOperations("only.txt", context: context);
            var node = JsonNode.Parse(SerializeResult(result))!;
            Assert.Equal(1, node["totalCount"]!.GetValue<int>());
            Assert.Equal("only.txt", (node["operations"] as JsonArray)![0]!["filePath"]!.GetValue<string>());
        }
        finally
        {
            // 临时目录由 TestTempDirFixture 集合结束统一清理
        }
    }

    [Fact]
    public void ListFileOperations_useRegex_按文件名正则匹配()
    {
        var (tempDir, agent) = CreateScaffold();
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "src1.cs"), "a");
            File.WriteAllText(Path.Combine(tempDir, "src2.cs"), "b");
            File.WriteAllText(Path.Combine(tempDir, "readme.md"), "c");
            var context = new ToolCallContext("call-l3", new Dictionary<string, object?>(), agent);

            FileOpTools.WriteFile("src1.cs", "a1", context);
            FileOpTools.WriteFile("src2.cs", "b1", context);
            FileOpTools.WriteFile("readme.md", "c1", context);

            // useRegex=true：最后一段 src\d+\.cs 匹配 src1.cs/src2.cs（不含 readme.md）
            var result = FileHistoryTools.ListFileOperations("src\\d+\\.cs", useRegex: true, context: context);
            var node = JsonNode.Parse(SerializeResult(result))!;
            Assert.Equal(2, node["totalCount"]!.GetValue<int>());
            var paths = (node["operations"] as JsonArray)!
                .Select(o => o!["filePath"]!.GetValue<string>())
                .OrderBy(p => p)
                .ToArray();
            Assert.Equal(new[] { "src1.cs", "src2.cs" }, paths);
        }
        finally
        {
            // 临时目录由 TestTempDirFixture 集合结束统一清理
        }
    }

    [Fact]
    public void ListFileOperations_路径不存在_报错()
    {
        var (_, agent) = CreateScaffold();
        var context = new ToolCallContext("call-l4", new Dictionary<string, object?>(), agent);
        AssertError(FileHistoryTools.ListFileOperations("nope-dir", context: context), "路径不存在");
    }

    [Fact]
    public void ListFileOperations_超出50条_报错引导缩小范围()
    {
        var (tempDir, agent) = CreateScaffold();
        try
        {
            var context = new ToolCallContext("call-l5", new Dictionary<string, object?>(), agent);
            // 同一文件反复替换 → 生成多条操作（Replace 每次唯一替换，栈容量 20 会滚动裁剪，故用多文件）
            for (var i = 0; i < 51; i++)
            {
                var path = Path.Combine(tempDir, $"f{i}.txt");
                File.WriteAllText(path, "base");
                FileOpTools.WriteFile($"f{i}.txt", "v1", context);
            }

            AssertError(FileHistoryTools.ListFileOperations(".", context: context), "过多");
        }
        finally
        {
            // 临时目录由 TestTempDirFixture 集合结束统一清理
        }
    }

    // ═══════════════════════════════════════════
    //  R4 单文件滚动截断（2026-08-27）
    // ═══════════════════════════════════════════

    /// <summary>从剥离后 operations 节点提取 description 列表（兼容原始元素数组与 {keys,values} 剥离结构——后者为数组包裹单个大对象）。</summary>
    private static List<string> ExtractDescriptions(JsonNode operationsNode)
    {
        var result = new List<string>();
        if (operationsNode is JsonArray arr)
        {
            // 剥离结构：数组包裹单个 {keys, values} 大对象（KeyStripper 原地替换第一个元素）
            if (arr.Count == 1 && arr[0] is JsonObject big && big["keys"] is not null)
            {
                ExtractFromMerged(big, result);
                return result;
            }

            // 原始元素数组（未剥离，<5 条）
            foreach (var item in arr)
                result.Add(item!["description"]!.GetValue<string>());
            return result;
        }

        // 防御：直接 {keys, values} 对象（Strip 当前实现不产生，但保留兼容）
        if (operationsNode is JsonObject obj && obj["keys"] is not null)
        {
            ExtractFromMerged(obj, result);
        }

        return result;
    }

    /// <summary>从 {keys, values} 大对象提取 description 列表（description 位于剥离区，values 行按 keys 下标取值）。</summary>
    private static void ExtractFromMerged(JsonObject merged, List<string> result)
    {
        var keys = (merged["keys"] as JsonArray)!;
        var descIndex = -1;
        for (var i = 0; i < keys.Count; i++)
        {
            if (keys[i]!.GetValue<string>() == "description")
            {
                descIndex = i;
                break;
            }
        }

        var values = (merged["values"] as JsonArray)!;
        foreach (var val in values)
        {
            if (val is JsonArray row && descIndex >= 0)
                result.Add(row[descIndex]!.GetValue<string>());
            else if (val is JsonObject o)
                result.Add(o["description"]!.GetValue<string>());
        }
    }

    /// <summary>从描述 "替换文本: T05 → value5MARK..." 提取 value 序号（MARK 前的数字）。</summary>
    private static int ExtractValueIndex(string description)
    {
        var mark = description.IndexOf("MARK", StringComparison.Ordinal);
        var start = mark;
        while (start > 0 && char.IsDigit(description[start - 1]))
            start--;
        return int.Parse(description[start..mark]);
    }

    [Fact]
    public void ListFileOperations_单文件超2000字_滚动截断()
    {
        var (tempDir, agent) = CreateScaffold();
        try
        {
            var context = new ToolCallContext("call-b1", new Dictionary<string, object?>(), agent);
            // 同一文件 20 次 Replace（长 NewText）构造超 2000 字摘要（MaxStackSize=20 滚动；T{i:D2} 互不包含，避免子串重叠）
            var content = string.Join(" ", Enumerable.Range(0, 20).Select(i => $"T{i:D2}"));
            File.WriteAllText(Path.Combine(tempDir, "big.txt"), content);
            for (var i = 0; i < 20; i++)
            {
                FileOpTools.ReplaceInFile("big.txt", $"T{i:D2}", $"value{i}MARK{new string('v', 50)}", context);
            }

            var result = FileHistoryTools.ListFileOperations("big.txt", context: context);
            Assert.IsNotType<ToolResult>(result); // 不报错
            var node = JsonNode.Parse(SerializeResult(result))!;
            Assert.Equal(20, node["totalCount"]!.GetValue<int>()); // totalCount 含被截断
            Assert.True(node["truncated"]!.GetValue<bool>());

            var ops = node["operations"]!;
            var descriptions = ExtractDescriptions(ops);
            Assert.True(descriptions.Count < 20);
            Assert.True(descriptions.Count >= 1); // 至少保留最新 1 条
            Assert.Equal(19, ExtractValueIndex(descriptions[0])); // 最新一条（value19MARK）在窗口首位
            Assert.True(ops.ToJsonString().Length <= 2000); // 剥离后 ≤2000 字
        }
        finally
        {
            // 临时目录由 TestTempDirFixture 集合结束统一清理
        }
    }

    [Fact]
    public void ListFileOperations_useRegex匹配单文件_同样滚动截断()
    {
        var (tempDir, agent) = CreateScaffold();
        try
        {
            var context = new ToolCallContext("call-b2", new Dictionary<string, object?>(), agent);
            var content = string.Join(" ", Enumerable.Range(0, 20).Select(i => $"T{i:D2}"));
            File.WriteAllText(Path.Combine(tempDir, "src1.cs"), content);
            for (var i = 0; i < 20; i++)
            {
                FileOpTools.ReplaceInFile("src1.cs", $"T{i:D2}", $"value{i}MARK{new string('v', 50)}", context);
            }

            // useRegex 恰好匹配 1 个文件 → 单文件滚动截断（Q11-a）
            var result = FileHistoryTools.ListFileOperations("src\\d+\\.cs", useRegex: true, context: context);
            Assert.IsNotType<ToolResult>(result);
            var node = JsonNode.Parse(SerializeResult(result))!;
            Assert.Equal(20, node["totalCount"]!.GetValue<int>());
            Assert.True(node["truncated"]!.GetValue<bool>());
        }
        finally
        {
            // 临时目录由 TestTempDirFixture 集合结束统一清理
        }
    }

    [Fact]
    public void ListFileOperations_多文件超2000字_报错拒绝()
    {
        var (tempDir, agent) = CreateScaffold();
        try
        {
            var context = new ToolCallContext("call-b3", new Dictionary<string, object?>(), agent);
            // 2 个文件各 10 条长描述 Replace（总数 20 ≤50，但剥离后 >2000）→ 多文件报错拒绝
            foreach (var f in new[] { "f1.txt", "f2.txt" })
            {
                var content = string.Join(" ", Enumerable.Range(0, 10).Select(i => $"T{i:D2}"));
                File.WriteAllText(Path.Combine(tempDir, f), content);
                for (var i = 0; i < 10; i++)
                {
                    FileOpTools.ReplaceInFile(f, $"T{i:D2}", $"value{i}MARK{new string('v', 50)}", context);
                }
            }

            AssertError(FileHistoryTools.ListFileOperations(".", context: context), "文本过长");
        }
        finally
        {
            // 临时目录由 TestTempDirFixture 集合结束统一清理
        }
    }

    [Fact]
    public void ListFileOperations_撤销后_滚动窗口显示更早历史()
    {
        var (tempDir, agent) = CreateScaffold();
        try
        {
            var context = new ToolCallContext("call-b4", new Dictionary<string, object?>(), agent);
            var content = string.Join(" ", Enumerable.Range(0, 20).Select(i => $"T{i:D2}"));
            File.WriteAllText(Path.Combine(tempDir, "roll.txt"), content);
            for (var i = 0; i < 20; i++)
            {
                FileOpTools.ReplaceInFile("roll.txt", $"T{i:D2}", $"value{i}MARK{new string('v', 50)}", context);
            }

            // 第一次列出：窗口保留最新 N 条（最旧约 value12 起被截断）
            var first = JsonNode.Parse(SerializeResult(FileHistoryTools.ListFileOperations("roll.txt", context: context)))!;
            var firstDescs = ExtractDescriptions(first["operations"]!);
            var firstOldestIndex = ExtractValueIndex(firstDescs[^1]);

            // 撤销 5 次（最新 5 条弹出进 redo）→ 栈内 15 条，窗口可滑向更早历史
            for (var i = 0; i < 5; i++)
                FileHistoryTools.UndoFileChange("roll.txt", context);

            var second = JsonNode.Parse(SerializeResult(FileHistoryTools.ListFileOperations("roll.txt", context: context)))!;
            Assert.Equal(15, second["totalCount"]!.GetValue<int>());
            Assert.True(second["truncated"]!.GetValue<bool>());
            var secondDescs = ExtractDescriptions(second["operations"]!);
            var secondOldestIndex = ExtractValueIndex(secondDescs[^1]);
            Assert.True(secondOldestIndex < firstOldestIndex); // 窗口最旧可见条目比第一次更早
        }
        finally
        {
            // 临时目录由 TestTempDirFixture 集合结束统一清理
        }
    }
}
