using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>The model nst drives: it takes one message and gives back the model's reply, keeping the conversation between calls.</summary>
/// <remarks>The one seam between public nst and any model: nst owns the loop, the tools and their permission; an engine only answers.</remarks>
public interface IEngine : IDisposable
{
    /// <summary>Sends text as the next user message and returns the model's whole reply to it.</summary>
    string Turn(string text);

    /// <summary>Sends text with pictures as the next user message, the pictures after the text; an engine that takes no
    /// picture refuses one with an InvalidOperationException.</summary>
    string Turn(string text, IReadOnlyList<Picture> pictures) =>
        pictures.Count == 0 ? Turn(text) : throw new InvalidOperationException("this engine takes no pictures");
}

/// <summary>A picture for the model to see: its media type, such as image/png, and its bytes.</summary>
public sealed record Picture(string MediaType, byte[] Bytes);

/// <summary>Starts an engine for a session: the main session and every worker get one of their own, with the same tools.</summary>
public delegate IEngine EngineStarter(string folder);

/// <summary>An engine run as a program of its own, the machine file's AgentProgram, spoken to in JSON lines on its standard input
/// and output: nst sends {"system": prompt} once, the engine answers {"ready": true, "tools": [...]}, and then each {"user": text}
/// gets one {"reply": text} or {"error": why}.</summary>
/// <remarks>Which model answers, and how the engine logs in to it, is the engine program's business and lives outside this repository;
/// nst only checks that the engine says it has no tool of its own, so every tool the model has is nst's.</remarks>
public sealed class ProcessEngine : IEngine
{
    readonly Process process;
    readonly StreamWriter input;
    readonly StreamReader output;
    readonly StringBuilder errors = new();

    /// <summary>Starts program in folder and hands it system as the system prompt; refuses an engine that says it has tools of its own.</summary>
    public ProcessEngine(IReadOnlyList<string> program, string folder, string system)
    {
        if (program.Count == 0) throw new InvalidOperationException($"nst needs AgentProgram, the engine program that answers as the model, in this machine's file ({Settings.Value("MachineFile")})");
        var start = new ProcessStartInfo(program[0], program.Skip(1))
        {
            WorkingDirectory = folder,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        try { process = Process.Start(start) ?? throw new InvalidOperationException($"{program[0]} did not start"); }
        catch (Win32Exception e) { throw new InvalidOperationException($"the engine {program[0]} cannot start: {e.Message}", e); }
        process.ErrorDataReceived += (_, e) => { if (e.Data is { } line) lock (errors) errors.AppendLine(line); };
        process.BeginErrorReadLine();
        (input, output) = (process.StandardInput, process.StandardOutput);
        var ready = Exchange(new JsonObject { ["system"] = system });
        if (ready["ready"]?.GetValueKind() != JsonValueKind.True)
            throw new InvalidOperationException($"the engine did not say it is ready: {ready.ToJsonString()}");
        // An engine with a tool of its own would let the model act past nst, so nst does not use it.
        if (ready["tools"] is not JsonArray tools || tools.Count > 0)
            throw new InvalidOperationException($"the engine says it has tools of its own ({ready["tools"]?.ToJsonString() ?? "none named"}), so nst does not use it");
    }

    public string Turn(string text) => Turn(text, []);

    public string Turn(string text, IReadOnlyList<Picture> pictures)
    {
        var answer = Exchange(UserLine(text, pictures));
        if (answer["error"] is JsonValue error) throw new InvalidOperationException($"the engine failed: {error}");
        return answer["reply"] is JsonValue reply && reply.GetValueKind() == JsonValueKind.String ? reply.GetValue<string>()
            : throw new InvalidOperationException($"the engine answered with no reply: {answer.ToJsonString()}");
    }

    /// <summary>The engine line of a user message: {"user": text}, and with pictures an "images" list of image content blocks,
    /// each {"type": "image", "source": {"type": "base64", "media_type": ..., "data": ...}}, which the engine puts after the text.</summary>
    public static JsonObject UserLine(string text, IReadOnlyList<Picture> pictures)
    {
        var line = new JsonObject { ["user"] = text };
        if (pictures.Count > 0)
            line["images"] = new JsonArray([.. pictures.Select(p => (JsonNode)new JsonObject
            {
                ["type"] = "image",
                ["source"] = new JsonObject { ["type"] = "base64", ["media_type"] = p.MediaType, ["data"] = Convert.ToBase64String(p.Bytes) },
            })]);
        return line;
    }

    /// <summary>Writes one line and reads the engine's one JSON object back, skipping lines that are not one.</summary>
    JsonObject Exchange(JsonObject line)
    {
        try
        {
            input.WriteLine(line.ToJsonString());
            input.Flush();
        }
        catch (IOException e) { throw Stopped(e); }
        while (output.ReadLine() is { } read)
        {
            try { if (Settings.Json(read) is JsonObject answer) return answer; }
            catch (JsonException) { }
        }
        throw Stopped(null);
    }

    InvalidOperationException Stopped(Exception? inner)
    {
        string said;
        lock (errors) said = errors.ToString().Trim();
        return new($"the engine stopped before it answered{(said.Length > 0 ? ": " + said : "")}", inner);
    }

    public void Dispose()
    {
        try { input.Close(); } catch (IOException) { }
        if (!process.WaitForExit(5000)) process.Kill(entireProcessTree: true);
        process.Dispose();
    }
}
