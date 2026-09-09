using System.Text.Json.Nodes;

namespace Orange.Ams.Serialization;

/// <summary>
/// 归档序列化接口——可持久化模块实现。
/// Serialize 将模块可持久化状态 + 运行时对象内部记录写入 JsonObject；
/// Deserialize 从 JsonObject 读取并填充字段 + 重建运行时对象。
/// </summary>
public interface IArchiveSerializable
{
    /// <summary>将模块状态序列化为 JsonObject（含可持久化字段 + 运行时对象内部记录）。</summary>
    JsonObject Serialize();

    /// <summary>从 JsonObject 反序列化：填充字段 + 重建运行时对象。</summary>
    void Deserialize(JsonObject data);
}
