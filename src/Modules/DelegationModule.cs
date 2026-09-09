using System.Text;
using System.Text.Json.Nodes;

using Orange.Ams.Context;
using Orange.Ams.Editing;
using Orange.Ams.Handles;
using Orange.Ams.Serialization;
using Orange.Ams.Tools;

namespace Orange.Ams;

/// <summary>
/// 委托槽——多委托容器（DelegationModule）中单个委托的槽级数据。
/// 一个槽对应一份委托（规划者注入管理者的一次功能面任务，或父 agent 委托执行者的一次任务）。
/// 槽级字段：DelegationId/DelegationTypeId/FormattedDelegation/ParentAgentId + 汇报数据。
/// 序列化由 <see cref="DelegationModule"/> 负责（槽非 ModuleBase，不实现 IArchiveSerializable）。
/// </summary>
public sealed class DelegationSlot
{
    /// <summary>委托唯一标识（自持）。</summary>
    public string DelegationId { get; }

    /// <summary>委托类型 TypeId。</summary>
    public string DelegationTypeId { get; }

    /// <summary>格式化后的委托任务描述（自然语言 + delegationJson）。</summary>
    public string FormattedDelegation { get; internal set; }

    /// <summary>父 Agent 的 Id（仅持久化 Guid，非运行时引用）。</summary>
    public Guid ParentAgentId { get; }

    /// <summary>汇报类型标识（WriteReport 写入前为 null）。</summary>
    public string? ReportTypeId { get; private set; }

    /// <summary>汇报 JSON（WriteReport 写入前为 null）。</summary>
    public string? ReportJson { get; private set; }

    /// <summary>是否已收到汇报。</summary>
    public bool HasReport { get; private set; }

    /// <summary>读档恢复完成标记（主 agent 槽归档保留完成态，防止读档后已完成槽复活为待办）。</summary>
    internal void RestoreCompletedState() => HasReport = true;

    /// <summary>
    /// 标记对齐已跳过（对齐失败降级，严重 #4 修复）：UseGrill 置 false，槽降级为非 grill——
    /// AskQuestion/CompleteAlignment 可见性消失、SubmitReport 走非 grill 直接路由（不验收）。
    /// 委托者归档被永久删除、无法克隆临时父时，B 经此跳过对齐直接执行。
    /// </summary>
    internal void MarkAlignmentSkipped() => UseGrill = false;

    /// <summary>汇报归属 RoleId（WriteReport 时快照）。不持久化（读档后回退为可见）。</summary>
    public string? ReportOwnerRoleId { get; private set; }

    /// <summary>汇报内容状态（三态：None/Deleted/Overwritten）。</summary>
    public ReportContentState ReportContentState { get; private set; } = ReportContentState.None;

    /// <summary>覆盖摘要说明。仅 ReportContentState==Overwritten 时有值。</summary>
    public string? ReportSummaryHint { get; private set; }

    /// <summary>需求文档路径（grill 对齐完成后写入；非 grill 委托为 null）。</summary>
    public string? RequirementDocPath { get; internal set; }

    /// <summary>
    /// 本槽是否为 grill 委托（投递时 useGrill=true）。主 agent 分支据此判定对齐状态：
    /// UseGrill=true 且 RequirementDocPath 为空 = 未对齐（对齐进行中，AskQuestion/CompleteAlignment 可见）。
    /// 非 grill 委托恒 false。子 agent 单槽场景不使用（其对齐由 GrillBackendSystem 管理）。
    /// </summary>
    public bool UseGrill { get; internal set; }

    public DelegationSlot(
        string delegationId, string delegationTypeId, string formattedDelegation, Guid parentAgentId, bool useGrill = false)
    {
        DelegationId = delegationId ?? throw new ArgumentNullException(nameof(delegationId));
        DelegationTypeId = delegationTypeId ?? throw new ArgumentNullException(nameof(delegationTypeId));
        FormattedDelegation = formattedDelegation ?? throw new ArgumentNullException(nameof(formattedDelegation));
        ParentAgentId = parentAgentId;
        UseGrill = useGrill;
    }

    /// <summary>写入汇报内容（供 SubmitReport 工具 / 委托后端服务调用）。</summary>
    internal void WriteReport(string reportTypeId, string reportJson, string? ownerRoleId)
    {
        ReportTypeId = reportTypeId ?? throw new ArgumentNullException(nameof(reportTypeId));
        ReportJson = reportJson ?? throw new ArgumentNullException(nameof(reportJson));
        HasReport = true;
        ReportOwnerRoleId = ownerRoleId;
        // 新汇报提交后，之前的压缩状态（删除/覆盖）不再有意义，复位
        ReportContentState = ReportContentState.None;
        ReportSummaryHint = null;
    }

    /// <summary>标记汇报内容已压缩删除。ReportJson 数据保留，仅影响 Build 注入行为。</summary>
    internal void MarkReportContentDeleted()
    {
        ReportContentState = ReportContentState.Deleted;
        ReportSummaryHint = null;
    }

    /// <summary>覆盖汇报内容为摘要。</summary>
    internal void OverwriteReportContent(string reportJson, string? summaryHint)
    {
        ReportJson = reportJson ?? throw new ArgumentNullException(nameof(reportJson));
        ReportSummaryHint = summaryHint;
        ReportContentState = ReportContentState.Overwritten;
    }

    /// <summary>重置汇报状态（唤醒时调用）。</summary>
    internal void ResetReport()
    {
        HasReport = false;
        ReportJson = null;
        ReportTypeId = null;
        ReportContentState = ReportContentState.None;
        ReportSummaryHint = null;
    }
}

/// <summary>
/// 委托模块——子 Agent 侧普通模块，委托运行时数据容器（多委托容器，责任模型重构 2026-08-21）。
/// 持有模块级字段（LinkedCts 终止开关 / Timeout 超时 / IsDisplayMode 展示标志）+ 多个委托槽（DelegationSlot）。
/// 执行者单委托场景 = 单槽（快捷访问器代理到槽 0，向后兼容）；管理者多委托场景 = 多槽。
/// 删除旧 ParentDelegationHandler 运行时引用——SubmitReport 写自己的槽汇报数据，子 agent 与父 agent 运行时引用彻底解耦。
/// 实现 IContextContributor（子 agent → "goal" section / 主 agent → "pending-delegations" section，逐槽贡献委托内容 + 汇报要求）。
/// 实现 IToolVisibilityContributor（仅主 agent 分支按槽状态贡献 SubmitReport/AskQuestion/CompleteAlignment；子 agent 分支返回空集保持 Role 白名单制）。
/// 归档序列化：持久化 slots[]（每槽 delegationId/parentAgentId/delegationTypeId/FormattedDelegation/useGrill）+ 模块级 LinkedCts 取消状态。
/// </summary>
[ContextContributor(120)]
public sealed class DelegationModule : ModuleBase, IContextContributor, IExternallyEditable, IToolVisibilityContributor
{
    /// <summary>委托槽列表（多委托容器）。单委托场景仅一个槽。</summary>
    private readonly List<DelegationSlot> _slots = new();

    /// <summary>子 Agent 终止开关。SubmitReport 调用 Cancel() 终止子 Agent（执行者语义；管理者按 IsMainAgent 分流不 Cancel）。</summary>
    public CancellationTokenSource LinkedCts { get; private set; }

    /// <summary>
    /// 委托超时时长。TimeSpan.Zero 表示无委托超时。不持久化——读档恢复后由委托后端服务重新注入。
    /// </summary>
    internal TimeSpan Timeout { get; set; }

    /// <summary>
    /// 是否处于展示模式。true 时 Build() 仅注入 FormattedDelegation（剥离汇报要求），
    /// GetVisibleTools() 返回空集，ReadArchive 不重建运行时引用。不持久化。
    /// </summary>
    public bool IsDisplayMode { get; set; }

    /// <summary>主槽（槽 0）——快捷访问器目标，单委托兼容。空槽（管理者初始态）返回 null。</summary>
    private DelegationSlot? PrimarySlotOrNull => _slots.Count > 0 ? _slots[0] : null;

    // ═══════════════════════════════════════════
    //  槽 0 快捷访问器（单委托兼容；空槽返回安全默认值）
    // ═══════════════════════════════════════════

    /// <summary>委托唯一标识（槽 0；单委托兼容）。</summary>
    public string DelegationId => PrimarySlotOrNull?.DelegationId ?? "";

    /// <summary>格式化后的委托任务描述（槽 0；单委托兼容）。</summary>
    public string FormattedDelegation => PrimarySlotOrNull?.FormattedDelegation ?? "";

    /// <summary>父 Agent 的 Id（槽 0；单委托兼容）。</summary>
    public Guid ParentAgentId => PrimarySlotOrNull?.ParentAgentId ?? Guid.Empty;

    /// <summary>委托类型 TypeId（槽 0；单委托兼容）。</summary>
    public string DelegationTypeId => PrimarySlotOrNull?.DelegationTypeId ?? "";

    /// <summary>汇报类型标识（槽 0；单委托兼容）。</summary>
    public string? ReportTypeId => PrimarySlotOrNull?.ReportTypeId;

    /// <summary>汇报 JSON（槽 0；单委托兼容）。</summary>
    public string? ReportJson => PrimarySlotOrNull?.ReportJson;

    /// <summary>是否已收到汇报（任一槽 HasReport=true）。</summary>
    public bool HasReport => _slots.Any(s => s.HasReport);

    /// <summary>汇报归属 RoleId（槽 0；单委托兼容）。</summary>
    public string? ReportOwnerRoleId => PrimarySlotOrNull?.ReportOwnerRoleId;

    /// <summary>汇报内容状态（槽 0；单委托兼容）。</summary>
    public ReportContentState ReportContentState => PrimarySlotOrNull?.ReportContentState ?? ReportContentState.None;

    /// <summary>覆盖摘要说明（槽 0；单委托兼容）。</summary>
    public string? ReportSummaryHint => PrimarySlotOrNull?.ReportSummaryHint;

    /// <summary>当前委托槽数量（单委托=1，多委托>1）。</summary>
    public int SlotCount => _slots.Count;

    /// <summary>
    /// 创建委托模块（运行时，单槽）。
    /// </summary>
    internal DelegationModule(
        string delegationId,
        string delegationTypeId,
        string formattedDelegation,
        CancellationTokenSource linkedCts,
        Guid parentAgentId,
        TimeSpan timeout = default)
    {
        LinkedCts = linkedCts ?? throw new ArgumentNullException(nameof(linkedCts));
        Timeout = timeout;
        _slots.Add(new DelegationSlot(
            delegationId ?? throw new ArgumentNullException(nameof(delegationId)),
            delegationTypeId ?? throw new ArgumentNullException(nameof(delegationTypeId)),
            formattedDelegation ?? throw new ArgumentNullException(nameof(formattedDelegation)),
            parentAgentId));
    }

    /// <summary>读档用无参构造（反射创建空壳）。</summary>
    internal DelegationModule()
    {
        LinkedCts = new CancellationTokenSource();
    }

    // ═══════════════════════════════════════════
    //  多委托槽 API
    // ═══════════════════════════════════════════

    /// <summary>追加一个委托槽（管理者连接器/主通道加槽用）。可选 requirementDocPath 为 grill 对齐产出的需求文档路径；useGrill 标记槽为 grill 委托。</summary>
    public void AddSlot(string delegationId, string delegationTypeId, string formattedDelegation, Guid parentAgentId, string? requirementDocPath = null, bool useGrill = false)
    {
        var slot = new DelegationSlot(delegationId, delegationTypeId, formattedDelegation, parentAgentId, useGrill);
        slot.RequirementDocPath = requirementDocPath;
        _slots.Add(slot);
        InvalidateToolCache();
    }

    /// <summary>委托槽快照（只读）。</summary>
    public IReadOnlyList<DelegationSlot> GetSlots() => _slots.AsReadOnly();

    /// <summary>按 delegationId 定位委托槽。找不到返回 null。</summary>
    public DelegationSlot? FindSlot(string delegationId)
        => _slots.FirstOrDefault(s => s.DelegationId == delegationId);

    /// <summary>
    /// 解析归属槽：delegationId 为空时，单槽场景返回槽 0，多槽场景抛异常（必须指定归属）；
    /// 非空时按 delegationId 定位，找不到抛异常。
    /// </summary>
    private DelegationSlot ResolveSlot(string? delegationId)
    {
        if (delegationId is null)
        {
            if (_slots.Count == 1)
                return _slots[0];
            throw new InvalidOperationException("多委托场景必须指定归属委托 delegationId");
        }
        return FindSlot(delegationId)
            ?? throw new InvalidOperationException($"未找到委托 '{delegationId}'");
    }

    // ═══════════════════════════════════════════
    //  汇报数据写入（读档重审 2026-08-22：汇报权威在父侧句柄元数据；
    //  子 agent 侧 DelegationModule 的汇报字段降级为运行时字段，用于流程终止判定）
    // ═══════════════════════════════════════════

    /// <summary>写入汇报内容（供 SubmitReport 工具 / 委托后端服务调用）。delegationId 空且单槽时写槽 0。</summary>
    public void WriteReport(string reportTypeId, string reportJson, string? delegationId = null)
    {
        var slot = ResolveSlot(delegationId);
        slot.WriteReport(reportTypeId, reportJson, Owner?.Role?.RoleId);
        RecordReportToParentMetadata(slot, reportTypeId, reportJson);

        // 槽状态变化（HasReport）影响 GetVisibleTools（SubmitReport 可见性）→ 工具表缓存失效（ADR 0041）
        InvalidateToolCache();
    }

    /// <summary>
    /// 记录汇报到父侧句柄元数据（不设本槽 HasReport）——供系统构造的失败汇报（超时/异常兜底）使用。
    /// 区别于 <see cref="WriteReport"/>（子 agent 主动 SubmitReport）：不设 HasReport，保持"未提交汇报"状态，
    /// 使归档判定为 RuntimeInterrupted（可恢复），读档续跑而非直接收尾（超时汇报死锁修复 R6，2026-08-26）。
    /// 仅写父侧元数据 Reports + 触发汇报事件；不改槽状态，故无需 InvalidateToolCache。
    /// </summary>
    public void RecordReportToParent(string reportTypeId, string reportJson, string? delegationId = null)
    {
        var slot = ResolveSlot(delegationId);
        RecordReportToParentMetadata(slot, reportTypeId, reportJson);
    }

    /// <summary>
    /// 写父侧元数据汇报（读档重审 2026-08-22）：汇报追加到父侧句柄元数据的汇报列表（归档不保留汇报，汇报权威在父侧元数据）。
    /// 经子 agent 继承的父 AT 归档管理器，按槽的 DelegationId（=句柄 HandleId）定位元数据，追加汇报（不覆盖）+ 触发汇报事件。
    /// </summary>
    private void RecordReportToParentMetadata(DelegationSlot slot, string reportTypeId, string reportJson)
    {
        var archiveManager = Owner?.AgentTask?.ArchiveManager;
        if (archiveManager is not null)
        {
            var meta = archiveManager.Find(slot.DelegationId);
            if (meta is not null)
            {
                var entry = new ReportEntry
                {
                    ReportTypeId = reportTypeId,
                    ReportJson = reportJson,
                    OwnerRoleId = Owner?.Role?.RoleId,
                };
                archiveManager.Register(meta with { Reports = meta.Reports.Append(entry).ToList() });
            }
        }

        // 汇报事件：子 agent 型委托提交汇报（父 agent Id = 槽的 ParentAgentId，子 agent Id = Owner.Id）
        if (slot.ParentAgentId != Guid.Empty && Owner is not null)
            DelegationEvents.RaiseReportSubmitted(slot.ParentAgentId, Owner.Id);
    }

    /// <summary>工具表缓存失效（ADR 0041）：槽状态（HasReport/UseGrill/RequirementDocPath）变化影响 GetVisibleTools 结果，须重建可见工具表。</summary>
    private void InvalidateToolCache()
        => Owner?.ToolRegistry?.RegistrySystem?.InvalidateVisibleToolsCache();

    /// <summary>标记汇报内容已压缩删除（供 DeleteReportContent 工具调用）。</summary>
    internal void MarkReportContentDeleted() => PrimarySlotOrNull?.MarkReportContentDeleted();

    /// <summary>覆盖汇报内容为摘要（供 OverwriteReportContent 工具调用）。</summary>
    internal void OverwriteReportContent(string reportJson, string? summaryHint)
        => PrimarySlotOrNull?.OverwriteReportContent(reportJson, summaryHint);

    /// <summary>重置汇报状态（唤醒时调用，槽 0）。</summary>
    internal void ResetReport() => PrimarySlotOrNull?.ResetReport();

    /// <summary>替换 LinkedCts（读档恢复委托时调用：链接父 ct + 供 SubmitReport 取消）。</summary>
    internal void ReplaceLinkedCts(CancellationTokenSource newCts)
    {
        ArgumentNullException.ThrowIfNull(newCts);
        LinkedCts.Dispose();
        LinkedCts = newCts;
    }

    /// <inheritdoc />
    protected override void WriteArchive(ArchiveWriter writer)
    {
        // 多委托槽数组（新档格式）。读档重审 2026-08-22：不序列化汇报字段
        // （hasReport/reportTypeId/reportJson/reportContentState/reportSummaryHint）——
        // 汇报权威上移到父侧句柄元数据，归档不保留汇报。
        var slotsArr = new JsonArray();
        foreach (var slot in _slots)
        {
            var slotObj = new JsonObject
            {
                ["delegationId"] = slot.DelegationId,
                ["parentAgentId"] = slot.ParentAgentId.ToString(),
                ["delegationTypeId"] = slot.DelegationTypeId,
                ["formattedDelegation"] = slot.FormattedDelegation,
            };
            if (slot.RequirementDocPath is not null)
                slotObj["requirementDocPath"] = slot.RequirementDocPath;
            if (slot.UseGrill)
                slotObj["useGrill"] = true;
            // 主 agent 槽持久化完成标记（hasReport，仅完成态布尔，非汇报正文）——防止读档后已完成槽复活为待办（S1 修复）
            if (slot.HasReport)
                slotObj["hasReport"] = true;
            slotsArr.Add(slotObj);
        }
        writer.Write("slots", slotsArr);
        writer.Write("runtime", new JsonObject
        {
            ["isLinkedCtsCanceled"] = LinkedCts.IsCancellationRequested,
        });
    }

    /// <inheritdoc />
    protected override void ReadArchive(ArchiveReader reader)
    {
        _slots.Clear();

        // 新档：slots[] 数组（含空数组——0 槽管理者初始态）。以「slots 字段是否存在」区分新旧档，
        // 而非槽数——空槽归档写 slots: []（空数组非 null），旧档无 slots 字段（ReadArray 返回 null）。
        var slotsArr = reader.ReadArray("slots");
        if (slotsArr is not null)
        {
            foreach (var item in slotsArr)
            {
                if (item is not JsonObject slotObj)
                    continue;
                var delegationId = slotObj.GetNullableString("delegationId") ?? "";
                if (string.IsNullOrEmpty(delegationId))
                    continue;
                var slot = new DelegationSlot(
                    delegationId,
                    slotObj.GetNullableString("delegationTypeId") ?? "",
                    slotObj.GetNullableString("formattedDelegation") ?? "",
                    Guid.TryParse(slotObj.GetNullableString("parentAgentId"), out var pid) ? pid : Guid.Empty);
                slot.RequirementDocPath = slotObj.GetNullableString("requirementDocPath");
                slot.UseGrill = slotObj["useGrill"]?.GetValue<bool>() == true;
                // 恢复完成标记（hasReport 布尔，S1 修复）；汇报正文（reportTypeId/reportJson）仍不归档（权威在父侧元数据）
                if (slotObj["hasReport"]?.GetValue<bool>() == true)
                    slot.RestoreCompletedState();
                _slots.Add(slot);
            }
        }
        else
        {
            // 旧档回退：无 slots 字段 → 单字段格式 → 单槽
            var legacySlot = new DelegationSlot(
                reader.ReadString("delegationId"),
                reader.ReadString("delegationTypeId"),
                reader.ReadString("formattedDelegation"),
                reader.ReadGuid("parentAgentId"));
            _slots.Add(legacySlot);
            // 读档重审 2026-08-22：旧档汇报字段忽略，不再读 hasReport/reportTypeId/reportJson。
        }

        // 重建 LinkedCts：根据存档取消状态
        LinkedCts.Dispose();
        LinkedCts = new CancellationTokenSource();
        if (reader.ReadReader("runtime") is { } rt && rt.ReadBool("isLinkedCtsCanceled"))
            LinkedCts.Cancel();
    }

    /// <summary>
    /// 构建上下文：向 "delegation-workflow" section 注入工作流程提示词 + 向 "goal" section 逐槽注入委托内容 + 动态汇报列表。
    /// 工作流程提示词（稳定）基于槽 0 委托类型，独立注入 delegation-workflow section（前缀区，参与前缀缓存）；
    /// 委托内容 + 汇报要求逐槽注入 goal section（中间区）。
    /// 展示模式下仅注入 FormattedDelegation（剥离汇报要求）+ WorkflowPrompt。
    /// </summary>
    public ContextOperationContainer Build(ContextOperationContainer operations, BuildContext context)
    {
        // 空槽（主 agent 初始态，尚无委托）：无委托内容可注入
        if (_slots.Count == 0)
            return operations;

        // 主 agent：委托槽注入 pending-delegations（中间区，不参与前缀缓存）；子 agent：注入 goal（前缀区）
        bool isMainAgent = Owner?.IsMainAgent == true;
        string injectSection = isMainAgent ? "pending-delegations" : "goal";

        var def = DelegationTypeRegistry.Get(PrimarySlotOrNull!.DelegationTypeId);

        // 工作流程提示词（稳定）仅子 agent 注入 delegation-workflow section（前缀区，参与前缀缓存）。
        // 主 agent 多槽类型可能不一，槽 0 的工作流程不具代表性，跳过。
        if (!isMainAgent && def is not null && !string.IsNullOrEmpty(def.WorkflowPrompt))
        {
            var wfBuildId = Guid.NewGuid().ToString("N");
            var wfFragment = new Fragment(wfBuildId + "#f0", def.WorkflowPrompt);
            var wfMessage = new Message(wfBuildId + "#delegation-workflow", AuthorRole.User, new[] { wfFragment });
            wfMessage.Tags.Add("delegation-workflow");
            wfMessage.Owner = this;
            operations.Add(new InjectOperation("delegation-workflow", new SingleMessageEntry(wfBuildId + "#wf-entry", wfMessage)));
        }

        // 逐槽注入（委托内容 + 汇报要求）
        // 2026-08-23 修复：已汇报的槽（HasReport=true，含读档后标记失败的槽）不再注入——
        // 否则主 agent 读档激活后会把中断的历史槽当作"进行中"委托，回复空消息卡死。
        foreach (var slot in _slots)
        {
            if (slot.HasReport)
                continue;

            var buildId = Guid.NewGuid().ToString();
            var sb = new StringBuilder();
            // 逐槽解析本槽委托类型（review 修复：多槽类型不一，汇报类型列表须按槽 0 之外的槽自身类型渲染，而非复用槽 0 的 def）
            var slotDef = DelegationTypeRegistry.Get(slot.DelegationTypeId);
            sb.Append(Owner?.Config?.ReflectionMode == true
                ? ReflectionWrapping.Wrap("delegation", new Dictionary<string, string>
                {
                    ["id"] = slot.DelegationTypeId,
                }, slot.FormattedDelegation)
                : slot.FormattedDelegation);

            // 展示模式：仅注入委托内容，不注入汇报要求
            if (IsDisplayMode)
            {
                var displayFragment = new Fragment(buildId + "#f0", sb.ToString());
                var displayMessage = new Message(buildId + "#" + injectSection, AuthorRole.User, new[] { displayFragment });
                displayMessage.Tags.Add("delegation-goal");
                displayMessage.Owner = this;
                operations.Add(new InjectOperation(injectSection, new SingleMessageEntry(buildId + "#goal-entry", displayMessage)));
                continue;
            }

            // 主 agent：先完成委托提示（持续条件注入，Q5a）
            if (isMainAgent)
            {
                sb.AppendLine();
                sb.AppendLine("## 委托优先");
                sb.AppendLine("你持有一份未完成的委托。请优先完成该委托，任务完成后调用 SubmitReport 提交汇报。");
            }

            // 主 agent grill 对齐引导（未对齐的 grill 槽：UseGrill=true 且需求文档未产出）
            if (isMainAgent && slot.UseGrill && slot.RequirementDocPath is null)
            {
                sb.AppendLine();
                sb.AppendLine("## grill 对齐");
                sb.AppendLine("此委托启用 grill 对齐流程：请先用 AskQuestion 向临时父（委托者克隆）提问阐明需求，所有决策阐明后调用 CompleteAlignment 完成对齐并进入实现。");
            }

            // 需求文档位置提示（grill 对齐产出，按需读）
            if (slot.RequirementDocPath is not null)
            {
                sb.AppendLine();
                sb.AppendLine("## 需求文档");
                sb.AppendLine($"本次委托的需求阐明文档位于：`{slot.RequirementDocPath}`。请先用 OpenFileWindow 读取该文档了解已对齐的需求与验收标准。");
            }

            sb.AppendLine();
            sb.AppendLine("## 汇报要求");
            sb.AppendLine("任务完成后**必须**调用 SubmitReport 工具提交汇报，如实反映任务完成状态。");
            sb.AppendLine();
            sb.AppendLine("参数说明：");
            sb.AppendLine("- reportTypeId：汇报结果分类，**必须如实反映任务完成状态**。");
            sb.AppendLine("  任务成功完成 → 选对应的成功汇报类型；执行失败 → 选 Failure；不可行 → 选 Impossible；能力不足 → 选 CapabilityGap。");
            sb.AppendLine("- reportJson：按汇报 Schema 填写的详细 JSON。注意 reportJson 内容（如 status 字段，若 schema 含此字段）必须与 reportTypeId 一致。");
            if (_slots.Count > 1)
            {
                sb.AppendLine($"- delegationId：本次汇报归属的委托 ID（本 agent 持多个委托，必须指定）。当前委托 ID = {slot.DelegationId}。");
            }
            sb.AppendLine();
            sb.AppendLine("可用汇报类型：");

            if (slotDef is not null)
            {
                var reportTypeIds = new HashSet<string>(slotDef.ReportDefinitionIds ?? []);
                var visibleReports = ReportDefinitionRegistry.GetVisible(reportTypeIds);
                foreach (var report in visibleReports)
                {
                    sb.AppendLine($"- {report.TypeId}：{report.Description}");
                }
                sb.AppendLine();
                sb.AppendLine("调用 GetReportSchema 工具（参数 reportTypeId）查看对应汇报的 Schema 详情。");
                sb.AppendLine("从上述列表中选择最匹配的汇报类型提交。");
            }
            else
            {
                sb.AppendLine("（委托类型未注册，无法列出汇报类型）");
            }

            var fragment = new Fragment(buildId + "#f0", sb.ToString());
            var message = new Message(buildId + "#" + injectSection, AuthorRole.User, new[] { fragment });
            message.Tags.Add("delegation-goal");
            message.Owner = this;
            operations.Add(new InjectOperation(injectSection, new SingleMessageEntry(buildId + "#goal-entry", message)));
        }

        return operations;
    }

    /// <summary>
    /// 工具可见性贡献（I1 裁定 c）：仅主 agent 分支按槽状态贡献工具，子 agent 分支返回空集（保持 Role 白名单制不变）。
    /// - SubmitReport：持未完成槽（任一槽 HasReport=false）
    /// - AskQuestion / CompleteAlignment：持未对齐 grill 槽（UseGrill=true 且 RequirementDocPath 为空 且未完成）
    /// </summary>
    public IReadOnlyCollection<string> GetVisibleTools()
    {
        if (Owner?.IsMainAgent != true)
            return Array.Empty<string>();

        var tools = new List<string>();
        var pending = _slots.Where(s => !s.HasReport).ToList();
        if (pending.Count == 0)
            return tools;

        tools.Add("delegation_SubmitReport");

        if (pending.Any(s => s.UseGrill && s.RequirementDocPath is null))
        {
            tools.Add("grill_AskQuestion");
            tools.Add("grill_CompleteAlignment");
        }
        return tools;
    }

    // ===== IExternallyEditable（外部编辑，R7）=====

    /// <inheritdoc />
    /// <remarks>仅暴露槽 0 的 FormattedDelegation 可编辑。DelegationId/DelegationTypeId/ParentAgentId/LinkedCts 不入快照（不可编辑）。</remarks>
    public EditSnapshotWriter WriteSnapshot()
    {
        var w = new EditSnapshotWriter();
        w.WriteType("DelegationModule");
        w.Write("formattedDelegation", PrimarySlotOrNull?.FormattedDelegation ?? "");
        return w;
    }

    /// <inheritdoc />
    public void ApplySnapshot(EditSnapshotReader reader)
    {
        if (PrimarySlotOrNull is { } slot)
            slot.FormattedDelegation = reader.Read<string>("formattedDelegation");
    }

    /// <summary>销毁回调：释放 LinkedCts。</summary>
    protected internal override void OnDestroy()
    {
        LinkedCts.Dispose();
    }
}
