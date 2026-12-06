using Microsoft.Win32;
using System.IO;
using System.Windows;
using Zipvelto.Core;

namespace Zipvelto;

public partial class ExtractWindow : Window
{
    public string Destination { get; private set; } = "";
    public ExtractionMode Mode { get; private set; }
    public bool SelectedOnly { get; private set; }
    public int Threads { get; private set; }

    public ExtractWindow(string destination, int selectedCount, int threads)
    {
        InitializeComponent();
        DestinationBox.Text = destination;
        ThreadsBox.ItemsSource = UiOptions.Threads;
        ThreadsBox.SelectedValue = threads;
        SelectionBox.Content = $"只解压所选的 {selectedCount} 项";
        SelectionBox.Visibility = selectedCount > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnBrowse(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "选择解压位置", InitialDirectory = DestinationBox.Text };
        if (dialog.ShowDialog(this) == true)
            DestinationBox.Text = dialog.FolderName;
    }

    private void OnConfirm(object sender, RoutedEventArgs e)
    {
        var path = DestinationBox.Text.Trim();
        if (path.Length == 0 || !Path.IsPathFullyQualified(path))
        {
            ErrorText.Text = "请输入完整的目标目录路径，或通过“浏览”选择目录。";
            ErrorText.Visibility = Visibility.Visible;
            return;
        }
        Destination = path;
        Mode = SmartOption.IsChecked == true ? ExtractionMode.Smart :
            HereOption.IsChecked == true ? ExtractionMode.Here : ExtractionMode.Folder;
        SelectedOnly = SelectionBox.IsChecked == true;
        Threads = ThreadsBox.SelectedValue is int value ? value : 0;
        DialogResult = true;
    }
}
