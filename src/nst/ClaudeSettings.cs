using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>Puts the variables, the denied rules and the hook nst gives every Claude Code it starts into a folder's own Claude
/// settings, so a Claude Code another program starts there, such as the producer seat Orca opens in DJ, runs with them too: auto
/// memory off, grep and rg refused, so it searches only with nst search and nst find, and his lines brought into the result of its
/// every tool call by nst heard, so a line of his reaches it whatever it is running.</summary>
public static class ClaudeSettings
{
    [NstAction("claude-settings", "merge the environment variables nst sets for every Claude Code it starts, such as the one that turns Claude Code's auto memory off, into the env of a folder's .claude/settings.local.json, the permission rules it denies every Claude Code it starts, the built-in Grep tool and Bash commands that run grep, egrep, fgrep or rg, into its permissions.deny, and a PostToolUse hook that runs nst heard after every tool call, so the lines of his that came since bring themselves into that tool's result, into its hooks, so a Claude Code started there by another program, such as Orca, gets them too: folder is the project's folder, a full path; window, a folder, has the hook read a chat window kept in nst's shape, such as skim's, instead of nst's own; the file is read and merged, every other key, variable, rule and hook kept, made when missing; prints the file as it now stands", 3)]
    public static int Write(TextWriter output, string folder, string window = "")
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
        if (settings["hooks"] is not null and not JsonObject) { output.WriteLine($"{file} holds hooks that are not an object; nothing was changed"); return 1; }
        if (settings["hooks"] is JsonObject hung && hung[PostToolUse] is not null and not JsonArray) { output.WriteLine($"{file} holds a hooks.{PostToolUse} that is not a list; nothing was changed"); return 1; }
        var changed = false;
        if (settings["env"] is not JsonObject env) { settings["env"] = env = new JsonObject(); changed = true; }
        foreach (var (name, value) in ClaudeEngine.Variables)
            if (env[name] is not JsonValue was || !was.TryGetValue<string>(out var text) || text != value) { env[name] = value; changed = true; }
        if (settings["permissions"] is not JsonObject permissions) { settings["permissions"] = permissions = new JsonObject(); changed = true; }
        if (permissions["deny"] is not JsonArray deny) { permissions["deny"] = deny = new JsonArray(); changed = true; }
        var rules = deny.Select(rule => rule is JsonValue value && value.TryGetValue<string>(out var text) ? text : null).ToHashSet(StringComparer.Ordinal);
        foreach (var rule in ClaudeEngine.Denied)
            if (rules.Add(rule)) { deny.Add(rule); changed = true; }
        if (settings["hooks"] is not JsonObject hooks) { settings["hooks"] = hooks = new JsonObject(); changed = true; }
        if (hooks[PostToolUse] is not JsonArray after) { hooks[PostToolUse] = after = new JsonArray(); changed = true; }
        changed |= Hook(after, HeardCommand(window));
        var json = settings.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\n";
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

    /// <summary>The hook event that runs after every tool call, whose hook output Claude Code puts beside the tool's result.</summary>
    const string PostToolUse = "PostToolUse";

    /// <summary>The most seconds Claude Code gives the hook before it goes on without it.</summary>
    const int HookSeconds = 5;

    /// <summary>The hook's command: nst heard, on the PATH nst install puts it on, with the window given, in forward slashes so the
    /// shell Claude Code runs hooks in, Git Bash or another, reads it the same.</summary>
    public static string HeardCommand(string window) =>
        $"nst {Heard.Action}" + (window.Trim().Length > 0 ? $" \"{Path.GetFullPath(Settings.Full(window.Trim())).Replace('\\', '/')}\"" : "");

    /// <summary>Puts the hook that runs command after every tool call into the PostToolUse list: a hook of nst heard already there takes
    /// command, as when the window changed, and with none, one is added; true when the list changed.</summary>
    static bool Hook(JsonArray after, string command)
    {
        foreach (var group in after.OfType<JsonObject>())
            foreach (var hook in (group["hooks"] as JsonArray ?? []).OfType<JsonObject>())
            {
                if ((string?)hook["command"] is not { } held || !Ours(held)) continue;
                if (held == command) return false;
                hook["command"] = command;
                return true;
            }
        after.Add(new JsonObject
        {
            ["matcher"] = "*",
            ["hooks"] = new JsonArray(new JsonObject { ["type"] = "command", ["command"] = command, ["timeout"] = HookSeconds }),
        });
        return true;
    }

    /// <summary>Whether a hook's command is the one claude-settings writes: nst heard, with or without a window.</summary>
    static bool Ours(string command) => command.Trim() is var c && (c == $"nst {Heard.Action}" || c.StartsWith($"nst {Heard.Action} ", StringComparison.Ordinal));
}
