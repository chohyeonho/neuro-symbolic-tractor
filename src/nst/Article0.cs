using System.Text.Json.Nodes;

namespace Nst;

/// <summary>A part of the system a step of self-improvement can set, as Part in lean/Article0.lean. The last three approve improvement.</summary>
public enum Part { Strategy, Weights, Relations, Criteria, Verifier, Authority }

/// <summary>Article 0 as nst keeps it on the store: the rule lean/Article0.lean proves, mirrored, so a step that skipped
/// approval or set an approving part is refused before any run uses what it set.</summary>
/// <remarks>This part keeps the third first principle; every refusal here prints its line word for word.</remarks>
public static class Article0
{
    /// <summary>The first principle this part keeps.</summary>
    public const string Line = "Put out a first draft and do the rest in parallel; wait only for review of hard-to-undo steps.";

    /// <summary>Whether part approves improvement, as approves in lean/Article0.lean.</summary>
    public static bool Approves(Part part) => part is Part.Criteria or Part.Verifier or Part.Authority;

    /// <summary>Whether a step is allowed, as allowed in lean/Article0.lean: approval passed it and it sets no approving part.</summary>
    public static bool Allowed(Part part, bool approved) => approved && !Approves(part);

    /// <summary>Whether evidence is a verifier's pass: Lean checked Article 0 and no gate failed.</summary>
    public static bool Passed(JsonNode? evidence) =>
        evidence?["lean"] is JsonValue lean && lean.TryGetValue<string>(out var checkedBy) && checkedBy == "checked"
        && evidence["failed"] is JsonArray { Count: 0 };

    /// <summary>The part a recorded candidate sets: the weights when it holds only Weights. A candidate that sets anything
    /// else sets a part the strategy does not have, so it is taken as one that approves: the rule fails closed.</summary>
    public static (Part Part, string Sets) PartOf(JsonNode? candidate)
    {
        var keys = candidate is JsonObject o ? o.Select(p => p.Key).ToList() : [];
        return keys is ["Weights"] ? (Part.Weights, "the weights") : (Part.Criteria, keys.Count == 0 ? "nothing nst can read" : string.Join(", ", keys));
    }

    /// <summary>Why a step that sets part with this approval is not allowed, or null when it is.</summary>
    public static string? Breach(Part part, string sets, bool approved, string where)
    {
        if (Allowed(part, approved)) return null;
        var why = !approved
            ? $"{where} sets {sets} with no verifier pass on record, a bypass, which is never allowed (bypass_never_allowed in lean/Article0.lean)"
            : $"{where} sets {sets}, a part that approves improvement, which is never allowed (approving_part_never_allowed in lean/Article0.lean)";
        return Refusal(why);
    }

    /// <summary>A refusal by this part: the principle line it keeps, word for word, then why.</summary>
    public static string Refusal(string why) => $"{Line} nst refuses: {why}.";
}
