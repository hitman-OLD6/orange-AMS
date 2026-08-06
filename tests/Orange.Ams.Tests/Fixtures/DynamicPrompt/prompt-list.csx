// 动态提示词脚本——约定 Build 方法返回操作列表（IEnumerable<ContextOperation>）。
using System;
using System.Collections.Generic;
using Orange.Ams;

public static class DynamicPromptListScript
{
    public static IEnumerable<ContextOperation> Build(Agent agent)
    {
        var fragmentId = Guid.NewGuid().ToString();
        var fragment = new Fragment(fragmentId, "动态提示词：外部脚本注入（列表形式）");
        var message = new Message(fragmentId + "#msg", AuthorRole.System, new[] { fragment });
        message.Tags.Add("dynamic-prompt");
        return new[]
        {
            new InjectOperation("system", new SingleMessageEntry(fragmentId + "#entry", message)),
        };
    }
}
