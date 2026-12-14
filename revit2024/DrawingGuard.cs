using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;
namespace BimBatch2024;
internal static class DrawingGuard{
    internal static int Validate(string payload){
        if(string.IsNullOrWhiteSpace(payload)||payload.Length>24000)throw new ArgumentException("图纸计划为空或过大，请分批。");
        var root=new JavaScriptSerializer().Deserialize<Map>(payload);
        if(root==null||root.Count!=1||!root.TryGetValue("ops",out var raw)||!(raw is IEnumerable ops))throw new ArgumentException("计划只接受 ops 数组。");
        var seen=new HashSet<string>();
        int count=0;
        foreach(var item in ops){
            if(!(item is Map op)||!op.TryGetValue("type",out var t))throw new ArgumentException("缺少操作类型。");
            void Exact(Map m,params string[] keys){
                if(m==null||m.Count!=keys.Length||keys.Any(k=>!m.ContainsKey(k)))throw new ArgumentException("需要字段 "+string.Join(", ",keys));
            }
            double Number(Map m,string key){
                var v=m[key];
                if(!(v is int||v is long||v is decimal||v is double))throw new ArgumentException(key+" 应为数字");
                var x=Convert.ToDouble(v);
                if(double.IsInfinity(x)||double.IsNaN(x))throw new ArgumentException("数值越界");
                return x;
            }
            void Point(object o){var m=o as Map;Exact(m,"x","y");Number(m,"x");Number(m,"y");}
            bool wall=t as string=="create_straight_wall";
            if(wall){
                Exact(op,"type","levelId","wallTypeId","start","end","heightMm");
                Point(op["start"]);Point(op["end"]);
                if(Number(op,"heightMm")<=0)throw new ArgumentException("墙高应为正");
            }else if(t as string=="create_floor_by_profile"){
                Exact(op,"type","levelId","floorTypeId","points");
                if(!(op["points"] is IEnumerable pts))throw new ArgumentException("需要轮廓");
                int n=0;foreach(var v in pts){Point(v);n++;}
                if(n<3||n>200)throw new ArgumentException("轮廓点数须为 3–200");
            }else throw new ArgumentException("仅允许新建直墙和楼板。");
            foreach(var k in new[]{"levelId",wall?"wallTypeId":"floorTypeId"})
                if(!(op[k] is int||op[k] is long)||Number(op,k)<=0)throw new ArgumentException("请提供实际编号 "+k);
            if(!seen.Add(ReferenceTools.Canonical(new ReferenceCommand{Tool="apply_drawing_plan",Arguments=op})))throw new ArgumentException("重复步骤");
            count++;
        }
        if(count<1||count>50)throw new ArgumentException("每批计划支持 1–50 项。");
        return count;
    }
}