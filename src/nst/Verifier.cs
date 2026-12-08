using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>What the Verifier needs of the Consumer: what each strategy retrieves for each problem, and a knowledge text.</summary>
public interface IRetrieval
{
    /// <summary>The ids each strategy retrieves for each problem: result[s][p] for strategy s and problem p.</summary>
    string[][][] Retrieve(IReadOnlyList<Problem> problems, IReadOnlyList<Strategy> strategies);

    /// <summary>The text of the knowledge with this id.</summary>
    string Text(string id);
}

/// <summary>A verdict on a candidate and the evidence it rests on.</summary>
public sealed record Verdict(bool Approved, JsonObject Evidence);

/// <summary>Verifies a Producer's candidate apart from the Producer: Article 0 in Lean, the regression gate, and Jev.</summary>
/// <remarks>The criteria come from this constructor only; a candidate is weights and carries none. See contracts/verification.md.</remarks>
public sealed class Verifier
{
    readonly IRetrieval retrieval;
    readonly Jev judge;
    readonly ILeanRunner lean;
    readonly string leanFile;
    readonly double fitFloor;

    /// <summary>Which problems each strategy solves, and a Jev case for each problem only the candidate solves.</summary>
    sealed record Solution(bool[] Before, bool[] After, List<JevCase> Gained);

    /// <summary>A Verifier whose criteria are the Lean file, the Lean runner, the judge and the fit floor given here.</summary>
    public Verifier(IRetrieval retrieval, Jev judge, ILeanRunner lean, string leanFile, double fitFloor)
    {
        if (fitFloor is not (>= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(fitFloor), fitFloor, "is not a probability from 0 to 1");
        (this.retrieval, this.judge, this.lean, this.leanFile, this.fitFloor) = (retrieval, judge, lean, leanFile, fitFloor);
    }

    /// <summary>Article 0's approval rule for a weights change: no regression, strictly more solved, and a fit.</summary>
    /// <remarks>Lean proves this rule as verify in lean/Article0.lean; the case lines at its end hold for this code too.</remarks>
    public static bool Approve(bool[] before, bool[] after, bool fits) =>
        before.Length == after.Length && before.Zip(after).All(x => !x.First || x.Second) && after.Count(x => x) > before.Count(x => x) && fits;

    /// <summary>Judges candidate against current on the known and held-out problems; never throws for a failed step.</summary>
    public Verdict Verify(IReadOnlyList<Problem> known, IReadOnlyList<Problem> heldOut, Strategy current, Strategy candidate)
    {
        var failed = new List<string>();
        var evidence = new JsonObject { ["lean"] = null, ["before"] = null, ["after"] = null, ["regressed"] = new JsonArray(), ["jev"] = null };

        var valid = Valid(current) && Valid(candidate);
        if (!valid) failed.Add("input");

        // Lean is checked on every call, so a proof weakened since the last call approves nothing from then on.
        var proof = Proof();
        evidence["lean"] = proof ?? "checked";
        if (proof is not null) failed.Add("lean");

        // A held-out problem is gated as a known one.
        IReadOnlyList<Problem> problems = [.. known, .. heldOut];
        string? why = null;
        var solved = valid ? Solve(problems, current, candidate, out why) : null;
        var fits = false;
        if (!valid) evidence["jev"] = "not asked: a strategy is not Strategy.Width finite weights";
        else if (solved is null)
        {
            failed.Add("consumer");
            evidence["jev"] = $"not asked: the retrieval failed ({why})";
        }
        else
        {
            var (before, after) = (solved.Before, solved.After);
            evidence["before"] = before.Count(x => x);
            evidence["after"] = after.Count(x => x);
            var regressed = Enumerable.Range(0, problems.Count).Where(p => before[p] && !after[p]).Select(p => JsonValue.Create(problems[p].Text)).ToArray();
            evidence["regressed"] = new JsonArray(regressed);
            if (regressed.Length > 0) failed.Add("regression");
            if (after.Count(x => x) <= before.Count(x => x)) failed.Add("more");
            // Jev judges only the newly solved problems, and is not asked when there are none.
            var answer = solved.Gained.Count == 0 ? new JevAnswer([], null) : judge.Fits(solved.Gained);
            fits = answer.Fit is { } fit && fit.All(p => p >= fitFloor);
            evidence["jev"] = answer.Fit is { } probabilities ? new JsonArray([.. probabilities.Select(p => JsonValue.Create(p))]) : answer.Error;
            if (!fits) failed.Add("jev");
        }

        evidence["failed"] = new JsonArray([.. failed.Select(f => JsonValue.Create(f))]);
        var approved = proof is null && solved is not null && Approve(solved.Before, solved.After, fits);
        return new(approved && failed.Count == 0, evidence);
    }

    static bool Valid(Strategy strategy) => strategy.Weights is { Length: Strategy.Width } weights && weights.All(float.IsFinite);

    /// <summary>Null when the Lean file is the Article 0 this nst was built with and Lean checks it with exit 0 and no sorry, else why not.</summary>
    string? Proof()
    {
        // Lean passes any file that checks, a comment alone among them, so the file must first be the one the build hashed.
        string hash;
        try { hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(leanFile))); }
        catch (Exception e) { return $"could not read the Lean file: {e.Message}"; }
        if (!string.Equals(hash, Settings.Find("Article0Sha256"), StringComparison.OrdinalIgnoreCase))
            return $"Lean did not check Article 0: {leanFile} is not the Article0.lean this nst was built with";

        int code;
        string output;
        try { (code, output) = lean.Check(leanFile); }
        catch (Exception e) { return $"could not run Lean: {e.Message}"; }
        if (output.Contains("sorry", StringComparison.Ordinal)) return $"Lean did not check Article 0: the proofs hold a sorry (exit {code})";
        return code == 0 ? null : $"Lean did not check Article 0 (exit {code}): {output.Trim()}";
    }

    /// <summary>What current and candidate solve, or null with the type of what failed when the retrieval throws or answers out of shape.</summary>
    Solution? Solve(IReadOnlyList<Problem> problems, Strategy current, Strategy candidate, out string? why)
    {
        why = null;
        try
        {
            var retrieved = retrieval.Retrieve(problems, [current, candidate]);
            if (retrieved is not [var was, var now] || was.Length != problems.Count || now.Length != problems.Count)
                throw new InvalidOperationException("the retrieval did not answer one list per strategy and problem");
            bool[] before = [.. problems.Select((p, i) => p.Relevant.All(was[i].Contains))];
            bool[] after = [.. problems.Select((p, i) => p.Relevant.All(now[i].Contains))];
            var gained = Enumerable.Range(0, problems.Count).Where(p => after[p] && !before[p])
                .Select(p => new JevCase(problems[p].Text, [.. now[p].Select(retrieval.Text)])).ToList();
            return new(before, after, gained);
        }
        catch (Exception e)
        {
            why = e.GetType().Name;
            return null;
        }
    }
}
