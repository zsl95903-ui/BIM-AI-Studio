using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;

namespace BimBatch2024;

public sealed class NativeQuery
{
    public string Tool { get; set; }
    public string Match { get; set; }
    public long? ElementId { get; set; }
    public int? Limit { get; set; }
}

internal static class NativeQueries
{
    internal static object Run(Document doc, NativeQuery request)
    {
        if (request == null || !NativeContract.Queries.Contains(request.Tool))
            throw new BridgeCallException("unknown_tool", "工具不在 Revit 2024 原生查询目录。");
        var limit = request.Limit ?? 80;
        if (limit < 1 || limit > 200 || request.Match?.Length > 200)
            throw new ArgumentException("limit 范围 1–200，match 最长 200 字符。");
        FilteredElementCollector Collect(Type type) => new FilteredElementCollector(doc).OfClass(type);
        bool Names(params string[] fields) => string.IsNullOrWhiteSpace(request.Match)
            || fields.Any(value => value?.IndexOf(request.Match.Trim(), StringComparison.OrdinalIgnoreCase) >= 0);
        switch (request.Tool)
        {
            case "get_all_grids":
                return Page(Collect(typeof(Grid)).Cast<Grid>().Where(grid => Names(grid.Name)).OrderBy(grid => grid.Name)
                    .Select(grid => new { id = grid.Id.Value, grid.Name, curveMm = CurveData(grid.Curve) }), limit);
            case "get_all_views":
                return Page(Collect(typeof(View)).Cast<View>().Where(view => !view.IsTemplate && UserView(view.ViewType)
                        && Names(view.Name, view.ViewType.ToString())).OrderBy(view => view.Name)
                    .Select(view => new { id = view.Id.Value, view.Name, viewType = view.ViewType.ToString(),
                        levelId = (view as ViewPlan)?.GenLevel?.Id.Value }), limit);
            case "get_all_rooms":
                return Page(new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_Rooms).WhereElementIsNotElementType().OfType<Room>()
                    .Where(room => Names(room.Name, room.Number)).OrderBy(room => room.Number)
                    .Select(room => new { id = room.Id.Value, room.Name, room.Number, levelId = room.LevelId.Value,
                        areaM2 = room.Area * .09290304, enclosed = room.Area > 0 }), limit);
            case "get_wall_types":
                return Page(Collect(typeof(WallType)).Cast<WallType>().Where(type => Names(type.Name))
                    .Select(type => new { id = type.Id.Value, type.Name, kind = type.Kind.ToString(), widthMm = type.Width * 304.8 }), limit);
            case "get_floor_types":
                return Page(Collect(typeof(FloorType)).Cast<FloorType>().Where(type => Names(type.Name))
                    .Select(type => new { id = type.Id.Value, type.Name, type.IsFoundationSlab }), limit);
            case "get_family_types":
                return Page(Collect(typeof(FamilySymbol)).Cast<FamilySymbol>()
                    .Where(type => Names(type.Name, type.FamilyName, type.Category?.Name))
                    .Select(type => new { id = type.Id.Value, type.Name, family = type.FamilyName, category = type.Category?.Name,
                        placement = type.Family.FamilyPlacementType.ToString() }), limit);
            case "get_view_types":
                return Page(Collect(typeof(ViewFamilyType)).Cast<ViewFamilyType>().Where(type => Names(type.Name, type.ViewFamily.ToString()))
                    .Select(type => new { id = type.Id.Value, type.Name, viewFamily = type.ViewFamily.ToString() }), limit);
            case "get_text_types":
                return Page(Collect(typeof(TextNoteType)).Cast<TextNoteType>().Where(type => Names(type.Name))
                    .Select(type => new { id = type.Id.Value, type.Name }), limit);
            case "get_mep_types":
                return Page(new[] { typeof(PipeType), typeof(DuctType), typeof(PipingSystemType), typeof(MechanicalSystemType) }
                    .SelectMany(type => Collect(type).OfType<ElementType>()).Where(type => Names(type.Name, type.GetType().Name))
                    .Select(type => new { id = type.Id.Value, type.Name, kind = type.GetType().Name }), limit);
            case "get_project_units":
                var units = doc.GetUnits();
                return new { lengthUnit = units.GetFormatOptions(SpecTypeId.Length).GetUnitTypeId().TypeId,
                    areaUnit = units.GetFormatOptions(SpecTypeId.Area).GetUnitTypeId().TypeId,
                    volumeUnit = units.GetFormatOptions(SpecTypeId.Volume).GetUnitTypeId().TypeId, planLengthInput = "mm", levelElevationInput = "m" };
            case "get_room_boundaries":
                var room = One(doc, request) as Room ?? throw new ArgumentException("元素必须是房间。");
                using (var options = new SpatialElementBoundaryOptions())
                {
                    var boundaries = room.GetBoundarySegments(options);
                    return new { id = room.Id.Value, enclosed = room.Area > 0, areaM2 = room.Area * .09290304,
                        loopCount = boundaries?.Count ?? 0,
                        loops = boundaries?.Take(20).Select(loop => new { segmentCount = loop.Count, truncated = loop.Count > limit,
                            segments = loop.Take(limit).Select(segment => new { elementId = segment.ElementId.Value,
                                curveMm = CurveData(segment.GetCurve()) }).ToArray() }).ToArray() };
                }
            case "query_parameter_info":
                var element = One(doc, request);
                return Page(element.Parameters.Cast<Parameter>().Where(parameter => Names(parameter.Definition.Name))
                    .Select(parameter => new { id = parameter.Id.Value, name = parameter.Definition.Name,
                        dataType = parameter.Definition.GetDataType().TypeId, storage = parameter.StorageType.ToString(),
                        readOnly = parameter.IsReadOnly, display = parameter.AsValueString() ?? (parameter.StorageType == StorageType.String ? parameter.AsString() : null) }), limit);
            case "get_element_geometry":
                var target = One(doc, request);
                var bounds = target.get_BoundingBox(null);
                return new
                {
                    id = target.Id.Value,
                    boxMm = bounds == null ? null : new { min = Point(bounds.Transform.OfPoint(bounds.Min)), max = Point(bounds.Transform.OfPoint(bounds.Max)) },
                    curveMm = target.Location is LocationCurve location ? CurveData(location.Curve) : null,
                    pointMm = target.Location is LocationPoint insertion ? Point(insertion.Point) : null,
                    areaM2 = Double(target, BuiltInParameter.HOST_AREA_COMPUTED) * .09290304,
                    volumeM3 = Double(target, BuiltInParameter.HOST_VOLUME_COMPUTED) * .028316846592
                };
            default: throw new BridgeCallException("unknown_tool", "未知查询。");
        }
    }

    private static object Page<T>(IEnumerable<T> source, int limit)
    {
        var list = source.Take(limit + 1).ToList();
        return new { items = list.Take(limit).ToArray(), truncated = list.Count > limit };
    }

    private static Element One(Document doc, NativeQuery request)
    {
        if (!request.ElementId.HasValue || request.ElementId.Value <= 0) throw new ArgumentException("需要正整数 elementId。");
        return doc.GetElement(new ElementId(request.ElementId.Value)) ??
            throw new BridgeCallException("element_not_found", "项目中找不到该元素。");
    }

    private static bool UserView(ViewType type) => new[] { ViewType.FloorPlan, ViewType.CeilingPlan, ViewType.Elevation,
        ViewType.Section, ViewType.Detail, ViewType.DraftingView, ViewType.ThreeD, ViewType.Legend, ViewType.AreaPlan,
        ViewType.EngineeringPlan, ViewType.DrawingSheet }.Contains(type);
    private static double? Double(Element element, BuiltInParameter id)
    {
        var parameter = element.get_Parameter(id);
        return parameter?.StorageType == StorageType.Double && parameter.HasValue ? (double?)parameter.AsDouble() : null;
    }
    private static object Point(XYZ point) => new { x = point.X * 304.8, y = point.Y * 304.8, z = point.Z * 304.8 };
    private static object CurveData(Curve curve) => curve == null || !curve.IsBound ? null : new
    {
        kind = curve.GetType().Name, start = Point(curve.GetEndPoint(0)), end = Point(curve.GetEndPoint(1)),
        midpoint = Point(curve.Evaluate(.5, true)), lengthMm = curve.Length * 304.8
    };
}
