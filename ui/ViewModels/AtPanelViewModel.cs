using System.Collections.ObjectModel;

using Orange.Ams.UI.Bridges;
using Orange.Ams.UI.Signals;

namespace Orange.Ams.UI.ViewModels;

// ═══════════════════════════════════════════════════════════════════════════════
//  AT 栏（左栏双态之一：列出工作区全部 AT，上区激活 / 下区归档）
// ═══════════════════════════════════════════════════════════════════════════════

/// <summary>AT 栏条目 VM（激活 AT 与归档 AT 统一承载）。激活态持运行状态点（Active/Idle）。</summary>
public sealed class AtItemViewModel : ViewModelBase
{
    /// <summary>AT 标识（= 主 agent Id）。</summary>
    public Guid AtId { get; init; }

    /// <summary>显示名（激活 AT = 当前 Role 友好名；归档 AT = index.json displayName）。</summary>
    public string DisplayName { get; init; } = "";

    /// <summary>类型标识（激活 AT = RoleId；归档 AT = index.json agentType）。</summary>
    public string AgentType { get; init; } = "";

    /// <summary>是否为激活 AT（运行时实例存在）——false 为归档 AT。</summary>
    public bool IsActive { get; init; }

    /// <summary>归档时间（仅归档 AT 有意义）。</summary>
    public DateTimeOffset LastArchivedAt { get; init; }

    /// <summary>最新归档 ID（仅归档 AT 有意义，激活/查看用）。</summary>
    public string LatestArchiveId { get; init; } = "";

    /// <summary>最新归档是否为自动存档（仅归档 AT，显示「自动」徽标）。</summary>
    public bool IsAuto { get; init; }

    /// <summary>激活 AT 的运行状态（Active/Idle），驱动状态点。仅激活态有意义。</summary>
    private AgentNodeState _state = AgentNodeState.Idle;
    public AgentNodeState State
    {
        get => _state;
        internal set
        {
            if (SetProperty(ref _state, value))
                RaisePropertyChanged(nameof(IsRunning));
        }
    }

    /// <summary>激活 AT 是否运行中（供状态点样式绑定；活跃或等待句柄均视为运行中）。</summary>
    public bool IsRunning => IsActive && State is AgentNodeState.Active or AgentNodeState.WaitingHandles;
}

/// <summary>左栏 AT 栏 VM：上区激活 AT + 下区归档 AT。数据由主 VM 从 OrangeApp + index.json 填充。</summary>
public sealed class AtPanelViewModel : ViewModelBase
{
    /// <summary>上区：已激活 AT（运行时实例存在）。</summary>
    public ObservableCollection<AtItemViewModel> ActiveItems { get; } = new();

    /// <summary>下区：未激活（归档态）AT。</summary>
    public ObservableCollection<AtItemViewModel> ArchivedItems { get; } = new();
}

/// <summary>
/// per-AT 会话上下文（B2 裁定 a：全部驻留）。持独立 Conversation + 选中 agent + 输入草稿，
/// 供跨 AT 切换时恢复原位（per-AT 记忆）。Conversation 订阅自身 bridge，后台 AT 输出不打扰前台。
/// </summary>
public sealed class AtConversationContext
{
    /// <summary>AT 标识（= 主 agent Id）。</summary>
    public Guid AtId { get; }

    /// <summary>该 AT 的主 agent 桥接（Conversation 订阅其信号）。</summary>
    public AvaloniaBridgeModule Bridge { get; }

    /// <summary>该 AT 独立的对话列表 VM（per-AT 隔离）。</summary>
    public ConversationListViewModel Conversation { get; } = new();

    /// <summary>该 AT 上次选中的 agent（Guid.Empty = 未选，首次进入落主 agent）。</summary>
    public Guid SelectedAgentId { get; set; }

    /// <summary>输入草稿（切换 AT 时保留未发送文本）。</summary>
    public string Draft { get; set; } = "";

    public AtConversationContext(Guid atId, AvaloniaBridgeModule bridge)
    {
        AtId = atId;
        Bridge = bridge;
    }
}
