using Microsoft.Win32;
using System.IO;
using System.Runtime.InteropServices;

namespace Zipvelto;

internal static class ExplorerCommand
{
    public const string Switch = "--smart-extract";
    private static readonly string[] Extensions =
        [".7z", ".zip", ".rar", ".tar", ".gz", ".tgz", ".xz", ".txz", ".bz2", ".tbz", ".tbz2",
         ".zst", ".cab", ".iso", ".wim", ".001", ".arj", ".lzma", ".cpio"];

    public static bool IsArchivePath(string path) =>
        Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    public static void SetEnabled(bool enabled)
    {
        var executable = Environment.ProcessPath;
        if (enabled && (executable is null || !Path.GetFileName(executable).Equals("Zipvelto.exe", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("请运行便携包中的 Zipvelto.exe 来添加右键菜单。");

        foreach (string extension in Extensions)
        {
            string keyPath = $@"Software\Classes\SystemFileAssociations\{extension}\shell\Zipvelto.SmartExtract";
            if (!enabled)
            {
                Registry.CurrentUser.DeleteSubKeyTree(keyPath, throwOnMissingSubKey: false);
                continue;
            }

            using var verb = Registry.CurrentUser.CreateSubKey(keyPath);
            verb.SetValue("MUIVerb", "使用 Zipvelto 智能解压");
            verb.SetValue("Icon", $"\"{executable}\",0");
            verb.SetValue("MultiSelectModel", "Single");
            using var command = verb.CreateSubKey("command");
            command.SetValue(null, $"\"{executable}\" {Switch} \"%1\"");
        }
        NotifyShell(0x08000000, 0, 0, 0);
    }

    [DllImport("shell32.dll", EntryPoint = "SHChangeNotify", ExactSpelling = true)]
    private static extern void NotifyShell(int eventId, uint flags, nint item1, nint item2);
}
