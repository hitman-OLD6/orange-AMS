using System.Text.Json.Nodes;

using Orange.Ams.Config;
using Orange.Ams.Serialization;

namespace Orange.Ams;

/// <summary>
/// 任务配置模块——普通模块（非核心模块），持任务级配置覆盖（ADR 0029）。
/// 按 ModuleTypeId 分节存储 ConfigBase。任何 agent 可按需注册。
/// 合并时 ConfigSystem 向上搜索 agent 树：本 agent GetModule&lt;TaskConfigModule&gt;() →
/// 无则经 DelegationModule.ParentAgentId + AgentRegistry 找父 agent → 递归到根。
/// 主 agent 注册作为任务级源头，子 agent 通常不注册向上搜索找到主的。
/// 无 System（纯数据模块，普通模块不附着 System）。
/// </summary>
public sealed class TaskConfigModule : ModuleBase
{
    /// <summary>任务级配置（ModuleTypeId → ConfigBase）。</summary>
    private readonly Dictionary<string, ConfigBase> _taskConfigs = new();

    /// <summary>是否启用 grill 模式（grill Q10 决策A：直接 bool 字段，默认 false）。</summary>
    public bool EnableGrillMode { get; set; }

    /// <summary>
    /// 设置某模块类型的任务级覆盖。
    /// </summary>
    public void SetConfig(string moduleTypeId, ConfigBase config)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleTypeId);
        ArgumentNullException.ThrowIfNull(config);
        _taskConfigs[moduleTypeId] = config;
    }

    /// <summary>取某模块类型的任务级覆盖。不存在返回 null。</summary>
    public ConfigBase? GetConfig(string moduleTypeId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleTypeId);
        return _taskConfigs.TryGetValue(moduleTypeId, out var cfg) ? cfg : null;
    }

    /// <summary>所有任务级配置（供遍历）。</summary>
    public IReadOnlyDictionary<string, ConfigBase> AllConfigs => _taskConfigs;

    /// <inheritdoc />
    protected override void WriteArchive(ArchiveWriter writer)
    {
        var configsObj = new JsonObject();
        foreach (var (moduleTypeId, cfg) in _taskConfigs)
        {
            configsObj[moduleTypeId] = cfg.Serialize();
        }
        writer.Write("taskConfigs", configsObj);
        writer.Write("enableGrillMode", EnableGrillMode);
    }

    /// <inheritdoc />
    protected override void ReadArchive(ArchiveReader reader)
    {
        _taskConfigs.Clear();
        if (reader.ReadObject("taskConfigs") is { } configsObj)
        {
            foreach (var (moduleTypeId, value) in configsObj)
            {
                if (value is JsonObject cfgData)
                {
                    var cfg = ConfigBase.CreateFromJson(moduleTypeId, cfgData);
                    _taskConfigs[moduleTypeId] = cfg;
                }
            }
        }
        EnableGrillMode = reader.ReadBool("enableGrillMode");
    }
}
