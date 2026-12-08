using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>The one way an action prints a JSON reply: escaped only where JSON needs it, and printed whole or not at all.</summary>
public static class Reply
{
    /// <summary>Escapes only what JSON requires; the reply goes to a terminal or a program, never into HTML.</summary>
    static readonly JsonSerializerOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The reply's text on one line.</summary>
    public static string Text(JsonNode json) => json.ToJsonString(Plain);

    /// <summary>Prints json on one line through output, or throws the reason when the output cap cannot hold it whole.</summary>
    public static void Write(TextWriter output, JsonNode json) => NstCappedWriter.WriteWhole(output, Text(json));
}
