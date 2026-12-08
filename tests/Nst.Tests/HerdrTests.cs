using System.IO.Compression;
using System.Security.Cryptography;
using Xunit;

namespace Nst.Tests;

/// <summary>Herdr is the terminal layer: nst installs only pinned bytes, and opens, reads and closes sessions a consumer works in.</summary>
public sealed class HerdrTests(InstalledHerdr installed) : IDisposable, IClassFixture<InstalledHerdr>
{
    /// <summary>This test's own folder, deleted when the test ends.</summary>
    readonly string root = Directory.CreateTempSubdirectory("nst-test-").FullName;

    public void Dispose() => Delete(root);

    /// <summary>Deletes dir, trying again for a few seconds while a pane's shell that just ended still holds it.</summary>
    internal static void Delete(string dir)
    {
        if (Wait.Until(() => TryDelete(dir), 5000, 200)) return;
        Directory.Delete(dir, recursive: true); // still held: this throws the reason
    }

    static bool TryDelete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    string Temp() => Path.Combine(root, Guid.NewGuid().ToString("N"));

    static byte[] Zip(string entry, string text)
    {
        using var zip = new MemoryStream();
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
        using (var writer = new StreamWriter(archive.CreateEntry(entry).Open())) writer.Write(text);
        return zip.ToArray();
    }

    static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    [Fact]
    public void Refuses_an_asset_whose_sha256_is_not_the_pinned_one()
    {
        var dir = Temp();
        Assert.StartsWith("refused herdr-linux-x86_64", Herdr.Place([1, 2, 3], "herdr-linux-x86_64", new string('0', 64), dir));
        Assert.False(Directory.Exists(dir));
    }

    [Fact]
    public void Refuses_a_pinned_asset_that_holds_no_herdr()
    {
        var bytes = Zip("nested/herdr.exe", "x");
        var dir = Temp();
        Assert.Contains("holds no", Herdr.Place(bytes, "herdr-windows-x86_64.zip", Sha(bytes), dir));
        Assert.False(Directory.Exists(dir));
    }

    [Fact]
    public void Replaces_an_installed_herdr_that_was_damaged_or_whose_pin_changed()
    {
        var exe = OperatingSystem.IsWindows() ? "herdr.exe" : "herdr";
        var asset = OperatingSystem.IsWindows() ? "herdr-windows-x86_64.zip" : "herdr-linux-x86_64";
        byte[] Asset(string text) => OperatingSystem.IsWindows() ? Zip(exe, text) : System.Text.Encoding.UTF8.GetBytes(text);
        var (first, second, dir) = (Asset("first"), Asset("second"), Temp());
        Assert.Null(Herdr.Repair(dir, asset, Sha(first), () => first));
        Assert.Null(Herdr.Repair(dir, asset, Sha(first), () => throw new InvalidOperationException("an intact install is downloaded again")));
        File.WriteAllText(Path.Combine(dir, exe), "");
        Assert.Null(Herdr.Repair(dir, asset, Sha(first), () => first));
        Assert.Equal("first", File.ReadAllText(Path.Combine(dir, exe)));
        Assert.Null(Herdr.Repair(dir, asset, Sha(second), () => second));
        Assert.Equal("second", File.ReadAllText(Path.Combine(dir, exe)));
    }

    [Fact]
    public void Refuses_to_replace_an_install_in_use_and_leaves_it_whole()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "only Windows keeps a folder whose exe is open from moving");
        var (first, second, dir) = (Zip("herdr.exe", "first"), Zip("herdr.exe", "second"), Temp());
        Assert.Null(Herdr.Place(first, "herdr-windows-x86_64.zip", Sha(first), dir));
        using (File.Open(Path.Combine(dir, "herdr.exe"), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Contains("in use", Herdr.Place(second, "herdr-windows-x86_64.zip", Sha(second), dir));
        Assert.True(Herdr.Intact(dir, Sha(first)));
        Assert.Equal([dir], Directory.GetDirectories(root));
    }

    [Fact]
    public void Names_a_missing_herdr_as_the_reason_a_session_cannot_open()
    {
        var missing = Path.Combine(Temp(), "herdr.exe");
        Assert.Contains(missing, Assert.Throws<InvalidOperationException>(() => new Herdr(missing, 1000).Open(root)).Message);
        // An install that is not intact is never run; a pin is given so a host nothing is pinned for answers the same.
        Assert.Contains("herdr-install", Assert.Throws<InvalidOperationException>(() => Herdr.PinnedIn(Temp(), ("herdr-test", new string('0', 64)))).Message);
    }

    /// <summary>A stand-in herdr in dir that answers each call, named by its two words, with the next of its answers, then
    /// keeps the last; any other call answers {}. Each call's two words are added to calls.txt.</summary>
    static Herdr Fake(string dir, Dictionary<string, string[]> answers)
    {
        var win = OperatingSystem.IsWindows();
        var script = new System.Text.StringBuilder(win ? "@echo off\r\necho %3 %4>> \"%~dp0calls.txt\"\r\n" : "#!/bin/sh\nd=$(dirname \"$0\")\necho \"$3 $4\" >> \"$d/calls.txt\"\n");
        foreach (var (call, said) in answers)
            for (var i = 0; i < said.Length; i++)
            {
                var (mark, last) = ($"{call.Replace(' ', '-')}-{i}", i == said.Length - 1);
                script.Append(win
                    ? $"if \"%3 %4\"==\"{call}\" {(last ? "" : $"if not exist \"%~dp0{mark}\" ")}(type nul> \"%~dp0{mark}\" & echo {said[i]}& exit /b 0)\r\n"
                    : $"if [ \"$3 $4\" = \"{call}\" ]{(last ? "" : $" && [ ! -e \"$d/{mark}\" ]")}; then touch \"$d/{mark}\"; echo '{said[i]}'; exit 0; fi\n");
            }
        script.Append(win ? "echo {}\r\n" : "echo '{}'\n");
        Directory.CreateDirectory(dir);
        var exe = Path.Combine(dir, win ? "herdr.cmd" : "herdr");
        File.WriteAllText(exe, script.ToString());
        if (!win) File.SetUnixFileMode(exe, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return new(exe, 5000);
    }

    [Fact]
    public void Deletes_a_session_that_did_not_stop_and_throws_the_first_failure()
    {
        var dir = Temp();
        var herdr = Fake(dir, new() { ["session stop"] = ["{\"stopped\":false}"], ["session delete"] = ["{\"error\":\"busy\"}"] });
        Assert.Contains("did not stop", Assert.Throws<InvalidOperationException>(() => herdr.Close(new("s", "p"))).Message);
        Assert.Contains("session delete", File.ReadAllText(Path.Combine(dir, "calls.txt")));
    }

    [Fact]
    public void Waits_for_the_pane_shell_while_a_profile_program_holds_the_foreground()
    {
        var dir = Temp();
        static string Info(int pid, string argv0) => $"{{\"result\":{{\"process_info\":{{\"shell_pid\":7,\"foreground_processes\":[{{\"pid\":{pid},\"argv0\":\"{argv0}\"}}]}}}}}}";
        var herdr = Fake(dir, new() { ["pane process-info"] = [Info(9, "starship"), Info(7, "-bash")] });
        Assert.Equal("bash", herdr.PaneShell(new("s", "p")));
        Assert.Equal(2, File.ReadAllLines(Path.Combine(dir, "calls.txt")).Count(l => l.Trim() == "pane process-info"));
    }

    [Fact]
    public void Opens_reads_and_closes_a_session_through_the_pinned_herdr()
    {
        var herdr = installed.Herdr;
        var session = herdr.Open(root);
        try
        {
            Assert.True(herdr.Running(session.Name));
            herdr.Read(session);
        }
        finally { herdr.Close(session); }
        Assert.False(herdr.Running(session.Name));
    }

    [Theory]
    [InlineData("powershell", "")]
    [InlineData("powershell", "say \"hi\"")]
    [InlineData("pwsh", "C:\\a b\\")]
    [InlineData("cmd", "%PATH%")]
    [InlineData("nu", "status")]
    [InlineData("bash", "a\nexit")]
    [InlineData("sh", "a\rb")]
    [InlineData("pwsh", "a\tb")]
    [InlineData("fish", "\u001b[2J")]
    [InlineData("zsh", "a\u0007")]
    [InlineData("cmd", "wow!")]
    public void Refuses_a_consumer_argument_the_pane_shell_would_not_pass_unchanged(string shell, string argument) =>
        Assert.Throws<InvalidOperationException>(() => ConsumerSession.Line(shell, ["git", argument]));

    [Fact]
    public void Quotes_a_consumer_argument_for_fish_with_its_own_escapes() =>
        Assert.Equal(@"'git' 'it\'s \\ here'", ConsumerSession.Line("fish", ["git", @"it's \ here"]));

    [Fact]
    public void Doubles_every_single_quote_powershell_reads_including_the_typographic_ones() =>
        Assert.Equal("& 'git' 'it’’s ‘‘a‚‚ ‛‛b'''", ConsumerSession.Line("powershell", ["git", "it’s ‘a‚ ‛b'"]));

    [Fact]
    public void Tells_git_bash_and_msys2_to_leave_path_like_arguments_alone() =>
        Assert.Equal(ConsumerSession.NoPathConversion + "'git' '--prefix=/opt'", ConsumerSession.Line("bash", ["git", "--prefix=/opt"]));

    /// <summary>Elements each shell gets wrong when quoted wrong: quotes of every kind, backslash, $, backtick, ! and a POSIX path.</summary>
    static readonly string[] Hard = ["it's", "a\\b", "$HOME", "`date`", "it’s ‘a‚ ‛b", "x!y", "/opt/x", "a b"];

    /// <summary>How this host runs a script in shell, or null when it has no such shell.</summary>
    static string[]? Runner(string shell, string script)
    {
        var gitBash = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git", "bin", "bash.exe");
        return shell switch
        {
            "powershell" when OperatingSystem.IsWindows() => ["powershell", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script],
            "cmd" when OperatingSystem.IsWindows() => ["cmd", "/d", "/c", script],
            "bash" when OperatingSystem.IsWindows() => File.Exists(gitBash) ? [gitBash, script] : null,
            "bash" => File.Exists("/bin/bash") ? ["/bin/bash", script] : null,
            _ => null,
        };
    }

    /// <summary>Whether a program of this name is in a folder on PATH.</summary>
    static bool OnPath(string name) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Any(d => File.Exists(Path.Combine(d, name)) || File.Exists(Path.Combine(d, name + ".exe")));

    /// <summary>A git config value as raw UTF-8, whatever the console's code page.</summary>
    static string ConfigValue(string file, string key)
    {
        var start = new System.Diagnostics.ProcessStartInfo("git", ["config", "--file", file, "--get", key])
            { RedirectStandardOutput = true, StandardOutputEncoding = System.Text.Encoding.UTF8 };
        using var git = System.Diagnostics.Process.Start(start)!;
        var value = git.StandardOutput.ReadToEnd();
        git.WaitForExit();
        return value.TrimEnd('\n', '\r');
    }

    [Theory]
    [InlineData("powershell")]
    [InlineData("cmd")]
    [InlineData("bash")]
    public void Passes_every_hard_argument_whole_through_each_shell_on_this_host(string shell)
    {
        Assert.SkipUnless(OnPath("git"), "this host has no git on PATH");
        var dir = Temp();
        Directory.CreateDirectory(dir);
        var cfg = Path.Combine(dir, "probe.cfg");
        // cmd refuses ! (delayed expansion may be on), so it gets every other element.
        var values = Hard.Where(v => shell != "cmd" || !v.Contains('!')).ToList();
        var lines = values.Select((v, i) => ConsumerSession.Line(shell, ["git", "config", "--file", cfg, $"nst.v{i}", v])).ToList();
        var script = Path.Combine(dir, shell switch { "powershell" => "probe.ps1", "cmd" => "probe.cmd", _ => "probe.sh" });
        if (shell == "cmd") lines.Insert(0, "@chcp 65001 >nul");
        File.WriteAllText(script, string.Join(shell == "bash" ? "\n" : "\r\n", lines) + "\n", new System.Text.UTF8Encoding(shell == "powershell"));
        Assert.SkipWhen(Runner(shell, script) is null, $"this host has no {shell}");
        var run = Runner(shell, script)!;
        var (code, o, e) = Proc.Run(run[0], run[1..], dir, 60000);
        Assert.True(code == 0, o + e);
        for (var i = 0; i < values.Count; i++) Assert.Equal(values[i], ConfigValue(cfg, $"nst.v{i}"));
    }

    [Fact]
    public void Starts_a_consumer_program_in_its_pane_with_every_argument_whole()
    {
        var herdr = installed.Herdr;
        // git prints "nst.probe a b" only when "nst.probe=a b" arrived as one argument; the typed line never holds those words.
        string[] said = ["nst.probe a b", "nst.quote it’s ‘a‚ ‛b'", "nst.shell $HOME `x` a\\b"];
        var (session, _) = new ConsumerSession(herdr).Start(["git", "-c", "nst.probe=a b", "-c", "nst.quote=it’s ‘a‚ ‛b'",
            "-c", "nst.shell=$HOME `x` a\\b", "config", "--get-regexp", "nst"], root);
        try
        {
            Wait.Until(() => said.All(herdr.Read(session).Contains), int.Parse(Settings.Value("HerdrTimeoutMs")), 200);
            var shown = herdr.Read(session);
            Assert.All(said, s => Assert.Contains(s, shown));
            Assert.True(herdr.Running(session.Name));
        }
        finally { herdr.Close(session); }
    }

    [Fact]
    public void Names_the_herdr_call_whose_answer_lacks_a_field()
    {
        var herdr = Fake(Temp(), new() { ["session list"] = ["{\"sessions\":[{\"name\":\"s\"}]}"] });
        var thrown = Assert.Throws<InvalidOperationException>(() => herdr.Running("s"));
        Assert.Contains("session list", thrown.Message);
        Assert.Contains("running", thrown.Message);
    }

    [Fact]
    public void Asks_a_herdr_server_that_just_started_again_until_it_answers()
    {
        var herdr = Fake(Temp(), new() { ["session list"] = ["{\"error\":\"starting\"}", "{\"sessions\":[{\"name\":\"s\",\"running\":true}]}"] });
        Assert.True(Wait.Until(() => herdr.Running("s"), 5000));
    }

    [Theory]
    [InlineData("session list", "{\"sessions\":[{\"running\":true}]}", "name")]
    [InlineData("session stop", "{}", "stopped")]
    public void Names_the_field_missing_from_a_session_list_or_stop_answer(string call, string answer, string field)
    {
        var herdr = Fake(Temp(), new() { [call] = [answer] });
        var thrown = Assert.Throws<InvalidOperationException>(() => { if (call == "session list") herdr.Running("s"); else herdr.Close(new("s", "p")); });
        Assert.Contains(call, thrown.Message);
        Assert.Contains(field, thrown.Message);
    }

    [Fact]
    public void Hands_each_ask_only_the_time_left_so_a_hanging_ask_ends_near_the_deadline()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.False(Wait.Until(ms => { Thread.Sleep(ms); return false; }, 1000));
        Assert.True(clock.ElapsedMilliseconds < 1000 + Wait.MinAskMs + 400, $"{clock.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void Names_the_last_failure_when_a_wait_runs_out()
    {
        var asks = 0;
        var thrown = Assert.Throws<InvalidOperationException>(() =>
            Wait.For(_ => ++asks == 1 ? throw new InvalidOperationException("server not up yet") : false, 300, "session s did not start"));
        Assert.Contains("session s did not start", thrown.Message);
        Assert.Contains("server not up yet", thrown.Message);
    }

    [Fact]
    public void Names_the_url_of_a_failed_download()
    {
        // A port just freed has nobody listening on it.
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var url = $"http://127.0.0.1:{port}/herdr";
        Assert.Contains(url, Assert.Throws<InvalidOperationException>(() => Herdr.Download(url)).Message);
    }

    [Fact]
    public void Names_a_malformed_release_url() =>
        Assert.Contains("http://[bad/herdr", Assert.Throws<InvalidOperationException>(() => Herdr.Download("http://[bad/herdr")).Message);
}

/// <summary>The pinned Herdr, installed once into a temp folder for the tests that run it, and deleted after them.</summary>
public sealed class InstalledHerdr : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("nst-herdr-").FullName;
    readonly Lazy<Herdr> herdr;

    public InstalledHerdr() => herdr = new(() =>
        Herdr.InstallIn(TextWriter.Null, root) == 0 ? Herdr.PinnedIn(root) : throw new InvalidOperationException("the pinned Herdr did not install"));

    /// <summary>The installed Herdr, downloaded on first use.</summary>
    public Herdr Herdr => herdr.Value;

    public void Dispose() => HerdrTests.Delete(root);
}
