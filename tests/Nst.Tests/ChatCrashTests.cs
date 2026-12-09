using System.Diagnostics;
using System.Text.Json.Nodes;
using Xunit;

namespace Nst.Tests;

/// <summary>The real nst chat, in the chat tab nst up opens in the pinned Herdr, killed as a process right after its agent prompt
/// reached the producer, nst agent with a stand-in engine, and before the window saw the answer, then opened again by nst up.</summary>
[Collection(nameof(PinnedHerdr))]
public sealed class ChatCrashTests(InstalledHerdr installed) : IDisposable
{
    /// <summary>This test's own folder, deleted when the test ends.</summary>
    readonly string root = Directory.CreateTempSubdirectory("nst-test-").FullName;

    public void Dispose() => HerdrTests.Delete(root);

    string Folder(string name) => Directory.CreateDirectory(Path.Combine(root, name)).FullName;

    static int Ms => Settings.Positive("HerdrTimeoutMs");

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void A_chat_window_killed_right_after_agent_prompt_is_not_sent_again_when_nst_up_opens_it_again()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "the chat window runs on Windows only");
        var pinned = installed.Herdr;
        var (home, work, sessions, transcripts, control) = (Folder("home"), Folder("work"), Folder("sessions"), Folder("transcripts"), Folder("control"));
        var got = Path.Combine(control, "got.txt");
        // The stand-in answers only once go exists, so the window dies before any answer reaches it.
        var go = Path.Combine(control, "go.txt");
        // A stand-in engine under nst agent, the producer: it says it has no tool, writes down each message nst hands it and
        // answers it. nst agent names the session, reports the pane to Herdr and writes the transcript the chat window reads.
        var script = Path.Combine(root, "engine.ps1");
        File.WriteAllText(script, """
            param($got, $go)
            while ($null -ne ($line = [Console]::In.ReadLine())) {
                $asked = $line | ConvertFrom-Json
                if ($null -ne $asked.system) { [Console]::Out.WriteLine('{"ready":true,"tools":[]}') }
                elseif ($null -ne $asked.user -and $asked.user.StartsWith("nst opened this session")) { [Console]::Out.WriteLine('{"reply":"TOOL {\"action\":\"nst\",\"args\":[]}"}') }
                elseif ($null -ne $asked.user -and $asked.user.StartsWith("RESULT nst ")) { [Console]::Out.WriteLine('{"reply":"ready"}') }
                elseif ($null -ne $asked.user) {
                    [IO.File]::AppendAllText($got, $asked.user + "`n")
                    while (-not (Test-Path -LiteralPath $go)) { Start-Sleep -Milliseconds 100 }
                    [Console]::Out.WriteLine((@{ reply = "answer: " + $asked.user } | ConvertTo-Json -Compress))
                }
                [Console]::Out.Flush()
            }
            """);
        PinIn(pinned, home);
        var machine = AgentPanesTests.InHome(home, "MachineFile");
        Directory.CreateDirectory(Path.GetDirectoryName(machine)!);
        File.WriteAllText(machine, new JsonObject
        {
            ["AgentProgram"] = new JsonArray(Claude(), "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script, got, go),
            ["WorkFolder"] = new JsonArray(work),
            ["AgentSessionFolder"] = new JsonArray(sessions),
            ["AgentTranscriptFolder"] = new JsonArray(transcripts),
            // nst up asks for what only the owner knows before it opens the session.
            ["ProtectedRepos"] = new JsonArray(Path.Combine(home, "repo")),
            ["AiCredit"] = new JsonArray("credit"),
            ["WorkRoots"] = new JsonArray(home),
        }.ToJsonString());
        var name = AgentPanes.SessionName(work);
        const string said = "crash check one";
        string[] Got() => File.Exists(got) ? File.ReadAllLines(got) : [];
        try
        {
            AgentPanesTests.RunNst(home, root, "up");
            var producer = new HerdrAgent(pinned, name, AgentPanes.ProducerTab, new AgentFiles(sessions, transcripts));
            Assert.True(Wait.Until(producer.Running, Ms, 200), "the stand-in producer never ran");
            var chat = ChatPane(pinned, name);
            using var window = ChatProcess(pinned, name, chat);
            pinned.Run(new(name, chat), chat, said);
            // The stand-in's append holds the file open for writing; a read then is a sharing violation, which means not written yet.
            Assert.True(Wait.Until(() => { try { return Got().Length > 0; } catch (IOException) { return false; } }, Ms, 50), "the prompt never reached the stand-in producer; the chat tab shows: "
                + pinned.Read(new(name, chat), chat) + "; the producer tab shows: " + pinned.Read(new(name, ""), pinned.Agents(name)[0].Pane));
            // agent prompt reached the producer: the window dies here, before it saw the answer.
            window.Kill();
            Assert.True(window.WaitForExit(Ms), "nst chat did not die");
            var journal = Path.Combine(Path.GetDirectoryName(machine)!, name + ".chat.json");
            var tried = Assert.Single(new ChatJournal(journal).Records());
            // nst agent writes the message into its transcript as soon as it takes it, so the window may have seen it delivered.
            Assert.True(tried.State is ChatState.Typed or ChatState.Sent or ChatState.Delivered && tried.Mark >= 0, $"the journal holds {tried}");
            File.WriteAllText(go, "");

            pinned.CloseTab(new(name, ""), pinned.Tabs(name).Single(t => t.Label == AgentPanes.ChatTab).Tab);
            AgentPanesTests.RunNst(home, root, "up");
            chat = ChatPane(pinned, name);
            ChatProcess(pinned, name, chat).Dispose();
            string Shown() => pinned.Read(new(name, chat), chat);
            // nst agent wrote the message into the producer's transcript when it took it, so the window, back, finds it there.
            Assert.True(Wait.Until(() => Shown().Contains("answer: " + said), 4 * Ms, 200), "the answer never printed: " + Shown());
            // Long enough for a resend to have reached the stand-in.
            Thread.Sleep(3000);
            Assert.Equal([said], Got());
            var shown = Shown();
            Assert.Equal(1, Count(shown, "producer [1]:"));
            Assert.Equal(0, Count(shown, "nst: message 1: unknown:"));
        }
        finally { if (pinned.Running(name)) pinned.Close(new(name, "")); }
    }

    static string PinIn(Herdr pinned, string home) => AgentPanesTests.PinIn(pinned, home);

    /// <summary>Windows PowerShell under the agent program's name, which Herdr looks for in the pane before it sends a prompt.</summary>
    string Claude()
    {
        var exe = Path.Combine(Folder("bin"), "claude.exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"), exe);
        return exe;
    }

    static int Count(string text, string part) => text.Split(part).Length - 1;

    /// <summary>The root pane of the session's chat tab.</summary>
    static string ChatPane(Herdr herdr, string name)
    {
        var tab = herdr.Tabs(name).Single(t => t.Label == AgentPanes.ChatTab).Tab;
        var listed = Cli(herdr, name, "pane", "list");
        var panes = listed["result"]?["panes"] as JsonArray ?? throw new InvalidOperationException("herdr pane list answered " + listed.ToJsonString());
        return panes.Select(p => ((string?)p?["tab_id"], (string?)p?["pane_id"])).First(p => p.Item1 == tab).Item2!;
    }

    /// <summary>The nst chat process running below the chat pane's shell, once it runs.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    static Process ChatProcess(Herdr herdr, string name, string pane)
    {
        long? found = null;
        Assert.True(Wait.Until(() =>
        {
            var snapshot = ShellChildren.Snapshot();
            found = herdr.Foreground(name, pane).SelectMany(p => ShellChildren.Below(snapshot, p, ShellChildren.Born))
                .Select(id => (long?)id).FirstOrDefault(id => snapshot.Any(e => e.Id == id && e.Exe.Equals("nst.exe", StringComparison.OrdinalIgnoreCase)));
            return found is not null;
        }, Ms, 200), "nst chat never ran in the chat tab");
        return Process.GetProcessById((int)found!.Value);
    }

    /// <summary>A herdr call on the session name, its answer as JSON.</summary>
    static JsonNode Cli(Herdr herdr, string name, params string[] args)
    {
        var start = new ProcessStartInfo(herdr.Exe, ["--session", name, .. args]) { RedirectStandardOutput = true, RedirectStandardError = true };
        using var call = Process.Start(start)!;
        var said = call.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        call.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        Assert.True(call.WaitForExit(Ms), $"herdr {string.Join(' ', args)} did not exit");
        return JsonNode.Parse(said.Result)!;
    }
}
