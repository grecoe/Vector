using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Vector.Core;

[JsonConverter(typeof(JsonStringEnumConverter<CredentialSource>))]
public enum CredentialSource
{
    AzureCli,
    VisualStudio
}

public sealed record VectorOptions
{
    public string TenantId { get; init; } = "";
    public string SearchEndpoint { get; init; } = "";
    public string OpenAIEndpoint { get; init; } = "";
    public string IndexName { get; init; } = "vector-documents";
    public string EmbeddingDeployment { get; init; } = "text-embedding-3-small";
    public CredentialSource CredentialSource { get; init; } = CredentialSource.AzureCli;

    public static VectorOptions Load(string path)
    {
        if (!File.Exists(path))
        {
            throw new UserFacingException("Local settings are missing. Copy appsettings.example.json to appsettings.local.json and fill in your Azure values, then Reload settings.");
        }

        var options = JsonSerializer.Deserialize<VectorOptions>(File.ReadAllText(path), new JsonSerializerOptions
        {
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        }) ?? throw new UserFacingException("Local settings must contain a JSON object.");
        options.Validate();
        return options;
    }

    public void Validate()
    {
        if (!Guid.TryParse(TenantId, out var tenant) || tenant == Guid.Empty)
        {
            throw new UserFacingException("TenantId must be your non-empty Entra tenant GUID.");
        }

        ValidateEndpoint(SearchEndpoint, "search.windows.net", "SearchEndpoint");
        ValidateEndpoint(OpenAIEndpoint, "openai.azure.com", "OpenAIEndpoint");
        if (IndexName is null || IndexName.Length is < 2 or > 128 ||
            !Regex.IsMatch(IndexName, "^[a-z0-9][a-z0-9-]*[a-z0-9]$") || IndexName.Contains("--", StringComparison.Ordinal))
        {
            throw new UserFacingException("IndexName must be 2-128 lowercase letters, digits or single hyphens, beginning and ending with a letter or digit.");
        }

        if (string.IsNullOrWhiteSpace(EmbeddingDeployment) || EmbeddingDeployment.Length > 64 ||
            !Regex.IsMatch(EmbeddingDeployment, "^[a-zA-Z0-9][a-zA-Z0-9_.-]*$"))
        {
            throw new UserFacingException("EmbeddingDeployment must be a valid Azure model deployment name.");
        }

        if (!Enum.IsDefined(CredentialSource))
        {
            throw new UserFacingException("Choose AzureCli or VisualStudio as the credential source.");
        }
    }

    private static void ValidateEndpoint(string value, string suffix, string field)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !uri.IsDefaultPort || uri.UserInfo.Length != 0 || uri.AbsolutePath != "/" ||
            uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            !Regex.IsMatch(uri.Host, "^[a-z0-9-]+\\." + Regex.Escape(suffix) + "$", RegexOptions.IgnoreCase))
        {
            throw new UserFacingException($"{field} must be an HTTPS resource root ending in .{suffix}, without credentials, port, path or query.");
        }
    }
}
