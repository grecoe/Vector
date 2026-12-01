using Azure;
using Azure.AI.OpenAI;
using Azure.Core;
using Azure.Identity;
using Azure.Search.Documents;
using Azure.Search.Documents.Indexes;
using Azure.Search.Documents.Indexes.Models;
using Azure.Search.Documents.Models;

namespace Vector.Core;

public sealed class VectorWorkspace(
    SearchIndexClient indexClient,
    SearchClient searchClient,
    string indexName,
    Func<string, CancellationToken, Task<float[]>> embed)
{
    public const int PageSize = 20;
    public const int TopMatches = 5;
    public const int MaximumPage = 4999;
    private bool ready;

    public static VectorWorkspace Connect(VectorOptions options)
    {
        options.Validate();
        TokenCredential credential = options.CredentialSource switch
        {
            CredentialSource.AzureCli => new AzureCliCredential(new AzureCliCredentialOptions { TenantId = options.TenantId }),
            CredentialSource.VisualStudio => new VisualStudioCredential(new VisualStudioCredentialOptions { TenantId = options.TenantId }),
            _ => throw new UserFacingException("Unsupported credential source.")
        };
        var searchOptions = new SearchClientOptions();
        searchOptions.Retry.MaxRetries = 2;
        searchOptions.Retry.NetworkTimeout = TimeSpan.FromSeconds(30);
        var openAI = new AzureOpenAIClient(new Uri(options.OpenAIEndpoint), credential);
        var embeddings = openAI.GetEmbeddingClient(options.EmbeddingDeployment);
        return new VectorWorkspace(
            new SearchIndexClient(new Uri(options.SearchEndpoint), credential, searchOptions),
            new SearchClient(new Uri(options.SearchEndpoint), options.IndexName, credential, searchOptions),
            options.IndexName,
            async (text, cancellation) => (await embeddings.GenerateEmbeddingAsync(text, cancellationToken: cancellation)
                .ConfigureAwait(false)).Value.ToFloats().ToArray());
    }

    public async Task InitializeAsync(CancellationToken cancellation)
    {
        ready = false;
        SearchIndex index;
        try
        {
            index = (await indexClient.GetIndexAsync(indexName, cancellation).ConfigureAwait(false)).Value;
        }
        catch (RequestFailedException error) when (error.Status == 404)
        {
            try
            {
                index = (await indexClient.CreateIndexAsync(IndexContract.Create(indexName), cancellation).ConfigureAwait(false)).Value;
            }
            catch (RequestFailedException conflict) when (conflict.Status == 409)
            {
                index = (await indexClient.GetIndexAsync(indexName, cancellation).ConfigureAwait(false)).Value;
            }
        }

        cancellation.ThrowIfCancellationRequested();
        IndexContract.Verify(index);
        ready = true;
    }

    public async Task<PreparedDocument> PrepareAsync(string title, string content, CancellationToken cancellation)
    {
        RequireReady();
        var input = DocumentInput.Compose(title, content);
        var vector = await embed(input, cancellation).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        return new PreparedDocument(title, content, vector);
    }

    public async Task UploadAsync(PreparedDocument document, CancellationToken cancellation)
    {
        RequireReady();
        cancellation.ThrowIfCancellationRequested();
        var result = await searchClient.UploadDocumentsAsync(new[] { document.ToSearchDocument() },
            new IndexDocumentsOptions { ThrowOnAnyError = false }, cancellation).ConfigureAwait(false);
        if (result.Value.Results.Count != 1 || result.Value.Results[0].Key != document.Id || !result.Value.Results[0].Succeeded)
        {
            throw new UserFacingException("The document was not confirmed as indexed. Keep the text and retry this same prepared document; verify quota and the index schema if failures persist.");
        }
    }

    public async Task<DocumentPage> BrowseAsync(int page, CancellationToken cancellation)
    {
        RequireReady();
        if (page is < 0 or > MaximumPage)
        {
            throw new UserFacingException("Browse has reached its paging limit. Refresh to restart; use a different tool to export larger indexes.");
        }

        var options = SelectDocumentFields(new SearchOptions { Size = PageSize + 1, Skip = page * PageSize });
        options.OrderBy.Add("createdAt desc");
        options.OrderBy.Add("id asc");
        var rows = await ReadAsync("*", options, cancellation).ConfigureAwait(false);
        var more = rows.Count > PageSize;
        return new DocumentPage(rows.Take(PageSize).ToArray(), more && page < MaximumPage, more && page == MaximumPage);
    }

    public async Task<IReadOnlyList<DocumentRow>> FindSimilarAsync(string query, CancellationToken cancellation)
    {
        RequireReady();
        DocumentInput.ValidateText(query);
        var vector = await embed(query, cancellation).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        DocumentInput.ValidateVector(vector);
        var options = SelectDocumentFields(new SearchOptions
        {
            Size = TopMatches,
            VectorSearch = new VectorSearchOptions
            {
                Queries = { new VectorizedQuery(vector) { KNearestNeighborsCount = TopMatches, Fields = { "vector" } } }
            }
        });
        return await ReadAsync(null, options, cancellation).ConfigureAwait(false);
    }

    private static SearchOptions SelectDocumentFields(SearchOptions options)
    {
        foreach (var name in new[] { "id", "title", "content", "createdAt" })
        {
            options.Select.Add(name);
        }

        return options;
    }

    private async Task<List<DocumentRow>> ReadAsync(string? text, SearchOptions options, CancellationToken cancellation)
    {
        var result = await searchClient.SearchAsync<SearchDocument>(text, options, cancellation).ConfigureAwait(false);
        var rows = new List<DocumentRow>();
        await foreach (var hit in result.Value.GetResultsAsync().WithCancellation(cancellation).ConfigureAwait(false))
        {
            rows.Add(new DocumentRow(hit.Document.GetString("id"), hit.Document.GetString("title"),
                hit.Document.GetString("content"), hit.Document.GetDateTimeOffset("createdAt")
                    ?? throw new UserFacingException("An indexed document is missing its createdAt value. Review the index data."), hit.Score));
        }

        cancellation.ThrowIfCancellationRequested();
        return rows;
    }

    private void RequireReady()
    {
        if (!ready)
        {
            throw new UserFacingException("Run Initialize index to verify the schema before using documents.");
        }
    }
}
