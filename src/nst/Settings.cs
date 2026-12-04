using System.Reflection;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>Reads the NstSetting items that Directory.Build.props compiles into this assembly, and this machine's own file.</summary>
public static class Settings
{
    public static string Value(string name) => Find(name) ?? throw new InvalidOperationException($"{name} is missing from Directory.Build.props");

    /// <summary>The setting of that name, or null when Directory.Build.props has none.</summary>
    public static string? Find(string name) =>
        typeof(Settings).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == name)?.Value;

    /// <summary>The machine file the MachineFile setting names: each key holds a list of strings. Empty when the file is missing.</summary>
    /// <remarks>What only this machine knows, such as its private paths, lives there and never in this repository.</remarks>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> Machine() => Machine(Value("MachineFile"));

    /// <summary>The machine file at path, read the same way.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> Machine(string path)
    {
        var file = Full(path);
        if (!File.Exists(file)) return new Dictionary<string, IReadOnlyList<string>>();
        return JsonNode.Parse(File.ReadAllText(file))!.AsObject()
            .ToDictionary(p => p.Key, p => (IReadOnlyList<string>)p.Value!.AsArray().Select(v => (string)v!).ToList());
    }

    /// <summary>A full path, with a leading '~' as the user's home folder.</summary>
    public static string Full(string path) => Path.GetFullPath(path.StartsWith('~')
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path.TrimStart('~', '/', '\\'))
        : path);
}
