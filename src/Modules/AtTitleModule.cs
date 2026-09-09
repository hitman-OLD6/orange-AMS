using Orange.Ams.Serialization;

namespace Orange.Ams;

/// <summary>
/// AT 标题模块——主 agent 持有的轻量模块（S6，2026-08-24）。
/// 持所属 [AT 标题](../../Handles/CONTEXT.md)（经 SetAtTitle 工具写入，可覆盖重命名），归档序列化/读档恢复；
/// 归档时经 ArchiveSystem.UpdateIndex 写入 MainAgentEntry.Title 持久化到 index.json。
/// 仅主 agent 持有（CreateMainAgent/LoadMainAgent 统一注册）。
/// </summary>
public sealed class AtTitleModule : ModuleBase
{
    /// <summary>AT 标题（空 = 未命名，显示回退派生名）。</summary>
    public string Title { get; set; } = "";

    /// <inheritdoc />
    protected override void WriteArchive(ArchiveWriter writer)
    {
        if (!string.IsNullOrEmpty(Title))
            writer.Write("title", Title);
    }

    /// <inheritdoc />
    protected override void ReadArchive(ArchiveReader reader)
    {
        Title = reader.ReadNullableString("title") ?? "";
    }
}
