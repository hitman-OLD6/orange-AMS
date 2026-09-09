// 故意编译失败的脚本（缺少右括号）——验证模块编译失败降级、不阻塞上下文构建。
using System;
using System.Collections.Generic;
using Orange.Ams;

public static class BrokenDynamicPromptScript
{
    public static IEnumerable<ContextOperation> Build(Agent agent)
    {
        return new[]
        {
            new InjectOperation("system", new SingleMessageEntry("x", new Message("y", AuthorRole.System, new[] { new Fragment("z", "broken-marker") }))),
    }
}
