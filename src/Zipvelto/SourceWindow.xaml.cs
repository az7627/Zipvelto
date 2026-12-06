using Microsoft.Win32;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Zipvelto.Core;

namespace Zipvelto;

public partial class SourceWindow : Window
{
    private readonly ObservableCollection<string> selected = [];
    private readonly bool creating;
    private bool suggestedDestination = true;
    private bool writingSuggestion;
    private bool ready;

    public IReadOnlyCollection<string> Sources { get; private set; } = [];
    public string? Destination { get; private set; }
    public CompressionOptions? Options { get; private set; }

    public SourceWindow(IEnumerable<string> paths, int threads, bool creating)
    {
        this.creating = creating;
        InitializeComponent();
        MaxHeight = SystemParameters.WorkArea.Height - 24;
        Title = creating ? "新建压缩包" : "添加到压缩包";
        Heading.Text = Title;
        ConfirmButton.Content = creating ? "开始压缩" : "添加";
        CreationFields.Visibility = creating ? Visibility.Visible : Visibility.Collapsed;
        SourceList.ItemsSource = selected;
        FormatBox.ItemsSource = ArchiveFormat.All;
        FormatBox.SelectedIndex = 0;
        PresetBox.ItemsSource = Enum.GetValues<CompressionPreset>()
            .Select(preset => new UiChoice<CompressionPreset>(UiOptions.PresetLabel(preset), preset)).ToArray();
        PresetBox.SelectedIndex = 2;
        ThreadBox.ItemsSource = UiOptions.Threads;
        ThreadBox.SelectedValue = threads;
        DictionaryBox.ItemsSource = new[] { 0, 1, 4, 8, 16, 32, 64, 128, 256 }
            .Select(size => new UiChoice<int>(size == 0 ? "自动" : $"{size} MiB", size)).ToArray();
        DictionaryBox.SelectedValue = 0;
        ready = true;
        SetMethods();
        AddPaths(paths);
        RefreshFormat();
    }

    private ArchiveFormat Format => (ArchiveFormat)FormatBox.SelectedItem;

    private void OnAddFiles(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "选择文件", Multiselect = true };
        if (dialog.ShowDialog(this) == true)
            AddPaths(dialog.FileNames);
    }

    private void OnAddFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "选择文件夹", Multiselect = true };
        if (dialog.ShowDialog(this) == true)
            AddPaths(dialog.FolderNames);
    }

    private void OnRemove(object sender, RoutedEventArgs e)
    {
        foreach (var path in SourceList.SelectedItems.Cast<string>().ToArray())
            selected.Remove(path);
        SuggestDestination();
    }

    private void AddPaths(IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            if (Path.Exists(path) && !selected.Contains(path, StringComparer.OrdinalIgnoreCase))
                selected.Add(path);
        }
        SuggestDestination();
    }

    private void OnBrowseOutput(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "保存压缩包",
            DefaultExt = Format.Extension,
            Filter = $"{Format.Name} 压缩包|*{Format.Extension}",
            FileName = DestinationBox.Text.Trim(),
            OverwritePrompt = false
        };
        if (dialog.ShowDialog(this) == true)
            DestinationBox.Text = dialog.FileName;
    }

    private void OnFormatChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ready || FormatBox.SelectedItem is not ArchiveFormat)
            return;
        SetMethods();
        RefreshFormat();
        if (!suggestedDestination && !string.IsNullOrWhiteSpace(DestinationBox.Text))
        {
            var path = DestinationBox.Text.Trim();
            var former = ArchiveFormat.All.OrderByDescending(item => item.Extension.Length)
                .FirstOrDefault(item => path.EndsWith(item.Extension, StringComparison.OrdinalIgnoreCase));
            if (former is not null)
                DestinationBox.Text = path[..^former.Extension.Length] + Format.Extension;
        }
        SuggestDestination();
    }

    private void OnDestinationChanged(object sender, TextChangedEventArgs e)
    {
        if (ready && !writingSuggestion)
            suggestedDestination = string.IsNullOrWhiteSpace(DestinationBox.Text);
    }

    private void OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (ready)
            RefreshFormat();
    }

    private void OnAdvancedChanged(object sender, RoutedEventArgs e)
    {
        if (ready)
            RefreshFormat();
    }

    private void SetMethods()
    {
        MethodBox.ItemsSource = Format.AllowedMethods.Select(method => new UiChoice<CompressionMethod>(
            method == CompressionMethod.Automatic ? "自动" : method.ToString(), method)).ToArray();
        MethodBox.SelectedValue = CompressionMethod.Automatic;
    }

    private void RefreshFormat()
    {
        PresetBox.IsEnabled = Format.SupportsLevel;
        SolidBox.IsEnabled = Format.Codec == "7z";
        EncryptionBox.IsEnabled = Format.SupportsEncryption;
        PasswordLabel.Text = Format.Codec == "zip" ? "密码（可选，仅 ASCII）" : "密码（可选）";
        EncryptNamesBox.IsEnabled = Format.Codec == "7z" && EncryptionBox.Password.Length > 0;
        bool compressed = PresetBox.SelectedValue is not CompressionPreset.Store;
        bool tunable = Format.AllowedMethods.Count > 1;
        AdvancedOptions.Visibility = tunable ? Visibility.Visible : Visibility.Collapsed;
        MethodBox.IsEnabled = tunable && compressed;
        DictionaryBox.IsEnabled = compressed && MethodBox.SelectedValue is CompressionMethod method &&
            Format.SupportsDictionary(method);
        SolidBlockBox.IsEnabled = compressed && SolidBox.IsEnabled && SolidBox.IsChecked == true;
    }

    private void SuggestDestination()
    {
        if (!creating || !suggestedDestination)
            return;
        writingSuggestion = true;
        DestinationBox.Text = selected.Count == 0
            ? ""
            : Path.Combine(Path.GetDirectoryName(selected[0]) ?? "", DefaultName() + Format.Extension);
        writingSuggestion = false;
    }

    private string DefaultName()
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(selected[0]));
        return Format.SingleFile || Directory.Exists(selected[0]) ? name : Path.GetFileNameWithoutExtension(name);
    }

    private void OnConfirm(object sender, RoutedEventArgs e)
    {
        if (selected.Count == 0)
        {
            ShowError("请添加至少一个文件或文件夹。");
            return;
        }
        if (creating)
        {
            string path = DestinationBox.Text.Trim();
            if (path.Length == 0 || !Path.IsPathFullyQualified(path))
            {
                ShowError("请输入完整的保存路径，或通过“浏览”选择保存位置。");
                return;
            }
            if (!path.EndsWith(Format.Extension, StringComparison.OrdinalIgnoreCase))
                path += Format.Extension;
            string volumeText = VolumeBox.Text.Trim();
            int volumes = 0;
            if (volumeText.Length > 0 && (!int.TryParse(volumeText, out volumes) || volumes <= 0))
            {
                ShowError("分卷大小请输入一个正整数，单位为 MiB。");
                return;
            }
            if (Format.SingleFile && (selected.Count != 1 || !File.Exists(selected[0])))
            {
                ShowError("此格式只支持单个文件，多文件请使用 TAR 的压缩格式。");
                return;
            }
            int solidBlock = 256;
            if (SolidBlockBox.IsEnabled && (!int.TryParse(SolidBlockBox.Text.Trim(), out solidBlock) || solidBlock is < 1 or > 4096))
            {
                ShowError("固实块大小请输入 1 到 4096 MiB 之间的整数。");
                return;
            }
            Destination = path;
            Options = new CompressionOptions(Format, (CompressionPreset)PresetBox.SelectedValue,
                (int)ThreadBox.SelectedValue, Format.SupportsEncryption ? EncryptionBox.Password : null,
                EncryptNamesBox.IsEnabled && EncryptNamesBox.IsChecked == true,
                SolidBox.IsChecked == true, volumes,
                MethodBox.IsEnabled && MethodBox.SelectedValue is CompressionMethod method ? method : CompressionMethod.Automatic,
                DictionaryBox.IsEnabled && DictionaryBox.SelectedValue is int size ? size : 0, solidBlock);
        }
        Sources = selected.ToArray();
        DialogResult = true;
    }

    private void ShowError(string text)
    {
        ErrorText.Text = text;
        ErrorText.Visibility = Visibility.Visible;
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths)
            AddPaths(paths);
    }
}
