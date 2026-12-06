using Microsoft.Win32;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Zipvelto.Core;

namespace Zipvelto;

public partial class MainWindow : Window
{
    private readonly string enginePath = Path.Combine(AppContext.BaseDirectory, "engine", "7z.exe");
    private readonly string[] startupArguments;
    private ArchiveService? service;
    private ArchiveContents? contents;
    private string? archive;
    private string? archivePassword;
    private string? lastOutput;
    private CancellationTokenSource? operation;
    private bool closeWhenDone;

    private int Threads => ThreadBox.SelectedValue is int value ? value : 0;
    private ArchiveService Engine => service ??= new ArchiveService(enginePath);

    public MainWindow(string[] startupArguments)
    {
        this.startupArguments = startupArguments;
        InitializeComponent();
        ThreadBox.ItemsSource = UiOptions.Threads;
        ThreadBox.SelectedIndex = 0;
        RefreshActions();
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        if (startupArguments is [var command, var path] &&
            ExplorerCommand.Items.FirstOrDefault(item => item.Argument == command) is { } item)
            await RunExplorerActionAsync(item, path);
        else if (startupArguments is [var archivePath, ..] && File.Exists(archivePath))
            await OpenAsync(Path.GetFullPath(archivePath));
    }

    private async Task RunExplorerActionAsync(ExplorerMenuItem item, string path)
    {
        if (!(item.ArchiveOnly ? File.Exists(path) : Path.Exists(path)))
        {
            StatusText.Text = "找不到所选文件或文件夹";
            return;
        }
        path = Path.GetFullPath(path);
        switch (item.Action)
        {
            case ExplorerAction.Open:
                await OpenAsync(path);
                break;
            case ExplorerAction.ExtractDialog:
                await ShowExtractDialogAsync(path, []);
                break;
            case ExplorerAction.Test:
                await TestArchiveAsync(path);
                break;
            case ExplorerAction.Compress:
                await CreateAsync([path]);
                break;
            case ExplorerAction.QuickZip:
            case ExplorerAction.Quick7z:
                var codec = item.Action == ExplorerAction.QuickZip ? "zip" : "7z";
                var format = ArchiveFormat.All.First(candidate => candidate.Codec == codec);
                int threads = Threads;
                await RunCreateAsync((progress, token) => Engine.CreateNextToAsync(path, format, threads, progress, token));
                break;
            case ExplorerAction.SmartExtract:
            case ExplorerAction.ExtractHere:
            case ExplorerAction.ExtractFolder:
                var mode = item.Action switch
                {
                    ExplorerAction.ExtractHere => ExtractionMode.Here,
                    ExplorerAction.ExtractFolder => ExtractionMode.Folder,
                    _ => ExtractionMode.Smart
                };
                await ExtractToAsync(path, Path.GetDirectoryName(path)!, mode, null);
                break;
        }
    }

    private async void OnOpen(object sender, RoutedEventArgs e) => await BrowseAsync();

    private async Task BrowseAsync()
    {
        if (operation is not null)
            return;
        var dialog = new OpenFileDialog
        {
            Title = "打开压缩包",
            Filter = "常用压缩包|*.7z;*.zip;*.rar;*.tar;*.gz;*.tgz;*.xz;*.txz;*.bz2;*.tbz;*.tbz2;*.zst;*.cab;*.iso;*.wim;*.001|所有文件|*.*"
        };
        if (dialog.ShowDialog(this) == true)
            await OpenAsync(dialog.FileName);
    }

    private Task OpenAsync(string path) => RunAsync(async (progress, token) =>
    {
        await LoadAsync(path, path == archive ? archivePassword : null, token);
        return $"已打开 {Path.GetFileName(path)}";
    });

    private async Task LoadAsync(string path, string? password, CancellationToken token)
    {
        var (result, usedPassword) = await WithPasswordAsync(
            value => Engine.ReadAsync(path, value, token), password, token);
        token.ThrowIfCancellationRequested();
        archive = path;
        archivePassword = usedPassword;
        contents = result;
        ArchiveName.Text = Path.GetFileName(path);
        Title = $"Zipvelto — {ArchiveName.Text}";
        ArchiveDetails.Text = $"{result.Format.ToUpperInvariant()}  ·  {result.Entries.Count:N0} 项  ·  {UiOptions.FileSize(new FileInfo(path).Length)}";
        if (result.IsEncrypted || usedPassword is not null)
            ArchiveDetails.Text += "  ·  已加密";
        ArchiveName.ToolTip = path;
        FilterBox.Clear();
        EntryGrid.ItemsSource = result.Entries;
        EmptyView.Visibility = Visibility.Collapsed;
        ArchiveView.Visibility = Visibility.Visible;
    }

    private async void OnCreate(object sender, RoutedEventArgs e) => await CreateAsync([]);

    private async Task CreateAsync(IReadOnlyCollection<string> paths)
    {
        if (operation is not null)
            return;
        var dialog = new SourceWindow(paths, Threads, creating: true) { Owner = this };
        if (dialog.ShowDialog() != true)
            return;
        await RunCreateAsync((progress, token) =>
            Engine.CreateAsync(dialog.Sources, dialog.Destination!, dialog.Options!, progress, token),
            dialog.Options!.Password);
    }

    private Task RunCreateAsync(
        Func<IProgress<ArchiveProgress>, CancellationToken, Task<IReadOnlyList<string>>> create, string? password = null) =>
        RunAsync(async (progress, token) =>
        {
            var files = await Task.Run(() => create(progress, token), token);
            lastOutput = Path.GetDirectoryName(files[0]);
            await LoadAsync(files[0], password, token);
            return files.Count == 1
                ? $"已创建 {Path.GetFileName(files[0])}"
                : $"已创建 {files.Count} 个分卷，从 {Path.GetFileName(files[0])} 开始";
        });

    private async void OnExtract(object sender, RoutedEventArgs e) => await ExtractAsync();

    private async Task ExtractAsync()
    {
        if (archive is not { } path || operation is not null)
            return;
        var selected = EntryGrid.SelectedItems.OfType<ArchiveEntry>().ToArray();
        await ShowExtractDialogAsync(path, selected);
    }

    private async Task ShowExtractDialogAsync(string path, ArchiveEntry[] selected)
    {
        var dialog = new ExtractWindow(Path.GetDirectoryName(path)!, selected.Length) { Owner = this };
        if (dialog.ShowDialog() != true)
            return;
        await ExtractToAsync(path, dialog.Destination, dialog.Mode, dialog.SelectedOnly ? selected : null);
    }

    private Task ExtractToAsync(string path, string destination, ExtractionMode mode, ArchiveEntry[]? selection) =>
        RunAsync(async (progress, token) =>
        {
            var threads = Threads;
            var (result, password) = await WithPasswordAsync(value => Engine.ExtractAsync(
                path, destination, mode, value, threads, progress, token, selection),
                path == archive ? archivePassword : null, token);
            if (path == archive)
                archivePassword = password;
            lastOutput = result.Destination;
            return result.ParallelWorkers > 1 ? $"解压完成 · {result.ParallelWorkers} 路并行" : "解压完成";
        });

    private async void OnTest(object sender, RoutedEventArgs e)
    {
        if (archive is { } path)
            await TestArchiveAsync(path);
    }

    private Task TestArchiveAsync(string path) =>
        RunAsync(async (progress, token) =>
        {
            var threads = Threads;
            var (_, password) = await WithPasswordAsync(async value =>
            {
                await Engine.TestAsync(path, value, threads, progress, token);
                return true;
            }, path == archive ? archivePassword : null, token);
            if (path == archive)
                archivePassword = password;
            return "完整性校验通过";
        });

    private async void OnAdd(object sender, RoutedEventArgs e)
    {
        if (!CanEdit || operation is not null)
            return;
        var dialog = new SourceWindow([], Threads, creating: false) { Owner = this };
        if (dialog.ShowDialog() == true)
            await EditAsync(dialog.Sources, null);
    }

    private async void OnDelete(object sender, RoutedEventArgs e)
    {
        if (!CanEdit || operation is not null)
            return;
        var selected = EntryGrid.SelectedItems.OfType<ArchiveEntry>().ToArray();
        if (selected.Length == 0 || MessageBox.Show(this, $"从压缩包删除所选的 {selected.Length} 项？",
                "Zipvelto", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK)
            return;
        await EditAsync(null, selected);
    }

    private Task EditAsync(IReadOnlyCollection<string>? sources, IReadOnlyCollection<ArchiveEntry>? selection)
    {
        var path = archive!;
        return RunAsync(async (progress, token) =>
        {
            var threads = Threads;
            var (_, password) = await WithPasswordAsync(async value =>
            {
                await Engine.UpdateAsync(path, sources, selection, value, threads, progress, token);
                return true;
            }, archivePassword, token);
            await LoadAsync(path, password, token);
            return sources is null ? "已从压缩包删除所选项目" : "已更新压缩包";
        });
    }

    private async Task<(T Result, string? Password)> WithPasswordAsync<T>(
        Func<string?, Task<T>> action, string? password, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var candidate = password;
            try
            {
                return (await Task.Run(() => action(candidate), token), candidate);
            }
            catch (ArchivePasswordException)
            {
                token.ThrowIfCancellationRequested();
                var dialog = new PasswordWindow(password is not null) { Owner = this };
                if (dialog.ShowDialog() != true)
                    throw new OperationCanceledException();
                password = dialog.Password;
            }
        }
    }

    private async Task RunAsync(Func<IProgress<ArchiveProgress>, CancellationToken, Task<string>> action)
    {
        if (operation is not null)
            return;
        using var cancellation = new CancellationTokenSource();
        operation = cancellation;
        lastOutput = null;
        StatusText.Text = "正在处理";
        var progress = new Progress<ArchiveProgress>(value =>
        {
            if (operation != cancellation || cancellation.IsCancellationRequested)
                return;
            StatusText.Text = value.Message;
            TaskProgress.IsIndeterminate = value.Percent is null;
            TaskProgress.Value = value.Percent ?? 0;
        });
        TaskProgress.IsIndeterminate = true;
        RefreshActions();
        try
        {
            StatusText.Text = await action(progress, cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "操作已取消";
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or
            UnauthorizedAccessException or ArgumentException or InvalidOperationException or Win32Exception)
        {
            StatusText.Text = "操作失败";
            MessageBox.Show(this, ex.Message, "Zipvelto", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            operation = null;
            RefreshActions();
            if (closeWhenDone)
                Close();
        }
    }

    private bool CanEdit => archive is not null && contents?.Format is "7z" or "zip" &&
        string.Equals(Path.GetExtension(archive), "." + contents.Format, StringComparison.OrdinalIgnoreCase);

    private void RefreshActions()
    {
        bool busy = operation is not null;
        Toolbar.IsEnabled = !busy;
        SettingsButton.IsEnabled = !busy;
        ThreadBox.IsEnabled = !busy;
        EmptyView.IsEnabled = !busy;
        ArchiveView.IsEnabled = !busy;
        TestButton.IsEnabled = archive is not null;
        ExtractButton.IsEnabled = contents?.Entries.Count > 0;
        AddButton.IsEnabled = CanEdit;
        DeleteButton.IsEnabled = CanEdit && EntryGrid.SelectedItems.Count > 0;
        CancelButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        CancelButton.IsEnabled = !(operation?.IsCancellationRequested ?? false);
        TaskProgress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        ShowOutputButton.Visibility = lastOutput is not null && !busy ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DeleteButton is not null && sender is DataGrid grid)
            DeleteButton.IsEnabled = CanEdit && grid.SelectedItems.Count > 0;
    }

    private void OnFilter(object sender, TextChangedEventArgs e)
    {
        if (EntryGrid?.ItemsSource is not { } entries)
            return;
        var query = FilterBox.Text.Trim();
        CollectionViewSource.GetDefaultView(entries).Filter = query.Length == 0
            ? null
            : item => item is ArchiveEntry entry && entry.Path.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        operation?.Cancel();
        CancelButton.IsEnabled = false;
        StatusText.Text = "正在取消";
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (operation is null)
            return;
        e.Cancel = true;
        closeWhenDone = true;
        OnCancel(this, new RoutedEventArgs());
    }

    private void OnShowOutput(object sender, RoutedEventArgs e)
    {
        if (lastOutput is not { } path)
            return;
        if (!Directory.Exists(path))
        {
            StatusText.Text = "输出目录不存在";
            return;
        }
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    private void OnSettings(object sender, RoutedEventArgs e)
    {
        var dialog = new ExplorerSettingsWindow { Owner = this };
        if (dialog.ShowDialog() == true)
            StatusText.Text = "已更新资源管理器右键菜单";
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = operation is null && e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (operation is not null || e.Data.GetData(DataFormats.FileDrop) is not string[] paths)
            return;
        if (paths is [var path] && File.Exists(path) && ExplorerCommand.IsArchivePath(path))
            await OpenAsync(path);
        else
            await CreateAsync(paths);
    }

    private async void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (operation is not null || Keyboard.Modifiers != ModifierKeys.Control)
            return;
        switch (e.Key)
        {
            case Key.O: e.Handled = true; await BrowseAsync(); break;
            case Key.N: e.Handled = true; await CreateAsync([]); break;
            case Key.E when ExtractButton.IsEnabled: e.Handled = true; await ExtractAsync(); break;
        }
    }
}
