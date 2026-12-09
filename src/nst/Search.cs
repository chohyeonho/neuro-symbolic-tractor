namespace Nst;

/// <summary>Finds where words are written: the places under Home and the work roots that hold them, best first, each with its line.</summary>
/// <remarks>It takes only the words. nst picks where to look, its index of Home and the work roots, and how much comes back, so a
/// call has no range to give and no folder to walk: the index is baked ahead of the call, behind it, never inside it.</remarks>
public static class Search
{
    [NstAction("search", "find where words are written: give only the words; prints the best places, each with its line", 2)]
    public static int Find(TextWriter output, string words)
    {
        var index = CorpusIndex.Shared();
        index.RefreshBehind(TimeSpan.FromMilliseconds(Settings.Positive("CorpusFreshMs")));
        if (index.Baked is null)
        {
            output.WriteLine("nst is indexing Home and the work roots for the first time; search again in a minute");
            return 1;
        }
        var lines = Recall.Lines(index, words, null, Settings.Positive("SearchPlaces"));
        if (lines.Count == 0)
        {
            output.WriteLine($"no place under Home and the work roots names a word of {words}");
            return 1;
        }
        foreach (var line in lines) output.WriteLine($"{line.Path}:{line.Line}: {line.Text}");
        return 0;
    }
}
