using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.VisualBasic.FileIO;

namespace BimBatch2024;

internal sealed class FamilyIndex
{
    private readonly string root;
    private readonly string file;
    private readonly object gate = new object();

    internal FamilyIndex(string root, string file)
    {
        this.root = Path.GetFullPath(root);
        this.file = Path.GetFullPath(file);
    }

    internal int Ensure(bool rebuild = false)
    {
        lock (gate)
        {
            if (!rebuild && File.Exists(file))
            {
                try
                {
                    using var existing = new Sqlite(file);
                    using var check = existing.Statement("SELECT root, count FROM manifest WHERE version=1");
                    if (check.Next() && string.Equals(check.Text(0), root, StringComparison.OrdinalIgnoreCase))
                        return int.Parse(check.Text(1));
                }
                catch (InvalidOperationException) { }
            }

            if (!Directory.Exists(root))
                throw new DirectoryNotFoundException("未找到 Revit 2024 简体中文族库：" + root);
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            var temporary = file + "." + Guid.NewGuid().ToString("N");
            try
            {
                int count;
                using (var db = new Sqlite(temporary))
                {
                    db.Execute("CREATE TABLE manifest(version INTEGER, root TEXT, count INTEGER)");
                    db.Execute("CREATE TABLE family(asset TEXT PRIMARY KEY, name TEXT, section TEXT, path TEXT, " +
                               "catalog TEXT, search TEXT, normalized TEXT)");
                    db.Execute("CREATE TABLE posting(gram TEXT, asset TEXT, PRIMARY KEY(gram, asset)) WITHOUT ROWID");
                    db.Execute("BEGIN");
                    using var add = db.Statement("INSERT INTO family VALUES(?,?,?,?,?,?,?)");
                    using var post = db.Statement("INSERT INTO posting VALUES(?,?)");
                    using var sha = SHA256.Create();
                    count = 0;
                    foreach (var fullPath in Files(root))
                    {
                        var relative = fullPath.Substring(root.TrimEnd(Path.DirectorySeparatorChar).Length + 1)
                            .Replace(Path.DirectorySeparatorChar, '/');
                        var parts = relative.Split('/');
                        var name = Path.GetFileNameWithoutExtension(fullPath);
                        var search = Normalize(string.Join(" ", parts.Take(parts.Length - 1).Concat(new[] { name })));
                        var asset = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(
                            relative.Normalize(NormalizationForm.FormC).ToUpperInvariant())))
                            .Replace("-", "").ToLowerInvariant();
                        add.Run(asset, name, parts.Length == 1 ? "" : parts[0], relative,
                            File.Exists(Path.ChangeExtension(fullPath, ".txt")) ? "1" : "0", search, Normalize(name));
                        foreach (var token in search.Split(' ').SelectMany(term => Grams(term, 1).Concat(Grams(term, 2))).Distinct())
                            post.Run(token, asset);
                        count++;
                    }
                    if (count == 0) throw new InvalidOperationException("族库没有可索引的 .rfa 文件。");
                    using var manifest = db.Statement("INSERT INTO manifest VALUES(1,?,?)");
                    manifest.Run(root, count.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    db.Execute("COMMIT");
                }
                if (File.Exists(file)) File.Replace(temporary, file, null);
                else File.Move(temporary, file);
                return count;
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }
    }

    internal List<FamilyHit> Search(string query, string section = "", int limit = 12)
    {
        query = Normalize(Input.RouteSearch(query));
        if (query.Length == 0 || query.Length > 80 || limit < 1 || limit > 50)
            throw new ArgumentException("输入 1–80 个搜索字符，返回数量为 1–50。");
        Ensure();
        var terms = query.Split(' ').Distinct().ToArray();
        var grams = terms.SelectMany(term => Grams(term, Math.Min(2, term.Length))).Distinct().ToArray();
        var placeholders = string.Join(",", grams.Select(_ => "?"));
        var tests = string.Join(" AND ", terms.Select(_ => "instr(f.search, ?) > 0"));
        var filter = string.IsNullOrWhiteSpace(section) ? "" : " AND f.section = ?";
        using var db = new Sqlite(file);
        using var statement = db.Statement("WITH hits AS (SELECT asset FROM posting WHERE gram IN (" +
            placeholders + ") GROUP BY asset HAVING count(*) = CAST(? AS INTEGER)) " +
            "SELECT f.asset, f.name, f.section, f.path, f.catalog FROM hits JOIN family f ON f.asset=hits.asset WHERE " +
            tests + filter + " ORDER BY CASE WHEN f.normalized=? THEN 0 WHEN instr(f.normalized,?)=1 THEN 1 " +
            "WHEN instr(f.normalized,?)>0 THEN 2 ELSE 3 END, f.path LIMIT ?");
        statement.Bind(grams.Concat(new[] { grams.Length.ToString() }).Concat(terms)
            .Concat(filter.Length == 0 ? Array.Empty<string>() : new[] { section.Trim() })
            .Concat(new[] { query, query, query, limit.ToString() }).ToArray());
        var results = new List<FamilyHit>();
        while (statement.Next()) results.Add(Read(statement));
        return results;
    }

    internal Dictionary<string, FamilyHit> Find(IEnumerable<string> ids)
    {
        var unique = ids.Where(id => id.Length > 0).Distinct().ToArray();
        var hits = new Dictionary<string, FamilyHit>(StringComparer.Ordinal);
        if (unique.Length == 0) return hits;
        Ensure();
        using var db = new Sqlite(file);
        using var statement = db.Statement("SELECT asset,name,section,path,catalog FROM family WHERE asset=?");
        foreach (var id in unique)
        {
            statement.Bind(id);
            if (statement.Next()) hits.Add(id, Read(statement));
        }
        return hits;
    }

    internal string LocalPath(FamilyHit hit)
    {
        var path = Path.GetFullPath(Path.Combine(root, hit.RelativePath.Replace('/', Path.DirectorySeparatorChar)));
        var prefix = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetExtension(path), ".rfa", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("族库路径错误。");
        return path;
    }

    internal object Types(string assetId)
    {
        var hit = Find(new[] { assetId ?? "" }).Values.SingleOrDefault() ??
            throw new ArgumentException("族库编号无效。");
        var path = Path.ChangeExtension(LocalPath(hit), ".txt");
        if (!hit.HasTypeCatalog || !File.Exists(path))
            return new { hit.Name, basis = "needs_revit", headers = Array.Empty<string>(),
                rows = Array.Empty<string[]>(), truncated = false };
        var file = new FileInfo(path);
        if (file.Length > 2_000_000) throw new InvalidOperationException("类型目录超过 2 MB。");
        string text;
        try { text = File.ReadAllText(path, new UTF8Encoding(false, true)); }
        catch (DecoderFallbackException) { text = File.ReadAllText(path, Encoding.GetEncoding(936)); }
        var first = text.TrimStart();
        if (first.Length == 0 || (first[0] != ',' && first[0] != ';' && !text.StartsWith("\t")))
            throw new InvalidOperationException("无法识别类型目录的分隔符。");
        using var parser = new TextFieldParser(new StringReader(text));
        parser.SetDelimiters(text.StartsWith("\t") ? "\t" : first[0].ToString());
        parser.HasFieldsEnclosedInQuotes = true;
        var headers = parser.ReadFields();
        var rows = new List<string[]>();
        while (!parser.EndOfData && rows.Count < 60) rows.Add(parser.ReadFields());
        return new { hit.Name, basis = "rfa_type_catalog", headers, rows = rows.ToArray(), truncated = !parser.EndOfData };
    }

    private static FamilyHit Read(Sqlite.Query row) => new FamilyHit { AssetId = row.Text(0), Name = row.Text(1),
        Section = row.Text(2), RelativePath = row.Text(3), HasTypeCatalog = row.Text(4) == "1" };

    private static IEnumerable<string> Files(string directory)
    {
        foreach (var file in Directory.EnumerateFiles(directory))
            if (string.Equals(Path.GetExtension(file), ".rfa", StringComparison.OrdinalIgnoreCase) &&
                (File.GetAttributes(file) & FileAttributes.ReparsePoint) == 0) yield return file;
        foreach (var child in Directory.EnumerateDirectories(directory))
            if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0)
                foreach (var file in Files(child)) yield return file;
    }

    private static string Normalize(string text) =>
        Regex.Replace(text.Normalize(NormalizationForm.FormKC).ToLowerInvariant(), @"[^\p{L}\p{N}]+", " ").Trim();

    private static IEnumerable<string> Grams(string text, int width)
    {
        for (var i = 0; i + width <= text.Length; i++) yield return text.Substring(i, width);
    }
}

internal sealed class Sqlite : IDisposable
{
    private IntPtr handle;

    internal Sqlite(string file)
    {
        var code = Native.sqlite3_open16(file, out handle);
        if (code != 0)
        {
            var message = Error();
            Dispose();
            throw new InvalidOperationException(message);
        }
        Native.sqlite3_busy_timeout(handle, 3000);
    }

    internal string Error() => Marshal.PtrToStringUni(Native.sqlite3_errmsg16(handle));
    internal Query Statement(string sql)
    {
        if (Native.sqlite3_prepare16_v2(handle, sql, -1, out var statement, IntPtr.Zero) != 0)
            throw new InvalidOperationException(Error());
        return new Query(this, statement);
    }
    internal void Execute(string sql)
    {
        using var query = Statement(sql);
        while (query.Next()) { }
    }
    public void Dispose()
    {
        if (handle != IntPtr.Zero) Native.sqlite3_close(handle);
        handle = IntPtr.Zero;
    }

    internal sealed class Query : IDisposable
    {
        private readonly Sqlite db;
        private readonly IntPtr handle;
        internal Query(Sqlite db, IntPtr handle) { this.db = db; this.handle = handle; }
        internal void Bind(params string[] values)
        {
            Native.sqlite3_reset(handle);
            Native.sqlite3_clear_bindings(handle);
            for (var i = 0; i < values.Length; i++)
                if (Native.sqlite3_bind_text16(handle, i + 1, values[i], -1, new IntPtr(-1)) != 0)
                    throw new InvalidOperationException(db.Error());
        }
        internal bool Next()
        {
            var code = Native.sqlite3_step(handle);
            if (code == 100) return true;
            if (code == 101) return false;
            throw new InvalidOperationException(db.Error());
        }
        internal void Run(params string[] values) { Bind(values); Next(); }
        internal string Text(int column) => Marshal.PtrToStringUni(Native.sqlite3_column_text16(handle, column));
        public void Dispose() => Native.sqlite3_finalize(handle);
    }

    private static class Native
    {
        private const string Dll = "winsqlite3.dll";
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode, ExactSpelling = true)]
        internal static extern int sqlite3_open16(string name, out IntPtr db);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern int sqlite3_close(IntPtr db);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr sqlite3_errmsg16(IntPtr db);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern int sqlite3_busy_timeout(IntPtr db, int ms);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode, ExactSpelling = true)]
        internal static extern int sqlite3_prepare16_v2(IntPtr db, string sql, int bytes, out IntPtr query, IntPtr tail);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode, ExactSpelling = true)]
        internal static extern int sqlite3_bind_text16(IntPtr query, int index, string value, int bytes, IntPtr free);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern int sqlite3_reset(IntPtr query);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern int sqlite3_clear_bindings(IntPtr query);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern int sqlite3_step(IntPtr query);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr sqlite3_column_text16(IntPtr query, int column);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern int sqlite3_finalize(IntPtr query);
    }
}
