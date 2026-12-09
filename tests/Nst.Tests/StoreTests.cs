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

    /// <summary>Evidence of a verifier pass: Lean checked Article 0 and no gate failed.</summary>
    internal static JsonObject Passed() => new() { ["lean"] = "checked", ["solved"] = 4, ["failed"] = new JsonArray() };

    [Fact]
    public void Keeps_an_approved_strategy_for_the_next_run_and_records_a_rejected_one_without_using_it()
    {
        var initial = new Store(Dir).Strategy();
        Assert.Equal(Settings.Value("InitialStrategy"), initial.ToString());
        new Store(Dir).Record(new(0.5f, 0.5f, 0), approved: false, []);
        Assert.Equal(initial, new Store(Dir).Strategy());
        new Store(Dir).Record(new(0.6f, 0.3f, 0.1f), approved: true, Passed());
        Assert.Equal(new Strategy(0.6f, 0.3f, 0.1f), new Store(Dir).Strategy());
        Assert.Equal([(false, "0.5;0.5;0"), (true, "0.6;0.3;0.1")], new Store(Dir).Records().Select(r =>
            ((bool)r["approved"]!, string.Join(';', r["candidate"]!["Weights"]!.AsArray().Select(w => ((float)w!).ToString(CultureInfo.InvariantCulture))))));
    }

    [Fact]
    public void A_write_that_stops_halfway_leaves_the_last_approved_strategy_whole()
    {
        var store = new Store(Dir);
        store.Record(new(0.6f, 0.3f, 0.1f), approved: true, Passed());
        // A folder where the new strategy is written aside makes that write fail before the active file is touched.
        Directory.CreateDirectory(store.Partial);
        Assert.Throws<UnauthorizedAccessException>(() => store.Record(new(1, 0, 0), approved: true, Passed()));
        Assert.Equal(new Strategy(0.6f, 0.3f, 0.1f), new Store(Dir).Strategy());
        // Nor is the candidate whose write failed recorded as approved.
        Assert.Single(new Store(Dir).Records());
    }
}
