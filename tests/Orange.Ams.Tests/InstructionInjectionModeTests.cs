using Orange.Ams.AiService;
using Orange.Ams.Context;
using Orange.Ams.Handles;
using Orange.Ams.Tests.TestHelpers;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 指令注入模式测试（ADR 0038）——InstructionModule 的 InjectionMode 枚举化：
/// 默认 Full 等价旧 IsActive=true；None 不注入；GrillSubset 注入裁剪版基础指令。
/// </summary>
public class InstructionInjectionModeTests
{
    private static string BuildInstructionText(InjectionMode mode)
    {
        var module = new InstructionModule { InjectionMode = mode };
        var operations = new ContextOperationContainer();
        var result = module.Build(operations, new BuildContext());

        var op = Assert.Single(result.Operations);
        var injectOp = Assert.IsType<InjectOperation>(op);
        // grill-context-section-ordering：基础指令（Full）与 GrillSubset 均注入 system section（唯一 system）
        Assert.Equal("system", injectOp.Section);
        var messages = injectOp.Entry.ToMessages();
        var message = Assert.Single(messages);
        Assert.Equal(AuthorRole.System, message.Author);
        return message.Fragments[0].Content;
    }

    [Fact]
    public void Default_InjectionMode_IsFull()
    {
        // 默认构造等价旧 IsActive=true
        var module = new InstructionModule();
        Assert.Equal(InjectionMode.Full, module.InjectionMode);
    }

    [Fact]
    public void None_DoesNotInjectAnything()
    {
        var module = new InstructionModule { InjectionMode = InjectionMode.None };
        var operations = new ContextOperationContainer();
        var result = module.Build(operations, new BuildContext());

        Assert.Empty(result.Operations);
    }

    [Fact]
    public void Full_InjectsCompleteBaseInstruction()
    {
        // Full 注入基础指令：段落拆分后拼接与拆分前逐段等价（各段按序出现）
        // ADR 0042：无 Owner（等价默认 enableFileWindow=false）时不注入文件窗口段
        var text = BuildInstructionText(InjectionMode.Full);

        var loopIdx = text.IndexOf("## 循环模型", StringComparison.Ordinal);
        var toolIdx = text.IndexOf("## 工具纪律", StringComparison.Ordinal);
        var workspaceIdx = text.IndexOf("## Workspace 安全", StringComparison.Ordinal);
        var shellIdx = text.IndexOf("## Shell 工具安全", StringComparison.Ordinal);
        var gapIdx = text.IndexOf("## 能力缺口与工具化", StringComparison.Ordinal);

        Assert.True(loopIdx >= 0, "Full 应含循环模型段");
        Assert.True(toolIdx > loopIdx, "工具纪律应在循环模型后");
        Assert.DoesNotContain("## 文件窗口", text);
        Assert.True(workspaceIdx > toolIdx, "Workspace 安全应在工具纪律后");
        Assert.True(shellIdx > workspaceIdx, "Shell 安全应在 Workspace 安全后");
        Assert.True(gapIdx > shellIdx, "能力缺口段应在 Shell 安全后");
        // 循环模型段（2026-08-06 修订："无需工具 → 直接回复用户" 已移除）
        Assert.Contains("思考是否达到目标，是否需要新的信息", text);
        Assert.Contains("只读命令和带范围限制的参数", text);
        // 能力缺口与工具化段（阶段四）
        Assert.Contains("CapabilityGap（能力缺口）", text);
        Assert.Contains("package_ListToolPackages", text);
        Assert.Contains("批量处理大规模数据", text);
        // Workspace 安全段：内部管理文件范围精确化 + registry 进度提示（指令模块 registry 提示）
        Assert.Contains("`.ams` 与 `ai-services`", text);
        Assert.Contains("USER/PROJECT/COMMUNICATION/RULE.md", text);
        Assert.Contains(".ams-docs/registry.md", text);
        Assert.Contains("了解进度", text);
    }

    [Fact]
    public void GrillSubset_InjectsFormatAndFourSections_NoLoopModel()
    {
        var text = BuildInstructionText(InjectionMode.GrillSubset);

        // 含回复格式
        Assert.Contains("## 需要回复用户时", text);
        // 含三段 + 回复格式；ADR 0042：无 Owner（等价默认 enableFileWindow=false）不含文件窗口段
        Assert.Contains("## 工具纪律", text);
        Assert.DoesNotContain("## 文件窗口", text);
        Assert.Contains("## Workspace 安全", text);
        Assert.Contains("## Shell 工具安全", text);
        // 不含循环模型段（"无需工具 → 直接回复用户"与"禁止纯文本"冲突）
        Assert.DoesNotContain("## 循环模型", text);
        Assert.DoesNotContain("无需工具 → 直接回复用户", text);
    }

    [Fact]
    public void GrillSubset_DoesNotContainSubmitInquiryClause()
    {
        // 工具纪律段已移除 SubmitInquiry 澄清句（2026-08-06 修订：不含"不确定工具用法时，停止并说明情况"）
        var text = BuildInstructionText(InjectionMode.GrillSubset);

        Assert.DoesNotContain("SubmitInquiry", text);
        Assert.DoesNotContain("不确定工具用法时", text);
    }

    [Fact]
    public void GrillSubset_DoesNotInjectProtocols()
    {
        // 委托协议/询问协议不注入：GrillSubset 只注入 1 条 System 消息
        var module = new InstructionModule { InjectionMode = InjectionMode.GrillSubset };
        var operations = new ContextOperationContainer();
        var result = module.Build(operations, new BuildContext());

        var op = Assert.Single(result.Operations);
        var injectOp = Assert.IsType<InjectOperation>(op);
        var message = Assert.Single(injectOp.Entry.ToMessages());
        Assert.Contains("grill-subset", message.Tags);
        Assert.DoesNotContain("委托协议", message.Fragments[0].Content);
        Assert.DoesNotContain("询问协议", message.Fragments[0].Content);
    }

    [Fact]
    public void Full_FileWindowEnabled_InjectFileWindowSection()
    {
        // ADR 0042：enableFileWindow=true 时基础指令追加文件窗口机制描述段
        var text = BuildInstructionTextWithAgent(fileWindowEnabled: true);
        Assert.Contains("## 文件窗口", text);
        Assert.Contains("status=stale", text);
        Assert.Contains("AdjustFileWindow", text);
    }

    [Fact]
    public void Full_FileWindowDisabled_DoesNotInjectFileWindowSection()
    {
        // ADR 0042：enableFileWindow=false（默认）时不注入文件窗口机制描述（agent 用 ReadFile 自然阅读）
        var text = BuildInstructionTextWithAgent(fileWindowEnabled: false);
        Assert.DoesNotContain("## 文件窗口", text);
        Assert.DoesNotContain("status=stale", text);
    }

    /// <summary>创建真实 Agent 的 InstructionModule 构建文本（bool 经 agent 级特例覆盖设置）。</summary>
    private static string BuildInstructionTextWithAgent(bool fileWindowEnabled)
    {
        var manager = new AiServiceManager();
        var conversation = new ConversationModule();
        var contextManager = new ContextManagerModule();
        var config = new ConfigModule();
        var cfg = new TestConfigBase("ConfigModule");
        cfg.SetValue("enableFileWindow", fileWindowEnabled);
        config.SetAgentOverride("ConfigModule", cfg);

        var options = new AgentOptions(
            config,
            RoleModule.CreateFrom(GeneralBusinessRole.Definition),
            new InstructionModule(),
            contextManager,
            conversation,
            new AiServiceModule(manager),
            new ToolRegistryModule(),
            new DelegationHandlerModule(),
            new ArchiveModule(TestAgentFactory.TestStore),
            new AgentFlowModule());

        var agent = AgentBuilder.Create(options);
        agent.AgentTask = new AgentTask(agent);

        var operations = new ContextOperationContainer();
        var result = agent.Instruction!.Build(operations, new BuildContext());
        var systemOp = result.Operations.OfType<InjectOperation>().First(o => o.Section == "system");
        var message = Assert.Single(systemOp.Entry.ToMessages());
        return message.Fragments[0].Content;
    }
}
