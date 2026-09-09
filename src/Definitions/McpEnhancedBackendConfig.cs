namespace Orange.Ams;

/// <summary>
/// MCP 增强后端配置 -- 继承 SubAgentBackendConfig，追加 MCP/Skill 预装列表。
/// 专用委托（Pattern 3）在委托定义中通过此 config 指定 MCP Server IDs。
/// 通用拓展委托（Pattern 2）的 MCP IDs 从表单解析，config 中不设置。
/// </summary>
public class McpEnhancedBackendConfig : SubAgentBackendConfig
{
    /// <summary>预装的 MCP Server ID 列表（专用委托路径）。null/空表示从 DelegationJson 解析。</summary>
    public string[]? McpServerIds { get; init; }

    /// <summary>预装的 Skill ID 列表（专用委托路径）。null/空表示从 DelegationJson 解析。</summary>
    public string[]? SkillIds { get; init; }
}
