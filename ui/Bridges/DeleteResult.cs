namespace Orange.Ams.UI.Bridges;

/// <summary>
/// 删除结果-- DeleteModule 门户的返回值，反馈成功/失败 + 错误信息。
/// 与 <see cref="EditResult"/> 平行。
/// </summary>
public sealed record DeleteResult(bool Success, string? Error)
{
    public static DeleteResult Ok() => new(true, null);
    public static DeleteResult Fail(string msg) => new(false, msg);
}
