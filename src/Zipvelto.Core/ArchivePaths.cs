using System.Text.RegularExpressions;

namespace Zipvelto.Core;

internal static partial class ArchivePaths
{
    private static readonly char[] Separators = ['/', '\\'];
    private static readonly char[] InvalidCharacters = Path.GetInvalidFileNameChars();

    [GeneratedRegex(@"^(?:CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(?:COM|LPT)[1-9¹²³])$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReservedName();

    public static string Key(string path)
    {
        var raw = path.TrimEnd(Separators).Split(Separators);
        int first = raw.Length > 1 && raw[0] == "." ? 1 : 0;
        foreach (var segment in raw.AsSpan(first))
        {
            if (segment.Length == 0 || segment is "." or ".." ||
                segment.EndsWith(' ') || segment.EndsWith('.') ||
                segment.IndexOfAny(InvalidCharacters) >= 0 ||
                ReservedName().IsMatch(segment.Split('.', 2)[0].TrimEnd()))
                throw new InvalidDataException($"压缩包中有 Windows 无法安全解压的路径：{path}");
        }
        return string.Join(Path.DirectorySeparatorChar, raw, first, raw.Length - first);
    }

    public static void ValidateEntries(IReadOnlyList<ArchiveEntry> entries)
    {
        var paths = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            if (entry.IsLink)
                throw new InvalidDataException($"压缩包中包含链接或特殊文件：{entry.Path}");
            if (entry.Path is "." or "./" or ".\\" && entry.IsDirectory)
                continue;
            var key = Key(entry.Path);
            if (!paths.TryAdd(key, entry.IsDirectory))
                throw new InvalidDataException($"压缩包中有在 Windows 上重复的路径：{entry.Path}");
        }

        foreach (var key in paths.Keys)
        {
            for (var parent = Path.GetDirectoryName(key); !string.IsNullOrEmpty(parent); parent = Path.GetDirectoryName(parent))
            {
                if (paths.TryGetValue(parent, out bool folder) && !folder)
                    throw new InvalidDataException($"压缩包中的文件与文件夹路径冲突：{parent}");
            }
        }
    }

    public static string Stem(string path)
    {
        var name = WithoutFirstVolumeSuffix(Path.GetFileName(path));
        foreach (var extension in new[] { ".tar.gz", ".tar.xz", ".tar.bz2", ".tar.zst", ".part01.rar", ".part1.rar" })
        {
            if (name.Length > extension.Length && name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                return name[..^extension.Length];
        }
        var stem = Path.GetFileNameWithoutExtension(name);
        return string.IsNullOrWhiteSpace(stem) ? "解压文件" : stem;
    }

    public static string WithoutFirstVolumeSuffix(string path) =>
        path.EndsWith(".001", StringComparison.OrdinalIgnoreCase) ? path[..^4] : path;

    public static string AvailableName(string path, bool directory)
    {
        if (!Path.Exists(path))
            return path;
        var extension = directory ? "" : Path.GetExtension(path);
        var stem = path[..(path.Length - extension.Length)];
        for (int number = 2; ; number++)
        {
            var candidate = $"{stem} ({number}){extension}";
            if (!Path.Exists(candidate))
                return candidate;
        }
    }

    public static void Move(string source, string target, bool directory)
    {
        if (directory)
            Directory.Move(source, target);
        else
            File.Move(source, target);
    }
}
