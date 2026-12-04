using System.Reflection;

namespace Nst;

/// <summary>Reads the NstSetting items that Directory.Build.props compiles into this assembly.</summary>
public static class Settings
{
    public static string Value(string name) =>
        typeof(Settings).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == name)?.Value
        ?? throw new InvalidOperationException($"{name} is missing from Directory.Build.props");

    /// <summary>A full path, with a leading '~' as the user's home folder.</summary>
    public static string Full(string path) => Path.GetFullPath(path.StartsWith('~')
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path.TrimStart('~', '/', '\\'))
        : path);
}
