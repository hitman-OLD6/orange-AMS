using System.Text.Json;
using System.Text.Json.Nodes;

using Orange.Ams.AiService;
using Orange.Ams.Serialization;

namespace Orange.Ams;

/// <summary>
/// 窗口聚焦截图模块 -- 窗口聚焦期间持实时截图循环 + 环形缓冲区 + 操作帧记录。
/// 实现 IContextContributor（注入最近 2 次操作的帧占位 message）+ IExtendedModalityContributor（phase 2 返回帧数据）。
/// Build 时只注入最近 2 次操作的帧，更早的丢弃。
/// </summary>
[ContextContributor(215)]
public sealed class WindowFocusModule : ModuleBase, IContextContributor, IExtendedModalityContributor
{
    /// <summary>环形缓冲区最大帧数。</summary>
    private const int MaxBufferFrames = 5;

    /// <summary>操作帧记录最大条数（只保留最近 2 次操作）。</summary>
    private const int MaxOperationRecords = 2;

    /// <summary>实时截图循环间隔（毫秒）。</summary>
    private const int LoopIntervalMs = 500;

    private long _focusedHwnd;
    private ModelContextProtocol.Client.McpClient? _mcpClient;
    private CancellationTokenSource? _loopCts;
    private Task? _loopTask;

    private readonly object _bufferLock = new();
    private readonly List<FrameData> _ringBuffer = new();

    private readonly object _recordLock = new();
    private readonly List<OperationFrameRecord> _operationFrames = new();

    /// <summary>最新工具调用所在 ParseResultEntry 的 BuildId（用于上下文注入定位）。</summary>
    public string? LatestToolEntryBuildId { get; set; }

    /// <summary>是否已聚焦窗口。</summary>
    public bool IsFocused => _focusedHwnd != 0 && _loopTask is not null;

    /// <summary>聚焦窗口句柄。</summary>
    public long FocusedHwnd => _focusedHwnd;

    /// <summary>关联的 MCP Client。</summary>
    public ModelContextProtocol.Client.McpClient? McpClient => _mcpClient;

    /// <summary>读档用无参构造。</summary>
    internal WindowFocusModule() { }

    /// <summary>
    /// 启动窗口聚焦：设置句柄 + MCP Client，启动实时截图循环。
    /// 若已有聚焦，先停止旧循环。
    /// </summary>
    public void StartFocus(long hwnd, ModelContextProtocol.Client.McpClient mcpClient)
    {
        StopFocus();

        _focusedHwnd = hwnd;
        _mcpClient = mcpClient;
        _loopCts = new CancellationTokenSource();
        _loopTask = Task.Run(() => ScreenshotLoopAsync(_loopCts.Token));
    }

    /// <summary>
    /// 停止窗口聚焦：取消截图循环，清空缓冲区。
    /// </summary>
    public void StopFocus()
    {
        if (_loopCts is not null)
        {
            _loopCts.Cancel();
            try { _loopTask?.Wait(2000); } catch { }
            _loopCts.Dispose();
        }
        _loopCts = null;
        _loopTask = null;
        _focusedHwnd = 0;
        _mcpClient = null;

        lock (_bufferLock)
        {
            _ringBuffer.Clear();
        }
    }

    /// <summary>取环形缓冲区最新一帧（可能为 null）。</summary>
    public byte[]? GetLatestFrame()
    {
        lock (_bufferLock)
        {
            return _ringBuffer.Count > 0 ? _ringBuffer[^1].Png : null;
        }
    }

    /// <summary>取时间戳前最近一帧的 PNG 数据（可能为 null）。</summary>
    public byte[]? GetFrameBefore(DateTime timestamp)
    {
        lock (_bufferLock)
        {
            FrameData? best = null;
            foreach (var f in _ringBuffer)
            {
                if (f.Timestamp <= timestamp && (best is null || f.Timestamp > best.Timestamp))
                    best = f;
            }
            return best?.Png;
        }
    }

    /// <summary>
    /// 取时间戳后 count 张帧。不足时等待循环产生（轮询），最长等待 timeoutMs。
    /// 返回实际获取的帧列表（可能少于 count）。
    /// </summary>
    public List<byte[]> GetFramesAfter(DateTime timestamp, int count, int timeoutMs = 2000)
    {
        var result = new List<byte[]>();
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);

        while (result.Count < count && DateTime.UtcNow < deadline)
        {
            lock (_bufferLock)
            {
                var candidates = _ringBuffer
                    .Where(f => f.Timestamp > timestamp)
                    .OrderBy(f => f.Timestamp)
                    .Take(count - result.Count)
                    .ToList();

                if (candidates.Count >= count - result.Count)
                {
                    result.AddRange(candidates.Select(f => f.Png));
                    break;
                }
            }

            if (result.Count < count)
                Thread.Sleep(200);
        }

        // 最终再取一次确保
        if (result.Count < count)
        {
            lock (_bufferLock)
            {
                var candidates = _ringBuffer
                    .Where(f => f.Timestamp > timestamp)
                    .OrderBy(f => f.Timestamp)
                    .ToList();

                while (result.Count < count && result.Count < candidates.Count)
                {
                    result.Add(candidates[result.Count].Png);
                }
            }
        }

        return result;
    }

    /// <summary>
    /// 记录一次操作的帧（前1+后N），存入操作帧记录。
    /// 超过 MaxOperationRecords 条时淘汰最旧。
    /// </summary>
    public void RecordOperation(DateTime operationTime, string label, byte[]? beforeFrame, List<byte[]> afterFrames)
    {
        var guids = new List<string>();
        var frames = new List<FrameData>();

        if (beforeFrame is not null)
        {
            var guid = Guid.NewGuid().ToString("N");
            guids.Add(guid);
            frames.Add(new FrameData(beforeFrame, operationTime.AddMilliseconds(-1), guid));
        }

        for (var i = 0; i < afterFrames.Count; i++)
        {
            var guid = Guid.NewGuid().ToString("N");
            guids.Add(guid);
            frames.Add(new FrameData(afterFrames[i], operationTime.AddMilliseconds(500 * (i + 1)), guid));
        }

        var record = new OperationFrameRecord(operationTime, label, frames);

        lock (_recordLock)
        {
            _operationFrames.Add(record);
            while (_operationFrames.Count > MaxOperationRecords)
                _operationFrames.RemoveAt(0);
        }
    }

    // ═══════════════════════════════════════════
    //  IContextContributor
    // ═══════════════════════════════════════════

    /// <summary>
    /// Phase 1：为最近 2 次操作的每帧注入 label message + placeholder message。
    /// </summary>
    public ContextOperationContainer Build(ContextOperationContainer operations, BuildContext context)
    {
        List<OperationFrameRecord> snapshot;
        lock (_recordLock)
        {
            snapshot = _operationFrames.ToList();
        }

        if (snapshot.Count == 0)
            return operations;

        string? anchorBuildId = LatestToolEntryBuildId;

        foreach (var record in snapshot)
        {
            var frameLabel = $"[操作帧] {record.Label} @ {record.OperationTime:HH:mm:ss.fff}";

            foreach (var frame in record.Frames)
            {
                var buildId = Guid.NewGuid().ToString();

                // 1. 标记文本 message
                var labelFragment = new Fragment(buildId + "#label", frameLabel);
                var labelMessage = new Message(buildId + "#screenshot-label", AuthorRole.User, new[] { labelFragment });
                labelMessage.Owner = this;
                var labelEntry = new SingleMessageEntry(buildId + "#label-entry", labelMessage);

                // 2. 占位 message
                var placeholderFragment = new Fragment(buildId + "#f0", "");
                var placeholderMessage = new Message(buildId + "#placeholder", AuthorRole.User, new[] { placeholderFragment });
                placeholderMessage.Tags.Add("modality_placeholder");
                placeholderMessage.Tags.Add(frame.ModalityGuid);
                placeholderMessage.Tags.Add("modality_vision");
                placeholderMessage.Owner = this;
                var placeholderEntry = new SingleMessageEntry(buildId + "#entry", placeholderMessage);

                if (anchorBuildId is not null && TryFindTargetInOperations(operations, anchorBuildId))
                {
                    operations.Add(new InsertAfterOperation("conversation", anchorBuildId, labelEntry));
                    operations.Add(new InsertAfterOperation("conversation", labelEntry.BuildId, placeholderEntry));
                    anchorBuildId = placeholderEntry.BuildId;
                }
                else
                {
                    operations.Add(new InjectOperation("document", labelEntry));
                    operations.Add(new InjectOperation("document", placeholderEntry));
                }
            }
        }

        return operations;
    }

    // ═══════════════════════════════════════════
    //  IExtendedModalityContributor
    // ═══════════════════════════════════════════

    /// <summary>
    /// Phase 2：返回最近 2 次操作的所有帧的拓展模态条目。
    /// </summary>
    public IReadOnlyList<ExtendedModalityEntry>? Build(ContextContainer container, BuildContext context)
    {
        List<OperationFrameRecord> snapshot;
        lock (_recordLock)
        {
            snapshot = _operationFrames.ToList();
        }

        if (snapshot.Count == 0)
            return null;

        var entries = new List<ExtendedModalityEntry>();
        foreach (var record in snapshot)
        {
            foreach (var frame in record.Frames)
            {
                entries.Add(new ExtendedModalityEntry(
                    Guid.NewGuid().ToString(),
                    frame.Png,
                    "image/png",
                    frame.ModalityGuid,
                    typeof(IVisionCapable)));
            }
        }

        return entries;
    }

    // ═══════════════════════════════════════════
    //  内部
    // ═══════════════════════════════════════════

    /// <summary>实时截图循环：每 0.5s 截窗口区域，存入环形缓冲区。</summary>
    private async Task ScreenshotLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (_mcpClient is not null && _focusedHwnd != 0)
                {
                    var args = new Dictionary<string, object?>
                    {
                        ["windowId"] = _focusedHwnd
                    };

                    var result = await _mcpClient.CallToolAsync("screenshot_window", args, cancellationToken: ct)
                        .ConfigureAwait(false);

                    var pngBytes = ExtractImageBytes(result);
                    if (pngBytes is not null && pngBytes.Length > 0)
                    {
                        var frame = new FrameData(pngBytes, DateTime.Now, "");
                        lock (_bufferLock)
                        {
                            _ringBuffer.Add(frame);
                            while (_ringBuffer.Count > MaxBufferFrames)
                                _ringBuffer.RemoveAt(0);
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // 单帧失败不中断循环
            }

            try
            {
                await Task.Delay(LoopIntervalMs, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>从 CallToolResult 中提取截图 PNG bytes。</summary>
    private static byte[]? ExtractImageBytes(ModelContextProtocol.Protocol.CallToolResult result)
    {
        if (result.Content is null || result.Content.Count == 0)
            return null;

        foreach (var item in result.Content)
        {
            var text = item.GetType().GetProperty("Text")?.GetValue(item) as string;
            if (string.IsNullOrEmpty(text)) continue;

            try
            {
                var json = JsonNode.Parse(text);
                var base64 = json?["imageBase64"]?.GetValue<string>();
                if (!string.IsNullOrEmpty(base64))
                    return Convert.FromBase64String(base64);
            }
            catch { }
        }

        return null;
    }

    /// <summary>扫描操作容器，检查是否存在目标 BuildId 的 InjectOperation 到 conversation section。</summary>
    private static bool TryFindTargetInOperations(ContextOperationContainer operations, string targetBuildId)
    {
        foreach (var op in operations.Operations)
        {
            if (op is InjectOperation inject
                && inject.Section == "conversation"
                && inject.Entry.BuildId == targetBuildId)
            {
                return true;
            }
        }
        return false;
    }

    /// <inheritdoc />
    protected internal override void OnDestroy()
    {
        StopFocus();
    }

    // ═══════════════════════════════════════════
    //  归档
    // ═══════════════════════════════════════════

    protected override void WriteArchive(ArchiveWriter writer)
    {
        writer.Write("focusedHwnd", _focusedHwnd.ToString());
        writer.Write("latestToolEntryBuildId", LatestToolEntryBuildId ?? "");

        List<OperationFrameRecord> snapshot;
        lock (_recordLock)
        {
            snapshot = _operationFrames.ToList();
        }

        writer.Write("operationFrameCount", snapshot.Count);
        for (var i = 0; i < snapshot.Count; i++)
        {
            var record = snapshot[i];
            var prefix = $"op{i}_";
            writer.Write(prefix + "operationTime", record.OperationTime.ToString("o"));
            writer.Write(prefix + "label", record.Label);
            writer.Write(prefix + "frameCount", record.Frames.Count);
            for (var j = 0; j < record.Frames.Count; j++)
            {
                var frame = record.Frames[j];
                var fprefix = prefix + $"frame{j}_";
                writer.Write(fprefix + "guid", frame.ModalityGuid);
                writer.Write(fprefix + "png", Convert.ToBase64String(frame.Png));
            }
        }
    }

    protected override void ReadArchive(ArchiveReader reader)
    {
        var hwndStr = reader.ReadString("focusedHwnd");
        _focusedHwnd = long.TryParse(hwndStr, out var hwnd) ? hwnd : 0;
        var latestBuildId = reader.ReadString("latestToolEntryBuildId");
        LatestToolEntryBuildId = string.IsNullOrEmpty(latestBuildId) ? null : latestBuildId;

        var count = reader.ReadInt("operationFrameCount");
        var records = new List<OperationFrameRecord>();
        for (var i = 0; i < count; i++)
        {
            var prefix = $"op{i}_";
            var operationTime = DateTime.Parse(reader.ReadString(prefix + "operationTime"), null, System.Globalization.DateTimeStyles.RoundtripKind);
            var label = reader.ReadString(prefix + "label");
            var frameCount = reader.ReadInt(prefix + "frameCount");
            var frames = new List<FrameData>();
            for (var j = 0; j < frameCount; j++)
            {
                var fprefix = prefix + $"frame{j}_";
                var guid = reader.ReadString(fprefix + "guid");
                var base64 = reader.ReadString(fprefix + "png");
                var png = string.IsNullOrEmpty(base64) ? Array.Empty<byte>() : Convert.FromBase64String(base64);
                frames.Add(new FrameData(png, operationTime, guid));
            }
            records.Add(new OperationFrameRecord(operationTime, label, frames));
        }

        lock (_recordLock)
        {
            _operationFrames.Clear();
            _operationFrames.AddRange(records);
        }
    }

    // ═══════════════════════════════════════════
    //  数据类型
    // ═══════════════════════════════════════════

    /// <summary>环形缓冲区中的单帧数据。</summary>
    private sealed record FrameData(byte[] Png, DateTime Timestamp, string ModalityGuid);

    /// <summary>一次操作帧记录（前1+后N）。</summary>
    private sealed record OperationFrameRecord(DateTime OperationTime, string Label, List<FrameData> Frames);
}
