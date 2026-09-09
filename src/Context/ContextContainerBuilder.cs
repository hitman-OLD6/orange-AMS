namespace Orange.Ams.Context;

/// <summary>
/// 上下文容器构建器——从操作容器应用操作类，生成上下文容器。
/// 支持 8 种条目级操作 + 4 种片段级操作，按注入顺序混合执行。
/// </summary>
public static class ContextContainerBuilder
{
    private sealed record EntryRecord(string BuildId, string Section, ContainerEntry Entry);

    public static ContextContainer Build(ContextOperationContainer operations, BuildContext context)
    {
        var records = new List<EntryRecord>();
        var buildIdIndex = new Dictionary<string, int>();

        // 单 pass 混合执行：条目级操作 + 片段级操作按注入顺序处理
        foreach (var op in operations.Operations)
        {
            switch (op)
            {
                // ── 条目级操作 ──
                case InjectOperation inject:
                    ApplyInject(records, buildIdIndex, inject, context);
                    break;
                case ReplaceOperation replace:
                    ApplyReplace(records, buildIdIndex, replace);
                    break;
                case RemoveOperation remove:
                    ApplyRemove(records, buildIdIndex, remove);
                    break;
                case InsertBeforeOperation insertBefore:
                    ApplyInsertBefore(records, buildIdIndex, insertBefore, context);
                    break;
                case InsertAfterOperation insertAfter:
                    ApplyInsertAfter(records, buildIdIndex, insertAfter, context);
                    break;
                case ReplaceByTagOperation replaceByTag:
                    ApplyReplaceByTag(records, buildIdIndex, replaceByTag);
                    break;
                case RemoveByTagOperation removeByTag:
                    ApplyRemoveByTag(records, buildIdIndex, removeByTag);
                    break;
                case InsertBeforeByTagOperation insertBeforeByTag:
                    ApplyInsertBeforeByTag(records, buildIdIndex, insertBeforeByTag, context);
                    break;
                case InsertAfterByTagOperation insertAfterByTag:
                    ApplyInsertAfterByTag(records, buildIdIndex, insertAfterByTag, context);
                    break;
                // ── 片段级操作 ──
                case ReplaceRecordOperation replaceRecord:
                    ApplyReplaceRecord(records, buildIdIndex, replaceRecord);
                    break;
                case RemoveRecordOperation removeRecord:
                    ApplyRemoveRecord(records, buildIdIndex, removeRecord);
                    break;
                case ReplaceRecordByTagOperation replaceRecordByTag:
                    ApplyReplaceRecordByTag(records, buildIdIndex, replaceRecordByTag);
                    break;
                case RemoveRecordByTagOperation removeRecordByTag:
                    ApplyRemoveRecordByTag(records, buildIdIndex, removeRecordByTag);
                    break;
            }
        }

        // 按 SectionOrder 分组输出
        var sectionDict = new Dictionary<string, List<ContainerEntry>>();
        foreach (var record in records)
        {
            if (!sectionDict.TryGetValue(record.Section, out var list))
            {
                list = new List<ContainerEntry>();
                sectionDict[record.Section] = list;
            }
            list.Add(record.Entry);
        }

        var ordered = context.SectionOrder
            .Where(s => sectionDict.ContainsKey(s))
            .Select(s => new KeyValuePair<string, List<ContainerEntry>>(s, sectionDict[s]))
            .ToList();

        return new ContextContainer(ordered);
    }

    // ═══════════════════ 条目级操作 ═══════════════════

    private static void ApplyInject(List<EntryRecord> records, Dictionary<string, int> buildIdIndex,
        InjectOperation op, BuildContext context)
    {
        if (!context.SectionOrder.Contains(op.Section))
            throw new InvalidOperationException($"Section '{op.Section}' 不在 SectionOrder 中");
        var index = records.Count;
        records.Add(new EntryRecord(op.Entry.BuildId, op.Section, op.Entry));
        buildIdIndex[op.Entry.BuildId] = index;
    }

    private static void ApplyReplace(List<EntryRecord> records, Dictionary<string, int> buildIdIndex,
        ReplaceOperation op)
    {
        if (!buildIdIndex.TryGetValue(op.TargetBuildId, out var index))
            throw new InvalidOperationException($"ReplaceOperation: 目标 BuildId '{op.TargetBuildId}' 不存在");
        var old = records[index];
        records[index] = old with { Entry = op.NewEntry };
    }

    private static void ApplyRemove(List<EntryRecord> records, Dictionary<string, int> buildIdIndex,
        RemoveOperation op)
    {
        if (!buildIdIndex.TryGetValue(op.TargetBuildId, out var index))
            throw new InvalidOperationException($"RemoveOperation: 目标 BuildId '{op.TargetBuildId}' 不存在");
        records.RemoveAt(index);
        buildIdIndex.Remove(op.TargetBuildId);
        RebuildBuildIdIndex(records, buildIdIndex);
    }

    private static void ApplyInsertBefore(List<EntryRecord> records, Dictionary<string, int> buildIdIndex,
        InsertBeforeOperation op, BuildContext context)
    {
        if (!context.SectionOrder.Contains(op.Section))
            throw new InvalidOperationException($"Section '{op.Section}' 不在 SectionOrder 中");
        if (!buildIdIndex.TryGetValue(op.TargetBuildId, out var targetIndex))
            throw new InvalidOperationException($"InsertBeforeOperation: 目标 BuildId '{op.TargetBuildId}' 不存在");
        records.Insert(targetIndex, new EntryRecord(op.Entry.BuildId, op.Section, op.Entry));
        RebuildBuildIdIndex(records, buildIdIndex);
    }

    private static void ApplyInsertAfter(List<EntryRecord> records, Dictionary<string, int> buildIdIndex,
        InsertAfterOperation op, BuildContext context)
    {
        if (!context.SectionOrder.Contains(op.Section))
            throw new InvalidOperationException($"Section '{op.Section}' 不在 SectionOrder 中");
        if (!buildIdIndex.TryGetValue(op.TargetBuildId, out var targetIndex))
            throw new InvalidOperationException($"InsertAfterOperation: 目标 BuildId '{op.TargetBuildId}' 不存在");
        records.Insert(targetIndex + 1, new EntryRecord(op.Entry.BuildId, op.Section, op.Entry));
        RebuildBuildIdIndex(records, buildIdIndex);
    }

    private static void ApplyReplaceByTag(List<EntryRecord> records, Dictionary<string, int> buildIdIndex,
        ReplaceByTagOperation op)
    {
        var matchIndex = FindSingleByTag(records, op.TargetTag, nameof(ReplaceByTagOperation));
        var old = records[matchIndex];
        records[matchIndex] = old with { Entry = op.NewEntry };
    }

    private static void ApplyRemoveByTag(List<EntryRecord> records, Dictionary<string, int> buildIdIndex,
        RemoveByTagOperation op)
    {
        var matchIndex = FindSingleByTag(records, op.TargetTag, nameof(RemoveByTagOperation));
        var buildId = records[matchIndex].BuildId;
        records.RemoveAt(matchIndex);
        buildIdIndex.Remove(buildId);
        RebuildBuildIdIndex(records, buildIdIndex);
    }

    private static void ApplyInsertBeforeByTag(List<EntryRecord> records, Dictionary<string, int> buildIdIndex,
        InsertBeforeByTagOperation op, BuildContext context)
    {
        if (!context.SectionOrder.Contains(op.Section))
            throw new InvalidOperationException($"Section '{op.Section}' 不在 SectionOrder 中");
        var matchIndex = FindSingleByTag(records, op.TargetTag, nameof(InsertBeforeByTagOperation));
        records.Insert(matchIndex, new EntryRecord(op.Entry.BuildId, op.Section, op.Entry));
        RebuildBuildIdIndex(records, buildIdIndex);
    }

    private static void ApplyInsertAfterByTag(List<EntryRecord> records, Dictionary<string, int> buildIdIndex,
        InsertAfterByTagOperation op, BuildContext context)
    {
        if (!context.SectionOrder.Contains(op.Section))
            throw new InvalidOperationException($"Section '{op.Section}' 不在 SectionOrder 中");
        var matchIndex = FindSingleByTag(records, op.TargetTag, nameof(InsertAfterByTagOperation));
        records.Insert(matchIndex + 1, new EntryRecord(op.Entry.BuildId, op.Section, op.Entry));
        RebuildBuildIdIndex(records, buildIdIndex);
    }

    // ═══════════════════ 片段级操作 ═══════════════════

    private static void ApplyReplaceRecord(List<EntryRecord> records, Dictionary<string, int> buildIdIndex,
        ReplaceRecordOperation op)
    {
        if (!buildIdIndex.TryGetValue(op.TargetBuildId, out var index))
            throw new InvalidOperationException($"ReplaceRecordOperation: 目标 BuildId '{op.TargetBuildId}' 不存在");

        var edits = new[] { new RecordEdit(op.RecordId, EditAction.Replace, op.NewContent) };
        var resultEntries = records[index].Entry.ApplyRecordEdits(edits);

        ApplyRecordEditResult(records, buildIdIndex, index, resultEntries);
    }

    private static void ApplyRemoveRecord(List<EntryRecord> records, Dictionary<string, int> buildIdIndex,
        RemoveRecordOperation op)
    {
        if (!buildIdIndex.TryGetValue(op.TargetBuildId, out var index))
            throw new InvalidOperationException($"RemoveRecordOperation: 目标 BuildId '{op.TargetBuildId}' 不存在");

        var edits = new[] { new RecordEdit(op.RecordId, EditAction.Remove, null) };
        var resultEntries = records[index].Entry.ApplyRecordEdits(edits);

        ApplyRecordEditResult(records, buildIdIndex, index, resultEntries);
    }

    private static void ApplyReplaceRecordByTag(List<EntryRecord> records, Dictionary<string, int> buildIdIndex,
        ReplaceRecordByTagOperation op)
    {
        var matchIndex = FindSingleByTag(records, op.TargetTag, nameof(ReplaceRecordByTagOperation));
        var entry = records[matchIndex].Entry;

        // 找到 Tag 匹配的第一个 record
        var messages = entry.ToMessages();
        var targetRecordId = FindRecordIdByTag(entry, op.RecordTag, nameof(ReplaceRecordByTagOperation));

        var edits = new[] { new RecordEdit(targetRecordId, EditAction.Replace, op.NewContent) };
        var resultEntries = entry.ApplyRecordEdits(edits);

        ApplyRecordEditResult(records, buildIdIndex, matchIndex, resultEntries);
    }

    private static void ApplyRemoveRecordByTag(List<EntryRecord> records, Dictionary<string, int> buildIdIndex,
        RemoveRecordByTagOperation op)
    {
        var matchIndex = FindSingleByTag(records, op.TargetTag, nameof(RemoveRecordByTagOperation));
        var entry = records[matchIndex].Entry;

        var targetRecordId = FindRecordIdByTag(entry, op.RecordTag, nameof(RemoveRecordByTagOperation));

        var edits = new[] { new RecordEdit(targetRecordId, EditAction.Remove, null) };
        var resultEntries = entry.ApplyRecordEdits(edits);

        ApplyRecordEditResult(records, buildIdIndex, matchIndex, resultEntries);
    }

    /// <summary>
    /// 应用 record 编辑结果：0 个=删除原条目，1 个=替换，多个=展开为多条。
    /// </summary>
    private static void ApplyRecordEditResult(List<EntryRecord> records, Dictionary<string, int> buildIdIndex,
        int index, IReadOnlyList<ContainerEntry> resultEntries)
    {
        var oldBuildId = records[index].BuildId;
        var section = records[index].Section;

        if (resultEntries.Count == 0)
        {
            records.RemoveAt(index);
            buildIdIndex.Remove(oldBuildId);
            RebuildBuildIdIndex(records, buildIdIndex);
        }
        else if (resultEntries.Count == 1)
        {
            records[index] = records[index] with { Entry = resultEntries[0] };
        }
        else
        {
            // 展开：删除原条目，插入多个
            records.RemoveAt(index);
            buildIdIndex.Remove(oldBuildId);
            for (var i = 0; i < resultEntries.Count; i++)
            {
                records.Insert(index + i, new EntryRecord(resultEntries[i].BuildId, section, resultEntries[i]));
            }
            RebuildBuildIdIndex(records, buildIdIndex);
        }
    }

    /// <summary>按 RecordTag 在 ContainerEntry 的消息列表中查找匹配的 record Id。</summary>
    private static string FindRecordIdByTag(ContainerEntry entry, string recordTag, string operationName)
    {
        var messages = entry.ToMessages();
        for (var i = 0; i < messages.Count; i++)
        {
            if (messages[i].Tags.Contains(recordTag))
                return messages[i].Id;
        }
        throw new InvalidOperationException(
            $"{operationName}: RecordTag '{recordTag}' 未匹配任何 record");
    }

    // ═══════════════════ 辅助方法 ═══════════════════

    private static int FindSingleByTag(List<EntryRecord> records, string tag, string operationName)
    {
        int? matchIndex = null;
        for (var i = 0; i < records.Count; i++)
        {
            var messages = records[i].Entry.ToMessages();
            if (messages.Any(m => m.Tags.Contains(tag)))
            {
                if (matchIndex is not null)
                    throw new InvalidOperationException(
                        $"{operationName}: Tag '{tag}' 匹配了多个条目");
                matchIndex = i;
            }
        }
        if (matchIndex is null)
            throw new InvalidOperationException($"{operationName}: Tag '{tag}' 未匹配任何条目");
        return matchIndex.Value;
    }

    private static void RebuildBuildIdIndex(List<EntryRecord> records, Dictionary<string, int> buildIdIndex)
    {
        buildIdIndex.Clear();
        for (var i = 0; i < records.Count; i++)
            buildIdIndex[records[i].BuildId] = i;
    }
}
