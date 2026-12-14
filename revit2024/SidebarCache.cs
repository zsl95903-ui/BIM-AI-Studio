using System;
using System.Collections.Generic;
using System.Linq;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;
namespace BimBatch2024;

// One immutable snapshot store per sidebar turn. Never used to authorize writes.
internal sealed class SidebarCache {
    internal const string Tool="read_sidebar_page";
    readonly JavaScriptSerializer json=new JavaScriptSerializer{MaxJsonLength=4194304};
    readonly Dictionary<string,(object[] rows,string field)> entries=new Dictionary<string,(object[],string)>();
    int used;
    internal string Compact(string text){
        if(text.Length<=12000)return text;
        object root;
        try{root=json.DeserializeObject(text);}catch(ArgumentException){return text;}
        var map=root as Map;
        string field=null;
        var rows=root as object[];
        if(map!=null){
            var largest=map.Where(kv=>kv.Value is object[]).OrderByDescending(kv=>((object[])kv.Value).Length).FirstOrDefault();
            rows=largest.Value as object[];field=largest.Key;
        }
        if(rows==null||rows.Length==0)return text;
        if(used+text.Length>8000000||entries.Count>=12){entries.Clear();used=0;}
        string id=Guid.NewGuid().ToString("N");
        entries[id]=(rows,field);used+=text.Length;
        var meta=map?.Where(kv=>kv.Key!=field&&json.Serialize(kv.Value).Length<500).Take(12).ToDictionary(kv=>kv.Key,kv=>kv.Value);
        return Page(id,0,meta);
    }
    internal string Read(Map args){
        if(args==null||!args.TryGetValue("cacheId",out var value)||!(value is string id)||!args.TryGetValue("offset",out var n)||!(n is int i))
            throw new ArgumentException("需要 cacheId 和整数 offset。");
        return Page(id,i,null);
    }
    string Page(string id,int offset,Map meta){
        if(!entries.TryGetValue(id,out var e)||offset<0||offset>=e.rows.Length)throw new ArgumentException("快照失效或偏移越界，请重新查询。");
        var items=new List<object>();int size=0;
        foreach(var x in e.rows.Skip(offset).Take(50)){
            int len=json.Serialize(x).Length;
            if(size+len>7500){
                if(items.Count==0)items.Add(new{oversized=true,message="单项过大，请按构件重新查询。"});
                break;
            }
            items.Add(x);size+=len;
        }
        return json.Serialize(new{cacheId=id,snapshotOnly=true,field=e.field,count=e.rows.Length,offset,items,
            nextOffset=offset+items.Count<e.rows.Length?(int?)(offset+items.Count):null,meta});
    }
}