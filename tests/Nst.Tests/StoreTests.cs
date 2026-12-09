using System.Globalization;
using System.Text.Json.Nodes;
using Xunit;

namespace Nst.Tests;

/// <summary>The store carries only an approved strategy into the next run, and records every verdict.</summary>
public sealed class StoreTests : IDisposable
{
    /// <summary>This test's own folder, deleted when the test ends.</summary>
    readonly string root = Directory.CreateTempSubdirectory("nst-test-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    string Dir => Path.Combine(root, "store");

    [Fact]
    public void Keeps_an_approved_strategy_for_the_next_run_and_records_a_rejected_one_without_using_it()
    {
        var initial = new Store(Dir).Strategy();
        Assert.Equal(Settings.Value("InitialStrategy"), initial.ToString());
        new Store(Dir).Record(new(0.5f, 0.5f, 0), approved: false, []);
        Assert.Equal(initial, new Store(Dir).Strategy());
        new Store(Dir).Record(new(0.6f, 0.3f, 0.1f), approved: true, new JsonObject { ["solved"] = 4 });
        Assert.Equal(new Strategy(0.6f, 0.3f, 0.1f), new Store(Dir).Strategy());
        Assert.Equal([(false, "0.5;0.5;0"), (true, "0.6;0.3;0.1")], new Store(Dir).Records().Select(r =>
            ((bool)r["approved"]!, string.Join(';', r["candidate"]!["Weights"]!.AsArray().Select(w => ((float)w!).ToString(CultureInfo.InvariantCulture))))));
        // The verdict lines are the only copy of the approved strategy.
        Assert.Equal(["history.jsonl"], Directory.GetFiles(Dir).Select(Path.GetFileName));
    }

    [Fact]
    public void An_approval_whose_verdict_line_cannot_be_written_does_not_become_the_strategy()
    {
        var store = new Store(Dir);
        store.Record(new(0.6f, 0.3f, 0.1f), approved: true, []);
        // A reader that shares the file only for reading makes the append fail.
        using (new FileStream(Path.Combine(Dir, "history.jsonl"), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Throws<IOException>(() => store.Record(new(1, 0, 0), approved: true, []));
        Assert.Equal(new Strategy(0.6f, 0.3f, 0.1f), new Store(Dir).Strategy());
        Assert.Single(new Store(Dir).Records());
    }

    [Fact]
    public void A_strategy_that_is_not_Width_weights_is_refused_and_nothing_is_written()
    {
        var store = new Store(Dir);
        store.Record(new(0.6f, 0.3f, 0.1f), approved: true, []);
        var refused = Record.Exception(() => store.Record(new Strategy(1f, 0f), approved: true, []));
        // A two-weight approval once stored made every later read of the strategy throw.
        Assert.Equal(new Strategy(0.6f, 0.3f, 0.1f), new Store(Dir).Strategy());
        Assert.Single(new Store(Dir).Records());
        Assert.IsType<ArgumentException>(refused);
    }

    [Fact]
    public void A_hand_written_approved_line_that_is_not_Width_weights_fails_naming_the_file()
    {
        Directory.CreateDirectory(Dir);
        var history = Path.Combine(Dir, "history.jsonl");
        File.WriteAllText(history, """{"at":"2026-12-09T00:00:00Z","candidate":{"Weights":[1,0]},"approved":true,"evidence":{}}""" + "\n");
        Assert.Contains(history, Assert.Throws<InvalidOperationException>(() => new Store(Dir).Strategy()).Message);
    }

    [Fact]
    public void One_evidence_object_recorded_twice_is_kept_on_both_lines_and_stays_the_callers()
    {
        var store = new Store(Dir);
        var evidence = new JsonObject { ["solved"] = 4 };
        store.Record(new(0.5f, 0.5f, 0), approved: false, evidence);
        store.Record(new(0.6f, 0.3f, 0.1f), approved: true, evidence);
        Assert.Equal([4, 4], new Store(Dir).Records().Select(r => (int)r["evidence"]!["solved"]!));
        Assert.Null(evidence.Parent);
    }
}
