using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;

namespace BimBatch2024;

internal sealed class DoorMovePlan
{
    internal Document Document;
    internal LevelHint Hint;
    internal ElementId Source;
    internal ElementId OriginalHost;
    internal ElementId Destination;
    internal ElementId Level;
    internal ElementId Symbol;
    internal XYZ OriginalPoint;
    internal XYZ Point;
    internal double Sill;
    internal string Summary;
    internal bool Ready => Destination != null;
}

internal static class DoorMove
{
    private const double Tolerance = 75.0 / 304.8;
    private static readonly HashSet<long> positionParameters = new HashSet<long>
    {
        (long)BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM,
        (long)BuiltInParameter.INSTANCE_HEAD_HEIGHT_PARAM,
        (long)BuiltInParameter.FAMILY_LEVEL_PARAM,
        (long)BuiltInParameter.INSTANCE_REFERENCE_LEVEL_PARAM,
        (long)BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM,
        (long)BuiltInParameter.ELEM_TYPE_PARAM,
        (long)BuiltInParameter.ELEM_FAMILY_AND_TYPE_PARAM,
        (long)BuiltInParameter.HOST_ID_PARAM
    };

    internal static DoorMovePlan Prepare(UIDocument ui, LevelHint hint, ElementId expectedDoor = null)
    {
        if (ui?.Document == null || ui.Document.IsReadOnly || ui.Document.IsFamilyDocument || ui.Document.IsLinked)
            return Message("请打开一个可编辑的 Revit 项目，并在视图中选中门。");
        var doc = ui.Document;
        var selection = ui.Selection.GetElementIds().Select(doc.GetElement).ToArray();
        var doors = selection.OfType<FamilyInstance>().Where(IsDoor).ToArray();
        if (doors.Length != 1 || (expectedDoor != null && doors[0].Id != expectedDoor))
            return Message("请在项目里选中一扇要移动的门，再发送指令。可以同时选中目标墙。");
        var door = doors[0];
        if (!(door.Host is Wall original) || !(door.Location is LocationPoint source) ||
            door.Symbol.Family.FamilyPlacementType != FamilyPlacementType.OneLevelBasedHosted)
            return Message("当前只支持定位点明确、墙宿主的普通门。");
        if (door.Pinned || door.GroupId != ElementId.InvalidElementId || door.SuperComponent != null ||
            door.DesignOption != null || original.IsStackedWallMember)
            return Message("选中的门受固定、模型组、设计选项或叠层墙约束，需要先在项目中处理该约束。");
        if (!(doc.GetElement(door.LevelId) is Level oldLevel))
            return Message("无法读取选中门的原始标高。");

        var levels = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>()
            .OrderBy(level => level.Elevation).ToList();
        var matched = DoorIntent.Match(hint, levels, level => level.Name, level => Meters(level.Elevation));
        if (matched.Count > 1)
            return Message("项目里有多个匹配的标高：" + Describe(matched) + "。请用其中一个名称再发一次。");
        if (matched.Count == 0)
            return Message("项目里找不到匹配的标高。" + (levels.Count == 0 ? "" : "可用标高：" + Describe(levels.Take(12)) + "。"));
        var target = matched[0];
        if (target.Id == oldLevel.Id)
            return Message($"这扇门已关联标高「{target.Name}」（{Meters(target.Elevation):0.###} m）。");

        var explicitWalls = selection.OfType<Wall>().Where(wall => wall.Id != original.Id).ToArray();
        if (explicitWalls.Length > 1) return Message("除门外最多同时选一面墙作为目标宿主。");
        var onlyWall = explicitWalls.FirstOrDefault();
        if (!(original.Location is LocationCurve sourceCurve))
            return Message("读不到原宿主墙的定位线。");
        var sourceDirection = Direction(sourceCurve.Curve);
        var sill = source.Point.Z - oldLevel.ProjectElevation;
        var height = door.get_Parameter(BuiltInParameter.DOOR_HEIGHT)?.AsDouble() ??
                     door.Symbol.get_Parameter(BuiltInParameter.DOOR_HEIGHT)?.AsDouble() ?? 0;
        if (height <= 0)
        {
            var doorBox = door.get_BoundingBox(null);
            height = doorBox == null ? 2100 / 304.8 : doorBox.Max.Z - doorBox.Min.Z;
        }

        var z = target.ProjectElevation + sill;
        var walls = onlyWall != null ? new[] { onlyWall } : new FilteredElementCollector(doc).OfClass(typeof(Wall))
            .Cast<Wall>().Where(w => w.LevelId == target.Id || w.Id == original.Id).ToArray();
        var candidates = new List<(Wall Wall, XYZ Point, double Distance)>();
        foreach (var wall in walls)
        {
            if (wall.WallType.Kind != WallKind.Basic || wall.IsStackedWallMember || wall.DesignOption != null ||
                !(wall.Location is LocationCurve location) || !(location.Curve is Line line) || !line.IsBound)
                continue;
            if (onlyWall == null && Math.Abs(sourceDirection.DotProduct(Direction(line))) < .985) continue;
            var probe = new XYZ(source.Point.X, source.Point.Y, line.GetEndPoint(0).Z);
            var snap = line.Project(probe);
            if (snap == null || !line.IsInside(snap.Parameter)) continue;
            var distance = snap.XYZPoint.DistanceTo(probe);
            var bounds = wall.get_BoundingBox(null);
            if (bounds == null || (onlyWall == null && distance > Tolerance) ||
                z < bounds.Min.Z - Tolerance || z + height > bounds.Max.Z + Tolerance) continue;
            var point = new XYZ(snap.XYZPoint.X, snap.XYZPoint.Y, z);
            var conflict = wall.FindInserts(true, false, true, false).Where(id => id != door.Id)
                .Select(doc.GetElement).OfType<FamilyInstance>().Any(instance =>
                    instance.Location is LocationPoint p &&
                    new XYZ(p.Point.X - point.X, p.Point.Y - point.Y, 0).GetLength() < Tolerance &&
                    Math.Abs(p.Point.Z - point.Z) < Math.Max(height, 1));
            if (!conflict) candidates.Add((wall, point, distance));
        }

        var onLevel = candidates.Where(value => value.Wall.LevelId == target.Id).ToList();
        if (onLevel.Count > 0 && onlyWall == null) candidates = onLevel;
        if (candidates.Count == 0)
            return Message($"目标标高已识别为「{target.Name}」（{Meters(target.Elevation):0.###} m）。" +
                "没有找到可容纳这扇门的对齐宿主墙。可在 Revit 同时选中门和目标墙后重试。");
        if (candidates.Count > 1)
            return Message($"已找到标高「{target.Name}」，但有 {candidates.Count} 面墙符合条件。请同时选中门和要用的那面墙后重试。");

        var choice = candidates[0];
        var displacement = choice.Distance * 304.8;
        return new DoorMovePlan
        {
            Document = doc, Hint = hint, Source = door.Id, OriginalHost = original.Id, Destination = choice.Wall.Id,
            Level = target.Id, Symbol = door.GetTypeId(), OriginalPoint = source.Point, Point = choice.Point, Sill = sill,
            Summary = $"门 {door.Id.Value} · {door.Symbol.Family.Name} / {door.Symbol.Name}\n" +
                $"「{oldLevel.Name}」→「{target.Name}」（{Meters(target.Elevation):0.###} m），宿主墙 {choice.Wall.Id.Value}。\n" +
                $"水平调整 {displacement:0.#} mm，保留相对标高偏移。同一宿主优先保留元素 ID。若需重建，插件会迁移支持的门标记，元素 ID 可能变化。"
        };
    }

    internal static string Apply(UIDocument ui, DoorMovePlan expected)
    {
        if (ui?.Document == null || !expected.Document.IsValidObject || !ui.Document.Equals(expected.Document))
            throw new InvalidOperationException("当前项目已切换，请重新发送指令。");
        var plan = Prepare(ui, expected.Hint, expected.Source);
        if (!plan.Ready || plan.Destination != expected.Destination || plan.Level != expected.Level ||
            plan.Symbol != expected.Symbol || plan.OriginalHost != expected.OriginalHost ||
            plan.OriginalPoint.DistanceTo(expected.OriginalPoint) > .001 || plan.Point.DistanceTo(expected.Point) > .001)
            throw new InvalidOperationException("选择、标高或宿主已经变化，请重新预检。\n" + plan.Summary);

        var doc = ui.Document;
        var old = (FamilyInstance)doc.GetElement(plan.Source);
        var host = (Wall)doc.GetElement(plan.Destination);
        var level = (Level)doc.GetElement(plan.Level);
        var symbol = old.Symbol;
        var facing = old.FacingOrientation;
        var hand = old.HandOrientation;
        var mirrored = old.Mirrored;
        var warnings = new List<string>();
        int migratedTags = 0, movedTagViews = 0;
        ElementId id;
        using (var txn = new Transaction(doc, "移动门到 " + level.Name))
        {
            if (txn.Start() != TransactionStatus.Started) throw new InvalidOperationException("Revit 未能启动事务。");
            txn.SetFailureHandlingOptions(txn.GetFailureHandlingOptions().SetClearAfterRollback(true)
                .SetFailuresPreprocessor(new Executor.Failures(warnings)));
            try
            {
                if (TryMoveInPlace(doc, plan))
                {
                    id = plan.Source;
                }
                else
                {
                    old = (FamilyInstance)doc.GetElement(plan.Source);
                    var dependencies = DoorDependencies.Inspect(doc, old, level.Id);
                    old = (FamilyInstance)doc.GetElement(plan.Source);
                    migratedTags = dependencies.TagCount;
                    movedTagViews = dependencies.RetargetedViews;
                    if (!symbol.IsActive) symbol.Activate();
                    var door = doc.Create.NewFamilyInstance(plan.Point, symbol, host, level, StructuralType.NonStructural);
                    if (door == null) throw new InvalidOperationException("Revit 未能在目标墙创建门。");
                    var sill = door.get_Parameter(BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM);
                    if (sill != null && !sill.IsReadOnly && Math.Abs(sill.AsDouble() - plan.Sill) > .001)
                        sill.Set(plan.Sill);
                    if (door.FacingOrientation.DotProduct(facing) < 0 && !door.flipFacing())
                        throw new InvalidOperationException("无法保留这扇门的朝向。");
                    if (door.HandOrientation.DotProduct(hand) < 0 && !door.flipHand())
                        throw new InvalidOperationException("无法保留这扇门的开启方向。");
                    if (door.Mirrored != mirrored) throw new InvalidOperationException("无法保留这扇门的镜像状态。");
                    CopyValues(old, door);
                    CopyEntities(old, door);
                    doc.Regenerate();
                    id = door.Id;
                    if (!Matches(door, plan))
                        throw new InvalidOperationException("Revit 返回的标高、宿主或插入位置与预检不一致。");
                    dependencies.Recreate(doc, door, host, plan.Point - plan.OriginalPoint);
                    dependencies.CheckAfterDeletion(doc, doc.Delete(old.Id));
                }
                if (txn.Commit() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Revit 没有提交移动。" + string.Join("；", warnings.Distinct().Take(3)));
            }
            catch
            {
                if (txn.GetStatus() == TransactionStatus.Started) txn.RollBack();
                throw;
            }
        }

        if ((id != plan.Source && doc.GetElement(plan.Source) != null) || !Matches(doc.GetElement(id) as FamilyInstance, plan))
            return "事务已提交，但读回校验未通过。请核对原门 " + plan.Source.Value + " 和新门 " + id.Value + "。";
        try { ui.Selection.SetElementIds(new[] { id }); } catch (Autodesk.Revit.Exceptions.InvalidOperationException) { }
        return $"门已移动到「{level.Name}」（{Meters(level.Elevation):0.###} m）。门 ID {id.Value}，宿主墙 ID {host.Id.Value}，已读回核对。" +
            (id == plan.Source ? " 原门 ID 保持不变。" : $" 已迁移 {migratedTags} 个门标记，其中 {movedTagViews} 个切换到目标层视图。") +
            (warnings.Count == 0 ? "" : "\nRevit 提示：" + string.Join("；", warnings.Distinct().Take(3)));
    }

    private static bool TryMoveInPlace(Document doc, DoorMovePlan plan)
    {
        if (plan.OriginalHost != plan.Destination) return false;
        using var attempt = new SubTransaction(doc);
        if (attempt.Start() != TransactionStatus.Started) return false;
        try
        {
            var door = (FamilyInstance)doc.GetElement(plan.Source);
            foreach (var id in new[] { BuiltInParameter.FAMILY_LEVEL_PARAM, BuiltInParameter.INSTANCE_REFERENCE_LEVEL_PARAM })
            {
                var parameter = door.get_Parameter(id);
                if (parameter != null && !parameter.IsReadOnly && parameter.StorageType == StorageType.ElementId)
                {
                    if (parameter.AsElementId() != plan.Level && parameter.Set(plan.Level)) break;
                }
            }
            doc.Regenerate();
            if (!(door.Location is LocationPoint location)) return false;
            var shift = plan.Point - location.Point;
            if (shift.GetLength() > .001) ElementTransformUtils.MoveElement(doc, door.Id, shift);
            doc.Regenerate();
            return Matches(door, plan) && attempt.Commit() == TransactionStatus.Committed;
        }
        catch (Autodesk.Revit.Exceptions.ArgumentException) { return false; }
        catch (Autodesk.Revit.Exceptions.InvalidOperationException) { return false; }
        finally
        {
            if (attempt.GetStatus() == TransactionStatus.Started && attempt.RollBack() != TransactionStatus.RolledBack)
                throw new InvalidOperationException("原位移动的试算未能回滚。");
        }
    }

    internal static void CopyEntities(Element source, Element destination)
    {
        foreach (var id in source.GetEntitySchemaGuids())
            destination.SetEntity(source.GetEntity(Autodesk.Revit.DB.ExtensibleStorage.Schema.Lookup(id)));
    }

    private static bool Matches(FamilyInstance door, DoorMovePlan plan) =>
        door?.Host?.Id == plan.Destination && door.LevelId == plan.Level &&
        door.GetTypeId() == plan.Symbol && door.Location is LocationPoint p && p.Point.DistanceTo(plan.Point) <= 5 / 304.8;

    internal static void CopyValues(Element source, Element destination)
    {
        var target = destination.Parameters.Cast<Parameter>().GroupBy(parameter => parameter.Id.Value)
            .ToDictionary(group => group.Key, group => group.First());
        foreach (Parameter parameter in source.Parameters)
        {
            if (!parameter.HasValue || parameter.IsReadOnly || positionParameters.Contains(parameter.Id.Value)) continue;
            if (!target.TryGetValue(parameter.Id.Value, out var next) || next.IsReadOnly || next.StorageType != parameter.StorageType) continue;
            bool set;
            switch (parameter.StorageType)
            {
                case StorageType.String: set = next.AsString() == parameter.AsString() || next.Set(parameter.AsString()); break;
                case StorageType.Integer: set = next.AsInteger() == parameter.AsInteger() || next.Set(parameter.AsInteger()); break;
                case StorageType.Double: set = Math.Abs(next.AsDouble() - parameter.AsDouble()) < 1e-9 || next.Set(parameter.AsDouble()); break;
                case StorageType.ElementId: set = next.AsElementId() == parameter.AsElementId() || next.Set(parameter.AsElementId()); break;
                default: continue;
            }
            if (!set) throw new InvalidOperationException("无法保留门的实例参数：" + parameter.Definition.Name);
        }
    }

    private static bool IsDoor(FamilyInstance item) => item.Category?.Id.Value == (long)BuiltInCategory.OST_Doors;
    private static XYZ Direction(Curve line)
    {
        var vector = line.GetEndPoint(1) - line.GetEndPoint(0);
        return new XYZ(vector.X, vector.Y, 0).Normalize();
    }
    private static double Meters(double feet) => feet * .3048;
    private static string Describe(IEnumerable<Level> levels) => string.Join("、", levels.Select(level =>
        $"「{level.Name}」({Meters(level.Elevation):0.###} m)"));
    private static DoorMovePlan Message(string text) => new DoorMovePlan { Summary = text };
}
