using System.Collections.Concurrent;
using System.Text;
using Azure;

namespace Vector.Core.Tests;

[TestClass]
public sealed class FolderImportTests
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "vector-import-tests-" + Guid.NewGuid());

    [TestInitialize]
    public void CreateFolder() => Directory.CreateDirectory(folder);

    [TestCleanup]
    public void RemoveFolder() => Directory.Delete(folder, recursive: true);

    [TestMethod]
    public async Task ScanRecursesAndRejectsUnsupportedBinaryInvalidAndEmptyFiles()
    {
        var nested = Directory.CreateDirectory(Path.Combine(folder, "nested")).FullName;
        await File.WriteAllTextAsync(Path.Combine(folder, "notes.MD"), "# Notes\nhello");
        await File.WriteAllTextAsync(Path.Combine(nested, "text.TxT"), "plain text");
        await File.WriteAllTextAsync(Path.Combine(folder, "code.cs"), "not accepted");
        await File.WriteAllBytesAsync(Path.Combine(folder, "binary.md"), [0x50, 0x4b, 0x03, 0x04, 0x00]);
        await File.WriteAllBytesAsync(Path.Combine(folder, "invalid.txt"), [0xc3, 0x28]);
        await File.WriteAllTextAsync(Path.Combine(folder, "empty.txt"), " \r\n\t");

        var plan = await FolderImport.ScanAsync(folder, default);

        Assert.AreEqual(2, plan.FileCount);
        Assert.HasCount(2, plan.Chunks);
        Assert.HasCount(4, plan.Issues);
        Assert.IsTrue(plan.Chunks.Any(chunk => chunk.Title == Path.Combine("nested", "text.TxT") + " (part 1)"));
        Assert.IsTrue(plan.Issues.Any(issue => issue.Path == "binary.md" && issue.Reason.Contains("Binary", StringComparison.Ordinal)));
        Assert.IsTrue(plan.Issues.Any(issue => issue.Path == "invalid.txt" && issue.Reason.Contains("encoding", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task ChunksRespectFullInputByteLimitAndPreserveMultibyteCharacters()
    {
        var text = string.Concat(Enumerable.Repeat("\U0001f600\u00e9some text\n", 5000));
        await File.WriteAllTextAsync(Path.Combine(folder, "unicode.md"), text);

        var plan = await FolderImport.ScanAsync(folder, default);

        Assert.IsGreaterThan(10, plan.Chunks.Count);
        Assert.AreEqual(text, string.Concat(plan.Chunks.Select(chunk => chunk.Content)));
        foreach (var chunk in plan.Chunks)
        {
            var input = DocumentInput.Compose(chunk.Title, chunk.Content);
            Assert.IsLessThanOrEqualTo(DocumentInput.MaximumUtf8Bytes, Encoding.UTF8.GetByteCount(input));
        }
    }

    [TestMethod]
    public async Task ScanDecodesBomTextStrictlyAndSnapshotsContent()
    {
        var path = Path.Combine(folder, "utf16.txt");
        await File.WriteAllTextAsync(path, "Unicode \U0001f600\u00e9", new UnicodeEncoding(false, true, true));
        var plan = await FolderImport.ScanAsync(folder, default);
        await File.WriteAllTextAsync(path, "changed after preview");
        Assert.AreEqual("Unicode \U0001f600\u00e9", plan.Chunks.Single().Content);

        await File.WriteAllBytesAsync(Path.Combine(folder, "broken.txt"), [0xff, 0xfe, 0x00, 0xd8]);
        var next = await FolderImport.ScanAsync(folder, default);
        Assert.HasCount(1, next.Issues);
        Assert.AreEqual("broken.txt", next.Issues[0].Path);
    }

    [TestMethod]
    public async Task ScanRejectsOversizedPreviewBeforeReadingAndHonorsCancellation()
    {
        using (var stream = File.Create(Path.Combine(folder, "too-large.txt")))
        {
            stream.SetLength(FolderImport.MaximumPreviewBytes + 1L);
        }

        var error = await Assert.ThrowsExactlyAsync<UserFacingException>(() => FolderImport.ScanAsync(folder, default));
        StringAssert.Contains(error.Message, "32 MiB");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => FolderImport.ScanAsync(folder, cancelled.Token));
    }

    [TestMethod]
    public async Task ScanDoesNotFollowLinksOutsideFolder()
    {
        var target = Path.Combine(folder, "target");
        Directory.CreateDirectory(target);
        await File.WriteAllTextAsync(Path.Combine(target, "one.txt"), "only once");
        var link = Path.Combine(folder, "linked");
        Directory.CreateSymbolicLink(link, target);

        var plan = await FolderImport.ScanAsync(folder, default);

        Assert.AreEqual(1, plan.FileCount);
        Assert.IsTrue(plan.Issues.Any(issue => issue.Path == "linked"));
        await Assert.ThrowsExactlyAsync<UserFacingException>(() => FolderImport.ScanAsync(link, default));
    }

    [TestMethod]
    public async Task ImportResumesExactFailedDocumentWithoutReembeddingOrRepeatingConfirmedChunks()
    {
        await File.WriteAllTextAsync(Path.Combine(folder, "one.txt"), new string('x', 5000));
        var session = new FolderImportSession(await FolderImport.ScanAsync(folder, default));
        using var wire = new WorkspaceTests.Wire();
        await wire.InitializeAsync();
        var attempts = new List<string>();
        var fail = true;
        async Task Upload(PreparedDocument document, CancellationToken token)
        {
            attempts.Add(document.Id);
            var succeeds = attempts.Count != 2 || !fail;
            wire.Respond(succeeds ? 200 : 207,
                "{\"value\":[{\"key\":\"" + document.Id + "\",\"status\":" + (succeeds ? "true" : "false") + ",\"statusCode\":" + (succeeds ? "201" : "503") + "}]}");
            await wire.Workspace.UploadAsync(document, token);
        }

        await Assert.ThrowsExactlyAsync<UserFacingException>(() => session.RunAsync(wire.Workspace.PrepareAsync, Upload, null, default, maxConcurrency: 1));
        Assert.AreEqual(1, session.CompletedChunks);
        Assert.AreEqual(2, wire.EmbeddingCalls);
        fail = false;
        await session.RunAsync(wire.Workspace.PrepareAsync, Upload, null, default, maxConcurrency: 1);
        Assert.IsTrue(session.IsComplete);
        Assert.AreEqual(2, wire.EmbeddingCalls);
        CollectionAssert.AreEqual(new[] { attempts[0], attempts[1], attempts[1] }, attempts);
    }

    [TestMethod]
    public async Task CancelAfterPreparingRetainsEmbeddingForResume()
    {
        await File.WriteAllTextAsync(Path.Combine(folder, "one.txt"), "one chunk");
        var session = new FolderImportSession(await FolderImport.ScanAsync(folder, default));
        using var wire = new WorkspaceTests.Wire();
        await wire.InitializeAsync();
        using var cancellation = new CancellationTokenSource();
        PreparedDocument? first = null;
        async Task<PreparedDocument> Prepare(string title, string content, CancellationToken token)
        {
            first = await wire.Workspace.PrepareAsync(title, content, token);
            cancellation.Cancel();
            return first;
        }

        await Assert.ThrowsAsync<OperationCanceledException>(() => session.RunAsync(Prepare, wire.Workspace.UploadAsync, null, cancellation.Token));
        Assert.AreEqual(0, session.CompletedChunks);
        Assert.IsNotNull(first);
        wire.Respond(200, "{\"value\":[{\"key\":\"" + first.Id + "\",\"status\":true,\"statusCode\":201}]}");
        await session.RunAsync(wire.Workspace.PrepareAsync, wire.Workspace.UploadAsync, null, default);
        Assert.IsTrue(session.IsComplete);
        Assert.AreEqual(1, wire.EmbeddingCalls);
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(4)]
    [DataRow(10)]
    public async Task ImportOverlapsWorkWithoutExceedingSelectedConcurrency(int concurrency)
    {
        var (plan, documents) = await CreateChunksAsync(12);
        var session = new FolderImportSession(plan);
        var firstWave = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var active = 0;
        var peak = 0;
        var started = 0;
        var gate = new object();
        var uploads = new ConcurrentDictionary<string, int>();
        var reports = new List<int>();
        Task<PreparedDocument> Prepare(string title, string content, CancellationToken token)
        {
            var count = Interlocked.Increment(ref active);
            lock (gate)
            {
                peak = Math.Max(peak, count);
            }

            if (Interlocked.Increment(ref started) == concurrency)
            {
                firstWave.TrySetResult();
            }

            return Task.FromResult(documents[title]);
        }

        async Task Upload(PreparedDocument document, CancellationToken token)
        {
            try
            {
                await release.Task.WaitAsync(token);
                await Task.Yield();
                uploads.AddOrUpdate(document.Id, 1, (_, count) => count + 1);
            }
            finally
            {
                Interlocked.Decrement(ref active);
            }
        }

        var run = session.RunAsync(Prepare, Upload, new InlineProgress(reports.Add), default, concurrency);
        try
        {
            await firstWave.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.AreEqual(concurrency, Volatile.Read(ref active));
            Assert.IsFalse(run.IsCompleted);
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => session.RunAsync(Prepare, Upload, null, default, concurrency));
        }
        finally
        {
            release.TrySetResult();
            await run.WaitAsync(TimeSpan.FromSeconds(10));
        }

        Assert.AreEqual(concurrency, peak);
        Assert.AreEqual(12, session.CompletedChunks);
        Assert.IsTrue(session.IsComplete);
        Assert.HasCount(12, uploads);
        Assert.IsTrue(uploads.Values.All(count => count == 1));
        CollectionAssert.AreEqual(Enumerable.Range(1, 12).ToArray(), reports);
    }

    [TestMethod]
    public async Task ParallelFailureRetainsPendingDocumentsAndSkipsOutOfOrderSuccessOnResume()
    {
        var (plan, documents) = await CreateChunksAsync(3);
        var session = new FolderImportSession(plan);
        var uploadsEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var confirmed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = 0;
        var prepareCalls = 0;
        var attempts = new ConcurrentDictionary<string, int>();
        Task<PreparedDocument> Prepare(string title, string content, CancellationToken token)
        {
            Interlocked.Increment(ref prepareCalls);
            return Task.FromResult(documents[title]);
        }

        async Task Upload(PreparedDocument document, CancellationToken token)
        {
            attempts.AddOrUpdate(document.Id, 1, (_, count) => count + 1);
            if (Interlocked.Increment(ref entered) == 3)
            {
                uploadsEntered.TrySetResult();
            }

            await uploadsEntered.Task.WaitAsync(token);
            if (document.Title == plan.Chunks[1].Title)
            {
                return;
            }

            if (document.Title == plan.Chunks[0].Title)
            {
                await confirmed.Task.WaitAsync(token);
                throw new RequestFailedException(429, "Synthetic throttling");
            }

            await Task.Delay(Timeout.InfiniteTimeSpan, token);
        }

        var progress = new InlineProgress(_ => confirmed.TrySetResult());
        await Assert.ThrowsExactlyAsync<RequestFailedException>(() =>
            session.RunAsync(Prepare, Upload, progress, default, maxConcurrency: 3).WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.AreEqual(1, session.CompletedChunks);
        Assert.AreEqual(3, prepareCalls);

        await session.RunAsync(Prepare, (document, _) =>
        {
            Assert.AreSame(documents[document.Title], document);
            attempts.AddOrUpdate(document.Id, 1, (_, count) => count + 1);
            return Task.CompletedTask;
        }, null, default, maxConcurrency: 2);

        Assert.IsTrue(session.IsComplete);
        Assert.AreEqual(3, prepareCalls);
        Assert.AreEqual(1, attempts[documents[plan.Chunks[1].Title].Id]);
        Assert.AreEqual(2, attempts[documents[plan.Chunks[0].Title].Id]);
        Assert.AreEqual(2, attempts[documents[plan.Chunks[2].Title].Id]);
    }

    [TestMethod]
    public async Task ParallelCancellationWaitsForWorkersAndRetainsEveryPreparedUpload()
    {
        var (plan, documents) = await CreateChunksAsync(3);
        var session = new FolderImportSession(plan);
        using var cancellation = new CancellationTokenSource();
        var allUploading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var active = 0;
        var prepareCalls = 0;
        var attempted = new ConcurrentDictionary<string, int>();
        Task<PreparedDocument> Prepare(string title, string content, CancellationToken token)
        {
            Interlocked.Increment(ref prepareCalls);
            return Task.FromResult(documents[title]);
        }

        async Task Upload(PreparedDocument document, CancellationToken token)
        {
            attempted.AddOrUpdate(document.Id, 1, (_, count) => count + 1);
            if (Interlocked.Increment(ref active) == 3)
            {
                allUploading.TrySetResult();
            }

            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
            finally
            {
                Interlocked.Decrement(ref active);
            }
        }

        var run = session.RunAsync(Prepare, Upload, null, cancellation.Token, maxConcurrency: 3);
        try
        {
            await allUploading.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            cancellation.Cancel();
        }

        await Assert.ThrowsAsync<OperationCanceledException>(() => run.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.AreEqual(0, active);
        Assert.AreEqual(0, session.CompletedChunks);
        await session.RunAsync(Prepare, (document, _) =>
        {
            Assert.AreSame(documents[document.Title], document);
            attempted.AddOrUpdate(document.Id, 1, (_, count) => count + 1);
            return Task.CompletedTask;
        }, null, default, maxConcurrency: 1);
        Assert.IsTrue(session.IsComplete);
        Assert.AreEqual(3, prepareCalls);
        Assert.IsTrue(attempted.Values.All(count => count == 2));
    }

    [TestMethod]
    public async Task ConfirmedUploadIsNotRepeatedWhenCancellationRacesWithSuccess()
    {
        var (plan, documents) = await CreateChunksAsync(1);
        var session = new FolderImportSession(plan);
        using var cancellation = new CancellationTokenSource();
        var uploads = 0;
        var run = session.RunAsync((title, _, _) => Task.FromResult(documents[title]), (_, _) =>
        {
            Interlocked.Increment(ref uploads);
            cancellation.Cancel();
            return Task.CompletedTask;
        }, null, cancellation.Token);
        await Assert.ThrowsAsync<OperationCanceledException>(() => run);
        Assert.AreEqual(1, session.CompletedChunks);
        await session.RunAsync((title, _, _) => Task.FromResult(documents[title]), (_, _) =>
        {
            Interlocked.Increment(ref uploads);
            return Task.CompletedTask;
        }, null, default);
        Assert.AreEqual(1, uploads);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(11)]
    public async Task InvalidConcurrencyIsRejectedBeforeAnyWork(int concurrency)
    {
        var (plan, _) = await CreateChunksAsync(1);
        var session = new FolderImportSession(plan);
        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() => session.RunAsync(
            (_, _, _) => throw new AssertFailedException("Invalid concurrency must not prepare a document."),
            (_, _) => throw new AssertFailedException("Invalid concurrency must not upload a document."),
            null, default, concurrency));
    }

    private async Task<(FolderImportPlan Plan, Dictionary<string, PreparedDocument> Documents)> CreateChunksAsync(int count)
    {
        for (var index = 0; index < count; index++)
        {
            await File.WriteAllTextAsync(Path.Combine(folder, $"chunk-{index}.txt"), $"Content {index}");
        }

        var plan = await FolderImport.ScanAsync(folder, default);
        using var wire = new WorkspaceTests.Wire();
        await wire.InitializeAsync();
        var documents = new Dictionary<string, PreparedDocument>();
        foreach (var chunk in plan.Chunks)
        {
            documents.Add(chunk.Title, await wire.Workspace.PrepareAsync(chunk.Title, chunk.Content, default));
        }

        return (plan, documents);
    }

    private sealed class InlineProgress(Action<int> report) : IProgress<int>
    {
        public void Report(int value) => report(value);
    }
}
