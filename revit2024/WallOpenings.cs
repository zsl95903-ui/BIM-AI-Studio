using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace BimBatch2024;

internal static class WallOpenings
{
    internal const string Estimate="estimate_window_opening", Related="find_aligned_walls", Create="create_rectangular_wall_opening";
    internal static bool Local(string name)=>name==Estimate || name==Related || name==Create;
    internal static IEnumerable<Map> Contracts
    {
        get
        {
            foreach(var name in new[]{Estimate,Related,Create})
            {
                var fields=new Map();
                void Add(string key,string desc,string type="number")=>fields.Add(key,new {type,description=desc});
                if(name==Estimate) Add("windowId","窗或嵌板实例 ID","integer");
                else Add("wallId","墙实例 ID","integer");
                if(name==Related) Add("windowId","可选。传同一宿主窗 ID 以计算分段和实体遮挡率","integer");
                if(name==Create)
                {
                    Add("centerMm","从目标墙定位线起点沿墙量到洞中心，毫米");
                    Add("widthMm","洞宽，毫米");
                    Add("bottomMm","洞底项目内部绝对标高，毫米");
                    Add("topMm","洞顶项目内部绝对标高，毫米");
                }
                var description=name==Estimate?"只读推算非剪切窗洞。返回粗略洞口、族宽高、几何包络、标高与墙上定位，估算值不等于已开洞。":
                    name==Related?"按墙线跨楼层查找共线墙，保留重叠和反向候选，返回真实高度范围及相对定位。":
                    "在明确指定的直基本墙开独立矩形洞，单墙单次确认。不要求邻墙。不得按包围盒猜尺寸，不得擅自缩小全高洞。";
                yield return new Map{{"name",name},{"description",description},{"approvalRequired",name==Create},
                    {"schema",new {type="object",properties=fields,required=name==Related?new[]{"wallId"}:fields.Keys.ToArray(),additionalProperties=false}}};
            }
        }
    }
    static double Num(Map args,string key)
    {
        if(!args.TryGetValue(key,out var value) || !(value is int || value is long || value is decimal || value is double))
            throw new ArgumentException("缺少数值 "+key);
        var v=Convert.ToDouble(value);
        if(double.IsNaN(v)||Math.Abs(v)>1e8) throw new ArgumentException("数值越界 "+key);
        return v;
    }
    static void IdCheck(ReferenceCommand cmd){ WindowCut.Id(cmd,"windowId"); if(cmd.Arguments.Count!=2) throw new ArgumentException("参数与同线墙工具定义不符"); }
    internal static string Inspect(ReferenceCommand cmd)
    {
        WindowCut.Id(cmd,cmd.Tool==Estimate?"windowId":"wallId");
        var args=cmd.Arguments;
        if(cmd.Tool==Related && args.ContainsKey("windowId")) IdCheck(cmd);
        else if(args.Count!=(cmd.Tool==Create?5:1)) throw new ArgumentException("参数与墙洞工具定义不符");
        if(cmd.Tool==Create && (Num(args,"widthMm")<=0 || Num(args,"centerMm")<=Num(args,"widthMm")/2 ||
            Num(args,"topMm")<=Num(args,"bottomMm"))) throw new ArgumentException("核对洞宽、距墙起点距离和上下标高");
        return cmd.Tool==Create?"{\"approvalRequired\":true}":"{\"approvalRequired\":false}";
    }
    static double Mm(double feet)=>Math.Round(feet*304.8,3);
    static Line Axis(Wall w)=>(w?.Location as LocationCurve)?.Curve as Line;
    static double? Param(FamilyInstance f,BuiltInParameter p)
    {
        foreach(var e in new Element[]{f,f.Symbol})
        {
            var value=e.get_Parameter(p);
            if(value?.HasValue==true && value.StorageType==StorageType.Double && value.AsDouble()>0) return Mm(value.AsDouble());
        }
        return null;
    }
    static IEnumerable<XYZ> Points(GeometryElement geometry)
    {
        if(geometry==null) yield break;
        foreach(var item in geometry)
            if(item is GeometryInstance inst)
            {
                foreach(var p in Points(inst.GetInstanceGeometry())) yield return p;
            }
            else if(item is Solid s && s.Faces.Size>0)
            {
                foreach(Edge edge in s.Edges) foreach(var p in edge.Tessellate()) yield return p;
            }
            else if(item is Mesh mesh) foreach(var p in mesh.Vertices) yield return p;
    }
    static object EstimateSize(Document doc,long id,out (long? Host,double? Center,double? Width,double? Low,double? High) size)
    {
        if(!(doc.GetElement(new ElementId(id)) is FamilyInstance f) ||
            (f.Category?.Id.Value!=(long)BuiltInCategory.OST_Windows && f.Category?.Id.Value!=(long)BuiltInCategory.OST_CurtainWallPanels))
            throw new ArgumentException("需要窗或幕墙嵌板实例 ID");
        var host=f.Host as Wall;
        var line=Axis(host);
        var u=line?.Direction ?? f.HandOrientation;
        var origin=line?.GetEndPoint(0) ?? XYZ.Zero;
        using var options=new Options{DetailLevel=ViewDetailLevel.Fine};
        var pts=Points(f.get_Geometry(options)).ToArray();
        double X(XYZ p)=>(p-origin).DotProduct(u);
        double? geoWidth=pts.Length==0?null:Mm(pts.Max(X)-pts.Min(X));
        double? geoHeight=pts.Length==0?null:Mm(pts.Max(p=>p.Z)-pts.Min(p=>p.Z));
        var roughWidth=Param(f,BuiltInParameter.FAMILY_ROUGH_WIDTH_PARAM);
        var roughHeight=Param(f,BuiltInParameter.FAMILY_ROUGH_HEIGHT_PARAM);
        var familyWidth=Param(f,BuiltInParameter.FAMILY_WIDTH_PARAM);
        var familyHeight=Param(f,BuiltInParameter.FAMILY_HEIGHT_PARAM);
        var point=(f.Location as LocationPoint)?.Point;
        var level=doc.GetElement(f.LevelId) as Level;
        var sill=f.get_Parameter(BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM);
        double? bottom=level!=null && sill?.HasValue==true?Mm(level.ProjectElevation+sill.AsDouble()):
            point!=null?Mm(point.Z):pts.Length==0?null:Mm(pts.Min(p=>p.Z));
        var width=roughWidth??familyWidth??geoWidth;
        var height=roughHeight??familyHeight??geoHeight;
        double? center=line==null?null:point!=null?Mm(X(point)):pts.Length==0?null:Mm((pts.Min(X)+pts.Max(X))/2);
        size=(host?.Id.Value,center,width,bottom,bottom+height);
        return new {windowId=id,wallId=host?.Id.Value,typeId=f.GetTypeId().Value,roughWidth,roughHeight,familyWidth,familyHeight,
            projectedBottomMm=pts.Length==0?(double?)null:Mm(pts.Min(p=>p.Z)),projectedTopMm=pts.Length==0?(double?)null:Mm(pts.Max(p=>p.Z)),projectedWidthMm=geoWidth,projectedHeightMm=geoHeight,widthMm=width,heightMm=height,bottomMm=bottom,topMm=bottom+height,centerMm=center,
            basis=roughWidth!=null&&roughHeight!=null?"粗略洞口参数":"族尺寸或实体投影，仅供估算，必须确认",
            note="毫米。定位点未必是洞中心。转角或不对称窗须核对左右偏移。非实测剪切。"};
    }
    internal static bool Aligned(double dot,double distanceMm,double fromMm,double toMm,double lengthMm)=>
        Math.Abs(dot)>=0.99999999 && Math.Abs(distanceMm)<=2 && Math.Min(fromMm,toMm)<lengthMm && Math.Max(fromMm,toMm)>0;
    static object Neighbors(Document doc,Wall source,Line line,ReferenceCommand cmd)
    {
        var start=line.GetEndPoint(0);
        var u=line.Direction;
        var normal=u.CrossProduct(XYZ.BasisZ);
        (long? Host,double? Center,double? Width,double? Low,double? High) sz=default;
        if(cmd.Arguments.ContainsKey("windowId"))
        {
            EstimateSize(doc,WindowCut.Id(cmd,"windowId"),out sz);
            if(sz.Host!=source.Id.Value) throw new ArgumentException("请从窗口宿主墙查询同线墙");
        }
        var rows=new List<object>();
        foreach(var wall in new FilteredElementCollector(doc).OfClass(typeof(Wall)).Cast<Wall>())
        {
            var axis=Axis(wall);
            if(axis==null) continue;
            var a=axis.GetEndPoint(0)-start;
            var b=axis.GetEndPoint(1)-start;
            var dot=axis.Direction.DotProduct(u);
            var from=Mm(a.DotProduct(u)); var to=Mm(b.DotProduct(u));
            if(!Aligned(dot,Mm(a.DotProduct(normal)),from,to,Mm(line.Length)) || Math.Abs(Mm(b.DotProduct(normal)))>2) continue;
            var box=wall.get_BoundingBox(null);
            if(box==null) continue;
            object segment=null;
            if(sz.Center.HasValue && sz.Width.HasValue && sz.Low.HasValue && sz.High.HasValue)
            {
                var center=(sz.Center.Value-from)*Math.Sign(dot);
                var low=Math.Max(sz.Low.Value,Mm(box.Min.Z)); var high=Math.Min(sz.High.Value,Mm(box.Max.Z));
                if(high>low)
                {
                    double? blocked=null;
                    string note="仅估算，未核验实际中心。每面墙独立判断。";
                    if(center>sz.Width.Value/2 && center+sz.Width.Value/2<Mm(axis.Length) && wall.WallType.Kind==WallKind.Basic && wall.CrossSection==WallCrossSection.Vertical)
                    {
                        try
                        {
                            using var solid=Rectangle(wall,axis,(center-sz.Width.Value/2)/304.8,(center+sz.Width.Value/2)/304.8,low/304.8,high/304.8);
                            blocked=Math.Round(100*WindowCut.Volume(wall,solid)/(sz.Width.Value/304.8*((high-low)/304.8)*wall.Width),3);
                        }
                        catch(Exception ex) when(ex is Autodesk.Revit.Exceptions.InvalidOperationException || ex is Autodesk.Revit.Exceptions.ArgumentException || ex is ArgumentException)
                        { note="实体交集未能计算，不能判断是否切透"; }
                    }
                    else note="估算范围超出墙段或墙型不适用，不自动切";
                    segment=new {centerMm=center,widthMm=sz.Width.Value,bottomMm=low,topMm=high,estimatedBlockedPercent=blocked,note};
                }
            }
            rows.Add(new {segment,wallId=wall.Id.Value,level=(doc.GetElement(wall.LevelId) as Level)?.Name,wall.Name,
                bottomMm=Mm(box.Min.Z),topMm=Mm(box.Max.Z),fromMm=from,toMm=to,reversed=dot<0,thicknessMm=Mm(wall.Width)});
        }
        return new {sourceWallId=source.Id.Value,rows,positionRule="目标中心距=abs(源中心距-fromMm)，须位于该段内。包围盒标高仅作候选，重叠墙分别核查。"};
    }
    static Solid Rectangle(Wall w,Line line,double left,double right,double low,double high)
    {
        var origin=line.GetEndPoint(0);
        var u=line.Direction;var n=u.CrossProduct(XYZ.BasisZ);
        XYZ P(double x,double z)=>origin+u*x+XYZ.BasisZ*(z-origin.Z);
        var corners=new[]{P(left,low),P(right,low),P(right,high),P(left,high)};
        using var profile=new CurveLoop();
        for(int i=0;i<4;i++) profile.Append(Line.CreateBound(corners[i]-n*w.Width,corners[(i+1)%4]-n*w.Width));
        return GeometryCreationUtilities.CreateExtrusionGeometry(new[]{profile},n,2*w.Width);
    }
    internal static object Run(Document doc,ReferenceCommand cmd,bool approved)
    {
        Inspect(cmd);
        if(cmd.Tool==Estimate) return EstimateSize(doc,WindowCut.Id(cmd,"windowId"),out _);
        var id=WindowCut.Id(cmd,"wallId");
        var w=doc.GetElement(new ElementId(id)) as Wall;
        var line=Axis(w);
        if(line==null) throw new ArgumentException("请指定直线墙");
        if(cmd.Tool==Related) return Neighbors(doc,w,line,cmd);
        if(!approved) throw new InvalidOperationException("开洞必须通过 Revit 审批");
        if(w.Pinned || w.GroupId!=ElementId.InvalidElementId || w.IsStackedWallMember || w.WallType.Kind!=WallKind.Basic ||
            w.CrossSection!=WallCrossSection.Vertical || w.DesignOption!=null) throw new ArgumentException("需要可编辑的独立竖直直线基本墙");
        double V(string k)=>Num(cmd.Arguments,k)/304.8;
        var left=V("centerMm")-V("widthMm")/2; var right=left+V("widthMm");
        var low=V("bottomMm");var high=V("topMm");
        var box=w.get_BoundingBox(null);
        if(box==null || right>=line.Length || low<box.Min.Z-1e-5 || high>box.Max.Z+1e-5) throw new ArgumentException("矩形超出墙段，请按实际墙高分段");
        var origin=line.GetEndPoint(0);
        XYZ Point(double x,double z)=>origin+line.Direction*x+XYZ.BasisZ*(z-origin.Z);
        using var probe=Rectangle(w,line,left,right,low,high);
        var expected=(high-low)*(right-left)*w.Width;
        var before=WindowCut.Volume(w,probe);
        if(expected<=0 || before/expected<0.99999 || before/expected>1.00001) throw new ArgumentException("墙材未完整覆盖所选区域，可能已有洞口或异形边界，未修改");
        using var group=new TransactionGroup(doc,"独立墙洞");
        if(group.Start()!=TransactionStatus.Started) throw new InvalidOperationException("无法启动事务组");
        try
        {
            ElementId openingId;
            using(var tx=new Transaction(doc,"开矩形墙洞"))
            {
                if(tx.Start()!=TransactionStatus.Started) throw new InvalidOperationException("无法启动开洞事务");
                openingId=doc.Create.NewOpening(w,Point(left,low),Point(right,high)).Id;
                if(tx.Commit()!=TransactionStatus.Committed) throw new InvalidOperationException("Revit 未提交洞口");
            }
            if(!(doc.GetElement(openingId) is Opening op) || op.Host?.Id!=w.Id || !op.IsRectBoundary ||
                WindowCut.Volume(w,probe)>expected*1e-5) throw new InvalidOperationException("未切透或宿主不符");
            if(group.Assimilate()!=TransactionStatus.Committed) throw new InvalidOperationException("事务组未提交");
            return new {committed=true,wallId=id,openingId=openingId.Value,verified=true};
        }
        catch {if(group.GetStatus()==TransactionStatus.Started) group.RollBack();throw;}
    }
}
