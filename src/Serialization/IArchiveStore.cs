using System.Text.Json.Nodes;

namespace Orange.Ams.Serialization;

/// <summary>
/// 存档存储接口--抽象存档持久化后端（ADR 0025）。
/// 存档 ID 格式：{agentId}#{version}。
/// 嵌套目录结构：主 agent 存档在 {mainAgentId}/{version}.json，
/// 子 agent 递归嵌套在 {mainAgentId}/children/{subAgentId}/{version}.json。
/// </summary>
public interface IArchiveStore
{
    /// <summary>存档基础目录（文件系统存储用，内存存储返回空字符串）。</summary>
    string BaseDirectory => "";

    /// <summary>保存存档。返回完整存档 ID（{agentId}#{version}）。</summary>
    /// <param name="agentId">Agent ID。</param>
    /// <param name="version">版本号。</param>
    /// <param name="data">存档 JSON 数据。</param>
    /// <param name="relativePath">
    /// 相对于主 agent 目录的路径。主 agent 为空字符串，子 agent 为 <c>children/{subId}</c>（递归拼接）。
    /// 文件系统存储用于定位嵌套目录；内存存储忽略此参数。
    /// </param>
    string Save(Guid agentId, int version, JsonObject data, string relativePath = "");

    /// <summary>加载存档。返回存档 JsonObject（不存在返回 null）。Store 内部通过 index/meta 定位文件路径。</summary>
    JsonObject? Load(string archiveId);

    /// <summary>存档是否存在。Store 内部通过 index/meta 定位文件路径。</summary>
    bool Exists(string archiveId);

    /// <summary>查询指定 Agent 的最高版本号（无存档返回 0）。</summary>
    /// <param name="agentId">Agent ID。</param>
    /// <param name="relativePath">相对于主 agent 目录的路径（同 Save）。</param>
    int GetLatestVersion(Guid agentId, string relativePath = "");

    /// <summary>列出指定 Agent 的所有存档版本号（升序，无存档返回空列表）。</summary>
    /// <param name="agentId">Agent ID。</param>
    /// <param name="relativePath">相对于主 agent 目录的路径（同 Save）。</param>
    IReadOnlyList<int> GetVersions(Guid agentId, string relativePath = "");

    /// <summary>删除指定 Agent 的单个版本存档。返回是否删除成功（文件不存在返回 false）。</summary>
    /// <param name="agentId">Agent ID。</param>
    /// <param name="version">版本号。</param>
    /// <param name="relativePath">相对于主 agent 目录的路径（同 Save）。</param>
    bool Delete(Guid agentId, int version, string relativePath = "");

    // ═══ index.json / meta.json 管理（FileSystemArchiveStore 实际实现） ═══

    /// <summary>加载框架级归档索引。不存在返回 null。</summary>
    ArchiveIndex? LoadIndex();

    /// <summary>保存框架级归档索引。</summary>
    void SaveIndex(ArchiveIndex index);

    /// <summary>加载指定主 agent 的子 agent 树元数据。不存在返回 null。</summary>
    ArchiveMeta? LoadMeta(Guid mainAgentId);

    /// <summary>保存指定主 agent 的子 agent 树元数据。</summary>
    void SaveMeta(Guid mainAgentId, ArchiveMeta meta);

    /// <summary>删除指定主 agent 的整个归档目录（含子 agent）。返回是否成功。</summary>
    bool DeleteMainAgentArchive(Guid mainAgentId);

    // ═══ at-snapshot.json 管理（阶段 4 G4，2026-08-18）═══

    /// <summary>
    /// 保存 AT 归档快照（at-snapshot.json）——主 agent 归档时写入，覆盖式单文件（最新版快照，裁定 3-a）。
    /// 快照承载「句柄树元数据 + 每 agent 步骤位置 + 自动激活列表」，读档恢复句柄元数据/跨 AT 诊断用（Q1-a-1）。
    /// </summary>
    /// <param name="mainAgentId">主 agent ID（快照按主 agent 维度存储）。</param>
    /// <param name="snapshot">序列化快照（<see cref="ArchiveManager.SerializeSnapshot"/> 产物）。</param>
    void SaveSnapshot(Guid mainAgentId, JsonObject snapshot);

    /// <summary>加载 AT 归档快照（at-snapshot.json）。不存在返回 null。</summary>
    JsonObject? LoadSnapshot(Guid mainAgentId);

    /// <summary>
    /// 删除指定子 agent 的整个归档（含全部版本 + 递归后代子目录）。返回是否成功（不存在返回 true 幂等）。
    /// 供外部删除委托后端时同步清除子 agent 归档（Q2b）。
    /// </summary>
    /// <param name="mainAgentId">所属主 agent ID。</param>
    /// <param name="subAgentId">要删除归档的子 agent ID。</param>
    bool DeleteSubAgentArchives(Guid mainAgentId, Guid subAgentId);

    /// <summary>
    /// 扫描存档目录重建归档索引。用于 index 不存在/损坏时的兜底恢复。
    /// 损坏检测：主 agent 目录中无 .json 文件 = 损坏，不纳入索引。
    /// </summary>
    ArchiveIndex RebuildIndex();
}
