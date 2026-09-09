using System.Text.Json.Nodes;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

using Orange.Ams.Editing;

namespace Orange.Ams.UI.Editing;

/// <summary>编辑策略接口--根据快照创建编辑面板控件。
/// applyCallback 传入修改后的 JsonObject（保存）；传 null 表示取消（由 CancelEdit 处理）。</summary>
public interface IEditStrategy
{
    /// <summary>根据快照创建编辑面板。
    /// applyCallback: 保存时传入修改后的 JsonObject；取消时传 null。</summary>
    Control CreateEditPanel(JsonObject snapshot, Action<JsonObject?> applyCallback);
}

/// <summary>编辑策略注册表--类型名->策略，未命中走通用策略。</summary>
public sealed class EditStrategyRegistry
{
    private readonly Dictionary<string, IEditStrategy> _strategies = new();
    private readonly GenericEditStrategy _fallback = GenericEditStrategy.Instance;

    public void Register(string typeName, IEditStrategy strategy)
        => _strategies[typeName] = strategy;

    public IEditStrategy Resolve(string? typeName)
        => typeName is not null && _strategies.TryGetValue(typeName, out var s) ? s : _fallback;
}

/// <summary>
/// 通用编辑策略--根据快照 JSON 结构递归推断编辑控件，模仿 Unity Inspector 风格。
/// string -> 可编辑 TextBox；bool -> 可编辑 CheckBox；number -> 可编辑 TextBox（解析 double）；
/// null -> 只读 "(null)"；JsonArray -> 内联 CRUD（Size 控制器 + 折叠元素 + 删除）；
/// JsonObject -> 子窗口编辑（独立保存/取消写回父工作副本）。
/// 工作副本模式：深拷贝原快照为可变 JsonObject，所有控件变更实时写入，保存时一次性提交。
/// 顶层键集保留（不增删键，模块经 WriteSnapshot 定义暴露范围）。
/// </summary>
public sealed class GenericEditStrategy : IEditStrategy
{
    public static GenericEditStrategy Instance { get; } = new();

    /// <summary>创建编辑面板：工作副本 + BuildFields + 保存/取消按钮。</summary>
    public Control CreateEditPanel(JsonObject snapshot, Action<JsonObject?> applyCallback)
    {
        var working = snapshot.DeepClone() as JsonObject ?? new JsonObject();
        var invalidNumbers = new HashSet<TextBox>();
        // 字段级协议错误（R6/I4：xxxMutable 非索引包装等），保存时聚合显示阻断
        var fieldErrors = new List<string>();
        // 双数组键对登记（I7：保存时反表单化写回全字段键）
        var formalizedPairs = new List<(string Key, JsonObject FullPacked, JsonObject MutablePacked)>();

        var stack = new StackPanel { Spacing = 6 };
        BuildFields(working, stack, invalidNumbers, fieldErrors, formalizedPairs);

        // 本地错误提示（number 无效输入 / 字段级协议错误）
        var localError = new TextBlock
        {
            Foreground = Brushes.Red,
            TextWrapping = TextWrapping.Wrap,
            IsVisible = false,
            Margin = new Thickness(0, 4, 0, 0),
        };

        // 保存按钮
        var saveButton = new Button
        {
            Content = "保存",
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 8, 4, 0),
        };
        saveButton.Click += (_, _) =>
        {
            // 清理已脱离视觉树的 TextBox（数组重建后旧控件废弃）
            invalidNumbers.RemoveWhere(tb => TopLevel.GetTopLevel(tb) is null);
            if (invalidNumbers.Count > 0)
            {
                localError.Text = "存在无效的数字输入";
                localError.IsVisible = true;
                return;
            }
            if (fieldErrors.Count > 0)
            {
                localError.Text = string.Join("\n", fieldErrors);
                localError.IsVisible = true;
                return;
            }
            localError.IsVisible = false;
            // 双数组模式：保存时反表单化，写回全字段键（xxxMutable 键保持原值，I7/Q11a）
            foreach (var (formKey, fullPacked, mutablePacked) in formalizedPairs)
            {
                working[formKey] = ArrayFormalizer.Deformalize(fullPacked, mutablePacked);
            }
            applyCallback(working);
        };

        // 取消按钮
        var cancelButton = new Button
        {
            Content = "取消",
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(4, 8, 0, 0),
        };
        cancelButton.Click += (_, _) => applyCallback(null);

        var buttonPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            Margin = new Thickness(0, 8, 0, 0),
        };
        buttonPanel.Children.Add(saveButton);
        buttonPanel.Children.Add(cancelButton);

        stack.Children.Add(localError);
        stack.Children.Add(buttonPanel);
        return stack;
    }

    /// <summary>
    /// 递归构建表单字段（不含保存/取消按钮）。被 CreateEditPanel（顶层/子窗口）和
    /// 数组元素 JsonObject 内联展开共用。所有控件变更实时写入 workingCopy。
    /// 双数组键对识别（I4）：`xxx` + `xxxMutable` 均存在且均为索引包装 → 进入双数组模式；
    /// `xxxMutable` 非包装 → 字段级错误，不渲染，保存阻断。
    /// </summary>
    private void BuildFields(
        JsonObject workingCopy,
        Panel container,
        HashSet<TextBox> invalidNumbers,
        List<string> fieldErrors,
        List<(string Key, JsonObject FullPacked, JsonObject MutablePacked)> formalizedPairs)
    {
        foreach (var (key, value) in workingCopy)
        {
            if (key == "__type") continue;

            // I4：key 以 "Mutable" 结尾且有配对键（去除后缀）→ 不独立渲染（随配对键一起处理）
            if (IsPairedMutableKey(key, workingCopy))
                continue;

            // I4：键对识别——存在 key + "Mutable"
            var mutableKey = key + "Mutable";
            if (value is JsonObject fullObj
                && workingCopy.TryGetPropertyValue(mutableKey, out var mutableNode) && mutableNode is JsonObject mutableObj)
            {
                if (ArrayFormalizer.IsIndexPacked(fullObj) && ArrayFormalizer.IsIndexPacked(mutableObj))
                {
                    // 双数组模式：以可变数组推断表单（不可变字段不渲染），登记键对供保存时反表单化
                    var label = new TextBlock { Text = $"{key}:", FontWeight = FontWeight.Bold };
                    container.Children.Add(label);
                    BuildFormalizedArrayEditor(key, fullObj, mutableObj, container, invalidNumbers, fieldErrors, formalizedPairs);
                    formalizedPairs.Add((key, fullObj, mutableObj));
                }
                else
                {
                    // R6：键对存在但非索引包装 → 字段级错误，不渲染该字段，保存阻断
                    fieldErrors.Add($"字段 {mutableKey} 不是索引包装，无法编辑");
                }
                continue;
            }

            var label2 = new TextBlock { Text = $"{key}:", FontWeight = FontWeight.Bold };
            container.Children.Add(label2);

            if (value is null)
            {
                container.Children.Add(new TextBlock { Text = "(null)", Foreground = Brushes.Gray });
            }
            else if (value is JsonValue jv)
            {
                container.Children.Add(BuildScalarControl(jv, newValue => workingCopy[key] = newValue, invalidNumbers, key));
            }
            else if (value is JsonArray arr)
            {
                BuildArrayEditor(arr, container, invalidNumbers, fieldErrors, formalizedPairs);
            }
            else if (value is JsonObject obj)
            {
                BuildNestedObjectField(workingCopy, key, obj, container, invalidNumbers, fieldErrors, formalizedPairs);
            }
        }
    }

    /// <summary>判定 key 是否为配对 Mutable 键（以 "Mutable" 结尾且去除后缀的键存在于 workingCopy）。</summary>
    private static bool IsPairedMutableKey(string key, JsonObject workingCopy)
    {
        const string suffix = "Mutable";
        if (!key.EndsWith(suffix, StringComparison.Ordinal)) return false;
        var baseKey = key[..^suffix.Length];
        return workingCopy.ContainsKey(baseKey);
    }

    /// <summary>
    /// 构建基本类型控件（string/bool/number）。writer 回调将新值写入目标位置
    /// （顶层 workingCopy[key] 或数组 arr[index]）。
    /// </summary>
    private Control BuildScalarControl(JsonValue jv, Action<JsonNode?> writer, HashSet<TextBox> invalidNumbers, string placeholder)
    {
        var kind = jv.GetValueKind();

        if (kind == System.Text.Json.JsonValueKind.String)
        {
            var tb = new TextBox
            {
                Text = jv.GetValue<string>(),
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                PlaceholderText = placeholder,
            };
            tb.TextChanged += (_, _) => writer(tb.Text);
            return tb;
        }

        if (kind == System.Text.Json.JsonValueKind.True || kind == System.Text.Json.JsonValueKind.False)
        {
            var cb = new CheckBox { IsChecked = jv.GetValue<bool>() };
            cb.IsCheckedChanged += (_, _) => writer(cb.IsChecked ?? false);
            return cb;
        }

        if (kind == System.Text.Json.JsonValueKind.Number)
        {
            var tb = new TextBox { Text = jv.ToString() };
            tb.TextChanged += (_, _) =>
            {
                if (double.TryParse(tb.Text, out var num))
                {
                    writer(num);
                    invalidNumbers.Remove(tb);
                }
                else
                {
                    invalidNumbers.Add(tb);
                }
            };
            return tb;
        }

        // 其他 JsonValue 类型（理论上不出现）
        return new TextBlock { Text = jv.ToString(), TextWrapping = TextWrapping.Wrap };
    }

    /// <summary>
    /// 构建数组内联 CRUD 编辑器：Size 数字框 + 折叠元素列表。
    /// 数组直接 mutate（arr 是 workingCopy 中的引用），Size 变化/删除后全量重建元素 UI。
    /// 被顶层 JsonArray 字段和数组元素（嵌套数组）共用。
    /// </summary>
    private void BuildArrayEditor(
        JsonArray arr,
        Panel container,
        HashSet<TextBox> invalidNumbers,
        List<string> fieldErrors,
        List<(string Key, JsonObject FullPacked, JsonObject MutablePacked)> formalizedPairs)
    {
        var arrayPanel = new StackPanel { Spacing = 4 };

        // Size 控制器
        var sizePanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        sizePanel.Children.Add(new TextBlock { Text = "Size:" });
        var sizeUpDown = new NumericUpDown { Value = arr.Count, Minimum = 0, FormatString = "0" };
        sizePanel.Children.Add(sizeUpDown);
        arrayPanel.Children.Add(sizePanel);

        // 元素容器
        var elementContainer = new StackPanel { Spacing = 4, Margin = new Thickness(16, 0, 0, 0) };
        arrayPanel.Children.Add(elementContainer);

        // 全量重建
        Action rebuild = null!;
        rebuild = () =>
        {
            // 清理已脱离视觉树的无效 number TextBox
            invalidNumbers.RemoveWhere(tb => TopLevel.GetTopLevel(tb) is null);
            elementContainer.Children.Clear();

            for (int i = 0; i < arr.Count; i++)
            {
                var index = i;
                var element = arr[i];

                // Expander 折叠元素：Header = 索引 + 复制 + 删除按钮
                var headerPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
                headerPanel.Children.Add(new TextBlock { Text = $"[{index}]", FontWeight = FontWeight.Bold });
                var copyButton = new Button { Content = "复制", Margin = new Thickness(4, 0, 0, 0), Padding = new Thickness(6, 2, 6, 2) };
                var deleteButton = new Button { Content = "删除", Margin = new Thickness(4, 0, 0, 0), Padding = new Thickness(6, 2, 6, 2) };

                var expander = new Expander { IsExpanded = false, Header = headerPanel };

                if (element is null)
                {
                    expander.Content = new TextBlock { Text = "(null)", Foreground = Brushes.Gray };
                }
                else if (element is JsonValue jv)
                {
                    expander.Content = BuildScalarControl(jv, newValue => arr[index] = newValue, invalidNumbers, $"[{index}]");
                }
                else if (element is JsonObject elementObj)
                {
                    // JsonObject 元素：内联展开字段（BuildFields 递归，无保存/取消）
                    var elementPanel = new StackPanel { Spacing = 4 };
                    BuildFields(elementObj, elementPanel, invalidNumbers, fieldErrors, formalizedPairs);
                    expander.Content = elementPanel;
                }
                else if (element is JsonArray elementArr)
                {
                    // 嵌套数组：递归内联
                    var elementPanel = new StackPanel { Spacing = 4 };
                    BuildArrayEditor(elementArr, elementPanel, invalidNumbers, fieldErrors, formalizedPairs);
                    expander.Content = elementPanel;
                }

                // 复制按钮：深拷贝元素紧跟其后（index+1），Size 同步 +1，全量重建
                copyButton.Click += (_, _) =>
                {
                    arr.Insert(index + 1, element?.DeepClone());
                    sizeUpDown.Value = arr.Count;
                    rebuild();
                };

                // 删除按钮
                deleteButton.Click += (_, _) =>
                {
                    arr.RemoveAt(index);
                    sizeUpDown.Value = arr.Count;
                    rebuild();
                };
                headerPanel.Children.Add(copyButton);
                headerPanel.Children.Add(deleteButton);

                elementContainer.Children.Add(expander);
            }
        };

        // Size 变化
        sizeUpDown.ValueChanged += (_, _) =>
        {
            var newSize = (int)(sizeUpDown.Value ?? 0);
            var oldSize = arr.Count;
            if (newSize > oldSize)
            {
                for (int i = oldSize; i < newSize; i++)
                    arr.Add(InferDefault(arr));
            }
            else if (newSize < oldSize)
            {
                while (arr.Count > newSize)
                    arr.RemoveAt(arr.Count - 1);
            }
            rebuild();
        };

        rebuild();
        container.Children.Add(arrayPanel);
    }

    /// <summary>
    /// 构建双数组模式数组编辑器（grill/ui-array-formalize）：
    /// 以可变数组（mutablePacked._items）推断表单（[不可变字段]不渲染，天然不可修改）。
    /// Size+1 / 删除只 mutate 可变数组（同步 _count）；复制在两数组各插深拷贝 + 同一新 _index。
    /// 保存时由 CreateEditPanel 对登记的键对调 ArrayFormalizer.Deformalize 写回全字段键。
    /// </summary>
    private void BuildFormalizedArrayEditor(
        string key,
        JsonObject fullPacked,
        JsonObject mutablePacked,
        Panel container,
        HashSet<TextBox> invalidNumbers,
        List<string> fieldErrors,
        List<(string Key, JsonObject FullPacked, JsonObject MutablePacked)> formalizedPairs)
    {
        var mutableArr = mutablePacked[ArrayFormalizer.ItemsKey] as JsonArray ?? new JsonArray();

        var arrayPanel = new StackPanel { Spacing = 4 };

        // Size 控制器
        var sizePanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        sizePanel.Children.Add(new TextBlock { Text = "Size:" });
        var sizeUpDown = new NumericUpDown { Value = mutableArr.Count, Minimum = 0, FormatString = "0" };
        sizePanel.Children.Add(sizeUpDown);
        arrayPanel.Children.Add(sizePanel);

        // 元素容器
        var elementContainer = new StackPanel { Spacing = 4, Margin = new Thickness(16, 0, 0, 0) };
        arrayPanel.Children.Add(elementContainer);

        // 全量重建
        Action rebuild = null!;
        rebuild = () =>
        {
            invalidNumbers.RemoveWhere(tb => TopLevel.GetTopLevel(tb) is null);
            elementContainer.Children.Clear();

            for (int i = 0; i < mutableArr.Count; i++)
            {
                var index = i;
                var element = mutableArr[i];

                // Expander 折叠元素：Header = _index + 复制 + 删除按钮
                var headerPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
                int itemIndex = -1;
                if (element is JsonObject jo && ArrayFormalizer.TryGetIndex(jo, out var ii))
                    itemIndex = ii;
                headerPanel.Children.Add(new TextBlock { Text = $"[{itemIndex}]", FontWeight = FontWeight.Bold });
                var copyButton = new Button { Content = "复制", Margin = new Thickness(4, 0, 0, 0), Padding = new Thickness(6, 2, 6, 2) };
                var deleteButton = new Button { Content = "删除", Margin = new Thickness(4, 0, 0, 0), Padding = new Thickness(6, 2, 6, 2) };

                var expander = new Expander { IsExpanded = false, Header = headerPanel };

                if (element is JsonObject elementObj)
                {
                    // JsonObject 元素：内联展开字段（BuildFields 递归，无保存/取消；不可变字段不在可变项中，天然不渲染）
                    var elementPanel = new StackPanel { Spacing = 4 };
                    BuildFields(elementObj, elementPanel, invalidNumbers, fieldErrors, formalizedPairs);
                    expander.Content = elementPanel;
                }
                else if (element is null)
                {
                    expander.Content = new TextBlock { Text = "(null)", Foreground = Brushes.Gray };
                }
                else
                {
                    // 协议要求元素为 JsonObject，防御性兜底
                    expander.Content = new TextBlock { Text = element.ToString(), TextWrapping = TextWrapping.Wrap };
                }

                // 复制按钮：两数组都插深拷贝，同一新 _index，_count 同步（I5/I10）
                copyButton.Click += (_, _) =>
                {
                    var newIndex = NextIndex(mutableArr);
                    if (element is JsonObject elementObj2)
                    {
                        var mutableClone = elementObj2.DeepClone() as JsonObject ?? new JsonObject();
                        mutableClone[ArrayFormalizer.IndexKey] = newIndex;
                        mutableArr.Insert(index + 1, mutableClone);
                    }
                    else
                    {
                        mutableArr.Insert(index + 1, new JsonObject { [ArrayFormalizer.IndexKey] = newIndex });
                    }
                    // 全字段数组同步插深拷贝（同一 _index）
                    if (fullPacked[ArrayFormalizer.ItemsKey] is JsonArray fullItems
                        && index < fullItems.Count && fullItems[index] is JsonObject fullItem)
                    {
                        var fullClone = fullItem.DeepClone() as JsonObject ?? new JsonObject();
                        fullClone[ArrayFormalizer.IndexKey] = newIndex;
                        fullItems.Insert(index + 1, fullClone);
                        fullPacked[ArrayFormalizer.CountKey] = fullItems.Count;
                    }
                    mutablePacked[ArrayFormalizer.CountKey] = mutableArr.Count;
                    sizeUpDown.Value = mutableArr.Count;
                    rebuild();
                };

                // 删除按钮：只删可变数组（带 _index 一起删），_count 同步（Q9a/I10）
                deleteButton.Click += (_, _) =>
                {
                    mutableArr.RemoveAt(index);
                    mutablePacked[ArrayFormalizer.CountKey] = mutableArr.Count;
                    sizeUpDown.Value = mutableArr.Count;
                    rebuild();
                };
                headerPanel.Children.Add(copyButton);
                headerPanel.Children.Add(deleteButton);

                elementContainer.Children.Add(expander);
            }
        };

        // Size 变化：+1 只追加可变数组（空 JsonObject + 新 _index），-1 截断尾部（Q10a/I6/I10）
        sizeUpDown.ValueChanged += (_, _) =>
        {
            var newSize = (int)(sizeUpDown.Value ?? 0);
            var oldSize = mutableArr.Count;
            if (newSize > oldSize)
            {
                for (int i = oldSize; i < newSize; i++)
                    mutableArr.Add(new JsonObject { [ArrayFormalizer.IndexKey] = NextIndex(mutableArr) });
            }
            else if (newSize < oldSize)
            {
                while (mutableArr.Count > newSize)
                    mutableArr.RemoveAt(mutableArr.Count - 1);
            }
            mutablePacked[ArrayFormalizer.CountKey] = mutableArr.Count;
            rebuild();
        };

        rebuild();
        container.Children.Add(arrayPanel);
    }

    /// <summary>新增项索引分配：max(现有 _index)+1，单调递增不复用空洞（Q6/I11）。</summary>
    private static int NextIndex(JsonArray items)
    {
        int max = -1;
        foreach (var item in items)
        {
            if (item is JsonObject jo && ArrayFormalizer.TryGetIndex(jo, out var idx) && idx > max)
                max = idx;
        }
        return max + 1;
    }

    /// <summary>
    /// 构建嵌套对象字段："编辑"按钮 + 只读预览。点击弹出模态子窗口
    /// （CreateEditPanel 递归），子窗口保存写回父 workingCopy[key]，取消丢弃。
    /// </summary>
    private void BuildNestedObjectField(
        JsonObject workingCopy,
        string key,
        JsonObject obj,
        Panel container,
        HashSet<TextBox> invalidNumbers,
        List<string> fieldErrors,
        List<(string Key, JsonObject FullPacked, JsonObject MutablePacked)> formalizedPairs)
    {
        var fieldPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };

        var editButton = new Button { Content = "编辑" };

        var previewText = obj.ToString();
        if (previewText.Length > 100) previewText = previewText[..100] + "...";
        var preview = new TextBlock
        {
            Text = previewText,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brushes.Gray,
            FontSize = 11,
        };

        editButton.Click += async (_, _) =>
        {
            var clone = (workingCopy[key]?.DeepClone()) as JsonObject ?? new JsonObject();
            var window = new Window
            {
                Title = "编辑嵌套对象",
                Width = 500,
                Height = 600,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
            };
            var panel = CreateEditPanel(clone, result =>
            {
                if (result is not null)
                {
                    workingCopy[key] = result;
                    var newPreview = result.ToString();
                    if (newPreview.Length > 100) newPreview = newPreview[..100] + "...";
                    preview.Text = newPreview;
                }
                window.Close();
            });
            window.Content = panel;

            var parentWindow = TopLevel.GetTopLevel(editButton) as Window;
            if (parentWindow is not null)
                await window.ShowDialog(parentWindow);
            else
                window.Show();
        };

        fieldPanel.Children.Add(editButton);
        fieldPanel.Children.Add(preview);
        container.Children.Add(fieldPanel);
    }

    /// <summary>
    /// 推断新增数组元素的默认值：按最后一个元素的类型推断。
    /// string->""，bool->false，number->0，JsonObject->空 JsonObject，JsonArray->空 JsonArray。
    /// 空数组或 null 元素 -> ""。
    /// </summary>
    private static JsonNode? InferDefault(JsonArray arr)
    {
        if (arr.Count == 0) return "";
        var last = arr[arr.Count - 1];
        if (last is null) return "";
        if (last is JsonValue jv)
        {
            var kind = jv.GetValueKind();
            if (kind == System.Text.Json.JsonValueKind.String) return "";
            if (kind == System.Text.Json.JsonValueKind.True || kind == System.Text.Json.JsonValueKind.False) return false;
            if (kind == System.Text.Json.JsonValueKind.Number) return 0;
        }
        if (last is JsonObject) return new JsonObject();
        if (last is JsonArray) return new JsonArray();
        return "";
    }
}
