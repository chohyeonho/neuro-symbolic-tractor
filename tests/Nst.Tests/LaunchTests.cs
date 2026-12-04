using System.Diagnostics;
using System.Text.Json.Nodes;
using Xunit;

namespace Nst.Tests;

public class LaunchTests
{
    [Fact]
    public void The_session_runs_in_the_set_mode_and_its_hook_refuses_a_destructive_call()
    {
        var dotnet = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet";
        var args = Launch.Arguments([dotnet, typeof(Settings).Assembly.Location], ["--model", "opus"]);

        Assert.Equal(["--permission-mode", Settings.Value("PermissionMode")], args[..2]);
        Assert.Equal(["--model", "opus"], args[^2..]);
        var entry = JsonNode.Parse(args[args.IndexOf("--settings") + 1])!["hooks"]!["PreToolUse"]![0]!;
        Assert.Equal("Bash|PowerShell", (string?)entry["matcher"]);

        // Runs the hook exactly as the session program would, with nst as a separate process.
        var hook = entry["hooks"]![0]!;
        var start = new ProcessStartInfo((string)hook["command"]!, hook["args"]!.AsArray().Select(a => (string)a!))
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
        };
        using var nst = Process.Start(start)!;
        nst.StandardInput.Write(new JsonObject
        {
            ["tool_name"] = "Bash",
            ["tool_input"] = new JsonObject { ["command"] = "git reset --hard" },
            ["cwd"] = Path.GetTempPath(),
        }.ToJsonString());
        nst.StandardInput.Close();
        var decision = JsonNode.Parse(nst.StandardOutput.ReadToEnd())!["hookSpecificOutput"]!;
        nst.WaitForExit();

        Assert.Equal(0, nst.ExitCode);
        Assert.Equal("deny", (string?)decision["permissionDecision"]);
    }
}
