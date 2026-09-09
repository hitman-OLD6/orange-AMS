namespace Orange.Ams.Mcp;

/// <summary>
/// MCP Server 连接配置。持 ServerId + 传输方式 + 连接参数。
/// </summary>
public sealed record McpServerConfig
{
    /// <summary>Server 唯一标识（如 "filesystem"）。</summary>
    public string ServerId { get; init; } = "";

    /// <summary>Server 显示名称。</summary>
    public string Name { get; init; } = "";

    /// <summary>传输方式。</summary>
    public McpTransport Transport { get; init; } = McpTransport.Stdio;

    /// <summary>stdio 传输时的启动命令（如 "npx"）。</summary>
    public string? Command { get; init; }

    /// <summary>stdio 传输时的启动参数（如 ["-y", "@modelcontextprotocol/server-filesystem", "/path"]）。</summary>
    public string[]? Arguments { get; init; }

    /// <summary>HTTP 传输时的 Server URL。</summary>
    public string? Url { get; init; }

    /// <summary>工具名白名单（可选）。null 或空数组 = 全量加载；非空 = 仅注册名单内工具。忽略大小写。</summary>
    public string[]? ToolNames { get; init; }

    /// <summary>
    /// 是否为内部工具（可选，默认 false）。为 true 时，MCP 连接正常建立但工具不注册到 ToolRegistry、不对 LLM 可见。
    /// 供编排型 AMS 工具（如 ExecuteActions）通过 McpConnectionModule.Connections 直接调用 McpClient，
    /// 避免 LLM 绕过编排逻辑直接调用原子操作。
    /// </summary>
    public bool InternalTools { get; init; }
}

/// <summary>
/// MCP Server 传输方式。
/// </summary>
public enum McpTransport
{
    /// <summary>标准输入输出（启动子进程）。</summary>
    Stdio,
    /// <summary>HTTP 传输。</summary>
    Http
}
