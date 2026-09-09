using System.Text;
using Orange.Ams.Context;
using Orange.Ams.Context.Records;
using Orange.Ams.Editing;
using Orange.Ams.Serialization;
using Orange.Ams.Tools;

namespace Orange.Ams.Skills;

/// <summary>
/// Skill 窗口模块——窗口化模块，注入 skill 全文到 document section。
/// 位置：priority 190（早于 FileWindow 等 document 区注入者），skill 按读取顺序排列在文档区开头（对话历史之前）。
/// 持久化：skill 注入缓存（CachedContent）+ 元数据（SkillId/SkillName）+ 缓存失效标记 + 归属 RoleId。
/// 注入缓存模式：首次 build（缓存为空）或缓存失效标记置位时从源（skill 文件 / MCP）拉取文本建立缓存；
/// 后续 build 用缓存注入不再访问源。用户可经外部可编辑接口编辑缓存内容（不改 skill 原文）；
/// 改原文 = 修改 skill 源 + 标记缓存失效 → 下次 build 重新拉取重建。
/// 静态模式并入缓存：读档后源（SkillRegistry）不存在时直接用已归档缓存注入，源重新出现后由用户手动标记失效刷新（无自动复活）。
/// </summary>
[ContextContributor(190)]
public sealed class SkillModule : ModuleBase, IContextContributor, IExternallyEditable, IExternallyDeletable
{
    public string SkillId { get; internal set; }
    public string SkillName { get; internal set; }

    /// <summary>
    /// 注入缓存正文（去 front matter 后的 skill 全文，Build 时注入）。
    /// 首次 build 或失效重建时从源拉取填充；用户可经外部编辑接口修改（不改 skill 原文）。
    /// </summary>
    public string CachedContent { get; internal set; }

    /// <summary>
    /// 缓存失效标记——true 时下次 Build 从源重新拉取文本重建缓存并自动清除。
    /// 除非用户手动标记，缓存不自动重建（源被外部修改也不自动失效）。
    /// 持久化，随模块归档。
    /// </summary>
    public bool CacheInvalidated { get; internal set; }

    /// <summary>
    /// skill 窗口归属 RoleId（创建时快照，不随 role 切换漂移）。
    /// 供上下文注入条目的通用 Role 可见性过滤使用。空串=无归属（保留可见）。
    /// 读档恢复时为空（静态模式回退可见）。
    /// </summary>
    public string OwnerRoleId { get; internal set; }

    /// <summary>
    /// 创建 skill 窗口模块。
    /// </summary>
    /// <param name="ownerRoleId">skill 窗口归属 RoleId（创建时当前 agent role 快照）。</param>
    public SkillModule(string skillId, string skillName, string cachedContent, string ownerRoleId = "")
    {
        SkillId = skillId ?? throw new ArgumentNullException(nameof(skillId));
        SkillName = skillName ?? string.Empty;
        CachedContent = cachedContent ?? throw new ArgumentNullException(nameof(cachedContent));
        OwnerRoleId = ownerRoleId ?? "";
    }

    internal SkillModule()
    {
        SkillId = "";
        SkillName = "";
        CachedContent = "";
        OwnerRoleId = "";
    }

    public ContextOperationContainer Build(ContextOperationContainer operations, BuildContext context)
    {
        // 注入缓存模式：缓存为空（首次）或失效标记置位时，尝试从源重建缓存
        if (CacheInvalidated || string.IsNullOrEmpty(CachedContent))
        {
            if (TryRebuildCacheFromSource())
            {
                CacheInvalidated = false; // 重建成功自动清除标记
            }
            else
            {
                // 重建失败（源不可用 / MCP 型无法同步拉取）：保留旧缓存注入；
                // 清除标记避免每次 build 重复尝试（用户可再次手动标记失效）
                CacheInvalidated = false;
            }
        }

        // 反思模式：XML 风格包装 + ====== 隔断（与提示词片段/反思对象/委托块隔离，防多工作流冲突）
        var buildId = Guid.NewGuid().ToString();
        var content = Owner?.Config?.ReflectionMode == true
            ? ReflectionWrapping.Wrap("skill", new Dictionary<string, string>
            {
                ["id"] = SkillId,
                ["name"] = SkillName,
            }, CachedContent)
            : $"## Skill: {SkillName}\nSkill ID: {SkillId}\n---\n{CachedContent}";
        var sb = new StringBuilder();
        sb.AppendLine(content);
        // 上下文注入条目：包裹 UserRecord（author=user，OwnerRoleId=创建时快照），tag="skill-window"
        var record = new UserRecord(
            Guid.NewGuid().ToString("N"),
            sb.ToString(),
            DateTime.UtcNow,
            OwnerRoleId);
        var entry = new ContextInjectionEntry(buildId + "#skill-entry", record, "skill-window");
        operations.Add(new InjectOperation("reference", entry));
        return operations;
    }

    /// <summary>
    /// 从源同步重建缓存（Build 内调用，仅文件型可同步拉取）。
    /// 文件型：SkillRegistry 条目缓存内容优先，缺省读文件 + 去 front matter。
    /// MCP 型（注册表无条目）：返回 false，保留旧缓存（失效重建延迟到下次打开/加载入口异步刷新）。
    /// </summary>
    private bool TryRebuildCacheFromSource()
    {
        if (SkillRegistry.Get(SkillId) is FileSkillEntry fileEntry)
        {
            var content = fileEntry.Content;
            if (content is null)
            {
                try
                {
                    content = System.IO.File.ReadAllText(fileEntry.FilePath);
                    content = SkillPathHelper.StripFrontMatter(content);
                }
                catch
                {
                    return false;
                }
            }
            CachedContent = content;
            SkillName = fileEntry.Name;
            return true;
        }
        return false;
    }

    /// <inheritdoc />
    protected override void WriteArchive(ArchiveWriter writer)
    {
        writer.Write("skillId", SkillId);
        writer.Write("skillName", SkillName);
        writer.Write("cachedContent", CachedContent);
        writer.Write("cacheInvalidated", CacheInvalidated);
    }

    /// <inheritdoc />
    protected override void ReadArchive(ArchiveReader reader)
    {
        SkillId = reader.ReadString("skillId");
        SkillName = reader.ReadString("skillName");
        // 旧存档迁移：cachedContent 缺失 → 旧键 formattedContent 回填
        var cached = reader.ReadNullableString("cachedContent");
        if (string.IsNullOrEmpty(cached))
            cached = reader.ReadNullableString("formattedContent");
        CachedContent = cached ?? "";
        CacheInvalidated = reader.ReadBool("cacheInvalidated");
    }

    // ===== IExternallyEditable（外部编辑，面向用户）=====

    /// <inheritdoc />
    /// <remarks>暴露 skillName/CachedContent/CacheInvalidated 可编辑。SkillId/OwnerRoleId 不入快照（不可编辑）。</remarks>
    public EditSnapshotWriter WriteSnapshot()
    {
        var w = new EditSnapshotWriter();
        w.WriteType("SkillModule");
        w.Write("skillName", SkillName);
        w.Write("cachedContent", CachedContent);
        w.Write("cacheInvalidated", CacheInvalidated);
        return w;
    }

    /// <inheritdoc />
    public void ApplySnapshot(EditSnapshotReader reader)
    {
        SkillName = reader.Read<string>("skillName");
        CachedContent = reader.Read<string>("cachedContent");
        CacheInvalidated = reader.Read<bool>("cacheInvalidated");
    }
}
