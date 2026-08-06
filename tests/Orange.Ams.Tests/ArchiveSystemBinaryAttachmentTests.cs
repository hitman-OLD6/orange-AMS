using Xunit;

namespace Orange.Ams.Tests;

public sealed class ArchiveSystemBinaryAttachmentTests : IDisposable
{
    private readonly string _tmpDir;

    public ArchiveSystemBinaryAttachmentTests()
    {
        _tmpDir = Path.Combine(Path.GetTempPath(), $"archive_binary_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tmpDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tmpDir, recursive: true); } catch { }
    }

    [Fact]
    public void SaveAndLoad_RoundTrip()
    {
        var archiveBaseDir = Path.Combine(_tmpDir, "archives");
        var archiveId = "test-agent#1";
        var relativePath = "tkb/test-agent.db";
        var sourcePath = Path.Combine(_tmpDir, "source.db");

        // 创建源文件
        File.WriteAllText(sourcePath, "test binary content");

        // 保存
        Systems.ArchiveSystem.SaveBinaryAttachment(archiveBaseDir, archiveId, relativePath, sourcePath);

        // 验证目标文件存在
        var destPath = Path.Combine(archiveBaseDir, archiveId, "tkb", "test-agent.db");
        Assert.True(File.Exists(destPath));
        Assert.Equal("test binary content", File.ReadAllText(destPath));

        // 加载回来
        var targetPath = Path.Combine(_tmpDir, "restored.db");
        Systems.ArchiveSystem.LoadBinaryAttachment(archiveBaseDir, archiveId, relativePath, targetPath);

        Assert.True(File.Exists(targetPath));
        Assert.Equal("test binary content", File.ReadAllText(targetPath));
    }

    [Fact]
    public void SaveBinaryAttachment_SourceNotExists_Throws()
    {
        Assert.Throws<FileNotFoundException>(() =>
            Systems.ArchiveSystem.SaveBinaryAttachment(
                _tmpDir, "archive#1", "file.db", Path.Combine(_tmpDir, "nonexistent.db")));
    }

    [Fact]
    public void Path_Traversal_Rejected_Save()
    {
        var sourcePath = Path.Combine(_tmpDir, "safe.db");
        File.WriteAllText(sourcePath, "safe");

        Assert.Throws<ArgumentException>(() =>
            Systems.ArchiveSystem.SaveBinaryAttachment(
                _tmpDir, "archive#1", "../escape.db", sourcePath));
    }

    [Fact]
    public void Path_Traversal_Rejected_Load()
    {
        Assert.Throws<ArgumentException>(() =>
            Systems.ArchiveSystem.LoadBinaryAttachment(
                _tmpDir, "archive#1", "../escape.db", Path.Combine(_tmpDir, "out.db")));
    }

    [Fact]
    public void LoadBinaryAttachment_SourceNotExists_Throws()
    {
        Assert.Throws<FileNotFoundException>(() =>
            Systems.ArchiveSystem.LoadBinaryAttachment(
                _tmpDir, "archive#1", "nonexistent.db", Path.Combine(_tmpDir, "out.db")));
    }

    [Fact]
    public void Save_CreatesDirectories()
    {
        var archiveBaseDir = Path.Combine(_tmpDir, "deep", "nested");
        var sourcePath = Path.Combine(_tmpDir, "src.db");
        File.WriteAllText(sourcePath, "content");

        Systems.ArchiveSystem.SaveBinaryAttachment(archiveBaseDir, "agent#1", "sub/deep/file.db", sourcePath);

        var expected = Path.Combine(archiveBaseDir, "agent#1", "sub", "deep", "file.db");
        Assert.True(File.Exists(expected));
    }
}
