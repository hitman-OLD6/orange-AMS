using System.Collections.ObjectModel;
using System.Text.Json.Nodes;

using Avalonia.Controls;

using Orange.Ams.App;
using Orange.Ams.UI.Bridges;
using Orange.Ams.UI.Editing;
using Orange.Ams.UI.Signals;

namespace Orange.Ams.UI.ViewModels;

/// <summary>
/// 归档查看器 ViewModel。管理孤儿 agent 的查看/编辑/保存生命周期。
/// 两栏布局（对话列表 + 编辑器），无左栏树，无底部输入框。
/// 使用 OrangeApp 管理孤儿 agent（无需桥接）。
/// </summary>
public sealed class ArchiveViewerViewModel : ViewModelBase
{
    private readonly OrangeApp _app;
    private string _archiveId;
    private Orange.Ams.Agent? _orphan;
    private string _windowTitle = "归档查看器";
    private EditHandle? _currentHandle;
    private readonly EditStrategyRegistry _strategyRegistry = new();
    private readonly Action<string>? _onActivate; // 激活回调（仅主 agent 归档可用）

    public string WindowTitle
    {
        get => _windowTitle;
        private set => SetProperty(ref _windowTitle, value);
    }

    public ObservableCollection<ChatItemViewModel> Items { get; } = new();

    private ChatItemViewModel? _selectedItem;
    public ChatItemViewModel? SelectedItem
    {
        get => _selectedItem;
        set
        {
            if (SetProperty(ref _selectedItem, value))
                RaisePropertyChanged(nameof(CanEdit));
        }
    }

    /// <summary>是否可编辑当前选中条目（Content/User 类型且有 BuildId）。</summary>
    public bool CanEdit => _selectedItem?.BuildId is not null;

    // 编辑器相关
    private string? _editorError;
    public string? EditorError
    {
        get => _editorError;
        private set => SetProperty(ref _editorError, value);
    }

    private Control? _editorPanel;
    public Control? EditorPanel
    {
        get => _editorPanel;
        private set => SetProperty(ref _editorPanel, value);
    }

    private bool _isEditor;
    public bool IsEditor
    {
        get => _isEditor;
        private set
        {
            if (SetProperty(ref _isEditor, value))
                RaisePropertyChanged(nameof(IsMonitor));
        }
    }

    public bool IsMonitor => !_isEditor;

    private string _message = "...";
    public string Message
    {
        get => _message;
        private set => SetProperty(ref _message, value);
    }

    /// <summary>是否为可激活的主 agent 归档（孤儿 agent 无 DelegationModule = 未被委托 = 主 agent）。</summary>
    public bool CanActivateArchive
    {
        get => _canActivateArchive;
        private set => SetProperty(ref _canActivateArchive, value);
    }
    private bool _canActivateArchive;

    public ArchiveViewerViewModel(OrangeApp app, string archiveId, Action<string>? onActivate = null)
    {
        _app = app;
        _onActivate = onActivate;
        _strategyRegistry.Register("KBConnectorModule", new KbEditStrategy());

        _archiveId = archiveId;

        // 打开归档查看（生成孤儿 agent）
        _orphan = app.OpenArchiveForView(archiveId);
        if (_orphan is null)
        {
            _message = "无法打开归档";
            _archiveId = "";
            return;
        }

        WindowTitle = $"归档查看器 - {_archiveId}";

        // 无 DelegationModule = 主 agent 归档（可激活）
        CanActivateArchive = _orphan.GetModule<Orange.Ams.DelegationModule>() is null;

        // 加载对话历史
        LoadHistory();
        _message = Items.Count > 0 ? "" : "对话记录为空";
    }

    /// <summary>加载对话历史。</summary>
    private void LoadHistory()
    {
        Items.Clear();
        if (_orphan?.Conversation is null) return;

        foreach (var entry in _orphan.Conversation.Entries)
        {
            switch (entry)
            {
                case Orange.Ams.Context.UserInputEntry userInput:
                    Items.Add(new ChatItemViewModel
                    {
                        Kind = ChatKind.User,
                        Text = userInput.Record.Content,
                        Timestamp = userInput.Record.CreatedAt.ToLocalTime(),
                        BuildId = entry.BuildId,
                    });
                    break;

                case Orange.Ams.Context.ParseResultEntry parseResult:
                    var assistant = parseResult.AssistantRecord;
                    if (!string.IsNullOrEmpty(assistant?.Content) || !string.IsNullOrEmpty(assistant?.ThinkingContent))
                    {
                        Items.Add(new ChatItemViewModel
                        {
                            Kind = ChatKind.Content,
                            Text = assistant?.Content ?? string.Empty,
                            Timestamp = assistant?.CreatedAt.ToLocalTime() ?? DateTime.MinValue,
                            BuildId = entry.BuildId,
                        });
                        if (!string.IsNullOrEmpty(assistant?.ThinkingContent))
                        {
                            var lastItem = Items[^1];
                            lastItem.ThinkingText = assistant.ThinkingContent;
                            lastItem.IsThinkingExpanded = false;
                        }
                    }
                    foreach (var (call, result) in parseResult.GetToolRecords())
                    {
                        Items.Add(new ChatItemViewModel
                        {
                            Kind = ChatKind.ToolCall,
                            ToolName = call.FunctionName,
                            ToolArgs = Orange.Ams.App.UnicodeDecoder.Decode(call.ArgumentsJson),
                            ToolResultJson = result is not null ? Orange.Ams.App.UnicodeDecoder.Decode(result.ResultJson) : null,
                            Timestamp = call.CreatedAt.ToLocalTime(),
                        });
                    }
                    break;
            }
        }
    }

    /// <summary>开始编辑选中条目。</summary>
    public void BeginEditSelected()
    {
        if (_orphan is null || _selectedItem?.BuildId is null) return;

        // 查找条目记录
        Orange.Ams.Editing.IExternallyEditable? target = null;
        foreach (var entry in _orphan.Conversation!.Entries)
        {
            if (entry.BuildId != _selectedItem.BuildId) continue;

            if (entry is Orange.Ams.Context.UserInputEntry userInput)
            {
                target = userInput.Record;
                break;
            }
            if (entry is Orange.Ams.Context.ParseResultEntry parseResult)
            {
                target = parseResult.AssistantRecord;
                break;
            }
        }

        if (target is null)
        {
            EditorError = "此条目不可编辑";
            IsEditor = true;
            return;
        }

        _currentHandle = new EditHandle(target, Guid.Empty, isOrphan: true);
        var snapshot = _currentHandle.OriginalSnapshot;
        if (snapshot is null)
        {
            EditorError = "无法获取编辑快照";
            IsEditor = true;
            return;
        }

        var typeName = snapshot.TryGetPropertyValue("__type", out var tn) ? tn?.GetValue<string>() : null;
        var strategy = _strategyRegistry.Resolve(typeName);
        EditorError = null;
        EditorPanel = strategy.CreateEditPanel(snapshot, ApplyCallback);
        IsEditor = true;
    }

    /// <summary>保存/取消回调。</summary>
    private void ApplyCallback(JsonObject? modifiedJson)
    {
        if (_currentHandle is null) return;

        if (modifiedJson is null)
        {
            CancelEdit();
            return;
        }

        var result = _currentHandle.Apply(modifiedJson);
        if (result.Success)
        {
            EditorError = null;
            var newArchiveId = _app.SaveOrphanArchive(_archiveId);
            if (newArchiveId is not null)
            {
                _archiveId = newArchiveId;
                WindowTitle = $"归档查看器 - {_archiveId}";
                _orphan = _app.GetOrphanAgent(_archiveId);
                LoadHistory();
            }
            IsEditor = false;
            EditorPanel = null;
        }
        else
        {
            EditorError = result.Error;
        }
    }

    /// <summary>取消编辑。</summary>
    public void CancelEdit()
    {
        _currentHandle?.Invalidate();
        _currentHandle = null;
        EditorError = null;
        EditorPanel = null;
        IsEditor = false;
    }

    /// <summary>激活主 agent 归档。</summary>
    public void ActivateArchive()
    {
        if (!CanActivateArchive || _onActivate is null || string.IsNullOrEmpty(_archiveId)) return;
        Close();
        _onActivate(_archiveId);
    }

    /// <summary>关闭查看器：销毁孤儿 agent。</summary>
    public void Close()
    {
        if (!string.IsNullOrEmpty(_archiveId))
            _app.CloseOrphanAgent(_archiveId);
    }
}
