using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>Reads the NstSetting items that Directory.Build.props compiles into this assembly, and this machine's own file.</summary>
/// <remarks>Every failure is an InvalidOperationException naming the setting or the file.</remarks>
public static class Settings
{
    /// <summary>The one way nst reads JSON it did not write: text that is not JSON, or that repeats a key in an object, throws a JsonException.</summary>
    /// <remarks>A repeated key fails the parse here, not the first read of its object, which would throw an ArgumentException.</remarks>
    public static JsonNode? Json(string text) => JsonNode.Parse(text, documentOptions: new() { AllowDuplicateProperties = false });

    public static string Value(string name) => Find(name) ?? throw new InvalidOperationException($"{name} is missing from Directory.Build.props");

    /// <summary>A setting that must be a positive whole number, such as a time in milliseconds.</summary>
    public static int Positive(string name) =>
        int.TryParse(Value(name), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) && n > 0
            ? n
            : throw new InvalidOperationException($"{name} in Directory.Build.props is not a positive whole number");

    /// <summary>The setting of that name, or null when Directory.Build.props has none.</summary>
    public static string? Find(string name) =>
        typeof(Settings).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == name)?.Value;

    /// <summary>The machine file the MachineFile setting names: each key holds a list of strings. Empty when the file is missing.</summary>
    /// <remarks>What only this machine knows, such as its private paths, lives there and never in this repository.</remarks>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> Machine() => Machine(Full(Value("MachineFile")));

    /// <summary>The machine file at file; one that cannot be read or is not an object of string lists names itself and why.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> Machine(string file)
    {
        if (!File.Exists(file)) return new Dictionary<string, IReadOnlyList<string>>();
        JsonNode? root;
        try { root = Json(File.ReadAllText(file)); }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"machine file {file} cannot be read: {e.Message}", e);
        }
        if (root is not JsonObject keys) throw new InvalidOperationException($"machine file {file} is not a JSON object");
        var machine = new Dictionary<string, IReadOnlyList<string>>();
        foreach (var (key, value) in keys)
        {
            var list = value is JsonArray items ? items.Select(v => v is JsonValue s && s.TryGetValue<string>(out var text) ? text : null).ToList() : null;
            if (list is null || list.Contains(null)) throw new InvalidOperationException($"machine file {file}: {key} is not a list of strings");
            machine[key] = list!;
        }
        return machine;
    }

    /// <summary>A full path, with a leading '~' as the user's home folder.</summary>
    public static string Full(string path) => Path.GetFullPath(path.StartsWith('~') ? Path.Combine(Home, path.TrimStart('~', '/', '\\')) : path);

    /// <summary>The variable that gives nst a test home in place of the user's, so nst test-home can run an action on a copy of
    /// the owner's decision list; git and gh read the user's home as before, so their logins and config stay his.</summary>
    public const string TestHomeVariable = "NST_TEST_HOME";

    /// <summary>The user's home folder: the test home when NST_TEST_HOME names one; else on Windows USERPROFILE when set, as HOME is
    /// elsewhere, since .NET takes the Windows one from the registry; so whoever starts nst, a test among them, can give it a home of its own.</summary>
    public static string Home => Environment.GetEnvironmentVariable(TestHomeVariable) is { Length: > 0 } test ? Path.GetFullPath(test) : OwnHome;

    /// <summary>The user's own home folder, past any test home: on Windows USERPROFILE when set, else the one .NET finds, so what is
    /// his alone, such as his decision list, is known as his even under a test home.</summary>
    public static string OwnHome => OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("USERPROFILE") is { Length: > 0 } profile
        ? profile
        : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
}
