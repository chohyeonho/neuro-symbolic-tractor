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
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    string Temp() => Path.Combine(root, Guid.NewGuid().ToString("N"));

    static byte[] Zip(string entry, string text) => Zip((entry, text));

    static byte[] Zip(params (string Entry, string Text)[] files)
    {
        using var zip = new MemoryStream();
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (entry, text) in files)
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
    public void Refuses_with_the_reason_when_the_disk_will_not_take_the_install()
    {
        var bytes = Zip("herdr.exe", "x");
        var blocker = Temp();
        File.WriteAllText(blocker, "a file where the install folder's parent should be");
        var refusal = Herdr.Place(bytes, "herdr-windows-x86_64.zip", Sha(bytes), Path.Combine(blocker, "version"));
        Assert.StartsWith("refused herdr-windows-x86_64.zip: it could not be placed in", refusal);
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
    public void Replaces_an_install_whose_conpty_files_were_deleted_or_damaged_beside_an_intact_exe()
    {
        // Herdr on Windows checks the ConPTY files it ships when it opens a pane, so a missing or changed one breaks every session.
        var exe = OperatingSystem.IsWindows() ? "herdr.exe" : "herdr";
        var bytes = Zip((exe, "exe"), ("conpty/conpty.dll", "dll"), ("conpty/x64/OpenConsole.exe", "host"));
        var (dir, asset, pin) = (Temp(), "herdr-windows-x86_64.zip", Sha(bytes));
        string Host() => Path.Combine(dir, "conpty", "x64", "OpenConsole.exe");
        Assert.Null(Herdr.Repair(dir, asset, pin, () => bytes));

        File.Delete(Host());
        Assert.Null(Herdr.Repair(dir, asset, pin, () => bytes));
        Assert.Equal("host", File.ReadAllText(Host()));

        File.WriteAllText(Host(), "damaged");
        Assert.Null(Herdr.Repair(dir, asset, pin, () => bytes));
        Assert.Equal("host", File.ReadAllText(Host()));

        File.WriteAllText(Path.Combine(dir, "conpty", "conpty.dll"), "damaged");
        Assert.Null(Herdr.Repair(dir, asset, pin, () => bytes));
        Assert.Equal("dll", File.ReadAllText(Path.Combine(dir, "conpty", "conpty.dll")));

        // A file the asset did not place, such as a server's log beside the exe, leaves the install intact.
        File.WriteAllText(Path.Combine(dir, "s.server.log"), "said");
        Assert.Null(Herdr.Repair(dir, asset, pin, () => throw new InvalidOperationException("an intact install is downloaded again")));
    }

    /// <summary>An install an earlier herdr-install placed, stamped with the pin and the exe's own SHA-256 alone, as
    /// the owner's install of the pinned version is.</summary>
    string EarlierInstall(string exeText, out string pin)
    {
        var exe = OperatingSystem.IsWindows() ? "herdr.exe" : "herdr";
        var home = Directory.CreateDirectory(Path.Combine(Temp(), Settings.Value("HerdrVersion"))).FullName;
        File.WriteAllText(Path.Combine(home, exe), exeText);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(Path.Combine(home, exe), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Directory.CreateDirectory(Path.Combine(home, "conpty"));
        File.WriteAllText(Path.Combine(home, "conpty", "conpty.dll"), "dll");
        pin = Sha(Zip(exe, exeText));
        File.WriteAllText(Path.Combine(home, "herdr.sha256"), $"{pin}\n{Sha(System.Text.Encoding.UTF8.GetBytes(exeText))}\n");
        return home;
    }

    [Fact]
    public void Runs_an_install_an_earlier_herdr_install_stamped_with_the_pin_and_the_exes_hash_alone()
    {
        var home = EarlierInstall("exe", out var pin);
        Assert.True(Herdr.Intact(home, pin));
        Assert.EndsWith(OperatingSystem.IsWindows() ? "herdr.exe" : "herdr", Herdr.PinnedIn(Path.GetDirectoryName(home)!, ("herdr-test", pin)).Exe);
        Assert.Null(Herdr.Repair(home, "herdr-test", pin, () => throw new InvalidOperationException("an intact earlier install is downloaded again")));
        // Another pin is not this install's, whichever stamp it has.
        Assert.False(Herdr.Intact(home, new string('0', 64)));
    }

    [Fact]
    public void Replaces_an_earlier_install_whose_exe_no_longer_has_the_hash_its_stamp_names_and_stamps_every_file()
    {
        var exe = OperatingSystem.IsWindows() ? "herdr.exe" : "herdr";
        var home = EarlierInstall("exe", out _);
        File.WriteAllText(Path.Combine(home, exe), "damaged");
        var asset = OperatingSystem.IsWindows() ? Zip((exe, "exe"), ("conpty/conpty.dll", "dll")) : System.Text.Encoding.UTF8.GetBytes("exe");
        var name = OperatingSystem.IsWindows() ? "herdr-windows-x86_64.zip" : "herdr-linux-x86_64";
        Assert.False(Herdr.Intact(home, Sha(asset)));
        Assert.Contains("herdr-install", Assert.Throws<InvalidOperationException>(() => Herdr.PinnedIn(Path.GetDirectoryName(home)!, (name, Sha(asset)))).Message);
        Assert.Null(Herdr.Repair(home, name, Sha(asset), () => asset));
        Assert.Equal("exe", File.ReadAllText(Path.Combine(home, exe)));
        // What herdr-install writes now names every file it placed, so the pin check and the stamp agree on either form.
        var stamp = File.ReadAllLines(Path.Combine(home, "herdr.sha256"));
        Assert.Equal(Sha(asset), stamp[0]);
        Assert.Contains($"{Sha(System.Text.Encoding.UTF8.GetBytes("exe"))} {exe}", stamp);
        Assert.True(Herdr.Intact(home, Sha(asset)));
        Assert.Equal(Herdr.PinnedIn(Path.GetDirectoryName(home)!, (name, Sha(asset))).Exe, Path.Combine(home, exe));
    }

    [Fact]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void Gives_an_installed_herdr_that_lost_its_execute_bit_the_bit_back()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no execute bit");
        var (bytes, dir) = (System.Text.Encoding.UTF8.GetBytes("#!/bin/sh\n"), Temp());
        Assert.Null(Herdr.Repair(dir, "herdr-linux-x86_64", Sha(bytes), () => bytes));
        var exe = Path.Combine(dir, "herdr");
        File.SetUnixFileMode(exe, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        Assert.False(Herdr.Intact(dir, Sha(bytes)));
        Assert.Null(Herdr.Repair(dir, "herdr-linux-x86_64", Sha(bytes), () => throw new InvalidOperationException("bytes that still match are downloaded again")));
        Assert.True(File.GetUnixFileMode(exe).HasFlag(UnixFileMode.UserExecute));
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
    internal static Herdr Fake(string dir, Dictionary<string, string[]> answers, int timeoutMs = 5000)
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
        return new(exe, timeoutMs);
    }

    [Fact]
    public void Fails_a_herdr_call_that_exits_other_than_0_even_when_it_printed_an_answer()
    {
        // A stand-in herdr that prints a well-formed answer for every call and then exits 1.
        var dir = Directory.CreateDirectory(Temp()).FullName;
        var win = OperatingSystem.IsWindows();
        var exe = Path.Combine(dir, win ? "herdr.cmd" : "herdr");
        File.WriteAllText(exe, win ? "@echo {\"result\":{}}\r\n@exit /b 1\r\n" : "#!/bin/sh\necho '{\"result\":{}}'\nexit 1\n");
        if (!win) File.SetUnixFileMode(exe, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var herdr = new Herdr(exe, 5000);
        Herdr.Session session = new("s", "p");
        Assert.Contains("exit 1", Assert.Throws<InvalidOperationException>(() => herdr.Run(session, "git --version")).Message);
        Assert.Contains("exit 1", Assert.Throws<InvalidOperationException>(() => herdr.Read(session)).Message);
        Assert.Contains("exit 1", Assert.Throws<InvalidOperationException>(() => herdr.CloseTab(session, "t")).Message);
    }

    [Fact]
    public void Deletes_a_session_that_did_not_stop_and_throws_the_first_failure()
    {
        var dir = Temp();
        var herdr = Fake(dir, new() { ["session stop"] = ["{\"stopped\":false}"], ["session delete"] = ["{\"error\":\"busy\"}"] });
        Assert.Contains("did not stop", Assert.Throws<InvalidOperationException>(() => herdr.Close(new("s", "p"))).Message);
        Assert.Contains("session delete", File.ReadAllText(Path.Combine(dir, "calls.txt")));
    }

    /// <summary>What nst prints of a failure's reason: as much of it as the room kept for a reason holds.</summary>
    internal static string Shown(string reason) => reason[..Math.Min(reason.Length, Actions.ReasonChars - Environment.NewLine.Length)];

    [Fact]
    public void Names_the_session_left_running_and_its_stop_command_within_the_reason_cap_after_a_long_failure()
    {
        var herdr = Fake(Temp(), new() { ["session stop"] = ["{\"error\":\"timed out\"}"] });
        var left = herdr.Abandon(new("s", "p"), new InvalidOperationException("refused " + new string('x', 600) + "\""));
        var shown = Shown(Assert.IsType<InvalidOperationException>(left).Message);
        Assert.Contains("herdr session s may still be running", shown);
        Assert.Contains($"{herdr.Exe} --session s session stop s", shown);
        Assert.Contains("refused", shown);
    }

    [Fact]
    public void Names_what_herdr_said_within_the_reason_cap_when_a_failed_call_had_a_long_argument()
    {
        // A herdr that exits 1 saying why, for a command line longer than the room kept for a reason.
        var dir = Directory.CreateDirectory(Temp()).FullName;
        var win = OperatingSystem.IsWindows();
        var exe = Path.Combine(dir, win ? "herdr.cmd" : "herdr");
        File.WriteAllText(exe, win ? "@echo pane not found 1>&2\r\n@exit /b 1\r\n" : "#!/bin/sh\necho 'pane not found' >&2\nexit 1\n");
        if (!win) File.SetUnixFileMode(exe, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var shown = Shown(Assert.Throws<InvalidOperationException>(() => new Herdr(exe, 5000).Run(new("s", "p"), "git " + new string('x', 600))).Message);
        Assert.Contains("herdr pane run: exit 1 pane not found", shown);
        // A call that answers an error is named the same way, ahead of a long folder.
        var folder = Path.Combine(root, new string('f', 600));
        shown = Shown(Assert.Throws<InvalidOperationException>(() => Fake(Temp(), new() { ["tab create"] = ["{\"error\":\"no such workspace\"}"] })
            .NewTab(new("s", "", "", "w1"), "consumer", folder)).Message);
        Assert.Contains("herdr tab create:", shown);
        Assert.Contains("no such workspace", shown);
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
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void Waits_on_windows_while_the_shell_herdr_calls_foreground_still_runs_a_program_it_started()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "only Herdr on Windows reports the shell in the foreground while its program runs");
        static string Info(int pid, string argv0) => $"{{\"result\":{{\"process_info\":{{\"shell_pid\":{pid},\"foreground_processes\":[{{\"pid\":{pid},\"argv0\":\"{argv0}\"}}]}}}}}}";
        static System.Diagnostics.Process Start(string exe, string args) =>
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, args) { CreateNoWindow = true, UseShellExecute = false })!;
        using var busy = Start("cmd.exe", "/d /c ping -n 60 127.0.0.1 >nul");
        using var idle = Start("ping.exe", "-n 60 127.0.0.1");
        try
        {
            Assert.True(Wait.Until(() => ShellChildren.Of(busy.Id).Count > 0, 10000), "cmd never started ping");
            var thrown = Assert.Throws<InvalidOperationException>(() => Fake(Temp(), new() { ["pane process-info"] = [Info(busy.Id, "cmd")] }, 1500).PaneShell(new("s", "p")));
            Assert.Contains("PING.EXE", thrown.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("ping", Fake(Temp(), new() { ["pane process-info"] = [Info(idle.Id, "ping")] }, 1500).PaneShell(new("s", "p")));
        }
        finally
        {
            busy.Kill(entireProcessTree: true);
            idle.Kill(entireProcessTree: true);
        }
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

    [Fact]
    public void Herdr_session_prints_what_the_pane_shows_once_its_shell_drew_it()
    {
        using var said = new StringWriter();
        Assert.Equal(0, installed.Herdr.Probe(said, root));
        var shown = said.ToString();
        Assert.NotEqual("", shown.Trim());
        // PowerShell's prompt, the pane's shell on Windows, names the folder it stands in.
        if (OperatingSystem.IsWindows()) Assert.Contains(Path.GetFileName(root), shown);
    }

    [Fact]
    public void Names_the_herdr_call_whose_answer_lacks_a_field()
    {
        var herdr = Fake(Temp(), new() { ["session list"] = ["{\"sessions\":[{\"name\":\"s\"}]}"] });
        var thrown = Assert.Throws<InvalidOperationException>(() => herdr.Running("s"));
        Assert.Contains("session list", thrown.Message);
        Assert.Contains("running", thrown.Message);
        // An answer that is JSON but no object is named with its call too.
        Assert.Contains("session list", Assert.Throws<InvalidOperationException>(() => Fake(Temp(), new() { ["session list"] = ["[]"] }).Running("s")).Message);
    }

    [Theory]
    [InlineData("{\"sessions\":[],\"sessions\":[]}")]
    [InlineData("{\"sessions\":[{\"name\":\"s\",\"name\":\"t\",\"running\":true}]}")]
    public void Names_the_herdr_call_whose_answer_repeats_a_key(string answer)
    {
        var thrown = Assert.Throws<InvalidOperationException>(() => Fake(Temp(), new() { ["session list"] = [answer] }).Running("s"));
        Assert.Contains("session list", thrown.Message);
    }

    [Fact]
    public void Names_the_exit_code_and_what_the_server_said_as_soon_as_a_new_session_server_exits()
    {
        // A server that cannot make its session folder exits at once; every other call answers as a herdr with no session would.
        var dir = Directory.CreateDirectory(Temp()).FullName;
        var win = OperatingSystem.IsWindows();
        var exe = Path.Combine(dir, win ? "herdr.cmd" : "herdr");
        File.WriteAllText(exe, win
            ? "@echo off\r\nif \"%3\"==\"server\" (echo cannot make the session folder 1>&2& exit /b 3)\r\necho {\"sessions\":[],\"stopped\":true}\r\n"
            : "#!/bin/sh\nif [ \"$3\" = server ]; then echo 'cannot make the session folder' >&2; exit 3; fi\necho '{\"sessions\":[],\"stopped\":true}'\n");
        if (!win) File.SetUnixFileMode(exe, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var thrown = Assert.Throws<InvalidOperationException>(() => new Herdr(exe, 30000).Open(root, "s")).Message;
        Assert.True(clock.ElapsedMilliseconds < 10000, $"waited {clock.ElapsedMilliseconds} ms for a server that had exited");
        Assert.Contains("exited with code 3", thrown);
        // Only outside Windows does nst keep what the server wrote; on Windows it starts hidden with none of nst's handles.
        if (!win) Assert.Contains("cannot make the session folder", thrown);
    }

    [Fact]
    public void Refuses_to_open_a_session_whose_name_is_already_running()
    {
        var dir = Temp();
        var herdr = Fake(dir, new() { ["session list"] = ["{\"sessions\":[{\"name\":\"s\",\"running\":true}]}"] });
        Assert.Contains("already running", Assert.Throws<InvalidOperationException>(() => herdr.Open(root, "s")).Message);
        Assert.Equal(["session list"], File.ReadAllLines(Path.Combine(dir, "calls.txt")).Select(l => l.Trim()));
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
        // The time handed to each ask is checked, not the wall clock, so a busy machine cannot fail it.
        var handed = new List<int>();
        Assert.False(Wait.Until(ms => { handed.Add(ms); Thread.Sleep(ms); return false; }, 1000));
        Assert.All(handed, ms => Assert.InRange(ms, Wait.MinAskMs, 1000));
        Assert.Equal(Wait.MinAskMs, handed[^1]);
        Assert.True(handed.Sum() <= 1000 + Wait.MinAskMs, string.Join(", ", handed));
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
}

/// <summary>The pinned Herdr, installed once into a temp folder for the tests that run it, and deleted after them.</summary>
public sealed class InstalledHerdr : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("nst-herdr-").FullName;
    readonly Lazy<Herdr> herdr;

    public InstalledHerdr() => herdr = new(() =>
    {
        using var said = new StringWriter();
        if (Herdr.InstallIn(said, root) == 0) return Herdr.PinnedIn(root);
        // A host nothing is pinned for skips the tests that run Herdr; any other refusal fails them with its reason.
        Assert.SkipWhen(said.ToString().Contains("has no pinned build"), said.ToString().Trim());
        throw new InvalidOperationException($"the pinned Herdr did not install: {said.ToString().Trim()}");
    });

    /// <summary>The installed Herdr, downloaded on first use; the tests that use it skip on a host nothing is pinned for.</summary>
    public Herdr Herdr => herdr.Value;

    public void Dispose() => HerdrTests.Delete(root);
}
