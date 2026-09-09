using Orange.Ams.Context;
using Orange.Ams.Serialization;
using Orange.Ams.Tests.TestHelpers;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// RoleSwitchSystem 测试——ApplyRole 字段更新 + SwitchRole 编排 + 异常处理。
/// 注：_isFlowIdle 死锁防护测试需要流程测试基础设施（mock AI 服务 + RunAsync），
/// 现有测试项目无流程测试模式，待流程测试基础设施建立后补充。
/// </summary>
public class RoleSwitchSystemTests
{
    /// <summary>测试用目标 Role（RoleId = "SwitchTargetRole"）。</summary>
    private static class SwitchTargetRole
    {
        public static RoleDefinition Definition { get; } = new RoleDefinition
        {
            RoleId = "SwitchTargetRole",
            Name = "切换目标角色",
            PromptText = "目标角色提示词内容",
            AllowedDelegationTypes = new List<string>(),
            AllowedToolNames = new List<string> { "SubmitInternalReport", "SomeTool" },
        };
    }

    private static Agent CreateAgent(RoleDefinition role)
    {
        var manager = new AiService.AiServiceManager();
        var options = new AgentOptions(
            new ConfigModule(),
            RoleModule.CreateFrom(role),
            new InstructionModule(),
            new ContextManagerModule(),
            new ConversationModule(),
            new AiServiceModule(manager),
            new ToolRegistryModule(),
            new DelegationHandlerModule(),


            new ArchiveModule(new InMemoryArchiveStore()),
            new AgentFlowModule());
        return AgentBuilder.Create(options);
    }

    [Fact]
    public void ApplyRole_UpdatesAllFieldsAndDefinition()
    {
        // 用 NoDelegationTestRole 创建 RoleModule
        var module = RoleModule.CreateFrom(NoDelegationTestRole.Definition);

        // ApplyRole 切换到 SwitchTargetRole
        module.ApplyRole(SwitchTargetRole.Definition);

        // 验证全部字段已更新
        Assert.Equal("SwitchTargetRole", module.RoleId);
        Assert.Equal("切换目标角色", module.Name);
        Assert.Equal("目标角色提示词内容", module.PromptText);
        Assert.Equal(SwitchTargetRole.Definition.AllowedDelegationTypes.OrderBy(t => t), module.AllowedDelegationTypes.OrderBy(t => t));
        Assert.Equal(SwitchTargetRole.Definition.AllowedToolNames.OrderBy(t => t), module.AllowedToolNames.OrderBy(t => t));
        Assert.Equal(SwitchTargetRole.Definition, module.RoleDefinition);
    }

    [Fact]
    public void SwitchRole_UpdatesRoleData()
    {
        // 注册目标 RoleDefinition
        RoleDefinitionRegistry.Register(SwitchTargetRole.Definition);

        // 用 NoDelegationTestRole 创建 Agent
        var agent = CreateAgent(NoDelegationTestRole.Definition);
        var roleSwitch = agent.Role!.RoleSwitchSystem!;
        Assert.NotNull(roleSwitch);

        // 初始状态
        Assert.Equal("NoDelegationTestRole", agent.Role!.RoleId);

        // 切换到 SwitchTargetRole
        roleSwitch.SwitchRole("SwitchTargetRole");

        // 验证 RoleModule 数据已更新
        Assert.Equal("SwitchTargetRole", agent.Role!.RoleId);
        Assert.Equal("切换目标角色", agent.Role!.Name);
        Assert.Equal("目标角色提示词内容", agent.Role!.PromptText);
        Assert.Contains("SubmitInternalReport", agent.Role!.AllowedToolNames);
    }

    [Fact]
    public void SwitchRole_UnregisteredRole_ThrowsArgumentException()
    {
        var agent = CreateAgent(NoDelegationTestRole.Definition);
        var roleSwitch = agent.Role!.RoleSwitchSystem!;

        Assert.Throws<ArgumentException>(() => roleSwitch.SwitchRole("NonExistentRole_xyz"));
    }

    [Fact]
    public void RoleSwitchSystem_CreatedByRoleModuleCreateSystems()
    {
        var agent = CreateAgent(NoDelegationTestRole.Definition);
        Assert.NotNull(agent.Role!.RoleSwitchSystem);
    }
}
