namespace Orange.Ams;

/// <summary>
/// 消息作者角色——标识消息来源（System/User/Assistant/Tool 等）。
/// 替代 SK 的 Microsoft.SemanticKernel.ChatCompletion.AuthorRole，AMS 不依赖 SK。
/// </summary>
public sealed class AuthorRole
{
    /// <summary>角色标签字符串。</summary>
    public string Label { get; }

    /// <summary>创建角色实例。</summary>
    public AuthorRole(string label)
    {
        Label = label ?? throw new ArgumentNullException(nameof(label));
    }

    /// <summary>系统角色。</summary>
    public static readonly AuthorRole System = new("system");

    /// <summary>用户角色。</summary>
    public static readonly AuthorRole User = new("user");

    /// <summary>助手角色。</summary>
    public static readonly AuthorRole Assistant = new("assistant");

    /// <summary>工具角色。</summary>
    public static readonly AuthorRole Tool = new("tool");

    public override string ToString() => Label;

    public override bool Equals(object? obj) =>
        obj is AuthorRole other && string.Equals(Label, other.Label, StringComparison.OrdinalIgnoreCase);

    public override int GetHashCode() => StringComparer.OrdinalIgnoreCase.GetHashCode(Label);

    public static bool operator ==(AuthorRole? left, AuthorRole? right) =>
        left is null ? right is null : left.Equals(right);

    public static bool operator !=(AuthorRole? left, AuthorRole? right) => !(left == right);
}
