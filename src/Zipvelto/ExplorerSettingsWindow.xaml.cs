using System.IO;
using System.Security;
using System.Windows;

namespace Zipvelto;

public partial class ExplorerSettingsWindow : Window
{
    private Choice[] choices = [];

    public ExplorerSettingsWindow()
    {
        InitializeComponent();
        ShowChoices(ExplorerCommand.SavedSelection());
    }

    private void ShowChoices(int mask)
    {
        choices = ExplorerCommand.Items.Select(item => new Choice(item, (mask & item.Mask) != 0)).ToArray();
        ArchiveChoices.ItemsSource = choices.Where(choice => choice.Item.ArchiveOnly).ToArray();
        CompressionChoices.ItemsSource = choices.Where(choice => !choice.Item.ArchiveOnly).ToArray();
    }

    private void OnReset(object sender, RoutedEventArgs e) =>
        ShowChoices(ExplorerCommand.Items.Sum(item => item.Mask));

    private void OnSave(object sender, RoutedEventArgs e)
    {
        try
        {
            ExplorerCommand.SaveSelection(choices.Where(choice => choice.Enabled).Sum(choice => choice.Item.Mask));
            DialogResult = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or InvalidOperationException)
        {
            ErrorText.Text = ex.Message;
            ErrorText.Visibility = Visibility.Visible;
        }
    }

    private sealed class Choice(ExplorerMenuItem item, bool enabled)
    {
        internal ExplorerMenuItem Item { get; } = item;
        public string Label => Item.Label;
        public bool Enabled { get; set; } = enabled;
    }
}
