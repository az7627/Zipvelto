namespace Zipvelto.Core;

internal sealed class ArchiveWorkspace : IDisposable
{
    public string Path { get; }

    public ArchiveWorkspace(string parent)
    {
        Path = System.IO.Path.Combine(parent, $".zipvelto-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Path))
                Delete(Path);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void Delete(string path)
    {
        foreach (var item in new DirectoryInfo(path).EnumerateFileSystemInfos())
        {
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                item.Delete();
                continue;
            }
            if (item is DirectoryInfo)
            {
                Delete(item.FullName);
                continue;
            }
            if ((item.Attributes & FileAttributes.ReadOnly) != 0)
                item.Attributes &= ~FileAttributes.ReadOnly;
            item.Delete();
        }
        Directory.Delete(path);
    }
}
