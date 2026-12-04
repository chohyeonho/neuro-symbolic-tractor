using System.Text.Json.Nodes;
using Xunit;

namespace Nst.Tests;

/// <summary>The store carries only an approved strategy into the next run.</summary>
public class StoreTests
{
    [Fact]
    public void Keeps_an_approved_strategy_for_the_next_run_and_records_a_rejected_one_without_using_it()
    {
        var dir = Path.Combine(Path.GetTempPath(), "nst-store-" + Guid.NewGuid().ToString("N"));
        var initial = new Store(dir).Strategy();
        new Store(dir).Record(new(0.5f, 0.5f, 0), approved: false, []);
        Assert.Equal(initial, new Store(dir).Strategy());
        new Store(dir).Record(new(0.6f, 0.3f, 0.1f), approved: true, new JsonObject { ["solved"] = 2 });
        Assert.Equal((new Strategy(0.6f, 0.3f, 0.1f), 2), (new Store(dir).Strategy(), new Store(dir).Records().Count));
    }
}
