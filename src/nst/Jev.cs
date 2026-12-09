using System.Globalization;
using System.Numerics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>Carries one request body to Jev with its key and brings back the reply body; a failure to reach Jev throws.</summary>
public interface IJevTransport
{
    string Send(string request, string key);
}

/// <summary>One case Jev judges: a problem and the texts of the knowledge retrieved for it.</summary>
public sealed record JevCase(string Problem, string[] Retrieved);

/// <summary>The yes-or-no question Jev answers for each case: what is asked, and what true and false mean.</summary>
public sealed record JevQuestion(string Ask, string True, string False)
{
    /// <summary>Verification's question: whether the retrieved knowledge fits the problem.</summary>
    public static readonly JevQuestion Fit = new("Does the retrieved knowledge tell the reader what they need to solve the problem?",
        "It does.", "It does not, or it is about something else.");
}

/// <summary>Jev's answer: one probability per case in order, or why there is none.</summary>
public sealed record JevAnswer(double[]? Fit, string? Error);

/// <summary>Jev, the independent semantic judge: a yes-or-no question on each case of retrieved knowledge.</summary>
/// <remarks>A reply body is never kept, printed or returned. See contracts/verification.md.</remarks>
public sealed class Jev
{
    readonly IJevTransport transport;
    readonly string model;
    readonly Func<string?> key;

    /// <summary>A judge that sends through transport, names model, and reads its key from key on every call.</summary>
    public Jev(IJevTransport transport, string model, Func<string?> key) => (this.transport, this.model, this.key) = (transport, model, key);

    /// <summary>The key from the variable's value when it is not blank, else from the file when it is not blank, else null.</summary>
    public static string? Key(string? variable, string file)
    {
        if (!string.IsNullOrWhiteSpace(variable)) return variable.Trim();
        try { return File.Exists(file) && File.ReadAllText(file).Trim() is { Length: > 0 } saved ? saved : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>This user's key: JEV_API_KEY, else the file ~/.config/typesafe/api_key.</summary>
    public static string? Key() => Key(Environment.GetEnvironmentVariable("JEV_API_KEY"), Settings.Full("~/.config/typesafe/api_key"));

    /// <summary>The judge the settings name: JevHttp to JevUrl within JevTimeoutMs, the model JevModel, and this user's key.</summary>
    public static Jev Configured() => new(new JevHttp(Settings.Value("JevUrl"), Settings.Positive("JevTimeoutMs")), Settings.Value("JevModel"), Key);

    /// <summary>The probability Jev gives each case, or an error that holds no part of the reply.</summary>
    public JevAnswer Fits(IReadOnlyList<JevCase> cases) => Ask(cases, JevQuestion.Fit);

    /// <summary>The probability Jev gives question for each case, or an error that holds no part of the reply.</summary>
    public JevAnswer Ask(IReadOnlyList<JevCase> cases, JevQuestion question)
    {
        string? secret;
        try { secret = key()?.Trim(); }
        catch (Exception e) { return new(null, $"could not read the Jev key: {e.GetType().Name}"); }
        if (string.IsNullOrEmpty(secret)) return new(null, "no Jev key: set JEV_API_KEY or ~/.config/typesafe/api_key");

        string reply;
        try { reply = transport.Send(Request(cases, question).ToJsonString(), secret); }
        // Only the type: a message may quote the reply or the request.
        catch (Exception e) { return new(null, $"could not reach Jev: {e.GetType().Name}"); }

        JsonNode? root;
        try { root = Settings.Json(reply); }
        catch (JsonException) { return new(null, "Jev's answer was malformed JSON"); }
        if (root is not JsonObject answer) return new(null, "Jev's answer was malformed: not a JSON object");
        if (answer["answers"] is not JsonObject answers) return new(null, "Jev's answer has no answers object");
        var fit = new double[cases.Count];
        for (var i = 0; i < cases.Count; i++)
        {
            if (answers[$"c{i}"] is not JsonObject entry) return new(null, $"Jev's answer has no c{i}");
            if (entry["noul"] is not JsonValue value || value.GetValueKind() != JsonValueKind.Number
                || !value.TryGetValue<JsonElement>(out var number) || !number.TryGetDouble(out var p) || !double.IsFinite(p))
                return new(null, $"Jev's answer for c{i} is not a probability from 0 to 1");
            // A double rounds a literal it cannot hold, 0.4999999999999999999 up to one half, so such a number is refused.
            // A literal is kept when it is the shortest text that reads back as p, or p's exact value written out in full.
            if (Parts(number.GetRawText()) is not { } sent || !(sent == Parts(p.ToString(CultureInfo.InvariantCulture)) || ExactlyEquals(sent, p)))
                return new(null, $"Jev's answer for c{i} is a number a double cannot hold without rounding");
            if (p is < 0 or > 1) return new(null, $"Jev's answer for c{i} is not a probability from 0 to 1");
            fit[i] = p;
        }
        return new(fit, null);
    }

    /// <summary>The value of a decimal number literal as its sign, its significant digits and a power of ten, so 0.50, 5e-1 and 0.5
    /// read the same; null when the exponent is past a long.</summary>
    static (bool Negative, string Digits, long Exponent)? Parts(string literal)
    {
        var negative = literal.StartsWith('-');
        var body = literal.TrimStart('-');
        var e = body.IndexOfAny(['e', 'E']);
        var exponent = 0L;
        if (e >= 0 && !long.TryParse(body[(e + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out exponent)) return null;
        var mantissa = e < 0 ? body : body[..e];
        if (mantissa.IndexOf('.') is var dot and >= 0) (mantissa, exponent) = (mantissa.Remove(dot, 1), exponent - (mantissa.Length - dot - 1));
        var digits = mantissa.TrimStart('0');
        var significant = digits.TrimEnd('0');
        return significant.Length == 0 ? (false, "0", 0) : (negative, significant, exponent + digits.Length - significant.Length);
    }

    /// <summary>Whether the literal's exact decimal value is the exact value of p: digits times a power of ten against the
    /// double's mantissa times a power of two, both scaled to whole numbers and compared, so nothing is rounded.</summary>
    static bool ExactlyEquals((bool Negative, string Digits, long Exponent) literal, double p)
    {
        var bits = BitConverter.DoubleToInt64Bits(p);
        var field = (int)((bits >> 52) & 0x7FF);
        var mantissa = new BigInteger(bits & 0xFFFFFFFFFFFFFL) + (field == 0 ? BigInteger.Zero : BigInteger.One << 52);
        if (literal.Digits == "0" || mantissa.IsZero) return literal.Digits == "0" && mantissa.IsZero;
        if (literal.Negative != bits < 0) return false;
        // A finite double is between about 1e-324 and 1.8e308, so a literal far outside is not one.
        if (literal.Exponent + literal.Digits.Length is < -330 or > 310) return false;
        var power = (field == 0 ? 1 : field) - 1075;
        var left = BigInteger.Parse(literal.Digits, CultureInfo.InvariantCulture) * BigInteger.Pow(10, (int)Math.Max(literal.Exponent, 0)) * BigInteger.Pow(2, Math.Max(-power, 0));
        var right = mantissa * BigInteger.Pow(10, (int)Math.Max(-literal.Exponent, 0)) * BigInteger.Pow(2, Math.Max(power, 0));
        return left == right;
    }
    /// <summary>The request: the model, every case in one state text, and one question per case keyed c0, c1 and so on.</summary>
    JsonObject Request(IReadOnlyList<JevCase> cases, JevQuestion question)
    {
        var state = new StringBuilder();
        var questions = new JsonObject();
        for (var i = 0; i < cases.Count; i++)
        {
            state.Append($"Case {i}\nProblem: {cases[i].Problem}\nRetrieved knowledge:\n");
            foreach (var text in cases[i].Retrieved) state.Append($"- {text}\n");
            state.Append('\n');
            questions[$"c{i}"] = new JsonObject
            {
                ["type"] = "noul",
                ["instructions"] = $"Look at case {i} only. {question.Ask}",
                ["criteria"] = new JsonObject { ["true"] = question.True, ["false"] = question.False },
            };
        }
        return new JsonObject { ["model"] = model, ["state"] = state.ToString(), ["questions"] = questions };
    }
}

/// <summary>Posts a request to Jev's web API with the key as a bearer token, and stops after a deadline.</summary>
public sealed class JevHttp : IJevTransport
{
    readonly Uri url;
    readonly int timeoutMs;

    /// <summary>A transport to url that gives up after timeoutMs.</summary>
    public JevHttp(string url, int timeoutMs) =>
        (this.url, this.timeoutMs) = (new Uri(url), timeoutMs > 0 ? timeoutMs : throw new ArgumentOutOfRangeException(nameof(timeoutMs), "is not positive"));

    /// <summary>The reply body; a reply that is not a success, or no reply by the deadline, throws.</summary>
    public string Send(string request, string key)
    {
        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        using var deadline = new CancellationTokenSource(timeoutMs);
        using var post = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(request, new UTF8Encoding(false), "application/json") };
        post.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        try
        {
            // Send returns once the headers are in, so the body is read only on success.
            using var reply = http.Send(post, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            // The status only; the body of a failed reply is never read.
            if (!reply.IsSuccessStatusCode) throw new HttpRequestException($"Jev answered {(int)reply.StatusCode}", null, reply.StatusCode);
            // The async read is the one that stops at the deadline; a blocking read of the body would wait on a stalled one.
            var body = reply.Content.ReadAsByteArrayAsync(deadline.Token).GetAwaiter().GetResult();
            using var reader = new StreamReader(new MemoryStream(body), new UTF8Encoding(false));
            return reader.ReadToEnd();
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            throw new TimeoutException($"Jev did not answer within {timeoutMs} ms");
        }
    }
}
