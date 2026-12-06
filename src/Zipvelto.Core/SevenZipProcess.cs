using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace Zipvelto.Core;

internal sealed partial class SevenZipProcess(string executable)
{
    [GeneratedRegex(@"(?:^|\s)(\d{1,3})%")]
    private static partial Regex Percentage();

    public async Task<string> RunAsync(
        IReadOnlyList<string> arguments, bool capture, string label,
        IProgress<ArchiveProgress>? progress, CancellationToken cancellation)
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
        var output = ReadOutputAsync(process.StandardOutput, capture, label, progress);
        await process.WaitForExitAsync().ConfigureAwait(false);
        await Task.WhenAll(errors, output).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();

        var stdout = await output.ConfigureAwait(false);
        if (process.ExitCode == 0)
            return stdout;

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
        StreamReader reader, bool capture, string label, IProgress<ArchiveProgress>? progress)
    {
        if (capture)
            return await reader.ReadToEndAsync().ConfigureAwait(false);

        int last = -1;
        while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            var match = Percentage().Match(line);
            if (!match.Success || !int.TryParse(match.Groups[1].Value, out var percent) ||
                percent > 100 || percent == last)
                continue;
            last = percent;
            progress?.Report(new ArchiveProgress(label, percent));
        }
        return "";
    }
}
