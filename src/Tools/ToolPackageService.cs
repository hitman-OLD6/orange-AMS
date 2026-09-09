using Orange.Ams;

namespace Orange.Ams.Tools;

/// <summary>
/// 工具包加载编排服务（Q16 定稿）——LoadToolPackage / 读档恢复共用的加载与提交逻辑。
/// 事务性重载：预加载全部新工具（不触碰模块）→ 全部成功才提交（同步 ToolPackageRegistry + 替换 DynamicToolModule）；
/// 任一失败整体中止（保留旧版）。错误单次最多 5 条（Q13-c）。
/// </summary>
public static class ToolPackageService
{
    /// <summary>
    /// 预加载包（事务第一阶段）：从磁盘 manifest 加载全部工具到新会话。
    /// 成功返回会话（含全部 ToolFunction）；失败返回 null + 错误列表（≤5 条）。
    /// </summary>
    public static PackageLoadSession? LoadPackage(string packageId, out IReadOnlyList<string> errors)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);

        var manifest = ToolPackageStore.Load(packageId);
        if (manifest is null || manifest.PackageId != packageId)
        {
            errors = new[] { $"工具包 '{packageId}' 不存在或 manifest 损坏（{ToolPackageStore.GetManifestPath(packageId)}）" };
            return null;
        }

        var session = new PackageLoadSession();
        var errorList = new List<string>();
        foreach (var entry in manifest.Tools)
        {
            var metadata = entry.ToMetadata(packageId);
            var loader = ToolLoaderRegistry.Get(metadata.SourceType);
            if (loader is null)
            {
                errorList.Add($"{metadata.FullName}: 未注册 {metadata.SourceType} loader");
            }
            else
            {
                try
                {
                    var function = loader.Load(metadata, session);
                    if (function is not null)
                        session.AddTool(function);
                }
                catch (Exception ex)
                {
                    errorList.Add($"{metadata.FullName}: {ex.Message}");
                }
            }

            if (errorList.Count >= 5)
                break; // Q13-c：单次最多展示 5 个错误
        }

        if (errorList.Count > 0)
        {
            session.Unload();
            errors = errorList;
            return null;
        }

        errors = Array.Empty<string>();
        return session;
    }

    /// <summary>
    /// 提交包（事务第二阶段，仅全部加载成功时调用）：
    /// 同步 ToolPackageRegistry（ReplacePackage + BindExecutable，磁盘为准）→ 替换 DynamicToolModule（卸载旧包 + 注册新 + 记录会话）。
    /// </summary>
    public static void CommitPackage(string packageId, ToolPackageManifest manifest, PackageLoadSession session, DynamicToolModule module)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(module);

        // 1. 同步注册表（层1 元数据 + 层2 绑定，I6-a）
        var metadataList = manifest.Tools.Select(t => t.ToMetadata(packageId)).ToList();
        ToolPackageRegistry.ReplacePackage(packageId, manifest.Tags, metadataList);
        foreach (var function in session.Tools)
            ToolPackageRegistry.BindExecutable(function.Name, function);

        // 2. 替换动态模块（事务提交：卸载旧包 + 注册新 + 记录会话）
        module.ReplacePackage(packageId, session.Tools, session);
    }

    /// <summary>从磁盘读取包 manifest（供 LoadToolPackage 统计与提交用）；不存在返回 null。</summary>
    public static ToolPackageManifest? LoadManifest(string packageId) => ToolPackageStore.Load(packageId);
}
