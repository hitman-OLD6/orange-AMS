// 约定 Build 方法执行时抛异常——验证模块异常不阻断上下文构建。
using System;
using System.Collections.Generic;
using Orange.Ams;

public static class ThrowingDynamicPromptScript
{
    public static IEnumerable<ContextOperation> Build(Agent agent)
    {
        throw new InvalidOperationException("脚本执行异常（测试预期）");
    }
}
