using System.ClientModel;
using System.Text.Json;
using Azure;
using Azure.Identity;

namespace Vector.Core;

public sealed class UserFacingException(string message) : Exception(message);

public static class SafeErrors
{
    public static string Describe(Exception error) => error switch
    {
        UserFacingException => error.Message,
        AuthenticationFailedException or CredentialUnavailableException =>
            "Azure sign-in failed. For Azure CLI, run az login --tenant <tenant-id> using the configured tenant. For Visual Studio, sign into the intended account under Azure Service Authentication. Reload settings after changing accounts.",
        RequestFailedException request => DescribeStatus(request.Status),
        ClientResultException response => DescribeStatus(response.Status),
        JsonException => "Local settings contain invalid JSON or an unsupported value. Compare with appsettings.example.json.",
        IOException or UnauthorizedAccessException => "A local file or folder could not be read. Check the path, permissions and whether files are in use; then retry.",
        HttpRequestException or TimeoutException => "The request could not be completed. Check your connection and service availability; then retry. An upload may already have committed.",
        OperationCanceledException => "Operation cancelled. If an upload had started, it may already have committed; retry the same prepared document or refresh Browse.",
        _ => "An unexpected error occurred. No success is confirmed. Check local configuration and service health before retrying."
    };

    private static string DescribeStatus(int status) => status switch
    {
        401 => "Authentication was rejected. Check the credential source, tenant, account and service endpoint; then sign in again and reload settings.",
        403 => "Access was denied. Check Search Service Contributor, Search Index Data Contributor, and Cognitive Services OpenAI User on the intended resources. Allow time for role propagation; also check network and tenant policies.",
        404 => "The service, index or model deployment was not found. Check local settings and run Initialize index after provisioning the resources.",
        409 or 412 => "The service reported a conflict. Refresh and verify the existing index; it has not been replaced by this app.",
        429 or 503 => "The service is throttled or unavailable after bounded retries. Wait before retrying; do not change to a paid Search tier automatically.",
        400 or 422 => "The service rejected the request. Verify the index contract and the text-embedding-3-small version 1 deployment with 1536 dimensions.",
        _ => $"The Azure request failed (HTTP {status}). No success is confirmed. Check service health and configuration before retrying."
    };
}
