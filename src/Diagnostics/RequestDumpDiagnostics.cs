namespace Orange.Ams.Diagnostics;

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Orange.Ams.AiService;

/// <summary>
/// 请求体 dump 诊断工具——按服务（serviceId）单独记录每次真正发出去的请求内容，
/// 供外部分析程序逐请求 diff，定位"哪里在变"导致 provider 端前缀缓存命中率下降。
///
/// 启用方式：设置环境变量 AMS_REQDUMP_DIR（目录路径），设置后每个服务每次发送请求都会 dump。
/// 未设置时所有方法均为 no-op，零性能/副作用开销（除一次环境变量读取）。
///
/// 产物目录结构（按服务分组）：
///   {dir}/
///     _sections/{seq:000000}_{ticks}/container.json   —— section 结构快照（构建层，用于定位 section 归属）
///     {serviceId}/{seq:000000}_{ticks}.json           —— 该服务真正发出去的请求内容（发送层）
///
/// 每个服务级 dump 文件内容：
///   { serviceId, provider, seq, timestamp,
///     messages: [ { role, contentHash, charLen, toolCallCount, toolCallIdHash, contentPreview } ] }
///
/// 说明：
///   - contentHash = SHA256(拼接 content) 前 8 位，与 provider 端前缀缓存的判定一致（content 决定前缀）。
///   - toolCallIdHash = SHA256(所有 tool_call id 拼接) 前 8 位，用于检测 tool_call id 是否每轮漂移。
/// </summary>
public static class RequestDumpDiagnostics
{
    /// <summary>环境变量名：设置到目录路径即启用 dump。</summary>
    public const string DumpDirEnvVar = "AMS_REQDUMP_DIR";

    /// <summary>进程内自增序号，保证同一次运行内顺序稳定（构建层与发送层共用）。</summary>
    private static int _seq;

    /// <summary>读取一次环境变量并缓存（启用开关不期望运行中切换）。</summary>
    private static readonly string? DumpDir = Environment.GetEnvironmentVariable(DumpDirEnvVar);

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static bool Enabled => !string.IsNullOrWhiteSpace(DumpDir);

    /// <summary>
    /// dump 上下文容器（section 结构）。在 ContextBuildSystem.Execute 产出 container 后调用。
    /// 写到 {dir}/_sections/ 子目录，与发送层请求 dump 分离，避免混淆。
    /// </summary>
    public static void DumpSections(ContextContainer container)
    {
        if (string.IsNullOrWhiteSpace(DumpDir))
            return;

        try
        {
            var seq = Interlocked.Increment(ref _seq);
            var reqDir = Path.Combine(DumpDir, "_sections", $"{seq:000000}_{DateTime.Now:HHmmssfff}");
            Directory.CreateDirectory(reqDir);

            var containerJson = BuildContainerJson(container);
            File.WriteAllText(
                Path.Combine(reqDir, "container.json"),
                JsonSerializer.Serialize(containerJson, JsonOpts));
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[RequestDump] dump sections 失败: {ex.Message}");
        }
    }

    /// <summary>
    /// dump 单个服务真正发出去的请求内容。在 AiService.SendAsync / SendStreamAsync 发送前调用。
    /// 按 serviceId 建子目录，每个请求一个文件。重试循环内不重复 dump（重试发送同一请求体）。
    /// </summary>
    /// <param name="serviceId">服务唯一标识（来自 AiService.ServiceId）。</param>
    /// <param name="provider">服务商名称（如 "deepseek"）。</param>
    /// <param name="request">真正要发送的请求（含折叠后的 Messages）。</param>
    public static void DumpRequest(string serviceId, string provider, AiRequest request)
    {
        if (string.IsNullOrWhiteSpace(DumpDir))
            return;

        try
        {
            var serviceDir = Path.Combine(DumpDir, Sanitize(serviceId));
            Directory.CreateDirectory(serviceDir);

            var seq = Interlocked.Increment(ref _seq);
            var filePath = Path.Combine(serviceDir, $"{seq:000000}_{DateTime.Now:HHmmssfff}.json");

            var obj = new
            {
                serviceId,
                provider,
                seq,
                timestamp = DateTime.Now.ToString("O"),
                messages = BuildMessagesJson(request.Messages)
            };

            File.WriteAllText(filePath, JsonSerializer.Serialize(obj, JsonOpts));
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[RequestDump] dump request 失败: {ex.Message}");
        }
    }

    /// <summary>构建 section 结构快照：section → entries → messages（含 owner 与 content 哈希）。</summary>
    private static object BuildContainerJson(ContextContainer container)
    {
        var sections = new List<object>();
        foreach (var (section, entries) in container.Sections)
        {
            var entryList = new List<object>();
            foreach (var entry in entries)
            {
                var msgs = new List<object>();
                foreach (var m in entry.ToMessages())
                {
                    var content = JoinContent(m);
                    msgs.Add(new
                    {
                        role = m.Author.Label,
                        owner = m.Owner?.ModuleTypeId ?? (m.Fragments.FirstOrDefault()?.Owner?.ModuleTypeId ?? "<none>"),
                        tags = m.Tags.ToArray(),
                        contentHash = Hash8(content),
                        charLen = content.Length,
                        contentPreview = Truncate(content, 120)
                    });
                }
                entryList.Add(new
                {
                    buildId = entry.BuildId,
                    entryType = entry.GetType().Name,
                    messages = msgs
                });
            }
            sections.Add(new { section, entries = entryList });
        }
        return new { sections };
    }

    /// <summary>构建最终 API 消息序列快照（折叠后，与 provider 端看到的一致）。</summary>
    private static List<object> BuildMessagesJson(IReadOnlyList<Message> messages)
    {
        var result = new List<object>();
        foreach (var m in messages)
        {
            var content = JoinContent(m);
            result.Add(new
            {
                role = m.Author.Label,
                contentHash = Hash8(content),
                charLen = content.Length,
                toolCallCount = m.ToolCalls?.Count ?? 0,
                toolCallIdHash = m.ToolCalls is { Count: > 0 }
                    ? Hash8(string.Join("\n", m.ToolCalls.Select(t => t.Id)))
                    : null,
                contentPreview = Truncate(content, 120)
            });
        }
        return result;
    }

    /// <summary>
    /// 拼接 message 的 content，与 DeepSeekChatClient.BuildMessage 一致：
    /// 多 Fragment 以 "\n\n" 分隔，保证 contentHash 与 provider 端实际发送内容精确对齐。
    /// </summary>
    private static string JoinContent(Message m)
        => string.Join("\n\n", m.Fragments.Select(f => f.Content));

    private static string Hash8(string content)
    {
        var bytes = Encoding.UTF8.GetBytes(content);
        var hash = SHA256.HashData(bytes);
        return Convert.ToHexString(hash.AsSpan(0, 4)).ToLowerInvariant();
    }

    private static string Truncate(string s, int max)
    {
        s = s.Replace("\r", "").Replace("\n", "\\n");
        return s.Length <= max ? s : s[..max] + "…";
    }

    /// <summary>清洗 serviceId 为合法目录名（替换文件系统非法字符）。</summary>
    private static string Sanitize(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(name.Length);
        foreach (var c in name)
            sb.Append(invalid.Contains(c) ? '_' : c);
        var result = sb.ToString().Trim();
        return string.IsNullOrEmpty(result) ? "_unknown" : result;
    }
}
