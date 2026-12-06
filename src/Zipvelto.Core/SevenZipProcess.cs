using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace Zipvelto.Core;

internal sealed partial class SevenZipProcess(string executable)
{
    [GeneratedRegex(@"^\s*(\d{1,3})%(?:\s+(\d+))?(?:\s+(?:[+U-]\s+)?(.+?))?\s*$")]
    private static partial Regex Percentage();

    [GeneratedRegex(@"(?:(\d+) files?, )?(\d+) bytes? \(")]
    private static partial Regex SourceSize();

    public async Task<string> RunAsync(
        IReadOnlyList<string> arguments, bool capture, string label,
        IProgress<ArchiveProgress>? progress, CancellationToken cancellation, ArchiveProgress? totals = null)
    {
        cancellation.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Path.GetDirectoryName(executable)!
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);

        using var process = Process.Start(start) ?? throw new IOException("无法启动 7-Zip 引擎。");
        using var registration = cancellation.Register(() =>
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        });
        process.StandardInput.Close();
        var errors = process.StandardError.ReadToEndAsync();
        var output = ReadOutputAsync(process.StandardOutput, capture, totals ?? new ArchiveProgress(label), progress,
            arguments[0] == "a");
        await process.WaitForExitAsync().ConfigureAwait(false);
        await Task.WhenAll(errors, output).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();

        var stdout = await output.ConfigureAwait(false);
        if (process.ExitCode == 0)
        {
            if (!capture)
                progress?.Report(totals is not null
                    ? totals with { Percent = 100, ProcessedFiles = totals.TotalFiles }
                    : new ArchiveProgress(label, 100));
            return stdout;
        }

        var detail = (await errors.ConfigureAwait(false)).Trim();
        if (detail.Contains("password", StringComparison.OrdinalIgnoreCase) ||
            stdout.Contains("Enter password", StringComparison.OrdinalIgnoreCase))
            throw new ArchivePasswordException();

        if (detail.Length > 1800)
            detail = detail[..1800] + "…";
        throw new IOException(string.IsNullOrWhiteSpace(detail)
            ? $"7-Zip 操作失败，退出代码 {process.ExitCode}。"
            : $"7-Zip 操作失败，退出代码 {process.ExitCode}。\n{detail}");
    }

    private static async Task<string> ReadOutputAsync(
        StreamReader reader, bool capture, ArchiveProgress totals, IProgress<ArchiveProgress>? progress,
        bool findSourceSize)
    {
        if (capture)
            return await reader.ReadToEndAsync().ConfigureAwait(false);

        ArchiveProgress? previous = null;
        while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            if (progress is null)
                continue;
            if (findSourceSize && line.StartsWith("Add new data to archive:", StringComparison.Ordinal))
            {
                var source = SourceSize().Match(line);
                if (source.Success && long.TryParse(source.Groups[2].Value, out var bytes))
                {
                    int? files = int.TryParse(source.Groups[1].Value, out var sourceCount) ? sourceCount : null;
                    totals = totals with { TotalBytes = bytes, TotalFiles = files };
                    progress.Report(totals);
                }
            }
            var match = Percentage().Match(line);
            if (!match.Success || !int.TryParse(match.Groups[1].Value, out var percent) || percent > 100)
                continue;
            var state = totals with
            {
                Percent = percent,
                ProcessedFiles = int.TryParse(match.Groups[2].Value, out var count) ? count : null,
                CurrentItem = match.Groups[3].Success ? match.Groups[3].Value : null
            };
            if (state != previous)
                progress.Report(state);
            previous = state;
        }
        return "";
    }
}
