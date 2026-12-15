using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>Puts the variables nst gives every Claude Code it starts into a folder's own Claude settings, so a Claude Code another
/// program starts there, such as the producer seat Orca opens in DJ, runs with them too, auto memory off among them.</summary>
public static class ClaudeSettings
{
    [NstAction("claude-settings", "merge the environment variables nst sets for every Claude Code it starts, such as the one that turns Claude Code's auto memory off, into the env of a folder's .claude/settings.local.json, so a Claude Code started there by another program, such as Orca, gets them too: folder is the project's folder, a full path; the file is read and merged, every other key and variable kept, made when missing; prints the file as it now stands", 3)]
    public static int Write(TextWriter output, string folder)
    {
        var root = Path.GetFullPath(folder);
        if (!Directory.Exists(root)) { output.WriteLine($"{root} is not a folder"); return 1; }
        var file = Path.Combine(root, ".claude", "settings.local.json");
        JsonObject settings;
        if (File.Exists(file))
        {
            try { settings = JsonNode.Parse(File.ReadAllText(file), documentOptions: new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject ?? new JsonObject(); }
            catch (JsonException e) { output.WriteLine($"{file} is not JSON nst can read ({e.Message}); nothing was changed"); return 1; }
        }
        else settings = new JsonObject();
        if (settings["env"] is not JsonObject env)
        {
            if (settings["env"] is not null) { output.WriteLine($"{file} holds an env that is not an object; nothing was changed"); return 1; }
            settings["env"] = env = new JsonObject();
        }
        var changed = false;
        foreach (var (name, value) in ClaudeEngine.Variables)
            if (env[name] is not JsonValue held || !held.TryGetValue<string>(out var was) || was != value) { env[name] = value; changed = true; }
        var text = settings.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";
        if (changed)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, text, new UTF8Encoding(false));
            output.WriteLine($"merged into {file}:");
        }
        else output.WriteLine($"{file} already holds them; nothing was changed:");
        output.Write(text);
        return 0;
    }
}
