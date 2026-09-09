using Orange.Ams.Serialization;
using Orange.Ams.Tests.TestHelpers;
using Orange.Ams.Tools;
using Orange.Ams.Tools.BuiltIn;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// Integration tests for file window overlap merging:
/// when two windows on the same file have overlapping line ranges,
/// the new (primary) window absorbs and removes the old window.
/// </summary>
[Collection("ams-tests")]
public class FileWindowOverlapMergeTests : IDisposable
{
    private readonly string _tempDir;

    public FileWindowOverlapMergeTests(TestTempDirFixture fixture)
    {
        _tempDir = fixture.CreateTempDir("ams-fwmerge");
    }

    public void Dispose()
    {
        AgentRegistry.Clear();
    }

    private Agent CreateAgent() => TestAgentFactory.CreateWithWorkspaceRoot(_tempDir);

    private static ToolCallContext CreateContext(Agent agent) =>
        new("call", new Dictionary<string, object?>(), agent);

    /// <summary>Read the merged array from the tool result (camelCase anonymous objects).</summary>
    private static dynamic[] ReadMerged(dynamic result)
    {
        var enumerable = (System.Collections.IEnumerable)result.merged;
        return enumerable.Cast<dynamic>().ToArray();
    }    // ====================================
    //  Basic merge scenarios
    // ====================================

    [Fact]
    public void Open_OverlapsExisting_MergesIntoNewWindow_OldWindowRemoved()
    {
        File.WriteAllLines(Path.Combine(_tempDir, "code.cs"), Enumerable.Range(1, 100).Select(i => $"    line{i}"));

        var agent = CreateAgent();
        var context = CreateContext(agent);

        // Window A: lines 1-50
        dynamic openA = FileReadTools.OpenFileWindow("code.cs", lineCount: 50, context: context);
        var windowIdA = (string)openA.windowId;
        Assert.Single(agent.GetModules<FileWindowModule>());

        // Window B: lines 40-89 (overlaps A on 40-50)
        dynamic result = FileReadTools.OpenFileWindow("code.cs", startLine: 40, lineCount: 50, context: context);

        // Only one window remains (new window absorbed old window)
        var modules = agent.GetModules<FileWindowModule>();
        Assert.Single(modules);

        var primary = modules[0];
        Assert.Equal(1, primary.StartLine);
        Assert.Equal(89, primary.StartLine + primary.LineCount - 1);
        Assert.False(primary.IsStale);

        // Result contains merged info (the absorbed window is old window A)
        var merged = ReadMerged(result);
        Assert.Single(merged);
        Assert.Equal(windowIdA, (string)merged[0].windowId);
    }

    [Fact]
    public void Open_NoOverlap_NoMerge_MergedEmptyArray()
    {
        File.WriteAllLines(Path.Combine(_tempDir, "code.cs"), Enumerable.Range(1, 100).Select(i => $"    line{i}"));
        var agent = CreateAgent();
        var context = CreateContext(agent);

        // Window A: lines 1-50; Window B: lines 51-100 (adjacent, no overlap)
        FileReadTools.OpenFileWindow("code.cs", lineCount: 50, context: context);
        dynamic result = FileReadTools.OpenFileWindow("code.cs", startLine: 51, lineCount: 50, context: context);

        Assert.Equal(2, agent.GetModules<FileWindowModule>().Count);
        Assert.Empty(ReadMerged(result));
    }    [Fact]
    public void Adjust_ThenOverlapsExisting_Merges()
    {
        File.WriteAllLines(Path.Combine(_tempDir, "code.cs"), Enumerable.Range(1, 100).Select(i => $"    line{i}"));
        var agent = CreateAgent();
        var context = CreateContext(agent);

        // Window A: lines 1-50
        dynamic openA = FileReadTools.OpenFileWindow("code.cs", lineCount: 50, context: context);
        var windowIdA = (string)openA.windowId;

        // Window B: lines 80-100 (no overlap)
        dynamic openB = FileReadTools.OpenFileWindow("code.cs", startLine: 80, lineCount: 50, context: context);
        var windowIdB = (string)openB.windowId;
        Assert.Equal(2, agent.GetModules<FileWindowModule>().Count);

        // Adjust B: expand to [40,100] (superset of [80,100]) -> overlaps A (1-50)
        dynamic adjust = FileReadTools.AdjustFileWindow(windowIdB, startLine: 40, lineCount: 61, context: context);

        var modules = agent.GetModules<FileWindowModule>();
        Assert.Single(modules);
        // Primary window is B (the adjusted window), which absorbed A
        Assert.Equal(windowIdB, modules[0].WindowId);

        var merged = ReadMerged(adjust);
        Assert.Single(merged);
        Assert.Equal(windowIdA, (string)merged[0].windowId);
    }

    [Fact]
    public void ChainedMerge_AB_BC_FinalSingleWindow()
    {
        File.WriteAllLines(Path.Combine(_tempDir, "code.cs"), Enumerable.Range(1, 120).Select(i => $"    line{i}"));
        var agent = CreateAgent();
        var context = CreateContext(agent);

        // A: 1-30; B: 40-70 (no overlap with A); C: 20-50 (overlaps both)
        FileReadTools.OpenFileWindow("code.cs", lineCount: 30, context: context);
        FileReadTools.OpenFileWindow("code.cs", startLine: 40, lineCount: 31, context: context);
        dynamic openC = FileReadTools.OpenFileWindow("code.cs", startLine: 20, lineCount: 31, context: context);

        // One Open call chains: C absorbs A (20-30 overlap) -> 1-50; then absorbs B (40-50 overlap) -> 1-70
        var modules = agent.GetModules<FileWindowModule>();
        Assert.Single(modules);
        Assert.Equal(1, modules[0].StartLine);
        Assert.Equal(70, modules[0].StartLine + modules[0].LineCount - 1);

        // C absorbed two windows in a single call: A and B
        Assert.Equal(2, ReadMerged(openC).Length);
    }
    //  Edge scenarios
    // ====================================

    [Fact]
    public void AdjacentWindows_NoOverlap_NoMerge()
    {
        File.WriteAllLines(Path.Combine(_tempDir, "code.cs"), Enumerable.Range(1, 100).Select(i => $"    line{i}"));
        var agent = CreateAgent();
        var context = CreateContext(agent);

        // A: 1-50 (endLine=50); B: 51-100 (startLine=51) - adjacent, no overlap
        FileReadTools.OpenFileWindow("code.cs", lineCount: 50, context: context);
        FileReadTools.OpenFileWindow("code.cs", startLine: 51, lineCount: 50, context: context);

        Assert.Equal(2, agent.GetModules<FileWindowModule>().Count);
    }

    [Fact]
    public void UnionExceedsLimit_NoMerge_TwoWindowsKept()
    {
        File.WriteAllLines(Path.Combine(_tempDir, "big.cs"), Enumerable.Range(1, 600).Select(i => $"    line{i}"));
        var agent = CreateAgent();
        var context = CreateContext(agent);

        // A: 1-500; B: 200-600 (401 lines), union 600 lines > MaxWindowLines(500)
        FileReadTools.OpenFileWindow("big.cs", lineCount: 500, context: context);
        dynamic openB = FileReadTools.OpenFileWindow("big.cs", startLine: 200, lineCount: 500, context: context);

        Assert.Equal(2, agent.GetModules<FileWindowModule>().Count);
        Assert.Empty(ReadMerged(openB));
    }

    [Fact]
    public void StaleWindow_NotMerged()
    {
        File.WriteAllLines(Path.Combine(_tempDir, "code.cs"), Enumerable.Range(1, 50).Select(i => $"    line{i}"));
        var agent = CreateAgent();
        var context = CreateContext(agent);

        // Window A: 1-50, then manually marked stale
        FileReadTools.OpenFileWindow("code.cs", lineCount: 50, context: context);
        agent.GetModules<FileWindowModule>()[0].MarkStale("test stale");

        // Window B: 10-40 (overlaps A) -> A is stale so no merge
        FileReadTools.OpenFileWindow("code.cs", startLine: 10, lineCount: 31, context: context);

        Assert.Equal(2, agent.GetModules<FileWindowModule>().Count);
    }

    [Fact]
    public void MergedContentIsUnion_NoDuplicateMiddleLines()
    {
        File.WriteAllLines(Path.Combine(_tempDir, "code.cs"), Enumerable.Range(1, 100).Select(i => $"    line{i}"));
        var agent = CreateAgent();
        var context = CreateContext(agent);

        // A: 1-50; B: 25-75 (overlap 25-50)
        FileReadTools.OpenFileWindow("code.cs", lineCount: 50, context: context);
        FileReadTools.OpenFileWindow("code.cs", startLine: 25, lineCount: 51, context: context);

        var primary = agent.GetModules<FileWindowModule>().Single();
        // Union = 1-75: contains L1 and L75, not L76
        Assert.Contains("L1| ", primary.FormattedContent);
        Assert.Contains("L75| ", primary.FormattedContent);
        Assert.DoesNotContain("L76| ", primary.FormattedContent);
        // Middle lines are not duplicated (L40 appears exactly once)
        var countL40 = primary.FormattedContent.Split("L40| ").Length - 1;
        Assert.Equal(1, countL40);
    }
}
