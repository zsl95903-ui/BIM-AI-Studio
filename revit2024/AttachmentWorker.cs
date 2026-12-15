using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using ACadSharp.Entities;
using ACadSharp.IO;
using UglyToad.PdfPig;

namespace BimBatch2024;

internal static class AttachmentWorker
{
    private const int MaxText = 6500;
    internal static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        var vector=args.Length==3&&args[1]=="--vectors";
        if (!vector && args.Length != 1) return 2;
        try
        {
            var path = args[0];
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > 50L * 1024 * 1024)
                throw new InvalidOperationException("文件不存在或超过 50 MB。");
            var suffix = info.Extension.ToLowerInvariant();
            if (suffix != ".pdf" && suffix != ".dwg") throw new InvalidOperationException("目前支持 PDF 和 DWG。");
            if(vector){ if(suffix!=".pdf")return 2;VectorDrawing.Export(path,int.Parse(args[2],CultureInfo.InvariantCulture));return 0;}
            var summary = suffix == ".pdf" ? ReadPdf(path) : ReadDwg(path);
            Console.Write(summary.Length > MaxText ? summary.Substring(0, MaxText) + "\n[摘要已截断]" : summary);
            return 0;
        }
        catch
        {
            Console.Error.Write("无法读取图纸。请检查格式、加密状态和文件完整性。");
            return 1;
        }
    }

    private static string ReadPdf(string path)
    {
        using var pdf = PdfDocument.Open(path);
        var output = new StringBuilder().Append("PDF 矢量及文本摘要，共 ").Append(pdf.NumberOfPages).AppendLine(" 页。");
        var chars = 0;
        foreach (var page in pdf.GetPages().Take(12))
        {
            output.AppendLine(VectorDrawing.Read(page));
            var text = string.Join(" ", page.GetWords().Select(word => word.Text).Take(350));
            if (text.Length == 0) continue;
            chars += text.Length;
            output.Append("第 ").Append(page.Number).Append(" 页：").AppendLine(text);
            if (output.Length > MaxText) break;
        }
        if (chars == 0) output.AppendLine("已检查的页面没有可提取文字。文字可能为轮廓或扫描图，请局部 OCR 并核对标注。");
        if (pdf.NumberOfPages > 12) output.AppendLine("本次仅查看前 12 页。");
        return output.ToString();
    }

    private static string ReadDwg(string path)
    {
        var drawing = DwgReader.Read(path);
        var entities = drawing.Entities.ToList();
        var output = new StringBuilder().Append("DWG 模型空间摘要，图形单位：").Append(drawing.Header.InsUnits)
            .Append("；实体数：").AppendLine(entities.Count.ToString(CultureInfo.InvariantCulture));
        foreach (var layer in entities.GroupBy(entity => entity.Layer?.Name ?? "0").OrderByDescending(group => group.Count()).Take(24))
        {
            output.Append(layer.Key).Append(": ").AppendLine(string.Join(", ", layer.GroupBy(e => e.GetType().Name)
                .OrderByDescending(group => group.Count()).Take(8).Select(group => group.Key + "=" + group.Count())));
        }
        var notes = entities.Select(entity => entity is TextEntity text ? text.Value : entity is MText mtext ? mtext.Value : null)
            .Where(text => !string.IsNullOrWhiteSpace(text)).Distinct().Take(24);
        foreach (var text in notes) output.Append("文字：").AppendLine(text.Length > 180 ? text.Substring(0, 180) : text);
        foreach (var line in entities.OfType<Line>().Take(20))
            output.Append("线 [").Append(line.Layer?.Name).Append("] ").Append(line.StartPoint).Append(" → ").AppendLine(line.EndPoint.ToString());
        foreach (var circle in entities.OfType<Circle>().Take(8))
            output.Append("圆 [").Append(circle.Layer?.Name).Append("] ").Append(circle.Center).Append(" R=").AppendLine(circle.Radius.ToString(CultureInfo.InvariantCulture));
        output.AppendLine("几何仅为有限样本，不包含块内全部实体，也未对齐 Revit 坐标。请先确认比例和坐标。");
        return output.ToString();
    }
}
