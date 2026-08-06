namespace Orange.Ams.Tools;

/// <summary>
/// 工具目录提供者接口（ADR 0039）。
/// 由 ToolRegistrySystem 实现，ContextAdapter 调用。
/// 构建工具目录文本（catalog），供工具 Schema 后置模式注入对话历史之后。
/// </summary>
public interface IToolCatalogProvider
{
    /// <summary>
    /// 构建工具目录文本。
    /// 内容包含：使用说明 + 可见工具的完整 function schema JSON + 末尾提示。
    /// 无可见工具时返回空字符串。
    /// </summary>
    string BuildCatalog();
}
