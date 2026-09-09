using Xunit;

namespace Orange.Ams.Tests.TestHelpers;

/// <summary>
/// 测试临时目录集合定义——所有使用临时目录的测试类标注 [Collection("ams-tests")]。
/// 集合内最后一个测试完成后，xUnit 自动释放 <see cref="TestTempDirFixture"/>，统一清理全部临时文件。
/// </summary>
[CollectionDefinition("ams-tests")]
public class TestTempDirCollection : ICollectionFixture<TestTempDirFixture>
{
    // 集合 fixture：仅声明，不含测试方法
}

/// <summary>
/// 测试临时目录管理器（虚拟测试目录）。
/// 构造时在 %TEMP%\ams-tests\{guid}\ 下创建统一虚拟根，所有测试临时文件经 <see cref="CreateTempDir"/>
/// 创建于虚拟根之下；<see cref="Dispose"/> 递归删除整个虚拟根，实现"单一 dispose 清理所有"。
/// </summary>
public sealed class TestTempDirFixture : IDisposable
{
    /// <summary>虚拟根目录路径（%TEMP%\ams-tests\{guid:N}\）。</summary>
    public string Root { get; }

    public TestTempDirFixture()
    {
        Root = Path.Combine(Path.GetTempPath(), "ams-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    /// <summary>在虚拟根下创建唯一子目录，返回其路径。</summary>
    public string CreateTempDir(string prefix = "dir")
    {
        var dir = Path.Combine(Root, prefix + "-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    public void Dispose()
    {
        try { Directory.Delete(Root, recursive: true); } catch { /* 清理失败不掩盖测试结果 */ }
    }
}
