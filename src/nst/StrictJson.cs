using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>The one way nst reads JSON it did not write.</summary>
public static class StrictJson
{
    /// <summary>A key given twice fails the parse, not the first read of its object, which would throw an ArgumentException.</summary>
    static readonly JsonDocumentOptions Options = new() { AllowDuplicateProperties = false };

    /// <summary>The JSON in text; text that is not JSON, or that repeats a key in an object, throws a JsonException.</summary>
    public static JsonNode? Parse(string text) => JsonNode.Parse(text, documentOptions: Options);
}
