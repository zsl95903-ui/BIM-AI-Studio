using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using Map=System.Collections.Generic.Dictionary<string,object>;
namespace BimBatch2024;
internal sealed partial class RevitWorkbenchHost
{
    private readonly Dictionary<string,long> revisions=new Dictionary<string,long>();
    internal void Changed(object sender,DocumentChangedEventArgs a){
        var doc=a.GetDocument();
        foreach(var entry in documents.Where(x=>x.Doc.IsValidObject&&x.Doc.Equals(doc))){
            revisions.TryGetValue(entry.Token,out var n);revisions[entry.Token]=n+1;
        }
    }
    string Stamp(string token)=>revisions.TryGetValue(token,out var n)?n.ToString():"0";
    internal Task<SidebarPlan> PlanTask(SidebarIntent plan,string bound=null,string payload=null)=>Queue(app=>{
        var ui=app.ActiveUIDocument??throw new ArgumentException("请打开项目。");
        var doc=ui.Document;
        if(bound!=null)RequireDocument(app,bound);
        var token=DocumentToken(doc);
        return SidebarEngine.Prepare(doc,ui.ActiveView,ui.Selection.GetElementIds().Select(i=>i.Value).ToArray(),plan,token,Stamp(token),payload);
    });
    internal Task<string> RunTask(SidebarPlan plan,CancellationToken ct)=>Queue(app=>{
        var doc=RequireDocument(app,plan.Token);
        var ui=app.ActiveUIDocument;
        if((plan.Intent.Kind=="cut"||plan.Intent.Kind=="join")&&!ui.Selection.GetElementIds().Select(i=>i.Value).SequenceEqual(plan.Selection))
            throw new ArgumentException("所选构件发生变化，请重新检查。");
        return SidebarEngine.Execute(doc,ui.ActiveView,plan,DocumentToken(doc),Stamp(plan.Token),ct,
            args=>reference.SidebarDrawing(app,args));
    });
}

internal static class SidebarEngine
{
    static JavaScriptSerializer Json()=>new JavaScriptSerializer{MaxJsonLength=1048576};
    static Map MapOf(object x)=>Json().Deserialize<Map>(Json().Serialize(x));
    static ReferenceCommand Cmd(string name,Map args)=>new ReferenceCommand{Tool=name,Arguments=args};
    internal static SidebarPlan Prepare(Document d,View view,long[] selection,SidebarIntent intent,string token,string stamp,string payload=null)
    {
        var p=new SidebarPlan{Intent=intent,Token=token,View=view.Id.Value,Selection=selection,Stamp=stamp};
        switch(intent.Kind){
        case "joints":
        case "join":
            var report=FloorBeamCheck.Inspect(d,selection);
            if(intent.ReverseCut){
                p.Pairs=report.Where(x=>selection.Contains(x.floor)&&selection.Contains(x.beam)&&(x.state=="overlap"||x.state=="unknown")).ToList();
                if(selection.Length!=2||p.Pairs.Count!=1)throw new ArgumentException("请精确选中一块楼板和一根尚未接合、包围盒相交的梁。");
                p.Count=1;
                p.Summary="反向接合 · "+p.Pairs[0]+"。将切换剪切顺序，可能改变净体积。"+(p.Pairs[0].state=="unknown"?"实体交集未能计算。":"")+"请核对后确认，提交后复查剖面。";
                break;
            }
            p.Pairs=report.Where(x=>x.state=="overlap").ToList();
            p.Count=p.Pairs.Count;
            p.Summary=(selection.Length==0?"全项目":"仅所选构件相关")+" · "+FloorBeamCheck.Describe(report);
            break;
        case "drawing":
            p.Payload=payload;
            p.Count=DrawingGuard.Validate(payload);
            p.Summary="图纸计划 · "+p.Count+" 项新建，整批一次确认。参数单位 mm。\n"+payload;
            break;
        case "isolate":
        case "restore":
            if(!view.CanUseTemporaryVisibilityModes())throw new ArgumentException("该视图不支持临时隔离。");
            if(intent.Kind=="restore"){p.Summary="清除当前视图临时隐藏和隔离";break;}
            var cats=new List<BuiltInCategory>();
            if(intent.Beams)cats.Add(BuiltInCategory.OST_StructuralFraming);
            if(intent.Columns)cats.Add(BuiltInCategory.OST_StructuralColumns);
            p.Ids=new FilteredElementCollector(d,view.Id).WherePasses(new ElementMulticategoryFilter(cats)).WhereElementIsNotElementType()
                .OfType<FamilyInstance>().Where(f=>f.Category.Id.Value==(long)BuiltInCategory.OST_StructuralColumns||f.StructuralType==StructuralType.Beam)
                .Select(f=>f.Id.Value).ToArray();
            p.Count=p.Ids.Length;
            if(p.Count==0)throw new ArgumentException("当前视图未找到目标构件。");
            p.Summary="临时隔离 · "+view.Name+" · "+p.Count+" 个构件";
            break;
        case "copy":
            var levels=new FilteredElementCollector(d).OfClass(typeof(Level)).Cast<Level>().ToArray();
            long Resolve(string name)=>levels.SingleOrDefault(l=>string.Equals(l.Name,name,StringComparison.OrdinalIgnoreCase))?.Id.Value
                ??throw new ArgumentException("找不到精确标高 "+name);
            foreach(var target in intent.Targets){
                var args=new Map{{"sourceLevelId",Resolve(intent.Source)},{"targetLevelId",Resolve(target)}};
                var pre=MapOf(BeamLayout.Run(d,Cmd("preview_beam_layout",args),false));
                args["fingerprint"]=pre["fingerprint"];
                p.Count+=Convert.ToInt32(pre["count"]);
                p.Steps.Add(Cmd("replicate_beam_layout",args));
            }
            if(p.Count>1000)throw new ArgumentException("请分批复制，每批最多 1000 根。");
            p.Summary=intent.Source+" → "+string.Join("、",intent.Targets)+" · 按原位置、类型和相对高度新建 "+p.Count+" 根直梁，新梁两端禁用自动连接以保持端点。";
            break;
        case "inspect":
        case "cut":
            if(selection.Length!=1)throw new ArgumentException("请仅选中一扇窗。");
            var win=selection[0];
            var estimate=MapOf(WallOpenings.Run(d,Cmd(WallOpenings.Estimate,new Map{{"windowId",win}}),false));
            string Dim(string key)=>estimate.TryGetValue(key,out var v)&&v!=null?v.ToString():"未知";
            var dims=$"粗略洞口 {Dim("roughWidth")} × {Dim("roughHeight")}，族尺寸 {Dim("familyWidth")} × {Dim("familyHeight")}，投影包络 {Dim("projectedWidthMm")} × {Dim("projectedHeightMm")} mm。以粗略洞口核对门窗表，盖板和贴面另计。\n";

            var preview=Cmd(WindowCut.Preview,new Map{{"windowId",win}});
            Map data;
            try{data=MapOf(WindowCut.Run(d,preview,false));}
            catch(Exception ex) when(ex is ArgumentException||ex is Autodesk.Revit.Exceptions.InvalidOperationException){
                preview.Tool=WallOpenings.Estimate;

                var query=Cmd(WallOpenings.Related,new Map{{"windowId",win},{"wallId",estimate["wallId"]}});
                p.Summary=dims+"没有可核实的宿主剪切，未写入。以下仅为同线墙估算。\n"+Json().Serialize(WallOpenings.Run(d,query,false));
                break;
            }
            var walls=((IEnumerable)data["walls"]).Cast<Map>().ToArray();
            foreach(var row in walls.Where(w=>w["eligible"] is true&&w["structural"] is false)){
                var c=Cmd(WindowCut.Cut,new Map{{"windowId",win},{"wallId",row["wallId"]}});
                c.WindowSignature=(string)row["signature"];p.Steps.Add(c);
            }
            p.Count=p.Steps.Count;
            if(p.Count>12)throw new ArgumentException("候选过多，请核实墙体。");
            p.Summary=dims+$"窗 {win} · 宿主 {data["hostId"]} · 残留 {data["hostBlockedPercent"]}% · 剪切检测范围 {data["widthMm"]} × {data["heightMm"]} mm。"+
                "\n相邻墙（检测范围内残留比例，不代表净洞遮挡，局部需复核） "+string.Join("、",walls.Select(w=>w["wallId"]+" ("+w["blockedPercent"]+"%)"))+
                (p.Count==0?"\n无符合条件的非结构邻墙，未写入。":"\n可补洞的非结构墙 "+string.Join("、",p.Steps.Select(x=>x.Arguments["wallId"]))+"。独立洞口不随窗移动。");
            break;
        default:throw new ArgumentException("未知任务");
        }
        return p;
    }
    internal static string Execute(Document d,View view,SidebarPlan p,string token,string stamp,CancellationToken ct,Func<string,string> drawing=null)
    {
        ct.ThrowIfCancellationRequested();
        p.Claim(token,view.Id.Value,stamp);
        if(p.Intent.ReadOnly||d.IsReadOnly||d.IsFamilyDocument||d.IsModifiable)throw new InvalidOperationException("当前任务或文档不可写入。");
        var ids=new List<long>();
        using var group=new TransactionGroup(d,"BIM · "+p.Intent.Kind);
        if(group.Start()!=TransactionStatus.Started)throw new InvalidOperationException("事务组未启动。");
        try{
            if(p.Intent.Kind=="join")FloorBeamCheck.Apply(d,p.Pairs,ct,p.Intent.ReverseCut);
            else if(p.Intent.Kind=="restore"||p.Intent.Kind=="isolate"){
                var mode=TemporaryViewMode.TemporaryHideIsolate;
                bool on=p.Intent.Kind=="isolate";
                if(on&&view.IsTemporaryHideIsolateActive())throw new ArgumentException("已有临时隐藏或隔离，请先恢复显示。");
                using var tx=new Transaction(d,"临时视图");
                tx.Start();
                if(on)view.IsolateElementsTemporary(p.Ids.Select(x=>new ElementId(x)).ToList());
                else if(view.IsTemporaryHideIsolateActive())view.DisableTemporaryViewMode(mode);
                if(tx.Commit()!=TransactionStatus.Committed||view.IsTemporaryHideIsolateActive()!=on||
                    on&&p.Ids.Any(x=>!view.IsElementVisibleInTemporaryViewMode(mode,new ElementId(x))))
                    throw new InvalidOperationException("临时视图核验失败。");
            }else if(p.Intent.Kind=="drawing"){
                var result=Json().Deserialize<Map>(drawing(p.Payload));
                if(!(result["committed"] is true)||!(result["hadFailures"] is false)||Convert.ToInt32(result["operationCount"])!=p.Count)
                    throw new InvalidOperationException("图纸计划未完整执行。");
                foreach(Map row in (IEnumerable)result["results"]){
                    var data=(Map)row["data"];
                    ids.Add(Convert.ToInt64(data.TryGetValue("wallId",out var w)?w:data["floorId"]));
                }
            }else{
                foreach(var c in p.Steps){
                    ct.ThrowIfCancellationRequested();
                    if(c.Tool=="replicate_beam_layout"){
                        var receipt=MapOf(BeamLayout.Run(d,c,true,true));
                        ids.AddRange(((IEnumerable)receipt["created"]).Cast<object>().Select(x=>Convert.ToInt64(x)));
                    }else if(c.Tool==WindowCut.Cut){
                        var receipt=MapOf(WindowCut.Run(d,c,true));
                        if(!(receipt["verified"] is true))throw new InvalidOperationException("洞口核验失败");
                        ids.Add(Convert.ToInt64(receipt["openingId"]));
                    }else throw new ArgumentException("任务没有授权该动作");
                }
            }
            if(p.Intent.Kind!="join"&&p.Intent.Kind!="isolate"&&(ids.Distinct().Count()!=p.Count||ids.Any(id=>d.GetElement(new ElementId(id))==null)))
                throw new InvalidOperationException("创建数量或 ID 不符。");
            ct.ThrowIfCancellationRequested();
            var receiptText="已核验 · "+p.Count+" 项"+(p.Intent.Kind=="copy"?"，新梁保留轴线，端部未自动连接":"")+(ids.Count==0?"":" · 新建 ID "+string.Join("、",ids.Take(8))+(ids.Count>8?" 等":""));
            if(group.Assimilate()!=TransactionStatus.Committed)throw new InvalidOperationException("未确认提交。");
            return receiptText;
        }catch(Exception e){
            bool rollback=group.GetStatus()==TransactionStatus.Started&&group.RollBack()==TransactionStatus.RolledBack;
            throw new InvalidOperationException((rollback?"整批已回滚。":"状态未确认，禁止重发，请先读回。")+e.Message,e);
        }
    }
}