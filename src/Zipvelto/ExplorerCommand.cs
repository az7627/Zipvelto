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
    private const string ArchiveGroup = "Zipvelto.Explorer.Archive";
    private const string FileGroup = "Zipvelto.Explorer.Files";
    private const string ArchiveProgId = "Zipvelto.Archive";
    private const string ApplicationKey = @"Applications\Zipvelto.exe";

    private static readonly string[] Extensions =
        [".7z", ".zip", ".rar", ".tar", ".gz", ".tgz", ".xz", ".txz", ".bz2", ".tbz", ".tbz2",
         ".zst", ".tzst", ".cab", ".iso", ".wim", ".001", ".arj", ".lzma", ".cpio"];

    private static readonly string[] ArchiveRoots = Extensions
        .Select(extension => $@"SystemFileAssociations\{extension}\shell\Zipvelto.Menu").ToArray();

    private const string FileRoot = @"*\shell\Zipvelto.Menu";
    private const string DirectoryRoot = @"Directory\shell\Zipvelto.Menu";
    private static readonly string ArchiveFilter = string.Join(" OR ",
        Extensions.Select(extension => $"System.FileExtension:=\"{extension}\""));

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

    public static ExplorerMenuItem? FindAction(string argument) =>
        Items.FirstOrDefault(item => item.Argument == argument);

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

        RemoveLegacyMenus();
        var enabled = Items.Where(item => (mask & item.Mask) != 0).ToArray();
        var compression = enabled.Where(item => !item.ArchiveOnly).ToArray();
        bool hasArchiveMenu = enabled.Any(item => item.ArchiveOnly);
        ApplyGroup(ArchiveGroup, hasArchiveMenu ? enabled : [], executable);
        ApplyGroup(FileGroup, compression, executable);
        foreach (var root in ArchiveRoots)
            ApplyRoot(root, hasArchiveMenu ? ArchiveGroup : null, executable);
        ApplyRoot(FileRoot, compression.Length > 0 ? FileGroup : null, executable,
            hasArchiveMenu ? $"NOT ({ArchiveFilter})" : null);
        ApplyRoot(DirectoryRoot, compression.Length > 0 ? FileGroup : null, executable);
        RegisterOpenWith(executable);
        NotifyShell(0x08000000, 0, 0, 0); // SHCNE_ASSOCCHANGED
    }

    public static void Remove()
    {
        foreach (var root in ArchiveRoots.Concat([FileRoot, DirectoryRoot]))
            Delete(root);
        Delete(ArchiveGroup);
        Delete(FileGroup);
        Delete(ApplicationKey);
        Delete(ArchiveProgId);
        foreach (var extension in Extensions)
        {
            using var choices = Registry.CurrentUser.OpenSubKey($@"{Classes}\{extension}\OpenWithProgids", writable: true);
            choices?.DeleteValue(ArchiveProgId, throwOnMissingValue: false);
        }
        RemoveLegacyMenus();
        NotifyShell(0x08000000, 0, 0, 0);
    }

    private static void ApplyGroup(string commandGroup, ExplorerMenuItem[] enabled, string executable)
    {
        if (enabled.Length == 0)
        {
            Delete(commandGroup);
            return;
        }
        foreach (var entry in Items)
        {
            var path = $@"{commandGroup}\shell\{entry.Verb}";
            if (!enabled.Contains(entry))
            {
                Delete(path);
                continue;
            }

            using var verb = Registry.CurrentUser.CreateSubKey($@"{Classes}\{path}");
            verb.SetValue("MUIVerb", entry.Label);
            verb.SetValue("MultiSelectModel", "Single");
            using var command = verb.CreateSubKey("command");
            command.SetValue(null, $"\"{executable}\" {entry.Argument} \"%1\"");
        }
    }

    private static void ApplyRoot(string root, string? commandGroup, string executable, string? appliesTo = null)
    {
        if (commandGroup is null)
        {
            Delete(root);
            return;
        }
        using var menu = Registry.CurrentUser.CreateSubKey($@"{Classes}\{root}");
        menu.SetValue(null, "");
        menu.SetValue("MUIVerb", "Zipvelto");
        menu.SetValue("Icon", $"\"{executable}\",0");
        menu.SetValue("MultiSelectModel", "Single");
        menu.SetValue("ExtendedSubCommandsKey", commandGroup);
        if (appliesTo is null)
            menu.DeleteValue("AppliesTo", throwOnMissingValue: false);
        else
            menu.SetValue("AppliesTo", appliesTo);
    }

    private static void RegisterOpenWith(string executable)
    {
        using var application = Registry.CurrentUser.CreateSubKey($@"{Classes}\{ApplicationKey}");
        application.SetValue("FriendlyAppName", "Zipvelto");
        using var supported = application.CreateSubKey("SupportedTypes");
        using var appCommand = application.CreateSubKey(@"shell\open\command");
        var command = $"\"{executable}\" --open \"%1\"";
        appCommand.SetValue(null, command);
        using var progId = Registry.CurrentUser.CreateSubKey($@"{Classes}\{ArchiveProgId}");
        progId.SetValue(null, "Zipvelto Archive");
        using var icon = progId.CreateSubKey("DefaultIcon");
        icon.SetValue(null, $"\"{executable}\",0");
        using var open = progId.CreateSubKey(@"shell\open\command");
        open.SetValue(null, command);
        foreach (var extension in Extensions)
        {
            supported.SetValue(extension, "");
            using var choices = Registry.CurrentUser.CreateSubKey($@"{Classes}\{extension}\OpenWithProgids");
            choices.SetValue(ArchiveProgId, "");
        }
    }

    private static void RemoveLegacyMenus()
    {
        foreach (var extension in Extensions)
        {
            Delete($@"SystemFileAssociations\{extension}\shell\Zipvelto.SmartExtract");
            Delete($@"SystemFileAssociations\{extension}\shell\Zipvelto.Archive");
        }
        Delete(@"*\shell\Zipvelto.Compress");
        Delete(@"Directory\shell\Zipvelto.Compress");
        Delete("Zipvelto.Explorer.Compress");
    }

    private static void Delete(string path) =>
        Registry.CurrentUser.DeleteSubKeyTree($@"{Classes}\{path}", throwOnMissingSubKey: false);

    [DllImport("shell32.dll", EntryPoint = "SHChangeNotify", ExactSpelling = true)]
    private static extern void NotifyShell(int eventId, uint flags, nint item1, nint item2);
}
