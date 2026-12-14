using System;
using System.Linq;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.IFC;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace BimBatch2024;

internal static class WindowCut
{
    internal const string Preview="inspect_window_cut", Cut="cut_adjacent_wall";
    internal static bool IsRepair(string text)=>System.Text.RegularExpressions.Regex.IsMatch(text,@"窗|window",System.Text.RegularExpressions.RegexOptions.IgnoreCase) &&
        System.Text.RegularExpressions.Regex.IsMatch(text,@"没切|未切|切透|挡住|遮挡|补洞|补开|补切|多层墙|穿透|已有窗|现有窗|未穿|没穿|没开洞|未开洞|没挖|没打通|没通");
    internal static bool Local(string name)=>name==Preview || name==Cut;
    internal static IEnumerable<Map> Contracts
    {
        get
        {
            foreach(var name in new[]{Preview,Cut})
            {
                var props=new Map{{"windowId",new {type="integer",description="已有窗实例 ID，不是类型 ID"}}};
                if(name==Cut) props["wallId"]=new {type="integer",description="检查结果中 eligible=true 的非宿主墙"};
                yield return new Map{{"name",name},{"description",name==Preview?
                    "只读检查已有窗实际洞口、宿主残留和附近平行墙遮挡，返回可处理墙 ID。":
                    "仅在用户要求修复时，按刚检查的真实窗洞轮廓给一面相邻墙补开独立矩形洞。每面墙单独确认，不放新窗。"},
                    {"approvalRequired",name==Cut},{"schema",new {type="object",properties=props,required=props.Keys.ToArray(),additionalProperties=false}}};
            }
        }
    }
    internal static long Id(ReferenceCommand cmd,string key)
    {
        if(cmd.Arguments==null || !cmd.Arguments.TryGetValue(key,out var v) || !(v is int || v is long) || Convert.ToInt64(v)<=0)
            throw new ArgumentException("请提供实际构件 ID "+key);
        return Convert.ToInt64(v);
    }
    internal static string Inspect(ReferenceCommand c)
    {
        var win=Id(c,"windowId");
        if(c.Tool==Cut && Id(c,"wallId")==win) throw new ArgumentException("窗与目标墙不能相同");
        if(c.Arguments.Count!=(c.Tool==Cut?2:1)) throw new ArgumentException("只接受窗及目标墙 ID");
        return c.Tool==Preview?"{\"approvalRequired\":false}":"{\"approvalRequired\":true}";
    }
    internal static bool Eligible(double hostFraction,double targetFraction,bool editable)
        =>editable && hostFraction<=0.00001 && targetFraction>=0.99999 && targetFraction<=1.00001;

    static Line Axis(Wall wall)=>(wall.Location as LocationCurve)?.Curve as Line;
    static bool Basic(Wall w)=>w.WallType.Kind==WallKind.Basic && w.CrossSection==WallCrossSection.Vertical && Axis(w)!=null;
    internal static double Volume(Wall wall,Solid probe)
    {
        using var options=new Options{DetailLevel=ViewDetailLevel.Fine};
        using var geo=wall.get_Geometry(options);
        if(geo==null) throw new ArgumentException("无法读取墙实体 "+wall.Id.Value);
        double total=0; int count=0;
        foreach(var obj in geo)
        {
            if(!(obj is Solid s) || s.Volume<=0) continue;
            count++;
            using var hit=BooleanOperationsUtils.ExecuteBooleanOperation(s,probe,BooleanOperationsType.Intersect);
            total+=Math.Abs(hit.Volume);
        }
        if(count==0) throw new ArgumentException("墙实体为空，无法确认 "+wall.Id.Value);
        return total;
    }

    internal static object Run(Document doc,ReferenceCommand c,bool approved)
    {
        Inspect(c);
        var id=Id(c,"windowId");
        var win=doc.GetElement(new ElementId(id)) as FamilyInstance;
        if(win?.Category?.Id.Value!=(long)BuiltInCategory.OST_Windows || !(win.Host is Wall host) || !Basic(host))
            throw new ArgumentException("请选择直线竖直基本墙上的已有窗，幕墙嵌板、弧墙等需单独处理。");
        CurveLoop loop;
        try { loop=ExporterIFCUtils.GetInstanceCutoutFromWall(doc,host,win,out var direction); }
        catch(Autodesk.Revit.Exceptions.InvalidOperationException)
        { throw new ArgumentException("无法从宿主墙提取已有窗的开洞轮廓，请检查该窗族是否实际剪切宿主。"); }
        var edges=loop?.ToArray();
        if(edges==null || edges.Length!=4 || edges.Any(e=>!(e is Line)))
            throw new ArgumentException("宿主没有可确认的矩形切口。请检查族的空心剪切或异形洞，禁止按窗外框猜尺寸。");
        var u=Axis(host).Direction;
        var z=XYZ.BasisZ;
        var n=u.CrossProduct(z).Normalize();
        var pts=edges.Select(e=>e.GetEndPoint(0)).ToArray();
        var origin=pts[0];
        double X(XYZ p)=>(p-origin).DotProduct(u);
        double N(XYZ p)=>(p-origin).DotProduct(n);
        var x0=pts.Min(X); var x1=pts.Max(X);
        var bottom=pts.Min(p=>p.Z); var top=pts.Max(p=>p.Z);
        var area=(x1-x0)*(top-bottom);
        if(area<1e-5 || pts.Any(p=>Math.Abs(N(p))>1e-5) ||
           edges.Cast<Line>().Any(e=>Math.Max(Math.Abs(e.Direction.DotProduct(u)),Math.Abs(e.Direction.Z))<0.99999999))
            throw new ArgumentException("仅支持竖直、与墙平行的矩形洞口。");
        XYZ Point(double x,double y,double h)=>origin+u*x+n*y+z*(h-origin.Z);
        double Depth(Wall w)=>N(Axis(w).GetEndPoint(0));
        Solid Probe(Wall w)
        {
            var d=Depth(w);
            var points=new[]{Point(x0,d,bottom),Point(x1,d,bottom),Point(x1,d,top),Point(x0,d,top)};
            using var profile=new CurveLoop();
            for(int i=0;i<4;i++) profile.Append(Line.CreateBound(points[i]-n*w.Width,points[(i+1)%4]-n*w.Width));
            return GeometryCreationUtilities.CreateExtrusionGeometry(new[]{profile},n,w.Width*2);
        }
        using var hostProbe=Probe(host);
        var hostFraction=Volume(host,hostProbe)/(area*host.Width);
        var results=new List<object>();
        var selected=new Dictionary<long,(Wall wall,string signature)>();
        var gap=300/304.8;
        foreach(var w in new FilteredElementCollector(doc).OfClass(typeof(Wall)).Cast<Wall>())
        {
            if(w.Id==host.Id || !Basic(w) || Math.Abs(Axis(w).Direction.DotProduct(u))<0.99999999 ||
                Math.Abs(Depth(w)-Depth(host))>(host.Width+w.Width)/2+gap) continue;
            var a=X(Axis(w).GetEndPoint(0)); var b=X(Axis(w).GetEndPoint(1));
            if(Math.Max(a,b)<=x0 || Math.Min(a,b)>=x1) continue;
            var box=w.get_BoundingBox(null);
            if(box==null || box.Max.Z<=bottom || box.Min.Z>=top) continue;
            using var probe=Probe(w);
            var fraction=Volume(w,probe)/(area*w.Width);
            if(fraction<1e-5) continue;
            var editable=!w.Pinned && w.GroupId==ElementId.InvalidElementId && !w.IsStackedWallMember &&
                w.DesignOption==null && w.CreatedPhaseId==host.CreatedPhaseId && w.DemolishedPhaseId==ElementId.InvalidElementId &&
                Math.Min(a,b)<x0 && Math.Max(a,b)>x1 && box.Min.Z<bottom && box.Max.Z>top;
            var eligible=Eligible(hostFraction,fraction,editable);
            string signature=null;
            if(eligible)
            {
                using var sha=SHA256.Create();
                var data=string.Join("|",new[]{win.UniqueId,win.VersionGuid.ToString(),host.UniqueId,host.VersionGuid.ToString(),w.UniqueId,w.VersionGuid.ToString(),
                    string.Join(",",pts.SelectMany(p=>new[]{p.X,p.Y,p.Z}).Select(v=>v.ToString("R",System.Globalization.CultureInfo.InvariantCulture)))});
                signature=Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(data)));
                selected.Add(w.Id.Value,(w,signature));
            }
            results.Add(new {wallId=w.Id.Value,w.Name,eligible,signature,blockedPercent=Math.Round(fraction*100,3),structural=w.get_Parameter(BuiltInParameter.WALL_STRUCTURAL_SIGNIFICANT)?.AsInteger()==1});
        }
        if(c.Tool==Preview) return new {windowId=id,hostId=host.Id.Value,cutBottomMm=Math.Round(bottom*304.8,2),cutTopMm=Math.Round(top*304.8,2),widthMm=Math.Round((x1-x0)*304.8,2),heightMm=Math.Round((top-bottom)*304.8,2),
            hostBlockedPercent=Math.Round(hostFraction*100,4),walls=results,scope="本文件相邻300mm内平行直基本墙。仅整幅遮挡可补切，未检查链接、梁柱或幕墙。"};
        var target=Id(c,"wallId");
        if(!approved || !selected.TryGetValue(target,out var item) || item.signature!=c.WindowSignature)
            throw new InvalidOperationException("未确认、墙不适用或窗墙已变化，请重新检查。");
        var wall=item.wall;
        using var verify=Probe(wall);
        using var group=new TransactionGroup(doc,"已有窗补切邻墙");
        if(group.Start()!=TransactionStatus.Started) throw new InvalidOperationException("无法启动事务组");
        try
        {
            ElementId openingId;
            using(var tx=new Transaction(doc,"创建窗洞"))
            {
                if(tx.Start()!=TransactionStatus.Started) throw new InvalidOperationException("无法启动事务");
                var d=Depth(wall);
                var opening=doc.Create.NewOpening(wall,Point(x0,d,bottom),Point(x1,d,top));
                openingId=opening.Id;
                if(tx.Commit()!=TransactionStatus.Committed) throw new InvalidOperationException("洞口事务未提交");
            }
            if(!(doc.GetElement(openingId) is Opening cut) || cut.Host?.Id!=wall.Id || win.Host?.Id!=host.Id ||
                Volume(wall,verify)>area*wall.Width*1e-5 || Volume(host,hostProbe)>area*host.Width*1e-5)
                throw new InvalidOperationException("切后墙体仍遮挡或宿主变化");
            if(group.Assimilate()!=TransactionStatus.Committed) throw new InvalidOperationException("事务组未提交");
            return new {committed=true,windowId=id,wallId=target,openingId=openingId.Value,verified=true};
        }
        catch { if(group.GetStatus()==TransactionStatus.Started) group.RollBack(); throw; }
    }
}
