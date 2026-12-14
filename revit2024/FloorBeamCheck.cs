using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading;

namespace BimBatch2024;
internal static class FloorBeamCheck {
    internal sealed class Pair {
        public long floor,beam;
        public string level,state;
        public double beamTop,slabTop;
        public override string ToString()=>level+" · 板 "+floor+" / 梁 "+beam;
    }
    internal static IEnumerable<Solid> Bodies(GeometryElement geometry){
        if(geometry==null)yield break;
        foreach(var item in geometry){
            if(item is Solid s && s.Faces.Size>0 && s.Volume>1e-8)yield return s;
            if(item is GeometryInstance inst)foreach(var child in Bodies(inst.GetInstanceGeometry()))yield return child;
        }
    }
    static bool Overlap(Solid[] first,Solid[] second){
        foreach(var a in first)foreach(var b in second){
            using var common=BooleanOperationsUtils.ExecuteBooleanOperation(a,b,BooleanOperationsType.Intersect);
            if(common!=null&&common.Volume>1e-7)return true;
        }
        return false;
    }
    static bool Editable(Element e)=>!e.Pinned&&e.GroupId==ElementId.InvalidElementId&&e.DesignOption==null;
    internal static List<Pair> Inspect(Document d,long[] restrict=null){
        var result=new List<Pair>();
        var ids=new HashSet<long>(restrict??Array.Empty<long>());
        var all=new FilteredElementCollector(d).OfClass(typeof(Floor)).Cast<Floor>().Where(f=>f.DesignOption==null).ToList();
        var opt=new Options{DetailLevel=ViewDetailLevel.Fine};
        var beamSolids=new Dictionary<long,Solid[]>();
        foreach(var floor in all){
            var box=floor.get_BoundingBox(null);
            if(box==null)continue;
            using var outline=new Outline(box.Min,box.Max);
            using var filter=new BoundingBoxIntersectsFilter(outline);
            var list=new FilteredElementCollector(d).OfCategory(BuiltInCategory.OST_StructuralFraming)
                .WhereElementIsNotElementType().WherePasses(filter).OfType<FamilyInstance>()
                .Where(b=>b.StructuralType==StructuralType.Beam && (ids.Count==0||ids.Contains(floor.Id.Value)||ids.Contains(b.Id.Value))).ToArray();
            Solid[] slab=null;
            foreach(var b in list){
                var pair=new Pair{floor=floor.Id.Value,beam=b.Id.Value,level=d.GetElement(floor.LevelId)?.Name,
                    slabTop=Math.Round(box.Max.Z*304.8,2),beamTop=Math.Round(b.get_BoundingBox(null).Max.Z*304.8,2)};
                result.Add(pair);
                try{
                    if(JoinGeometryUtils.AreElementsJoined(d,floor,b)){pair.state="joined";continue;}
                    slab??=Bodies(floor.get_Geometry(opt)).ToArray();
                    if(!beamSolids.TryGetValue(pair.beam,out var solids))beamSolids[pair.beam]=solids=Bodies(b.get_Geometry(opt)).ToArray();
                    if(slab.Length==0||solids.Length==0)pair.state="unknown";
                    else if(!Overlap(slab,solids))pair.state="no_overlap";
                    else pair.state=Editable(floor)&&Editable(b)?"overlap":"restricted";
                }catch(Exception){pair.state="unknown";}
            }
        }
        return result;
    }
    internal static string Describe(List<Pair> all){
        var targets=all.Where(p=>p.state=="overlap").ToArray();
        return $"梁板接合 · 已接合 {all.Count(p=>p.state=="joined")} 对，实体相交待接合 {targets.Length} 对，受限或未判定 {all.Count(p=>p.state=="unknown"||p.state=="restricted")} 对。仅检查包围盒相交的梁和板，不推断设计高差。"+
            (targets.Length==0?"":"\n"+string.Join("\n",targets.Take(150).Select(p=>p.ToString())))+
            (targets.Length>150?"\n超过 150 对，请分批选择。":"");
    }
    internal sealed class RejectFailure:IFailuresPreprocessor{
        public string reason;
        public FailureProcessingResult PreprocessFailures(FailuresAccessor a){
            var rows=a.GetFailureMessages();
            if(rows.Count==0)return FailureProcessingResult.Continue;
            reason=string.Join("、",rows.Select(x=>x.GetDescriptionText()+" ["+string.Join(",",x.GetFailingElementIds())+"]"));
            return FailureProcessingResult.ProceedWithRollBack;
        }
    }
    internal static void Apply(Document d,IList<Pair> pairs,CancellationToken ct,bool reverse=false){
        if(reverse&&pairs.Count!=1)throw new ArgumentException("反向接合仅支持一对。");
        if(pairs.Count<1||pairs.Count>150)throw new ArgumentException("每次选择 1–150 对。");
        using var tx=new Transaction(d,"框架梁与楼板接合");
        tx.Start();
        var check=new RejectFailure();
        tx.SetFailureHandlingOptions(tx.GetFailureHandlingOptions().SetFailuresPreprocessor(check).SetClearAfterRollback(true));
        foreach(var p in pairs){
            ct.ThrowIfCancellationRequested();
            var f=d.GetElement(new ElementId(p.floor)) as Floor;
            var beam=d.GetElement(new ElementId(p.beam)) as FamilyInstance;
            if((p.state!="overlap"&&!(reverse&&p.state=="unknown"))||f==null||beam==null||beam.StructuralType!=StructuralType.Beam||!Editable(beam)||!Editable(f))
                throw new ArgumentException("配对已变化，请重新检查。");
            if(JoinGeometryUtils.AreElementsJoined(d,f,beam))throw new ArgumentException("配对已接合，请重新检查。");
            JoinGeometryUtils.JoinGeometry(d,f,beam);
            if(reverse)JoinGeometryUtils.SwitchJoinOrder(d,f,beam);
        }
        if(tx.Commit()!=TransactionStatus.Committed)throw new InvalidOperationException("接合未提交 "+check.reason);
        foreach(var p in pairs)if(!JoinGeometryUtils.AreElementsJoined(d,d.GetElement(new ElementId(p.floor)),d.GetElement(new ElementId(p.beam))))
            throw new InvalidOperationException("接合回读不符 "+p);
    }
}