using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;

namespace BimBatch2024;
internal static class VectorDrawing
{
    // pt, bottom-left. Raw path indices preserve evidence even when strokes overlap.
    static double N(double v)=>Math.Round(v,4);
    static double[] XY(PdfPoint p)=>new[]{N(p.X),N(p.Y)};
    internal static string Read(Page page,TextWriter output=null,int pages=1)
    {
        var json=new JavaScriptSerializer();
        void Emit(object row){if(output!=null)output.WriteLine(json.Serialize(row));}
        var angles=new Dictionary<int,double>();
        int lineCount=0, curves=0, paths=0, sub=0, words=0;
        double minLength=Math.Max(4,Math.Min(page.Width,page.Height)*0.015);
        Emit(new{kind="page",page=page.Number,pages,width=page.Width,height=page.Height,units="pt",origin="bottom-left",images=page.NumberOfImages});
        if(output!=null)foreach(var word in page.GetWords()){
            var b=word.BoundingBox;
            Emit(new{kind="text",text=word.Text,box=new[]{b.Left,b.Bottom,b.Right,b.Top}});words++;
        }
        foreach(var path in page.Paths){
            if(path.IsClipping)continue;
            paths++;
            foreach(var segment in path){
                sub++;PdfPoint? first=null,last=null;
                var cmds=output==null?null:new List<object>();
                void Line(PdfPoint a,PdfPoint b){
                    var x=b.X-a.X;var y=b.Y-a.Y;double len=Math.Sqrt(x*x+y*y);
                    if(len<0.0001)return;
                    lineCount++;
                    if(len>=minLength){
                        int angle=((int)Math.Round(Math.Atan2(y,x)*180/Math.PI)+180)%180;
                        angles.TryGetValue(angle,out var total);angles[angle]=total+len;
                    }
                }
                foreach(var cmd in segment.Commands){
                    switch(cmd){
                    case PdfSubpath.Move m:first=last=m.Location;cmds?.Add(new object[]{"M",XY(m.Location)});break;
                    case PdfSubpath.Line l: Line(l.From,l.To);last=l.To;cmds?.Add(new object[]{"L",XY(l.To)});break;
                    case PdfSubpath.CubicBezierCurve c:curves++;last=c.EndPoint;cmds?.Add(new object[]{"C",XY(c.FirstControlPoint),XY(c.SecondControlPoint),XY(c.EndPoint)});break;
                    case PdfSubpath.QuadraticBezierCurve q:curves++;last=q.EndPoint;cmds?.Add(new object[]{"Q",XY(q.ControlPoint),XY(q.EndPoint)});break;
                    case PdfSubpath.Close _: if(first.HasValue&&last.HasValue)Line(last.Value,first.Value);last=first;cmds?.Add(new object[]{"Z"});break;
                    default:throw new InvalidDataException("未知路径指令");
                    }
                    if(lineCount+curves>2000000)throw new InvalidDataException("页面过于复杂，请分区处理");
                }
                if(output!=null)Emit(new{kind="path",id=paths,sub,stroke=path.IsStroked,fill=path.IsFilled,width=N(path.LineWidth),cmds});
            }
        }
        var peaks=angles.OrderByDescending(x=>x.Value).Take(8).Select(x=>x.Key).ToArray();
        Emit(new{kind="end",paths,sub,words,lineCount,curves,angles=peaks});
        return $"第 {page.Number} 页 {page.Width:0.#} × {page.Height:0.#} pt，直线段 {lineCount}，曲线 {curves}，图像 {page.NumberOfImages}。长线方向候选（度）{string.Join("、",peaks)}。未标定，轮廓含文字及图框，不能直接作为墙线。";
    }
    internal static void Export(string file,int page)
    {
        using var doc=PdfDocument.Open(file);
        if(page<1||page>doc.NumberOfPages)throw new ArgumentException("页码超出范围");
        Read(doc.GetPage(page),Console.Out,doc.NumberOfPages);
    }
}