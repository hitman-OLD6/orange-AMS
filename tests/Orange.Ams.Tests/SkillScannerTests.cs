using Orange.Ams.Skills;
using Orange.Ams.Tests.TestHelpers;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// SkillScanner 文件夹化扫描规则测试——根平铺 md、文件夹 SKILL.md、嵌套、撞名冲突、非 SKILL 不注册。
/// </summary>
[Collection("ams-tests")]
public class SkillScannerTests
{
    private readonly TestTempDirFixture _fixture;

    public SkillScannerTests(TestTempDirFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task 扫描_文件夹SKILL_以目录名为skillId()
    {
        var root = NewRoot();
        try
        {
            var skillsDir = SkillsDir(root);
            Directory.CreateDirectory(Path.Combine(skillsDir, "git-workflow"));
            File.WriteAllText(Path.Combine(skillsDir, "git-workflow", "SKILL.md"),
                "---\nname: Git 工作流\ndescription: 标准流程\n---\n\n# 正文内容");

            await new SkillScanner(root).ScanAsync();

            var entry = SkillRegistry.Get("git-workflow") as FileSkillEntry;
            Assert.NotNull(entry);
            Assert.Equal("Git 工作流", entry!.Name);
            Assert.Contains("正文内容", entry.Content ?? "");
        }
        finally
        {
            Cleanup(root, "git-workflow");
        }
    }

    [Fact]
    public async Task 扫描_嵌套SKILL_skillId为相对路径()
    {
        var root = NewRoot();
        try
        {
            var skillsDir = SkillsDir(root);
            Directory.CreateDirectory(Path.Combine(skillsDir, "a", "b"));
            File.WriteAllText(Path.Combine(skillsDir, "a", "b", "SKILL.md"),
                "---\nname: B\ndescription: d\n---\n\n正文");

            await new SkillScanner(root).ScanAsync();

            var entry = SkillRegistry.Get("a/b") as FileSkillEntry;
            Assert.NotNull(entry);
            Assert.Equal("B", entry!.Name);
        }
        finally
        {
            Cleanup(root, "a/b");
        }
    }

    [Fact]
    public async Task 扫描_平铺与文件夹撞名_两者用完整相对路径()
    {
        var root = NewRoot();
        try
        {
            var skillsDir = SkillsDir(root);
            Directory.CreateDirectory(skillsDir);
            // 平铺 gw.md
            File.WriteAllText(Path.Combine(skillsDir, "gw.md"), "---\nname: 平铺\ndescription: d\n---\n\n平铺正文");
            // 文件夹 gw/SKILL.md（目录名 gw 与平铺文件名 gw 撞名）
            Directory.CreateDirectory(Path.Combine(skillsDir, "gw"));
            File.WriteAllText(Path.Combine(skillsDir, "gw", "SKILL.md"),
                "---\nname: 文件夹\ndescription: d\n---\n\n文件夹正文");

            await new SkillScanner(root).ScanAsync();

            // 平铺保持 gw，文件夹改为 gw/SKILL
            Assert.NotNull(SkillRegistry.Get("gw"));
            var folder = SkillRegistry.Get("gw/SKILL") as FileSkillEntry;
            Assert.NotNull(folder);
            Assert.Contains("文件夹正文", folder!.Content ?? "");
        }
        finally
        {
            Cleanup(root, "gw", "gw/SKILL");
        }
    }

    [Fact]
    public async Task 扫描_根平铺md_兼容旧结构()
    {
        var root = NewRoot();
        try
        {
            var skillsDir = SkillsDir(root);
            Directory.CreateDirectory(skillsDir);
            File.WriteAllText(Path.Combine(skillsDir, "api-guidelines.md"),
                "---\nname: API 设计\ndescription: d\n---\n\n正文");

            await new SkillScanner(root).ScanAsync();

            var entry = SkillRegistry.Get("api-guidelines") as FileSkillEntry;
            Assert.NotNull(entry);
            Assert.Equal("API 设计", entry!.Name);
        }
        finally
        {
            Cleanup(root, "api-guidelines");
        }
    }

    [Fact]
    public async Task 扫描_文件夹内非SKILLmd_不注册()
    {
        var root = NewRoot();
        try
        {
            var skillsDir = SkillsDir(root);
            Directory.CreateDirectory(Path.Combine(skillsDir, "git-workflow"));
            File.WriteAllText(Path.Combine(skillsDir, "git-workflow", "SKILL.md"),
                "---\nname: G\ndescription: d\n---\n\n正文");
            File.WriteAllText(Path.Combine(skillsDir, "git-workflow", "reference.md"), "辅助文档内容");

            await new SkillScanner(root).ScanAsync();

            Assert.NotNull(SkillRegistry.Get("git-workflow"));
            Assert.Null(SkillRegistry.Get("git-workflow/reference"));
        }
        finally
        {
            Cleanup(root, "git-workflow");
        }
    }

    // ── 辅助 ──

    private string NewRoot()
        => _fixture.CreateTempDir("ams-scan");

    private static string SkillsDir(string root)
        => Path.Combine(root, ".ams", "skills");

    private static void Cleanup(string root, params string[] skillIds)
    {
        foreach (var id in skillIds)
            SkillRegistry.Unregister(id);
        // 临时目录由 TestTempDirFixture 集合结束统一清理
    }
}
