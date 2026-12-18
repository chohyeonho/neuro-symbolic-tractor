using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>Runs Claude Code once, non-interactive, in a test folder, so a check that needs a live Claude Code, such as whether a folder's
/// settings deny grep or bring his lines into a tool's result, goes through one nst action and never through a hand-made build.</summary>
/// <remarks>It starts claude as the engine does, with the variables and the denied rules every Claude Code nst starts gets, and with
/// Claude Code's shell and file tools and the folder's project and local settings, since those are what such a check looks at; its permission
/// mode lets it read and edit files only inside the folder, and a Bash call no setting allows is refused, so the run can touch
/// nothing outside the folder. Only a test home, a folder under one, or a scratch folder under Home's tmp is taken.</remarks>
public static class EngineCheck
{
    /// <summary>The models a check may run on, the cheapest first, which is the one taken when none is given.</summary>
    static readonly string[] Models = ["haiku", "sonnet", "opus"];

    /// <summary>The Claude Code tools a check gets: the shell and the file tools, which a folder's settings and hooks are seen on,
    /// and none that reaches past the machine, starts another agent or schedules work, such as WebSearch, Task or CronCreate.</summary>
    static readonly string[] Tools = ["Bash", "Read", "Edit", "Write", "Glob", "Grep"];

    /// <summary>The flags of a check besides the model: one prompt read from standard input, every stream event printed, the shell and
    /// file tools only, the folder's
    /// project and local settings and no other, no MCP server, no slash command, the rules nst denies every Claude Code, and the
    /// permission mode that edits files in the folder without asking and refuses whatever no setting allows.</summary>
    public static IReadOnlyList<string> Flags(string model) =>
    [
        "--model", model, "-p", "--output-format", "stream-json", "--verbose",
        "--tools", string.Join(',', Tools), "--setting-sources", "project,local", "--strict-mcp-config", "--disable-slash-commands",
        "--permission-mode", "acceptEdits", "--disallowedTools", .. ClaudeEngine.Denied,
    ];

    [NstAction("engine-check", "start Claude Code once, non-interactive, in folder, with the variables and denied rules nst gives every Claude Code it starts, its shell and file tools (Bash, Read, Edit, Write, Glob, Grep) and the folder's project and local settings, such as those claude-settings writes, and a permission mode that reads and edits files only inside the folder, and print its exit code and its full output, stream events included, so a check that needs a live Claude Code, such as a hook or a denied rule, runs through nst and never through a build: folder is a test home, a folder under one, or a scratch folder under Home's tmp, any other refused; prompt is what it is asked; model is haiku when left out, or sonnet or opus; a run past EngineCheckTimeoutMs is ended and its output so far printed", 3)]
    public static int Run(TextWriter output, string folder, string prompt, string model = "")
    {
        model = model.Trim().Length == 0 ? Models[0] : model.Trim().ToLowerInvariant();
        if (!Models.Contains(model)) { output.WriteLine($"nst: model {model} is not one a check runs on; give {string.Join(", ", Models)}"); return 1; }
        if (prompt.Trim().Length == 0) { output.WriteLine("nst: give the prompt Claude Code is asked"); return 1; }
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder.Trim().Length > 0 ? folder : "."));
        if (!Directory.Exists(root)) { output.WriteLine($"nst: {root} is not a folder"); return 1; }
        var machine = Settings.Machine();
        if (Refused(root, machine) is { } why) { output.WriteLine($"nst: {root} {why}"); return 1; }
        if (MachineSetup.Engine(machine, sonnet: false) is not { Count: > 0 } program)
        {
            output.WriteLine($"nst needs AgentProgram, claude and any model flags, in this machine's file ({Settings.Value("MachineFile")})");
            return 1;
        }
        var limit = Settings.Positive("EngineCheckTimeoutMs");
        var args = Flags(model);
        var start = new ProcessStartInfo(program[0])
        {
            WorkingDirectory = root,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        foreach (var (name, value) in ClaudeEngine.Variables) start.Environment[name] = value;
        Process process;
        try { process = Process.Start(start) ?? throw new InvalidOperationException($"{program[0]} did not start"); }
        catch (Win32Exception e) { output.WriteLine($"nst: {program[0]} cannot start: {e.Message}"); return 1; }
        using (process)
        {
            var said = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            // The prompt goes on standard input, so no prompt is read as a flag and none outgrows a Windows command line.
            try { process.StandardInput.Write(prompt); process.StandardInput.Close(); }
            catch (IOException) { }
            var ended = process.WaitForExit(limit);
            if (!ended) process.Kill(entireProcessTree: true);
            Task.WaitAll([said, errors], DrainMs);
            var text = (said.IsCompletedSuccessfully ? said.Result : "") + (errors.IsCompletedSuccessfully ? errors.Result : "");
            output.WriteLine($"nst ran {program[0]} {string.Join(' ', args.Select(Shown))} in {root}, the prompt on its standard input:");
            output.WriteLine(ended ? $"exit code {process.ExitCode}" : $"ended at the time limit of {limit} ms, before it exited; its output so far:");
            foreach (var line in text.TrimEnd().ReplaceLineEndings("\n").Split('\n')) output.WriteLine(line);
            return ended ? process.ExitCode : 1;
        }
    }

    /// <summary>How long the output of a run that ended may still take to arrive.</summary>
    const int DrainMs = 5000;

    /// <summary>An argument as the run's first line shows it, quoted when it holds a space or is empty.</summary>
    static string Shown(string arg) => arg.Length == 0 || arg.Any(char.IsWhiteSpace) ? $"\"{arg}\"" : arg;

    /// <summary>Why a check may not run in root, or null when it may: root is a test home or a folder under one, or a folder under
    /// Home's tmp, so a check never runs in the owner's own folders with the edits its permission mode allows.</summary>
    public static string? Refused(string root, IReadOnlyDictionary<string, IReadOnlyList<string>> machine)
    {
        var scratch = Path.Combine(AgentPanes.Home(machine, Environment.CurrentDirectory), "tmp");
        if (Under(root, scratch)) return null;
        for (var dir = new DirectoryInfo(root); dir is not null; dir = dir.Parent)
            if (TestHomeAt(dir.FullName)) return null;
        return $"is neither a test home, a folder under one, nor a scratch folder under {scratch}; a check runs only there";
    }

    /// <summary>Whether folder is a test home: its machine file, where nst test-home makes one, names folder itself as Home.</summary>
    static bool TestHomeAt(string folder)
    {
        var file = Path.Combine(folder, Settings.Value("MachineFile").TrimStart('~', '/', '\\'));
        if (!File.Exists(file)) return false;
        try
        {
            return Settings.Json(File.ReadAllText(file)) is JsonObject keys && keys[MachineSetup.HomeKey] is JsonArray { Count: 1 } homes
                && homes[0] is JsonValue home && home.TryGetValue<string>(out var path) && Path.IsPathFullyQualified(path) && Same(path, folder);
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Whether path lies inside folder, folder itself left out.</summary>
    static bool Under(string path, string folder) =>
        Path.GetFullPath(path).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    static bool Same(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);
}
