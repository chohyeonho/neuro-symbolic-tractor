using System.Globalization;
using System.Reflection;
using System.Text.Json.Nodes;
using Xunit;

namespace Nst.Tests;

/// <summary>The producer loop contract, one or more tests per clause of contracts/producer-loop.md, named by its id.</summary>
public sealed class ProducerLoopContractTests : IDisposable
{
    /// <summary>This test's own folder, deleted when the test ends.</summary>
    readonly string root = Directory.CreateTempSubdirectory("nst-test-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    /// <summary>Retrieval by rule: a problem's one relevant id is retrieved when its rule holds for the strategy. Logs each call,
    /// and throws what Fault gives for a call number counted from 1.</summary>
    sealed class FakeRetrieval : IRetrieval
    {
        public readonly Dictionary<string, Func<Strategy, bool>> Rules = [];
        public readonly List<(string[] Problems, Strategy[] Strategies)> Calls = [];
        public Func<int, Exception?> Fault = _ => null;

        public string[][][] Retrieve(IReadOnlyList<Problem> problems, IReadOnlyList<Strategy> strategies)
        {
            Calls.Add(([.. problems.Select(p => p.Text)], [.. strategies]));
            if (Fault(Calls.Count) is { } fault) throw fault;
            return [.. strategies.Select(s => problems.Select(p => Rules.TryGetValue(p.Text.Trim(), out var rule) && rule(s) ? new[] { Id(p.Text.Trim()) } : ["other"]).ToArray())];
        }

        public string Text(string id) => $"knowledge {id}";

        public static string Id(string text) => $"k-{text}";
    }

    /// <summary>A judge that approves what Approves says for a call number counted from 1. Then runs after the verdict is decided
    /// and before it is returned, so it can stand for a process that dies there.</summary>
    sealed class FakeJudge : ICandidateJudge
    {
        public readonly List<(string[] Known, string[] HeldOut, Strategy Current, Strategy Candidate)> Calls = [];
        public Func<int, bool> Approves = _ => false;
        public Action<int>? Then;

        public Verdict Judge(IReadOnlyList<Problem> known, IReadOnlyList<Problem> heldOut, Strategy current, Strategy candidate)
        {
            Calls.Add(([.. known.Select(p => p.Text)], [.. heldOut.Select(p => p.Text)], current, candidate));
            var approved = Approves(Calls.Count);
            Then?.Invoke(Calls.Count);
            return new(approved, new JsonObject { ["call"] = Calls.Count });
        }
    }

    /// <summary>A Lean that always checks.</summary>
    sealed class CheckingLean : ILeanRunner
    {
        public (int Code, string Output) Check(string file) => (0, "");
    }

    /// <summary>A Jev that gives every question a high probability.</summary>
    sealed class AgreeingJev : IJevTransport
    {
        public string Send(string request, string key) => new JsonObject
        {
            ["answers"] = new JsonObject(JsonNode.Parse(request)!["questions"]!.AsObject()
                .Select(q => KeyValuePair.Create(q.Key, (JsonNode?)new JsonObject { ["noul"] = 0.9 }))),
        }.ToJsonString();
    }

    /// <summary>Thrown by a judge to stand for a process that dies after its verdict.</summary>
    sealed class Died : Exception;

    /// <summary>A small grid, so each test can name every candidate.</summary>
    const float Step = 0.25f;

    /// <summary>Where each feature sits among a strategy's weights.</summary>
    const int Semantic = 0, Keyword = 1, Relation = 2;

    /// <summary>How many candidates a loop in these tests may judge.</summary>
    const int Most = 4;

    static readonly Strategy Current = new(0.25f, 0.75f, 0f);

    /// <summary>In the standard world, every candidate the Producer proposes against Current, in its order: each solves k0 and one
    /// of k1 and k2, against Current's k0 alone; the nearest first, and grid order among equal distances.</summary>
    static readonly Strategy[] Expected =
    [
        new(0f, 0.75f, 0.25f), new(0.25f, 0.5f, 0.25f), new(0.5f, 0.5f, 0f),
        new(0f, 0.5f, 0.5f), new(0.5f, 0.25f, 0.25f),
        new(0.5f, 0f, 0.5f), new(0.75f, 0f, 0.25f),
    ];

    string Dir => Path.Combine(root, "store");

    /// <summary>The standard world: k0 needs keyword weight, k1 semantic weight, k2 relation weight.</summary>
    static FakeRetrieval World()
    {
        var retrieval = new FakeRetrieval();
        retrieval.Rules["k0"] = s => s.Weights[Keyword] >= 0.45f;
        retrieval.Rules["k1"] = s => s.Weights[Semantic] >= 0.45f;
        retrieval.Rules["k2"] = s => s.Weights[Relation] >= 0.2f;
        return retrieval;
    }

    static Problem P(string text) => new(text, [FakeRetrieval.Id(text.Trim())]);

    static readonly Problem[] Known = [P("k0"), P("k1"), P("k2")];

    static Baked Input(Problem[] known, params Problem[] heldOut) =>
        new([new("other", "other", [], [])], known) { HeldOut = heldOut };

    /// <summary>A store whose strategy is s, holding one record.</summary>
    Store Seed(Strategy s)
    {
        new Store(Dir).Record(s, approved: true, new JsonObject());
        return new Store(Dir);
    }

    static string[] Lines(StringWriter output) => output.ToString().Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    static string Weights(JsonNode record) => string.Join(';', record["candidate"]!["Weights"]!.AsArray().Select(w => ((float)w!).ToString(CultureInfo.InvariantCulture)));

    const string Stays = "no candidate passed verification; the strategy stays";

    // Environment

    /// <summary>Embeds each text as the vector given for it, and any other text as a zero vector.</summary>
    sealed class Vectors(Dictionary<string, float[]> vectors) : ITextEmbedder
    {
        public float[][] Embed(IReadOnlyList<string> texts, bool query) => [.. texts.Select(t => vectors.GetValueOrDefault(t, [0f, 0f]))];
    }

    [Fact]
    public void C01_the_producer_proposes_the_same_on_the_cpu_when_the_cuda_library_is_missing()
    {
        Assert.True(OperatingSystem.IsWindows());
        Knowledge[] pieces = [new("a", "A.", ["alpha"], []), new("b", "B.", [], [])];
        var embedder = new Vectors(new() { ["A."] = [1, 0], ["B."] = [0, 1], ["meaning"] = [0, 1] });
        // "alpha" needs keyword weight, "meaning" names no keyword and needs semantic weight.
        Problem[] problems = [new("alpha", ["a"]), new("meaning", ["b"])];
        var current = new Strategy(0f, 1f, 0f);
        var cpu = new Producer(new Consumer(pieces, embedder, new Gpu("nst_score_missing"), 1), Step).Propose(problems, current);
        Assert.Equal(new Strategy(0.25f, 0.75f, 0f), cpu[0]);
        // Without CUDA the shared Gpu is the CPU too, and the parity would compare the CPU with itself.
        if (Gpu.Shared.Fallback is { } why) Assert.Skip($"this machine scores on the CPU: {why}");
        var shared = new Producer(new Consumer(pieces, embedder, Gpu.Shared, 1), Step).Propose(problems, current);
        Assert.Equal(cpu, shared);
    }

    [Fact]
    public void C02_the_loop_settings_live_in_the_settings_source_and_are_usable()
    {
        var count = Settings.Positive("CandidatesVerified");
        var step = float.Parse(Settings.Value("ProducerGridStep"), CultureInfo.InvariantCulture);
        Assert.NotEmpty(Producer.Grid(step));
        _ = new Loop(World(), new FakeJudge(), new Store(Dir), step, count);
    }

    // Input grammar

    [Fact]
    public void C03_held_out_problems_are_read_baked_and_loaded_and_a_file_without_them_has_none()
    {
        var baked = Nst.Baked.Parse("# Knowledge\n\n## a\n\nA.\n\n## b\n\nB.\n\n# Problems\n\n- p -> a\n\n# Held-out problems\n\n- h -> b\n- i -> a, b\n");
        Assert.Equal([("p", "a")], baked.Problems.Select(p => (p.Text, string.Join('|', p.Relevant))));
        Assert.Equal([("h", "b"), ("i", "a|b")], baked.HeldOut.Select(p => (p.Text, string.Join('|', p.Relevant))));
        var file = Path.Combine(root, "baked.json");
        File.WriteAllText(file, baked.Json());
        Assert.Contains("\"heldOut\"", File.ReadAllText(file));
        Assert.Equal(["h", "i"], Nst.Baked.Load(file).HeldOut.Select(p => p.Text));
        File.WriteAllText(file, "{\"knowledge\": [], \"problems\": []}");
        Assert.Empty(Nst.Baked.Load(file).HeldOut);
    }

    [Fact]
    public void C03_a_held_out_problem_naming_an_unknown_id_is_refused() =>
        Assert.Equal("unknown knowledge ids: c",
            Assert.Throws<FormatException>(() => Nst.Baked.Parse("# Knowledge\n\n## a\n\nA.\n\n# Held-out problems\n\n- h -> c\n")).Message);

    [Fact]
    public void C03_the_shipped_knowledge_holds_held_out_problems()
    {
        var written = Nst.Baked.Parse(File.ReadAllText(Path.Combine(Repo.Root, "knowledge", "knowledge.md")));
        Assert.NotEmpty(written.HeldOut);
        Assert.Equal(written.HeldOut.Select(p => p.Text), Nst.Baked.Load(Path.Combine(Repo.Root, "knowledge", "baked.json")).HeldOut.Select(p => p.Text));
    }

    [Fact]
    public void C04_the_grid_is_every_split_of_one_into_multiples_of_the_step_in_order()
    {
        var grid = Producer.Grid(Step);
        Assert.Equal(15, grid.Count);
        Assert.Equal(grid.Count, grid.Distinct().Count());
        foreach (var s in grid)
        {
            Assert.Equal(Strategy.Width, s.Weights.Length);
            Assert.All(s.Weights, w => Assert.Equal(Math.Round(w * 4), w * 4, 1e-6));
            Assert.All(s.Weights, w => Assert.InRange(w, 0f, 1f));
            Assert.Equal(1, s.Weights.Sum(), 1e-6);
        }
        Assert.Equal(grid.OrderBy(s => s.Weights[Semantic]).ThenBy(s => s.Weights[Keyword]), grid);
        Assert.Equal(66, Producer.Grid(0.1f).Count);
        Assert.Contains(new Strategy(0.1f, 0.2f, 0.7f), Producer.Grid(0.1f));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void C05_a_loop_that_may_judge_no_candidate_is_refused(int count) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new Loop(World(), new FakeJudge(), new Store(Dir), Step, count));

    // Edge values

    [Fact]
    public void C06_a_strategy_that_solves_every_problem_ends_the_loop_with_success_and_no_change()
    {
        var store = Seed(Current);
        var retrieval = new FakeRetrieval();
        foreach (var p in Known) retrieval.Rules[p.Text] = s => s.Equals(Current);
        var judge = new FakeJudge();
        using var output = new StringWriter();
        Assert.Equal(0, new Loop(retrieval, judge, store, Step, Most).Run(output, Input(Known, P("h0"))));
        Assert.Equal([Current], retrieval.Calls.Single().Strategies);
        Assert.Empty(judge.Calls);
        Assert.Single(new Store(Dir).Records());
        Assert.Contains(Current.ToString(), output.ToString());
    }

    [Fact]
    public void C06_zero_problems_count_as_all_solved()
    {
        var judge = new FakeJudge();
        using var output = new StringWriter();
        Assert.Equal(0, new Loop(World(), judge, Seed(Current), Step, Most).Run(output, Input([])));
        Assert.Empty(judge.Calls);
    }

    [Fact]
    public void C07_no_candidate_that_beats_the_current_strategy_is_a_failure_with_nothing_judged()
    {
        var retrieval = World();
        retrieval.Rules["k1"] = _ => false;
        retrieval.Rules["k2"] = _ => false;
        Assert.Empty(new Producer(retrieval, Step).Propose(Known, Current));
        var judge = new FakeJudge();
        using var output = new StringWriter();
        Assert.Equal(1, new Loop(retrieval, judge, Seed(Current), Step, Most).Run(output, Input(Known, P("h0"))));
        Assert.Empty(judge.Calls);
        Assert.Single(new Store(Dir).Records());
        Assert.Equal(Stays, Lines(output)[^1]);
    }

    [Fact]
    public void C08_ties_are_ordered_by_distance_to_the_current_strategy_then_by_grid_order() =>
        Assert.Equal(Expected, new Producer(World(), Step).Propose(Known, Current));

    [Fact]
    public void C08_a_candidate_that_solves_fewer_does_not_split_a_tie_among_those_that_solve_more()
    {
        // Against this current strategy, (0, 0.6, 0.4) is about 0.66666571 away, (0.5, 0, 0.5) about 0.66666668 and (0.4, 0.6, 0)
        // about 0.66666767. The two that solve both problems are within the tie of each other, so grid order puts (0.4, 0.6, 0)
        // first; the one that solves only k0 is nearer than both and must not start their tier. A grid of tenths holds all three.
        Strategy[] both = [new(0.5f, 0f, 0.5f), new(0.4f, 0.6f, 0f)];
        var retrieval = new FakeRetrieval();
        retrieval.Rules["k0"] = s => s.Equals(new Strategy(0f, 0.6f, 0.4f)) || both.Contains(s);
        retrieval.Rules["k1"] = s => both.Contains(s);
        Strategy[] expected = [new(0.4f, 0.6f, 0f), new(0.5f, 0f, 0.5f), new(0f, 0.6f, 0.4f)];
        Assert.Equal(expected, new Producer(retrieval, 0.1f).Propose([P("k0"), P("k1")], new Strategy(0.33333284f, 0.33333334f, 0.33333382f)));
    }

    [Fact]
    public void C08_a_tier_holds_the_distances_within_1e_6_of_its_nearest()
    {
        // Against this current strategy, A = (0, 0.6, 0.4) is about 0.66666571 away, C = (0.5, 0, 0.5) about 0.66666668 and
        // B = (0.4, 0.6, 0) about 0.66666767; grid order is A, B, C. The tier starts at A and holds C, within 1e-6 of A, but not
        // B, about 2e-6 from A, though B is within 1e-6 of C. So B starts the next tier and comes after C.
        Strategy[] solving = [new(0f, 0.6f, 0.4f), new(0.4f, 0.6f, 0f), new(0.5f, 0f, 0.5f)];
        var retrieval = new FakeRetrieval();
        retrieval.Rules["k0"] = s => solving.Any(c => s.Weights.SequenceEqual(c.Weights));
        Strategy[] expected = [new(0f, 0.6f, 0.4f), new(0.5f, 0f, 0.5f), new(0.4f, 0.6f, 0f)];
        Assert.Equal(expected, new Producer(retrieval, 0.1f).Propose([P("k0")], new Strategy(0.33333284f, 0.33333334f, 0.33333382f)));
    }

    public static TheoryData<float> NotDividingOne => new() { float.NaN, 0f, -0.25f, 1.5f, 0.3f, 0.4f, 0.15f };

    [Theory]
    [MemberData(nameof(NotDividingOne))]
    public void C09_a_step_that_does_not_divide_one_is_refused_before_any_scoring(float step)
    {
        var retrieval = World();
        Assert.Throws<ArgumentOutOfRangeException>(() => Producer.Grid(step));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Producer(retrieval, step));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Loop(retrieval, new FakeJudge(), new Store(Dir), step, Most));
        Assert.Empty(retrieval.Calls);
        Assert.False(Directory.Exists(Dir));
    }

    [Theory]
    [InlineData(1f, 3)]
    [InlineData(0.5f, 6)]
    [InlineData(0.2f, 21)]
    [InlineData(0.1f, 66)]
    [InlineData(0.05f, 231)]
    public void C09_a_step_that_divides_one_within_float_error_gives_the_whole_grid(float step, int count) =>
        Assert.Equal(count, Producer.Grid(step).Count);

    [Fact]
    public void C10_zero_held_out_problems_still_run_the_loop_and_say_so()
    {
        var judge = new FakeJudge { Approves = _ => true };
        using var output = new StringWriter();
        Assert.Equal(0, new Loop(World(), judge, Seed(Current), Step, Most).Run(output, Input(Known)));
        Assert.Empty(judge.Calls.Single().HeldOut);
        Assert.Equal(Expected[0], new Store(Dir).Strategy());
        Assert.Contains("no held-out problems", output.ToString());
    }

    [Fact]
    public void C11_baking_refuses_a_problem_that_is_both_known_and_held_out() =>
        Assert.Equal("a problem is both known and held out: p",
            Assert.Throws<FormatException>(() => Nst.Baked.Parse("# Knowledge\n\n## a\n\nA.\n\n# Problems\n\n- p -> a\n\n# Held-out problems\n\n-  p  -> a\n")).Message);

    [Fact]
    public void C11_a_loop_given_an_overlap_scores_judges_and_records_nothing()
    {
        var retrieval = World();
        var judge = new FakeJudge { Approves = _ => true };
        using var output = new StringWriter();
        Assert.Equal(1, new Loop(retrieval, judge, Seed(Current), Step, Most).Run(output, Input(Known, P(" k1 "))));
        Assert.Empty(retrieval.Calls);
        Assert.Empty(judge.Calls);
        Assert.Single(new Store(Dir).Records());
        Assert.Contains("a problem is both known and held out: k1", output.ToString());
        Assert.Contains("the strategy stays", Lines(output)[^1]);
    }

    // Failure and recovery

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void C12_a_gpu_that_fails_mid_scoring_fails_the_loop_and_the_next_run_recovers(int call)
    {
        var retrieval = World();
        retrieval.Fault = n => n == call ? new InvalidOperationException("the CUDA kernel failed with CUDA error 700") : null;
        var judge = new FakeJudge { Approves = _ => true };
        var loop = new Loop(retrieval, judge, Seed(Current), Step, Most);
        using var output = new StringWriter();
        Assert.Equal(1, loop.Run(output, Input(Known, P("h0"))));
        Assert.Contains("CUDA error 700", output.ToString());
        Assert.Contains("the strategy stays", Lines(output)[^1]);
        Assert.Equal(call, retrieval.Calls.Count);
        Assert.Empty(judge.Calls);
        Assert.Single(new Store(Dir).Records());
        Assert.Equal(Current, new Store(Dir).Strategy());

        retrieval.Fault = _ => null;
        using var rerun = new StringWriter();
        Assert.Equal(0, loop.Run(rerun, Input(Known, P("h0"))));
        Assert.Equal(Expected[0], new Store(Dir).Strategy());
    }

    [Fact]
    public void C13_a_verifier_that_refuses_every_candidate_records_each_and_keeps_the_strategy()
    {
        var judge = new FakeJudge();
        using var output = new StringWriter();
        Assert.Equal(1, new Loop(World(), judge, Seed(Current), Step, Most).Run(output, Input(Known, P("h0"))));
        Assert.Equal(Most, judge.Calls.Count);
        var records = new Store(Dir).Records().Skip(1).ToList();
        Assert.Equal(Most, records.Count);
        Assert.All(records, r => Assert.False((bool)r["approved"]!));
        Assert.Equal(Stays, Lines(output)[^1]);
        Assert.Equal(Current, new Store(Dir).Strategy());
    }

    [Fact]
    public void C14_a_verdict_the_store_cannot_write_stops_the_loop_at_once()
    {
        // A store whose folder is a file cannot write anything, and reads as the initial strategy.
        var file = Path.Combine(root, "a-file");
        File.WriteAllText(file, "");
        var store = new Store(file);
        var start = store.Strategy();
        var judge = new FakeJudge();
        using var output = new StringWriter();
        Assert.Equal(1, new Loop(World(), judge, store, Step, Most).Run(output, Input(Known, P("h0"))));
        Assert.Single(judge.Calls);
        Assert.Contains("the strategy stays", Lines(output)[^1]);
        Assert.Equal(start, new Store(file).Strategy());
    }

    [Fact]
    public void C14_an_approved_strategy_the_store_cannot_write_leaves_the_last_one_and_the_next_run_recovers()
    {
        var store = Seed(Current);
        // A folder where the approved strategy is written aside makes that write fail.
        Directory.CreateDirectory(store.Partial);
        var judge = new FakeJudge { Approves = _ => true };
        var loop = new Loop(World(), judge, store, Step, Most);
        using var output = new StringWriter();
        Assert.Equal(1, loop.Run(output, Input(Known, P("h0"))));
        Assert.Single(judge.Calls);
        Assert.Contains("the strategy stays", Lines(output)[^1]);
        Assert.Equal(Current, new Store(Dir).Strategy());

        Directory.Delete(store.Partial);
        using var rerun = new StringWriter();
        Assert.Equal(0, loop.Run(rerun, Input(Known, P("h0"))));
        Assert.Equal(Expected[0], new Store(Dir).Strategy());
    }

    [Fact]
    public void C14_an_approval_the_history_cannot_take_leaves_the_last_strategy()
    {
        var store = Seed(Current);
        var history = Path.Combine(Dir, "history.jsonl");
        File.SetAttributes(history, FileAttributes.ReadOnly);
        try
        {
            var judge = new FakeJudge { Approves = _ => true };
            using var output = new StringWriter();
            Assert.Equal(1, new Loop(World(), judge, store, Step, Most).Run(output, Input(Known, P("h0"))));
            Assert.Single(judge.Calls);
            Assert.Contains("the strategy stays", Lines(output)[^1]);
            Assert.Equal(Current, new Store(Dir).Strategy());
            Assert.Single(new Store(Dir).Records());
        }
        finally { File.SetAttributes(history, FileAttributes.Normal); }
    }

    [Fact]
    public void C15_a_death_between_verdict_and_record_leaves_the_store_as_it_was_and_the_next_run_judges_again()
    {
        var store = Seed(Current);
        var dying = new FakeJudge { Approves = _ => true, Then = _ => throw new Died() };
        using var output = new StringWriter();
        Assert.Equal(1, new Loop(World(), dying, store, Step, Most).Run(output, Input(Known, P("h0"))));
        Assert.Single(dying.Calls);
        Assert.Single(new Store(Dir).Records());
        Assert.Equal(Current, new Store(Dir).Strategy());

        var judge = new FakeJudge { Approves = _ => true };
        using var rerun = new StringWriter();
        Assert.Equal(0, new Loop(World(), judge, new Store(Dir), Step, Most).Run(rerun, Input(Known, P("h0"))));
        Assert.Equal(Current, judge.Calls.Single().Current);
        Assert.Equal(2, new Store(Dir).Records().Count);
        Assert.Equal(Expected[0], new Store(Dir).Strategy());
    }

    [Fact]
    public void C15_a_strategy_a_dead_process_left_aside_changes_nothing()
    {
        var store = Seed(Current);
        File.WriteAllText(store.Partial.Replace($".{Environment.ProcessId}.partial", ".1.partial", StringComparison.Ordinal), "{\"Weights\": [1");
        var judge = new FakeJudge();
        using var output = new StringWriter();
        Assert.Equal(1, new Loop(World(), judge, store, Step, Most).Run(output, Input(Known, P("h0"))));
        Assert.All(judge.Calls, c => Assert.Equal(Current, c.Current));
        Assert.Equal(Current, new Store(Dir).Strategy());
    }

    // Properties

    [Fact]
    public void C16_the_producer_holds_no_criteria_and_proposes_only_grid_weights()
    {
        var constructor = Assert.Single(typeof(Producer).GetConstructors());
        Assert.Equal([typeof(IRetrieval), typeof(float)], constructor.GetParameters().Select(p => p.ParameterType));
        Type[] criteria = [typeof(Verifier), typeof(ICandidateJudge), typeof(Store), typeof(Jev), typeof(ILeanRunner), typeof(double)];
        Assert.DoesNotContain(typeof(Producer).GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public),
            f => criteria.Any(c => c.IsAssignableFrom(f.FieldType)));
        var grid = Producer.Grid(Step);
        Assert.All(new Producer(World(), Step).Propose(Known, Current), c => Assert.Contains(c, grid));
        var judge = new FakeJudge();
        using var output = new StringWriter();
        new Loop(World(), judge, Seed(Current), Step, Most).Run(output, Input(Known, P("h0")));
        Assert.All(judge.Calls, c => Assert.Contains(c.Candidate, grid));
    }

    [Fact]
    public void C17_the_producer_never_sees_a_held_out_problem()
    {
        var propose = typeof(Producer).GetMethod(nameof(Producer.Propose))!;
        Assert.Single(propose.GetParameters(), p => p.ParameterType == typeof(IReadOnlyList<Problem>));
        var retrieval = World();
        retrieval.Rules["h0"] = s => s.Weights[Semantic] >= 0.45f;
        var judge = new FakeJudge();
        using var output = new StringWriter();
        new Loop(retrieval, judge, Seed(Current), Step, Most).Run(output, Input(Known, P("h0"), P("h1")));
        Assert.NotEmpty(retrieval.Calls);
        Assert.All(retrieval.Calls, c => Assert.DoesNotContain(c.Problems, t => t.StartsWith('h')));
        Assert.NotEmpty(judge.Calls);
        Assert.All(judge.Calls, c => Assert.Equal(["k0", "k1", "k2"], c.Known));
        Assert.All(judge.Calls, c => Assert.Equal(["h0", "h1"], c.HeldOut));
    }

    [Fact]
    public void C18_the_producer_scores_the_whole_grid_in_one_pass_and_proposes_the_most_solved_first()
    {
        var retrieval = new FakeRetrieval();
        retrieval.Rules["k0"] = s => s.Weights[Keyword] >= 0.2f;
        retrieval.Rules["k1"] = s => s.Weights[Semantic] >= 0.2f;
        retrieval.Rules["k2"] = s => s.Weights[Relation] >= 0.45f;
        // The current strategy solves k0 alone; one grid strategy solves all three.
        var current = new Strategy(0f, 0.75f, 0.25f);
        var proposed = new Producer(retrieval, Step).Propose(Known, current);
        var call = Assert.Single(retrieval.Calls);
        Assert.Equal(Producer.Grid(Step).Count + 1, call.Strategies.Length);
        Assert.Contains(current, call.Strategies);
        Assert.All(Producer.Grid(Step), s => Assert.Contains(s, call.Strategies));
        Assert.Equal(new Strategy(0.25f, 0.25f, 0.5f), proposed[0]);
        int Solved(Strategy s) => retrieval.Rules.Values.Count(rule => rule(s));
        Assert.All(proposed, s => Assert.True(Solved(s) > Solved(current)));
        Assert.Equal(proposed.OrderByDescending(Solved), proposed);
        Assert.DoesNotContain(current, proposed);
    }

    [Fact]
    public void C19_at_most_the_candidate_count_is_judged_in_order()
    {
        var judge = new FakeJudge();
        using var output = new StringWriter();
        new Loop(World(), judge, Seed(Current), Step, Most).Run(output, Input(Known, P("h0")));
        Assert.Equal(Expected.Take(Most), judge.Calls.Select(c => c.Candidate));
    }

    [Fact]
    public void C19_judging_stops_at_the_first_approval()
    {
        var judge = new FakeJudge { Approves = n => n == 2 };
        using var output = new StringWriter();
        Assert.Equal(0, new Loop(World(), judge, Seed(Current), Step, Most).Run(output, Input(Known, P("h0"))));
        Assert.Equal(Expected.Take(2), judge.Calls.Select(c => c.Candidate));
        Assert.Equal(Expected[1], new Store(Dir).Strategy());
    }

    [Fact]
    public void C20_every_verdict_is_recorded_in_order_before_the_next_candidate_is_judged()
    {
        var judge = new FakeJudge { Approves = n => n == Most };
        // At call n, the n - 1 verdicts before it and the seed are already in the store.
        judge.Then = n => Assert.Equal(n, new Store(Dir).Records().Count);
        using var output = new StringWriter();
        Assert.Equal(0, new Loop(World(), judge, Seed(Current), Step, Most).Run(output, Input(Known, P("h0"))));
        var records = new Store(Dir).Records().Skip(1).ToList();
        Assert.Equal(judge.Calls.Select(c => c.Candidate.ToString()), records.Select(Weights));
        Assert.Equal(Enumerable.Range(1, Most), records.Select(r => (int)r["evidence"]!["call"]!));
        Assert.Equal(Enumerable.Range(1, Most).Select(n => n == Most), records.Select(r => (bool)r["approved"]!));
    }

    [Fact]
    public void C21_an_approved_strategy_is_where_the_next_run_starts()
    {
        using var first = new StringWriter();
        Assert.Equal(0, new Loop(World(), new FakeJudge { Approves = _ => true }, Seed(Current), Step, Most).Run(first, Input(Known, P("h0"))));
        Assert.Equal(Expected[0], new Store(Dir).Strategy());
        var retrieval = World();
        using var output = new StringWriter();
        new Loop(retrieval, new FakeJudge(), new Store(Dir), Step, Most).Run(output, Input(Known, P("h0")));
        Assert.Equal([Expected[0]], retrieval.Calls[0].Strategies);
        Assert.Contains(Expected[0].ToString(), output.ToString());
    }

    [Theory]
    [InlineData("refused")]
    [InlineData("gpu")]
    [InlineData("judge")]
    [InlineData("nothing")]
    public void C22_a_failed_loop_leaves_the_strategy_unchanged(string fault)
    {
        var retrieval = World();
        var judge = new FakeJudge();
        if (fault == "gpu") retrieval.Fault = n => n == 1 ? new InvalidOperationException("the CUDA kernel failed with CUDA error 700") : null;
        if (fault == "judge") judge.Then = _ => throw new InvalidOperationException("the judge broke");
        if (fault == "nothing") retrieval.Rules["k1"] = retrieval.Rules["k2"] = _ => false;
        using var output = new StringWriter();
        Assert.Equal(1, new Loop(retrieval, judge, Seed(Current), Step, Most).Run(output, Input(Known, P("h0"))));
        Assert.Equal(Current, new Store(Dir).Strategy());
    }

    [Fact]
    public void C23_improve_has_three_exits()
    {
        var all = new FakeRetrieval();
        foreach (var p in Known) all.Rules[p.Text] = _ => true;
        using var solvedOutput = new StringWriter();
        Assert.Equal(0, new Loop(all, new FakeJudge(), Seed(Current), Step, Most).Run(solvedOutput, Input(Known, P("h0"))));
        Assert.Contains(Current.ToString(), solvedOutput.ToString());

        using var approvedOutput = new StringWriter();
        Assert.Equal(0, new Loop(World(), new FakeJudge { Approves = n => n == 2 }, new Store(Dir), Step, Most).Run(approvedOutput, Input(Known, P("h0"))));
        var lines = Lines(approvedOutput);
        Assert.Contains(lines, l => l.Contains(Expected[0].ToString()) && l.Contains("refused") && l.Contains("{\"call\":1}"));
        Assert.Contains(lines, l => l.Contains(Expected[1].ToString()) && l.Contains("approved") && l.Contains("{\"call\":2}"));

        using var refusedOutput = new StringWriter();
        Assert.Equal(1, new Loop(World(), new FakeJudge(), new Store(Dir), Step, Most).Run(refusedOutput, Input(Known, P("h0"))));
        Assert.Equal(Stays, Lines(refusedOutput)[^1]);
    }

    /// <summary>A loop judged by the real Verifier over the standard world, with a Lean that checks and a Jev that agrees.</summary>
    Loop Verified(FakeRetrieval retrieval) =>
        new(retrieval, new VerifierJudge(new Verifier(retrieval, new Jev(new AgreeingJev(), "jev-test", () => "test-key"), new CheckingLean(),
            Path.Combine(AppContext.BaseDirectory, "lean", "Article0.lean"),
            double.Parse(Settings.Value("JevFitFloor"), CultureInfo.InvariantCulture))), Seed(Current), Step, Most);

    [Fact]
    public void C24_the_verifier_approves_a_candidate_that_also_solves_more_held_out_problems()
    {
        var retrieval = World();
        retrieval.Rules["k2"] = _ => false;
        retrieval.Rules["h0"] = s => s.Weights[Semantic] >= 0.45f;
        using var output = new StringWriter();
        Assert.Equal(0, Verified(retrieval).Run(output, Input(Known, P("h0"))));
        Assert.Equal(new Strategy(0.5f, 0.5f, 0f), new Store(Dir).Strategy());
    }

    [Fact]
    public void C24_the_verifier_refuses_a_candidate_that_loses_a_held_out_problem()
    {
        var retrieval = World();
        retrieval.Rules["k2"] = _ => false;
        retrieval.Rules["h0"] = s => s.Weights[Semantic] >= 0.45f;
        // The current strategy solves h1; the one candidate that solves more known problems does not.
        retrieval.Rules["h1"] = s => s.Weights[Keyword] >= 0.7f;
        using var output = new StringWriter();
        Assert.Equal(1, Verified(retrieval).Run(output, Input(Known, P("h0"), P("h1"))));
        Assert.Equal(Current, new Store(Dir).Strategy());
        var refused = new Store(Dir).Records()[^1];
        Assert.False((bool)refused["approved"]!);
        Assert.Contains("h1", refused["evidence"]!["regressed"]!.AsArray().Select(n => (string)n!));
    }

    [Fact]
    public void C12_a_gpu_that_fails_while_the_verifier_scores_stops_the_loop()
    {
        var retrieval = World();
        // Call 1 counts, call 2 proposes, call 3 is the Verifier's on the first candidate.
        retrieval.Fault = n => n == 3 ? new InvalidOperationException("the CUDA kernel failed with CUDA error 700") : null;
        using var output = new StringWriter();
        Assert.Equal(1, Verified(retrieval).Run(output, Input(Known, P("h0"))));
        Assert.Equal(3, retrieval.Calls.Count);
        Assert.Contains("the strategy stays", Lines(output)[^1]);
        Assert.Equal(Current, new Store(Dir).Strategy());
        var records = new Store(Dir).Records();
        Assert.Equal(2, records.Count);
        Assert.False((bool)records[^1]["approved"]!);
    }
}
