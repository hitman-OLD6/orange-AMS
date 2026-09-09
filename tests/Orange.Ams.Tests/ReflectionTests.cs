using System.Text.Json;

using Orange.Ams.Assets;
using Orange.Ams.Serialization;
using Orange.Ams.Tools;
using Orange.Ams.Tools.BuiltIn;
using Orange.Ams.Tests.TestHelpers;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 反思者角色测试——覆盖提示词优化闭环核心路径：
/// ReflectorRole 定义注册、特制编辑工具流程（打开生成草稿 → 替换 → 定稿版本递增）、
/// 兜底片段编辑门控、ReflectionAgentFactory 反思 agent 生成（Role 切换 + 反思模式 + 反思对象注入）。
/// </summary>
[Collection("ams-tests")]
public class ReflectionTests
{
    private readonly TestTempDirFixture _fixture;
    private static readonly JsonSerializerOptions JsonOpts = DefinitionsJsonOptions.Options;

    public ReflectionTests(TestTempDirFixture fixture)
    {
        _fixture = fixture;
    }

    // ═══════════════ ReflectorRole 定义 ═══════════════

    [Fact]
    public void ReflectorRole_已注册_白名单含编辑工具不含业务工具()
    {
        BuiltInDefinitions.RegisterAll();
        var definition = RoleDefinitionRegistry.Get("ReflectorRole");
        Assert.NotNull(definition);
        Assert.Equal("提示词反思者", definition!.Name);

        Assert.Contains("reflection_OpenPromptFragment", definition.AllowedToolNames);
        Assert.Contains("reflection_ReplaceInPromptFragment", definition.AllowedToolNames);
        Assert.Contains("reflection_RewritePromptFragment", definition.AllowedToolNames);
        Assert.Contains("reflection_CommitPromptDraft", definition.AllowedToolNames);
        Assert.Contains("reflection_FinishReflection", definition.AllowedToolNames);

        // 不含业务/委托工具
        Assert.DoesNotContain("delegation_SubmitDelegation", definition.AllowedToolNames);
        Assert.DoesNotContain("delegation_SubmitReport", definition.AllowedToolNames);
        Assert.Empty(definition.AllowedDelegationTypes);
    }

    // ═══════════════ 特制编辑工具流程（打开 → 替换 → 定稿）═══════════════

    [Fact]
    public void ReflectionTools_打开生成草稿_替换_定稿版本递增()
    {
        var root = NewRoot();
        try
        {
            var promptsDir = PrepareManager(root, "TestRole", "原始内容");
            var agent = TestAgentFactory.Create();
            var context = NewContext(agent);

            // 打开 → 生成草稿（= 当前生效内容）
            var open = ReflectionTools.OpenPromptFragment("TestRole", context);
            Assert.Equal(ToolResultStatus.Success, open.Status);
            Assert.Equal("原始内容", PromptFragmentManager.Instance.GetText("TestRole")); // 草稿优先

            // 编辑窗口模块已注册（编辑工具可见）
            Assert.Single(agent.GetModules<PromptFragmentWindowModule>());

            // 替换草稿
            var replace = ReflectionTools.ReplaceInPromptFragment("TestRole", "原始", "优化后", context);
            Assert.Equal(ToolResultStatus.Success, replace.Status);
            Assert.Equal("优化后内容", PromptFragmentManager.Instance.GetText("TestRole"));

            // 定稿 → 版本递增（1.0.1 → 1.0.2），草稿清空，窗口移除
            var commit = ReflectionTools.CommitPromptDraft("TestRole", context);
            Assert.Equal(ToolResultStatus.Success, commit.Status);
            Assert.Equal("优化后内容", PromptFragmentManager.Instance.GetText("TestRole"));
            Assert.Empty(agent.GetModules<PromptFragmentWindowModule>());

            var file = LoadFragment(promptsDir, "TestRole");
            Assert.Equal(2, file.Versions.Count);
            Assert.Equal("1.0.1", file.Versions[0].Version);
            Assert.Equal("1.0.2", file.Versions[1].Version);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public void ReflectionTools_未打开窗口_替换被拒绝()
    {
        var root = NewRoot();
        try
        {
            PrepareManager(root, "TestRole", "内容");
            var agent = TestAgentFactory.Create();
            var context = NewContext(agent);

            var replace = ReflectionTools.ReplaceInPromptFragment("TestRole", "a", "b", context);
            Assert.Equal(ToolResultStatus.Error, replace.Status);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public void ReflectionTools_兜底片段_不可打开编辑()
    {
        var root = NewRoot();
        try
        {
            // 未注册来源 → 兜底（Editable=false）
            PromptFragmentManager.Instance.Configure(root, "builtin-1.0");
            PromptFragmentManager.Instance.ClearSources();
            PromptFragmentManager.Instance.ClearCache();

            var agent = TestAgentFactory.Create();
            var context = NewContext(agent);

            // 兜底片段（如 AdapterRole 内置兜底）拒绝打开
            var open = ReflectionTools.OpenPromptFragment("AdapterRole", context);
            Assert.Equal(ToolResultStatus.Error, open.Status);
            Assert.Contains("不可编辑", open.ErrorMessage ?? "");
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    // ═══════════════ ReflectionAgentFactory 反思 agent 生成 ═══════════════

    [Fact]
    public void ReflectionAgentFactory_从归档生成反思agent_Role切换_反思模式_反思对象注入()
    {
        var store = TestAgentFactory.TestStore;
        var sourceAgent = TestAgentFactory.Create();

        try
        {
            // 归档源 agent（保持活跃，验证反思 agent 强制新 Id 不与活跃主 agent 冲突）
            var archiveId = sourceAgent.Archive!.ArchiveSystem!.Archive(sourceAgent, ArchiveReason.ExternalRequest);
            Assert.False(string.IsNullOrEmpty(archiveId));

            // 生成反思 agent（toolSourceAgent = 活跃的源 agent）
            var reflector = ReflectionAgentFactory.Create(archiveId, store, sourceAgent);
            try
            {
                // Role 已切为 ReflectorRole
                Assert.Equal("ReflectorRole", reflector.Role!.RoleId);

                // 反思模式开启（agent 级配置）
                Assert.True(reflector.Config!.ReflectionMode);

                // 反思对象注入（原 Role = GeneralBusinessRole）
                var subject = reflector.GetModule<ReflectSubjectModule>();
                Assert.NotNull(subject);
                Assert.Equal("GeneralBusinessRole", subject!.OriginalRoleId);

                // 反思 agent 强制新 Id：与活跃源 agent 不冲突
                Assert.NotEqual(sourceAgent.Id, reflector.Id);

                // 反思 agent 注册 AgentRegistry（FlowMonitor 树"未分配活跃 agent 作为根节点"→ UI 树显示）
                Assert.NotNull(AgentRegistry.Get(reflector.Id));
            }
            finally
            {
                if (!reflector.IsDestroyed)
                    reflector.Destroy();
            }
        }
        finally
        {
            if (!sourceAgent.IsDestroyed)
                sourceAgent.Destroy();
        }
    }

    // ═══════════════ 辅助 ═══════════════

    private string NewRoot()
        => _fixture.CreateTempDir("ams-reflect");

    private static void DeleteRoot(string root)
    {
        // 临时目录由 TestTempDirFixture 集合结束统一清理
    }

    /// <summary>配置管理器（临时目录）+ 注册 TestRole 来源 + 写片段文件，返回 prompts 目录。</summary>
    private static string PrepareManager(string root, string fragmentId, string content)
    {
        var promptsDir = Path.Combine(root, "prompts");
        PromptFragmentManager.Instance.Configure(root, "builtin-1.0");
        PromptFragmentManager.Instance.RegisterAssetPrompts("v1", promptsDir, AssetVersion.Parse("1.0"), new[] { fragmentId });
        WriteFragment(promptsDir, fragmentId, content);
        return promptsDir;
    }

    private static void WriteFragment(string promptsDir, string fragmentId, string content)
    {
        Directory.CreateDirectory(promptsDir);
        var file = new PromptFragmentFile
        {
            Id = fragmentId,
            Name = "测试片段",
            Versions = { new FragmentVersion { Version = "1.0.1", Content = content } },
        };
        File.WriteAllText(Path.Combine(promptsDir, fragmentId + ".json"), JsonSerializer.Serialize(file, JsonOpts));
    }

    private static PromptFragmentFile LoadFragment(string promptsDir, string fragmentId)
        => JsonSerializer.Deserialize<PromptFragmentFile>(File.ReadAllText(Path.Combine(promptsDir, fragmentId + ".json")), JsonOpts)!;

    private static ToolCallContext NewContext(Agent agent)
        => new("call-1", new Dictionary<string, object?>(), agent);
}
