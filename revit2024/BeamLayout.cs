using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace BimBatch2024;
internal static class BeamLayout
{
    const string Preview="preview_beam_layout", Copy="replicate_beam_layout";
    internal static bool IsLocal(string name)=>name==Preview || name==Copy;
    internal static IEnumerable<Map> Contracts
    {
        get
        {
            foreach(var name in new[]{Preview,Copy})
            {
                var props=new Map{{"sourceLevelId",new {type="integer"}},{"targetLevelId",new {type="integer"}}};
                if(name==Copy) props.Add("fingerprint",new {type="string"});
                yield return new Map{{"name",name},{"description",name==Preview?"预览两层间全部直线结构梁的原位复制，返回类型、数量及签名":"按预览签名复制整层直线梁，保持平面位置、类型和相对偏移。目标存在重合梁时停止。"},
                    {"approvalRequired",name==Copy},{"schema",new {type="object",properties=props,required=props.Keys.ToArray(),additionalProperties=false}}};
            }
        }
    }
    internal static void CheckLevels(string prompt,string source,string target)
    {
        var text=System.Text.RegularExpressions.Regex.Replace(prompt.ToUpperInvariant(),@"(?<![0-9])([0-9]+)\s*[层楼]","$1F");
        for(int i=1;i<=9;i++) text=text.Replace("一二三四五六七八九"[i-1]+"层",i+"F");
        var floors=System.Text.RegularExpressions.Regex.Matches(text,@"(?<![0-9])([0-9]+)F").Cast<System.Text.RegularExpressions.Match>().Select(m=>m.Value).Distinct().ToArray();
        if(floors.Any(f=>f!=source.ToUpperInvariant() && f!=target.ToUpperInvariant()) ||
            text.Contains("屋面") && source!="屋面" && target!="屋面" ||
            text.Contains("屋顶") && source!="屋顶" && target!="屋顶" ||
            text.Contains("屋面") && floors.Length==1 && target!="屋面" &&
            System.Text.RegularExpressions.Regex.IsMatch(text,@"(到|至|在)屋面|屋面层?.*(照搬|参考|按照)"))
            throw new ArgumentException($"所选标高 {source} → {target} 与原指令不符，请核对项目标高名称和 ID。");
    }

    static long Id(Map args,string key)
    {
        if(args==null || !args.TryGetValue(key,out var val) || !(val is int || val is long) || Convert.ToInt64(val)<=0)
            throw new ArgumentException("缺少有效标高 ID "+key);
        return Convert.ToInt64(val);
    }
    internal static string Inspect(ReferenceCommand cmd)
    {
        var args=cmd.Arguments;
        if(Id(args,"sourceLevelId")==Id(args,"targetLevelId")) throw new ArgumentException("源层与目标层相同");
        if(args.Count!=(cmd.Tool==Copy?3:2) || cmd.Tool==Copy && (!args.TryGetValue("fingerprint",out var fp) || !(fp is string hash) || hash.Length!=64))
            throw new ArgumentException("请按预览返回的签名和标高提交");
        return cmd.Tool==Copy?"{\"approvalRequired\":true}":"{\"approvalRequired\":false}";
    }
    internal static object Run(Document doc,ReferenceCommand cmd,bool approved,bool preserveAxes=false)
    {
        Inspect(cmd);
        Level LevelOf(string key)=>doc.GetElement(new ElementId(Id(cmd.Arguments,key))) as Level ?? throw new ArgumentException("标高不存在");
        var src=LevelOf("sourceLevelId");
        var dst=LevelOf("targetLevelId");
        var delta=XYZ.BasisZ*(dst.ProjectElevation-src.ProjectElevation);
        if(delta.GetLength()<1e-6) throw new ArgumentException("两层高度相同");
        var all=new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_StructuralFraming)
            .WhereElementIsNotElementType().OfType<FamilyInstance>().Where(b=>b.StructuralType==StructuralType.Beam).ToArray();
        long Ref(FamilyInstance b)
        {
            var level=b.get_Parameter(BuiltInParameter.INSTANCE_REFERENCE_LEVEL_PARAM)?.AsElementId();
            return level!=null && level!=ElementId.InvalidElementId ? level.Value : b.LevelId.Value;
        }
        var beams=all.Where(b=>Ref(b)==src.Id.Value).OrderBy(b=>b.Id.Value).ToArray();
        if(beams.Length==0 || beams.Length>1000) throw new ArgumentException($"源层梁数 {beams.Length}，每次支持 1 至 1000 根");
        Line Axis(FamilyInstance b)=>(b.Location as LocationCurve)?.Curve as Line;
        var systems=new HashSet<long>(new FilteredElementCollector(doc).OfClass(typeof(BeamSystem)).Cast<BeamSystem>().SelectMany(s=>s.GetBeamIds()).Select(id=>id.Value));
        if(beams.Any(b=>Axis(b)==null || b.GroupId!=ElementId.InvalidElementId || b.Pinned || b.DesignOption!=null || systems.Contains(b.Id.Value)))
            throw new ArgumentException("存在曲梁、组、锁定梁、设计选项或梁系统，请先单独处理");
        bool Same(XYZ a,XYZ b)=>a.DistanceTo(b)<0.001;
        var others=all.Where(b=>Ref(b)!=src.Id.Value && Axis(b)!=null).Select(Axis).ToArray();
        foreach(var beam in beams)
        {
            var start=Axis(beam).GetEndPoint(0)+delta;
            var end=Axis(beam).GetEndPoint(1)+delta;
            if(others.Any(l=>Same(start,l.GetEndPoint(0)) && Same(end,l.GetEndPoint(1)) || Same(start,l.GetEndPoint(1)) && Same(end,l.GetEndPoint(0))))
                throw new ArgumentException("目标位置存在重合梁，已停止整批复制");
        }
        var snapshot=new JavaScriptSerializer{MaxJsonLength=1048576}.Serialize(new {source=src.UniqueId,target=dst.UniqueId,src.ProjectElevation,z=dst.ProjectElevation,
            items=beams.Select(b=>new {b.UniqueId,b.VersionGuid,type=b.Symbol.UniqueId,version=b.Symbol.VersionGuid,
                ends=new[]{0,1}.Select(i=>Axis(b).GetEndPoint(i)).Select(p=>new[]{p.X,p.Y,p.Z})})});
        using var sha=SHA256.Create();
        var fingerprint=BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(snapshot))).Replace("-","");
        if(cmd.Tool==Preview) return new {source=src.Name,target=dst.Name,count=beams.Length,fingerprint,
            types=beams.GroupBy(b=>b.Symbol.Id.Value).Select(g=>new {typeId=g.Key,name=g.First().Symbol.FamilyName+" / "+g.First().Name,count=g.Count()})};
        if(!approved || !fingerprint.Equals((string)cmd.Arguments["fingerprint"],StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("审批或预览签名无效，请重新预览");
        // Snapshot immutable axes before Revit can re-evaluate joins.
        var lines=beams.Select(b=>Line.CreateBound(Axis(b).GetEndPoint(0)+delta,Axis(b).GetEndPoint(1)+delta)).ToArray();
        var types=beams.Select(b=>b.GetTypeId().Value).ToArray();
        var created=new List<ElementId>();
        using var group=new TransactionGroup(doc,"跨层布置结构梁");
        if(group.Start()!=TransactionStatus.Started) throw new InvalidOperationException("无法启动梁事务组");
        long current=0;
        try
        {
            using(var tx=new Transaction(doc,"在目标标高创建结构梁"))
            {
                if(tx.Start()!=TransactionStatus.Started) throw new InvalidOperationException("事务未启动");
                for(int i=0;i<beams.Length;i++)
                {
                    var b=beams[i];
                    current=b.Id.Value;
                    var copy=doc.Create.NewFamilyInstance(lines[i],b.Symbol,dst,StructuralType.Beam)
                        ?? throw new InvalidOperationException("目标标高创建失败");
                    if(preserveAxes){
                        // Sidebar layout replication preserves explicit endpoints on new instances only.
                        StructuralFramingUtils.DisallowJoinAtEnd(copy,0);
                        StructuralFramingUtils.DisallowJoinAtEnd(copy,1);
                    }
                    created.Add(copy.Id);
                }
                doc.Regenerate();
                for(int i=0;i<beams.Length;i++)
                {
                    current=beams[i].Id.Value;
                    var copy=(FamilyInstance)doc.GetElement(created[i]);
                    Transfer(beams[i],copy);
                    // Offset parameters are relative to the target datum. Never add delta twice.
                    for(int end=0;end<2;end++)
                    {
                        var parameter=copy.get_Parameter(end==0?BuiltInParameter.STRUCTURAL_BEAM_END0_ELEVATION:BuiltInParameter.STRUCTURAL_BEAM_END1_ELEVATION);
                        var height=lines[i].GetEndPoint(end).Z-dst.ProjectElevation;
                        if(parameter!=null && !parameter.IsReadOnly && Math.Abs(parameter.AsDouble()-height)>1e-8 && !parameter.Set(height))
                            throw new InvalidOperationException($"无法设置端点 {end} 偏移");
                    }
                }
                doc.Regenerate();
                Verify("再生成后");
                current=0;
                if(tx.Commit()!=TransactionStatus.Committed) throw new InvalidOperationException("子事务未提交");
            }
            Verify("子事务提交后");
            current=0;
            if(group.Assimilate()!=TransactionStatus.Committed) throw new InvalidOperationException("事务组未提交");
            return new {committed=true,target=dst.Name,count=created.Count,created=created.Select(id=>id.Value).ToArray()};
        }
        catch(Exception ex)
        {
            var rolled=group.GetStatus()==TransactionStatus.Started && group.RollBack()==TransactionStatus.RolledBack;
            throw new InvalidOperationException((rolled?"整批已回滚。":"请核对事务状态。")+
                (current>0?$"源梁 {current} · ":"")+ex.Message,ex);
        }

        void Verify(string phase)
        {
            for(int i=0;i<created.Count;i++)
            {
                current=beams[i].Id.Value;
                if(!(doc.GetElement(created[i]) is FamilyInstance copy)) throw new InvalidOperationException(phase+"目标实例丢失");
                var line=Axis(copy);
                if(line==null) throw new InvalidOperationException(phase+"目标轴线不是直线");
                var a=line.GetEndPoint(0)-lines[i].GetEndPoint(0);
                var b=line.GetEndPoint(1)-lines[i].GetEndPoint(1);
                var error=Mismatch(dst.Id.Value,Ref(copy),types[i],copy.GetTypeId().Value,
                    new[]{a.X,a.Y,a.Z,b.X,b.Y,b.Z});
                if(error!=null) throw new InvalidOperationException(phase+" · "+error);
                if(copy.Host is Level host && host.Id.Value!=dst.Id.Value)
                    throw new InvalidOperationException($"{phase} 宿主标高应为 {dst.Id.Value}，实际为 {host.Id.Value}");
            }
        }
    }

    internal static string Mismatch(long level,long actualLevel,long type,long actualType,double[] diff)
    {
        var issues=new List<string>();
        if(level!=actualLevel) issues.Add($"标高应为 {level}，实际 {actualLevel}");
        if(type!=actualType) issues.Add($"类型应为 {type}，实际 {actualType}");
        for(int j=0;j<6;j+=3)
        {
            var d=diff.Skip(j).Take(3).ToArray();
            if(d.Sum(v=>v*v)<0.001*0.001) continue;
            issues.Add((j==0?"起点":"终点")+" ΔXYZ (mm) = "+string.Join(", ",d.Select(v=>(v*304.8).ToString("0.###"))));
        }
        return issues.Count==0?null:string.Join("；",issues);
    }

    static void Transfer(FamilyInstance source,FamilyInstance target)
    {
        // Revit 2024 built-in parameters. Do not duplicate marks, GUIDs or join attachments.
        var fields=new[]{BuiltInParameter.STRUCTURAL_MATERIAL_PARAM,BuiltInParameter.INSTANCE_STRUCT_USAGE_PARAM,
            BuiltInParameter.CLEAR_COVER_TOP,BuiltInParameter.CLEAR_COVER_BOTTOM,BuiltInParameter.CLEAR_COVER_OTHER,
            BuiltInParameter.STRUCTURAL_BEND_DIR_ANGLE,BuiltInParameter.YZ_JUSTIFICATION,
            BuiltInParameter.Y_JUSTIFICATION,BuiltInParameter.Z_JUSTIFICATION,
            BuiltInParameter.Y_OFFSET_VALUE,BuiltInParameter.Z_OFFSET_VALUE,
            BuiltInParameter.START_Y_JUSTIFICATION,BuiltInParameter.END_Y_JUSTIFICATION,
            BuiltInParameter.START_Z_JUSTIFICATION,BuiltInParameter.END_Z_JUSTIFICATION,
            BuiltInParameter.START_Y_OFFSET_VALUE,BuiltInParameter.END_Y_OFFSET_VALUE,
            BuiltInParameter.START_Z_OFFSET_VALUE,BuiltInParameter.END_Z_OFFSET_VALUE};
        foreach(var field in fields)
        {
            var p=source.get_Parameter(field);
            var q=target.get_Parameter(field);
            if(p==null || !p.HasValue || q==null || p.StorageType!=q.StorageType) continue;
            if(q.IsReadOnly) continue;
            bool ok=p.StorageType switch
            {
                StorageType.Integer=>p.AsInteger()==q.AsInteger() || q.Set(p.AsInteger()),
                StorageType.Double=>Math.Abs(p.AsDouble()-q.AsDouble())<1e-9 || q.Set(p.AsDouble()),
                StorageType.ElementId=>p.AsElementId()==q.AsElementId() || q.Set(p.AsElementId()),
                _=>true
            };
            if(!ok) throw new InvalidOperationException("无法匹配梁参数 "+p.Definition.Name);
        }
    }
}
