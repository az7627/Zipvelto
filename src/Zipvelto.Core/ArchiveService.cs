using System.Globalization;
using System.Text;

namespace Zipvelto.Core;

public sealed class ArchiveService
{
    private readonly SevenZipProcess engine;
    private static readonly string[] ListingSwitches = ["-slt", "-bsp0", "-sccUTF-8"];
    private static readonly string[] ExtractionSwitches = ["-y", "-aoa", "-snl-", "-snh-", "-snz"];

    public ArchiveService(string enginePath)
    {
        var fullPath = Path.GetFullPath(enginePath);
        if (!File.Exists(fullPath) || !File.Exists(Path.ChangeExtension(fullPath, ".dll")))
            throw new FileNotFoundException("找不到随 Zipvelto 分发的 7-Zip 引擎。", fullPath);
        engine = new SevenZipProcess(fullPath);
    }

    public async Task<ArchiveContents> ReadAsync(
        string archive, string? password = null, CancellationToken cancellation = default)
    {
        var arguments = new List<string> { "l" };
        arguments.AddRange(ListingSwitches);
        AddPassword(arguments, password);
        archive = Path.GetFullPath(archive);
        arguments.AddRange(["--", archive]);
        var listing = await engine.RunAsync(arguments, true, "", null, cancellation).ConfigureAwait(false);
        return ParseListing(listing, archive);
    }

    public async Task TestAsync(
        string archive, string? password, int threads,
        IProgress<ArchiveProgress>? progress = null, CancellationToken cancellation = default)
    {
        var args = OperationArguments("t", threads, password);
        args.AddRange(["--", Path.GetFullPath(archive)]);
        ArchiveProgress? totals = null;
        if (progress is not null)
        {
            var contents = await ReadAsync(archive, password, cancellation).ConfigureAwait(false);
            totals = EntryTotals("正在校验", contents.Entries);
            progress.Report(totals);
        }
        await engine.RunAsync(args, false, "正在校验", progress, cancellation, totals).ConfigureAwait(false);
    }

    public async Task<ExtractionResult> ExtractAsync(
        string archive, string destination, ExtractionMode mode, string? password, int threads,
        IProgress<ArchiveProgress>? progress = null, CancellationToken cancellation = default,
        IReadOnlyCollection<ArchiveEntry>? selection = null)
    {
        archive = Path.GetFullPath(archive);
        destination = Path.GetFullPath(destination);
        progress?.Report(new ArchiveProgress("正在读取压缩包"));
        var contents = await ReadAsync(archive, password, cancellation).ConfigureAwait(false);
        ArchivePaths.ValidateEntries(contents.Entries);
        IReadOnlyList<ArchiveEntry> entries = contents.Entries;
        if (selection is not null)
            entries = SelectEntries(entries, selection);
        if (entries.Count == 0)
            throw new InvalidDataException("压缩包中没有可解压的项目。");
        if (entries.Any(entry => entry.Encrypted) && string.IsNullOrEmpty(password))
            throw new ArchivePasswordException();

        Directory.CreateDirectory(destination);
        using var workspace = new ArchiveWorkspace(destination);
        string output = Path.Combine(workspace.Path, "output");
        Directory.CreateDirectory(output);
        int workers = await ExtractEntriesAsync(archive, contents.Format, entries, output, workspace.Path,
            entries.Count != contents.Entries.Count, password, threads, progress, cancellation).ConfigureAwait(false);

        var children = new DirectoryInfo(output).GetFileSystemInfos();
        bool unwrappedTar = selection is null && IsTarStream(archive, contents.Format, children);
        if (unwrappedTar)
        {
            var innerPath = children[0].FullName;
            progress?.Report(new ArchiveProgress("正在读取内层 TAR"));
            var inner = await ReadAsync(innerPath, cancellation: cancellation).ConfigureAwait(false);
            if (!inner.Format.Equals("tar", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("内层文件不是 TAR 压缩包。");
            ArchivePaths.ValidateEntries(inner.Entries);
            output = Path.Combine(workspace.Path, "tar");
            Directory.CreateDirectory(output);
            await ExtractEntriesAsync(innerPath, inner.Format, inner.Entries, output, workspace.Path,
                false, null, threads, progress, cancellation).ConfigureAwait(false);
            children = new DirectoryInfo(output).GetFileSystemInfos();
        }

        cancellation.ThrowIfCancellationRequested();
        VerifyExtractedTree(children);
        cancellation.ThrowIfCancellationRequested();
        if (children.Length == 0)
            throw new InvalidDataException("压缩包中没有可解压的项目。");
        if (!unwrappedTar && contents.Format == "gzip" && children is [FileInfo stream])
        {
            // GZIP's optional original filename uses a legacy encoding. Use the archive name
            // for the extracted stream so the result is independent of the Windows code page.
            var filename = ArchivePaths.Key(StreamName(archive));
            if (!filename.Equals(stream.Name, StringComparison.OrdinalIgnoreCase))
            {
                var renamed = Path.Combine(output, filename);
                File.Move(stream.FullName, renamed);
                children = [new FileInfo(renamed)];
            }
        }
        var published = PublishExtraction(archive, destination, mode, output, children);
        return new ExtractionResult(published, workers);
    }

    public Task<IReadOnlyList<string>> CreateNextToAsync(
        string source, ArchiveFormat format, int threads,
        IProgress<ArchiveProgress>? progress = null, CancellationToken cancellation = default)
    {
        source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        var parent = Path.GetDirectoryName(source) ?? throw new IOException("无法在驱动器根目录旁创建压缩包。");
        var name = Directory.Exists(source) ? Path.GetFileName(source) : Path.GetFileNameWithoutExtension(source);
        if (string.IsNullOrWhiteSpace(name))
            name = Path.GetFileName(source);
        var destination = ArchivePaths.AvailableName(Path.Combine(parent, name + format.Extension), false);
        return CreateAsync([source], destination, new CompressionOptions(format, Threads: threads), progress, cancellation);
    }

    public async Task<IReadOnlyList<string>> CreateAsync(
        IReadOnlyCollection<string> sources, string destination, CompressionOptions options,
        IProgress<ArchiveProgress>? progress = null, CancellationToken cancellation = default)
    {
        destination = Path.GetFullPath(destination);
        var paths = CheckSources(sources, destination);
        if (Path.Exists(destination))
            throw new IOException("目标压缩包已存在，请选择其他名称。");
        if (options.Format.SingleFile && (paths.Length != 1 || !File.Exists(paths[0])))
            throw new ArgumentException("此格式只支持压缩单个文件。");
        if (!options.Format.SupportsEncryption && !string.IsNullOrEmpty(options.Password))
            throw new ArgumentException("此压缩格式不支持加密。");
        if (options.VolumeMiB < 0)
            throw new ArgumentOutOfRangeException(nameof(options), "分卷大小必须大于零。");

        using var workspace = new ArchiveWorkspace(Path.GetDirectoryName(destination)!);
        var output = Path.Combine(workspace.Path, "package");
        Directory.CreateDirectory(output);
        var archive = Path.Combine(output, Path.GetFileName(destination));
        if (options.Format.ContainerCodec is { } container)
        {
            var intermediate = Path.Combine(workspace.Path, Path.GetFileNameWithoutExtension(destination));
            await CompressAsync("a", intermediate, paths, workspace.Path,
                new CompressionOptions(new ArchiveFormat("TAR", ".tar", container)),
                false, "正在打包 TAR", progress, cancellation).ConfigureAwait(false);
            paths = [intermediate];
        }
        await CompressAsync("a", archive, paths, workspace.Path, options, true,
            "正在压缩", progress, cancellation).ConfigureAwait(false);

        cancellation.ThrowIfCancellationRequested();
        var parts = new DirectoryInfo(output).GetFiles().OrderBy(file => file.Name, StringComparer.Ordinal).ToArray();
        if (parts.Length == 0)
            throw new IOException("压缩引擎未创建输出文件。");
        var targets = parts.Select(file => Path.Combine(Path.GetDirectoryName(destination)!, file.Name)).ToArray();
        MoveAll(parts.Select((part, index) => (part.FullName, targets[index], false)).ToArray());
        return targets;
    }

    public async Task UpdateAsync(
        string archive, IReadOnlyCollection<string>? sources, IReadOnlyCollection<ArchiveEntry>? removal,
        string? password, int threads, IProgress<ArchiveProgress>? progress = null,
        CancellationToken cancellation = default)
    {
        archive = Path.GetFullPath(archive);
        if ((sources is null) == (removal is null))
            throw new ArgumentException("请选择一种修改方式。");
        var contents = await ReadAsync(archive, password, cancellation).ConfigureAwait(false);
        if (contents.Format is not ("7z" or "zip") ||
            !string.Equals(Path.GetExtension(archive), "." + contents.Format, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("可编辑的格式为单卷 7z 和 ZIP。");
        ArchivePaths.ValidateEntries(contents.Entries);
        if (contents.IsEncrypted && string.IsNullOrEmpty(password))
            throw new ArchivePasswordException();
        bool encryptNames = false;
        if (!string.IsNullOrEmpty(password) && contents.Format == "7z")
        {
            try { await ReadAsync(archive, cancellation: cancellation).ConfigureAwait(false); }
            catch (ArchivePasswordException) { encryptNames = true; }
        }
        if (contents.IsEncrypted)
            await TestAsync(archive, password, threads, progress, cancellation).ConfigureAwait(false);

        using var workspace = new ArchiveWorkspace(Path.GetDirectoryName(archive)!);
        var workingCopy = Path.Combine(workspace.Path, Path.GetFileName(archive));
        progress?.Report(new ArchiveProgress("正在复制压缩包"));
        await using (var original = File.OpenRead(archive))
        await using (var copy = File.Create(workingCopy))
            await original.CopyToAsync(copy, cancellation).ConfigureAwait(false);

        if (sources is not null)
        {
            var format = ArchiveFormat.All.First(item => item.Codec == contents.Format);
            await CompressAsync("a", workingCopy, CheckSources(sources, archive), workspace.Path,
                new CompressionOptions(format, Threads: threads, Password: password, EncryptNames: encryptNames), false,
                "正在添加文件", progress, cancellation).ConfigureAwait(false);
        }
        else
        {
            var list = Path.Combine(workspace.Path, "remove.txt");
            var entries = SelectEntries(contents.Entries, removal!);
            await File.WriteAllLinesAsync(list, entries.Select(entry => entry.Path), cancellation).ConfigureAwait(false);
            var args = OperationArguments("d", threads, password);
            if (encryptNames)
                args.Add("-mhe=on");
            args.AddRange(["-scsUTF-8", "-spd", "-ssc", $"-i@{list}", "--", workingCopy]);
            await engine.RunAsync(args, false, "正在删除所选项目", progress, cancellation).ConfigureAwait(false);
        }
        cancellation.ThrowIfCancellationRequested();
        File.Move(workingCopy, archive, overwrite: true);
    }

    private async Task CompressAsync(
        string command, string archive, IReadOnlyCollection<string> sources, string workingDirectory,
        CompressionOptions options, bool create, string label,
        IProgress<ArchiveProgress>? progress, CancellationToken cancellation)
    {
        progress?.Report(new ArchiveProgress(label));
        if (options.Format.Codec == "zip" && options.Password?.Any(character => character is < ' ' or > '~') == true)
            throw new ArgumentException("ZIP 密码只能使用 ASCII 可打印字符，例如英文字母、数字、空格和符号。");
        var list = Path.Combine(workingDirectory, "sources.txt");
        await File.WriteAllLinesAsync(list, sources, cancellation).ConfigureAwait(false);
        var args = OperationArguments(command, options.Threads, options.Password, options.Format.SupportsLevel);
        args.AddRange(["-y", "-scsUTF-8", "-spd", $"-t{options.Format.Codec}"]);
        if (options.Format.SupportsLevel)
            args.Add($"-mx={(int)options.Preset}");
        if (!options.Format.AllowedMethods.Contains(options.Method))
            throw new ArgumentException("此格式不支持所选压缩算法。");
        if (options.DictionaryMiB is < 0 or > 256 || options.SolidBlockMiB is < 1 or > 4096)
            throw new ArgumentOutOfRangeException(nameof(options), "字典或固实块大小超出允许范围。");
        if (options.Preset != CompressionPreset.Store)
        {
            if (options.Format.SupportsDictionary(options.Method) && options.DictionaryMiB > 0)
            {
                var method = options.Method == CompressionMethod.Automatic ? CompressionMethod.LZMA2 : options.Method;
                args.Add($"-m0={method}:d={options.DictionaryMiB}m");
            }
            else if (options.Method != CompressionMethod.Automatic)
            {
                args.Add(options.Format.Codec == "7z" ? $"-m0={options.Method}" : $"-mm={options.Method}");
            }
        }
        if (options.Format.Codec == "7z")
        {
            if (create)
                args.Add(options.Solid ? $"-ms={options.SolidBlockMiB}m" : "-ms=off");
            if (options.EncryptNames && !string.IsNullOrEmpty(options.Password))
                args.Add("-mhe=on");
        }
        if (options.Format.Codec == "zip" && !string.IsNullOrEmpty(options.Password))
            args.Add("-mem=AES256");
        if (create && options.VolumeMiB > 0)
            args.Add($"-v{options.VolumeMiB}m");
        args.AddRange([archive, $"@{list}"]);
        await engine.RunAsync(args, false, label, progress, cancellation).ConfigureAwait(false);
    }

    private async Task<int> ExtractEntriesAsync(
        string archive, string format, IReadOnlyList<ArchiveEntry> entries, string output, string workspace,
        bool selected, string? password, int threads, IProgress<ArchiveProgress>? progress,
        CancellationToken cancellation)
    {
        int limit = Math.Clamp(threads == 0 ? Environment.ProcessorCount : threads, 1, 8);
        if (threads == 0 && entries.Sum(entry => (double)entry.Size) < 8 * 1024 * 1024)
            limit = 1;
        var batches = limit > 1 ? Partition(entries, format, limit) : [];
        if (batches.Length < 2)
        {
            var summary = EntryTotals("正在解压", entries, unknownSize: entries.Any(entry => entry.Size == 0));
            await RunExtractionAsync(archive, output, password, threads, progress, cancellation,
                selected ? entries : null, Path.Combine(workspace, "selection.txt"), summary).ConfigureAwait(false);
            return 1;
        }

        string label = $"正在解压 · {batches.Length} 路并行";
        var totals = EntryTotals(label, entries);
        progress?.Report(totals with { Percent = 0, ProcessedFiles = 0 });
        var weights = batches.Select(batch => batch.Sum(entry => 1.0 + entry.Size)).ToArray();
        var totalWeight = weights.Sum();
        var percentages = new int[batches.Length];
        var counts = new int[batches.Length];
        var gate = new object();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        await Task.WhenAll(batches.Select(async (batch, index) =>
        {
            try
            {
                var workerProgress = progress is null ? null : new CallbackProgress(update =>
                {
                    lock (gate)
                    {
                        percentages[index] = Math.Max(percentages[index], update.Percent ?? 0);
                        counts[index] = Math.Max(counts[index], Math.Min(batch.Count, update.ProcessedFiles ?? 0));
                        var weighted = percentages.Select((value, worker) => value * weights[worker]).Sum();
                        progress.Report(totals with { Percent = (int)(weighted / totalWeight),
                            ProcessedFiles = counts.Sum(), CurrentItem = update.CurrentItem });
                    }
                });
                await RunExtractionAsync(archive, output, password, 1, workerProgress, stop.Token,
                    batch, Path.Combine(workspace, $"batch-{index}.txt"), EntryTotals(label, batch)).ConfigureAwait(false);
            }
            catch
            {
                await stop.CancelAsync().ConfigureAwait(false);
                throw;
            }
        })).ConfigureAwait(false);

        foreach (var entry in entries)
        {
            cancellation.ThrowIfCancellationRequested();
            if (entry.IsDirectory)
            {
                if (entry.Path is "." or "./" or ".\\")
                    continue;
                Directory.CreateDirectory(Path.Combine(output, ArchivePaths.Key(entry.Path)));
            }
            else
            {
                var file = new FileInfo(Path.Combine(output, ArchivePaths.Key(entry.Path)));
                if (!file.Exists || file.Length != entry.Size)
                    throw new InvalidDataException($"解压结果缺少文件或大小不一致：{entry.Path}");
            }
        }
        return batches.Length;
    }

    private async Task RunExtractionAsync(
        string archive, string output, string? password, int threads,
        IProgress<ArchiveProgress>? progress, CancellationToken cancellation,
        IReadOnlyList<ArchiveEntry>? entries, string list, ArchiveProgress totals)
    {
        var args = OperationArguments("x", threads, password);
        args.AddRange(ExtractionSwitches);
        args.Add($"-o{output}");
        if (entries is not null)
        {
            await File.WriteAllLinesAsync(list, entries.Select(entry => entry.Path), cancellation).ConfigureAwait(false);
            args.AddRange(["-scsUTF-8", "-spd", "-ssc", $"-i@{list}"]);
        }
        args.AddRange(["--", archive]);
        progress?.Report(totals);
        await engine.RunAsync(args, false, totals.Message, progress, cancellation, totals).ConfigureAwait(false);
    }

    private static ArchiveProgress EntryTotals(string label, IReadOnlyList<ArchiveEntry> entries, bool unknownSize = false) =>
        new(label, TotalBytes: unknownSize && entries.All(entry => entry.IsDirectory || entry.Size == 0)
            ? null : entries.Sum(entry => entry.Size), TotalFiles: entries.Count(entry => !entry.IsDirectory));

    private sealed class CallbackProgress(Action<ArchiveProgress> callback) : IProgress<ArchiveProgress>
    {
        public void Report(ArchiveProgress value) => callback(value);
    }

    private static List<ArchiveEntry>[] Partition(IReadOnlyList<ArchiveEntry> entries, string format, int limit)
    {
        if (format is not ("zip" or "7z"))
            return [];

        var files = entries.Where(entry => !entry.IsDirectory);
        // Files in the same solid block share a decoder state and belong to the same worker.
        var groups = files.Select((entry, index) => (entry, key: format == "7z" && entry.Block is not null
                ? $"block-{entry.Block}" : $"file-{index}"))
            .GroupBy(item => item.key, item => item.entry)
            .Select(group => (entries: group.ToArray(), weight: group.Sum(entry => 1.0 + entry.Size)))
            .OrderByDescending(group => group.weight)
            .ToArray();
        var batches = Enumerable.Range(0, Math.Min(limit, groups.Length))
            .Select(_ => new List<ArchiveEntry>()).ToArray();
        var weights = new double[batches.Length];
        foreach (var group in groups)
        {
            int index = Array.IndexOf(weights, weights.Min());
            batches[index].AddRange(group.entries);
            weights[index] += group.weight;
        }
        return batches;
    }

    private static IReadOnlyList<ArchiveEntry> SelectEntries(
        IReadOnlyList<ArchiveEntry> entries, IReadOnlyCollection<ArchiveEntry> selection)
    {
        var keys = selection.Select(entry => ArchivePaths.Key(entry.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var directories = selection.Where(entry => entry.IsDirectory)
            .Select(entry => ArchivePaths.Key(entry.Path) + Path.DirectorySeparatorChar).ToArray();
        var result = entries.Where(entry => entry.Path is not ("." or "./" or ".\\"))
            .Where(entry =>
            {
                var key = ArchivePaths.Key(entry.Path);
                return keys.Contains(key) || directories.Any(parent => key.StartsWith(parent, StringComparison.OrdinalIgnoreCase));
            }).ToArray();
        if (result.Length == 0)
            throw new InvalidDataException("所选项目已不存在，请重新打开压缩包。");
        return result;
    }

    private static string[] CheckSources(IReadOnlyCollection<string> sources, string destination)
    {
        var paths = sources.Select(source => Path.TrimEndingDirectorySeparator(Path.GetFullPath(source)))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (paths.Length == 0)
            throw new ArgumentException("请至少选择一个文件或文件夹。");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            var name = Path.GetFileName(path);
            if (string.IsNullOrEmpty(name) || !Path.Exists(path))
                throw new IOException($"不能添加此路径：{path}");
            if (!names.Add(name))
                throw new IOException($"多个来源具有相同的顶层名称：{name}");
            if (string.Equals(path, destination, StringComparison.OrdinalIgnoreCase) ||
                (Directory.Exists(path) && destination.StartsWith(path + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                throw new IOException("请将压缩包保存到所选文件夹之外。");
        }
        return paths;
    }

    private static List<string> OperationArguments(string command, int threads, string? password, bool threading = true)
    {
        var args = new List<string> { command, command == "a" ? "-bso1" : "-bso0", "-bse2", "-bsp1", "-sccUTF-8" };
        if (threading)
            args.Add(threads <= 0 ? "-mmt=on" : $"-mmt={Math.Clamp(threads, 1, 64)}");
        AddPassword(args, password);
        return args;
    }

    private static void AddPassword(List<string> args, string? password)
    {
        if (!string.IsNullOrEmpty(password))
            args.Add($"-p{password}");
    }

    private static bool IsTarStream(string archive, string format, FileSystemInfo[] children) =>
        format is "gzip" or "xz" or "bzip2" or "zstd" &&
        children is [FileInfo] &&
        new[] { ".tar.gz", ".tar.xz", ".tar.bz2", ".tar.zst", ".tgz", ".txz", ".tbz", ".tbz2", ".tzst" }
            .Any(extension => ArchivePaths.WithoutFirstVolumeSuffix(archive).EndsWith(extension, StringComparison.OrdinalIgnoreCase));

    private static void VerifyExtractedTree(IEnumerable<FileSystemInfo> items)
    {
        var pending = new Stack<FileSystemInfo>(items);
        while (pending.TryPop(out var item))
        {
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException($"解压结果包含链接：{item.Name}");
            if (item is DirectoryInfo directory)
            {
                foreach (var child in directory.EnumerateFileSystemInfos())
                    pending.Push(child);
            }
        }
    }

    private static string PublishExtraction(
        string archive, string destination, ExtractionMode mode, string output, FileSystemInfo[] children)
    {
        if (mode == ExtractionMode.Folder || mode == ExtractionMode.Smart && children is not [DirectoryInfo])
        {
            var target = ArchivePaths.AvailableName(Path.Combine(destination, ArchivePaths.Stem(archive)), true);
            Directory.Move(output, target);
            return target;
        }

        var moves = children.Select(item => (item.FullName,
            ArchivePaths.AvailableName(Path.Combine(destination, item.Name), item is DirectoryInfo),
            item is DirectoryInfo)).ToArray();
        // Reserve names of all incoming items before choosing a suffix for a collision.
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in children)
            reserved.Add(Path.Combine(destination, item.Name));
        for (int index = 0; index < moves.Length; index++)
        {
            var (source, target, directory) = moves[index];
            string original = Path.Combine(destination, children[index].Name);
            if (!string.Equals(original, target, StringComparison.OrdinalIgnoreCase))
            {
                string extension = directory ? "" : Path.GetExtension(original);
                string stem = original[..(original.Length - extension.Length)];
                for (int number = 2; ; number++)
                {
                    target = $"{stem} ({number}){extension}";
                    if (!Path.Exists(target) && reserved.Add(target))
                        break;
                }
                moves[index] = (source, target, directory);
            }
        }
        MoveAll(moves);
        return mode == ExtractionMode.Smart ? moves[0].Item2 : destination;
    }

    private static void MoveAll((string Source, string Target, bool Directory)[] moves)
    {
        foreach (var move in moves)
        {
            if (Path.Exists(move.Target))
                throw new IOException($"目标已存在：{move.Target}");
        }
        int completed = 0;
        try
        {
            for (; completed < moves.Length; completed++)
            {
                var move = moves[completed];
                ArchivePaths.Move(move.Source, move.Target, move.Directory);
            }
        }
        catch
        {
            for (int index = completed - 1; index >= 0; index--)
            {
                var move = moves[index];
                try { ArchivePaths.Move(move.Target, move.Source, move.Directory); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            throw;
        }
    }

    private static ArchiveContents ParseListing(string listing, string archive)
    {
        var entries = new List<ArchiveEntry>();
        var properties = new Dictionary<string, string>(StringComparer.Ordinal);
        string? format = null;
        string? streamName = null;
        bool inEntries = false;
        using var reader = new StringReader(listing);
        while (reader.ReadLine() is { } line)
        {
            if (!inEntries)
            {
                if (line.StartsWith("Type = ", StringComparison.Ordinal))
                    format = line[7..].ToLowerInvariant();
                if (line == "----------")
                {
                    inEntries = true;
                    if (format is "gzip" or "xz" or "bzip2" or "zstd" or "lzma" or "lzma86" or "z")
                        streamName = StreamName(archive);
                }
                continue;
            }
            if (line.Length == 0)
            {
                AppendEntry(properties, entries, streamName);
                properties.Clear();
                continue;
            }
            int separator = line.IndexOf(" = ", StringComparison.Ordinal);
            if (separator > 0)
                properties.TryAdd(line[..separator], line[(separator + 3)..]);
        }
        AppendEntry(properties, entries, streamName);
        if (format is null)
            throw new InvalidDataException("无法识别此压缩包。");
        return new ArchiveContents(format, entries);
    }

    private static string StreamName(string archive)
    {
        var path = ArchivePaths.WithoutFirstVolumeSuffix(Path.GetFileName(archive));
        var name = ArchivePaths.Stem(path);
        return Path.GetExtension(path).ToLowerInvariant() is ".tgz" or ".txz" or ".tbz" or ".tbz2" or ".tzst"
            ? name + ".tar" : name;
    }

    private static void AppendEntry(
        Dictionary<string, string> properties, List<ArchiveEntry> entries, string? streamName)
    {
        if (!properties.TryGetValue("Path", out var path))
        {
            if (streamName is null || !properties.ContainsKey("Size"))
                return;
            path = streamName;
        }
        string attributes = properties.GetValueOrDefault("Attributes", "");
        string mode = properties.GetValueOrDefault("Mode", "");
        bool directory = properties.GetValueOrDefault("Folder") == "+" ||
            attributes.Split(' ', 2)[0].Contains('D') || mode.StartsWith('d') ||
            path.EndsWith('/') || path.EndsWith('\\');
        bool link = HasValue(properties, "Symbolic Link") || HasValue(properties, "Hard Link") ||
            HasValue(properties, "Reparse Point") || properties.GetValueOrDefault("Alternate Stream") == "+" ||
            mode.StartsWith('l') || attributes.Contains(" lrwx", StringComparison.Ordinal) ||
            (mode.Length != 0 && mode[0] is 'b' or 'c' or 'p' or 's');
        entries.Add(new ArchiveEntry(path, directory, Number(properties, "Size") ?? 0,
            Number(properties, "Packed Size"), properties.GetValueOrDefault("Modified", ""),
            properties.GetValueOrDefault("Encrypted") == "+",
            HasValue(properties, "Block") ? properties["Block"] : null, link));
    }

    private static bool HasValue(Dictionary<string, string> properties, string key) =>
        properties.TryGetValue(key, out var value) && value.Length > 0 && value != "-";

    private static long? Number(Dictionary<string, string> properties, string key) =>
        long.TryParse(properties.GetValueOrDefault(key), NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            ? value : null;
}
