#if false
// ═══════════════════════════════════════════
//  封存：包装工具 call_tool（ADR 0039 工具 Schema 后置模式，已废弃）
//  裁决（2026-08-09）：wrapper 方案效果很差（注意力提升有限、缓存率低、LLM 从文本 catalog 提取 schema 正确率下降），
//  动态工具静态化（tool-static-table）取而代之。代码保留供追溯，不参与编译。
//  相关：IToolCatalogProvider、ToolRegistrySystem.BuildCatalog、ContextAdapter/ReplyParseSystem 的 UseToolCatalog 分支、
//  ConfigModule.UseToolCatalog、ADR 0039。
// ═══════════════════════════════════════════
using System.Text.Json;

namespace Orange.Ams.Tools;

/// <summary>
/// 包装工具--工具 Schema 后置模式启用时 API 请求 tools 数组中的唯一工具（ADR 0039）。
/// 名称 call_tool，参数 {toolid: string, arguments: object}。
/// toolid 指定真实工具名，arguments 为直接传入真实工具的顶层 JSON 对象。
/// 不应被直接调用--InvokeAsync 抛 NotSupportedException。
/// </summary>
public sealed class WrapperToolFunction : ToolFunction
{
    /// <summary>手动构造的 FunctionSchema（ToolSchemaBuilder 不支持 object 类型，ADR 0039 S2）。</summary>
    private static readonly JsonElement s_schema = BuildSchema();

    /// <summary>单例实例（无状态）。</summary>
    public static readonly WrapperToolFunction Instance = new();

    private WrapperToolFunction()
        : base(
            "ams",
            "call_tool",
            "调用指定工具。通过 toolid 指定工具名称，arguments 直接输入工具参数的顶层 JSON 对象（与常规 tool 调用一致，不要输入 JSON 字符串）。",
            Array.Empty<ToolParameter>(),
            typeof(object))
    {
        // 覆写 FunctionSchema 为手动构造的 schema（基类构造函数生成的 schema 参数为空，此处替换）
        FunctionSchema = s_schema;
    }

    /// <summary>包装工具不应被直接调用。</summary>
    public override Task<ToolResult> InvokeAsync(ToolCallContext context, CancellationToken cancellationToken)
        => throw new NotSupportedException("Wrapper tool should never be invoked directly");

    /// <summary>包装工具不支持参数修改。</summary>
    public override ToolFunction WithParameters(ToolParameter[] parameters)
        => throw new NotSupportedException("Wrapper tool does not support parameter modification");

    /// <summary>手动构造 call_tool 的完整 OpenAI function schema。</summary>
    private static JsonElement BuildSchema()
    {
        var schema = new Dictionary<string, object?>
        {
            ["type"] = "function",
            ["function"] = new Dictionary<string, object?>
            {
                ["name"] = "ams_call_tool",
                ["description"] = "调用指定工具。通过 toolid 指定工具名称，arguments 直接输入工具参数的顶层 JSON 对象（与常规 tool 调用一致，不要输入 JSON 字符串）。",
                ["parameters"] = new Dictionary<string, object?>
                {
                    ["type"] = "object",
                    ["properties"] = new Dictionary<string, object?>
                    {
                        ["toolid"] = new Dictionary<string, object?>
                        {
                            ["type"] = "string",
                            ["description"] = "要调用的工具名称"
                        },
                        ["arguments"] = new Dictionary<string, object?>
                        {
                            ["type"] = "object",
                            ["description"] = "工具参数，直接输入顶层 JSON 对象"
                        }
                    },
                    ["required"] = new List<string> { "toolid", "arguments" }
                }
            }
        };
        return JsonSerializer.SerializeToElement(schema);
    }
}
#endif
