using System.Text.Json;
using System.Text.Json.Nodes;
using Autodesk.Revit.DB;
namespace ReVitAI.Bridge;
internal sealed partial class ToolDispatcher {
    void RegisterWalls(){
        const string key="create_straight_wall";
        var schema=JsonNode.Parse(JsonSerializer.Serialize(_tools[key].InputSchema))!.AsObject();
        var fields=schema["properties"]!.AsObject();
        fields["offsetMm"]=new JsonObject{["type"]="number",["description"]="相对标高的底偏移 mm"};
        foreach(string field in new[]{"flip","structural"})fields[field]=new JsonObject{["type"]="boolean"};
        var items=fields["walls"]!["items"]!.AsObject();
        var copy=fields.DeepClone().AsObject();copy.Remove("walls");
        items["properties"]=copy;items["additionalProperties"]=false;
        fields["walls"]!["minItems"]=1;fields["walls"]!["maxItems"]=200;
        _tools[key]=new ToolDefinition{Name=key,Description="单墙或 walls[]，毫米。绘图计划同参数。",Category="建筑",RequiresTransaction=true,Mutating=true,RequiresActiveDocument=true,InputSchema=JsonSerializer.Deserialize<JsonElement>(schema.ToJsonString()),Handler=c=>{
            var result=WallOperation(c);
            return new {data=result,message="墙体已创建并核验"};
        }};
    }
    static object EnsureType(InvocationContext ctx){
        var d=ctx.Document;var a=ctx.Arguments;
        var label=Json.String(a,"name")?.Trim();var mm=Json.Double(a,"widthMm");
        if(string.IsNullOrEmpty(label)||mm<5||mm>3000)throw new ArgumentException("墙类型名称或宽度无效");
        var existing=new FilteredElementCollector(d).OfClass(typeof(WallType)).Cast<WallType>().FirstOrDefault(t=>string.Equals(t.Name,label,StringComparison.OrdinalIgnoreCase));
        var src=d.GetElement(new ElementId(Json.Long(a,"sourceTypeId"))) as WallType;
        if(src==null||src.Kind!=WallKind.Basic)throw new ArgumentException("需要基本墙源类型");
        var cs=src.GetCompoundStructure();
        if(cs==null||cs.LayerCount!=1||(cs.IsVerticallyCompound&&!cs.IsVerticallyHomogeneous()))throw new ArgumentException("仅支持单层基本墙，复合墙需明确材料分层");
        if(existing!=null){
            var ec=existing.GetCompoundStructure();
            if(existing.Kind!=WallKind.Basic||ec==null||ec.LayerCount!=1||(ec.IsVerticallyCompound&&!ec.IsVerticallyHomogeneous())||ec.GetMaterialId(0)!=cs.GetMaterialId(0)||ec.GetLayerFunction(0)!=cs.GetLayerFunction(0)||Math.Abs(existing.Width*304.8-mm)>.01)
                throw new ArgumentException("同名墙构造或厚度不同，未修改已有类型");
            return new{typeId=existing.Id.Value,widthMm=existing.Width*304.8,created=false};
        }
        var target=(WallType)src.Duplicate(label);cs.SetLayerWidth(0,mm/304.8);target.SetCompoundStructure(cs);d.Regenerate();
        if(Math.Abs(target.Width*304.8-mm)>.01)throw new InvalidOperationException("墙宽核验失败");
        return new{typeId=target.Id.Value,widthMm=target.Width*304.8,created=true};
    }
    static void CheckWallInput(JsonElement a){
        if(a.TryGetProperty("walls",out var ws)){
            if(ws.ValueKind!=JsonValueKind.Array||ws.GetArrayLength()<1||ws.GetArrayLength()>200||a.EnumerateObject().Any(x=>x.Name!="walls"&&x.Name!="type"))throw new ArgumentException("walls[] 需 1–200 项，不能混入单墙参数");
            foreach(var row in ws.EnumerateArray()){
                if(row.ValueKind!=JsonValueKind.Object||row.TryGetProperty("walls",out _))throw new ArgumentException("墙行必须为单一对象");
                CheckWallInput(row);
            }
            return;
        }
        if(!HasAnyProperty(a,"start")&&(!HasAnyProperty(a,"start_x","startX")||!HasAnyProperty(a,"start_y","startY"))||
           !HasAnyProperty(a,"end")&&(!HasAnyProperty(a,"end_x","endX")||!HasAnyProperty(a,"end_y","endY"))||
           !HasAnyProperty(a,"level_id","levelId","levelName","level_name")||!HasAnyProperty(a,"wall_type_id","wallTypeId","wallTypeName","wall_type_name"))
            throw new ArgumentException("墙需要完整端点、标高和类型");
        if(Json.Double(a,"heightMm",Json.Double(a,"height",3000))<=0)throw new ArgumentException("墙高必须为正数");
    }
    static object WallOperation(InvocationContext ctx){
        var a=ctx.Arguments;CheckWallInput(a);
        var rows=a.TryGetProperty("walls",out var ws)?ws.EnumerateArray().ToArray():new[]{a};
        var results=new List<object>();var ids=new List<long>();
        using var sub=new SubTransaction(ctx.Document);sub.Start();
        foreach(var row in rows){
            var typeId=Json.Long(row,"wallTypeId",Json.Long(row,"wall_type_id"));
            if(HasAnyProperty(row,"wall_type_id","wallTypeId")&&ctx.Document.GetElement(new ElementId(typeId)) is not WallType)throw new ArgumentException("墙类型 ID 无效");
            var receipt=CreateStraightWall(ctx with{Arguments=row});
            var id=(long)receipt.GetType().GetProperty("WallId")!.GetValue(receipt)!;
            ids.Add(id);results.Add(receipt);
        }
        ctx.Document.Regenerate();
        var observed=new List<object>();
        for(int i=0;i<rows.Length;i++){
            var w=(Wall)ctx.Document.GetElement(new ElementId(ids[i]));var axis=((LocationCurve)w.Location).Curve;var row=rows[i];
            var offset=Json.Double(row,"offsetMm",Json.Double(row,"offset",0));var h=Json.Double(row,"heightMm",Json.Double(row,"height",3000));
            var actual=w.get_Parameter(BuiltInParameter.WALL_BASE_OFFSET).AsDouble()*304.8;
            var actualHeight=w.get_Parameter(BuiltInParameter.WALL_USER_HEIGHT_PARAM).AsDouble()*304.8;
            double Error(XYZ p,XYZ q)=>Math.Sqrt(Math.Pow(p.X-q.X,2)+Math.Pow(p.Y-q.Y,2))*304.8;
            var delta=Math.Max(Error(StartPoint(row),axis.GetEndPoint(0)),Error(EndPoint(row),axis.GetEndPoint(1)));
            if(delta>1||Math.Abs(actual-offset)>.1||Math.Abs(actualHeight-h)>.1||w.LevelId.Value!=ResolveLevelId(ctx.Document,row)||w.GetTypeId().Value!=ResolveWallTypeId(ctx.Document,row))
                throw new InvalidOperationException($"墙 {w.Id} 核验不符，端点偏差 {delta:F2} mm");
            observed.Add(new{wallId=ids[i],requested=new{offsetMm=offset,heightMm=h},observed=new{offsetMm=actual,heightMm=actualHeight},maxEndpointDeltaMm=delta});
        }
        EnsureCommitted(sub.Commit());
        return new {wallId=ids[0],createdIds=ids,requested=ids.Count,created=ids.Count,items=results,verification=observed};
    }
}