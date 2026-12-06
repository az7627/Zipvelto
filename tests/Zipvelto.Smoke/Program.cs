using System.Collections.Concurrent;
using System.IO.Compression;
using Zipvelto.Core;

var engine = new ArchiveService(args.Single());
var temporary = Directory.CreateTempSubdirectory("zipvelto-smoke-");
var root = temporary.FullName;

try
{
    var input = Directory.CreateDirectory(Path.Combine(root, "资料"));
    Directory.CreateDirectory(Path.Combine(input.FullName, "空目录"));
    string[] data = ["中文 文档.txt", "[1].txt", "@二.txt", "four.txt"];
    foreach (var name in data)
        File.WriteAllText(Path.Combine(input.FullName, name), string.Concat(Enumerable.Repeat(name + "\n", 50_000)));

    var zip = Path.Combine(root, "folder.zip");
    var zipOptions = new CompressionOptions(ArchiveFormat.All[1], Threads: 4, Method: CompressionMethod.Deflate);
    var compressionProgress = new ProgressLog();
    await engine.CreateAsync([input.FullName], zip, zipOptions, compressionProgress);
    Require(compressionProgress.Updates.Any(update => update.TotalBytes > 0 && update.TotalFiles == 4),
        "Compression reports scanned bytes and files");
    await engine.TestAsync(zip, null, 4);
    var entries = await engine.ReadAsync(zip);
    Require(entries.Entries.Count == 6, "ZIP listing count");
    var baseOutput = Path.Combine(root, "extract");
    var extractionProgress = new ProgressLog();
    var oneRoot = await engine.ExtractAsync(zip, baseOutput, ExtractionMode.Smart, null, 4, extractionProgress);
    Require(oneRoot == new ExtractionResult(Path.Combine(baseOutput, input.Name), 4), "Single folder and ZIP workers");
    Require(extractionProgress.Updates.Any(update => update.Percent == 100 && update.ProcessedFiles == 4 &&
        update.TotalBytes == input.GetFiles().Sum(file => file.Length)), "Parallel extraction combines worker progress");
    VerifyDirectory(input, oneRoot.Destination);
    var collision = await engine.ExtractAsync(zip, baseOutput, ExtractionMode.Smart, null, 1);
    Require(collision.Destination == Path.Combine(baseOutput, input.Name + " (2)"), "Collision naming");
    VerifyDirectory(input, collision.Destination);

    var flat = Path.Combine(root, "flat.zip");
    await engine.CreateAsync(data.Select(name => Path.Combine(input.FullName, name)).ToArray(), flat, zipOptions);
    var flatResult = await engine.ExtractAsync(flat, baseOutput, ExtractionMode.Smart, null, 4);
    Require(flatResult.Destination == Path.Combine(baseOutput, "flat"), "Wrap loose files in a containing folder");
    Require(Directory.GetFiles(flatResult.Destination).Length == data.Length, "Extract loose files");
    var selected = (await engine.ReadAsync(flat)).Entries.Where(entry => entry.Path == data[0] || entry.Path == data[1]).ToArray();
    var filtered = await engine.ExtractAsync(flat, Path.Combine(root, "selected"), ExtractionMode.Here, null, 2, selection: selected);
    Require(Directory.GetFiles(filtered.Destination).Length == 2, "Parallel selective extraction");

    var implicitFolder = Path.Combine(root, "implicit.zip");
    using (var external = ZipFile.Open(implicitFolder, ZipArchiveMode.Create))
    using (var writer = new StreamWriter(external.CreateEntry("implicit/entry.txt").Open()))
        writer.Write("no explicit directory entry");
    var implicitResult = await engine.ExtractAsync(implicitFolder, baseOutput, ExtractionMode.Smart, null, 1);
    Require(implicitResult.Destination == Path.Combine(baseOutput, "implicit"), "Recognize an implicit directory");
    Require(File.Exists(Path.Combine(implicitResult.Destination, "entry.txt")), "No extra wrapper for implicit root");

    var seven = Path.Combine(root, "independent.7z");
    await engine.CreateAsync([input.FullName], seven,
        new CompressionOptions(ArchiveFormat.All[0], Threads: 4, Solid: false, Method: CompressionMethod.LZMA2, DictionaryMiB: 8));
    var sevenResult = await engine.ExtractAsync(seven, Path.Combine(root, "seven"), ExtractionMode.Smart, null, 4);
    Require(sevenResult.ParallelWorkers == 4, "Independent 7z block workers");
    VerifyDirectory(input, sevenResult.Destination);
    Require(new FileInfo(seven).Length < data.Sum(name => new FileInfo(Path.Combine(input.FullName, name)).Length) / 10,
        "7z compresses repeated input");

    foreach (var format in ArchiveFormat.All.Where(format => format.SupportsEncryption))
    {
        string password = format.Codec == "zip" ? "zipvelto with spaces" : "zipvelto 空 格";
        string encrypted = Path.Combine(root, "encrypted" + format.Extension);
        await engine.CreateAsync([input.FullName], encrypted,
            new CompressionOptions(format, Threads: 4, Password: password, EncryptNames: true));
        await ExpectAsync<ArchivePasswordException>(() => engine.ExtractAsync(encrypted,
            Path.Combine(root, "wrong"), ExtractionMode.Smart, "wrong", 4));
        Require(!Directory.Exists(Path.Combine(root, "wrong")) ||
            Directory.GetFileSystemEntries(Path.Combine(root, "wrong")).Length == 0, "Password failure leaves no output");
        var result = await engine.ExtractAsync(encrypted, Path.Combine(root, "unlocked" + format.Extension),
            ExtractionMode.Smart, password, 4);
        VerifyDirectory(input, result.Destination);
    }

    foreach (var format in ArchiveFormat.All.Where(format => format.ContainerCodec is not null))
    {
        string bundle = Path.Combine(root, "bundle" + format.Extension);
        await engine.CreateAsync([input.FullName], bundle, new CompressionOptions(format, Threads: 4));
        var unpacked = await engine.ExtractAsync(bundle, Path.Combine(root, "nested" + format.Extension),
            ExtractionMode.Smart, null, 4);
        VerifyDirectory(input, unpacked.Destination);
        Require(Path.GetFileName(unpacked.Destination) == input.Name, "Smart extraction unwraps the TAR stream");
    }

    foreach (var format in ArchiveFormat.All.Where(format => format.SingleFile))
    {
        var source = Path.Combine(input.FullName, data[0]);
        string storedName = format.Codec == "gzip" ? "重命名 文件.txt" : data[0];
        var compressed = Path.Combine(root, storedName + format.Extension);
        await engine.CreateAsync([source], compressed, new CompressionOptions(format));
        var unpacked = await engine.ExtractAsync(compressed, Path.Combine(root, "stream" + format.Extension),
            ExtractionMode.Here, null, 4);
        Require(File.ReadAllBytes(Path.Combine(unpacked.Destination, storedName)).SequenceEqual(File.ReadAllBytes(source)),
            $"Single-file {format.Name} round trip");
    }

    var volumeInput = Path.Combine(root, "random.bin");
    var random = new byte[2_500_000];
    new Random(47).NextBytes(random);
    File.WriteAllBytes(volumeInput, random);
    var volumes = await engine.CreateAsync([volumeInput], Path.Combine(root, "split.7z"),
        new CompressionOptions(ArchiveFormat.All[0], CompressionPreset.Store, VolumeMiB: 1));
    Require(volumes.Count == 3 && volumes[0].EndsWith(".001"), "Volume creation");
    var fromVolumes = await engine.ExtractAsync(volumes[0], baseOutput, ExtractionMode.Smart, null, 4);
    Require(File.ReadAllBytes(Path.Combine(fromVolumes.Destination, "random.bin")).SequenceEqual(random), "Volume extraction");

    var newFile = Path.Combine(root, "added.txt");
    File.WriteAllText(newFile, "updated");
    await engine.UpdateAsync(flat, [newFile], null, null, 4);
    var added = (await engine.ReadAsync(flat)).Entries.Single(entry => entry.Path == "added.txt");
    await engine.UpdateAsync(flat, null, [added], null, 4);
    Require((await engine.ReadAsync(flat)).Entries.Count == data.Length, "Editing archives");
    await engine.TestAsync(flat, null, 4);

    using var cancelled = new CancellationTokenSource();
    cancelled.Cancel();
    await ExpectAsync<OperationCanceledException>(() => engine.ReadAsync(flat, cancellation: cancelled.Token));
    Console.WriteLine("PASS: ZIP and 7z parallel extraction, smart structure, collisions, Unicode, selected entries, encryption, TAR streams, volumes, editing and cancellation.");
}
finally
{
    temporary.Delete(recursive: true);
}

static void Require(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}

static void VerifyDirectory(DirectoryInfo original, string destination)
{
    Require(Directory.Exists(Path.Combine(destination, "空目录")), "Retain empty directory");
    foreach (var file in original.GetFiles())
        Require(File.ReadAllBytes(Path.Combine(destination, file.Name)).SequenceEqual(File.ReadAllBytes(file.FullName)), file.Name);
}

static async Task ExpectAsync<T>(Func<Task> operation) where T : Exception
{
    try { await operation(); }
    catch (T) { return; }
    throw new InvalidOperationException($"Expected {typeof(T).Name}");
}

sealed class ProgressLog : IProgress<ArchiveProgress>
{
    public ConcurrentQueue<ArchiveProgress> Updates { get; } = new();
    public void Report(ArchiveProgress value) => Updates.Enqueue(value);
}
