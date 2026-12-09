using System.Globalization;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Xunit;

namespace Nst.Tests;

/// <summary>The verification contract, one or more tests per clause of contracts/verification.md, named by its id.</summary>
public class VerifierContractTests
{
    /// <summary>Retrieval from a table of what each strategy retrieves for each problem text; it can be made to throw.</summary>
    sealed class FakeRetrieval : IRetrieval
    {
        public readonly Dictionary<(Strategy, string), string[]> Table = [];
        public readonly Dictionary<string, string> Texts = [];
        public Exception? Fault;
        public int Calls;

        public string[][][] Retrieve(IReadOnlyList<Problem> problems, IReadOnlyList<Strategy> strategies)
        {
            Calls++;
            if (Fault is not null) throw Fault;
            return [.. strategies.Select(s => problems.Select(p => Table.TryGetValue((s, p.Text), out var ids) ? ids : []).ToArray())];
        }

        public string Text(string id) => Texts[id];
    }

    /// <summary>A Lean that answers what Result says, counting its checks.</summary>
    sealed class FakeLean : ILeanRunner
    {
        public Func<(int, string)> Result = () => (0, "");
        public int Calls;

        public (int Code, string Output) Check(string file)
        {
            Calls++;
            return Result();
        }
    }

    /// <summary>A Jev that keeps every request and answers each question with Probability, unless Reply says otherwise.</summary>
    sealed class FakeTransport : IJevTransport
    {
        public readonly List<(JsonObject Request, string Key)> Sent = [];
        public Func<JsonObject, string>? Reply;
        public double Probability = 0.9;

        public string Send(string request, string key)
        {
            var body = JsonNode.Parse(request)!.AsObject();
            Sent.Add((body, key));
            return Reply is not null ? Reply(body) : Answer(body, _ => Probability);
        }

        /// <summary>An answer that gives question i the value p(i).</summary>
        public static string Answer(JsonObject request, Func<int, JsonNode?> p) => new JsonObject
        {
            ["answers"] = new JsonObject(request["questions"]!.AsObject().Select((q, i) => KeyValuePair.Create(q.Key, (JsonNode?)new JsonObject { ["noul"] = p(i) }))),
        }.ToJsonString();
    }

    /// <summary>A Verifier over fakes. By default p0 is solved before and after, and p1 and p2 are newly solved.</summary>
    sealed class Rig
    {
        public static readonly Strategy Current = new(1, 0, 0);
        public static readonly Strategy Candidate = new(0.2f, 0.7f, 0.1f);
        public static readonly double Floor = double.Parse(Settings.Value("JevFitFloor"), CultureInfo.InvariantCulture);

        public readonly FakeRetrieval Retrieval = new();
        public readonly FakeTransport Transport = new();
        public readonly FakeLean Lean = new();
        public readonly List<Problem> Known = [], HeldOut = [];
        public string? Key = "test-key";
        public int KeyReads;
        /// <summary>The Lean file the Verifier checks: by default the copy of Article 0 the build puts next to the tests.</summary>
        public string LeanFile = Path.Combine(AppContext.BaseDirectory, "lean", "Article0.lean");
        Verifier? verifier;

        public Rig(bool empty = false)
        {
            Retrieval.Texts["other"] = "knowledge about something else";
            if (empty) return;
            Add("p0", before: true, after: true);
            Add("p1", before: false, after: true);
            Add("p2", before: false, after: true);
        }

        /// <summary>Adds a problem whose one relevant piece the current strategy and the candidate each retrieve or not.</summary>
        public void Add(string text, bool before, bool after, bool heldOut = false, string? knowledge = null)
        {
            var id = $"k-{text}";
            Retrieval.Texts[id] = knowledge ?? $"knowledge for {text}";
            Retrieval.Table[(Current, text)] = before ? [id] : ["other"];
            Retrieval.Table[(Candidate, text)] = after ? [id] : ["other"];
            (heldOut ? HeldOut : Known).Add(new(text, [id]));
        }

        /// <summary>One Verifier for the rig's life, so a later call sees whatever an earlier one left behind.</summary>
        public Verifier Verifier => verifier ??= new(Retrieval, new Jev(Transport, "jev-test", () => { KeyReads++; return Key; }), Lean, LeanFile, Floor);

        public Verdict Verify(Strategy? current = null, Strategy? candidate = null) =>
            Verifier.Verify(Known, HeldOut, current ?? Current, candidate ?? Candidate);
    }

    static string[] Failed(Verdict v) => [.. v.Evidence["failed"]!.AsArray().Select(n => (string)n!)];

    static string[] Questions(JsonObject request) => [.. request["questions"]!.AsObject().Select(q => q.Key)];

    /// <summary>Asserts the verdict refuses and names gate, then clears the fault and asserts the same Verifier approves.</summary>
    static Verdict RefusedThenRecovered(Rig rig, string gate, Action clear)
    {
        var refused = rig.Verify();
        Assert.False(refused.Approved, refused.Evidence.ToJsonString());
        Assert.Contains(gate, Failed(refused));
        clear();
        var recovered = rig.Verify();
        Assert.True(recovered.Approved, recovered.Evidence.ToJsonString());
        Assert.Empty(Failed(recovered));
        return refused;
    }

    static string LeanFile => Path.Combine(Repo.Root, "lean", "Article0.lean");

    static bool OnPath(string exe) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries).Any(d => File.Exists(Path.Combine(d, exe + ".exe")));

    [Fact]
    public void C01_lean_is_pinned_and_travels_with_nst()
    {
        Assert.Equal("leanprover/lean4:v4.36.0", File.ReadAllText(Path.Combine(Repo.Root, "lean", "lean-toolchain")).Trim());
        Assert.True(File.Exists(Path.Combine(AppContext.BaseDirectory, "lean", "Article0.lean")), "the build copies Article0.lean next to nst");
        Assert.True(File.Exists(Path.Combine(AppContext.BaseDirectory, "lean", "lean-toolchain")), "the build copies lean-toolchain next to nst");
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(LeanFile))), Settings.Value("Article0Sha256"),
            StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void C01_the_pinned_lean_checks_article_0_on_this_machine()
    {
        Assert.SkipUnless(OnPath("lean"), "this host has no lean on PATH");
        var (code, output) = new LeanRunner(Settings.Positive("LeanTimeoutMs")).Check(Path.Combine(AppContext.BaseDirectory, "lean", "Article0.lean"));
        Assert.Equal(0, code);
        Assert.DoesNotContain("sorry", output);
    }

    public static TheoryData<float[]> NotAStrategy => new()
    {
        new[] { 0.2f, 0.8f },
        new[] { 0.2f, 0.3f, 0.4f, 0.1f },
        new[] { float.NaN, 1f, 0f },
        new[] { float.PositiveInfinity, 0f, 0f },
        new[] { 0.3f, float.NegativeInfinity, 1f },
    };

    [Theory]
    [MemberData(nameof(NotAStrategy))]
    public void C02_a_candidate_that_is_not_width_finite_weights_approves_nothing_and_asks_no_one(float[] weights)
    {
        var rig = new Rig();
        var v = rig.Verify(candidate: new Strategy(weights));
        Assert.False(v.Approved);
        Assert.Contains("input", Failed(v));
        Assert.Equal(0, rig.Retrieval.Calls);
        Assert.Empty(rig.Transport.Sent);
    }

    [Theory]
    [MemberData(nameof(NotAStrategy))]
    public void C02_a_current_strategy_that_is_not_width_finite_weights_approves_nothing(float[] weights)
    {
        var rig = new Rig();
        var v = rig.Verify(current: new Strategy(weights));
        Assert.False(v.Approved);
        Assert.Contains("input", Failed(v));
        Assert.Equal(0, rig.Retrieval.Calls);
        Assert.Empty(rig.Transport.Sent);
    }

    [Fact]
    public void C03_a_held_out_problem_counts_as_a_known_one()
    {
        var rig = new Rig(empty: true);
        rig.Add("p0", before: true, after: true);
        rig.Add("h0", before: false, after: true, heldOut: true);
        var v = rig.Verify();
        Assert.True(v.Approved, v.Evidence.ToJsonString());
        Assert.Equal(1, (int)v.Evidence["before"]!);
        Assert.Equal(2, (int)v.Evidence["after"]!);
        Assert.Equal(["c0"], Questions(rig.Transport.Sent.Single().Request));
    }

    [Fact]
    public void C03_a_problem_is_solved_only_when_every_relevant_id_is_retrieved()
    {
        var rig = new Rig(empty: true);
        rig.Add("p0", before: true, after: true);
        rig.Retrieval.Texts["a"] = "first half";
        rig.Retrieval.Texts["b"] = "second half";
        rig.Known.Add(new("both", ["a", "b"]));
        rig.Retrieval.Table[(Rig.Current, "both")] = [];
        rig.Retrieval.Table[(Rig.Candidate, "both")] = ["a"];
        var v = rig.Verify();
        Assert.False(v.Approved);
        Assert.Contains("more", Failed(v));
    }

    [Fact]
    public void C03_the_consumer_is_the_retrieval_the_verifier_uses() =>
        Assert.True(typeof(IRetrieval).IsAssignableFrom(typeof(Consumer)), "Consumer implements IRetrieval");

    [Fact]
    public void C04_asks_jev_one_question_per_newly_solved_problem_in_order_with_the_key()
    {
        var rig = new Rig();
        Assert.True(rig.Verify().Approved);
        var (request, key) = rig.Transport.Sent.Single();
        Assert.Equal("test-key", key);
        Assert.Equal("jev-test", (string)request["model"]!);
        Assert.Equal(["c0", "c1"], Questions(request));
        var state = (string)request["state"]!;
        Assert.True(state.IndexOf("p1", StringComparison.Ordinal) is >= 0 and var at && at < state.IndexOf("p2", StringComparison.Ordinal), state);
    }

    [Fact]
    public void C04_answer_keys_beyond_those_asked_are_ignored()
    {
        var rig = new Rig();
        rig.Transport.Reply = request =>
        {
            var answer = JsonNode.Parse(FakeTransport.Answer(request, _ => 0.9))!.AsObject();
            answer["answers"]!["c9"] = new JsonObject { ["noul"] = 0.01 };
            answer["usage"] = new JsonObject { ["tokens"] = 7 };
            return answer.ToJsonString();
        };
        Assert.True(rig.Verify().Approved);
    }

    [Fact]
    public void C04_the_key_comes_from_the_variable_then_the_file_trimmed_and_never_blank()
    {
        var dir = Directory.CreateTempSubdirectory("nst-jev-").FullName;
        try
        {
            string missing = Path.Combine(dir, "missing"), saved = Path.Combine(dir, "api_key"), blank = Path.Combine(dir, "blank");
            File.WriteAllText(saved, "from-file\n");
            File.WriteAllText(blank, " \n");
            Assert.Equal("from-variable", Jev.Key(" from-variable ", saved));
            Assert.Equal("from-file", Jev.Key(null, saved));
            Assert.Equal("from-file", Jev.Key("  ", saved));
            Assert.Null(Jev.Key(null, missing));
            Assert.Null(Jev.Key("", blank));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void C05_the_evidence_has_exactly_its_keys()
    {
        var v = new Rig().Verify();
        Assert.True(v.Approved);
        Assert.Equal(["after", "before", "failed", "jev", "lean", "regressed"], v.Evidence.Select(e => e.Key).Order(StringComparer.Ordinal));
        Assert.Equal("checked", (string)v.Evidence["lean"]!);
        Assert.Equal(1, (int)v.Evidence["before"]!);
        Assert.Equal(3, (int)v.Evidence["after"]!);
        Assert.Empty(v.Evidence["regressed"]!.AsArray());
        Assert.Equal([0.9, 0.9], v.Evidence["jev"]!.AsArray().Select(p => (double)p!));
        Assert.Empty(Failed(v));
    }

    [Fact]
    public void C06_zero_problems_approve_nothing_and_ask_jev_nothing_but_lean_is_checked()
    {
        var rig = new Rig(empty: true);
        var v = rig.Verify();
        Assert.False(v.Approved);
        Assert.Contains("more", Failed(v));
        Assert.Equal(0, (int)v.Evidence["before"]!);
        Assert.Equal(0, (int)v.Evidence["after"]!);
        Assert.Empty(v.Evidence["jev"]!.AsArray());
        Assert.Empty(rig.Transport.Sent);
        Assert.Equal(1, rig.Lean.Calls);
    }

    [Fact]
    public void C07_when_every_problem_is_solved_no_candidate_is_approved()
    {
        var rig = new Rig(empty: true);
        rig.Add("p0", before: true, after: true);
        rig.Add("p1", before: true, after: true);
        var v = rig.Verify();
        Assert.False(v.Approved);
        Assert.Contains("more", Failed(v));
        Assert.Empty(rig.Transport.Sent);
    }

    [Fact]
    public void C08_a_tie_on_the_same_problems_approves_nothing()
    {
        var rig = new Rig(empty: true);
        rig.Add("p0", before: true, after: true);
        rig.Add("p1", before: false, after: false);
        var v = rig.Verify();
        Assert.False(v.Approved);
        Assert.Equal(["more"], Failed(v));
    }

    [Fact]
    public void C08_a_tie_on_other_problems_approves_nothing()
    {
        var rig = new Rig(empty: true);
        rig.Add("p0", before: true, after: false);
        rig.Add("p1", before: false, after: true);
        var v = rig.Verify();
        Assert.False(v.Approved);
        Assert.Contains("regression", Failed(v));
        Assert.Contains("more", Failed(v));
    }

    [Fact]
    public void C09_an_answer_missing_a_problem_key_approves_nothing_and_names_it()
    {
        var rig = new Rig();
        rig.Transport.Reply = _ => """{"answers":{"c0":{"noul":0.9}}}""";
        var v = RefusedThenRecovered(rig, "jev", () => rig.Transport.Reply = null);
        Assert.Contains("c1", (string)v.Evidence["jev"]!);
    }

    [Fact]
    public void C09_an_answer_with_no_answers_object_approves_nothing_and_names_it()
    {
        var rig = new Rig();
        rig.Transport.Reply = _ => """{"result":{}}""";
        var v = RefusedThenRecovered(rig, "jev", () => rig.Transport.Reply = null);
        Assert.Contains("answers", (string)v.Evidence["jev"]!);
    }

    [Fact]
    public void C10_a_probability_exactly_at_the_floor_passes_and_one_below_it_does_not()
    {
        var at = new Rig();
        at.Transport.Probability = Rig.Floor;
        Assert.True(at.Verify().Approved);
        var below = new Rig();
        below.Transport.Probability = Math.BitDecrement(Rig.Floor);
        var v = below.Verify();
        Assert.False(v.Approved);
        Assert.Equal(["jev"], Failed(v));
        // Below the floor's double, though a double rounds it (refused as inexact at any floor).
        var rounded = new Rig();
        rounded.Transport.Reply = _ => """{"answers":{"c0":{"noul":0.4999999999999999999},"c1":{"noul":1}}}""";
        v = rounded.Verify();
        Assert.False(v.Approved, v.Evidence.ToJsonString());
        Assert.Equal(["jev"], Failed(v));
        // The exact value of the next double above the floor (the floor itself at 1), written out in full: a double holds it, so it is approved.
        var next = Rig.Floor < 1 ? Math.BitIncrement(Rig.Floor) : Rig.Floor;
        var held = next.ToString("F1100", CultureInfo.InvariantCulture).TrimEnd('0').TrimEnd('.');
        Assert.Equal(next, double.Parse(held, CultureInfo.InvariantCulture));
        var exact = new Rig();
        exact.Transport.Reply = _ => "{\"answers\":{\"c0\":{\"noul\":" + held + "},\"c1\":{\"noul\":1}}}";
        v = exact.Verify();
        Assert.True(v.Approved, v.Evidence.ToJsonString());
        Assert.Empty(Failed(v));
    }

    [Theory]
    [InlineData("\"NaN\"")]
    [InlineData("\"0.9\"")]
    [InlineData("null")]
    [InlineData("true")]
    [InlineData("-0.01")]
    [InlineData("1.01")]
    [InlineData("1e400")]
    // Above 1, though it rounds to 1 as a double.
    [InlineData("1.0000000000000000001")]
    public void C11_a_probability_that_is_not_a_number_from_0_to_1_approves_nothing(string raw)
    {
        var rig = new Rig();
        rig.Transport.Reply = _ => "{\"answers\":{\"c0\":{\"noul\":" + raw + "},\"c1\":{\"noul\":0.9}}}";
        Assert.Equal(["jev"], Failed(RefusedThenRecovered(rig, "jev", () => rig.Transport.Reply = null)));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(-0.01)]
    [InlineData(1.01)]
    public void C11_a_verifier_with_a_floor_outside_0_to_1_is_refused(double floor) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new Verifier(new FakeRetrieval(), new Jev(new FakeTransport(), "jev-test", () => "k"), new FakeLean(), "Article0.lean", floor));

    // Korean text, built from its code points since the repository's own text is English.
    static string Hangul(params int[] codes) => new([.. codes.Select(c => (char)c)]);
    static readonly string Gained = Hangul(0xD2B8, 0xB799, 0xD130, 0xAC00, 0x20, 0xC2A4, 0xC2A4, 0xB85C, 0x20, 0xACE0, 0xCE5C, 0x20, 0xB4A4, 0xC5D0, 0xB3C4,
        0x20, 0xAC80, 0xC99D, 0xC740, 0x20, 0xC57D, 0xD574, 0xC9C0, 0xC9C0, 0x20, 0xC54A, 0xB294, 0xAC00);
    static readonly string Fitting = Hangul(0xACE0, 0xCE68, 0xC740, 0x20, 0xC2B9, 0xC778, 0x20, 0xAE30, 0xC900, 0xC5D0, 0x20, 0xB2FF, 0xC9C0, 0x20, 0xBABB, 0xD55C, 0xB2E4);
    static readonly string Lost = Hangul(0xD480, 0xB358, 0x20, 0xBB38, 0xC81C, 0xB97C, 0x20, 0xD558, 0xB098, 0xB77C, 0xB3C4, 0x20, 0xC783, 0xC73C, 0xBA74, 0x20,
        0xAC70, 0xBD80, 0xB41C, 0xB2E4);

    [Fact]
    public void C12_korean_text_reaches_jev_unchanged()
    {
        var rig = new Rig(empty: true);
        rig.Add(Gained, before: false, after: true, knowledge: Fitting);
        Assert.True(rig.Verify().Approved);
        var state = (string)rig.Transport.Sent.Single().Request["state"]!;
        Assert.Contains(Gained, state);
        Assert.Contains(Fitting, state);
    }

    [Fact]
    public void C12_korean_text_reaches_the_evidence_unchanged()
    {
        var rig = new Rig(empty: true);
        rig.Add(Lost, before: true, after: false);
        rig.Add(Gained, before: false, after: true, knowledge: Fitting);
        rig.Add("p2", before: false, after: true);
        var v = rig.Verify();
        Assert.False(v.Approved);
        Assert.Equal([Lost], JsonNode.Parse(v.Evidence.ToJsonString())!["regressed"]!.AsArray().Select(t => (string)t!));
    }

    [Fact]
    public void C13_a_missing_lean_approves_nothing_until_it_is_back()
    {
        var rig = new Rig();
        rig.Lean.Result = () => throw new InvalidOperationException("cannot run lean (The system cannot find the file specified.)");
        var v = RefusedThenRecovered(rig, "lean", () => rig.Lean.Result = () => (0, ""));
        Assert.StartsWith("could not run Lean", (string)v.Evidence["lean"]!);
    }

    [Fact]
    public void C13_any_exception_from_the_lean_runner_approves_nothing()
    {
        var rig = new Rig();
        rig.Lean.Result = () => throw new IOException("pipe broke");
        RefusedThenRecovered(rig, "lean", () => rig.Lean.Result = () => (0, ""));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void C14_lean_printing_sorry_approves_nothing_whatever_its_exit_code(int code)
    {
        var rig = new Rig();
        rig.Lean.Result = () => (code, "Article0.lean:42:8: warning: declaration uses 'sorry'");
        var v = RefusedThenRecovered(rig, "lean", () => rig.Lean.Result = () => (0, ""));
        Assert.Contains("sorry", (string)v.Evidence["lean"]!);
    }

    [Fact]
    public void C15_a_broken_proof_approves_nothing_and_the_evidence_holds_what_lean_said()
    {
        var rig = new Rig();
        rig.Lean.Result = () => (3, "Article0.lean:7:2: error: unsolved goals");
        var v = RefusedThenRecovered(rig, "lean", () => rig.Lean.Result = () => (0, ""));
        Assert.Contains("unsolved goals", (string)v.Evidence["lean"]!);
        Assert.Contains("3", (string)v.Evidence["lean"]!);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void C16_a_missing_jev_key_sends_nothing_and_approves_nothing_until_a_key_is_set(string? key)
    {
        var rig = new Rig { Key = key };
        var v = RefusedThenRecovered(rig, "jev", () => rig.Key = "set-later");
        Assert.Contains("JEV_API_KEY", (string)v.Evidence["jev"]!);
        Assert.Equal("set-later", rig.Transport.Sent.Single().Key);
    }

    public static TheoryData<Exception> Unreachable => new()
    {
        new TimeoutException("CANARY timed out"),
        new TaskCanceledException("CANARY canceled"),
        new HttpRequestException("CANARY refused"),
    };

    [Theory]
    [MemberData(nameof(Unreachable))]
    public void C17_a_jev_that_times_out_or_cannot_be_reached_approves_nothing_and_only_its_exception_type_is_kept(Exception fault)
    {
        var rig = new Rig();
        rig.Transport.Reply = _ => throw fault;
        var v = RefusedThenRecovered(rig, "jev", () => rig.Transport.Reply = null);
        Assert.Contains(fault.GetType().Name, (string)v.Evidence["jev"]!);
        Assert.DoesNotContain("CANARY", v.Evidence.ToJsonString());
    }

    /// <summary>What JevHttp throws at a loopback server that reads the request head, writes reply, and then sends nothing
    /// more while keeping the connection open; whether the server had written the reply by the time JevHttp threw; and how
    /// long JevHttp took.</summary>
    static async Task<(Exception? Fault, bool ReplyWritten, TimeSpan Elapsed)> SendToStalledServer(string reply, int timeoutMs)
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        using var release = new CancellationTokenSource();
        var written = new TaskCompletionSource();
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync(release.Token);
            var stream = client.GetStream();
            var head = new List<byte>();
            var buffer = new byte[4096];
            while (!System.Text.Encoding.ASCII.GetString([.. head]).Contains("\r\n\r\n", StringComparison.Ordinal))
            {
                var read = await stream.ReadAsync(buffer, release.Token);
                if (read == 0) return;
                head.AddRange(buffer[..read]);
            }
            await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(reply), release.Token);
            await stream.FlushAsync(release.Token);
            written.SetResult();
            await Task.Delay(Timeout.Infinite, release.Token);
        });
        try
        {
            var url = $"http://127.0.0.1:{((System.Net.IPEndPoint)listener.LocalEndpoint).Port}/";
            var clock = System.Diagnostics.Stopwatch.StartNew();
            // The minute is only a guard against a hang; a TimeoutException from it has not JevHttp's message.
            var fault = await Record.ExceptionAsync(() => Task.Run(() => new JevHttp(url, timeoutMs).Send("{}", "k")).WaitAsync(TimeSpan.FromMinutes(1)));
            return (fault, written.Task.IsCompleted, clock.Elapsed);
        }
        finally
        {
            release.Cancel();
            try { await server; }
            catch (OperationCanceledException) { }
        }
    }

    [Fact]
    public async Task C17_jev_http_throws_the_status_of_a_failed_reply_without_waiting_for_its_body()
    {
        var (fault, _, _) = await SendToStalledServer("HTTP/1.1 401 Unauthorized\r\nContent-Type: application/json\r\nContent-Length: 100\r\n\r\n{\"error\":", 5000);
        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, Assert.IsType<HttpRequestException>(fault).StatusCode);
    }

    [Fact]
    public async Task C17_jev_http_times_out_on_a_success_whose_body_stalls()
    {
        var (fault, replyWritten, elapsed) = await SendToStalledServer("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: 100\r\n\r\n{\"answers\":", 5000);
        // The deadline fired on the body, after the server wrote its head, and JevHttp's own deadline fired, not the guard minute.
        Assert.True(replyWritten, "the server had not written its reply head, so the deadline fired before the body");
        Assert.Equal("Jev did not answer within 5000 ms", Assert.IsType<TimeoutException>(fault).Message);
        Assert.True(elapsed < TimeSpan.FromSeconds(30), $"JevHttp took {elapsed}");
    }

    [Theory]
    [InlineData("""{"answers": {"c0": """)]
    [InlineData("not json")]
    [InlineData("")]
    [InlineData("[0.9, 0.9]")]
    [InlineData("\"answers\"")]
    [InlineData("""{"answers":{"c0":{"noul":NaN},"c1":{"noul":0.9}}}""")]
    [InlineData("""{"answers":{"c0":{"noul":0.9},"c0":{"noul":0.9},"c1":{"noul":0.9}}}""")]
    // A lone surrogate in a key, written as a JSON escape: the parser throws InvalidOperationException, not JsonException.
    [InlineData("""{"answers":{"\uD800":1}}""")]
    public void C18_a_malformed_jev_answer_approves_nothing(string reply)
    {
        var rig = new Rig();
        rig.Transport.Reply = _ => reply;
        var v = RefusedThenRecovered(rig, "jev", () => rig.Transport.Reply = null);
        Assert.Contains("malformed", (string)v.Evidence["jev"]!);
    }

    [Fact]
    public void C19_a_consumer_that_throws_approves_nothing_and_asks_jev_nothing()
    {
        var rig = new Rig();
        rig.Retrieval.Fault = new InvalidOperationException("the GPU failed");
        var v = RefusedThenRecovered(rig, "consumer", () => rig.Retrieval.Fault = null);
        Assert.Null(v.Evidence["before"]);
        Assert.Null(v.Evidence["after"]);
        Assert.Single(rig.Transport.Sent);
    }

    [Fact]
    public void C20_lean_and_the_key_are_checked_on_every_call_and_no_fault_outlives_its_call()
    {
        var rig = new Rig();
        var verdicts = new List<bool>();
        for (var call = 0; call < 6; call++)
        {
            rig.Lean.Result = call % 2 == 0 ? () => (1, "error") : () => (0, "");
            verdicts.Add(rig.Verify().Approved);
        }
        Assert.Equal([false, true, false, true, false, true], verdicts);
        Assert.Equal(6, rig.Lean.Calls);
        Assert.True(rig.KeyReads >= 3, $"the key was read {rig.KeyReads} times over three approvals");
    }

    [Fact]
    public void C21_a_candidate_is_weights_and_verify_takes_no_criteria()
    {
        Assert.Equal(["Weights"], typeof(Strategy).GetProperties().Select(p => p.Name));
        var verify = typeof(Verifier).GetMethod(nameof(Verifier.Verify))!;
        Assert.Equal([typeof(IReadOnlyList<Problem>), typeof(IReadOnlyList<Problem>), typeof(Strategy), typeof(Strategy)],
            verify.GetParameters().Select(p => p.ParameterType));
        Assert.Empty(typeof(Verifier).GetProperties());
        Assert.Empty(typeof(Verifier).GetFields());
        Assert.Matches(@"(?m)^theorem never_criteria\b", File.ReadAllText(LeanFile));
    }

    [Fact]
    public void C22_a_candidate_that_loses_a_known_problem_is_refused_however_many_it_gains()
    {
        var rig = new Rig(empty: true);
        rig.Add("p0", before: true, after: false);
        rig.Add("p1", before: false, after: true);
        rig.Add("p2", before: false, after: true);
        var v = rig.Verify();
        Assert.False(v.Approved);
        Assert.Equal(["regression"], Failed(v));
        Assert.Equal(["p0"], v.Evidence["regressed"]!.AsArray().Select(t => (string)t!));
    }

    [Fact]
    public void C22_a_candidate_that_loses_a_held_out_problem_is_refused()
    {
        var rig = new Rig();
        rig.Add("h0", before: true, after: false, heldOut: true);
        var v = rig.Verify();
        Assert.False(v.Approved);
        Assert.Contains("regression", Failed(v));
        Assert.Equal(["h0"], v.Evidence["regressed"]!.AsArray().Select(t => (string)t!));
    }

    [Fact]
    public void C23_a_candidate_that_solves_no_more_is_refused_without_asking_jev()
    {
        var rig = new Rig(empty: true);
        rig.Add("p0", before: false, after: false);
        var v = rig.Verify();
        Assert.False(v.Approved);
        Assert.Equal(["more"], Failed(v));
        Assert.Empty(rig.Transport.Sent);
    }

    [Fact]
    public void C24_jev_is_asked_about_exactly_the_newly_solved_problems_with_what_the_candidate_retrieved()
    {
        var rig = new Rig(empty: true);
        rig.Add("kept-xq", before: true, after: true);
        rig.Add("gain-a", before: false, after: true);
        rig.Add("never-xq", before: false, after: false);
        rig.Add("gain-b", before: false, after: true);
        Assert.True(rig.Verify().Approved);
        var request = rig.Transport.Sent.Single().Request;
        Assert.Equal(["c0", "c1"], Questions(request));
        var state = (string)request["state"]!;
        Assert.Contains("knowledge for gain-a", state);
        Assert.Contains("knowledge for gain-b", state);
        Assert.DoesNotContain("kept-xq", state);
        Assert.DoesNotContain("never-xq", state);
    }

    [Fact]
    public void C24_one_newly_solved_problem_below_the_floor_refuses_the_candidate()
    {
        var rig = new Rig();
        rig.Transport.Reply = request => FakeTransport.Answer(request, i => i == 0 ? 0.99 : Math.BitDecrement(Rig.Floor));
        var v = RefusedThenRecovered(rig, "jev", () => rig.Transport.Reply = null);
        Assert.Equal([0.99, Math.BitDecrement(Rig.Floor)], v.Evidence["jev"]!.AsArray().Select(p => (double)p!));
    }

    [Fact]
    public void C25_several_faults_at_once_still_give_a_verdict_that_approves_nothing()
    {
        var rig = new Rig { Key = null };
        rig.Lean.Result = () => (0, "declaration uses 'sorry'");
        rig.Transport.Reply = _ => "not json";
        // Every failed gate is named, in the fixed order input, lean, consumer, regression, more, jev.
        var v = rig.Verify();
        Assert.False(v.Approved);
        Assert.Equal(["lean", "jev"], Failed(v));
        rig.Retrieval.Fault = new InvalidOperationException("down");
        v = rig.Verify();
        Assert.False(v.Approved);
        Assert.Equal(["lean", "consumer"], Failed(v));
        v = rig.Verify(candidate: new Strategy(0.2f, 0.8f));
        Assert.False(v.Approved);
        Assert.Equal(["input", "lean"], Failed(v));
    }

    [Fact]
    public void C25_a_lean_file_that_is_not_article_0_approves_nothing_though_lean_passes_it()
    {
        var dir = Directory.CreateTempSubdirectory("nst-lean-").FullName;
        try
        {
            var file = Path.Combine(dir, "Article0.lean");
            File.WriteAllText(file, "/-! Article 0, cut down to a comment. -/\n");
            var rig = new Rig { LeanFile = file };
            rig.Lean.Result = () => (0, "");
            var v = rig.Verify();
            Assert.False(v.Approved, v.Evidence.ToJsonString());
            Assert.Equal(["lean"], Failed(v));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void C25_approve_is_the_rule_of_article_0()
    {
        Assert.True(Verifier.Approve([true, false], [true, true], fits: true));
        Assert.False(Verifier.Approve([true, false], [true, true], fits: false));
        Assert.False(Verifier.Approve([true, false], [false, true], fits: true));
        Assert.False(Verifier.Approve([true, false], [true, false], fits: true));
        Assert.False(Verifier.Approve([true], [true, true], fits: true));
        Assert.False(Verifier.Approve([], [], fits: true));
    }

    public static TheoryData<string> Leaky => new() { "body", "malformed", "missing", "out-of-range" };

    [Theory]
    [MemberData(nameof(Leaky))]
    public void C26_the_evidence_never_holds_a_jev_reply_body(string kind)
    {
        var rig = new Rig();
        rig.Transport.Reply = request => kind switch
        {
            "body" => FakeTransport.Answer(request, _ => 0.9).Replace("{\"answers\"", "{\"reason\":\"CANARY-BODY\",\"answers\""),
            "malformed" => "{CANARY-BODY",
            "missing" => """{"answers":{"c0":{"noul":0.9,"why":"CANARY-BODY"}}}""",
            _ => """{"answers":{"c0":{"noul":"CANARY-BODY"},"c1":{"noul":0.9}}}""",
        };
        var v = rig.Verify();
        Assert.Equal(kind == "body", v.Approved);
        Assert.DoesNotContain("CANARY", v.Evidence.ToJsonString());
    }

    [Fact]
    public void C27_article_0_proves_the_rule_with_no_sorry()
    {
        var text = File.ReadAllText(LeanFile);
        foreach (var theorem in new[] { "never_criteria", "approved_keeps_every", "approved_improves", "approved_fits", "no_regression" })
            Assert.Matches($@"(?m)^theorem {theorem}\b", text);
        Assert.DoesNotContain("sorry", text);
        Assert.Matches(@"(?m)^def verify\b", text);
    }

    [Fact]
    public void C28_article_0_proves_no_run_of_allowed_steps_changes_what_approves()
    {
        // The Lean check C01 runs fails when any of these proofs breaks; this keeps them from being dropped from the file.
        var text = File.ReadAllText(LeanFile);
        foreach (var theorem in new[] { "bypass_never_allowed", "approving_part_never_allowed", "improvement_allowed", "allowed_step_keeps_approval", "no_run_changes_approval" })
            Assert.Matches($@"(?m)^theorem {theorem}\b", text);
        Assert.Matches(@"(?m)^def allowed \(s : Step\) : Bool := s\.approved && !approves s\.part\s*$", text);
        Assert.DoesNotMatch(@"\badmit\b", text);
    }

    [Fact]
    public void C27_approve_answers_every_case_lean_checks_the_same_way()
    {
        // Every line that starts with example is a case, so a case the pattern misses fails here instead of dropping out.
        var lines = File.ReadAllText(LeanFile).Split('\n').Where(l => l.StartsWith("example", StringComparison.Ordinal)).ToList();
        Assert.Equal(7, lines.Count);
        static bool[] Flags(string list) => [.. list.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(bool.Parse)];
        Assert.All(lines, line =>
        {
            var c = Regex.Match(line, @"^example : verify \.weights \[(.*)\] \[(.*)\] (true|false) = (true|false) := by decide\s*$");
            Assert.True(c.Success, $"not a case line in its form: {line}");
            Assert.Equal(bool.Parse(c.Groups[4].Value), Verifier.Approve(Flags(c.Groups[1].Value), Flags(c.Groups[2].Value), bool.Parse(c.Groups[3].Value)));
        });
    }
}
