using System.Diagnostics;
using System.Windows.Controls;
using System.Windows.Threading;
using Zipvelto.Core;

namespace Zipvelto;

public partial class OperationProgressView : UserControl
{
    private readonly Stopwatch elapsed = new();
    private readonly Stopwatch phaseElapsed = new();
    private readonly DispatcherTimer tick = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private ArchiveProgress state = new("正在准备");

    public OperationProgressView()
    {
        InitializeComponent();
        tick.Tick += (_, _) => Render();
        Unloaded += (_, _) => Stop();
    }

    public void Begin()
    {
        state = new ArchiveProgress("正在准备");
        elapsed.Restart();
        phaseElapsed.Restart();
        tick.Start();
        Render();
    }

    public void Report(ArchiveProgress update)
    {
        if (state.Message == update.Message)
        {
            update = update with
            {
                TotalBytes = update.TotalBytes ?? state.TotalBytes,
                TotalFiles = update.TotalFiles ?? state.TotalFiles,
                ProcessedFiles = update.ProcessedFiles ?? state.ProcessedFiles,
                CurrentItem = update.CurrentItem ?? state.CurrentItem
            };
        }
        else
        {
            phaseElapsed.Restart();
        }
        state = update;
        Render();
    }

    public void Stop()
    {
        tick.Stop();
        elapsed.Stop();
        phaseElapsed.Stop();
    }

    public void Finish()
    {
        state = state with { Message = "已完成", Percent = 100, ProcessedFiles = state.TotalFiles, CurrentItem = null };
        Stop();
        Render();
    }

    private void Render()
    {
        PhaseText.Text = state.Message;
        var files = state.TotalFiles is int total
            ? state.ProcessedFiles is int processed ? $"{Math.Min(processed, total):N0} / {total:N0} 个文件" : $"{total:N0} 个文件"
            : "";
        ItemText.Text = string.Join("  ·  ", new[] { files, state.CurrentItem }.Where(value => !string.IsNullOrEmpty(value)));
        ItemText.ToolTip = state.CurrentItem;
        Bar.IsIndeterminate = state.Percent is null;
        Bar.Value = state.Percent ?? 0;
        PercentText.Text = state.Percent is int percent ? $"{percent}%" : "—";
        ElapsedText.Text = ClockText(elapsed.Elapsed);
        var fraction = state.Percent.GetValueOrDefault() / 100.0;
        var seconds = phaseElapsed.Elapsed.TotalSeconds;
        BytesText.Text = state.TotalBytes is long bytes
            ? state.Percent is null ? $"— / {UiOptions.FileSize(bytes)}"
                : $"{(fraction < 1 ? "≈ " : "")}{UiOptions.FileSize((long)(bytes * fraction))} / {UiOptions.FileSize(bytes)}"
            : "—";
        BytesText.ToolTip = BytesText.Text;
        SpeedText.Text = fraction > 0 && seconds >= 0.5 && state.TotalBytes is long totalBytes
            ? $"{UiOptions.FileSize((long)(totalBytes * fraction / seconds))}/s" : "—";
        var remaining = fraction > 0 ? seconds * (1.0 / fraction - 1) : double.PositiveInfinity;
        RemainingText.Text = seconds >= 0.5 && remaining is >= 0 and < 864000
            ? ClockText(TimeSpan.FromSeconds(Math.Ceiling(remaining))) : "—";
    }

    private static string ClockText(TimeSpan time) =>
        time.TotalHours >= 1 ? $"{(int)time.TotalHours:D2}:{time.Minutes:D2}:{time.Seconds:D2}" : $"{time.Minutes:D2}:{time.Seconds:D2}";
}
