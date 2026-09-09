using System.IO;
using System.Text;

namespace Orange.Ams;

/// <summary>
/// 文件窗口内容匹配引擎——精确匹配 + k-mer 模糊匹配。
/// 用于 FileWindowModule.Build() 时自动追踪文件变更。
/// 三级策略：精确匹配（去空白后子串搜索）→ k-mer 模糊匹配（倒排索引+种子聚类）→ 标记 Stale。
/// </summary>
internal static class ContentMatcher
{
    private const int K = 5;
    private const double StaleThreshold = 0.5;
    private const double MinLineOverlap = 0.3;

    /// <summary>
    /// 尝试在文件中定位原始窗口内容。
    /// </summary>
    /// <param name="originalContent">窗口原始文本（行以 \n 拼接）</param>
    /// <param name="filePath">文件绝对路径</param>
    /// <param name="originalStartLine">窗口打开时的起始行号（1-based）</param>
    public static MatchResult TryMatch(string originalContent, string filePath, int originalStartLine)
    {
        if (!File.Exists(filePath))
            return MatchResult.Stale("文件已不存在");

        List<string> fileLines;
        try
        {
            // 使用 FileShare.ReadWrite 读取，避免与并发写入冲突
            fileLines = new List<string>();
            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var reader = new StreamReader(fs, System.Text.Encoding.UTF8))
            {
                string? line;
                while ((line = reader.ReadLine()) is not null)
                    fileLines.Add(line);
            }
        }
        catch
        {
            return MatchResult.Stale("文件读取失败");
        }

        var totalLines = fileLines.Count;
        if (totalLines == 0)
            return MatchResult.Stale("文件为空");

        var originalLines = originalContent.Split('\n');

        // Step 1: Exact match
        var exactResult = TryExactMatch(originalContent, originalLines, fileLines, totalLines);
        if (exactResult.IsMatch)
            return exactResult;

        // Step 2: Fuzzy match (k-mer)
        var fuzzyResult = TryFuzzyMatch(originalLines, fileLines, originalStartLine, totalLines);
        if (fuzzyResult.IsMatch)
            return fuzzyResult;

        // Step 3: All failed
        return MatchResult.Stale();
    }

    // ═══════════════════════════════════════════
    //  精确匹配：去空白后全文件子串搜索
    // ═══════════════════════════════════════════

    private static MatchResult TryExactMatch(
        string originalContent, string[] originalLines,
        List<string> fileLines, int totalLines)
    {
        var strippedOriginal = StripWhitespace(originalContent);
        if (strippedOriginal.Length == 0)
            return MatchResult.NotMatched();

        // Build stripped file content with line start positions
        var sb = new StringBuilder();
        var lineStarts = new List<int>(fileLines.Count);
        foreach (var line in fileLines)
        {
            lineStarts.Add(sb.Length);
            foreach (var c in line)
                if (!char.IsWhiteSpace(c))
                    sb.Append(c);
        }
        var strippedFile = sb.ToString();

        var idx = strippedFile.IndexOf(strippedOriginal, StringComparison.Ordinal);
        if (idx < 0)
            return MatchResult.NotMatched();

        // Map back to line numbers
        var startLineIdx = FindLineIndex(lineStarts, idx);
        var endIdx = idx + strippedOriginal.Length - 1;
        var endLineIdx = FindLineIndex(lineStarts, endIdx);

        var newStartLine = startLineIdx + 1; // 1-based
        var newLineCount = endLineIdx - startLineIdx + 1;

        if (newLineCount == originalLines.Length)
        {
            // Line structure preserved → content unchanged, only update line numbers
            return MatchResult.MatchedExact(newStartLine, newLineCount, totalLines);
        }

        // Line structure changed (merged/split) → update content from file
        var newContent = string.Join("\n", fileLines.GetRange(startLineIdx, newLineCount));
        return MatchResult.MatchedFuzzy(newStartLine, newLineCount, newContent, totalLines, 1.0);
    }

    // ═══════════════════════════════════════════
    //  模糊匹配：k-mer 倒排索引 + 种子聚类 + 相似分
    // ═══════════════════════════════════════════

    private static MatchResult TryFuzzyMatch(
        string[] originalLines, List<string> fileLines,
        int originalStartLine, int totalLines)
    {
        // Build k-mer inverted index from file: k-mer → list of file line indices
        var fileKmerIndex = new Dictionary<string, List<int>>();
        for (var j = 0; j < fileLines.Count; j++)
        {
            var stripped = StripWhitespace(fileLines[j]);
            if (stripped.Length < K) continue;
            for (var c = 0; c <= stripped.Length - K; c++)
            {
                var kmer = stripped.Substring(c, K);
                if (!fileKmerIndex.TryGetValue(kmer, out var list))
                {
                    list = new List<int>();
                    fileKmerIndex[kmer] = list;
                }
                list.Add(j);
            }
        }

        // For each original line, find candidate file lines via k-mer overlap.
        // Cluster by diagonal (offset = fileLineIdx - originalLineIdx).
        var diagonalScores = new Dictionary<int, double>();
        var meaningfulLineCount = 0; // 有足够 k-mer 的行数（排除空行/短行），作为归一化分母

        for (var i = 0; i < originalLines.Length; i++)
        {
            var stripped = StripWhitespace(originalLines[i]);
            if (stripped.Length < K) continue;

            var originalKmers = new HashSet<string>();
            for (var c = 0; c <= stripped.Length - K; c++)
                originalKmers.Add(stripped.Substring(c, K));

            if (originalKmers.Count == 0) continue;

            meaningfulLineCount++;

            // Find candidate file lines and their k-mer overlap counts
            var lineCandidates = new Dictionary<int, int>();
            foreach (var kmer in originalKmers)
            {
                if (!fileKmerIndex.TryGetValue(kmer, out var fileLineIndices)) continue;
                foreach (var j in fileLineIndices)
                {
                    lineCandidates.TryGetValue(j, out var count);
                    lineCandidates[j] = count + 1;
                }
            }

            // Add qualifying candidates to diagonal scores
            foreach (var (j, overlap) in lineCandidates)
            {
                var overlapRatio = (double)overlap / originalKmers.Count;
                if (overlapRatio < MinLineOverlap) continue;

                var offset = j - i;
                diagonalScores.TryGetValue(offset, out var current);
                diagonalScores[offset] = current + overlapRatio;
            }
        }

        if (diagonalScores.Count == 0 || meaningfulLineCount == 0)
        {
            // k-mer 匹配无足够数据（如每行一个数字，全部 < k=5）→ 回退到行级精确匹配
            return TryLineFallback(originalLines, fileLines, originalStartLine, totalLines);
        }

        // Find best diagonal: score = matchQuality * 0.7 + proximityFactor * 0.3
        var bestOffset = 0;
        var bestScore = 0.0;
        foreach (var (offset, accumulatedOverlap) in diagonalScores)
        {
            var matchQuality = accumulatedOverlap / meaningfulLineCount; // 归一化：仅考虑有 k-mer 的行
            if (matchQuality > 1.0) matchQuality = 1.0; // 防止极端情况超 1
            var newStartLine = offset + 1; // 1-based
            if (newStartLine < 1) continue;

            var distance = Math.Abs(newStartLine - originalStartLine);
            var distancePenalty = totalLines > 0 ? Math.Min((double)distance / totalLines, 1.0) : 0;
            var similarityScore = matchQuality * 0.7 + (1 - distancePenalty) * 0.3;

            if (similarityScore > bestScore)
            {
                bestScore = similarityScore;
                bestOffset = offset;
            }
        }

        if (bestScore < StaleThreshold)
            return MatchResult.NotMatched();

        // Extract matched content from file
        var startIdx = Math.Max(0, bestOffset);
        var lineCount = Math.Min(originalLines.Length, fileLines.Count - startIdx);
        if (lineCount <= 0)
            return MatchResult.NotMatched();

        var matchedLines = fileLines.GetRange(startIdx, lineCount);
        var newContent = string.Join("\n", matchedLines);
        var resultStartLine = startIdx + 1; // 1-based

        return MatchResult.MatchedFuzzy(resultStartLine, lineCount, newContent, totalLines, bestScore);
    }

    // ═══════════════════════════════════════════
    //  短行回退 — 当所有行都 < k 字符时，用行级精确匹配
    // ═══════════════════════════════════════════

    private static MatchResult TryLineFallback(
        string[] originalLines, List<string> fileLines,
        int originalStartLine, int totalLines)
    {
        // 预先计算去空白后的行
        var strippedOriginal = originalLines.Select(StripWhitespace).ToArray();
        var strippedFile = fileLines.Select(StripWhitespace).ToArray();

        // 若原始内容全为空白/空行，不匹配（无有效内容）
        if (strippedOriginal.All(s => s.Length == 0))
            return MatchResult.NotMatched();

        // 计算有效行数（非空行），空行不参与匹配（到处都匹配，无鉴别力）
        var effectiveLineCount = strippedOriginal.Count(s => s.Length > 0);
        if (effectiveLineCount == 0)
            return MatchResult.NotMatched();

        // 滑动窗口在文件原位置附近搜索（±30% 范围，最少 ±50 行）
        var searchRange = Math.Max(50, (int)(totalLines * 0.3));
        var searchStart = Math.Max(0, originalStartLine - 1 - searchRange);
        var searchEnd = Math.Min(fileLines.Count - originalLines.Length, originalStartLine - 1 + searchRange);

        var bestStart = originalStartLine - 1; // 默认原位置（0-based）
        var bestMatches = 0;
        var bestContent = (string?)null;

        for (var start = searchStart; start <= searchEnd; start++)
        {
            var matches = 0;
            for (var i = 0; i < originalLines.Length; i++)
            {
                // 仅有效行（非空）参与匹配计数
                if (strippedOriginal[i].Length == 0) continue;
                if (start + i < fileLines.Count &&
                    strippedOriginal[i] == strippedFile[start + i])
                    matches++;
            }
            if (matches > bestMatches)
            {
                bestMatches = matches;
                bestStart = start;
                var matchedRange = fileLines.GetRange(start, Math.Min(originalLines.Length, fileLines.Count - start));
                bestContent = string.Join("\n", matchedRange);
            }
            // 有效行全匹配 → 提前终止
            if (bestMatches == effectiveLineCount) break;
        }

        var matchRatio = (double)bestMatches / effectiveLineCount;

        if (matchRatio < 0.5 || bestContent is null)
            return MatchResult.NotMatched();

        var newStartLine = bestStart + 1; // 1-based
        var distance = Math.Abs(newStartLine - originalStartLine);
        var distancePenalty = totalLines > 0 ? Math.Min((double)distance / totalLines, 1.0) : 0;
        var score = matchRatio * 0.7 + (1 - distancePenalty) * 0.3;

        // 有效行全部精确匹配 → 内容未变，仅更新行号
        if (bestMatches == effectiveLineCount)
            return MatchResult.MatchedExact(newStartLine, originalLines.Length, totalLines);

        // 部分匹配 → 更新为实际文件内容
        return MatchResult.MatchedFuzzy(newStartLine, originalLines.Length, bestContent, totalLines, score);
    }

    // ═══════════════════════════════════════════
    //  辅助方法
    // ═══════════════════════════════════════════

    private static string StripWhitespace(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
            if (!char.IsWhiteSpace(c))
                sb.Append(c);
        return sb.ToString();
    }

    /// <summary>
    /// 二分查找：返回 lineStarts 中最后一个 <= position 的索引。
    /// </summary>
    private static int FindLineIndex(List<int> lineStarts, int position)
    {
        var idx = lineStarts.BinarySearch(position);
        if (idx >= 0) return idx;
        return ~idx - 1;
    }
}

/// <summary>
/// 内容匹配结果。
/// </summary>
internal sealed class MatchResult
{
    /// <summary>是否匹配成功（false → 标 Stale）。</summary>
    public bool IsMatch { get; init; }

    /// <summary>匹配段在文件中的起始行（1-based）。</summary>
    public int NewStartLine { get; init; }

    /// <summary>匹配段行数。</summary>
    public int NewLineCount { get; init; }

    /// <summary>匹配段原始文本（null = 内容不变，仅行号更新）。</summary>
    public string? NewContent { get; init; }

    /// <summary>文件当前总行数。</summary>
    public int NewTotalLines { get; init; }

    /// <summary>归一化相似分 [0, 1]。</summary>
    public double SimilarityScore { get; init; }

    /// <summary>Stale 原因（仅 IsMatch=false 时可能有值）。</summary>
    public string? StaleReason { get; init; }

    public static MatchResult MatchedExact(int newStartLine, int newLineCount, int newTotalLines)
        => new()
        {
            IsMatch = true,
            NewStartLine = newStartLine,
            NewLineCount = newLineCount,
            NewContent = null,
            NewTotalLines = newTotalLines,
            SimilarityScore = 1.0
        };

    public static MatchResult MatchedFuzzy(int newStartLine, int newLineCount, string newContent, int newTotalLines, double score)
        => new()
        {
            IsMatch = true,
            NewStartLine = newStartLine,
            NewLineCount = newLineCount,
            NewContent = newContent,
            NewTotalLines = newTotalLines,
            SimilarityScore = score
        };

    public static MatchResult NotMatched()
        => new() { IsMatch = false };

    public static MatchResult Stale(string? reason = null)
        => new() { IsMatch = false, StaleReason = reason };
}
