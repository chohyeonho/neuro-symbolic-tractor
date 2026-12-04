using System.Diagnostics;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>Verifies a Producer's candidate on its own, apart from the Producer: Lean proof, C# regression gate, and Jev.</summary>
/// <remarks>The criteria live here and in lean/Article0.lean; a candidate is only weights, so it cannot carry criteria of its own.</remarks>
public sealed class Verifier(Consumer consumer, IJudge judge, string leanDir, double fitFloor)
{
    /// <summary>Article 0's approval rule for a weights change: no regression, strictly more solved, and a fit.</summary>
    /// <remarks>Lean proves its properties for `verify` in lean/Article0.lean, not for this code; VerifierTests runs this on the cases Lean checks there.</remarks>
    public static bool Approve(bool[] before, bool[] after, bool fits) =>
        before.Length == after.Length && before.Zip(after).All(x => !x.First || x.Second) && after.Count(x => x) > before.Count(x => x) && fits;

    /// <summary>Null when Lean checks the proofs in dir with no error and no sorry, else why not.</summary>
    public static string? Proved(string dir)
    {
        try
        {
            var lean = new ProcessStartInfo("lean", [Path.Combine(dir, "Article0.lean")]) { WorkingDirectory = dir, RedirectStandardOutput = true, RedirectStandardError = true };
            using var p = Process.Start(lean)!;
            var output = p.StandardOutput.ReadToEndAsync();
            var errors = p.StandardError.ReadToEnd();
            p.WaitForExit();
            var text = output.Result + errors;
            return p.ExitCode == 0 && !text.Contains("sorry") ? null : $"Lean did not check Article 0 (exit {p.ExitCode}): {text.Trim()}";
        }
        catch (Exception e) { return $"could not run Lean: {e.Message}"; }
    }

    /// <summary>Judges candidate against current on the given problems, which the loop keeps from the Producer, and returns the verdict with its evidence.</summary>
    public (bool Approved, JsonObject Evidence) Verify(IReadOnlyList<Problem> problems, IReadOnlyList<Knowledge> knowledge, Strategy current, Strategy candidate)
    {
        var proof = Proved(leanDir);
        var retrieved = consumer.Retrieve(consumer.Features(problems), [current, candidate]);
        bool[] Solved(string[][] ids) => [.. ids.Select((r, p) => problems[p].Relevant.All(r.Contains))];
        bool[] before = Solved(retrieved[0]), after = Solved(retrieved[1]);
        var text = knowledge.ToDictionary(k => k.Id, k => k.Text);
        var gained = Enumerable.Range(0, problems.Count).Where(p => after[p] && !before[p]).ToList();
        var (fit, jevError) = gained.Count == 0 ? ([], null)
            : judge.Fits([.. gained.Select(p => (problems[p].Text, retrieved[1][p].Select(id => text[id]).ToArray()))]);
        var fits = fit is not null && fit.All(f => f >= fitFloor);
        var evidence = new JsonObject
        {
            ["before"] = before.Count(x => x),
            ["after"] = after.Count(x => x),
            ["regressed"] = new JsonArray([.. Enumerable.Range(0, problems.Count).Where(p => before[p] && !after[p]).Select(p => JsonValue.Create(problems[p].Text))]),
            ["jev"] = fit is null ? jevError : new JsonArray([.. fit.Select(f => JsonValue.Create(f))]),
            ["lean"] = proof ?? "checked",
        };
        return (proof is null && Approve(before, after, fits), evidence);
    }
}
