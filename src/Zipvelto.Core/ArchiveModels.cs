namespace Zipvelto.Core;

public enum ExtractionMode { Smart, Here, Folder }
public enum CompressionPreset { Store = 0, Fast = 3, Balanced = 5, Maximum = 9 }
public enum CompressionMethod { Automatic, LZMA2, LZMA, PPMd, BZip2, Deflate, Deflate64 }

public sealed record ArchiveFormat(string Name, string Extension, string Codec, string? ContainerCodec = null)
{
    public static IReadOnlyList<ArchiveFormat> All { get; } =
    [
        new("7z", ".7z", "7z"),
        new("ZIP", ".zip", "zip"),
        new("TAR", ".tar", "tar"),
        new("TAR.GZ", ".tar.gz", "gzip", "tar"),
        new("TAR.XZ", ".tar.xz", "xz", "tar"),
        new("TAR.BZ2", ".tar.bz2", "bzip2", "tar"),
        new("GZIP", ".gz", "gzip"),
        new("XZ", ".xz", "xz"),
        new("BZIP2", ".bz2", "bzip2"),
        new("WIM", ".wim", "wim")
    ];

    public bool SupportsEncryption => Codec is "7z" or "zip";
    public bool SupportsLevel => Codec is not ("tar" or "wim");
    public bool SingleFile => ContainerCodec is null && Codec is "gzip" or "xz" or "bzip2";
    public IReadOnlyList<CompressionMethod> AllowedMethods => Codec switch
    {
        "7z" => [CompressionMethod.Automatic, CompressionMethod.LZMA2, CompressionMethod.LZMA,
            CompressionMethod.PPMd, CompressionMethod.BZip2],
        "zip" => [CompressionMethod.Automatic, CompressionMethod.Deflate, CompressionMethod.Deflate64,
            CompressionMethod.BZip2],
        _ => [CompressionMethod.Automatic]
    };

    public bool SupportsDictionary(CompressionMethod method) =>
        Codec == "7z" && method is CompressionMethod.Automatic or CompressionMethod.LZMA2 or CompressionMethod.LZMA;
}

public sealed record CompressionOptions(
    ArchiveFormat Format,
    CompressionPreset Preset = CompressionPreset.Balanced,
    int Threads = 0,
    string? Password = null,
    bool EncryptNames = false,
    bool Solid = true,
    int VolumeMiB = 0,
    CompressionMethod Method = CompressionMethod.Automatic,
    int DictionaryMiB = 0,
    int SolidBlockMiB = 256);

public sealed record ArchiveEntry(
    string Path, bool IsDirectory, long Size, long? PackedSize, string Modified,
    bool Encrypted, string? Block, bool IsLink)
{
    public string Kind => IsDirectory ? "文件夹" : "文件";
}

public sealed record ArchiveContents(string Format, IReadOnlyList<ArchiveEntry> Entries)
{
    public bool IsEncrypted => Entries.Any(entry => entry.Encrypted);
}

public sealed record ArchiveProgress(
    string Message, int? Percent = null, long? TotalBytes = null, int? TotalFiles = null,
    int? ProcessedFiles = null, string? CurrentItem = null);
public sealed record ExtractionResult(string Destination, int ParallelWorkers);

public sealed class ArchivePasswordException() : IOException("压缩包需要密码，或输入的密码不正确。")
{
}
