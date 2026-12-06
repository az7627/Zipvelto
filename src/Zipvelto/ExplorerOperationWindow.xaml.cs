using System.ComponentModel;
using System.IO;
using System.Windows;
using Zipvelto.Core;

namespace Zipvelto;

public partial class ExplorerOperationWindow : Window
{
    private readonly ExplorerAction action;
    private readonly string path;
    private readonly string destination;
    private readonly ExtractionMode mode;
    private readonly int threads;
    private readonly CompressionOptions? compression;
    private readonly IReadOnlyCollection<string> sources;
    private CancellationTokenSource? cancellation;

    private ExplorerOperationWindow(ExplorerMenuItem item, string path, ExtractWindow? extract, SourceWindow? create)
    {
        action = item.Action;
        this.path = path;
        destination = extract?.Destination ?? create?.Destination ?? Path.GetDirectoryName(path) ?? path;
        mode = extract?.Mode ?? (action switch
        {
            ExplorerAction.ExtractHere => ExtractionMode.Here,
            ExplorerAction.ExtractFolder => ExtractionMode.Folder,
            _ => ExtractionMode.Smart
        });
        threads = extract?.Threads ?? 0;
        compression = create?.Options;
        sources = create?.Sources ?? [path];
        InitializeComponent();
        Title = $"Zipvelto — {item.Label.TrimEnd('…')}";
        Heading.Text = item.Label.TrimEnd('…');
        Source.Text = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        Source.ToolTip = path;
        Details.Text = action == ExplorerAction.Test ? "完整性校验  ·  线程自动" :
            $"{destination}  ·  线程{(threads > 0 ? threads.ToString() : "自动")}";
        if (compression is not null)
            Details.Text = $"{compression.Format.Name}  ·  {UiOptions.PresetLabel(compression.Preset)}  ·  线程{(compression.Threads > 0 ? compression.Threads.ToString() : "自动")}\n{destination}";
    }

    internal static ExplorerOperationWindow? Prepare(ExplorerMenuItem item, string path)
    {
        if (!(item.ArchiveOnly ? File.Exists(path) : Path.Exists(path)))
        {
            MessageBox.Show("找不到所选文件或文件夹。", "Zipvelto", MessageBoxButton.OK, MessageBoxImage.Error);
            return null;
        }
        path = Path.GetFullPath(path);
        ExtractWindow? extract = null;
        SourceWindow? create = null;
        if (item.Action == ExplorerAction.ExtractDialog)
        {
            extract = new ExtractWindow(Path.GetDirectoryName(path)!, 0, 0)
                { WindowStartupLocation = WindowStartupLocation.CenterScreen, ShowInTaskbar = true };
            if (extract.ShowDialog() != true)
                return null;
        }
        if (item.Action == ExplorerAction.Compress)
        {
            create = new SourceWindow([path], 0, creating: true)
                { WindowStartupLocation = WindowStartupLocation.CenterScreen, ShowInTaskbar = true };
            if (create.ShowDialog() != true)
                return null;
        }
        return new ExplorerOperationWindow(item, path, extract, create);
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        using var tokenSource = new CancellationTokenSource();
        cancellation = tokenSource;
        ProgressView.Begin();
        var progress = new Progress<ArchiveProgress>(value =>
        {
            if (cancellation == tokenSource && !tokenSource.IsCancellationRequested)
                ProgressView.Report(value);
        });
        bool dismiss = false;
        try
        {
            var engine = new ArchiveService(Path.Combine(AppContext.BaseDirectory, "engine", "7z.exe"));
            await ExecuteAsync(engine, progress, tokenSource.Token);
            if (action == ExplorerAction.Test)
                ShowOutcome("完整性校验通过", success: true);
            else
                dismiss = true;
        }
        catch (OperationCanceledException)
        {
            dismiss = true;
        }
        catch (Exception error) when (ArchiveDialogs.IsOperationError(error))
        {
            ShowOutcome(error.Message, success: false);
        }
        finally
        {
            cancellation = null;
            ProgressView.Stop();
            ActionButton.Content = "关闭";
            ActionButton.IsEnabled = true;
            if (dismiss)
                Close();
        }
    }

    private async Task ExecuteAsync(ArchiveService engine, IProgress<ArchiveProgress> progress, CancellationToken token)
    {
        switch (action)
        {
            case ExplorerAction.Compress:
                await Task.Run(() => engine.CreateAsync(sources, destination, compression!, progress, token), token);
                break;
            case ExplorerAction.QuickZip:
            case ExplorerAction.Quick7z:
                var format = ArchiveFormat.All.First(candidate => candidate.Codec == (action == ExplorerAction.QuickZip ? "zip" : "7z"));
                await Task.Run(() => engine.CreateNextToAsync(path, format, 0, progress, token), token);
                break;
            case ExplorerAction.Test:
                await ArchiveDialogs.WithPasswordAsync(this, async password =>
                {
                    await engine.TestAsync(path, password, threads, progress, token);
                    return true;
                }, null, token);
                break;
            default:
                await ArchiveDialogs.WithPasswordAsync(this, password =>
                    engine.ExtractAsync(path, destination, mode, password, threads, progress, token), null, token);
                break;
        }
    }

    private void ShowOutcome(string text, bool success)
    {
        Outcome.Text = text;
        Outcome.Visibility = Visibility.Visible;
        if (success)
            ProgressView.Finish();
        else
            ProgressView.Visibility = Visibility.Collapsed;
    }

    private void OnAction(object sender, RoutedEventArgs e)
    {
        if (cancellation is null)
        {
            Close();
            return;
        }
        cancellation.Cancel();
        ProgressView.Report(new ArchiveProgress("正在取消"));
        ActionButton.IsEnabled = false;
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (cancellation is null)
            return;
        e.Cancel = true;
        OnAction(this, new RoutedEventArgs());
    }
}
