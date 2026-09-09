namespace Orange.Ams.App;

using Orange.Ams.Config;

/// <summary>
/// 框架级配置类型注册（ADR 0029）。
/// app Initialize 时向 GlobalConfigManager.RegisterConfigType 注册框架级配置子类，
/// 供 GenerateTemplate 遍历生成默认占位配置文件。
/// </summary>
public static class FrameworkConfigRegistration
{
    private static bool s_registered;

    /// <summary>注册框架级配置类型到全局配置管理器。幂等。</summary>
    public static void Register()
    {
        if (s_registered)
            return;

        GlobalConfigManager.RegisterConfigType(
            OrangeAppConfig.ConfigModuleTypeId,
            () => OrangeAppConfig.CreateDefaultInstance());

        s_registered = true;
    }
}
