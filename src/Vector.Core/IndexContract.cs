using Azure.Search.Documents.Indexes.Models;

namespace Vector.Core;

public static class IndexContract
{
    public const string ProfileName = "te3s-v1-1536-cosine";
    private const string AlgorithmName = "hnsw-cosine";

    public static SearchIndex Create(string indexName) => new(indexName)
    {
        Fields =
        {
            new SimpleField("id", SearchFieldDataType.String) { IsKey = true, IsSortable = true },
            new SearchableField("title"),
            new SearchableField("content"),
            new SimpleField("createdAt", SearchFieldDataType.DateTimeOffset) { IsSortable = true },
            new SearchField("vector", SearchFieldDataType.Collection(SearchFieldDataType.Single))
            {
                IsSearchable = true,
                IsHidden = true,
                VectorSearchDimensions = DocumentInput.Dimensions,
                VectorSearchProfileName = ProfileName
            }
        },
        VectorSearch = new VectorSearch
        {
            Algorithms = { new HnswAlgorithmConfiguration(AlgorithmName)
            {
                Parameters = new HnswParameters { Metric = VectorSearchAlgorithmMetric.Cosine }
            } },
            Profiles = { new VectorSearchProfile(ProfileName, AlgorithmName) }
        }
    };

    public static void Verify(SearchIndex index)
    {
        var expected = Create(index.Name);
        var valid = index.Fields.Count == expected.Fields.Count && expected.Fields.All(wanted =>
        {
            var actual = index.Fields.SingleOrDefault(field => field.Name == wanted.Name);
            return actual is not null && actual.Type == wanted.Type &&
                (actual.IsKey == true) == (wanted.IsKey == true) &&
                (actual.IsSortable == true) == (wanted.IsSortable == true) &&
                (actual.IsSearchable == true) == (wanted.IsSearchable == true) &&
                (actual.IsHidden == true) == (wanted.IsHidden == true) &&
                actual.VectorSearchDimensions == wanted.VectorSearchDimensions &&
                actual.VectorSearchProfileName == wanted.VectorSearchProfileName;
        });
        var profile = index.VectorSearch?.Profiles.SingleOrDefault(item => item.Name == ProfileName);
        var algorithm = index.VectorSearch?.Algorithms.SingleOrDefault(item => item.Name == AlgorithmName);
        if (!valid || profile?.AlgorithmConfigurationName != AlgorithmName || profile.VectorizerName is not null ||
            algorithm is not HnswAlgorithmConfiguration hnsw || hnsw.Parameters?.Metric != VectorSearchAlgorithmMetric.Cosine)
        {
            throw new UserFacingException("The existing index does not match the text-embedding-3-small v1 / 1536 / cosine contract. It was not changed. Use a new index name or explicitly plan a reindex.");
        }
    }
}
