using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>Calls Jev for pr-check --judge, with the key from JEV_API_KEY or ~/.config/typesafe/api_key.</summary>
/// <remarks>A failed reply yields only its status code; its body is never shown, so it cannot leak into logs. The timeout covers the whole body, not only the headers.</remarks>
static class Jev
{
    /// <summary>The Jev model every request names.</summary>
    public const string Model = "jev-1.14.0";

    /// <summary>The endpoint; SKIM_JEV_URL overrides it so a test can force a failure with an unreachable address.</summary>
    static string Url() => Environment.GetEnvironmentVariable("SKIM_JEV_URL") is { Length: > 0 } u ? u : "https://api.typesafe.ai/v1/systemone";

    /// <summary>The API key from JEV_API_KEY, else from ~/.config/typesafe/api_key; null when neither holds one.</summary>
    public static string? Key()
    {
        var key = Environment.GetEnvironmentVariable("JEV_API_KEY");
        if (!string.IsNullOrWhiteSpace(key)) return key.Trim();
        var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "typesafe", "api_key");
        if (!File.Exists(file)) return null;
        var text = File.ReadAllText(file).Trim();
        return text.Length == 0 ? null : text;
    }

    /// <summary>Asks many questions about one state in one request; returns the answers node or a reason.</summary>
    public static (JsonNode? Answers, string? Error) Ask(string key, string state, JsonObject questions, double timeoutSec = 120)
    {
        var request = new JsonObject { ["model"] = Model, ["state"] = state, ["questions"] = questions };
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(timeoutSec) };
            using var req = new HttpRequestMessage(HttpMethod.Post, Url())
            { Content = new StringContent(request.ToJsonString(), Encoding.UTF8, "application/json") };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            using var resp = http.Send(req, HttpCompletionOption.ResponseContentRead);
            if (!resp.IsSuccessStatusCode) return (null, $"Jev answered {(int)resp.StatusCode} (body not shown)");
            var reply = new StreamReader(resp.Content.ReadAsStream()).ReadToEnd();
            return (JsonNode.Parse(reply)?["answers"], null);
        }
        catch (Exception e) { return (null, $"could not call Jev: {e.GetType().Name}"); }
    }

    /// <summary>A yes-or-no question for Ask, with what each answer means.</summary>
    public static JsonObject Noul(string instructions, string yes, string no) => new()
    {
        ["type"] = "noul",
        ["instructions"] = instructions,
        ["criteria"] = new JsonObject { ["true"] = yes, ["false"] = no },
    };

    /// <summary>The probability Jev gave the yes answer of the named question; null when the answers lack it.</summary>
    public static double? P(JsonNode? answers, string name) => answers?[name]?["noul"]?.GetValue<double>();
}
