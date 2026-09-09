namespace Orange.Ams.Tests.TestHelpers;

/// <summary>
/// 测试用无委托能力 Role——AllowedDelegationTypes 为空，不注入委托协议提示词。
/// 用于上下文构建等需要精确控制贡献者数量的测试。
/// POCO 定义，经 RoleModule.CreateFrom(Definition) 创建模块。
/// </summary>
public static class NoDelegationTestRole
{
    public static RoleDefinition Definition { get; } = new RoleDefinition
    {
        RoleId = "NoDelegationTestRole",
        Name = "测试角色（无委托）",
        PromptText = "测试角色提示词",
        AllowedDelegationTypes = new List<string>(),
        AllowedToolNames = new List<string>(),
    };
}
