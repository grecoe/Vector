using System.Text;
using Azure.Search.Documents.Models;

namespace Vector.Core;

public static class DocumentInput
{
    public const int MaximumUtf8Bytes = 4000;
    public const int Dimensions = 1536;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static string Compose(string title, string content)
    {
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(content))
        {
            throw new UserFacingException("Enter both a title and document text.");
        }

        return ValidateText(title + "\n" + content);
    }

    public static string ValidateText(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new UserFacingException("Enter non-empty text.");
        }

        try
        {
            if (StrictUtf8.GetByteCount(text) > MaximumUtf8Bytes)
            {
                throw new UserFacingException("Text exceeds the 4,000 UTF-8-byte limit. Shorten it; nothing was truncated or sent.");
            }
        }
        catch (EncoderFallbackException)
        {
            throw new UserFacingException("Text contains an invalid Unicode sequence. Correct it before sending.");
        }

        return text;
    }

    public static void ValidateVector(ReadOnlySpan<float> vector)
    {
        if (vector.Length != Dimensions || HasNonFiniteValues(vector))
        {
            throw new UserFacingException("The embedding must contain exactly 1536 finite values. Verify the configured model deployment; no document was uploaded.");
        }
    }

    private static bool HasNonFiniteValues(ReadOnlySpan<float> vector)
    {
        foreach (var value in vector)
        {
            if (!float.IsFinite(value))
            {
                return true;
            }
        }

        return false;
    }
}

public sealed class PreparedDocument
{
    private readonly float[] embedding;

    internal PreparedDocument(string title, string content, float[] vector)
    {
        DocumentInput.ValidateVector(vector);
        Id = Guid.NewGuid().ToString("D");
        Title = title;
        Content = content;
        CreatedAt = DateTimeOffset.UtcNow;
        embedding = (float[])vector.Clone();
    }

    public string Id { get; }
    public string Title { get; }
    public string Content { get; }
    public DateTimeOffset CreatedAt { get; }

    public SearchDocument ToSearchDocument() => new()
    {
        ["id"] = Id,
        ["title"] = Title,
        ["content"] = Content,
        ["createdAt"] = CreatedAt,
        ["vector"] = (float[])embedding.Clone()
    };
}

public sealed record DocumentRow(string Id, string Title, string Content, DateTimeOffset CreatedAt, double? Score);
public sealed record DocumentPage(IReadOnlyList<DocumentRow> Documents, bool HasNext, bool AtPagingLimit);
