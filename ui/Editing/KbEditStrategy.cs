using System.Text.Json.Nodes;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Orange.Ams.UI.Editing;

/// <summary>
/// KB 连接器定制编辑策略--渲染 CONTEXT 条目（自有可编辑 + 继承只读）+ 实现文档内容编辑。
/// 快照顶层键固定 {__type, contextEntries, implementationDocs}，数组内条目用 camelCase 属性。
/// </summary>
public sealed class KbEditStrategy : IEditStrategy
{
    public Control CreateEditPanel(JsonObject snapshot, Action<JsonObject?> applyCallback)
    {
        // === 读取快照 ===
        var ownEntries = new List<JsonObject>();
        var inheritedEntries = new List<JsonObject>();

        if (snapshot.TryGetPropertyValue("contextEntries", out var ceNode) && ceNode is JsonArray ceArr)
        {
            foreach (var item in ceArr)
            {
                if (item is not JsonObject jo) continue;
                bool isInherited = jo.TryGetPropertyValue("isInherited", out var iv)
                    && iv is JsonValue bv && bv.GetValue<bool>();
                if (isInherited)
                    inheritedEntries.Add(jo);
                else
                    ownEntries.Add(jo);
            }
        }

        var docObjects = new List<JsonObject>();
        if (snapshot.TryGetPropertyValue("implementationDocs", out var idNode) && idNode is JsonArray idArr)
        {
            foreach (var item in idArr)
            {
                if (item is JsonObject docObj)
                    docObjects.Add(docObj);
            }
        }

        // === 构建面板 ===
        var mainPanel = new StackPanel { Spacing = 8 };
        var entryEditors = new List<EntryEditor>();
        var docEditors = new List<DocEditor>();

        // CONTEXT 条目标题
        mainPanel.Children.Add(new TextBlock
        {
            Text = "CONTEXT 条目",
            FontWeight = FontWeight.Bold,
            FontSize = 16,
        });

        // 自有条目子标题
        mainPanel.Children.Add(new TextBlock { Text = "自有条目", FontWeight = FontWeight.Bold });

        // 渲染自有条目
        foreach (var entry in ownEntries)
        {
            var card = CreateEntryCard(entry, isInherited: false, mainPanel, entryEditors);
            mainPanel.Children.Add(card);
        }

        if (ownEntries.Count == 0)
        {
            mainPanel.Children.Add(new TextBlock
            {
                Text = "(无 CONTEXT 条目)",
                Foreground = Brushes.Gray,
            });
        }

        // 新增条目按钮
        var addButton = new Button { Content = "新增条目", HorizontalAlignment = HorizontalAlignment.Left };
        addButton.Click += (_, _) =>
        {
            var emptyEntry = new JsonObject
            {
                ["entryId"] = "",
                ["type"] = "",
                ["name"] = "",
                ["definition"] = "",
                ["isInherited"] = false,
            };
            var card = CreateEntryCard(emptyEntry, isInherited: false, mainPanel, entryEditors);
            mainPanel.Children.Add(card);
        };
        mainPanel.Children.Add(addButton);

        // 继承条目（只读）
        if (inheritedEntries.Count > 0)
        {
            mainPanel.Children.Add(new TextBlock
            {
                Text = "继承条目（只读）",
                FontWeight = FontWeight.Bold,
            });

            foreach (var entry in inheritedEntries)
            {
                var card = CreateEntryCard(entry, isInherited: true, mainPanel, entryEditors);
                mainPanel.Children.Add(card);
            }
        }

        // 实现文档标题
        mainPanel.Children.Add(new TextBlock
        {
            Text = "实现文档",
            FontWeight = FontWeight.Bold,
            FontSize = 16,
        });

        if (docObjects.Count == 0)
        {
            mainPanel.Children.Add(new TextBlock
            {
                Text = "(无实现文档)",
                Foreground = Brushes.Gray,
            });
        }
        else
        {
            foreach (var doc in docObjects)
            {
                var (editor, panel) = CreateDocEditor(doc);
                docEditors.Add(editor);
                mainPanel.Children.Add(panel);
            }
        }

        // 保存/取消按钮
        var saveButton = new Button { Content = "保存", HorizontalAlignment = HorizontalAlignment.Left };
        saveButton.Click += (_, _) =>
        {
            var modified = new JsonObject();
            modified["__type"] = "KBConnectorModule";

            // contextEntries: 自有条目（从编辑器读取）+ 继承条目（原样拷贝）
            var entriesArr = new JsonArray();
            foreach (var editor in entryEditors)
            {
                entriesArr.Add(new JsonObject
                {
                    ["entryId"] = editor.EntryId,
                    ["type"] = editor.TypeBox.Text,
                    ["name"] = editor.NameBox.Text,
                    ["definition"] = editor.DefBox.Text,
                    ["isInherited"] = false,
                });
            }
            foreach (var ie in inheritedEntries)
                entriesArr.Add(ie.DeepClone());
            modified["contextEntries"] = entriesArr;

            // implementationDocs
            var docsArr = new JsonArray();
            foreach (var editor in docEditors)
            {
                docsArr.Add(new JsonObject
                {
                    ["docId"] = editor.DocId,
                    ["content"] = editor.ContentBox.Text,
                });
            }
            modified["implementationDocs"] = docsArr;

            applyCallback(modified);
        };

        var cancelButton = new Button { Content = "取消", HorizontalAlignment = HorizontalAlignment.Left };
        cancelButton.Click += (_, _) => applyCallback(null);

        var buttonPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            Margin = new Thickness(0, 8, 0, 0),
        };
        buttonPanel.Children.Add(saveButton);
        buttonPanel.Children.Add(cancelButton);
        mainPanel.Children.Add(buttonPanel);

        return mainPanel;
    }

    /// <summary>
    /// 创建条目卡片。自有条目可编辑 + 删除按钮；继承条目只读 + 灰色背景。
    /// </summary>
    private static Control CreateEntryCard(
        JsonObject entry, bool isInherited,
        StackPanel mainPanel, List<EntryEditor> entryEditors)
    {
        var entryId = entry["entryId"]?.GetValue<string>() ?? "";
        var typeVal = entry["type"]?.GetValue<string>() ?? "";
        var nameVal = entry["name"]?.GetValue<string>() ?? "";
        var defVal = entry["definition"]?.GetValue<string>() ?? "";

        var cardPanel = new StackPanel { Spacing = 4 };

        var border = new Border
        {
            BorderBrush = Brushes.LightGray,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8),
            Margin = new Thickness(0, 2, 0, 2),
            Child = cardPanel,
        };
        if (isInherited)
            border.Background = new SolidColorBrush(Color.Parse("#F0F0F0"));

        // Type
        cardPanel.Children.Add(new TextBlock { Text = "Type:", FontWeight = FontWeight.Bold });
        var typeBox = new TextBox { Text = typeVal };
        if (isInherited) typeBox.IsEnabled = false;
        cardPanel.Children.Add(typeBox);

        // Name
        cardPanel.Children.Add(new TextBlock { Text = "Name:", FontWeight = FontWeight.Bold });
        var nameBox = new TextBox { Text = nameVal };
        if (isInherited) nameBox.IsEnabled = false;
        cardPanel.Children.Add(nameBox);

        // Definition
        cardPanel.Children.Add(new TextBlock { Text = "Definition:", FontWeight = FontWeight.Bold });
        var defBox = new TextBox
        {
            Text = defVal,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 60,
        };
        if (isInherited) defBox.IsEnabled = false;
        cardPanel.Children.Add(defBox);

        if (isInherited)
        {
            cardPanel.Children.Add(new TextBlock
            {
                Text = "继承只读",
                Foreground = Brushes.Gray,
                FontSize = 11,
            });
        }
        else
        {
            var deleteButton = new Button
            {
                Content = "删除",
                HorizontalAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(6, 2, 6, 2),
            };
            deleteButton.Click += (_, _) =>
            {
                mainPanel.Children.Remove(border);
                entryEditors.RemoveAll(e => ReferenceEquals(e.CardPanel, cardPanel));
            };
            cardPanel.Children.Add(deleteButton);
        }

        var editor = new EntryEditor(entryId, isInherited, typeBox, nameBox, defBox, cardPanel);
        entryEditors.Add(editor);

        return border;
    }

    /// <summary>
    /// 创建文档编辑器（docId 只读 + content 多行 TextBox）。
    /// </summary>
    private static (DocEditor editor, Control panel) CreateDocEditor(JsonObject doc)
    {
        var docId = doc["docId"]?.GetValue<string>() ?? "";
        var content = doc["content"]?.GetValue<string>() ?? "";

        var panel = new StackPanel { Spacing = 4 };

        panel.Children.Add(new TextBlock
        {
            Text = $"docId: {docId}",
            Foreground = Brushes.Gray,
            FontSize = 11,
        });

        var contentBox = new TextBox
        {
            Text = content,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 100,
        };
        panel.Children.Add(contentBox);

        return (new DocEditor(docId, contentBox), panel);
    }

    /// <summary>条目编辑器跟踪结构。</summary>
    private sealed class EntryEditor(
        string entryId, bool isInherited,
        TextBox typeBox, TextBox nameBox, TextBox defBox,
        StackPanel cardPanel)
    {
        public string EntryId { get; } = entryId;
        public bool IsInherited { get; } = isInherited;
        public TextBox TypeBox { get; } = typeBox;
        public TextBox NameBox { get; } = nameBox;
        public TextBox DefBox { get; } = defBox;
        public StackPanel CardPanel { get; } = cardPanel;
    }

    /// <summary>文档编辑器跟踪结构。</summary>
    private sealed class DocEditor(string docId, TextBox contentBox)
    {
        public string DocId { get; } = docId;
        public TextBox ContentBox { get; } = contentBox;
    }
}
