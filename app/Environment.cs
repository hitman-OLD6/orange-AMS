namespace Orange.Ams.App;

using System.Text;

using Orange.Ams.Config;

/// <summary>
/// 环境逻辑静态工具（ADR 0029）——workspace 定位/ai-services 查找/配置文件定位。
/// 环境逻辑在 app 层，内核不含环境逻辑。
/// 配置文件与 AMS 根目录定位均只查 exe 所在目录（AppContext.BaseDirectory），不向上搜索。
/// </summary>
public static class Environment
{
    /// <summary>配置文件默认名称。</summary>
    public const string DefaultConfigFileName = "orange-config.json";

    /// <summary>AI 服务目录默认名称（保留常量，供外部引用）。</summary>
    public const string DefaultAiServicesDirName = "ai-services";

    /// <summary>
    /// 定位配置文件：仅检查 exe 同目录（AppContext.BaseDirectory）下是否存在 orange-config.json。
    /// 未找到返回 null（不回退父目录）。
    /// </summary>
    public static string? LocateConfigFile()
    {
        var path = Path.Combine(AppContext.BaseDirectory, DefaultConfigFileName);
        return File.Exists(path) ? path : null;
    }

    /// <summary>
    /// 定位或生成配置文件：仅查 exe 同目录；不存在时自动生成默认模板（复用 GenerateTemplate）。
    /// 生成失败（无写权限等）不抛错——返回路径，加载时由默认配置表兜底。
    /// </summary>
    public static string LocateOrCreateConfigFile()
    {
        var path = Path.Combine(AppContext.BaseDirectory, DefaultConfigFileName);
        if (File.Exists(path))
            return path;

        try
        {
            GlobalConfigManager.GenerateTemplate(path);
        }
        catch (IOException)
        {
            // 容错：生成失败继续返回路径，加载时以默认配置表运行
        }
        catch (UnauthorizedAccessException)
        {
            // 容错：同上
        }

        return path;
    }

    /// <summary>
    /// 定位 AMS 根目录：配置值非空时直接使用；否则默认 exe 所在目录（AppContext.BaseDirectory），
    /// 不向上搜索、不抛异常。
    /// </summary>
    public static string LocateAmsRoot(string? configValue)
    {
        if (!string.IsNullOrWhiteSpace(configValue))
            return Path.GetFullPath(configValue);

        return AppContext.BaseDirectory;
    }

    /// <summary>
    /// 归一化 workspace 路径为绝对路径。空值返回 exe 所在目录（AppContext.BaseDirectory），
    /// 与 LocateAmsRoot 回退基一致（路径边界裁定 2026-08-09：不回退进程当前目录 CWD）。
    /// </summary>
    public static string ResolveWorkspaceRoot(string? configValue)
    {
        if (string.IsNullOrWhiteSpace(configValue))
            return Path.GetFullPath(AppContext.BaseDirectory);
        return Path.GetFullPath(configValue);
    }

    /// <summary>
    /// 解析项目级数据路径并校验位于工作区内（路径边界裁定 2026-08-09 QI12-a）。
    /// 项目级数据（archiveStorePath / assetRegistryPath）默认落在 workspaceRoot 下；
    /// 若配置值解析后越出工作区 → 警告并回退到工作区内默认值，防止项目级数据写到工作区外。
    /// </summary>
    /// <param name="configValue">配置原值（archiveStorePath 绝对或相对；assetRegistryPath 相对或绝对，空则用默认）。</param>
    /// <param name="workspaceRoot">已解析的工作区根目录。</param>
    /// <param name="configKey">配置键名（仅用于警告文案）。</param>
    /// <param name="isPathRootedTolerant">允许配置值为独立绝对路径（assetRegistryPath 场景，仅警告不强制回退）。</param>
    public static string ResolveProjectDataPath(
        string configValue, string workspaceRoot, string configKey, bool isPathRootedTolerant = false)
    {
        if (string.IsNullOrWhiteSpace(configValue))
            return workspaceRoot;

        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspaceRoot));
        var resolved = Path.GetFullPath(configValue);

        // 解析结果是否在工作区内
        var inside = resolved.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || string.Equals(
                resolved.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), root,
                StringComparison.OrdinalIgnoreCase);

        if (!inside)
        {
            Console.Error.WriteLine(
                $"[OrangeApp] 警告: {configKey} 配置值 '{configValue}' 解析到工作区外 '{resolved}'，" +
                (isPathRootedTolerant
                    ? "资产注册表允许独立路径，继续使用该值。"
                    : $"已回退到工作区根目录 '{root}'。"));
            return isPathRootedTolerant ? resolved : workspaceRoot;
        }

        return resolved;
    }

    /// <summary>
    /// 确保工作区根目录存在四个工作区文档空白模板（USER/PROJECT/COMMUNICATION/RULE.md）。
    /// 缺失则创建，已存在不覆盖（保留用户已填内容）。不依赖项目模式（模板始终就绪，开启项目模式时立即可用）。
    /// </summary>
    public static void EnsureWorkspaceDocTemplates(string workspaceRoot)
    {
        if (string.IsNullOrWhiteSpace(workspaceRoot)) return;

        var templates = new (string FileName, string Title, string Purpose)[]
        {
            ("USER", "用户画像", "记录本项目的主要用户特征、使用场景、偏好与约束。"),
            ("PROJECT", "项目概述、现状和规划", "描述项目目标、技术架构、当前进展与未来规划。"),
            ("COMMUNICATION", "通用规则（语言风格与回复规则）", "约定 agent 的语言风格、回复格式等通用交互规则。"),
            ("RULE", "项目级业务规则", "记录项目特有的业务约束、开发规范与术语定义。"),
        };

        foreach (var (fileName, title, purpose) in templates)
        {
            var path = Path.Combine(workspaceRoot, fileName + ".md");
            if (File.Exists(path)) continue; // 已存在不覆盖
            try
            {
                File.WriteAllText(path, BuildTemplate(title, purpose),
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }
            catch
            {
                // 写失败忽略（只读目录等），不阻塞启动
            }
        }
    }

    private static string BuildTemplate(string title, string purpose)
    {
        return $"# {title}\r\n\r\n"
             + $"> 工作区文档（自动生成模板）：{purpose}\r\n"
             + "> 项目模式开启时，该文件内容会按 role 声明注入 agent 上下文。请在此填写实际内容。\r\n";
    }
}
