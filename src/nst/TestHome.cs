using System.Text;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>Runs one nst action with a test home, so an action that reads or writes the owner's decision list, such as
/// draft-request, tick or settle-ticked, is seen working on a copy of that list and never on his own.</summary>
/// <remarks>The test home is a folder that stands for both the user's home and the Home repository: its .nst/machine.json is the
/// machine file with Home set to the folder, and its copy of the decision list sits where Home's list would. Both are made on the
/// first run and kept, so a tick made in one run is there for settle-ticked in the next. Only nst reads the test home: git and gh
/// keep the user's own, so a pushed branch or an opened PR is real.</remarks>
public static class TestHome
{
    [NstAction("test-home", "run one nst action with folder as a test home, so the decision list it reads and writes is a copy under that folder, never the owner's own: the first run makes the folder's .nst/machine.json, this machine's file with Home set to the folder, and copies the owner's decision list into it, and later runs keep both, so a tick made in one run is there for the next; action is the action's name and args every arg after it, any number, passed on to it as given, so an action of five or more, such as order, runs there too; git and gh run as always, so a pushed branch or an opened PR is real", 3)]
    public static int Run(TextWriter output, string folder, string action, params string[] args)
    {
        if (Environment.GetEnvironmentVariable(Settings.TestHomeVariable) is { Length: > 0 } already) { output.WriteLine($"nst: this nst already runs with the test home {already}; call the action itself"); return 1; }
        if (action == "test-home" || Harness.HarnessOnly.Contains(action)) { output.WriteLine($"nst: {action} runs the harness or a test home itself, so it is not run with a test home"); return 1; }
        if (folder.Trim().Length == 0) { output.WriteLine("nst: give the test home's folder"); return 1; }
        var home = Path.GetFullPath(folder);
        var ownList = Recall.DecisionList();
        var ownHome = AgentPanes.Home(Settings.Machine(), Environment.CurrentDirectory);
        if (Same(home, Settings.Home) || Same(home, ownHome) || ownList.StartsWith(Path.TrimEndingDirectorySeparator(home) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            output.WriteLine($"nst: {home} holds the owner's own home or decision list; give a folder of its own");
            return 1;
        }
        var list = Path.GetFullPath(Path.Combine(home, Settings.Value("HomeWiki"), Settings.Value("DecisionList")));
        Make(home, list, ownList);
        // An empty arg at the end is left out, as when the four fixed args stood empty for those not given.
        var given = new List<string>(args);
        while (given.Count > 0 && given[^1].Length == 0) given.RemoveAt(given.Count - 1);
        var program = AgentPanes.NstProgram([action, .. given]);
        var env = new Dictionary<string, string?> { [Settings.TestHomeVariable] = home };
        var (code, said, error) = Proc.Run(program[0], program.Skip(1).ToList(), Environment.CurrentDirectory, Settings.Positive("EngineToolTimeoutMs"), new UTF8Encoding(false), env);
        output.WriteLine($"nst ran {action} with the test home {home}, whose decision list is {list}:");
        foreach (var line in (said + error).TrimEnd().ReplaceLineEndings("\n").Split('\n')) output.WriteLine(line);
        return code;
    }

    /// <summary>Makes the test home's machine file, this machine's file with Home set to the test home, and its copy of the owner's
    /// decision list, each only when it is missing, so a test home keeps what earlier runs did to it.</summary>
    static void Make(string home, string list, string ownList)
    {
        var file = Settings.Value("MachineFile");
        var machine = Path.GetFullPath(Path.Combine(home, file.TrimStart('~', '/', '\\')));
        if (!File.Exists(machine))
        {
            var own = Settings.Full(file);
            var keys = File.Exists(own) && Settings.Json(File.ReadAllText(own)) is JsonObject read ? read : [];
            keys[MachineSetup.HomeKey] = new JsonArray(home);
            // As nst install and nst up write it into his file when it is missing, so a test home sees the same routing.
            if (!keys.ContainsKey(MachineSetup.ToolRepositoriesKey) && MachineSetup.ToolDefault() is { } tools)
                keys[MachineSetup.ToolRepositoriesKey] = new JsonArray([.. tools.Select(t => JsonValue.Create(t))]);
            Directory.CreateDirectory(Path.GetDirectoryName(machine)!);
            File.WriteAllText(machine, keys.ToJsonString(new() { WriteIndented = true }), new UTF8Encoding(false));
        }
        if (!File.Exists(list))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(list)!);
            File.Copy(ownList, list);
        }
    }

    static bool Same(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);
}
