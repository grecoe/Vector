using System.Net;
using System.Text;
using System.Text.Json;
using Azure.Core;
using Azure.Core.Pipeline;
using Azure.Search.Documents;
using Azure.Search.Documents.Indexes;

namespace Vector.Core.Tests;

[TestClass]
public sealed class WorkspaceTests
{
    [TestMethod]
    public async Task InitializeExistingIndexOnlyReadsAndRejectsMismatchedModelContract()
    {
        using var wire = new Wire();
        wire.Respond(200, Wire.Schema.Replace(IndexContract.ProfileName, "another-model", StringComparison.Ordinal));
        await Assert.ThrowsExactlyAsync<UserFacingException>(() => wire.Workspace.InitializeAsync(default));
        Assert.HasCount(1, wire.Requests);
        Assert.AreEqual("GET", wire.Requests[0].Method);
        await Assert.ThrowsExactlyAsync<UserFacingException>(() => wire.Workspace.PrepareAsync("title", "body", default));
    }

    [TestMethod]
    public async Task InitializeCreatesMissingIndexAndRereadsConcurrentCreateConflict()
    {
        using var wire = new Wire();
        wire.Respond(404, "{}");
        wire.Respond(409, "{}");
        wire.Respond(200, Wire.Schema);
        await wire.Workspace.InitializeAsync(default);
        CollectionAssert.AreEqual(new[] { "GET", "POST", "GET" }, wire.Requests.Select(request => request.Method).ToArray());
        using var creation = JsonDocument.Parse(wire.Requests[1].Body);
        Assert.AreEqual(IndexContract.ProfileName, creation.RootElement.GetProperty("vectorSearch").GetProperty("profiles")[0].GetProperty("name").GetString());
        wire.Respond(200, Wire.Schema);
        await wire.Workspace.InitializeAsync(default);
        Assert.AreEqual("GET", wire.Requests.Last().Method);
    }

    [TestMethod]
    public async Task InitializeNewIndexCreatesOnlyOnce()
    {
        using var wire = new Wire();
        wire.Respond(404, "{}");
        wire.Respond(201, Wire.Schema);
        await wire.Workspace.InitializeAsync(default);
        Assert.HasCount(2, wire.Requests);
        Assert.AreEqual("POST", wire.Requests[1].Method);
    }

    [TestMethod]
    public async Task IngestChecksDocumentFailureAndRetriesExactPreparedUpload()
    {
        using var wire = new Wire();
        await wire.InitializeAsync();
        var prepared = await wire.Workspace.PrepareAsync("title", "body", default);
        wire.Respond(207, "{\"value\":[{\"key\":\"" + prepared.Id + "\",\"status\":false,\"statusCode\":503,\"errorMessage\":\"private provider text\"}]}");
        await Assert.ThrowsExactlyAsync<UserFacingException>(() => wire.Workspace.UploadAsync(prepared, default));
        var firstUpload = wire.Requests.Last().Body;
        wire.Respond(200, "{\"value\":[{\"key\":\"" + prepared.Id + "\",\"status\":true,\"statusCode\":201}]}");
        await wire.Workspace.UploadAsync(prepared, default);
        Assert.AreEqual(firstUpload, wire.Requests.Last().Body);
        Assert.AreEqual(1, wire.EmbeddingCalls);
        Assert.AreEqual("title\nbody", wire.LastEmbeddingInput);
        var copy = prepared.ToSearchDocument();
        ((float[])copy["vector"])[0] = 900;
        Assert.AreNotEqual(900f, ((float[])prepared.ToSearchDocument()["vector"])[0]);
    }

    [TestMethod]
    public async Task CancelledUploadCanRetrySamePreparedDocumentWithoutReembedding()
    {
        using var wire = new Wire();
        await wire.InitializeAsync();
        var prepared = await wire.Workspace.PrepareAsync("title", "body", default);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => wire.Workspace.UploadAsync(prepared, cancelled.Token));
        Assert.HasCount(1, wire.Requests);
        wire.Respond(200, "{\"value\":[{\"key\":\"" + prepared.Id + "\",\"status\":true,\"statusCode\":201}]}");
        await wire.Workspace.UploadAsync(prepared, default);
        Assert.AreEqual(1, wire.EmbeddingCalls);
    }

    [TestMethod]
    public async Task BrowseUsesTopSkipStableOrderAndLookaheadWithoutFetchingVector()
    {
        using var wire = new Wire();
        await wire.InitializeAsync();
        wire.Respond(200, Wire.Rows(21));
        var page = await wire.Workspace.BrowseAsync(2, default);
        Assert.HasCount(20, page.Documents);
        Assert.IsTrue(page.HasNext);
        using var body = JsonDocument.Parse(wire.Requests.Last().Body);
        Assert.AreEqual(40, body.RootElement.GetProperty("skip").GetInt32());
        Assert.AreEqual(21, body.RootElement.GetProperty("top").GetInt32());
        Assert.AreEqual("createdAt desc,id asc", body.RootElement.GetProperty("orderby").GetString()?.Replace(", ", ",", StringComparison.Ordinal));
        Assert.IsFalse(body.RootElement.GetProperty("select").GetString()!.Contains("vector", StringComparison.Ordinal));
        wire.Respond(200, Wire.Rows(0));
        Assert.IsFalse((await wire.Workspace.BrowseAsync(3, default)).HasNext);
        await Assert.ThrowsExactlyAsync<UserFacingException>(() => wire.Workspace.BrowseAsync(5000, default));
    }

    [TestMethod]
    public async Task BrowseCompletesServiceContinuationWithinRequestedPage()
    {
        using var wire = new Wire();
        await wire.InitializeAsync();
        var first = Wire.Rows(1).TrimEnd('}') + ",\"@odata.nextLink\":\"https://unit.search.windows.net/indexes/docs/docs/search.post.search?api-version=2025-09-01\",\"@search.nextPageParameters\":{\"search\":\"*\",\"top\":20,\"skip\":1}}";
        wire.Respond(200, first);
        wire.Respond(200, Wire.Rows(20));
        var page = await wire.Workspace.BrowseAsync(0, default);
        Assert.HasCount(20, page.Documents);
        Assert.IsTrue(page.HasNext);
        Assert.HasCount(3, wire.Requests);
    }

    [TestMethod]
    public async Task SimilarityQueryUsesSharedEmbeddingsAndOnlyTopFiveVectorResults()
    {
        using var wire = new Wire();
        await wire.InitializeAsync();
        wire.Respond(200, Wire.Rows(2));
        var rows = await wire.Workspace.FindSimilarAsync("find this", default);
        Assert.HasCount(2, rows);
        Assert.AreEqual("find this", wire.LastEmbeddingInput);
        using var request = JsonDocument.Parse(wire.Requests.Last().Body);
        var root = request.RootElement;
        Assert.AreEqual(5, root.GetProperty("top").GetInt32());
        var query = root.GetProperty("vectorQueries")[0];
        Assert.AreEqual("vector", query.GetProperty("fields").GetString());
        Assert.AreEqual(5, query.GetProperty("k").GetInt32());
        Assert.AreEqual(1536, query.GetProperty("vector").GetArrayLength());
        Assert.AreEqual("title0", rows[0].Title);
    }

    [TestMethod]
    public async Task InvalidInputAndVectorsNeverReachUploadOrSearch()
    {
        using var wire = new Wire();
        await wire.InitializeAsync();
        await Assert.ThrowsExactlyAsync<UserFacingException>(() => wire.Workspace.PrepareAsync("title", " ", default));
        Assert.AreEqual(0, wire.EmbeddingCalls);
        wire.Embedding = new float[2];
        await Assert.ThrowsExactlyAsync<UserFacingException>(() => wire.Workspace.FindSimilarAsync("query", default));
        Assert.HasCount(1, wire.Requests);
    }

    internal sealed class Wire : HttpMessageHandler
    {
        public const string Schema = """
            {"name":"docs","fields":[
              {"name":"id","type":"Edm.String","key":true,"sortable":true,"searchable":false,"retrievable":true},
              {"name":"title","type":"Edm.String","searchable":true,"retrievable":true},
              {"name":"content","type":"Edm.String","searchable":true,"retrievable":true},
              {"name":"createdAt","type":"Edm.DateTimeOffset","sortable":true,"searchable":false,"retrievable":true},
              {"name":"vector","type":"Collection(Edm.Single)","searchable":true,"retrievable":false,"dimensions":1536,"vectorSearchProfile":"te3s-v1-1536-cosine"}],
             "vectorSearch":{"algorithms":[{"name":"hnsw-cosine","kind":"hnsw","hnswParameters":{"metric":"cosine"}}],
                             "profiles":[{"name":"te3s-v1-1536-cosine","algorithm":"hnsw-cosine"}]}}
            """;

        private readonly Queue<(int Status, string Body)> replies = new();
        private readonly HttpClient http;
        public VectorWorkspace Workspace { get; }
        public List<(string Method, string Body)> Requests { get; } = [];
        public float[] Embedding { get; set; } = Enumerable.Repeat(0.1f, 1536).ToArray();
        public int EmbeddingCalls { get; private set; }
        public string? LastEmbeddingInput { get; private set; }

        public Wire()
        {
            http = new HttpClient(this, disposeHandler: false);
            var options = new SearchClientOptions { Transport = new HttpClientTransport(http) };
            options.Retry.MaxRetries = 0;
            var endpoint = new Uri("https://unit.search.windows.net/");
            Workspace = new VectorWorkspace(new SearchIndexClient(endpoint, new TestCredential(), options),
                new SearchClient(endpoint, "docs", new TestCredential(), options), "docs", (_, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    EmbeddingCalls++;
                    LastEmbeddingInput = _;
                    return Task.FromResult(Embedding);
                });
        }

        public void Respond(int status, string body) => replies.Enqueue((status, body));

        public async Task InitializeAsync()
        {
            Respond(200, Schema);
            await Workspace.InitializeAsync(default);
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((request.Method.Method, request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken)));
            Assert.IsTrue(replies.TryDequeue(out var reply), "Unexpected SDK request; tests never contact Azure.");
            return new HttpResponseMessage((HttpStatusCode)reply.Status) { Content = new StringContent(reply.Body, Encoding.UTF8, "application/json") };
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                http.Dispose();
            }

            base.Dispose(disposing);
        }

        public static string Rows(int count) => JsonSerializer.Serialize(new
        {
            value = Enumerable.Range(0, count).Select(number => new Dictionary<string, object>
            {
                ["@search.score"] = 0.9,
                ["id"] = number.ToString(),
                ["title"] = $"title{number}",
                ["content"] = $"body{number}",
                ["createdAt"] = "2026-01-01T00:00:00Z"
            })
        });
    }

    private sealed class TestCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) => new("test-only-token", DateTimeOffset.UtcNow.AddHours(1));
        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) => ValueTask.FromResult(GetToken(requestContext, cancellationToken));
    }
}
