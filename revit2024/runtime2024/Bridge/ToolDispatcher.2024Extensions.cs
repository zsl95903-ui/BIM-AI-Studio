using System.Text.Json;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;
using RevitAi.Engine.Revit.Services;

namespace ReVitAI.Bridge;

internal sealed partial class ToolDispatcher
{
    private void Register2024Extensions()
    {
        Add("ensure_wall_type","创建或复用单层基本墙类型，校验材料与宽度；同名冲突拒绝。",true,"建筑",
            """{"type":"object","required":["sourceTypeId","name","widthMm"],"additionalProperties":false,"properties":{"sourceTypeId":{"type":"integer","minimum":1},"name":{"type":"string"},"widthMm":{"type":"number","minimum":5,"maximum":3000}}}""", EnsureType);
        Add("create_stair_layout", "用明确的上下标高创建 1–3 跑折返楼梯及平台。", false, "楼梯",
            """{"type":"object","required":["baseLevelId","topLevelId","runCount","xMm","yMm","widthMm","treadMm","wellMm","landingMm"],"additionalProperties":false,"properties":{"baseLevelId":{"type":"integer","minimum":1},"topLevelId":{"type":"integer","minimum":1},"runCount":{"type":"integer","minimum":1,"maximum":3},"xMm":{"type":"number"},"yMm":{"type":"number"},"widthMm":{"type":"number","minimum":500},"treadMm":{"type":"number","minimum":150,"maximum":450},"wellMm":{"type":"number","minimum":0},"landingMm":{"type":"number","minimum":500}}}""",
            context =>
            {
                var doc = context.Document;
                var a = context.Arguments;
                var bottom = doc.GetElement(Id(a, "baseLevelId")) as Level ?? throw new ArgumentException("下标高无效。");
                var top = doc.GetElement(Id(a, "topLevelId")) as Level ?? throw new ArgumentException("上标高无效。");
                return Stair2024.Build(doc, bottom, top, Json.Int(a, "runCount"), Json.Double(a, "widthMm"),
                    Json.Double(a, "treadMm"), Json.Double(a, "wellMm"), Json.Double(a, "landingMm"), Json.Double(a, "xMm"), Json.Double(a, "yMm"));
            });
        Add("create_roof_profile", "创建多边形足迹屋顶，逐边设置坡角，可包含内部洞口。", true, "屋顶",
            """{"type":"object","required":["levelId","typeId","outline","edgeSlopesDeg"],"additionalProperties":false,"properties":{"levelId":{"type":"integer","minimum":1},"typeId":{"type":"integer","minimum":1},"outline":{"type":"array","minItems":3,"maxItems":100,"items":{"type":"array","minItems":2,"maxItems":2,"items":{"type":"number"}}},"edgeSlopesDeg":{"type":"array","minItems":3,"maxItems":100,"items":{"type":"number","minimum":0,"maximum":88}},"openings":{"type":"array","maxItems":20,"items":{"type":"array","minItems":3,"maxItems":40,"items":{"type":"array","minItems":2,"maxItems":2,"items":{"type":"number"}}}}}}""",
            RoofProfile);
        Add("route_mep_polyline", "沿三维路径创建管道或风管并添加弯头或直接头。两个点可用正交模式和指定障碍物避让。", true, "MEP",
            """{"type":"object","required":["kind","levelId","typeId","systemTypeId","points"],"additionalProperties":false,"properties":{"kind":{"type":"string","enum":["pipe","duct"]},"levelId":{"type":"integer","minimum":1},"typeId":{"type":"integer","minimum":1},"systemTypeId":{"type":"integer","minimum":1},"points":{"type":"array","minItems":2,"maxItems":50,"items":{"type":"object","required":["x","y","z"],"additionalProperties":false,"properties":{"x":{"type":"number"},"y":{"type":"number"},"z":{"type":"number"}}}},"orthogonal":{"type":"boolean"},"avoidElementIds":{"type":"array","maxItems":100,"items":{"type":"integer","minimum":1}},"clearanceMm":{"type":"number","minimum":0},"diameterMm":{"type":"number","minimum":1},"widthMm":{"type":"number","minimum":1},"heightMm":{"type":"number","minimum":1}}}""",
            Route);
        Add("start_native_spot_slope", "打开 Revit 2024 原生点坡度命令，由用户在当前视图拾取放置。", false, "专业标注",
            """{"type":"object","additionalProperties":false,"properties":{}}""", context =>
            {
                var command = Autodesk.Revit.UI.RevitCommandId.LookupPostableCommandId(Autodesk.Revit.UI.PostableCommand.SpotSlope);
                if (!context.UiApplication.CanPostCommand(command)) throw new InvalidOperationException("当前视图不能启动点坡度。");
                context.UiApplication.PostCommand(command);
                return new { state = "awaiting_user_placement", viewId = context.UiDocument.ActiveView.Id.Value };
            });
        Add("create_mep_fitting", "使用指定管线的空闲端连接器创建弯头、三通或直接头。", true, "MEP",
            """{"type":"object","required":["kind","elementIds","joint"],"additionalProperties":false,"properties":{"kind":{"type":"string","enum":["elbow","tee","union"]},"elementIds":{"type":"array","minItems":2,"maxItems":3,"items":{"type":"integer","minimum":1}},"joint":{"type":"object","required":["x","y","z"],"additionalProperties":false,"properties":{"x":{"type":"number"},"y":{"type":"number"},"z":{"type":"number"}}}}}""",
            context =>
            {
                var kind = Json.String(context.Arguments, "kind");
                var joint = MmPoint(context.Arguments.GetProperty("joint"));
                var ids = Json.Array(context.Arguments, "elementIds").Select(value => value.GetInt64()).ToArray();
                var length = kind == "tee" ? 3 : 2;
                if (ids.Length != length || ids.Distinct().Count() != length) throw new ArgumentException("接头需要不同的管线 ID。");
                var ports = ids.Select(id => Connection(context.Document.GetElement(new ElementId(id)) as MEPCurve ??
                    throw new ArgumentException($"ID {id} 不是管线。"), joint)).ToArray();
                var fitting = MakeFitting(context.Document, kind!, ports);
                return new { fittingId = fitting.Id.Value, elements = ids };
            });
        void Add(string name, string description, bool transaction, string category, string schema,
            Func<InvocationContext, object?> handler)
        {
            _tools.Add(name, new ToolDefinition { Name = name, Description = description, Category = category,
                Mutating = true, RequiresActiveDocument = true, RequiresTransaction = transaction,
                InputSchema = JsonSerializer.Deserialize<JsonElement>(schema), Handler = handler });
            _canonical.Add(name); // Use the explicit transaction policy from this descriptor.
        }
    }

    private static object RoofProfile(InvocationContext context)
    {
        var doc = context.Document;
        var args = context.Arguments;
        var level = doc.GetElement(Id(args, "levelId")) as Level ?? throw new ArgumentException("屋顶标高无效。");
        var type = doc.GetElement(Id(args, "typeId")) as RoofType ?? throw new ArgumentException("需要屋顶类型 ID。");
        CurveArray Polygon(IEnumerable<JsonElement> coordinates)
        {
            var points = coordinates.Select(point =>
            {
                var values = point.EnumerateArray().Select(value => value.GetDouble()).ToArray();
                if (values.Length != 2 || values.Any(value => double.IsNaN(value) || double.IsInfinity(value) || Math.Abs(value) > 1e8))
                    throw new ArgumentException("屋顶坐标须为二维毫米值。");
                return new XYZ(values[0] / 304.8, values[1] / 304.8, 0);
            }).ToList();
            if (points.Count < 3 || points[0].DistanceTo(points[points.Count - 1]) < doc.Application.ShortCurveTolerance)
                throw new ArgumentException("轮廓至少三点，最后一个点无需重复首点。");
            var curves = new CurveArray();
            for (var i = 0; i < points.Count; i++)
                curves.Append(Line.CreateBound(points[i], points[(i + 1) % points.Count]));
            return curves;
        }

        var outline = Polygon(Json.Array(args, "outline"));
        var slopes = Json.Array(args, "edgeSlopesDeg").Select(value => value.GetDouble()).ToArray();
        if (slopes.Length != outline.Size) throw new ArgumentException("每条轮廓边都需要坡角，0 代表此边不定义坡度。");
        FootPrintRoof roof;
        ModelCurveArray modelCurves;
        try
        {
            roof = doc.Create.NewFootPrintRoof(outline, level, type, out modelCurves);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("创建屋顶足迹失败：" + ex.Message, ex);
        }
        if (roof == null || modelCurves == null || modelCurves.Size != slopes.Length)
            throw new InvalidOperationException("Revit 未返回足迹各边的映射。");
        var applied = new List<object>();
        var index = 0;
        foreach (ModelCurve model in modelCurves)
        {
            var degrees = slopes[index];
            try
            {
                roof.set_DefinesSlope(model, degrees > 0);
                if (degrees > 0) roof.set_SlopeAngle(model, degrees * Math.PI / 180.0);
                if (roof.get_DefinesSlope(model) != (degrees > 0)) throw new InvalidOperationException("坡度标志读回不一致。");
                applied.Add(new { edge = index, id = model.Id.Value, degrees = degrees > 0 ? roof.get_SlopeAngle(model) * 180 / Math.PI : 0 });
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"屋顶第 {index + 1} 条边的坡角设置失败：{ex.Message}", ex);
            }
            index++;
        }
        doc.Regenerate();
        var openings = new List<long>();
        foreach (var hole in Json.Array(args, "openings"))
        {
            try
            {
                var opening = doc.Create.NewOpening(roof, Polygon(hole.EnumerateArray()), false);
                if (opening == null) throw new InvalidOperationException("Revit 未返回洞口。");
                openings.Add(opening.Id.Value);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"创建屋顶第 {openings.Count + 1} 个洞口失败：{ex.Message}", ex);
            }
        }
        return new { roofId = roof.Id.Value, edges = applied, openingIds = openings };
    }

    private static object Route(InvocationContext context)
    {
        var doc = context.Document;
        var a = context.Arguments;
        var kind = Json.String(a, "kind");
        var pipe = kind == "pipe";
        var level = Id(a, "levelId");
        var system = Id(a, "systemTypeId");
        var type = Id(a, "typeId");
        var diameter = Json.Double(a, "diameterMm");
        var width = Json.Double(a, "widthMm");
        var height = Json.Double(a, "heightMm");
        if (doc.GetElement(level) is not Level ||
            (pipe ? doc.GetElement(system) is not PipingSystemType || doc.GetElement(type) is not PipeType
                 : doc.GetElement(system) is not MechanicalSystemType || doc.GetElement(type) is not DuctType))
            throw new ArgumentException("标高或 MEP 系统/管线类型与 kind 不符。");
        if ((diameter > 0 && (width > 0 || height > 0)) ||
            (pipe ? diameter <= 0 : diameter <= 0 && (width <= 0 || height <= 0)))
            throw new ArgumentException("选择直径，或为非圆形风管填写宽和高。");
        var points = Json.Array(a, "points").Select(MmPoint).ToList();
        var obstacles = Json.Array(a, "avoidElementIds").Select(value =>
        {
            var id = value.GetInt64();
            var element = doc.GetElement(new ElementId(id)) ?? throw new ArgumentException($"避让对象 {id} 不存在。");
            var bounds = element.get_BoundingBox(null) ?? throw new ArgumentException($"避让对象 {id} 没有模型包围盒。");
            return Box(bounds);
        }).ToList();
        var clearance = (Math.Max(diameter, Math.Max(width, height)) / 2 + Json.Double(a, "clearanceMm", 50)) / 304.8;
        var minimum = Math.Max(25 / 304.8, doc.Application.ShortCurveTolerance);
        if (Json.Bool(a, "orthogonal"))
        {
            if (points.Count != 2) throw new ArgumentException("正交模式只接受两个端点。");
            points = FindOrthogonalRoute(points[0], points[1], obstacles, clearance, minimum)
                ?? throw new InvalidOperationException("未找到满足指定障碍和净距的正交路径。可提供绕行拐点。");
        }
        else if (!Clear(points, obstacles, clearance))
            throw new InvalidOperationException("输入管线路径与指定障碍相交。");
        if (points.Count < 2) throw new ArgumentException("起点终点不能重合。");
        var segments = new List<MEPCurve>();
        for (var i = 1; i < points.Count; i++)
        {
            if (points[i - 1].DistanceTo(points[i]) < minimum)
                throw new ArgumentException($"第 {i} 条管段太短。");
            MEPCurve segment = pipe ? (MEPCurve)Pipe.Create(doc, system, type, level, points[i - 1], points[i])
                : Duct.Create(doc, system, type, level, points[i - 1], points[i]);
            if (diameter > 0) Size(segment, pipe ? BuiltInParameter.RBS_PIPE_DIAMETER_PARAM : BuiltInParameter.RBS_CURVE_DIAMETER_PARAM, diameter);
            if (width > 0) Size(segment, BuiltInParameter.RBS_CURVE_WIDTH_PARAM, width);
            if (height > 0) Size(segment, BuiltInParameter.RBS_CURVE_HEIGHT_PARAM, height);
            segments.Add(segment);
        }
        doc.Regenerate();
        var fittings = new List<long>();
        for (var i = 1; i < segments.Count; i++)
        {
            var first = (points[i] - points[i - 1]).Normalize();
            var second = (points[i + 1] - points[i]).Normalize();
            var dot = first.DotProduct(second);
            if (dot < -.999) throw new ArgumentException("折线包含折返重叠管段。");
            var ports = new[] { Connection(segments[i - 1], points[i]), Connection(segments[i], points[i]) };
            fittings.Add(MakeFitting(doc, dot > .999 ? "union" : "elbow", ports).Id.Value);
        }
        return new { segmentIds = segments.Select(item => item.Id.Value).ToArray(), fittingIds = fittings.ToArray(), kind,
            pathMm = points.Select(point => new { x = point.X * 304.8, y = point.Y * 304.8, z = point.Z * 304.8 }).ToArray() };
    }

    private static List<XYZ>? FindOrthogonalRoute(XYZ start, XYZ end,
        List<(double[] Min, double[] Max)> obstacles, double pad, double minimum)
    {
        var permutations = new[] { "XYZ", "XZY", "YXZ", "YZX", "ZXY", "ZYX" };
        var direct = permutations.Select(order => Orthogonal(start, end, order))
            .FirstOrDefault(path => Usable(path, minimum) && Clear(path, obstacles, pad));
        if (direct != null) return direct;
        var offset = Math.Max(minimum, pad / 2);
        List<XYZ>? best = null;
        var bestCost = double.PositiveInfinity;
        XYZ OnLane(XYZ point, int axis, double coordinate) => new XYZ(axis == 0 ? coordinate : point.X,
            axis == 1 ? coordinate : point.Y, axis == 2 ? coordinate : point.Z);
        for (var axis = 0; axis < 3; axis++)
        {
            var lanes = obstacles.SelectMany(box => new[] { box.Min[axis] - pad - offset, box.Max[axis] + pad + offset }).Distinct();
            foreach (var lane in lanes)
            {
                var enter = OnLane(start, axis, lane);
                var leave = OnLane(end, axis, lane);
                foreach (var order in permutations)
                {
                    var path = Collapse(new[] { start }.Concat(Orthogonal(enter, leave, order)).Concat(new[] { end }));
                    if (!Usable(path, minimum) || !Clear(path, obstacles, pad)) continue;
                    var cost = Enumerable.Range(1, path.Count - 1).Sum(i => path[i].DistanceTo(path[i - 1])) + path.Count * minimum;
                    if (cost >= bestCost) continue;
                    best = path;
                    bestCost = cost;
                }
            }
        }
        return best;
    }

    private static List<XYZ> Collapse(IEnumerable<XYZ> points)
    {
        var path = new List<XYZ>();
        foreach (var point in points)
        {
            var size = path.Count;
            if (size > 0 && point.DistanceTo(path[size - 1]) < 1e-7) continue;
            if (size > 1 && (point - path[size - 1]).Normalize().DotProduct((path[size - 1] - path[size - 2]).Normalize()) > .99999)
                path[size - 1] = point;
            else path.Add(point);
        }
        return path;
    }

    private static bool Usable(List<XYZ> path, double minimum)
    {
        if (path.Count < 2) return false;
        XYZ? previous = null;
        for (var i = 1; i < path.Count; i++)
        {
            var delta = path[i] - path[i - 1];
            if (delta.GetLength() < minimum) return false;
            var direction = delta.Normalize();
            if (previous != null && direction.DotProduct(previous) < -.999) return false;
            previous = direction;
        }
        return true;
    }

    private static List<XYZ> Orthogonal(XYZ start, XYZ end, string order)
    {
        var path = new List<XYZ> { start };
        foreach (var axis in order)
        {
            var a = path[path.Count - 1];
            var next = new XYZ(axis == 'X' ? end.X : a.X, axis == 'Y' ? end.Y : a.Y, axis == 'Z' ? end.Z : a.Z);
            if (next.DistanceTo(a) > 1e-7) path.Add(next);
        }
        return path;
    }

    private static (double[] Min, double[] Max) Box(BoundingBoxXYZ bounds)
    {
        var corners = (from x in new[] { bounds.Min.X, bounds.Max.X }
                       from y in new[] { bounds.Min.Y, bounds.Max.Y }
                       from z in new[] { bounds.Min.Z, bounds.Max.Z }
                       select bounds.Transform.OfPoint(new XYZ(x, y, z))).ToArray();
        return (new[] { corners.Min(p => p.X), corners.Min(p => p.Y), corners.Min(p => p.Z) },
            new[] { corners.Max(p => p.X), corners.Max(p => p.Y), corners.Max(p => p.Z) });
    }

    private static bool Clear(List<XYZ> path, List<(double[] Min, double[] Max)> obstacles, double pad)
    {
        for (var i = 1; i < path.Count; i++)
        {
            var a = path[i - 1];
            var b = path[i];
            var start = new[] { a.X, a.Y, a.Z };
            var end = new[] { b.X, b.Y, b.Z };
            foreach (var box in obstacles)
            {
                var entry = 0d;
                var exit = 1d;
                for (var d = 0; d < 3; d++)
                {
                    var delta = end[d] - start[d];
                    var low = box.Min[d] - pad;
                    var high = box.Max[d] + pad;
                    if (Math.Abs(delta) < 1e-9)
                    {
                        if (start[d] < low || start[d] > high) { entry = 2; break; }
                    }
                    else
                    {
                        var t1 = (low - start[d]) / delta;
                        var t2 = (high - start[d]) / delta;
                        entry = Math.Max(entry, Math.Min(t1, t2));
                        exit = Math.Min(exit, Math.Max(t1, t2));
                    }
                }
                if (entry <= exit) return false;
            }
        }
        return true;
    }

    private static Connector Connection(MEPCurve element, XYZ point)
    {
        var candidates = element.ConnectorManager.Connectors.Cast<Connector>()
            .Where(item => item.ConnectorType == ConnectorType.End && !item.IsConnected)
            .OrderBy(item => item.Origin.DistanceTo(point)).ToList();
        var port = candidates.FirstOrDefault();
        if (port == null || port.Origin.DistanceTo(point) > 10 / 304.8)
            throw new InvalidOperationException($"管线 {element.Id.Value} 在接合点 10 mm 内没有空闲端连接器。");
        return port;
    }

    private static FamilyInstance MakeFitting(Document doc, string kind, Connector[] ports)
    {
        FamilyInstance fitting;
        try
        {
            fitting = kind switch
            {
                "elbow" => doc.Create.NewElbowFitting(ports[0], ports[1]),
                "union" => doc.Create.NewUnionFitting(ports[0], ports[1]),
                "tee" => doc.Create.NewTeeFitting(ports[0], ports[1], ports[2]),
                _ => throw new ArgumentException("接头类型无效。")
            };
        }
        catch (Autodesk.Revit.Exceptions.InvalidOperationException ex)
        {
            throw new InvalidOperationException($"Revit 无法创建 {kind} 接头。请核对管线 Routing Preferences、接头族、尺寸及角度。{ex.Message}", ex);
        }
        doc.Regenerate();
        if (fitting == null || ports.Any(port => !port.IsConnected))
            throw new InvalidOperationException("未读回所有连接。请检查 Routing Preferences 与接头族。");
        return fitting;
    }
    private static void Size(Element element, BuiltInParameter parameterId, double mm)
    {
        var parameter = element.get_Parameter(parameterId);
        if (parameter == null || (Math.Abs(parameter.AsDouble() - mm / 304.8) > 1e-7 && !parameter.Set(mm / 304.8)))
            throw new InvalidOperationException("请求的管线尺寸不兼容选定类型。");
    }

    private static ElementId Id(JsonElement args, string name) => new(args.GetProperty(name).GetInt64());
    private static XYZ MmPoint(JsonElement point) => new(point.GetProperty("x").GetDouble() / 304.8,
        point.GetProperty("y").GetDouble() / 304.8, point.GetProperty("z").GetDouble() / 304.8);
}
