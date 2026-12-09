using Xunit;

namespace Nst.Tests;

/// <summary>An order's worktree goes away once its work ends, its branch kept, unless it holds files not committed.</summary>
public sealed class WorkFolderTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("nst-test-").FullName;

    public void Dispose()
    {
        foreach (var f in Directory.GetFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(root, recursive: true);
    }

    static string Git(string cwd, params string[] args)
    {
        var (code, said, error) = Proc.Run("git", args, cwd, 60000);
        Assert.True(code == 0, said + error);
        return said.Trim();
    }

    [Fact]
    public void An_ended_clean_orders_worktree_is_removed_and_its_branch_stays_and_one_with_files_not_committed_stays()
    {
        var repo = Directory.CreateDirectory(Path.Combine(root, "repo")).FullName;
        Git(repo, "init", "-q", "-b", "main");
        File.WriteAllText(Path.Combine(repo, "a.txt"), "a\n");
        Git(repo, "add", "a.txt");
        Git(repo, "-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "-m", "a");
        var (clean, dirty) = (Path.Combine(root, "clean"), Path.Combine(root, "dirty"));
        Git(repo, "worktree", "add", "-q", "-b", "order-1", clean);
        Git(repo, "worktree", "add", "-q", "-b", "order-2", dirty);
        File.WriteAllText(Path.Combine(dirty, "b.txt"), "not committed\n");
        var folders = new GitWorkFolders();
        Assert.False(folders.Linked(repo));
        Assert.True(folders.Linked(clean));
        var journal = new OrderJournal(Path.Combine(root, "orders.json"));
        journal.Add(WorkOrder.Parse(clean, "one", 4000));
        journal.Add(WorkOrder.Parse(dirty, "two", 4000));
        var pane = new FakePane();
        var handoff = new Handoff(pane, new FakeTabs(), journal, new(TaskMax: 4000, ConsumerMax: 2, HandTries: 3, ResultMs: 60_000, DeliveryMs: 5_000), new FakeClock(), folders);
        for (var i = 0; i < 50 && handoff.Step(); i++) { }
        Assert.False(Directory.Exists(clean));
        Assert.Equal("order-1", Git(repo, "branch", "--list", "order-1").TrimStart('*', ' ', '+'));
        Assert.True(File.Exists(Path.Combine(dirty, "b.txt")));
        Assert.Contains($"order [1]: its folder {clean} was removed; its branch stays", pane.Shown.ToString());
        Assert.Contains($"nst: order 2: done, but its folder {dirty} stays: it holds files not committed: b.txt", pane.Shown.ToString());
    }
}
