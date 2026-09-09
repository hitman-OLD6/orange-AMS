using System.Text.Json;

namespace Orange.Ams.Assets;

/// <summary>
/// 资产包注册表——声明资产包加载顺序（框架不直接扫描 packages 目录，只读此注册表）。
/// 顺序即加载/覆盖顺序（后加载覆盖前加载，兼容拓展/补丁语义）。UI 负责维护（部分 5）。
/// </summary>
public sealed class AssetRegistryFile
{
    /// <summary>有序资产包 ID 列表。</summary>
    public List<string> Packages { get; set; } = new();

    /// <summary>
    /// 从路径加载资产包注册表。
    /// 文件缺失 → null + corrupted=false（空注册表）；JSON 损坏 → 备份原文件后 null + corrupted=true（M-9）。
    /// </summary>
    public static AssetRegistryFile? Load(string path, out bool corrupted)
    {
        corrupted = false;
        try
        {
            if (!File.Exists(path))
                return null;
            var json = File.ReadAllText(path);
            var file = JsonSerializer.Deserialize<AssetRegistryFile>(json, DefinitionsJsonOptions.Options);
            if (file is not null)
                return file;
            // 反序列化返回 null（空对象）也视为损坏
            corrupted = true;
            BackupCorruptFile(path);
            return null;
        }
        catch
        {
            // M-9：损坏注册表先备份原文件再返回 null——避免后续 Save 空注册表覆盖导致数据丢失
            corrupted = true;
            BackupCorruptFile(path);
            return null;
        }
    }

    /// <summary>备份损坏的注册表文件为 .corrupt 副本（M-9：数据保留，供人工恢复）。</summary>
    private static void BackupCorruptFile(string path)
    {
        try
        {
            if (!File.Exists(path))
                return;
            var backupPath = path + ".corrupt-" + DateTime.Now.ToString("yyyyMMddHHmmss");
            File.Copy(path, backupPath, overwrite: true);
        }
        catch
        {
            // 备份失败不阻断（损坏文件本身仍存在，未被覆盖即可）
        }
    }

    /// <summary>写盘（UI 修改后调用）。</summary>
    public void Save(string path)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllText(path, JsonSerializer.Serialize(this, DefinitionsJsonOptions.Options));
    }
}
