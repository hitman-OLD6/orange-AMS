namespace Orange.Ams.Handles;

/// <summary>
/// 句柄状态（Handle State）。tool 句柄 3 态：未初始化 / 初始化完成 / 运行中；
/// agent 句柄 4 态：未初始化 / 初始化完成 / 运行中 / 挂起中。
/// 初始化完成态仅存在于"调用初始化到句柄调用 OnStart"之间；操作完成即销毁，销毁后离开状态空间。
/// </summary>
public enum HandleState
{
    /// <summary>未初始化——申请方已填充业务数据，流程尚未激活。</summary>
    Uninitialized,

    /// <summary>初始化完成——流程激活瞬间（Initialize 到 OnStart 之间）。</summary>
    Initialized,

    /// <summary>运行中——OnStart 后，异步执行进行中。</summary>
    Running,

    /// <summary>挂起中——agent 句柄 4 态：等待用户输入/驱动/汇报。</summary>
    Suspended,
}
