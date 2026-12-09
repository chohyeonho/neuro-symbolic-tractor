namespace Nst;

/// <summary>The commit-msg entry that a repository holding the hook nst once installed still calls on every commit: it passes
/// every message.</summary>
/// <remarks>nst no longer checks a commit's message: the commit action stores the message from its input and adds no credit line.
/// A hook installed earlier still runs nst commit-msg on each commit, the owner's own too, and would stop them all were the action
/// gone, so it stays as a pass that refuses nothing until those hooks are taken out. No model calls it.</remarks>
public static class CommitHook
{
    [NstAction("commit-msg", "what the commit-msg hook nst once installed calls with git's message file; it passes every message", 5)]
    public static int Check(TextWriter output, string file, string machineFile = "") => 0;
}
