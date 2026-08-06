using Orange.Ams.Context;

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
        Assert.Equal("instruction", injectOp.Section);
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
        // Full 注入基础指令：段落拆分后拼接与拆分前逐段等价（六段全部按序出现）
        var text = BuildInstructionText(InjectionMode.Full);

        var loopIdx = text.IndexOf("## 循环模型", StringComparison.Ordinal);
        var toolIdx = text.IndexOf("## 工具纪律", StringComparison.Ordinal);
        var windowIdx = text.IndexOf("## 文件窗口", StringComparison.Ordinal);
        var workspaceIdx = text.IndexOf("## Workspace 安全", StringComparison.Ordinal);
        var shellIdx = text.IndexOf("## Shell 工具安全", StringComparison.Ordinal);
        var gapIdx = text.IndexOf("## 能力缺口与工具化", StringComparison.Ordinal);

        Assert.True(loopIdx >= 0, "Full 应含循环模型段");
        Assert.True(toolIdx > loopIdx, "工具纪律应在循环模型后");
        Assert.True(windowIdx > toolIdx, "文件窗口应在工具纪律后");
        Assert.True(workspaceIdx > windowIdx, "Workspace 安全应在文件窗口后");
        Assert.True(shellIdx > workspaceIdx, "Shell 安全应在 Workspace 安全后");
        Assert.True(gapIdx > shellIdx, "能力缺口段应在 Shell 安全后");
        // 循环模型段（2026-08-06 修订："无需工具 → 直接回复用户" 已移除）
        Assert.Contains("思考是否达到目标，是否需要新的信息", text);
        Assert.Contains("只读命令和带范围限制的参数", text);
        // 能力缺口与工具化段（阶段四）
        Assert.Contains("CapabilityGap（能力缺口）", text);
        Assert.Contains("ams_ListToolPackages", text);
        Assert.Contains("批量处理大规模数据", text);
    }

    [Fact]
    public void GrillSubset_InjectsFormatAndFourSections_NoLoopModel()
    {
        var text = BuildInstructionText(InjectionMode.GrillSubset);

        // 含回复格式
        Assert.Contains("## 需要回复用户时", text);
        // 含四段
        Assert.Contains("## 工具纪律", text);
        Assert.Contains("## 文件窗口", text);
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
}
