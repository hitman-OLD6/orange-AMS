using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json.Nodes;

using Avalonia;
using Avalonia.Controls;

using Orange.Ams.AiService;
using Orange.Ams.App;
using Orange.Ams.Config;
using Orange.Ams.UI.Editing;

namespace Orange.Ams.UI.ViewModels;

/// <summary>AI 服务配置面板中的单个服务文件项（可用区或禁用区）。</summary>
public sealed class AiServiceFileItem
{
    public string FileName { get; }
    public string ServiceId { get; }
    public string Provider { get; }
    public string FilePath { get; }
    public string RelativeDirectory { get; }
    public bool IsDisabled { get; }

    public AiServiceFileItem(string fileName, string serviceId, string provider, string filePath, string relativeDirectory, bool isDisabled)
    {
        FileName = fileName;
        ServiceId = serviceId;
        Provider = provider;
        FilePath = filePath;
        RelativeDirectory = relativeDirectory;
        IsDisabled = isDisabled;
    }
}

/// <summary>
/// AI 服务配置面板 VM——扫描 ai-services 目录（可用区 + disable 区），
/// 复用 GenericEditStrategy 编辑单个服务文件，提供禁用/恢复/复制操作。
/// 保存/禁用/恢复/复制后触发 AI 服务原地重建并刷新列表，结果经 StatusMessage 就地展示。
/// </summary>
public sealed class AiServiceConfigViewModel : ViewModelBase
{
    private readonly OrangeApp _app;
    private readonly string _amsRoot;

    private AiServiceFileItem? _selectedAvailable;
    private AiServiceFileItem? _selectedDisabled;
    private string? _editingFilePath;
    private Control? _editorPanel;
    private string? _editorTitle;
    private string? _statusMessage;

    public ObservableCollection<AiServiceFileItem> AvailableFiles { get; } = new();
    public ObservableCollection<AiServiceFileItem> DisabledFiles { get; } = new();

    public AiServiceConfigViewModel(OrangeApp app)
    {
        _app = app;
        _amsRoot = app.AmsRoot ?? Orange.Ams.App.Environment.LocateAmsRoot(
            string.IsNullOrEmpty(app.Config.AmsRootDirectory) ? null : app.Config.AmsRootDirectory);
        Refresh();
    }

    /// <summary>编辑区面板控件（GenericEditStrategy 生成）。</summary>
    public Control? EditorPanel
    {
        get => _editorPanel;
        private set => SetProperty(ref _editorPanel, value);
    }

    /// <summary>编辑区标题（当前编辑的文件名）。</summary>
    public string? EditorTitle
    {
        get => _editorTitle;
        private set => SetProperty(ref _editorTitle, value);
    }

    /// <summary>面板内状态消息。</summary>
    public string? StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    /// <summary>重新扫描目录，重建可用区 + 禁用区列表。</summary>
    private void Refresh()
    {
        AvailableFiles.Clear();
        DisabledFiles.Clear();

        var result = AiServiceDirectoryScanner.EnumerateServiceFiles(_amsRoot);
        foreach (var f in result.Available)
            AvailableFiles.Add(ToItem(f, isDisabled: false));
        foreach (var f in result.Disabled)
            DisabledFiles.Add(ToItem(f, isDisabled: true));
    }

    private static AiServiceFileItem ToItem(AiServiceConfigFile f, bool isDisabled)
    {
        var header = AiServiceDirectoryScanner.TryReadHeader(f.FilePath);
        var serviceId = string.IsNullOrEmpty(header?.ServiceId) ? f.FileName : header!.Value.ServiceId;
        var provider = header?.Provider ?? "";
        return new AiServiceFileItem(f.FileName, serviceId, provider, f.FilePath, f.RelativeDirectory, isDisabled);
    }

    /// <summary>选中可用服务并加载编辑。</summary>
    public void SelectAvailable(AiServiceFileItem item)
    {
        _selectedAvailable = item;
        _selectedDisabled = null;
        LoadEditor(item);
    }

    /// <summary>选中禁用服务并加载编辑（禁用区只读展示 + 恢复入口）。</summary>
    public void SelectDisabled(AiServiceFileItem item)
    {
        _selectedDisabled = item;
        _selectedAvailable = null;
        LoadEditor(item);
    }

    private void LoadEditor(AiServiceFileItem item)
    {
        var snapshot = ConfigJsonIO.LoadFile(item.FilePath);
        if (snapshot is null)
        {
            EditorTitle = item.FileName;
            EditorPanel = new TextBlock { Text = "文件解析失败。", Margin = new Thickness(0, 8) };
            _editingFilePath = null;
            return;
        }

        _editingFilePath = item.FilePath;
        EditorTitle = item.FileName;
        EditorPanel = GenericEditStrategy.Instance.CreateEditPanel(snapshot, OnApply);
    }

    /// <summary>保存/取消回调：保存写回文件 → 原地重建 → 刷新列表。</summary>
    private void OnApply(JsonObject? modified)
    {
        if (modified is null)
        {
            ClearEditor();
            return;
        }

        if (_editingFilePath is null)
        {
            StatusMessage = "保存失败：未确定编辑目标文件。";
            return;
        }

        try
        {
            ConfigJsonIO.SaveFile(_editingFilePath, modified);
            _app.ReloadAiServices();
            StatusMessage = "AI 服务配置已保存并重新加载。";
            Refresh();
            ClearEditor();
        }
        catch (Exception ex)
        {
            StatusMessage = $"保存失败：{ex.Message}";
        }
    }

    /// <summary>禁用选中服务：移到对应 disable/ 子目录。</summary>
    public void DisableSelected()
    {
        if (_selectedAvailable is null) { StatusMessage = "请先选中一个可用服务。"; return; }
        var item = _selectedAvailable;

        var aiServicesRoot = Path.Combine(_amsRoot, "ai-services");
        var targetDir = string.IsNullOrEmpty(item.RelativeDirectory)
            ? Path.Combine(aiServicesRoot, "disable")
            : Path.Combine(aiServicesRoot, item.RelativeDirectory, "disable");
        MoveFile(item.FilePath, targetDir, "禁用");
    }

    /// <summary>恢复选中服务：从 disable/ 移回原目录。</summary>
    public void RestoreSelected()
    {
        if (_selectedDisabled is null) { StatusMessage = "请先选中一个禁用服务。"; return; }
        var item = _selectedDisabled;

        // RelativeDirectory 形如 "disable" 或 "glm/disable"，去掉末尾 disable 段得原目录
        var segs = item.RelativeDirectory.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).ToList();
        if (segs.Count > 0 && string.Equals(segs[^1], "disable", StringComparison.OrdinalIgnoreCase))
            segs.RemoveAt(segs.Count - 1);

        var targetDir = Path.Combine(_amsRoot, "ai-services");
        foreach (var seg in segs)
            targetDir = Path.Combine(targetDir, seg);
        MoveFile(item.FilePath, targetDir, "恢复");
    }

    /// <summary>复制选中服务：新文件 = 原文件名-copy.json，serviceId 字段 + "-copy"，随后进入编辑。</summary>
    public void CopySelected()
    {
        if (_selectedAvailable is null) { StatusMessage = "请先选中一个可用服务。"; return; }
        var item = _selectedAvailable;

        try
        {
            var newFileName = Path.GetFileNameWithoutExtension(item.FileName) + "-copy.json";
            var newPath = Path.Combine(Path.GetDirectoryName(item.FilePath)!, newFileName);
            if (File.Exists(newPath))
                throw new IOException($"目标已存在：{newPath}");
            File.Copy(item.FilePath, newPath);

            var json = ConfigJsonIO.LoadFile(newPath);
            if (json is not null && json.TryGetPropertyValue("serviceId", out var sid) && sid is not null)
                json["serviceId"] = sid.GetValue<string>() + "-copy";
            ConfigJsonIO.SaveFile(newPath, json ?? new JsonObject());

            _app.ReloadAiServices();
            Refresh();
            StatusMessage = $"已复制为 {newFileName}，可在编辑区继续修改并保存。";

            var newItem = AvailableFiles.FirstOrDefault(f => f.FilePath == newPath);
            if (newItem is not null)
                SelectAvailable(newItem);
        }
        catch (Exception ex)
        {
            StatusMessage = $"复制失败：{ex.Message}";
        }
    }

    /// <summary>移动文件到目标目录 → 原地重建 → 刷新列表。</summary>
    private void MoveFile(string source, string targetDir, string action)
    {
        try
        {
            Directory.CreateDirectory(targetDir);
            var target = Path.Combine(targetDir, Path.GetFileName(source));
            if (File.Exists(target))
                throw new IOException($"目标已存在：{target}");
            File.Move(source, target);

            _app.ReloadAiServices();
            StatusMessage = $"{action}成功。";
            Refresh();
            ClearEditor();
        }
        catch (Exception ex)
        {
            StatusMessage = $"{action}失败：{ex.Message}";
        }
    }

    /// <summary>清空选中态与编辑区。</summary>
    private void ClearEditor()
    {
        _selectedAvailable = null;
        _selectedDisabled = null;
        _editingFilePath = null;
        EditorPanel = null;
        EditorTitle = null;
    }
}
