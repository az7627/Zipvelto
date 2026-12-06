using Microsoft.Win32;
using System.IO;
using System.Runtime.InteropServices;

namespace Zipvelto;

internal enum ExplorerAction
{
    Open = 0, SmartExtract = 1, ExtractHere = 2, ExtractFolder = 3, ExtractDialog = 4,
    Test = 5, Compress = 6, QuickZip = 7, Quick7z = 8
}

internal sealed record ExplorerMenuItem(ExplorerAction Action, string Label, string Argument, bool ArchiveOnly)
{
    public int Mask => 1 << (int)Action;
    public string Verb => $"{(int)Action:00}{Action}";
}

internal static class ExplorerCommand
{
    public const string Register = "--register-explorer";
    public const string Unregister = "--unregister-explorer";
    private const string Classes = @"Software\Classes";
    private const string Preferences = @"Software\Zipvelto";
    private const string SelectionValue = "ExplorerCommands";

    private static readonly string[] Extensions =
        [".7z", ".zip", ".rar", ".tar", ".gz", ".tgz", ".xz", ".txz", ".bz2", ".tbz", ".tbz2",
         ".zst", ".tzst", ".cab", ".iso", ".wim", ".001", ".arj", ".lzma", ".cpio"];

    private static readonly string[] ArchiveRoots = Extensions
        .Select(extension => $@"SystemFileAssociations\{extension}\shell\Zipvelto.Archive").ToArray();

    private static readonly string[] CompressionRoots = [@"*\shell\Zipvelto.Compress", @"Directory\shell\Zipvelto.Compress"];

    public static IReadOnlyList<ExplorerMenuItem> Items { get; } =
    [
        new(ExplorerAction.Open, "用 Zipvelto 打开", "--open", true),
        new(ExplorerAction.SmartExtract, "智能解压", "--smart-extract", true),
        new(ExplorerAction.ExtractHere, "解压到当前位置", "--extract-here", true),
        new(ExplorerAction.ExtractFolder, "解压到同名文件夹", "--extract-folder", true),
        new(ExplorerAction.ExtractDialog, "解压到…", "--extract-to", true),
        new(ExplorerAction.Test, "校验压缩包", "--test", true),
        new(ExplorerAction.Compress, "添加到压缩包…", "--compress", false),
        new(ExplorerAction.QuickZip, "快速压缩为 ZIP", "--compress-zip", false),
        new(ExplorerAction.Quick7z, "快速压缩为 7z", "--compress-7z", false)
    ];

    public static bool IsArchivePath(string path) =>
        Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    public static int SavedSelection()
    {
        using var settings = Registry.CurrentUser.OpenSubKey(Preferences);
        return settings?.GetValue(SelectionValue) is int mask ? mask : Items.Sum(item => item.Mask);
    }

    public static void SaveSelection(int mask)
    {
        Apply(mask);
        using var settings = Registry.CurrentUser.CreateSubKey(Preferences);
        settings.SetValue(SelectionValue, mask, RegistryValueKind.DWord);
    }

    public static void Apply(int mask)
    {
        var executable = Environment.ProcessPath;
        if (executable is null || !Path.GetFileName(executable).Equals("Zipvelto.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("请运行已安装的 Zipvelto.exe 来配置右键菜单。");

        ApplyGroup(mask, ArchiveRoots, "Zipvelto.Explorer.Archive", "Zipvelto", executable, archiveOnly: true);
        ApplyGroup(mask, CompressionRoots, "Zipvelto.Explorer.Compress", "Zipvelto 压缩", executable, archiveOnly: false);
        RemoveLegacyMenus();
        NotifyShell(0x08000000, 0, 0, 0); // SHCNE_ASSOCCHANGED
    }

    public static void Remove()
    {
        foreach (var root in ArchiveRoots.Concat(CompressionRoots))
            Delete(root);
        Delete("Zipvelto.Explorer.Archive");
        Delete("Zipvelto.Explorer.Compress");
        RemoveLegacyMenus();
        NotifyShell(0x08000000, 0, 0, 0);
    }

    private static void ApplyGroup(
        int mask, string[] roots, string commandGroup, string caption, string executable, bool archiveOnly)
    {
        bool hasEntries = false;
        foreach (var entry in Items.Where(item => item.ArchiveOnly == archiveOnly))
        {
            var path = $@"{commandGroup}\shell\{entry.Verb}";
            if ((mask & entry.Mask) == 0)
            {
                Delete(path);
                continue;
            }

            hasEntries = true;
            using var verb = Registry.CurrentUser.CreateSubKey($@"{Classes}\{path}");
            verb.SetValue("MUIVerb", entry.Label);
            verb.SetValue("MultiSelectModel", "Single");
            using var command = verb.CreateSubKey("command");
            command.SetValue(null, $"\"{executable}\" {entry.Argument} \"%1\"");
        }

        foreach (var root in roots)
        {
            if (!hasEntries)
            {
                Delete(root);
                continue;
            }

            using var menu = Registry.CurrentUser.CreateSubKey($@"{Classes}\{root}");
            menu.SetValue(null, "");
            menu.SetValue("MUIVerb", caption);
            menu.SetValue("Icon", $"\"{executable}\",0");
            menu.SetValue("MultiSelectModel", "Single");
            menu.SetValue("ExtendedSubCommandsKey", commandGroup);
        }

        if (!hasEntries)
            Delete(commandGroup);
    }

    private static void RemoveLegacyMenus()
    {
        foreach (var extension in Extensions)
            Delete($@"SystemFileAssociations\{extension}\shell\Zipvelto.SmartExtract");
    }

    private static void Delete(string path) =>
        Registry.CurrentUser.DeleteSubKeyTree($@"{Classes}\{path}", throwOnMissingSubKey: false);

    [DllImport("shell32.dll", EntryPoint = "SHChangeNotify", ExactSpelling = true)]
    private static extern void NotifyShell(int eventId, uint flags, nint item1, nint item2);
}
