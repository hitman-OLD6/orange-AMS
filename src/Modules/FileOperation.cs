using System.Text.Json;
using System.Text.Json.Serialization;

namespace Orange.Ams.Modules;

/// <summary>
/// 文件操作类型枚举。
/// 原操作：Write/Replace/Delete/ExternalPatch；逆操作：Undo* 前缀（入 redo 栈时凭前缀可识别，D25 过滤依赖）。
/// </summary>
public enum OperationType
{
    /// <summary>全量写入。Content=写入内容（必填）；patch=写入前内容（新建文件时为 null）。逆操作为 UndoWrite。</summary>
    Write,

    /// <summary>文本替换（全部出现，string.Replace 语义）。OldText+NewText 必填；patch=null。逆操作为 UndoReplace（参数互换推导）。</summary>
    Replace,

    /// <summary>删除文件。patch=被删文件全量内容（必填）；Content=null。逆操作为 UndoDelete（依赖 patch）。</summary>
    Delete,

    /// <summary>外来修改补丁（D16 自动生成，记录外部差异）。Content=磁盘最新文本（必填）；patch=检测前文本（LastKnownState 值，可空）。逆操作为 UndoExternalPatch。</summary>
    ExternalPatch,

    /// <summary>Write 的逆操作。Content=恢复内容（null 表示删除文件，即原 Write 为新建）；patch=撤销前内容。</summary>
    UndoWrite,

    /// <summary>Replace 的逆操作。OldText/NewText 为互换后的替换对；patch=null。</summary>
    UndoReplace,

    /// <summary>Delete 的逆操作。Content=恢复的文件内容；patch=null。</summary>
    UndoDelete,

    /// <summary>ExternalPatch 的逆操作。Content=检测前文本（恢复目标）；patch=检测后文本。</summary>
    UndoExternalPatch,
}

/// <summary>
/// 逆操作不可用原因。
/// </summary>
public enum InverseUnavailableReason
{
    /// <summary>缺少 patch（修改前全量内容），无法推导恢复操作。</summary>
    MissingPatch,

    /// <summary>不支持的操作类型。</summary>
    UnsupportedType,
}

/// <summary>
/// 文件操作条目——对单个文件的一次可逆原子操作。
/// 条目不含路径：路径由所属 <see cref="FileOperationStack.FilePath"/>（绝对路径）承载，栈自描述。
/// 非空字段组合约定：Write→Content；Replace→OldText+NewText；Delete→patch；ExternalPatch→Content（patch 可空）；
/// UndoWrite→Content（null=删除文件）/UndoDelete→Content/UndoReplace→OldText+NewText/UndoExternalPatch→Content。
/// </summary>
public sealed class FileOperation
{
    /// <summary>操作唯一 ID。</summary>
    public Guid OpId { get; set; } = Guid.NewGuid();

    /// <summary>操作类型。</summary>
    public OperationType Type { get; set; }

    /// <summary>替换前的文本（Replace/UndoReplace 使用）。</summary>
    public string? OldText { get; set; }

    /// <summary>替换后的文本（Replace/UndoReplace 使用）。</summary>
    public string? NewText { get; set; }

    /// <summary>全量内容（Write/ExternalPatch 及对应逆操作使用；UndoWrite 的 Content=null 表示删除文件）。</summary>
    public string? Content { get; set; }

    /// <summary>修改前文件全量内容（仅不可逆操作依赖：Write/Delete/ExternalPatch 及对应逆操作；可空）。</summary>
    public string? Patch { get; set; }

    /// <summary>产生操作的 agent。</summary>
    public string AgentId { get; set; } = "";

    /// <summary>委托产生的操作标记归属；非委托操作可空。类型与委托体系一致（DelegationBackendModule.DelegationId 为 string，如 Guid.NewGuid().ToString("N")）。</summary>
    public string? DelegationId { get; set; }

    /// <summary>
    /// 产生操作的来源工具名（WriteFile/ReplaceInFile/DeleteFile/ExternalPatch）。
    /// 可空——旧镜像无此字段；null 时展示层按 <see cref="Type"/> 降级推导。
    /// </summary>
    public string? ToolName { get; set; }

    /// <summary>操作时间（UTC）。</summary>
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;

    /// <summary>是否为逆操作条目（Type 带 Undo 前缀）。供 redo 栈过滤与列表展示区分。</summary>
    [JsonIgnore]
    public bool IsInverse =>
        Type is OperationType.UndoWrite or OperationType.UndoReplace or OperationType.UndoDelete or OperationType.UndoExternalPatch;

    /// <summary>
    /// 推导本操作的逆操作（撤销所需的反向操作）。
    /// Replace/UndoReplace 由参数互换推导；Write/UndoWrite 按 patch 区分恢复内容或删除/重建；
    /// Delete/ExternalPatch 依赖 patch，缺失时返回不可用（MissingPatch）。
    /// 逆操作元数据：opId 新生成，agentId/delegationId 继承原操作，timestamp 为当前 UTC 时间。
    /// </summary>
    public (FileOperation? Inverse, InverseUnavailableReason? Reason) GetInverse()
    {
        FileOperation NewInverse(OperationType type, Action<FileOperation>? fill = null)
        {
            var inverse = new FileOperation
            {
                Type = type,
                AgentId = AgentId,
                DelegationId = DelegationId,
                ToolName = ToolName,
                Timestamp = DateTime.UtcNow,
            };
            fill?.Invoke(inverse);
            return inverse;
        }

        switch (Type)
        {
            case OperationType.Replace:
                return (NewInverse(OperationType.UndoReplace, i => { i.OldText = NewText; i.NewText = OldText; }), null);
            case OperationType.UndoReplace:
                return (NewInverse(OperationType.Replace, i => { i.OldText = NewText; i.NewText = OldText; }), null);
            case OperationType.Write:
                // patch 非空 → 恢复旧内容（Content=patch）；patch 为 null（新建）→ 删除文件（Content=null）
                return (NewInverse(OperationType.UndoWrite, i => { i.Content = Patch; i.Patch = Content; }), null);
            case OperationType.UndoWrite:
                // 对称推导：Content 非空 → 写回 Patch（原新内容）重建；Content=null（删除文件）→ 重建文件写 Patch（原写入内容）
                return (NewInverse(OperationType.Write, i => { i.Content = Patch; i.Patch = Content; }), null);
            case OperationType.Delete:
                return Patch is null
                    ? (null, InverseUnavailableReason.MissingPatch)
                    : (NewInverse(OperationType.UndoDelete, i => i.Content = Patch), null);
            case OperationType.UndoDelete:
                return (NewInverse(OperationType.Delete, i => i.Patch = Content), null);
            case OperationType.ExternalPatch:
                return Patch is null
                    ? (null, InverseUnavailableReason.MissingPatch)
                    : (NewInverse(OperationType.UndoExternalPatch, i => { i.Content = Patch; i.Patch = Content; }), null);
            case OperationType.UndoExternalPatch:
                return (NewInverse(OperationType.ExternalPatch, i => { i.Content = Patch; i.Patch = Content; }), null);
            default:
                return (null, InverseUnavailableReason.UnsupportedType);
        }
    }
}

/// <summary>
/// 文件操作模型 JSON 序列化选项（供持久化层复用）。
/// 与框架既有模块一致采用 JsonSerializerDefaults.Web（camelCase）；
/// 枚举序列化为 camelCase 字符串（如 "undoReplace"）；DateTime（UTC）序列化为 ISO 8601 round-trip（"O" 格式）。
/// </summary>
public static class FileOperationJson
{
    /// <summary>文件操作模型序列化选项：camelCase 属性 + camelCase 字符串枚举。</summary>
    public static JsonSerializerOptions DefaultOptions { get; } = CreateDefaultOptions();

    private static JsonSerializerOptions CreateDefaultOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return options;
    }
}
