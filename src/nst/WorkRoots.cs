namespace Nst;

/// <summary>The folders nst may search, recall from, read and change on this machine: the machine file's WorkRoots key.</summary>
/// <remarks>The folders are this machine's own, so they live in the machine file and never in this repository.</remarks>
public static class WorkRoots
{
    /// <summary>The machine file key that lists the work roots.</summary>
    public const string Key = "WorkRoots";

    /// <summary>The work roots of the machine file the MachineFile setting names, as full paths.</summary>
    public static IReadOnlyList<string> Read()
    {
        var file = Settings.Full(Settings.Value("MachineFile"));
        return Read(Settings.Machine(file), file);
    }

    /// <summary>The work roots machine holds, as full paths; when the key is missing or empty, fails naming file and the line to add to it.</summary>
    public static IReadOnlyList<string> Read(IReadOnlyDictionary<string, IReadOnlyList<string>> machine, string file)
    {
        var roots = machine.TryGetValue(Key, out var list) ? list.Where(r => r.Trim().Length > 0).ToList() : [];
        if (roots.Count == 0)
            throw new InvalidOperationException($"machine file {file} has no {Key}; add this line to its object, naming each folder nst may work in: \"{Key}\": [\"<folder>\", \"<another folder>\"]");
        return [.. roots.Select(Settings.Full)];
    }
}
