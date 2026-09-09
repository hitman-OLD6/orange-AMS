using Orange.Ams.Tools.BuiltIn;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// linter 项目上下文解析测试：csproj 发现/解析、编译单元枚举、global using 注入、引用集构建、跨项目分组。
/// </summary>
public class LintProjectContextTests
{
    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ams-lint-ctx-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDeleteDir(string dir)
    {
        try { Directory.Delete(dir, recursive: true); }
        catch { /* 忽略 */ }
    }

    // ═══════════════════════════════════════════
    //  csproj 发现与解析
    // ═══════════════════════════════════════════

    [Fact]
    public void FindProjectFile_向上查找最近csproj()
    {
        var dir = CreateTempDir();
        try
        {
            var csproj = Path.Combine(dir, "Proj.csproj");
            File.WriteAllText(csproj, "<Project Sdk=\"Microsoft.NET.Sdk\"></Project>");
            var sub = Path.Combine(dir, "src", "deep");
            Directory.CreateDirectory(sub);
            var file = Path.Combine(sub, "A.cs");

            Assert.Equal(Path.GetFullPath(csproj), LintProjectContext.FindProjectFile(file));
        }
        finally { TryDeleteDir(dir); }
    }

    [Fact]
    public void FindProjectFile_无csproj返回Null()
    {
        var dir = CreateTempDir();
        try
        {
            Assert.Null(LintProjectContext.FindProjectFile(Path.Combine(dir, "A.cs")));
        }
        finally { TryDeleteDir(dir); }
    }

    [Fact]
    public void ParseProject_解析关键字段()
    {
        var dir = CreateTempDir();
        try
        {
            var csproj = Path.Combine(dir, "Proj.csproj");
            File.WriteAllText(csproj, """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net8.0</TargetFramework>
                    <AssemblyName>MyLib</AssemblyName>
                    <ImplicitUsings>enable</ImplicitUsings>
                    <Nullable>enable</Nullable>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="Newtonsoft.Json" Version="13.0.3" />
                    <ProjectReference Include="..\Other\Other.csproj" />
                    <Using Include="System.Text.Json" />
                  </ItemGroup>
                </Project>
                """);

            var info = LintProjectContext.ParseProject(csproj);
            Assert.Equal("net8.0", info.TargetFramework);
            Assert.Equal("MyLib", info.AssemblyName);
            Assert.True(info.ImplicitUsings);
            Assert.True(info.NullableEnable);
            Assert.Contains(info.Packages, p => p.Name == "Newtonsoft.Json" && p.Version == "13.0.3");
            Assert.Single(info.ProjectReferences);
            Assert.Contains("System.Text.Json", info.UsingIncludes);
        }
        finally { TryDeleteDir(dir); }
    }

    [Fact]
    public void ParseProject_NullableDisable_反映到NullableEnable()
    {
        var dir = CreateTempDir();
        try
        {
            var csproj = Path.Combine(dir, "Proj.csproj");
            File.WriteAllText(csproj, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><Nullable>disable</Nullable></PropertyGroup></Project>");
            Assert.False(LintProjectContext.ParseProject(csproj).NullableEnable);
        }
        finally { TryDeleteDir(dir); }
    }

    // ═══════════════════════════════════════════
    //  编译单元枚举
    // ═══════════════════════════════════════════

    [Fact]
    public void EnumerateSources_排除嵌套子项目与binobj()
    {
        var dir = CreateTempDir();
        try
        {
            var rootCsproj = Path.Combine(dir, "Root.csproj");
            File.WriteAllText(rootCsproj, "<Project Sdk=\"Microsoft.NET.Sdk\"></Project>");
            var subProj = Path.Combine(dir, "sub");
            Directory.CreateDirectory(subProj);
            File.WriteAllText(Path.Combine(subProj, "Sub.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"></Project>");
            var binDir = Path.Combine(dir, "bin", "Debug");
            Directory.CreateDirectory(binDir);

            // 归属根项目的源码
            File.WriteAllText(Path.Combine(dir, "Root.cs"), "class Root { }");
            File.WriteAllText(Path.Combine(dir, "sub", "Nested.cs"), "namespace N { class Nested { } }"); // 子项目目录但无 csproj 归属？
            File.WriteAllText(Path.Combine(binDir, "Generated.cs"), "class G { }");

            var sources = LintProjectContext.EnumerateSources(rootCsproj);
            // bin/obj 下的 Generated.cs 排除；sub/Nested.cs 归属 sub 项目（因 sub 下有 Sub.csproj）→ 排除
            Assert.Contains(sources, s => s.EndsWith("Root.cs", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(sources, s => s.Contains("bin", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(sources, s => s.EndsWith("Nested.cs", StringComparison.OrdinalIgnoreCase));
        }
        finally { TryDeleteDir(dir); }
    }

    // ═══════════════════════════════════════════
    //  global using 注入
    // ═══════════════════════════════════════════

    [Fact]
    public void BuildGlobalUsingTree_默认集加UsingInclude()
    {
        var dir = CreateTempDir();
        try
        {
            var csproj = Path.Combine(dir, "Proj.csproj");
            File.WriteAllText(csproj, "<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup><Using Include=\"System.Text.Json\" /></ItemGroup></Project>");
            var info = LintProjectContext.ParseProject(csproj);
            var tree = LintProjectContext.BuildGlobalUsingTree(info);
            Assert.NotNull(tree);
            var text = tree!.ToString();
            Assert.Contains("global using System;", text);
            Assert.Contains("global using System.Text.Json;", text);
        }
        finally { TryDeleteDir(dir); }
    }

    [Fact]
    public void BuildGlobalUsingTree_ImplicitUsings禁用且无Using_返回Null()
    {
        var dir = CreateTempDir();
        try
        {
            var csproj = Path.Combine(dir, "Proj.csproj");
            File.WriteAllText(csproj, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><ImplicitUsings>disable</ImplicitUsings></PropertyGroup></Project>");
            var info = LintProjectContext.ParseProject(csproj);
            Assert.Null(LintProjectContext.BuildGlobalUsingTree(info));
        }
        finally { TryDeleteDir(dir); }
    }

    // ═══════════════════════════════════════════
    //  引用集构建
    // ═══════════════════════════════════════════

    [Fact]
    public void BuildReferences_含框架引用()
    {
        var refs = LintProjectContext.BuildReferences(new LintProjectInfo(
            "", "net10.0", "", true, true,
            Array.Empty<LintPackageReference>(), Array.Empty<string>(), Array.Empty<string>()));
        // 框架引用应包含 System.Runtime / System.Console 等 BCL 程序集
        Assert.NotEmpty(refs);
        Assert.Contains(refs, r => r.Display is not null && r.Display.Contains("System.Runtime", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void BuildReferences_不含自身程序集()
    {
        // 引用集不应包含 Orange.Ams 自身程序集（消除 CS0436 冲突根因）
        var refs = LintProjectContext.BuildReferences(new LintProjectInfo(
            "", "net10.0", "", true, true,
            Array.Empty<LintPackageReference>(), Array.Empty<string>(), Array.Empty<string>()));
        Assert.DoesNotContain(refs, r => r.Display is not null && r.Display.Contains("Orange.Ams", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void BuildReferences_ProjectReference缺失_收集源码补全()
    {
        // 目标项目未构建（无 bin）→ dll 缺失 → 收集到 missing 供编译单元源码补全（I-Q1 裁决）
        var root = CreateTempDir();
        try
        {
            var ifacesDir = Path.Combine(root, "Interfaces");
            Directory.CreateDirectory(ifacesDir);
            var ifacesCsproj = Path.Combine(ifacesDir, "Interfaces.csproj");
            File.WriteAllText(ifacesCsproj,
                "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework><AssemblyName>Interfaces</AssemblyName></PropertyGroup></Project>");
            File.WriteAllText(Path.Combine(ifacesDir, "I.cs"), "namespace Interfaces { public interface I { } }");

            var coreCsproj = Path.Combine(root, "Core.csproj");
            File.WriteAllText(coreCsproj,
                "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework><AssemblyName>Core</AssemblyName></PropertyGroup>" +
                "<ItemGroup><ProjectReference Include=\"Interfaces\\Interfaces.csproj\" /></ItemGroup></Project>");

            var info = LintProjectContext.ParseProject(coreCsproj);
            var missing = new List<string>();
            var refs = LintProjectContext.BuildReferences(info, missing);

            Assert.Contains(missing, m => m.EndsWith("Interfaces.csproj", StringComparison.OrdinalIgnoreCase));
            // dll 缺失时不引用任何 Interfaces.dll（避免与源码补全并存 → CS0436）
            Assert.DoesNotContain(refs, r => r.Display is not null && r.Display.Contains("Interfaces.dll", StringComparison.OrdinalIgnoreCase));
        }
        finally { TryDeleteDir(root); }
    }
}
