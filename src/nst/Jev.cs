using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>Jev, the independent semantic judge: a web API that answers whether retrieved knowledge fits a problem.</summary>
/// <remarks>A reply body is never printed, so no text leaks into logs.</remarks>
public sealed class Jev(string url, string model, string? key)
{
    /// <summary>The key from JEV_API_KEY, else from the file at path, else null.</summary>
    public static string? Key(string path) =>
        Environment.GetEnvironmentVariable("JEV_API_KEY") is { Length: > 0 } key ? key.Trim()
        : File.Exists(path) && File.ReadAllText(path).Trim() is { Length: > 0 } saved ? saved : null;

    /// <summary>The probability Jev gives that each problem's retrieved knowledge answers it, or why it could not ask.</summary>
    public (double[]? Fit, string? Error) Fits(IReadOnlyList<(string Problem, string[] Retrieved)> cases)
    {
        if (key is null) return (null, "no Jev key: set JEV_API_KEY or ~/.config/typesafe/api_key");
        var questions = new JsonObject();
        var state = new StringBuilder();
        for (var i = 0; i < cases.Count; i++)
        {
            state.Append($"Case {i}\nProblem: {cases[i].Problem}\nRetrieved knowledge:\n{string.Join("\n", cases[i].Retrieved.Select(r => "- " + r))}\n\n");
            questions[$"c{i}"] = new JsonObject
            {
                ["type"] = "noul",
                ["instructions"] = $"Look at case {i} only. Does the retrieved knowledge tell the reader what they need to solve the problem?",
                ["criteria"] = new JsonObject { ["true"] = "It does.", ["false"] = "It does not, or it is about something else." },
            };
        }
        var request = new JsonObject { ["model"] = model, ["state"] = state.ToString(), ["questions"] = questions };
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
            using var post = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(request.ToJsonString(), Encoding.UTF8, "application/json") };
            post.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            using var reply = http.Send(post);
            if (!reply.IsSuccessStatusCode) return (null, $"Jev answered {(int)reply.StatusCode}");
            var answers = JsonNode.Parse(reply.Content.ReadAsStream())?["answers"];
            return ([.. Enumerable.Range(0, cases.Count).Select(i => answers?[$"c{i}"]?["noul"]?.GetValue<double>() ?? 0)], null);
        }
        catch (Exception e) { return (null, $"could not reach Jev: {e.GetType().Name}"); }
    }
}
