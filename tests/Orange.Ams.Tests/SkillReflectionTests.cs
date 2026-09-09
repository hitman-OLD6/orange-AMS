using System.Text;

using Orange.Ams.Skills;
using Orange.Ams.Tools;
using Orange.Ams.Tools.BuiltIn;
using Orange.Ams.Tests.TestHelpers;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// Skill 自生成机制测试——覆盖 skill 反思闭环核心路径：
/// ReflectionWrapping 包装格式、SkillReflectionTools（CreateSkill 新建/重名拒绝/窗口注入、
/// ReplaceInSkill/WriteSkill 直写盘+窗口同步、CloseSkillEdit）、SkillModule 反思模式包装、
/// ReflectorRole 白名单含 skill 工具。
/// </summary>
[Collection("ams-tests")]
public class SkillReflectionTests
{
    private readonly TestTempDirFixture _fixture;

    public SkillReflectionTests(TestTempDirFixture fixture)
    {
        _fixture = fixture;
    }

    // ═══════════════ ReflectionWrapping 包装格式 ═══════════════

    [Fact]
    public void ReflectionWrapping_输出首尾隔断与XML标签()
    {
        var wrapped = ReflectionWrapping.Wrap("skill", new Dictionary<string, string>
        {
            ["id"] = "TestSkill",
            ["name"] = "测试skill",
        }, "正文内容");

        Assert.StartsWith("======\n", wrapped);
        Assert.EndsWith("======\n", wrapped);
        Assert.Contains("<skill id=\"TestSkill\" name=\"测试skill\">\n", wrapped);
        Assert.Contains("正文内容\n</skill>\n", wrapped);
    }

    // ═══════════════ SkillReflectionTools：CreateSkill ═══════════════

    [Fact]
    public void CreateSkill_新建_写入frontMatter_打开编辑窗口()
    {
        var root = NewRoot();
        try
        {
            var agent = TestAgentFactory.CreateWithWorkspaceRoot(root);
            var context = NewContext(agent);
            var skillId = "S" + Guid.NewGuid().ToString("N")[..8];

            var result = SkillReflectionTools.CreateSkill(skillId, "测试skill", "用于测试的skill", "工作流程正文", context);
            Assert.Equal(ToolResultStatus.Success, result.Status);

            // 文件写入 .ams/skills/{skillId}/SKILL.md（文件夹形态，front matter + 正文）
            var filePath = Path.Combine(root, ".ams", "skills", skillId, "SKILL.md");
            Assert.True(File.Exists(filePath));
            var content = File.ReadAllText(filePath);
            Assert.Contains($"name: 测试skill", content);
            Assert.Contains($"description: 用于测试的skill", content);
            Assert.Contains("工作流程正文", content);

            // 编辑窗口已注册（注入全文；ADR 0041：编辑工具静态化，不再经模块贡献可见性）
            var module = Assert.Single(agent.GetModules<SkillEditModule>());
            Assert.Equal(skillId, module!.SkillId);
            Assert.Contains("工作流程正文", module.Content);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public void CreateSkill_重名_拒绝创建()
    {
        var root = NewRoot();
        try
        {
            var agent = TestAgentFactory.CreateWithWorkspaceRoot(root);
            var context = NewContext(agent);
            var skillId = "S" + Guid.NewGuid().ToString("N")[..8];

            // 首次创建成功
            Assert.Equal(ToolResultStatus.Success,
                SkillReflectionTools.CreateSkill(skillId, "a", "b", "内容", context).Status);

            // 重名拒绝
            var second = SkillReflectionTools.CreateSkill(skillId, "a", "b", "新内容", context);
            Assert.Equal(ToolResultStatus.Error, second.Status);
            Assert.Contains("已存在", second.ErrorMessage ?? "");
            Assert.Contains("ReplaceInSkill", second.ErrorMessage ?? "");

            // 原文件未被覆盖
            var filePath = Path.Combine(root, ".ams", "skills", skillId, "SKILL.md");
            Assert.Contains("内容", File.ReadAllText(filePath));
            Assert.DoesNotContain("新内容", File.ReadAllText(filePath));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    // ═══════════════ SkillReflectionTools：ReplaceInSkill / WriteSkill / CloseSkillEdit ═══════════════

    [Fact]
    public void ReplaceInSkill_直写盘_窗口同步()
    {
        var root = NewRoot();
        try
        {
            var agent = TestAgentFactory.CreateWithWorkspaceRoot(root);
            var context = NewContext(agent);
            var skillId = "S" + Guid.NewGuid().ToString("N")[..8];

            SkillReflectionTools.CreateSkill(skillId, "测试skill", "desc", "第一步 做A\n第二步 做B", context);

            var result = SkillReflectionTools.ReplaceInSkill(skillId, "做B", "做C", context);
            Assert.Equal(ToolResultStatus.Success, result.Status);

            // 直写盘
            var fileContent = File.ReadAllText(Path.Combine(root, ".ams", "skills", skillId, "SKILL.md"));
            Assert.Contains("做C", fileContent);
            Assert.DoesNotContain("做B", fileContent);

            // 窗口同步（更新为替换后全文）
            var module = Assert.Single(agent.GetModules<SkillEditModule>());
            Assert.Contains("做C", module!.Content);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public void ReplaceInSkill_不唯一_报错()
    {
        var root = NewRoot();
        try
        {
            var agent = TestAgentFactory.CreateWithWorkspaceRoot(root);
            var context = NewContext(agent);
            var skillId = "S" + Guid.NewGuid().ToString("N")[..8];

            SkillReflectionTools.CreateSkill(skillId, "测试skill", "desc", "重复词 重复词", context);

            var result = SkillReflectionTools.ReplaceInSkill(skillId, "重复词", "X", context);
            Assert.Equal(ToolResultStatus.Error, result.Status);
            Assert.Contains("不唯一", result.ErrorMessage ?? "");
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public void WriteSkill_保留frontMatter重写正文()
    {
        var root = NewRoot();
        try
        {
            var agent = TestAgentFactory.CreateWithWorkspaceRoot(root);
            var context = NewContext(agent);
            var skillId = "S" + Guid.NewGuid().ToString("N")[..8];

            SkillReflectionTools.CreateSkill(skillId, "测试skill", "desc", "旧正文", context);

            var result = SkillReflectionTools.WriteSkill(skillId, "新正文内容", context);
            Assert.Equal(ToolResultStatus.Success, result.Status);

            var fileContent = File.ReadAllText(Path.Combine(root, ".ams", "skills", skillId, "SKILL.md"));
            Assert.Contains("name: 测试skill", fileContent);   // front matter 保留
            Assert.Contains("description: desc", fileContent); // front matter 保留
            Assert.Contains("新正文内容", fileContent);
            Assert.DoesNotContain("旧正文", fileContent);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public void ReplaceInSkill_CRLF文件_双变体匹配且保持行尾()
    {
        var root = NewRoot();
        try
        {
            var agent = TestAgentFactory.CreateWithWorkspaceRoot(root);
            var context = NewContext(agent);
            var skillId = "S" + Guid.NewGuid().ToString("N")[..8];
            var filePath = Path.Combine(root, ".ams", "skills", skillId + ".md");
            Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);

            // 预置 CRLF skill 文件（模拟外部创建/编辑的 CRLF 文件）
            File.WriteAllText(filePath,
                "---\r\nname: 测试skill\r\ndescription: desc\r\n---\r\n\r\n第一步 做A\r\n第二步 做B\r\n",
                new UTF8Encoding(false));

            // LF 的 oldText 应能匹配 CRLF 文件（归一化变体）
            var result = SkillReflectionTools.ReplaceInSkill(skillId, "第二步 做B", "第二步 做C", context);
            Assert.Equal(ToolResultStatus.Success, result.Status);

            var content = File.ReadAllText(filePath);
            Assert.Contains("第二步 做C", content);
            // 行尾保持 CRLF（所有换行均为 \r\n，无裸 \n）
            Assert.DoesNotContain("\n", content.Replace("\r\n", ""));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public void WriteSkill_CRLF文件_保持原始行尾()
    {
        var root = NewRoot();
        try
        {
            var agent = TestAgentFactory.CreateWithWorkspaceRoot(root);
            var context = NewContext(agent);
            var skillId = "S" + Guid.NewGuid().ToString("N")[..8];
            var filePath = Path.Combine(root, ".ams", "skills", skillId + ".md");
            Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);

            File.WriteAllText(filePath,
                "---\r\nname: 测试skill\r\ndescription: desc\r\n---\r\n\r\n旧正文\r\n",
                new UTF8Encoding(false));

            var result = SkillReflectionTools.WriteSkill(skillId, "新正文\n第二行", context);
            Assert.Equal(ToolResultStatus.Success, result.Status);

            var content = File.ReadAllText(filePath);
            Assert.Contains("新正文", content);
            // 写入的 LF 内容被归一化到文件原始 CRLF 行尾
            Assert.Contains("\r\n", content);
            Assert.DoesNotContain("\n", content.Replace("\r\n", ""));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public void CloseSkillEdit_移除窗口()
    {
        var root = NewRoot();
        try
        {
            var agent = TestAgentFactory.CreateWithWorkspaceRoot(root);
            var context = NewContext(agent);
            var skillId = "S" + Guid.NewGuid().ToString("N")[..8];

            SkillReflectionTools.CreateSkill(skillId, "测试skill", "desc", "内容", context);
            Assert.Single(agent.GetModules<SkillEditModule>());

            var result = SkillReflectionTools.CloseSkillEdit(skillId, context);
            Assert.Equal(ToolResultStatus.Success, result.Status);
            Assert.Empty(agent.GetModules<SkillEditModule>());

            // 文件保留
            Assert.True(File.Exists(Path.Combine(root, ".ams", "skills", skillId, "SKILL.md")));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    // ═══════════════ SkillReflectionTools：文件夹形态（多文件 skill） ═══════════════

    [Fact]
    public void CreateSkill_嵌套路径_创建文件夹SKILL()
    {
        var root = NewRoot();
        try
        {
            var agent = TestAgentFactory.CreateWithWorkspaceRoot(root);
            var context = NewContext(agent);
            var id = "nested" + Guid.NewGuid().ToString("N")[..8];
            var skillId = $"a/{id}";

            var result = SkillReflectionTools.CreateSkill(skillId, "嵌套skill", "desc", "正文", context);
            Assert.Equal(ToolResultStatus.Success, result.Status);

            var filePath = Path.Combine(root, ".ams", "skills", "a", id, "SKILL.md");
            Assert.True(File.Exists(filePath));
            Assert.Contains("嵌套skill", File.ReadAllText(filePath));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Theory]
    [InlineData("../evil")]
    [InlineData("C:\\evil")]
    [InlineData("a//b")]
    [InlineData("a?b")]
    [InlineData("a/..")]
    [InlineData(".")]
    public void CreateSkill_非法skillId_拒绝(string skillId)
    {
        var root = NewRoot();
        try
        {
            var agent = TestAgentFactory.CreateWithWorkspaceRoot(root);
            var context = NewContext(agent);

            var result = SkillReflectionTools.CreateSkill(skillId, "n", "d", "内容", context);
            Assert.Equal(ToolResultStatus.Error, result.Status);
            Assert.Contains("skillId", result.ErrorMessage ?? "");
            Assert.DoesNotContain("已存在", result.ErrorMessage ?? ""); // 是非法校验而非撞名
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public void CreateSkill_平铺文件已存在_拒绝创建文件夹skill()
    {
        var root = NewRoot();
        try
        {
            var agent = TestAgentFactory.CreateWithWorkspaceRoot(root);
            var context = NewContext(agent);
            var skillId = "S" + Guid.NewGuid().ToString("N")[..8];

            // 预置平铺 skill 文件
            var skillsDir = Path.Combine(root, ".ams", "skills");
            Directory.CreateDirectory(skillsDir);
            File.WriteAllText(Path.Combine(skillsDir, skillId + ".md"), "---\nname: x\ndescription: y\n---\n\n旧内容");

            var result = SkillReflectionTools.CreateSkill(skillId, "n", "d", "内容", context);
            Assert.Equal(ToolResultStatus.Error, result.Status);
            Assert.Contains("已存在", result.ErrorMessage ?? "");

            // 文件夹未创建
            Assert.False(File.Exists(Path.Combine(skillsDir, skillId, "SKILL.md")));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public void ReplaceInSkill_文件夹skill_编辑可用()
    {
        var root = NewRoot();
        try
        {
            var agent = TestAgentFactory.CreateWithWorkspaceRoot(root);
            var context = NewContext(agent);
            var skillId = "S" + Guid.NewGuid().ToString("N")[..8];

            SkillReflectionTools.CreateSkill(skillId, "测试skill", "desc", "第一步 做A\n第二步 做B", context);
            var filePath = Path.Combine(root, ".ams", "skills", skillId, "SKILL.md");
            Assert.True(File.Exists(filePath));

            var result = SkillReflectionTools.ReplaceInSkill(skillId, "做B", "做C", context);
            Assert.Equal(ToolResultStatus.Success, result.Status);
            Assert.Contains("做C", File.ReadAllText(filePath));
            Assert.DoesNotContain("做B", File.ReadAllText(filePath));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    // ═══════════════ SkillModule 反思模式包装 ═══════════════

    [Fact]
    public void SkillModule_反思模式_注入隔断XML包装()
    {
        var root = NewRoot();
        try
        {
            var agent = TestAgentFactory.CreateWithWorkspaceRoot(root);
            EnableReflectionMode(agent);

            var module = new SkillModule("TestSkill", "测试skill", "工作流程内容");
            module.Register(agent);

            var container = module.Build(new ContextOperationContainer(), new BuildContext());
            var text = ExtractFirstFragment(container);

            Assert.StartsWith("======\n", text);
            Assert.Contains("<skill id=\"TestSkill\" name=\"测试skill\">\n", text);
            Assert.Contains("工作流程内容\n</skill>\n", text);
            Assert.Contains("======", text);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public void SkillModule_非反思模式_与现有一致()
    {
        var root = NewRoot();
        try
        {
            var agent = TestAgentFactory.CreateWithWorkspaceRoot(root);

            var module = new SkillModule("TestSkill", "测试skill", "工作流程内容");
            module.Register(agent);

            var container = module.Build(new ContextOperationContainer(), new BuildContext());
            var text = ExtractFirstFragment(container);

            Assert.Contains("## Skill: 测试skill", text);
            Assert.Contains("Skill ID: TestSkill", text);
            Assert.DoesNotContain("======", text);
            Assert.DoesNotContain("<skill", text);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    // ═══════════════ ReflectorRole 白名单 ═══════════════

    [Fact]
    public void ReflectorRole_白名单含skill工具()
    {
        BuiltInDefinitions.RegisterAll();
        var definition = RoleDefinitionRegistry.Get("ReflectorRole");
        Assert.NotNull(definition);

        Assert.Contains("skill_CreateSkill", definition!.AllowedToolNames);
        Assert.Contains("skill_ReplaceInSkill", definition.AllowedToolNames);
        Assert.Contains("skill_WriteSkill", definition.AllowedToolNames);
        Assert.Contains("skill_CloseSkillEdit", definition.AllowedToolNames);
    }

    // ═══════════════ 辅助 ═══════════════

    private string NewRoot()
        => _fixture.CreateTempDir("ams-skill");

    private static void DeleteRoot(string root)
    {
        // 临时目录由 TestTempDirFixture 集合结束统一清理
    }

    /// <summary>开启反思模式（agent 级特例覆盖 reflectionMode=true + Remerge）。</summary>
    private static void EnableReflectionMode(Agent agent)
    {
        var cfg = new TestConfigBase("ConfigModule");
        cfg.SetValue("reflectionMode", true);
        agent.Config!.SetAgentOverride("ConfigModule", cfg);
        agent.Config.ConfigSystem?.Remerge();
    }

    private static ToolCallContext NewContext(Agent agent)
        => new("call-1", new Dictionary<string, object?>(), agent);

    private static string ExtractFirstFragment(ContextOperationContainer container)
    {
        var inject = Assert.Single(container.Operations.OfType<InjectOperation>());
        return inject.Entry.ToMessages()[0].Fragments[0].Content;
    }
}
