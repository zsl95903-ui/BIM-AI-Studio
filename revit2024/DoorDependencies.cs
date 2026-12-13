using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace BimBatch2024;

internal sealed class DoorDependencies
{
    private readonly List<TagState> annotations = new List<TagState>();
    private readonly List<ElementId> openingIds = new List<ElementId>();
    private readonly List<FamilyInstance> parts = new List<FamilyInstance>();
    internal HashSet<ElementId> ExpectedRemoval { get; } = new HashSet<ElementId>();
    internal int TagCount => annotations.Count;
    internal int RetargetedViews => annotations.Count(item => item.ChangeView);

    internal static DoorDependencies Inspect(Document doc, FamilyInstance door, ElementId destinationLevel)
    {
        var result = new DoorDependencies();
        var doorId = door.Id;
        var removed = ProbeDeletion(doc, doorId);
        door = doc.GetElement(doorId) as FamilyInstance ?? throw new InvalidOperationException("回滚依赖检查后无法读回原门。");
        var found = new FilteredElementCollector(doc).OfClass(typeof(IndependentTag)).Cast<IndependentTag>()
            .Where(tag => tag.GetTaggedLocalElementIds().Contains(door.Id)).ToDictionary(tag => tag.Id);
        var ownedOpenings = new HashSet<ElementId>(door.GetDependentElements(new ElementClassFilter(typeof(Opening))));
        var directParts = new HashSet<ElementId>(door.GetSubComponentIds());
        var blocked = new List<string>();
        foreach (var dimension in new FilteredElementCollector(doc).OfClass(typeof(Dimension)).Cast<Dimension>())
            if (dimension.AreReferencesAvailable && dimension.References?.Cast<Reference>().Any(reference => reference.ElementId == door.Id) == true)
                blocked.Add(Describe(dimension, dimension.Id));
        result.ExpectedRemoval.Add(door.Id);
        foreach (var id in removed.Where(id => id != door.Id))
        {
            var item = doc.GetElement(id);
            if (found.ContainsKey(id))
            {
                result.ExpectedRemoval.Add(id);
                continue;
            }
            if (item is Opening opening && ownedOpenings.Contains(id) && opening.Host?.Id == door.Host?.Id)
            {
                result.openingIds.Add(id);
                result.ExpectedRemoval.Add(id);
                continue;
            }
            if (item is FamilyInstance part && directParts.Contains(id) && part.SuperComponent?.Id == door.Id)
            {
                result.parts.Add(part);
                result.ExpectedRemoval.Add(id);
                continue;
            }
            blocked.Add(Describe(item, id));
        }
        foreach (var tag in found.Values)
        {
            try { result.annotations.Add(TagState.Capture(doc, tag, door.Id, destinationLevel)); }
            catch (InvalidOperationException ex) { blocked.Add(Describe(tag, tag.Id) + "（" + ex.Message + "）"); }
        }
        if (blocked.Count != 0)
            throw new InvalidOperationException("更换宿主会影响以下尚不能自动迁移的对象，未提交：" +
                "\n" + string.Join("\n", blocked.Distinct().Take(12)) +
                (blocked.Count > 12 ? $"\n另有 {blocked.Count - 12} 项。" : ""));
        return result;
    }

    internal void Recreate(Document doc, FamilyInstance door, Wall host, XYZ offset)
    {
        if (openingIds.Count > 0)
        {
            var replacements = door.GetDependentElements(new ElementClassFilter(typeof(Opening)))
                .Select(doc.GetElement).OfType<Opening>().Count(opening => opening.Host?.Id == host.Id);
            if (replacements != openingIds.Count)
                throw new InvalidOperationException("目标门没有生成等量的宿主门洞，已回滚。原门洞 ID：" +
                    string.Join("、", openingIds.Select(id => id.Value)));
        }
        if (parts.Count > 0)
        {
            var next = door.GetSubComponentIds().Select(doc.GetElement).OfType<FamilyInstance>().ToLookup(part => part.GetTypeId());
            var previous = parts.ToLookup(part => part.GetTypeId());
            foreach (var group in previous)
            {
                var replacement = next[group.Key].ToArray();
                if (group.Count() != 1 || replacement.Length != 1)
                    throw new InvalidOperationException("无法确认嵌套构件的一对一对应，已回滚。原构件 ID：" +
                        string.Join("、", group.Select(part => part.Id.Value)));
                DoorMove.CopyValues(group.Single(), replacement[0]);
                DoorMove.CopyEntities(group.Single(), replacement[0]);
            }
        }
        foreach (var tag in annotations) tag.Recreate(doc, door, offset);
    }

    internal void CheckAfterDeletion(Document doc, ICollection<ElementId> removed)
    {
        if (removed.Any(id => !ExpectedRemoval.Contains(id)))
            throw new InvalidOperationException("提交前发现未在预检中出现的受影响对象，操作已回滚。ID：" +
                string.Join("、", removed.Where(id => !ExpectedRemoval.Contains(id)).Select(id => id.Value)));
        foreach (var annotation in annotations)
        {
            if (doc.GetElement(annotation.Id) == null) continue;
            var removedTag = doc.Delete(annotation.Id);
            if (removedTag.Count != 1 || !removedTag.Contains(annotation.Id))
                throw new InvalidOperationException("清理已迁移门标记会影响额外对象，操作已回滚。标记 ID：" + annotation.Id.Value);
        }
    }

    private static ElementId[] ProbeDeletion(Document doc, ElementId door)
    {
        using var probe = new SubTransaction(doc);
        if (probe.Start() != TransactionStatus.Started) throw new InvalidOperationException("无法检查原门的依赖。");
        try { return doc.Delete(door).ToArray(); }
        finally
        {
            if (probe.GetStatus() == TransactionStatus.Started && probe.RollBack() != TransactionStatus.RolledBack)
                throw new InvalidOperationException("依赖检查未能回滚。");
        }
    }

    internal static string Describe(Element element, ElementId id)
    {
        var category = element?.Category?.Name;
        var type = element?.GetType().Name;
        var view = element is IndependentTag || element is Dimension
            ? element.Document.GetElement(element.OwnerViewId)?.Name : null;
        return $"{category ?? type ?? "Revit 内部对象"} {id.Value}" +
            (type == null || type == category ? "" : $" · {type}") +
            (string.IsNullOrEmpty(view) ? "" : $" · 视图「{view}」");
    }

    private sealed class TagState
    {
        internal ElementId Id;
        internal ElementId Style;
        internal ElementId View;
        internal IndependentTag Original;
        internal bool ChangeView;
        internal bool Leader;
        internal TagOrientation Orientation;
        internal LeaderEndCondition EndCondition;
        internal XYZ Head;
        internal XYZ Elbow;
        internal XYZ End;

        internal static TagState Capture(Document doc, IndependentTag tag, ElementId oldDoor, ElementId targetLevel)
        {
            var reference = tag.GetTaggedReferences();
            if (tag.IsOrphaned || tag.IsMaterialTag || tag.MultiLeader || tag.Pinned ||
                tag.GroupId != ElementId.InvalidElementId || reference.Count != 1 || reference[0].ElementId != oldDoor ||
                reference[0].ElementReferenceType != ElementReferenceType.REFERENCE_TYPE_NONE)
                throw new InvalidOperationException("仅支持普通单门标记");
            var view = doc.GetElement(tag.OwnerViewId) as View;
            if (view == null || view.IsTemplate) throw new InvalidOperationException("无法找到标记视图");
            var destination = view;
            if (view is ViewPlan plan && plan.GenLevel != null && plan.GenLevel.Id != targetLevel)
            {
                var candidates = new FilteredElementCollector(doc).OfClass(typeof(ViewPlan)).Cast<ViewPlan>()
                    .Where(item => !item.IsTemplate && item.GetPrimaryViewId() == ElementId.InvalidElementId && item.GenLevel?.Id == targetLevel &&
                        item.ViewType == plan.ViewType && item.GetTypeId() == plan.GetTypeId()).ToList();
                if (candidates.Count != 1)
                    throw new InvalidOperationException("目标楼层同类平面视图数量为 " + candidates.Count + "，无法选定标记视图");
                destination = candidates[0];
            }
            var leader = tag.HasLeader;
            var condition = leader ? tag.LeaderEndCondition : LeaderEndCondition.Attached;
            return new TagState
            {
                Id = tag.Id, Style = tag.GetTypeId(), View = destination.Id, Original = tag, ChangeView = destination.Id != view.Id,
                Orientation = tag.TagOrientation, Leader = leader, EndCondition = condition, Head = tag.TagHeadPosition,
                Elbow = leader && tag.HasLeaderElbow(reference[0]) ? tag.GetLeaderElbow(reference[0]) : null,
                End = leader && condition == LeaderEndCondition.Free ? tag.GetLeaderEnd(reference[0]) : null
            };
        }

        internal void Recreate(Document doc, FamilyInstance door, XYZ offset)
        {
            try
            {
                var reference = new Reference(door);
                var tag = IndependentTag.Create(doc, Style, View, reference, Leader, Orientation, Head + offset);
                if (tag == null) throw new InvalidOperationException("Revit 未返回标记");
                if (Leader)
                {
                    tag.LeaderEndCondition = EndCondition;
                    if (Elbow != null) tag.SetLeaderElbow(reference, Elbow + offset);
                    if (End != null) tag.SetLeaderEnd(reference, End + offset);
                }
                tag.TagHeadPosition = Head + offset;
                DoorMove.CopyValues(Original, tag);
                DoorMove.CopyEntities(Original, tag);
                doc.Regenerate();
                if (tag.IsOrphaned || tag.OwnerViewId != View || !tag.GetTaggedLocalElementIds().Contains(door.Id))
                    throw new InvalidOperationException("写入后标记未关联新门");
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("未能迁移标记 " + Id.Value + " 到视图 " + View.Value + "，已回滚：" + ex.Message, ex);
            }
        }
    }
}
