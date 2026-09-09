namespace Orange.Ams.Tools;

/// <summary>
/// 工具提供者统一接口--工具存储模块的查询出口。
/// 实现者：ToolRegistryModule（框架级全局静态工具）、McpConnectionModule（MCP 工具）、DynamicToolModule（包装工具+其他动态工具）。
/// </summary>
public interface IToolProvider
{
    /// <summary>按名查询单个工具，未找到返回 null。</summary>
    ToolFunction? GetTool(string name);

    /// <summary>返回全部工具快照。</summary>
    IReadOnlyList<ToolFunction> GetAllTools();
}
