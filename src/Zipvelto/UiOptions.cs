using System.Globalization;
using System.Windows.Data;
using Zipvelto.Core;

namespace Zipvelto;

public sealed record UiChoice<T>(string Label, T Value);

public static class UiOptions
{
    public static IReadOnlyList<UiChoice<int>> Threads { get; } =
    [
        new("自动", 0), new("1", 1), new("2", 2), new("4", 4),
        new("8", 8), new("16", 16), new("32", 32), new("64", 64)
    ];

    public static string PresetLabel(CompressionPreset preset) => preset switch
    {
        CompressionPreset.Store => "仅存储",
        CompressionPreset.Fast => "快速",
        CompressionPreset.Maximum => "最高",
        _ => "平衡"
    };

    public static string FileSize(long bytes)
    {
        if (bytes < 1024)
            return $"{bytes:N0} B";
        double size = bytes;
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB", "PiB"];
        int unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }
        return $"{size:N1} {units[unit]}";
    }
}

public sealed class FileSizeConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is long bytes ? UiOptions.FileSize(bytes) : "—";

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
