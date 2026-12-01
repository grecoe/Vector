using System.Text;

namespace Vector.Core;

public sealed record ImportChunk(string Title, string Content);
public sealed record ImportIssue(string Path, string Reason);

public sealed class FolderImportPlan
{
    internal FolderImportPlan(string folder, int files, List<ImportChunk> chunks, List<ImportIssue> issues)
    {
        Folder = folder;
        FileCount = files;
        Chunks = chunks.AsReadOnly();
        Issues = issues.AsReadOnly();
    }

    public string Folder { get; }
    public int FileCount { get; }
    public IReadOnlyList<ImportChunk> Chunks { get; }
    public IReadOnlyList<ImportIssue> Issues { get; }
}

public static class FolderImport
{
    public const int MaximumPreviewBytes = 32 * 1024 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static Task<FolderImportPlan> ScanAsync(string folder, CancellationToken cancellation) =>
        Task.Run(async () =>
        {
            var root = Path.GetFullPath(folder);
            if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
            {
                throw new UserFacingException("Select a real folder, not a symbolic link or junction.");
            }

            var chunks = new List<ImportChunk>();
            var issues = new List<ImportIssue>();
            var directories = new Stack<string>();
            directories.Push(root);
            var files = 0;
            long totalBytes = 0;
            while (directories.TryPop(out var directory))
            {
                cancellation.ThrowIfCancellationRequested();
                foreach (var path in Directory.EnumerateFileSystemEntries(directory))
                {
                    cancellation.ThrowIfCancellationRequested();
                    var relative = Path.GetRelativePath(root, path);
                    var attributes = File.GetAttributes(path);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        issues.Add(new(relative, "Links and junctions are not followed."));
                        continue;
                    }

                    if ((attributes & FileAttributes.Directory) != 0)
                    {
                        directories.Push(path);
                        continue;
                    }

                    if (!Path.GetExtension(path).Equals(".txt", StringComparison.OrdinalIgnoreCase) &&
                        !Path.GetExtension(path).Equals(".md", StringComparison.OrdinalIgnoreCase))
                    {
                        issues.Add(new(relative, "Only .txt and .md files are accepted."));
                        continue;
                    }

                    try
                    {
                        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                            4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
                        if (stream.Length > MaximumPreviewBytes - totalBytes)
                        {
                            throw new UserFacingException("The local import preview exceeds 32 MiB. Select a smaller folder; nothing has been sent.");
                        }

                        using var bytes = new MemoryStream();
                        var buffer = new byte[8192];
                        int read;
                        while ((read = await stream.ReadAsync(buffer, cancellation).ConfigureAwait(false)) != 0)
                        {
                            totalBytes += read;
                            if (totalBytes > MaximumPreviewBytes)
                            {
                                throw new UserFacingException("The local import preview exceeds 32 MiB. Select a smaller folder; nothing has been sent.");
                            }

                            bytes.Write(buffer, 0, read);
                        }

                        var text = Decode(bytes.ToArray());
                        if (text.Any(character => char.IsControl(character) && character is not '\r' and not '\n' and not '\t'))
                        {
                            issues.Add(new(relative, "Binary/control characters detected; file rejected."));
                            continue;
                        }

                        if (string.IsNullOrWhiteSpace(text))
                        {
                            issues.Add(new(relative, "File contains no nonblank text."));
                            continue;
                        }

                        var fileChunks = Split(relative, text, cancellation);
                        chunks.AddRange(fileChunks);
                        files++;
                    }
                    catch (DecoderFallbackException)
                    {
                        issues.Add(new(relative, "Invalid text encoding. Use UTF-8 or BOM-marked UTF-16/UTF-32."));
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        issues.Add(new(relative, "File could not be read. Check permissions and whether it is in use."));
                    }
                }
            }

            return new FolderImportPlan(root, files, chunks, issues);
        }, cancellation);

    private static string Decode(byte[] bytes)
    {
        Encoding encoding = StrictUtf8;
        var offset = 0;
        if (bytes.AsSpan().StartsWith(new byte[] { 0xff, 0xfe, 0x00, 0x00 }))
        {
            encoding = new UTF32Encoding(false, false, true);
            offset = 4;
        }
        else if (bytes.AsSpan().StartsWith(new byte[] { 0x00, 0x00, 0xfe, 0xff }))
        {
            encoding = new UTF32Encoding(true, false, true);
            offset = 4;
        }
        else if (bytes.AsSpan().StartsWith(new byte[] { 0xff, 0xfe }))
        {
            encoding = new UnicodeEncoding(false, false, true);
            offset = 2;
        }
        else if (bytes.AsSpan().StartsWith(new byte[] { 0xfe, 0xff }))
        {
            encoding = new UnicodeEncoding(true, false, true);
            offset = 2;
        }
        else if (bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }))
        {
            offset = 3;
        }

        return encoding.GetString(bytes, offset, bytes.Length - offset);
    }

    private static List<ImportChunk> Split(string path, string text, CancellationToken cancellation)
    {
        var chunks = new List<ImportChunk>();
        var content = new StringBuilder();
        var part = 1;
        var title = $"{path} (part {part})";
        var budget = DocumentInput.MaximumUtf8Bytes - StrictUtf8.GetByteCount(title + "\n");
        if (DocumentInput.MaximumUtf8Bytes - StrictUtf8.GetByteCount($"{path} (part {int.MaxValue})\n") < 4)
        {
            throw new UserFacingException("A relative file path is too long to use as an import title. Select a nearer parent folder.");
        }

        var used = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            cancellation.ThrowIfCancellationRequested();
            if (used + rune.Utf8SequenceLength > budget)
            {
                AddChunk();
                title = $"{path} (part {++part})";
                budget = DocumentInput.MaximumUtf8Bytes - StrictUtf8.GetByteCount(title + "\n");
            }

            content.Append(rune.ToString());
            used += rune.Utf8SequenceLength;
        }

        AddChunk();
        return chunks;

        void AddChunk()
        {
            var value = content.ToString();
            if (!string.IsNullOrWhiteSpace(value))
            {
                DocumentInput.Compose(title, value);
                chunks.Add(new(title, value));
            }

            content.Clear();
            used = 0;
        }
    }
}

public sealed class FolderImportSession(FolderImportPlan plan)
{
    public const int DefaultConcurrency = 4;
    public const int MaximumConcurrency = 10;
    private readonly PreparedDocument?[] pending = new PreparedDocument?[plan.Chunks.Count];
    private readonly bool[] completed = new bool[plan.Chunks.Count];
    private readonly object progressGate = new();
    private int completedChunks;
    private int running;
    public FolderImportPlan Plan { get; } = plan;
    public int CompletedChunks => Volatile.Read(ref completedChunks);
    public bool IsComplete => CompletedChunks == Plan.Chunks.Count;

    public async Task RunAsync(
        Func<string, string, CancellationToken, Task<PreparedDocument>> prepare,
        Func<PreparedDocument, CancellationToken, Task> upload,
        IProgress<int>? progress, CancellationToken cancellation, int maxConcurrency = DefaultConcurrency)
    {
        if (maxConcurrency is < 1 or > MaximumConcurrency)
        {
            throw new ArgumentOutOfRangeException(nameof(maxConcurrency), $"Choose between 1 and {MaximumConcurrency} concurrent chunks.");
        }

        if (Interlocked.CompareExchange(ref running, 1, 0) != 0)
        {
            throw new InvalidOperationException("This import is already running. Wait for it to finish or cancel before resuming.");
        }

        try
        {
            var remaining = Enumerable.Range(0, Plan.Chunks.Count).Where(index => !completed[index]);
            await Parallel.ForEachAsync(remaining, new ParallelOptions
            {
                MaxDegreeOfParallelism = maxConcurrency,
                CancellationToken = cancellation
            }, async (index, token) =>
            {
                token.ThrowIfCancellationRequested();
                var chunk = Plan.Chunks[index];
                var document = pending[index] ??= await prepare(chunk.Title, chunk.Content, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                await upload(document, token).ConfigureAwait(false);
                lock (progressGate)
                {
                    pending[index] = null;
                    completed[index] = true;
                    var count = Interlocked.Increment(ref completedChunks);
                    progress?.Report(count);
                }
            }).ConfigureAwait(false);
        }
        finally
        {
            Volatile.Write(ref running, 0);
        }
    }
}
