// 动态提示词脚本——约定 Build 方法返回操作容器（ContextOperationContainer，用现有静态工厂）。
using System;
using Orange.Ams;

public static class DynamicPromptContainerScript
{
    public static ContextOperationContainer Build(Agent agent)
    {
        return ContextOperationContainer.InjectFragment(
            "system",
            AuthorRole.System,
            new Fragment(Guid.NewGuid().ToString(), "动态提示词：外部脚本注入（容器形式）"));
    }
}
