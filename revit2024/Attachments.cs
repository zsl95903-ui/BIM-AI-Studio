using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace BimBatch2024;

internal sealed class DrawingAttachment
{
    internal string Path { get; }
    internal string Name => System.IO.Path.GetFileName(Path);
    internal DrawingAttachment(string path)
    {
        var file = new FileInfo(path);
        var extension = file.Extension.ToLowerInvariant();
        if (extension != ".pdf" && extension != ".dwg") throw new ArgumentException("只支持 PDF 和 DWG。");
        if (!file.Exists || file.Length == 0 || file.Length > 50L * 1024 * 1024)
            throw new ArgumentException("文件须可读取，且不超过 50 MB：" + file.Name);
        Path = file.FullName;
    }

    internal static async Task<List<string>> ReadSummaries(IEnumerable<DrawingAttachment> files, CancellationToken token)
    {
        var result = new List<string>();
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            result.Add(file.Name + "\n" + await file.Read(token).ConfigureAwait(false));
        }
        return result;
    }

    private async Task<string> Read(CancellationToken token)
    {
        var directory = System.IO.Path.GetDirectoryName(typeof(DrawingAttachment).Assembly.Location);
        var executable = System.IO.Path.Combine(directory, "AttachmentWorker", "BimBatch2024.Attachments.exe");
        if (!File.Exists(executable)) throw new InvalidOperationException("附件组件未安装，请使用完整安装包。");
        var settings = new ProcessStartInfo(executable, "\"" + Path + "\"")
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        using var process = Process.Start(settings);
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        var exit = Task.Run(() => process.WaitForExit(), CancellationToken.None);
        var timeout = Task.Delay(TimeSpan.FromSeconds(25), token);
        if (await Task.WhenAny(exit, timeout).ConfigureAwait(false) != exit)
        {
            try { if (!process.HasExited) process.Kill(); } catch (InvalidOperationException) { }
            await exit.ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            throw new InvalidOperationException("读取图纸超时：" + Name);
        }
        await exit.ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (process.ExitCode != 0) throw new InvalidOperationException(Name + "：" + await errors.ConfigureAwait(false));
        return await output.ConfigureAwait(false);
    }
}
