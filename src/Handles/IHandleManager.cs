// 句柄管理器接口（IHandleManager）已废弃（I7 裁定：句柄基类改为持 AgentTask 引用）。本文件 #if false 屏蔽，仅作历史参考。
#if false
namespace Orange.Ams.Handles;

/// <summary>
/// 句柄管理器接口——句柄注册地 + 局部合法性判定入口。
/// 句柄不自行判定合法性，经管理器上方法验证（R5/Q12a 裁定）；管理器状态为唯一合法性信息源。
/// 供 <see cref="Handle"/> 基类反向引用管理器（验证 + 注销），避免句柄强依赖具体管理器类型。
/// </summary>
public interface IHandleManager
{
    /// <summary>注册句柄。id 冲突抛 InvalidOperationException。</summary>
    void Register(Handle handle);

    /// <summary>注销句柄。不存在返回 false（幂等）。</summary>
    bool Unregister(string handleId);

    /// <summary>按 id 查询句柄。找不到返回 null。</summary>
    Handle? TryGet(string handleId);

    /// <summary>验证句柄执行指定控制操作的合法性，非法抛 InvalidOperationException（fail-fast）。</summary>
    void Validate(Handle handle, HandleControlOperation op);
}
#endif
