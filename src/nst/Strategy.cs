namespace Nst;

/// <summary>A retrieval strategy: how much each feature counts, in the order semantic, keyword, relation.</summary>
/// <remarks>The Producer may change these weights and nothing else.</remarks>
public sealed record Strategy(params float[] Weights)
{
    /// <summary>The features a strategy weighs: semantic, keyword, relation.</summary>
    public const int Width = 3;

    /// <summary>Equal when every weight is equal, not when the arrays are the same object.</summary>
    public bool Equals(Strategy? other) => other is not null && Weights.AsSpan().SequenceEqual(other.Weights);

    public override int GetHashCode() => Weights.Aggregate(0, (hash, weight) => HashCode.Combine(hash, weight));

    public override string ToString() => string.Join(';', Weights.Select(w => w.ToString(System.Globalization.CultureInfo.InvariantCulture)));
}
