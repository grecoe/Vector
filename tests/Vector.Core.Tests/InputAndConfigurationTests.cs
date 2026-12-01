using System.Text.Json;
using Azure;

namespace Vector.Core.Tests;

[TestClass]
public sealed class InputAndConfigurationTests
{
    [TestMethod]
    public void DocumentLimitCountsTitleSeparatorAndUtf8WithoutTruncation()
    {
        var body = new string('x', 3998);
        Assert.AreEqual("a\n" + body, DocumentInput.Compose("a", body));
        Assert.ThrowsExactly<UserFacingException>(() => DocumentInput.Compose("a", body + "x"));
        Assert.AreEqual(new string('\u00e9', 2000), DocumentInput.ValidateText(new string('\u00e9', 2000)));
        Assert.ThrowsExactly<UserFacingException>(() => DocumentInput.ValidateText(new string('\u00e9', 2001)));
        Assert.ThrowsExactly<UserFacingException>(() => DocumentInput.ValidateText("\ud800"));
        Assert.ThrowsExactly<UserFacingException>(() => DocumentInput.Compose(" ", "body"));
    }

    [TestMethod]
    public void VectorRejectsWrongDimensionsAndNonFiniteValues()
    {
        Assert.ThrowsExactly<UserFacingException>(() => DocumentInput.ValidateVector(new float[1535]));
        foreach (var invalid in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
        {
            var vector = new float[1536];
            vector[14] = invalid;
            Assert.ThrowsExactly<UserFacingException>(() => DocumentInput.ValidateVector(vector));
        }
    }

    [TestMethod]
    public void ConfigurationRejectsUntrustedEndpointsAndInvalidIdentifiers()
    {
        ValidOptions().Validate();
        foreach (var endpoint in new[]
        {
            "http://example.search.windows.net/", "https://example.search.windows.net.attacker.test/",
            "https://example.search.windows.net/path", "https://user@example.search.windows.net/",
            "https://example.search.windows.net/?x=y", "https://example.search.windows.net:444/"
        })
        {
            Assert.ThrowsExactly<UserFacingException>(() => (ValidOptions() with { SearchEndpoint = endpoint }).Validate());
        }

        Assert.ThrowsExactly<UserFacingException>(() => (ValidOptions() with { TenantId = Guid.Empty.ToString() }).Validate());
        Assert.ThrowsExactly<UserFacingException>(() => (ValidOptions() with { IndexName = "UPPERCASE" }).Validate());
        Assert.ThrowsExactly<UserFacingException>(() => (ValidOptions() with { CredentialSource = (CredentialSource)99 }).Validate());
        Assert.ThrowsExactly<UserFacingException>(() => (ValidOptions() with { OpenAIEndpoint = "https://example.com/" }).Validate());
    }

    [TestMethod]
    public void SettingsLoaderRejectsMissingFilesAndUnknownProperties()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        Assert.ThrowsExactly<UserFacingException>(() => VectorOptions.Load(path));
        try
        {
            File.WriteAllText(path, JsonSerializer.Serialize(ValidOptions()));
            Assert.AreEqual(ValidOptions(), VectorOptions.Load(path));
            File.WriteAllText(path, "{\"unexpected\":true}");
            Assert.ThrowsExactly<JsonException>(() => VectorOptions.Load(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void ProviderFailuresDoNotExposeRawMessages()
    {
        var error = new RequestFailedException(403, "private payload must never appear");
        var message = SafeErrors.Describe(error);
        StringAssert.Contains(message, "Access was denied");
        Assert.IsFalse(message.Contains("private payload", StringComparison.Ordinal));
        Assert.IsFalse(SafeErrors.Describe(new InvalidOperationException("private payload")).Contains("private payload", StringComparison.Ordinal));
    }

    private static VectorOptions ValidOptions() => new()
    {
        TenantId = "11111111-2222-4333-8444-555555555555",
        SearchEndpoint = "https://example.search.windows.net/",
        OpenAIEndpoint = "https://example.openai.azure.com/"
    };
}
