using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>Puts the variables and the denied rules nst gives every Claude Code it starts into a folder's own Claude settings, so a
/// Claude Code another program starts there, such as the producer seat Orca opens in DJ, runs with them too: auto memory off, and
/// grep and rg refused, so it searches only with nst search and nst find.</summary>
public static class ClaudeSettings
{
    [NstAction("claude-settings", "merge the environment variables nst sets for every Claude Code it starts, such as the one that turns Claude Code's auto memory off, into the env of a folder's .claude/settings.local.json, and the permission rules it denies every Claude Code it starts, the built-in Grep tool and Bash commands that run grep, egrep, fgrep or rg, into its permissions.deny, so a Claude Code started there by another program, such as Orca, gets them too: folder is the project's folder, a full path; the file is read and merged, every other key, variable and rule kept, made when missing; prints the file as it now stands", 3)]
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
        if (settings["env"] is not null and not JsonObject) { output.WriteLine($"{file} holds an env that is not an object; nothing was changed"); return 1; }
        if (settings["permissions"] is not null and not JsonObject) { output.WriteLine($"{file} holds permissions that are not an object; nothing was changed"); return 1; }
        if (settings["permissions"] is JsonObject held && held["deny"] is not null and not JsonArray) { output.WriteLine($"{file} holds a permissions.deny that is not a list; nothing was changed"); return 1; }
        var changed = false;
        if (settings["env"] is not JsonObject env) { settings["env"] = env = new JsonObject(); changed = true; }
        foreach (var (name, value) in ClaudeEngine.Variables)
            if (env[name] is not JsonValue was || !was.TryGetValue<string>(out var text) || text != value) { env[name] = value; changed = true; }
        if (settings["permissions"] is not JsonObject permissions) { settings["permissions"] = permissions = new JsonObject(); changed = true; }
        if (permissions["deny"] is not JsonArray deny) { permissions["deny"] = deny = new JsonArray(); changed = true; }
        var rules = deny.Select(rule => rule is JsonValue value && value.TryGetValue<string>(out var text) ? text : null).ToHashSet(StringComparer.Ordinal);
        foreach (var rule in ClaudeEngine.Denied)
            if (rules.Add(rule)) { deny.Add(rule); changed = true; }
        var json = settings.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";
        if (changed)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, json, new UTF8Encoding(false));
            output.WriteLine($"merged into {file}:");
        }
        else output.WriteLine($"{file} already holds them; nothing was changed:");
        output.Write(json);
        return 0;
    }
}
