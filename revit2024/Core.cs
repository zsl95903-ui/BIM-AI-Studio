using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.VisualBasic.FileIO;
using Microsoft.Win32;

namespace BimBatch2024;

public sealed class FamilyHit
{
    public string AssetId { get; set; }
    public string Name { get; set; }
    public string Section { get; set; }
    public string RelativePath { get; set; }
    public bool HasTypeCatalog { get; set; }
    public override string ToString() => Name + "  ·  " + RelativePath + (HasTypeCatalog ? "  [类型目录]" : "");
}

public sealed class Placement
{
    public string Key { get; set; }
    public string Level { get; set; }
    public string Family { get; set; }
    public string Type { get; set; }
    public string AssetId { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
    public double Offset { get; set; }
    public long WallId { get; set; }
}

public sealed class BatchRequest
{
    public string BatchId { get; set; }
    public List<Placement> Rows { get; set; }
}

public sealed class RowResult
{
    public string Key { get; set; }
    public string Status { get; set; }
    public string Message { get; set; }
    public long ElementId { get; set; }
}

internal static class Input
{
    internal const int MaxRows = 2000;
    internal static readonly string[] Headers =
        { "key", "level", "family", "type", "assetId", "xMm", "yMm", "offsetMm", "wallId" };

    internal static BatchRequest ReadCsv(string batchId, string text)
    {
        using var csv = new TextFieldParser(new StringReader(text));
        csv.SetDelimiters(",");
        csv.HasFieldsEnclosedInQuotes = true;
        var headers = csv.ReadFields();
        if (headers == null || headers.Length != Headers.Length ||
            !new HashSet<string>(headers, StringComparer.OrdinalIgnoreCase).SetEquals(Headers))
            throw new ArgumentException("CSV 表头应包含 " + string.Join(", ", Headers));
        var columns = headers.Select((key, index) => (key, index))
            .ToDictionary(pair => pair.key, pair => pair.index, StringComparer.OrdinalIgnoreCase);
        var rows = new List<Placement>();
        while (!csv.EndOfData)
        {
            if (rows.Count == MaxRows) throw new ArgumentException($"每批最多 {MaxRows} 行。");
            var fields = csv.ReadFields();
            if (fields == null || fields.Length != headers.Length)
                throw new ArgumentException($"记录 {rows.Count + 1} 的列数不正确。");
            string Get(string name) => fields[columns[name]].Trim();
            double Length(string name, bool optional = false) =>
                optional && Get(name).Length == 0 ? 0 :
                double.TryParse(Get(name), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                    ? value : throw new ArgumentException($"记录 {rows.Count + 1} 的 {name} 必须是数字。");
            var wall = Get("wallId");
            if (!long.TryParse(wall.Length == 0 ? "0" : wall, NumberStyles.None, CultureInfo.InvariantCulture, out var wallId))
                throw new ArgumentException($"记录 {rows.Count + 1} 的 wallId 必须是正整数或留空。");
            rows.Add(new Placement
            {
                Key = Get("key"), Level = Get("level"), Family = Get("family"), Type = Get("type"),
                AssetId = Get("assetId"), X = Length("xMm"), Y = Length("yMm"),
                Offset = Length("offsetMm", true), WallId = wallId
            });
        }
        return Validate(new BatchRequest { BatchId = batchId, Rows = rows });
    }

    internal static BatchRequest Validate(BatchRequest original)
    {
        if (original == null) throw new ArgumentException("缺少批量任务。");
        var batchId = Clean(original.BatchId);
        if (batchId.Length == 0 || batchId.Length > 100)
            throw new ArgumentException("批次编号必须为 1–100 个字符。");
        if (original.Rows == null || original.Rows.Count == 0 || original.Rows.Count > MaxRows)
            throw new ArgumentException($"批次必须有 1–{MaxRows} 条记录。");
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var rows = new List<Placement>();
        foreach (var row in original.Rows)
        {
            if (row == null) throw new ArgumentException("存在空记录。");
            var key = Clean(row.Key);
            var level = Clean(row.Level);
            var family = Clean(row.Family);
            var type = Clean(row.Type);
            var asset = Clean(row.AssetId).ToLowerInvariant();
            if (key.Length == 0 || key.Length > 100 || !keys.Add(key))
                throw new ArgumentException("行编号缺失、太长或重复：" + key);
            if (level.Length == 0 || level.Length > 200 || family.Length > 200 || type.Length > 200 ||
                (family.Length == 0 && asset.Length == 0) ||
                (asset.Length > 0 && !Regex.IsMatch(asset, @"\A[0-9a-f]{64}\z")))
                throw new ArgumentException("核对楼层、族名、类型或族库编号：" + key);
            if (row.WallId < 0 || new[] { row.X, row.Y, row.Offset }.Any(value =>
                    double.IsInfinity(value) || double.IsNaN(value) || Math.Abs(value) > 100_000_000))
                throw new ArgumentException("坐标、偏移或墙 ID 超出范围：" + key);
            rows.Add(new Placement { Key = key, Level = level, Family = family, Type = type, AssetId = asset,
                X = row.X, Y = row.Y, Offset = row.Offset, WallId = row.WallId });
        }
        return new BatchRequest { BatchId = batchId, Rows = rows };
    }

    internal static string ReadText(string file)
    {
        using var stream = File.OpenRead(file);
        if (stream.Length > 2_000_000) throw new ArgumentException("文件大小超过 2 MB。");
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true), true);
        return reader.ReadToEnd();
    }

    internal static string RouteSearch(string instruction)
    {
        var text = Clean(instruction);
        foreach (var prefix in new[] { "搜索族 ", "查找族 ", "查族 ", "search " })
            if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return text.Substring(prefix.Length).Trim();
        return text;
    }

    internal static string DefaultRoot()
    {
        var overrideRoot = Environment.GetEnvironmentVariable("BIMBATCH2024_LIBRARY_ROOT");
        if (!string.IsNullOrWhiteSpace(overrideRoot)) return overrideRoot;
        var configured = Path.Combine(Path.GetDirectoryName(CachePath()), "family-root.txt");
        if (File.Exists(configured))
        {
            var content = File.ReadAllText(configured).Trim();
            if (content.Length > 0 && Path.IsPathRooted(content)) return content;
        }
        var common = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var defaultRoot = Path.Combine(common, "Autodesk", "RVT 2024");
        var found = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Autodesk\Revit\2024\RCL",
            "RVT_S_CONTENTPATH", defaultRoot) as string;
        return Path.Combine(Environment.ExpandEnvironmentVariables(string.IsNullOrWhiteSpace(found) ? defaultRoot : found),
            "Libraries", "Chinese");
    }

    internal static string CachePath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BimBatch2024", "chinese.sqlite");
    private static string Clean(string value) => (value ?? "").Trim();
}
