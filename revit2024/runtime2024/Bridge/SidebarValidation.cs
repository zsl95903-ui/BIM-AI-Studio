using Autodesk.Revit.DB;
using System.Text.Json;
namespace ReVitAI.Bridge;
internal sealed partial class ToolDispatcher
{
    internal bool SidebarStrict;
    internal sealed class StrictFailures : IFailuresPreprocessor {
        internal string Reason="";
        public FailureProcessingResult PreprocessFailures(FailuresAccessor a){
            var msgs=a.GetFailureMessages();
            if(msgs.Count==0)return FailureProcessingResult.Continue;
            Reason=string.Join(" / ",msgs.Select(x=>x.GetDescriptionText()));
            return FailureProcessingResult.ProceedWithRollBack;
        }
    }
    static void CheckCreated(Document doc,JsonElement[] ops,List<object> results){
        if(results.Count!=ops.Length)throw new InvalidOperationException("计划结果数量不符");
        var ids=new HashSet<long>();
        foreach(var item in results){
            using var json=JsonDocument.Parse(JsonSerializer.Serialize(item,Json.Options));
            var row=json.RootElement;
            var op=ops[row.GetProperty("index").GetInt32()];
            var data=row.GetProperty("data");
            var wall=Json.String(op,"type")=="create_straight_wall";
            var id=Json.Long(data,wall?"wallId":"floorId");
            var e=doc.GetElement(new ElementId(id));
            if(e==null||!ids.Add(id)||e.LevelId.Value!=Json.Long(op,"levelId")||
                e.GetTypeId().Value!=Json.Long(op,wall?"wallTypeId":"floorTypeId"))
                throw new InvalidOperationException("标高、类型或构件编号核验失败");
            if(wall){
                var axis=((LocationCurve)e.Location).Curve;
                if(axis.GetEndPoint(0).DistanceTo(StartPoint(op))>0.00328||axis.GetEndPoint(1).DistanceTo(EndPoint(op))>0.00328||
                    Math.Abs(e.get_Parameter(BuiltInParameter.WALL_USER_HEIGHT_PARAM).AsDouble()-Units.MmToFeet(Json.Double(op,"heightMm")))>0.00328)
                    throw new InvalidOperationException("墙端点或高度核验失败");
            }else{
                var expected=Json.Array(op,"points").Select(p=>Units.Point(Json.Double(p,"x"),Json.Double(p,"y"))).ToArray();
                var sketch=(Sketch)doc.GetElement(((Floor)e).SketchId);
                var curves=sketch.Profile.Cast<CurveArray>().SelectMany(a=>a.Cast<Curve>()).ToArray();
                bool Near(XYZ a,XYZ b)=>Math.Abs(a.X-b.X)<.0023&&Math.Abs(a.Y-b.Y)<.0023;
                if(curves.Length!=expected.Length||expected.Where((a,i)=>{
                    var b=expected[(i+1)%expected.Length];
                    return !curves.Any(c=>Near(a,c.GetEndPoint(0))&&Near(b,c.GetEndPoint(1))||Near(b,c.GetEndPoint(0))&&Near(a,c.GetEndPoint(1)));
                }).Any())throw new InvalidOperationException("楼板轮廓不符");
            }
        }
    }
}