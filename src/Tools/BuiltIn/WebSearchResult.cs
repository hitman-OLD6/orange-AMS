namespace Orange.Ams.Tools.BuiltIn;

/// <summary>搜索引擎搜索结果条目，供百度/必应等解析器共用。</summary>
/// <param name="Title">结果标题。</param>
/// <param name="Url">结果链接（尽量解析为真实 URL）。</param>
/// <param name="Snippet">结果摘要。</param>
/// <param name="Engine">来源引擎，如 "baidu" / "bing"。</param>
public readonly record struct WebSearchResult(string Title, string Url, string Snippet, string Engine);
