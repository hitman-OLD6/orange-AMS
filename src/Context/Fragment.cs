namespace Orange.Ams;

/// <summary>
/// 片段——上下文中最小的数据单元。sealed 纯数据值，差异由 owner 模块表达。
/// </summary>
public sealed class Fragment
{
    /// <summary>片段唯一标识。</summary>
    public string Id { get; }

    /// <summary>片段文本内容。</summary>
    public string Content { get; }

    /// <summary>所属模块引用，null 表示无归属。</summary>
    public IModule? Owner { get; internal set; }

    /// <summary>
    /// 创建片段。
    /// </summary>
    public Fragment(string id, string content)
    {
        Id = id;
        Content = content;
    }
}
