using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>Starts this machine's session program in the permission mode the settings name, with nst guard as its PreToolUse hook.</summary>
public static class Launch
{
    /// <summary>The arguments for the session program; nst is the program and leading arguments that run nst itself.</summary>
    public static List<string> Arguments(IReadOnlyList<string> nst, IReadOnlyList<string> passed)
    {
        var hook = new JsonObject
        {
            ["type"] = "command",
            ["command"] = nst[0],
            ["args"] = new JsonArray([.. nst.Skip(1).Select(a => JsonValue.Create(a)), JsonValue.Create("guard")]),
        };
        var settings = new JsonObject
        {
            ["hooks"] = new JsonObject
            {
                ["PreToolUse"] = new JsonArray(new JsonObject { ["matcher"] = "Bash|PowerShell", ["hooks"] = new JsonArray(hook) }),
            },
        };
        return ["--permission-mode", Settings.Value("PermissionMode"), "--settings", settings.ToJsonString(), .. passed];
    }

    public static int Run(IReadOnlyList<string> passed)
    {
        if (!Settings.Machine().TryGetValue("SessionProgram", out var program) || program.Count == 0)
        {
            Console.Error.WriteLine($"nst needs SessionProgram in this machine's file ({Settings.Value("MachineFile")}).");
            return 1;
        }
        var start = new ProcessStartInfo(program[0], Arguments([Environment.ProcessPath!], passed));
        // Ctrl+C belongs to the session; nst keeps waiting for it to end.
        Console.CancelKeyPress += (_, e) => e.Cancel = true;
        try
        {
            using var session = Process.Start(start)!;
            session.WaitForExit();
            return session.ExitCode;
        }
        catch (Win32Exception e)
        {
            Console.Error.WriteLine($"nst could not start {program[0]}: {e.Message}");
            return 1;
        }
    }
}
