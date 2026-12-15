using System;
using System.Collections.Generic;
using System.IO;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Web.Script.Serialization;
using Autodesk.Revit.UI;

namespace BimBatch2024;

public sealed class ReferenceCommand
{
    internal string WindowSignature;
    public string Tool { get; set; }
    public Dictionary<string, object> Arguments { get; set; }
}

internal sealed class ReferenceTools
{
    private readonly object sync = new object();
    private object runtime;
    private readonly JavaScriptSerializer serializer = new JavaScriptSerializer { MaxJsonLength = 1048576, RecursionLimit = 48 };

    internal object Catalog(string filter)
    {
        if (filter?.Length > 200) throw new ArgumentException("筛选最长 200 字符。");
        lock(sync)
        {
            var data=(Dictionary<string,object>)serializer.DeserializeObject(Call("Catalog",filter));
            var tools=((object[])data["tools"]).ToList();
            foreach(var entry in WallOpenings.Contracts)
            {
                var name=(string)entry["name"];
                if(string.IsNullOrEmpty(filter)||name.IndexOf(filter,StringComparison.OrdinalIgnoreCase)>=0)
                {
                    entry["mutating"]=name==WallOpenings.Create;
                    entry["requiresTransaction"]=name==WallOpenings.Create;
                    entry["requiresActiveDocument"]=true;
                    entry["category"]="墙洞";
                    tools.Add(entry);
                }
            }
            data["tools"]=tools;data["count"]=tools.Count;data["total"]=Convert.ToInt32(data["total"])+3;
            return data;
        }
    }

    private Dictionary<string, Dictionary<string, object>> catalogueByName;

    internal string ForPrompt(string prompt)
    {
        var names = SuggestedTools(prompt).ToList();
        if (names.Count==0 && (prompt.Trim().Length<2 || prompt.Length>80)) return null;
        lock (sync)
        {
            if (catalogueByName == null)
            {
                var payload = (Dictionary<string, object>)serializer.DeserializeObject(Call("Catalog", ""));
                catalogueByName = ((object[])payload["tools"]).Cast<Dictionary<string, object>>()
                    .ToDictionary(entry => (string)entry["name"], StringComparer.OrdinalIgnoreCase);
            }
            foreach (var local in BeamLayout.Contracts.Concat(WindowCut.Contracts).Concat(WallOpenings.Contracts)) catalogueByName[(string)local["name"]] = local;
            if (names.Count==0)
                names.AddRange(catalogueByName.Where(p=>p.Key.IndexOf(prompt.Trim(),StringComparison.OrdinalIgnoreCase)>=0 ||
                    ((string)p.Value["description"]??"").IndexOf(prompt.Trim(),StringComparison.OrdinalIgnoreCase)>=0).Select(p=>p.Key).Take(12));
            var selected = new List<object>();
            var length = 0;
            foreach (var name in names)
            {
                if (!catalogueByName.TryGetValue(name, out var tool)) continue;
                var contract = new { name, description = tool["description"], schema = tool["schema"], approvalRequired = tool["approvalRequired"] };
                var cost = serializer.Serialize(contract).Length;
                if (cost + length > 12000) continue;
                selected.Add(contract);
                length += cost;
            }
            return selected.Count == 0 ? null : serializer.Serialize(selected);
        }
    }

    internal static IEnumerable<string> SuggestedTools(string prompt)
    {
        var names = System.Text.RegularExpressions.Regex.Matches(prompt, @"\b[a-z]+(?:_[a-z0-9]+)+\b")
            .Cast<System.Text.RegularExpressions.Match>().Select(match => match.Value).Take(10).ToList();
        void Add(string terms, params string[] tools)
        {
            if (terms.Split('|').Any(term => prompt.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0))
                names.AddRange(tools);
        }
        Add("窗|洞|凸窗|嵌板|墙线|共线|同位置|跨层墙|window|opening",WallOpenings.Estimate,WallOpenings.Related,WallOpenings.Create);
        Add("窗|开洞|洞口|切墙|穿墙|遮挡|切透|window|opening", "inspect_window_cut","cut_adjacent_wall","filter_elements","get_element_geometry","query_parameter_info");
        Add("梁|框架|beam|framing", "preview_beam_layout","replicate_beam_layout","filter_elements","get_element_location","create_beam","get_all_levels");
        Add("柱|复制|楼层|标高|层|column", "filter_elements","get_all_levels","get_element_geometry","copy_element");
        Add("屋顶|屋盖|坡屋面|roof", "create_roof_profile", "create_extrusion_roof", "modify_roof", "get_roof_types", "get_roof_info");
        Add("楼梯|折返梯|梯段|stairs", "create_stair_layout", "create_stair", "create_stair_type");
        Add("管道|管线|风管|布管|接头|弯头|三通|避让|碰撞|mep|duct", "route_mep_polyline", "create_mep_fitting",
            "get_pipe_types", "get_duct_types", "mep_system_query", "check_collision");
        Add("隔离|只显示|仅显示|临时隐藏|恢复显示|退出隔离|isolate", "temporary_view_control", "get_all_categories", "element_query");
        Add("标注|标签|点标高|点坡度|点坐标|尺寸链|dimension", "create_dimension_by_elements", "create_spot_dimension",
            "start_native_spot_slope", "create_tag", "get_all_tags");
        Add("导出|明细表|出图|export", "export_views_as_dwg", "export_view_images", "export_schedule_to_csv",
            "export_excel", "get_all_views");
        return names.Distinct(StringComparer.OrdinalIgnoreCase);
    }

    internal static string ChatDecision(string input)
    {
        var text = input.Trim().TrimEnd('。', '！', '!', '.').Trim();
        return text switch
        {
            "确认" or "确认执行" or "执行" or "确定" => "confirm",
            "取消" or "取消提案" or "取消执行" => "cancel",
            _ => null
        };
    }

    internal static string Describe(ReferenceCommand request)
    {
        var args = request.Arguments ?? new Dictionary<string, object>();
        if (request.Tool.Equals("temporary_view_control", StringComparison.OrdinalIgnoreCase) && args.TryGetValue("action", out var action))
        {
            var view = args.TryGetValue("viewId", out var id) ? $" · 视图 {id}" : "";
            if (action is string name && name == "RESET") return "恢复临时隐藏和隔离" + view;
            var targets = args.TryGetValue("category_names", out var names) ? string.Join("、", ((IEnumerable)names).Cast<object>())
                : args.TryGetValue("element_ids", out var ids) ? ids is IEnumerable series ? $"{series.Cast<object>().Count()} 个构件" : $"构件 {ids}"
                : args.TryGetValue("cacheId", out var cache) ? $"查询缓存 {cache}" : "当前目标";
            return (action.ToString().StartsWith("HIDE", StringComparison.Ordinal) ? "临时隐藏 " : "临时隔离 ") + targets + view;
        }
        var json = new JavaScriptSerializer { MaxJsonLength = 1048576 }.Serialize(args);
        return $"{request.Tool} · 参数 " + (json.Length <= 700 ? json : json.Substring(0, 700) + "…（完整参数见任务明细）");
    }

    internal string SidebarDrawing(UIApplication app,string args)=>Call("InvokeSidebar",app,args);

    internal string Inspect(ReferenceCommand request)
    {
        if(request==null)throw new BridgeCallException("invalid_arguments","缺少 reference");
        Name(request);
        if (WallOpenings.Local(request.Tool)) return WallOpenings.Inspect(request);
        if (WindowCut.Local(request.Tool)) return WindowCut.Inspect(request);
        if (BeamLayout.IsLocal(request.Tool)) return BeamLayout.Inspect(request);
        lock (sync) return Call("Inspect", Name(request), SerializeArguments(request));
    }

    internal object Invoke(UIApplication app, ReferenceCommand request, bool approval)
    {
        var toolName=Name(request);
        if (WallOpenings.Local(request.Tool)) return WallOpenings.Run(app.ActiveUIDocument.Document,request,approval);
        if (WindowCut.Local(request.Tool)) return WindowCut.Run(app.ActiveUIDocument.Document,request,approval);
        if (BeamLayout.IsLocal(request.Tool)) return BeamLayout.Run(app.ActiveUIDocument.Document, request, approval);
        string arguments;
        lock (sync) arguments = SerializeArguments(request);
        var json = Call("Invoke", app, Name(request), arguments, approval);
        lock(sync){
            var result=serializer.DeserializeObject(json);
            if(result is Dictionary<string,object> envelope && envelope.TryGetValue("data",out var data)&&data is Dictionary<string,object> legacy){
                var doc=app.ActiveUIDocument.Document;
                if(toolName=="get_element_geometry" && legacy.TryGetValue("elementId",out var key)){
                    var geo=NativeQueries.Geometry(doc,Convert.ToInt64(key));
                    foreach(var field in typeof(GeometryRecord).GetFields())legacy[field.Name]=field.GetValue(geo);
                }
                if(toolName=="get_all_grids"&&legacy.TryGetValue("grids",out var list)){
                    foreach(Dictionary<string,object> item in (IEnumerable)list)
                        item["curveMm"]=NativeQueries.Geometry(doc,Convert.ToInt64(item["id"])).curveMm;
                }
            }
            return result;
        }
    }

    private static string Name(ReferenceCommand request)
    {
        if (string.IsNullOrWhiteSpace(request?.Tool) || request.Tool.Length > 120) throw new ArgumentException("需要有效的工具名。");
        return request.Tool.Trim();
    }

    internal static string Canonical(ReferenceCommand request) => new JavaScriptSerializer { MaxJsonLength = 1048576 }.Serialize(
        new object[] { Name(request).ToLowerInvariant(), CanonicalValue(request.Arguments ?? new Dictionary<string, object>()) });

    private static object CanonicalValue(object value)
    {
        if (value is Dictionary<string, object> map)
        {
            var sorted = new SortedDictionary<string, object>(StringComparer.Ordinal);
            foreach (var item in map) sorted.Add(item.Key, CanonicalValue(item.Value));
            return sorted;
        }
        if (value is IEnumerable array && !(value is string)) return array.Cast<object>().Select(CanonicalValue).ToArray();
        return value;
    }

    private string SerializeArguments(ReferenceCommand request) =>
        serializer.Serialize(request.Arguments ?? new Dictionary<string, object>());

    private string Call(string method, params object[] args)
    {
        object instance;
        lock (sync)
        {
            if (runtime == null)
            {
                var root = Path.GetDirectoryName(typeof(ReferenceTools).Assembly.Location);
                var path = Path.Combine(root, "ReferenceRuntime", "BimBatch2024.Reference.dll");
                if (!File.Exists(path)) throw new BridgeCallException("reference_runtime_missing", "请安装带 2027 工具运行时的完整包。");
                ReferenceAssemblyResolver.Attach(Path.GetDirectoryName(path));
                var assembly = Assembly.LoadFrom(path);
                runtime = Activator.CreateInstance(assembly.GetType("ReVitAI.Bridge.ReferenceRuntime", true));
            }
            instance = runtime;
        }
        try { return (string)instance.GetType().GetMethod(method).Invoke(instance, args); }
        catch (TargetInvocationException ex) when (ex.InnerException != null)
        {
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }
}
