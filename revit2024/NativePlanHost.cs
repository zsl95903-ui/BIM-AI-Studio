using System;
using System.Collections.Generic;
using System.Linq;
using System.Web.Script.Serialization;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.DB.ExtensibleStorage;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;

namespace BimBatch2024;

internal sealed class NativePreview
{
    internal Document Document;
    internal string Title;
    internal NativePlan Plan;
    internal List<RowResult> Rows;
    internal bool Ready => Rows.All(row => row.Status != "blocked");
}

internal static class NativePlanHost
{
    private static readonly Guid LedgerId = new Guid("23653b86-fd91-46c2-bfb7-75f9c12dc2f2");

    internal static NativePreview Preview(Document doc, NativePlan plan)
    {
        NativeContract.Validate(plan);
        if (doc == null || doc.IsReadOnly || doc.IsFamilyDocument || doc.IsLinked)
            throw new InvalidOperationException("请打开一个可编辑的 Revit 项目。");
        var previous = FindLedger(doc, plan);
        var rows = new List<RowResult>();
        var rejected = new HashSet<string>();
        foreach (var step in plan.Steps)
        {
            try
            {
                if (previous != null)
                {
                    if (!previous.TryGetValue(step.Key, out var found) || doc.GetElement(new ElementId(found)) == null)
                        throw new InvalidOperationException("原执行结果有构件已删除。请核对项目后使用新计划编号。");
                    rows.Add(Row(step, "existing", "计划此前已提交", found));
                    continue;
                }
                if (new[] { step.LevelRef, step.TopLevelRef, step.ViewRef, step.HostRef, step.ElementRef }.Any(key => key != null && rejected.Contains(key)))
                    throw new InvalidOperationException("依赖步骤未通过预检。");
                CheckExisting(doc, step);
                rows.Add(Row(step, "ready", step.Op));
            }
            catch (Exception ex) { rejected.Add(step.Key); rows.Add(Row(step, "blocked", ex.Message)); }
        }
        return new NativePreview { Document = doc, Title = doc.Title, Plan = plan, Rows = rows };
    }

    internal static BatchResult Apply(Document doc, NativePreview approved)
    {
        if (doc == null || !approved.Document.IsValidObject || !approved.Document.Equals(doc))
            throw new InvalidOperationException("活动项目已切换。请重新预检。");
        var preview = Preview(doc, approved.Plan);
        var output = new BatchResult { Rows = preview.Rows };
        if (!preview.Ready) return output;
        if (preview.Rows.All(row => row.Status == "existing"))
        { output.Committed = true; return output; }
        var ids = new Dictionary<string, long>(StringComparer.Ordinal);
        var statuses = new Dictionary<string, string>(StringComparer.Ordinal);
        using var tx = new Transaction(doc, "BIM 建模计划 · " + preview.Plan.PlanId);
        if (tx.Start() != TransactionStatus.Started) throw new InvalidOperationException("无法开始 Revit 事务。");
        tx.SetFailureHandlingOptions(tx.GetFailureHandlingOptions().SetClearAfterRollback(true)
            .SetFailuresPreprocessor(new Executor.Failures(output.Warnings)));
        NativeStep current = null;
        try
        {
            foreach (var step in preview.Plan.Steps)
            {
                current = step;
                var element = Run(doc, step, ids, out var disposition);
                if (element == null || !element.IsValidObject) throw new InvalidOperationException("Revit 未返回有效构件。");
                ids.Add(step.Key, element.Id.Value);
                statuses.Add(step.Key, disposition);
            }
            current = null;
            var schema = Schema.Lookup(LedgerId) ?? DefineSchema();
            var ledger = DataStorage.Create(doc);
            var entity = new Entity(schema);
            entity.Set("PlanId", preview.Plan.PlanId);
            entity.Set("Fingerprint", NativeContract.Fingerprint(preview.Plan));
            entity.Set("Result", new JavaScriptSerializer().Serialize(ids));
            ledger.SetEntity(entity);
            if (tx.Commit() != TransactionStatus.Committed)
                throw new InvalidOperationException("Revit 没有提交事务。");
            output.Committed = true;
        }
        catch (Exception ex)
        {
            if (tx.GetStatus() == TransactionStatus.Started) tx.RollBack();
            output.Rows = preview.Plan.Steps.Select(step => Row(step, "rolled_back",
                current == null || step == current ? ex.Message : "批次未提交")).ToList();
            return output;
        }
        output.Rows = preview.Plan.Steps.Select(step =>
        {
            var id = ids[step.Key];
            return doc.GetElement(new ElementId(id)) != null
                ? Row(step, statuses[step.Key], step.Op + " · 已读回", id)
                : Row(step, "readback_failed", "事务已提交但构件 ID 无法读回", id);
        }).ToList();
        return output;
    }

    private static void CheckExisting(Document doc, NativeStep step)
    {
        if (step.LevelId.HasValue) Require<Level>(doc, step.LevelId.Value);
        if (step.TopLevelId.HasValue) Require<Level>(doc, step.TopLevelId.Value);
        if (step.HostId.HasValue) Require<Wall>(doc, step.HostId.Value);
        if (step.ViewId.HasValue) DrawingView(Require<View>(doc, step.ViewId.Value));
        if (step.ElementId.HasValue)
        {
            var target = Require<Element>(doc, step.ElementId.Value);
            if (step.Op == "set_parameter_values") StringParameter(target, step.Parameter);
            if (step.Op == "move_element") MovePoint(target);
        }
        if (step.TypeId.HasValue)
        {
            var id = step.TypeId.Value;
            switch (step.Op)
            {
                case "create_straight_wall":
                    if (Require<WallType>(doc, id).Kind != WallKind.Basic) throw new InvalidOperationException("当前直墙步骤需要基本墙类型。");
                    break;
                case "create_floor_by_profile": Require<FloorType>(doc, id); break;
                case "create_floor_plan":
                    if (Require<ViewFamilyType>(doc, id).ViewFamily != ViewFamily.FloorPlan) throw new InvalidOperationException("需要楼层平面图类型。");
                    break;
                case "create_3d_view":
                    if (Require<ViewFamilyType>(doc, id).ViewFamily != ViewFamily.ThreeDimensional) throw new InvalidOperationException("需要三维视图类型。");
                    break;
                case "create_text_note": Require<TextNoteType>(doc, id); break;
                case "create_door": CheckSymbol(Require<FamilySymbol>(doc, id), BuiltInCategory.OST_Doors, FamilyPlacementType.OneLevelBasedHosted); break;
                case "create_window": CheckSymbol(Require<FamilySymbol>(doc, id), BuiltInCategory.OST_Windows, FamilyPlacementType.OneLevelBasedHosted); break;
                case "create_family_instance": CheckSymbol(Require<FamilySymbol>(doc, id), null, FamilyPlacementType.OneLevelBased); break;
                case "create_beam": CheckSymbol(Require<FamilySymbol>(doc, id), BuiltInCategory.OST_StructuralFraming, FamilyPlacementType.CurveDrivenStructural); break;
                case "create_structural_column": CheckSymbol(Require<FamilySymbol>(doc, id), BuiltInCategory.OST_StructuralColumns, FamilyPlacementType.TwoLevelsBased); break;
                case "create_pipe": Require<PipeType>(doc, id); Require<PipingSystemType>(doc, step.SystemTypeId.Value); break;
                case "create_duct": Require<DuctType>(doc, id); Require<MechanicalSystemType>(doc, step.SystemTypeId.Value); break;
                case "create_sheet":
                    if (Require<FamilySymbol>(doc, id).Category?.Id.Value != (long)BuiltInCategory.OST_TitleBlocks)
                        throw new InvalidOperationException("图纸类型必须是标题栏族类型。");
                    break;
            }
        }
        if (step.Op == "create_floor_by_profile") FloorLoop(step.Points);
        if (step.Op == "create_level")
        {
            var level = NamedLevel(doc, step.Name);
            if (level != null && Math.Abs(level.Elevation * .3048 - step.ElevationM.Value) > .001)
                throw new InvalidOperationException("同名标高的高度不同。请更换名称或先确认模型现状。");
        }
        if (step.Op == "create_grid" && new FilteredElementCollector(doc).OfClass(typeof(Grid)).Cast<Grid>()
            .Any(grid => string.Equals(grid.Name, step.Name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("项目中已有同名轴网。");
    }

    private static Element Run(Document doc, NativeStep step, Dictionary<string, long> ids, out string status)
    {
        status = "created";
        Level Level() => Resolve<Level>(doc, step.LevelId, step.LevelRef, ids);
        View View() => DrawingView(Resolve<View>(doc, step.ViewId, step.ViewRef, ids));
        FamilySymbol Symbol()
        {
            var symbol = Require<FamilySymbol>(doc, step.TypeId.Value);
            if (!symbol.IsActive) symbol.Activate();
            return symbol;
        }
        Element Target() => Resolve<Element>(doc, step.ElementId, step.ElementRef, ids);
        switch (step.Op)
        {
            case "create_level":
                var exists = NamedLevel(doc, step.Name);
                if (exists != null)
                {
                    if (Math.Abs(exists.Elevation * .3048 - step.ElevationM.Value) > .001)
                        throw new InvalidOperationException("同名标高的高度不同。");
                    status = "existing";
                    return exists;
                }
                var created = Autodesk.Revit.DB.Level.Create(doc, step.ElevationM.Value / .3048);
                created.Name = step.Name;
                return created;
            case "create_grid":
                var grid = Grid.Create(doc, Line.CreateBound(Point(step.Points[0]), Point(step.Points[1])));
                grid.Name = step.Name;
                return grid;
            case "create_straight_wall":
                var baseLevel = Level();
                return Wall.Create(doc, Line.CreateBound(Point(step.Points[0], baseLevel.ProjectElevation),
                    Point(step.Points[1], baseLevel.ProjectElevation)), new ElementId(step.TypeId.Value), baseLevel.Id,
                    Feet(step.HeightMm.Value), Feet(step.OffsetMm ?? 0), false, false);
            case "create_floor_by_profile":
                var floor = Floor.Create(doc, new List<CurveLoop> { FloorLoop(step.Points) }, new ElementId(step.TypeId.Value), Level().Id);
                if (step.OffsetMm.GetValueOrDefault() != 0 &&
                    !floor.get_Parameter(BuiltInParameter.FLOOR_HEIGHTABOVELEVEL_PARAM).Set(Feet(step.OffsetMm.Value)))
                    throw new InvalidOperationException("无法设置楼板偏移。");
                return floor;
            case "create_room":
                doc.Regenerate();
                var location = step.Points[0];
                var room = doc.Create.NewRoom(Level(), new UV(Feet(location[0]), Feet(location[1])));
                if (room == null) throw new InvalidOperationException("Revit 未能创建房间。");
                room.Name = step.Name;
                room.Number = step.Number;
                doc.Regenerate();
                if (room.Area <= 0) throw new InvalidOperationException("房间没有封闭边界。");
                return room;
            case "create_floor_plan":
                var plan = Autodesk.Revit.DB.ViewPlan.Create(doc, new ElementId(step.TypeId.Value), Level().Id);
                plan.Name = step.Name;
                return plan;
            case "create_3d_view":
                var view3d = View3D.CreateIsometric(doc, new ElementId(step.TypeId.Value));
                view3d.Name = step.Name;
                return view3d;
            case "create_detail_line":
                var view = View();
                return doc.Create.NewDetailCurve(view, Line.CreateBound(ViewPoint(view, step.Points[0]), ViewPoint(view, step.Points[1])));
            case "create_text_note":
                var textView = View();
                return TextNote.Create(doc, textView.Id, ViewPoint(textView, step.Points[0]), step.Text, new ElementId(step.TypeId.Value));
            case "create_door":
            case "create_window":
                var host = Resolve<Wall>(doc, step.HostId, step.HostRef, ids);
                var hostLevel = Level();
                if (host.LevelId != hostLevel.Id) throw new InvalidOperationException("墙宿主的基准标高与步骤标高不一致。");
                var position = Point(step.Points[0], hostLevel.ProjectElevation + Feet(step.OffsetMm ?? 0));
                var curve = (host.Location as LocationCurve)?.Curve;
                var projected = curve?.Project(new XYZ(position.X, position.Y, curve.GetEndPoint(0).Z));
                if (projected == null || !curve.IsInside(projected.Parameter) ||
                    new XYZ(projected.XYZPoint.X - position.X, projected.XYZPoint.Y - position.Y, 0).GetLength() > Feet(50))
                    throw new InvalidOperationException("门窗插点必须在宿主墙定位线 50 mm 内。");
                var opening = doc.Create.NewFamilyInstance(new XYZ(projected.XYZPoint.X, projected.XYZPoint.Y, position.Z),
                    Symbol(), host, hostLevel, StructuralType.NonStructural);
                if (opening == null || opening.Host?.Id != host.Id || opening.LevelId != hostLevel.Id)
                    throw new InvalidOperationException("门窗宿主或标高读回不符。");
                if (step.OffsetMm.HasValue) SetLength(opening, BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM, step.OffsetMm.Value);
                return opening;
            case "create_family_instance":
                var familyLevel = Level();
                return doc.Create.NewFamilyInstance(Point(step.Points[0], familyLevel.ProjectElevation + Feet(step.OffsetMm ?? 0)),
                    Symbol(), familyLevel, StructuralType.NonStructural);
            case "create_beam":
                var beamLevel = Level();
                return doc.Create.NewFamilyInstance(Line.CreateBound(Point(step.Points[0], beamLevel.ProjectElevation),
                    Point(step.Points[1], beamLevel.ProjectElevation)), Symbol(), beamLevel, StructuralType.Beam);
            case "create_structural_column":
                var columnLevel = Level();
                var top = Resolve<Level>(doc, step.TopLevelId, step.TopLevelRef, ids);
                if (top.ProjectElevation <= columnLevel.ProjectElevation)
                    throw new InvalidOperationException("柱顶标高必须高于柱底。");
                var column = doc.Create.NewFamilyInstance(Point(step.Points[0], columnLevel.ProjectElevation),
                    Symbol(), columnLevel, StructuralType.Column);
                var topParameter = column?.get_Parameter(BuiltInParameter.FAMILY_TOP_LEVEL_PARAM);
                if (topParameter == null || (topParameter.AsElementId() != top.Id && !topParameter.Set(top.Id)))
                    throw new InvalidOperationException("无法写入柱顶标高。");
                return column;
            case "create_pipe":
            case "create_duct":
                var mepLevel = Level();
                var start = Point(step.Points[0], mepLevel.ProjectElevation);
                var end = Point(step.Points[1], mepLevel.ProjectElevation);
                var system = new ElementId(step.SystemTypeId.Value);
                var curveType = new ElementId(step.TypeId.Value);
                MEPCurve mep;
                if (step.Op == "create_pipe")
                    mep = Pipe.Create(doc, system, curveType, mepLevel.Id, start, end);
                else
                    mep = Duct.Create(doc, system, curveType, mepLevel.Id, start, end);
                if (step.DiameterMm.HasValue) SetLength(mep, step.Op == "create_pipe" ?
                    BuiltInParameter.RBS_PIPE_DIAMETER_PARAM : BuiltInParameter.RBS_CURVE_DIAMETER_PARAM, step.DiameterMm.Value);
                if (step.WidthMm.HasValue) SetLength(mep, BuiltInParameter.RBS_CURVE_WIDTH_PARAM, step.WidthMm.Value);
                if (step.HeightMm.HasValue) SetLength(mep, BuiltInParameter.RBS_CURVE_HEIGHT_PARAM, step.HeightMm.Value);
                return mep;
            case "create_sheet":
                var sheet = ViewSheet.Create(doc, step.TypeId.HasValue ? new ElementId(step.TypeId.Value) : ElementId.InvalidElementId);
                sheet.SheetNumber = step.Number;
                sheet.Name = step.Name;
                return sheet;
            case "move_element":
                status = "updated";
                var target = Target();
                var origin = MovePoint(target);
                var delta = Point(step.Points[0]);
                ElementTransformUtils.MoveElement(doc, target.Id, delta);
                doc.Regenerate();
                if (MovePoint(target).DistanceTo(origin + delta) > Feet(2))
                    throw new InvalidOperationException("约束令实际位移偏离输入，已回滚。");
                return target;
            case "set_parameter_values":
                status = "updated";
                var element = Target();
                var parameter = StringParameter(element, step.Parameter);
                if (parameter.AsString() != step.Value && !parameter.Set(step.Value))
                    throw new InvalidOperationException("Revit 未能更新文本参数。");
                return element;
            default: throw new InvalidOperationException("不支持该步骤。");
        }
    }

    private static void SetLength(Element element, BuiltInParameter key, double value)
    {
        var parameter = element.get_Parameter(key);
        if (parameter == null || (Math.Abs(parameter.AsDouble() - Feet(value)) > 1e-7 && !parameter.Set(Feet(value))))
            throw new InvalidOperationException("管线尺寸与类型不兼容。");
    }

    private static Level NamedLevel(Document doc, string name) => new FilteredElementCollector(doc).OfClass(typeof(Level))
        .Cast<Level>().SingleOrDefault(level => string.Equals(level.Name, name, StringComparison.OrdinalIgnoreCase));
    private static T Require<T>(Document doc, long id) where T : Element =>
        doc.GetElement(new ElementId(id)) as T ?? throw new InvalidOperationException($"ID {id} 不存在，或类型不是 {typeof(T).Name}。");
    private static T Resolve<T>(Document doc, long? id, string key, Dictionary<string, long> ids) where T : Element =>
        Require<T>(doc, id ?? ids[key]);

    private static CurveLoop FloorLoop(double[][] points)
    {
        var vertices = points.Select(point => Point(point)).ToList();
        if (vertices[0].DistanceTo(vertices[vertices.Count - 1]) < 1e-7) vertices.RemoveAt(vertices.Count - 1);
        if (vertices.Count < 3) throw new InvalidOperationException("楼板轮廓至少需要三个不同顶点。");
        var loop = new CurveLoop();
        for (var i = 0; i < vertices.Count; i++) loop.Append(Line.CreateBound(vertices[i], vertices[(i + 1) % vertices.Count]));
        if (!BoundaryValidation.IsValidHorizontalBoundary(new List<CurveLoop> { loop }))
            throw new InvalidOperationException("轮廓需要在同一水平面闭合，且不能自交。");
        return loop;
    }

    private static XYZ Point(double[] point, double z = 0) =>
        new XYZ(Feet(point[0]), Feet(point[1]), z + (point.Length == 3 ? Feet(point[2]) : 0));
    private static double Feet(double mm) => mm / 304.8;
    private static XYZ ViewPoint(View view, double[] point)
    {
        var origin = view is ViewPlan plan
            ? new XYZ(0, 0, plan.GenLevel?.ProjectElevation ?? 0) : view.Origin;
        return origin + view.RightDirection * Feet(point[0]) + view.UpDirection * Feet(point[1]);
    }

    private static View DrawingView(View view)
    {
        if (view.IsTemplate || !new[] { ViewType.FloorPlan, ViewType.CeilingPlan, ViewType.EngineeringPlan,
            ViewType.Detail, ViewType.DraftingView, ViewType.Section, ViewType.Elevation }.Contains(view.ViewType))
            throw new InvalidOperationException("该视图不能用于此二维注释。");
        return view;
    }

    private static void CheckSymbol(FamilySymbol symbol, BuiltInCategory? category, FamilyPlacementType placement)
    {
        if ((category.HasValue && symbol.Category?.Id.Value != (long)category.Value) || symbol.Family.FamilyPlacementType != placement)
            throw new InvalidOperationException("族类别或放置方式不匹配。");
    }

    private static XYZ MovePoint(Element element)
    {
        if (element.Pinned || element.GroupId != ElementId.InvalidElementId ||
            element is Level || element is Grid || element is MEPCurve ||
            element is FamilyInstance hosted && hosted.Host != null || element is Wall wall && wall.FindInserts(true, true, true, true).Count > 0)
            throw new InvalidOperationException("固定、组内、基准、管线及有宿主依赖的构件需要专用修改流程。");
        if (element.Location is LocationPoint point) return point.Point;
        if (element.Location is LocationCurve curve && curve.Curve.IsBound) return curve.Curve.GetEndPoint(0);
        throw new InvalidOperationException("没有可验证的位置。");
    }

    private static Parameter StringParameter(Element element, string name)
    {
        var matches = element.GetParameters(name);
        if (matches.Count != 1 || matches[0].IsReadOnly || matches[0].StorageType != StorageType.String)
            throw new InvalidOperationException("需要唯一、可写的字符串实例参数：" + name);
        return matches[0];
    }

    private static Schema DefineSchema()
    {
        var builder = new SchemaBuilder(LedgerId);
        builder.SetSchemaName("BimBatch2024NativePlan");
        builder.SetReadAccessLevel(AccessLevel.Public);
        builder.SetWriteAccessLevel(AccessLevel.Public);
        foreach (var key in new[] { "PlanId", "Fingerprint", "Result" }) builder.AddSimpleField(key, typeof(string));
        return builder.Finish();
    }

    private static Dictionary<string, long> FindLedger(Document doc, NativePlan plan)
    {
        var schema = Schema.Lookup(LedgerId);
        if (schema == null) return null;
        var entities = new FilteredElementCollector(doc).OfClass(typeof(DataStorage)).WherePasses(new ExtensibleStorageFilter(LedgerId))
            .Select(element => element.GetEntity(schema)).Where(entity => entity.Get<string>("PlanId") == plan.PlanId).Take(2).ToList();
        if (entities.Count == 0) return null;
        if (entities.Count != 1 || entities[0].Get<string>("Fingerprint") != NativeContract.Fingerprint(plan))
            throw new InvalidOperationException("同一计划编号已关联不同内容，请使用新计划编号。");
        return new JavaScriptSerializer().Deserialize<Dictionary<string, long>>(entities[0].Get<string>("Result"));
    }

    private static RowResult Row(NativeStep step, string status, string message, long id = 0) =>
        new RowResult { Key = step.Key, Status = status, Message = message, ElementId = id };
}
