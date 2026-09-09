using Orange.Ams;

namespace Orange.Ams.Tools.BuiltIn;

/// <summary>
/// 工具开发指南注入工具集（阶段三）——硬编码完整开发规范，供 ToolCreator role 在**正式开发阶段**注入上下文。
/// 归 ams 包；仅 ToolCreatorRole 白名单授权（专有工具，Q10=a）。
/// 设计思路在 role PromptText 直接注入；本工具只承载代码规范与示例（含元工具协议）。
/// 发布后不依赖工作区 docs 文档（Q13=a：注入工具为唯一文档来源）。
/// </summary>
[ToolPackage("dev-guide")]
public static class ToolDevGuideTools
{
    /// <summary>
    /// 工具开发完整规范文本（硬编码，与 docs/implementation-plans/TOOL-DEVELOPMENT-GUIDE.md 规范对齐）。
    /// </summary>
    public const string DevGuideText = """
        # 框架内工具开发规范与示例（ToolCreator 专用）

        ## 1. 开发方式

        ### 1.1 特性标注 + 反射扫描（推荐）
        步骤：
        1. 用 `[ToolFunction("描述")]` 标记方法
        2. 用 `[ToolParameter("描述")]` 标记每个参数
        3. 经 ToolReflectionScanner 扫描注册

        ```csharp
        using Orange.Ams.Tools;

        public static class FileTools
        {
            [ToolFunction("搜索指定目录下的文件")]
            public static async Task<string> SearchFilesAsync(
                [ToolParameter("目录路径")] string path,
                [ToolParameter("搜索模式，如 *.txt")] string pattern,
                [ToolParameter("是否递归搜索子目录")] bool recursive = false,
                CancellationToken cancellationToken = default)
            {
                var option = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
                var files = Directory.GetFiles(path, pattern, option);
                await Task.CompletedTask;
                return string.Join("\n", files);
            }
        }
        ```

        - 工具名默认取方法名去掉 `Async` 后缀（`SearchFilesAsync` → `SearchFiles`）；可用 `[ToolFunction("描述", Name = "custom_name")]` 覆盖
        - `CancellationToken` 参数自动跳过、不进入 schema，执行时由框架注入
        - 有默认值的参数 `IsRequired = false`，无默认值的参数 `IsRequired = true`
        - 参数描述来自 `[ToolParameter]`，未标注则为空字符串

        ### 1.2 CSDelegate 方式（闭包捕获上下文/动态生成）
        签名：`Func<ToolCallContext, CancellationToken, Task<ToolResult>>`

        ```csharp
        using Orange.Ams.Tools;

        var tool = new ToolFunctionFromDelegate(
            name: "calculate",
            description: "执行数学计算",
            parameters: new List<ToolParameter>
            {
                new("expression", "数学表达式", typeof(string)),
            },
            returnType: typeof(string),
            implementation: async (context, cancellationToken) =>
            {
                var expr = context.GetArgument<string>("expression");
                var result = Evaluate(expr);
                return ToolResult.Success(context.ToolCallId, $"\"{result}\"");
            });
        ```

        ## 2. 参数类型支持（ToolSchemaBuilder 推导）

        | .NET 类型 | JSON Schema |
        |---|---|
        | `string` | `{"type":"string"}` |
        | `int`/`long`/`short`/`byte` | `{"type":"integer"}` |
        | `float`/`double`/`decimal` | `{"type":"number"}` |
        | `bool` | `{"type":"boolean"}` |
        | 枚举 | `{"type":"string","enum":[...]}` |
        | `int[]`/`List<T>`/`IList<T>`/`IEnumerable<T>` | `{"type":"array","items":{...}}` |
        | `Dictionary<string,T>`/`IDictionary<string,T>` | `{"type":"object","additionalProperties":{...}}` |
        | `Nullable<T>` | 解包为 T 的 schema |
        | 其他 | `{"type":"string"}`（降级） |

        **不支持复杂对象**（递归属性）。传递复杂结构用 `Dictionary<string, T>` 或 JSON 字符串参数自行解析。

        ## 3. 返回结果（result 构造）

        ### 3.1 成功结果
        ```csharp
        return ToolResult.Success(context.ToolCallId, resultJson);
        ```
        `resultJson` 必须是合法 JSON 字符串。字符串结果需用 `JsonSerializer.Serialize(str)` 包裹（含引号）。

        ### 3.2 错误结果
        ```csharp
        return ToolResult.Error(context.ToolCallId, "错误描述");
        ```
        错误结果作为 tool_result 消息返回给 LLM，LLM 可据此重试或换方案。

        ### 3.3 异常处理
        - 工具内抛异常不会导致 agent 崩溃：`ToolExecutionSystem` 捕获执行阶段异常转为 `ToolResult.Error`（错误信息形如 `工具执行异常: <Exception.Message>`）
        - 推荐在工具内 catch 并返回自定义 `ToolResult.Error`（更精确）；或让异常上抛由框架捕获（信息较粗糙）

        ### 3.4 返回值序列化
        - `string` 返回值序列化为 JSON 字符串字面量（含引号）；其他类型序列化为 JSON 对象

        ## 4. 错误处理（三段式）

        | 阶段 | 发生时机 | 处理者 | 策略 |
        |---|---|---|---|
        | 前执行阶段 | 工具未注册、参数 JSON 反序列化失败 | ToolExecutionSystem | 转 ToolResult.Error，不崩溃 |
        | 执行阶段 | InvokeAsync 内抛异常 | ToolExecutionSystem | 捕获转 ToolResult.Error，不崩溃 |
        | 后执行阶段 | ToolResultRecord 构造/写入失败 | 代码 bug | 直接抛出崩溃（fail-fast） |

        关键原则：执行错误本身也是结果，应返回给 LLM；后执行阶段的错误是代码 bug，必须暴露。

        ## 5. 工具执行上下文（ToolCallContext）

        | 成员 | 类型 | 说明 |
        |---|---|---|
        | ToolCallId | string | 工具调用 ID，与 LLM 响应中的 tool_call.id 对应 |
        | Arguments | IReadOnlyDictionary<string, object?> | 已反序列化的参数字典，值为 JsonElement |
        | Agent | Agent | Agent 引用，可访问模块数据 |

        - 获取参数：`context.GetArgument<string>("path")`（泛型方法自动处理 JsonElement 转换）
        - 访问模块数据：`context.Agent.GetModule<T>()`
        - ToolCallContext 是纯一次性快照，不保留运行时状态；CancellationToken 由 InvokeAsync 第二参数传入

        ## 6. 开发清单（写工具前逐条检查）

        - [ ] 方法用 `[ToolFunction("描述")]` 标记，描述清晰说明工具用途
        - [ ] 每个参数用 `[ToolParameter("描述")]` 标记，描述说明参数含义
        - [ ] 参数类型仅用支持类型（string/int/long/float/double/bool/enum/List/Dictionary）
        - [ ] 可选参数有默认值
        - [ ] `CancellationToken` 参数命名为 `ct` 或 `cancellationToken`，有默认值 `default`
        - [ ] 异步方法以 `Async` 结尾
        - [ ] 工具名全局唯一（默认取方法名去 Async 后缀，或用 `Name` 覆盖）
        - [ ] 返回值可被 JSON 序列化
        - [ ] 异常已处理（catch 后返回 `ToolResult.Error`，或有意让框架捕获）
        - [ ] 通过 `ToolReflectionScanner` 或手动 `Register` 注册到 ToolRegistryModule

        ## 7. 元工具协议（CreateTool / LoadToolPackage）

        ### 7.1 package_CreateTool(packageId, toolId, source, tags?)
        - 源码字符串入参；创建时**编译校验**（语法/引用错误当场回传修正）
        - **一个 .csx = 一个 tool**；toolId 必须与参数一致且唯一（全名 `packageId_toolId` 匹配）
        - 只在新建 tool 时调用一次；编译通过后元数据与源码落盘 `.ams/packages/{packageId}/`（packageId 不存在自动建包）
        - 不注册执行逻辑（注册由 LoadToolPackage 完成）

        ### 7.2 package_LoadToolPackage(packageId)
        - **事务性重载**：预加载全部 → 全成功才提交；任一失败整体中止、保留旧版
        - **加载即可见**（无需显式启用）；错误原文最多透传 5 条
        - 每个 agent 加载时单独编译

        ### 7.3 后续编辑（R11 硬盘编辑路径）
        - 工具创建后如需修改：用 `WriteFile`/`ReplaceInFile` 直接编辑 .csx，再 `package_LoadToolPackage` 重载生效（不再调用 CreateTool）

        ### 7.4 包磁盘协议
        - 包持久化于 `{WorkspaceRoot}/.ams/packages/{packageId}/`：`package.json`（tool 元数据列表 + 包元数据）+ 每 tool 源文件（.csx）
        """;

    /// <summary>
    /// 获取工具开发完整规范与示例文档（含 result 构造、开发方式、元工具协议）。
    /// 仅正式开发阶段调用；需求分析与设计阶段不要调用（节省上下文）。
    /// </summary>
    [ToolFunction("获取工具开发完整规范与示例文档（含 result 构造、开发方式、错误处理、元工具协议 CreateTool/LoadToolPackage）。仅在正式开发阶段调用，需求分析与设计阶段不要调用。")]
    public static string GetToolDevGuide()
    {
        return DevGuideText;
    }
}
