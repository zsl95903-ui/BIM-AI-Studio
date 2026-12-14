using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
namespace BimBatch2024;

internal enum SidebarMode { Task, AutoOnce, ReadOnly, Classic }
internal sealed class SidebarIntent
{
    public string Kind,Source;
    public string[] Targets=Array.Empty<string>();
    public bool Beams,Columns,ReverseCut;
    public bool ReadOnly=>Kind=="inspect"||Kind=="joints";
    public static SidebarIntent Parse(string raw)
    {
        var s=Regex.Replace(raw.Trim().TrimEnd('。','！','!'),@"\s+","").ToUpperInvariant();
        if(s.Length>150)return null;
        s=Regex.Replace(s,@"^(?:麻烦|请)?(?:你)?(?:帮我|给我)?","");
        if(Regex.IsMatch(s,@"^(恢复显示|恢复全部显示|退出隔离|取消隔离|清除临时隔离)$"))
            return new SidebarIntent{Kind="restore"};
        if(Regex.IsMatch(s,@"^(检查|核对)(梁板|楼板和框架梁)(衔接|接合|连接)$"))return new SidebarIntent{Kind="joints"};
        if(s=="反向接合选中梁板")return new SidebarIntent{Kind="join",ReverseCut=true};
        if(s=="接合梁板"||s=="接合楼板和框架梁")return new SidebarIntent{Kind="join"};
        var iso=Regex.Match(s,@"^(?:把|将)?(?:图中|当前视图中?)?的?(?:所有|全部)?(?:临时)?(?:隔离|仅显示|只显示)?(?:框架结构如)?(?<what>(?:结构|框架)?梁(?:和|与|、|及)?(?:结构|框架)?柱子?|(?:结构|框架)?柱子?(?:和|与|、|及)?(?:结构|框架)?梁|(?:结构|框架)?梁|(?:结构|框架)?柱子?)(?:临时)?(?:隔离出来|隔离|隔离显示)?$");
        if(iso.Success&&Regex.IsMatch(s,"隔离|只显示|仅显示"))
            return new SidebarIntent{Kind="isolate",Beams=s.Contains("梁"),Columns=s.Contains("柱")};
        if(Regex.IsMatch(s,@"^(检查|核对|查看)(当前)?选中(的)?(这扇|这道)?窗(户|子)?(洞口|洞|遮挡|是否切透)?$"))
            return new SidebarIntent{Kind="inspect"};
        if(Regex.IsMatch(s,@"^(给|为)?(当前)?选中(的)?(这扇)?窗(户|子)?(补洞|补开邻墙洞口|修复邻墙遮挡)$|^修复(当前)?选中(的)?窗(户|子)?(洞口|遮挡)$"))
            return new SidebarIntent{Kind="cut"};
        for(int i=1;i<=9;i++)s=s.Replace("一二三四五六七八九"[i-1]+"层",i+"F");
        s=Regex.Replace(s,@"(\d+)[层楼]","$1F").Replace("屋面层","屋面");
        const string floor=@"(?:[1-9]\d?F|屋面|屋顶)";
        var m=Regex.Match(s,@"^(?:把|将)?(?:复制|照搬)?(?<src>"+floor+@")的?(?:全部|所有)?(?:结构|框架)?梁(?:布置|布局)?(?:原位)?(?:复制|照搬)?(?:到|至)(?<dst>"+floor+@"(?:[、,，和]"+floor+@")*)(?:[，,]?(?:规格不变|尺寸不变))?$");
        if(!m.Success||!Regex.IsMatch(s,"复制|照搬"))return null;
        var src=m.Groups["src"].Value;
        var dst=Regex.Split(m.Groups["dst"].Value,"[、,，和]");
        if(dst.Contains(src)||dst.Distinct().Count()!=dst.Length||dst.Length>6)
            throw new ArgumentException("请指定 1–6 个不同目标层，并排除源层。");
        return new SidebarIntent{Kind="copy",Source=src,Targets=dst};
    }
}
internal sealed class SidebarPlan
{
    public string Token,Stamp,Summary,Payload;
    public long View;
    public long[] Selection,Ids=Array.Empty<long>();
    public SidebarIntent Intent;
    public List<ReferenceCommand> Steps=new List<ReferenceCommand>();
    public List<FloorBeamCheck.Pair> Pairs;
    public int Count;
    public bool Used;
    public bool CanAuto=>Intent.Kind=="restore"||Intent.Kind=="isolate"||
        (Intent.Kind=="copy" && Count>0 && Count<=200);
    public void Claim(string current,long view,string stamp)
    {
        if(Used)throw new InvalidOperationException("这项任务已处理，不能重复执行。");
        Used=true;
        if(current!=Token||View!=view||Stamp!=stamp)
            throw new InvalidOperationException("项目、视图或模型已变化，请重新发出指令。");
    }
}
